#!/usr/bin/env python3
"""Smoke test of the Factory canvas in a real CodeAlta Desktop.

Installs the plugin and the service of this checkout into a throwaway CodeAlta profile, starts CodeAlta Desktop on
it beside the normal instance, and drives the canvas through the MCP server of that window: it opens the canvas,
starts a run in the dialog, decides at its wait block, reads its report, creates an automation in the workflow settings,
and moves the canvas to a window of its own and back. Nothing of ~/.alta is used: the profile, the service folder and
the ports are its own, and all of it is removed at the end (keep it with --keep).

With --agent, a real agent (Claude Code, through the signed-in claude CLI) also asks a question, which is answered in
the Steps tab of its run; that costs a few cents and up to a few minutes.

Usage: scripts/canvas-smoke.py [--alta <path of alta>] [--keep] [--agent]
Needs CodeAlta Desktop (alta on PATH, or --alta), the .NET SDK, git and python3. Takes about a minute.
"""
import argparse, json, os, shutil, signal, socket, subprocess, sys, tempfile, time, urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TASK = "Smoke test: approve the release"
results = []


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class Window:
    """The MCP server of the CodeAlta window: its tools, a script in its page, and alta commands."""

    def __init__(self, port):
        self.url = f"http://127.0.0.1:{port}/mcp"

    def call(self, tool, arguments=None):
        body = {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": tool, "arguments": arguments or {}}}
        request = urllib.request.Request(self.url, json.dumps(body).encode(), method="POST",
                                         headers={"Content-Type": "application/json", "Accept": "application/json, text/event-stream"})
        text = urllib.request.urlopen(request, timeout=120).read().decode()
        lines = [line[5:].strip() for line in text.splitlines() if line.startswith("data:")]
        answer = json.loads(lines[-1] if lines else text)
        if "error" in answer:
            raise RuntimeError(f"{tool}: {answer['error']}")
        return "\n".join(b.get("text", "") for b in answer["result"].get("content", []) if b.get("type") == "text")

    def eval(self, function):
        """Runs a JavaScript function in the page and returns what it returned."""
        text = self.call("evaluate_script", {"function": function})
        fenced = text.split("```json", 1)
        return json.loads(fenced[1].split("```", 1)[0]) if len(fenced) == 2 else None

    def alta(self, *args):
        records = [json.loads(line) for line in self.call("alta", {"args": list(args)}).splitlines() if line.startswith("{")]
        error = next((r for r in records if r.get("type") == "alta.error"), None)
        if error:
            raise RuntimeError(f"alta {' '.join(args[:2])}: {error.get('message')}")
        return records

    def until(self, function, what, seconds=30):
        deadline = time.time() + seconds
        while time.time() < deadline:
            try:
                if self.eval(function):
                    return True
            except (RuntimeError, OSError, ValueError):
                pass
            time.sleep(0.5)
        raise AssertionError("waited in vain: " + what)


CLOSE_SETTINGS = """() => { const close = [...document.querySelectorAll('button')].find(b => (b.getAttribute('aria-label') || b.title) === 'Close settings');
    close?.click(); return !!close; }"""
CONNECTED = "() => (document.querySelector('.ff-app')?.innerText ?? '').split('\\n').includes('connected')"

# Page helpers: the canvas is plain DOM; React needs the native value setter and an input event to see typed text.
CLICK = """(selector, text) => { const el = [...document.querySelectorAll(selector)].find(e => e.textContent.trim().startsWith(text));
    if (!el) return false; el.click(); return true; }"""


def click(window, selector, text, what=None):
    window.until(f"() => ({CLICK})({json.dumps(selector)}, {json.dumps(text)})", what or f"{text} in {selector}", 20)


def canvas_moved(window, to, what, seconds=30):
    """After a move of the tab of the canvas: waits until CodeAlta has it in the window `to` ("main", or "new" for
    another one), then shows the page on which the canvas is connected. A fixed wait and a page chosen by its place
    failed now and then: the move takes its time, and the order of the pages is not that of the windows."""
    deadline = time.time() + seconds
    while True:
        tabs = [r for r in window.alta("window", "list", "--tabs") if r.get("type") == "alta.window.tab" and "plugin:factory" in r["tab"]]
        if tabs and (tabs[0].get("windowId") == "main") == (to == "main"):
            break
        if time.time() > deadline:
            raise AssertionError(f"waited in vain: the tab of the canvas in the {to} window")
        time.sleep(0.5)
    while time.time() < deadline:
        pages = [line.split(":")[0].strip() for line in window.call("list_pages").splitlines() if line[:1].isdigit()]
        for page in pages:
            try:
                window.call("select_page", {"pageId": int(page)})
                # A profile without a model provider opens Settings in a new window, over its tabs: it is closed.
                window.eval(CLOSE_SETTINGS)
                time.sleep(0.5)
                if window.eval(CONNECTED):
                    return
            except (RuntimeError, OSError, ValueError):
                pass
        time.sleep(0.5)
    raise AssertionError("waited in vain: " + what)


def remove(folder, seconds=20):
    deadline = time.time() + seconds
    while True:
        try:
            shutil.rmtree(folder)
            return
        except FileNotFoundError:
            return
        except OSError as error:
            if time.time() > deadline:
                print(f"Could not remove {folder}: {error}", file=sys.stderr)
                return
            time.sleep(1)


def check(name, step):
    # The steps build on each other: after a failure the others are skipped, not failed for the same cause.
    if any(status == "FAIL" for status, _, _ in results):
        results.append(("SKIP", name, ""))
        return
    try:
        step()
        results.append(("PASS", name, ""))
    except Exception as error:  # noqa: BLE001 - every failure of a step is reported with its cause
        results.append(("FAIL", name, f"{error}"))


# An agent that asks first, then gives its result: the question and its answer in the canvas.
ASKING = {
    "version": 2, "displayName": "Ask first", "worktree": False,
    "blocks": [{"id": "ask", "type": "agent", "model": "claude-code:sonnet", "reasoning": "low",
                "prompt": "Use no tools. First ask the person which color the button should have: reply with only that question and "
                          "no JSON block. Once you have the answer, end your reply with the JSON block, whose summary is the color in bold."}],
    "connections": [{"from": "start", "port": "next", "to": "ask"}, {"from": "ask", "port": "next", "to": "end"}]}


def prepare(base, agent):
    project = os.path.join(base, "project")
    flows = os.path.join(project, ".alta", "factory", "workflows", "release")
    os.makedirs(flows)
    subprocess.run(["git", "init", "-q"], cwd=project, check=True)
    subprocess.run(["git", "-c", "user.name=smoke", "-c", "user.email=smoke@example.invalid", "commit", "-q", "--allow-empty", "-m", "init"],
                   cwd=project, check=True)
    workflow = {
        "version": 2, "displayName": "Release check", "worktree": False,
        "blocks": [{"id": "changes", "type": "command", "command": "git log --oneline -1"},
                   {"id": "approval", "type": "wait", "ports": ["approve", "reject"], "prompt": "Approve the release of **these changes**?"}],
        "connections": [{"from": "start", "port": "next", "to": "changes"}, {"from": "changes", "port": "pass", "to": "approval"},
                        {"from": "approval", "port": "approve", "to": "end"}, {"from": "approval", "port": "reject", "to": "end"}]}
    with open(os.path.join(flows, "workflow.json"), "w") as f:
        json.dump(workflow, f, indent=2)
    # An agent preset the palette offers.
    os.makedirs(os.path.join(project, ".alta", "factory", "agents"))
    with open(os.path.join(project, ".alta", "factory", "agents", "check.md"), "w") as f:
        f.write("---\ndisplayName: Check\ndescription: Checks the release notes.\nports: pass, rework\n---\nCheck the release notes against the commits.\n")
    if agent:
        os.makedirs(os.path.join(project, ".alta", "factory", "workflows", "ask"))
        with open(os.path.join(project, ".alta", "factory", "workflows", "ask", "workflow.json"), "w") as f:
            json.dump(ASKING, f, indent=2)
    return project


def main():
    options = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    options.add_argument("--alta", default=shutil.which("alta") or "alta", help="the alta of CodeAlta Desktop")
    options.add_argument("--keep", action="store_true", help="keep the profile, the project and the service folder")
    options.add_argument("--agent", action="store_true", help="also let a real agent ask a question (Claude Code; costs a few cents)")
    args = options.parse_args()

    # The real path: on macOS the temporary folder is a link, and CodeAlta knows the project by where it really is.
    base = os.path.realpath(tempfile.mkdtemp(prefix="factory-smoke-"))
    profile, home = os.path.join(base, "profile"), os.path.join(base, "factory")
    mcp_port, service_port = free_port(), free_port()
    env = {**os.environ, "FACTORY_HOME": home, "FACTORY_PORT": str(service_port), "FACTORY_AUTOSTART": "1"}
    window = Window(mcp_port)
    desktop = log = None
    # Everything from here on is undone at the end, also after a failure before CodeAlta Desktop runs.
    try:
        project = prepare(base, args.agent)
        if args.agent:
            # Claude Code signs in through the claude CLI: the profile names the provider, and holds no credential.
            os.makedirs(profile, exist_ok=True)
            with open(os.path.join(profile, "config.toml"), "w") as f:
                f.write('[providers.claude-code]\ntype = "claude-code"\n')
        # The tool of this checkout installs the plugin and the service, as the install scripts do, on every system.
        subprocess.run(["dotnet", "run", "--project", os.path.join(ROOT, "service", "Factory.Installer"), "-c", "Release", "-v", "q", "--", "install"],
                       env={**env, "ALTA_PLUGINS": os.path.join(profile, "plugins")}, check=True, stdout=subprocess.DEVNULL)
        log = open(os.path.join(base, "alta.log"), "w")
        desktop = subprocess.Popen([args.alta, "--profile", profile, "--automated", "--mcp-port", str(mcp_port), project],
                                   env=env, stdout=log, stderr=subprocess.STDOUT, start_new_session=True)
        deadline = time.time() + 90
        while True:
            try:
                if any(p.get("id") == "factory" and p.get("state") == "running"
                       for record in window.alta("plugin", "list") for p in record.get("plugins", [])):
                    break
            except OSError:
                pass
            if time.time() > deadline:
                raise SystemExit("CodeAlta Desktop did not start with the factory plugin; see " + os.path.join(base, "alta.log"))
            time.sleep(1)
        # The window keeps the language, and it opens a little after the plugin runs. The steps read English texts.
        while True:
            try:
                window.alta("settings", "set", "general.language", "en")
                break
            except RuntimeError:
                if time.time() > deadline:
                    raise
                time.sleep(1)
        run_steps(window, project, args.agent)
    finally:
        subprocess.run([args.alta, "--profile", profile, "--exit"], env={**env, "CODEALTA_AUTOMATED": "1"},
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=60)
        try:
            with open(os.path.join(home, "service.json")) as f:
                os.kill(json.load(f)["processId"], signal.SIGTERM)
        except (OSError, ValueError, KeyError):
            pass
        # CodeAlta Desktop and its web view hold files of the profile for a while after --exit, on Windows: the
        # folder goes once they are closed, and a folder that stays is said.
        if desktop is not None:
            try:
                desktop.wait(timeout=30)
            except subprocess.TimeoutExpired:
                pass
        if log is not None:
            log.close()
        if not args.keep:
            remove(base)

    for status, name, detail in results:
        print(f"{status:5}  {name}" + (f"  — {detail}" if detail else ""))
    if args.keep:
        print("Kept " + base)
    sys.exit(1 if any(status == "FAIL" for status, _, _ in results) else 0)


SELECT = """(name) => { const select = document.querySelector('.ff-dialog select');
    Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(select, name);
    select.dispatchEvent(new Event('change', {bubbles: true})); return select.value === name; }"""

TYPE = """(selector, text) => { const area = document.querySelector(selector);
    Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(area, text);
    area.dispatchEvent(new Event('input', {bubbles: true})); return true; }"""


def run_steps(window, project, agent):
    def opens():
        window.alta("canvas", "open", "plugin:factory/factory", "--project", project)
        window.until(CONNECTED, "the canvas connects to the service", 45)
        window.until("() => document.querySelector('.ff-app').innerText.includes('Release check · release')", "the editor lists the workflow")

    def starts_a_run(task=TASK):
        click(window, ".ff-seg button", "Runs")
        click(window, ".ff-app button", "New run")
        window.until("() => !!document.querySelector('.ff-dialog')", "the start dialog")
        assert window.eval("() => !document.querySelector('[aria-modal=\"true\"]')"), "the start dialog is modal and holds the window"
        window.until(f"() => ({SELECT})('release')", "the workflow release is chosen")
        window.eval(f"() => ({TYPE})('.ff-dialog textarea', {json.dumps(task)})")
        click(window, ".ff-dialog-foot button", "Start run")
        window.until("() => !document.querySelector('.ff-dialog')", "the dialog closes")

    def decides():
        # A start opens the new run: back to the list of all runs.
        click(window, ".ff-app button", "All runs")
        row ="[...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes(%s))" % json.dumps(TASK)
        window.until(f"() => {{ const row = {row}; return !!row && [...row.querySelectorAll('button')].some(b => b.textContent.trim() === 'Decide…'); }}",
                     "the run waits for a decision in its row", 45)
        origin = window.eval(f"() => {row}.querySelector('.ff-sub').innerText")
        assert "Canvas" in origin, f"the row does not say the run was started in the canvas: {origin!r}"
        need = window.eval("() => [...document.querySelectorAll('.ff-tile')].find(t => t.innerText.includes('Need you'))?.querySelector('b')?.textContent")
        assert need == "1", f"the Need you tile counts {need}"
        window.eval(f"() => {{ [...{row}.querySelectorAll('button')].find(b => b.textContent.trim() === 'Decide…').click(); return true; }}")
        # The step opens in a large dialog over the list: what is decided, as Markdown, the output of the block before it as its basis,
        # and the decision at its foot.
        window.until("() => { const d = document.querySelector('.ff-stepview .ff-decision'); return !!d && !!d.querySelector('.ff-ask strong')"
                     " && d.querySelector('.ff-ask').innerText.includes('Approve the release') && [...d.querySelectorAll('.ff-basis')].some(b => b.innerText.includes('init')); }",
                     "the decision shows its text and its basis", 30)
        click(window, ".ff-stepview .ff-foot .ff-actions button", "approve")
        window.until("() => !document.querySelector('.ff-stepview')", "the step closes after the decision")
        window.until("() => [...document.querySelectorAll('.ff-group')].some(g => g.querySelector('.ff-group-head')?.innerText.startsWith('Finished')"
                     f" && g.innerText.includes({json.dumps(TASK)}))", "the run finishes", 45)

    def reports():
        window.eval("() => { [...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes(%s)).click(); return true; }" % json.dumps(TASK))
        click(window, ".ff-tabs button", "Report")
        window.until("() => !!document.querySelector('.ff-report h3')", "the report of the finished run")

    def shows_output_to_read():
        click(window, ".ff-tabs button", "Steps")
        window.eval("""() => { const step = [...document.querySelectorAll('.ff-step')].find(s => s.querySelector('header strong')?.textContent === 'changes');
            [...step.querySelectorAll('button')].find(b => b.textContent.trim() === 'Show output').click(); return true; }""")
        window.until("""() => { const out = document.querySelector('.ff-stepview .ff-output');
            return !!out && out.innerText.includes('init') && out.innerText.includes('exit code 0') && !out.innerText.includes('"exitCode"'); }""",
                     "the output of the command shows as text with its exit code, not as JSON")
        click(window, ".ff-stepview-head button[aria-label=\"Close\"]", "", "the close button of the step")

    def judges():
        # A run that has ended takes a verdict with one click. Its steps say where its decision was made, and its
        # events what happened to it in order: the decision, its end, and the verdict after it.
        click(window, ".ff-summary .ff-seg button", "good")
        window.until("() => document.querySelector('.ff-summary .ff-seg button[aria-pressed=\"true\"]')?.textContent === 'good'", "the verdict stays", 20)
        decided = window.eval("() => [...document.querySelectorAll('.ff-step')].some(s => s.innerText.includes('decided in the canvas'))")
        assert decided, "no step says where its decision was made"
        click(window, ".ff-tabs button", "Events")
        window.until("""() => { const text = document.querySelector('.ff-events')?.innerText ?? '';
            const places = ['Started', 'Decided approve at', 'Finished', 'Verdict good'].map(part => text.indexOf(part));
            return places.every((place, index) => place >= 0 && (index === 0 || place > places[index - 1])) && text.includes('in the canvas'); }""",
                     "the events of the run in their order", 20)
        click(window, ".ff-app button", "All runs")
        row = "[...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes(%s))" % json.dumps(TASK)
        window.until(f"() => {row}?.querySelector('.ff-verdict-good')?.textContent === 'good'", "the row of the run shows the verdict", 20)

    def cancels_with_a_reason():
        # A run on its way is cancelled in a dialog that asks why; the reason stays with the run and shows in its row.
        starts_a_run("Smoke test: a run nobody needs")
        click(window, ".ff-detail-head button", "Cancel the run")
        window.until("() => document.querySelector('.ff-dialog h2')?.textContent === 'Cancel this run?'", "the dialog that cancels a run")
        window.eval(f"() => ({TYPE.replace('HTMLTextAreaElement', 'HTMLInputElement')})('.ff-dialog input', 'No longer needed.')")
        click(window, ".ff-dialog-foot button", "Cancel the run")
        window.until("() => !document.querySelector('.ff-dialog')", "the dialog closes", 30)
        click(window, ".ff-tabs button", "Events")
        window.until("() => (document.querySelector('.ff-events')?.innerText ?? '').includes('Cancelled, in the canvas: “No longer needed.”')", "the events say why the run was cancelled", 20)
        click(window, ".ff-app button", "All runs")
        window.until("() => [...document.querySelectorAll('.ff-row')].some(r => r.innerText.includes('a run nobody needs') && r.querySelector('.ff-stands').innerText.includes('“No longer needed.”'))",
                     "the row of the cancelled run says why", 20)

    def counts_the_runs():
        # Insights counts the run that just finished, without a model: one run, nothing sent back, and the decision
        # that was made in the canvas a moment ago, with who made it.
        click(window, ".ff-seg button", "Insights")
        window.until("() => { const tile = [...document.querySelectorAll('.ff-ins .ff-tile')].find(t => t.innerText.includes('Runs')); return tile?.querySelector('b')?.textContent === '1'; }",
                     "Insights counts one run", 30)
        back = window.eval("() => [...document.querySelectorAll('.ff-ins .ff-tile')].find(t => t.innerText.includes('Sent back'))?.querySelector('b')?.textContent")
        assert back == "0", f"the Sent back tile counts {back}"
        decided = window.eval("() => [...document.querySelectorAll('.ff-ins-box')].find(b => b.querySelector('h2')?.innerText.startsWith('Decisions'))?.innerText")
        assert decided and "approve" in decided and "in the canvas" in decided, f"the decisions do not say what was chosen, and where: {decided!r}"
        blocks = window.eval("() => [...document.querySelectorAll('.ff-ins-box')].find(b => b.querySelector('h2')?.innerText.startsWith('Blocks'))?.innerText")
        assert blocks and "changes" in blocks and "100%" in blocks, f"the blocks do not show the command of the workflow with its first pass: {blocks!r}"

    def offers_presets():
        click(window, ".ff-seg button", "Editor")
        click(window, ".ff-pal", "Check", "the preset Check in the palette")
        # The block from it is named after it, shows its ports that lead nowhere yet, and its inspector shows the preset and its task.
        window.until("() => !!document.querySelector('.react-flow__node[data-id=\"check\"]') && !!document.querySelector('.ff-preset')"
                     " && document.querySelector('.ff-preset').innerText.includes('Checks the release notes')", "the block of the preset and its inspector")
        node = window.eval("() => document.querySelector('.react-flow__node[data-id=\"check\"]').innerText")
        assert "Check" in node and "rework · connect" in node, f"the node shows {node!r}"
        # Its ports that lead nowhere are problems in the bar; the inspector connects one of them.
        window.until("() => document.querySelector('.ff-warn')?.textContent.trim() === '2 problems'", "the bar counts the open ports")
        window.eval("""() => { const select = document.querySelector('.ff-panel select[aria-label="Where pass leads"]');
            Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(select, 'end');
            select.dispatchEvent(new Event('change', {bubbles: true})); return true; }""")
        window.until("() => document.querySelector('.ff-warn')?.textContent.trim() === '1 problem'", "the inspector connects a port")
        click(window, ".ff-app button", "Discard")

    def adds_git_and_github_blocks():
        # A search opens the group with a match: the template Replace a label adds a labels block filled in.
        window.eval("""() => { const i = document.querySelector('.ff-search input'); Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(i, 'replace');
            i.dispatchEvent(new Event('input', {bubbles: true})); return true; }""")
        click(window, ".ff-pal-tpl", "Replace a label")
        window.until("() => (document.querySelector('.react-flow__node[data-id=\"labels-1\"]')?.innerText ?? '').includes('+new')", "the labels block from the template")
        node = window.eval("() => document.querySelector('.react-flow__node[data-id=\"labels-1\"]').innerText")
        assert "−old" in node, f"the labels block shows {node!r}"
        # Git has a group of its own; its block shows git and its arguments, and its inspector the fixed git in front.
        window.eval("""() => { const i = document.querySelector('.ff-search input'); Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(i, '');
            i.dispatchEvent(new Event('input', {bubbles: true})); return true; }""")
        window.eval("() => { const b = [...document.querySelectorAll('.ff-acc')].find(b => b.textContent.trim().startsWith('Git') && b.getAttribute('aria-expanded') === 'false'); b?.click(); return true; }")
        click(window, ".ff-pal-tpl", "Status")
        window.until("() => (document.querySelector('.react-flow__node[data-id=\"git-1\"]')?.innerText ?? '').includes('status --short')", "the git block from the template")
        window.until("() => document.querySelector('.ff-prefix')?.textContent.trim() === 'git'", "the inspector of the git block")
        # Quality gates is one block among the steps; on the board it is a gate, and the inspector lists its checks.
        # A group of a single block lists its templates only, not the block a second time under its own name.
        doubled = window.eval("() => [...document.querySelectorAll('.ff-acc-sec')].filter(s => s.querySelector('.ff-tpls-own') && s.querySelector('.ff-pal')).length")
        assert doubled == 0, f"{doubled} groups of a single block show the block again"
        click(window, ".ff-pal", "Quality gates")
        window.until("() => (document.querySelector('.react-flow__node[data-id=\"checks-1\"]')?.innerText ?? '').toLowerCase().includes('gate')", "the Quality gates block")
        window.until("() => !!document.querySelector('.ff-check-row')", "the checks in its inspector")
        click(window, ".ff-app button", "Discard")

    def duplicates_and_deletes():
        # The workflow actions are in the menu beside the workflow.
        # The workflow shown is the first one: release, or ask with --agent.
        shown = window.eval("() => [...document.querySelectorAll('.ff-bar select')][0]?.value")
        click(window, ".ff-bar button[aria-label=\"Workflow actions\"]", "", "the workflow menu")
        click(window, ".ff-menu button", "Duplicate")
        window.until(f"() => [...document.querySelectorAll('.ff-bar select')][0]?.value === '{shown}-copy'", "the copy is shown")
        assert os.path.isfile(os.path.join(project, ".alta", "factory", "workflows", shown + "-copy", "workflow.json")), "the copy has no file"
        click(window, ".ff-bar button[aria-label=\"Workflow actions\"]", "", "the workflow menu")
        click(window, ".ff-menu button", "Delete workflow")
        click(window, ".ff-menu-form button", "Confirm delete")
        window.until(f"() => ![...document.querySelectorAll('.ff-bar select option')].some(o => o.value === '{shown}-copy')", "the copy is deleted")
        assert not os.path.exists(os.path.join(project, ".alta", "factory", "workflows", shown + "-copy")), "the copy is still there"

    def creates_an_automation():
        # The workflow settings make an automation that starts the workflow on a label; CodeAlta makes it off.
        click(window, ".ff-seg button", "Editor")
        window.eval("() => { document.querySelector('.react-flow__pane')?.dispatchEvent(new MouseEvent('click', {bubbles: true})); return true; }")
        click(window, ".ff-app button", "New automation…")
        window.eval(f"() => ({TYPE.replace('HTMLTextAreaElement', 'HTMLInputElement')})('.ff-auto-form input', 'release-me')")
        click(window, ".ff-auto-form button", "Create")
        window.until("() => [...document.querySelectorAll('.ff-auto')].some(a => /on the label release-me/.test(a.innerText) && /off/.test(a.innerText))", "the automation, made off")
        # The workflow shown is the first one: release, or ask with --agent.
        shown = window.eval("() => [...document.querySelectorAll('.ff-bar select')][0]?.value")
        made = [r for r in window.alta("automation", "list") if r.get("type") == "alta.automation" and r.get("name") == f"Factory: {shown} on the label release-me"]
        assert made and made[0].get("script") == "factory/start" and not made[0].get("enabled"), f"the automation is not as made: {made}"

    def moves_to_its_own_window():
        # The canvas comes back where it was: in the runs, which it shows when it opens in the other window.
        click(window, ".ff-seg button", "Runs")
        tab = next(r["tab"] for r in window.alta("window", "list", "--tabs") if r.get("type") == "alta.window.tab" and "plugin:factory" in r["tab"])
        window.alta("window", "tab", "move", tab, "--to", "new")
        canvas_moved(window, "new", "the canvas connects in its own window")
        window.until("() => document.querySelector('.ff-app')?.innerText.includes('New run')", "the runs it showed before")

    def moves_back():
        tab = next(r["tab"] for r in window.alta("window", "list", "--tabs") if r.get("type") == "alta.window.tab" and "plugin:factory" in r["tab"])
        window.alta("window", "tab", "move", tab, "--to", "main")
        canvas_moved(window, "main", "the canvas connects again in the main window")

    check("The canvas opens, connects and shows the workflow", opens)
    check("A run starts from the dialog, which does not hold the window", starts_a_run)
    check("The row of a waiting run decides, and the run finishes", decides)
    check("The report of the finished run renders", reports)
    check("The output of a command reads as text, not JSON", shows_output_to_read)
    check("A finished run takes a verdict, and its events say what happened to it", judges)
    check("Insights counts the runs: what was decided, and where", counts_the_runs)
    check("A run is cancelled with a reason, and its row says it", cancels_with_a_reason)
    check("The palette offers an agent preset; its open ports are problems, and the inspector connects them", offers_presets)
    check("The palette adds labels and git blocks from their templates, and a Quality gates block", adds_git_and_github_blocks)
    check("The workflow menu duplicates and deletes a workflow", duplicates_and_deletes)
    check("The workflow settings create an automation that starts the workflow", creates_an_automation)
    def cleans_up_runs():
        click(window, ".ff-seg button", "Runs")
        window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
        click(window, ".ff-app button", "Clean up…")
        window.eval("""() => { const i = document.querySelector('.ff-dialog input'); Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(i, '0');
            i.dispatchEvent(new Event('input', {bubbles: true})); return true; }""")
        window.until("() => /Remove \\d+ runs?/.test(document.querySelector('.ff-dialog-foot').innerText)", "the dialog counts the finished runs")
        click(window, ".ff-dialog-foot button", "Remove")
        window.until("() => !document.querySelector('.ff-dialog') && document.querySelector('.ff-app').innerText.includes('No runs yet')", "the finished runs are gone")

    def manages_the_plugin():
        # The settings page of the Factory, in the Settings of CodeAlta: the service runs, the samples install into the
        # shared folder of this test, and the skill of the plugin is there.
        window.eval("() => { document.querySelector('button[title^=\"Settings\"]').click(); return true; }")
        window.until("() => [...document.querySelectorAll('nav[aria-label=\"Settings pages\"] button')].some(b => b.textContent.trim() === 'Factory')", "Factory in the Settings")
        window.eval("() => { [...document.querySelectorAll('nav[aria-label=\"Settings pages\"] button')].find(b => b.textContent.trim() === 'Factory').click(); return true; }")
        window.until("() => /Running/.test(document.querySelector('.ff-settings .ff-card-head')?.innerText ?? '')", "the service runs", 30)
        window.until("() => /available/.test(document.querySelector('.ff-settings')?.innerText ?? '')", "the skill of the plugin")
        window.until("() => [...document.querySelectorAll('.ff-settings button')].some(b => /^Install \\d+ samples$/.test(b.textContent.trim()))", "samples to install")
        window.eval("() => { [...document.querySelectorAll('.ff-settings button')].find(b => /^Install \\d+ samples$/.test(b.textContent.trim())).click(); return true; }")
        window.until("() => /Installed \\d+ samples/.test(document.querySelector('.ff-settings .ff-result')?.innerText ?? '')", "the samples are installed", 30)
        window.eval("() => { [...document.querySelectorAll('button')].find(b => (b.getAttribute('aria-label') || b.title) === 'Close settings')?.click(); document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true})); return true; }")

    def answers_a_question():
        click(window, ".ff-seg button", "Runs")
        window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")  # back from the run the Runs view still shows, if any
        click(window, ".ff-app button", "New run")
        window.until(f"() => ({SELECT})('ask')", "the workflow ask is chosen")
        window.eval(f"() => ({TYPE})('.ff-dialog textarea', 'Pick the color of the buy button.')")
        click(window, ".ff-dialog-foot button", "Start run")
        # The run opens: the card of the asking step opens it, with the question and the answer field at its foot.
        window.until("() => [...document.querySelectorAll('.ff-step button')].some(b => b.textContent.trim() === 'Answer…')", "the agent asks", 240)
        window.until("() => [...document.querySelectorAll('.ff-step button')].some(b => b.textContent.trim() === 'Open session')", "the step opens the agent's session")
        click(window, ".ff-step button", "Answer…")
        window.until("() => !!document.querySelector('.ff-stepview .ff-answer textarea') && !!document.querySelector('.ff-stepview .ff-q')", "the question opens to answer")
        window.eval(f"() => ({TYPE})('.ff-stepview .ff-answer textarea', 'Green, please.')")
        click(window, ".ff-stepview .ff-answer button", "Send answer")
        # When the agent is done, its step opens to read: the answer under the question, and the result as Markdown.
        window.until("() => [...document.querySelectorAll('.ff-step button')].some(b => b.textContent.trim() === 'Read')", "the agent finishes", 240)
        click(window, ".ff-step button", "Read")
        window.until("() => [...document.querySelectorAll('.ff-stepview .ff-a')].some(a => /answer in the canvas/i.test(a.innerText) && a.innerText.includes('Green'))",
                     "the answer stands under the question, as given in the canvas", 60)
        window.until("() => [...document.querySelectorAll('.ff-stepview .ff-output .ff-md')].some(m => /green/i.test(m.innerText) && !!m.querySelector('strong'))",
                     "the result of the agent reads as Markdown", 60)
        click(window, ".ff-stepview-head button[aria-label=\"Close\"]", "", "the close button of the step")
        # The run finished: its session is archived, with the label of the Factory, and Open session still shows it.
        def archived():
            return [r for r in window.alta("session", "list", "--state", "archived", "--project", project) if r.get("type") == "alta.session.item"]
        deadline = time.time() + 60
        while not archived():
            assert time.time() < deadline, "the session of the agent is not archived"
            time.sleep(1)
        row = archived()[0]
        session = row.get("sessionId") or row.get("id")
        assert "factory" in json.dumps(row.get("labels", [])), f"the session has no label factory: {row}"
        click(window, ".ff-step button", "Open session")
        deadline = time.time() + 20
        while not any(r.get("tab") == "session:" + session for r in window.alta("window", "list", "--tabs") if r.get("type") == "alta.window.tab"):
            assert time.time() < deadline, "Open session does not open the archived session"
            time.sleep(1)

    check("Clean up removes the finished runs", cleans_up_runs)
    check("The settings page shows the service, installs the samples and finds the skill", manages_the_plugin)
    if agent:
        check("An agent asks, the Steps tab answers, its result reads as Markdown, and its archived session opens", answers_a_question)
    check("The canvas works in a window of its own, in the view it was in", moves_to_its_own_window)
    check("The canvas works again when moved back to the main window", moves_back)


if __name__ == "__main__":
    main()
