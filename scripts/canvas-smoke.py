#!/usr/bin/env python3
"""Smoke test of the Factory canvas in a real CodeAlta Desktop.

Installs the plugin and the service of this checkout into a throwaway CodeAlta profile, starts CodeAlta Desktop on
it beside the normal instance, and drives the canvas through the MCP server of that window: it opens the canvas,
starts a run in the dialog, previews continuing it and moves its token there, decides at its wait block, reads its report, creates an automation in the workflow settings,
and moves the canvas to a window of its own and back. Nothing of ~/.alta is used: the profile, the service folder and
the ports are its own, and all of it is removed at the end (keep it with --keep).

With --agent, a real agent (Claude Code, through the signed-in claude CLI) also asks a question, which is answered in
the Steps tab of its run; that costs a few cents and up to a few minutes.

Usage: scripts/canvas-smoke.py [--alta <path of alta>] [--keep] [--agent]
Needs CodeAlta Desktop (alta on PATH, or --alta), the .NET SDK, git and python3. Takes about a minute.
"""
import argparse, base64, json, os, re, shlex, shutil, subprocess, sys, time

from factory_window import CONNECTED, LOST, PREVIEW_READ, CanvasLost, Instance, drag, move, open_canvas, press, release

TASK = "Smoke test: approve the release"
LOST_NOTE = "CodeAlta lost the canvas on the plugin's side {times} time(s), and the tab was moved again"
results = []


CLOSE_SETTINGS = """() => { const close = [...document.querySelectorAll('button')].find(b => (b.getAttribute('aria-label') || b.title) === 'Close settings');
    close?.click(); return !!close; }"""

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
                if window.eval(LOST):
                    raise CanvasLost("CodeAlta has the canvas not open on the plugin's side")
            except CanvasLost:
                raise
            except (RuntimeError, OSError, ValueError):
                pass
        time.sleep(0.5)
    raise AssertionError("waited in vain: " + what)


def move_canvas(window, to, what):
    """Moves the tab of the canvas to the window `to` and waits until the canvas works there. When CodeAlta loses the
    canvas on the way (CanvasLost), the tab is moved away and back, twice at most: the step is about the Factory, which
    has to work again after a move, and not about that fault of CodeAlta. Returns how often that was needed.
    To remove when CodeAlta keeps a moved canvas open on the plugin's side."""
    other = "new" if to == "main" else "main"
    for again in range(3):
        tab = next(r["tab"] for r in window.alta("window", "list", "--tabs") if r.get("type") == "alta.window.tab" and "plugin:factory" in r["tab"])
        window.alta("window", "tab", "move", tab, "--to", to)
        try:
            canvas_moved(window, to, what)
            return again
        except CanvasLost:
            if again == 2:
                raise
            tab = next(r["tab"] for r in window.alta("window", "list", "--tabs") if r.get("type") == "alta.window.tab" and "plugin:factory" in r["tab"])
            window.alta("window", "tab", "move", tab, "--to", other)
            time.sleep(2)


def check(name, step):
    # The steps build on each other: after a failure the others are skipped, not failed for the same cause.
    if any(status == "FAIL" for status, _, _ in results):
        results.append(("SKIP", name, ""))
        return
    try:
        # A step may say something about how it passed.
        results.append(("PASS", name, step() or ""))
    except Exception as error:  # noqa: BLE001 - every failure of a step is reported with its cause
        results.append(("FAIL", name, f"{error}"))


# An agent that asks first, then gives its result: the question and its answer in the canvas.
ASKING = {
    "version": 2, "displayName": "Ask first", "worktree": False,
    "blocks": [{"id": "ask", "type": "agent", "model": "claude-code:sonnet", "reasoning": "low",
                "prompt": "Use no tools. First ask the person which color the button should have: reply with only that question and "
                          "no JSON block. Once you have the answer, end your reply with the JSON block, whose summary is the color in bold."}],
    "connections": [{"from": "start", "port": "next", "to": "ask"}, {"from": "ask", "port": "next", "to": "end"}]}


# Two decisions one after the other: the mass of the token flows from the first to the second when the first is decided.
RELAY = {
    "version": 2, "displayName": "Relay", "worktree": False,
    "layout": {"start": [0, 0], "first": [250, 0], "second": [600, 0], "end": [900, 0]},
    "blocks": [{"id": "first", "type": "wait", "ports": ["next"], "agentDecides": True, "prompt": "Hand it on?"},
               {"id": "second", "type": "wait", "ports": ["done"], "agentDecides": True, "prompt": "Done?"}],
    "connections": [{"from": "start", "port": "next", "to": "first"}, {"from": "first", "port": "next", "to": "second"}, {"from": "second", "port": "done", "to": "end"}]}


# A decision about the result of a block that does not lead to it: the tour, shown in full with its picture. One of the
# blocks it names never ran.
PUBLISH = {
    "version": 3, "displayName": "Publish", "worktree": False, "inputs": [{"name": "version", "required": True}],
    "blocks": [{"id": "tour", "type": "command", "command": "cat tour.md"}, {"id": "check", "type": "command", "command": "true"},
               {"id": "skipped", "type": "command", "command": "true"},
               {"id": "approval", "type": "wait", "ports": ["publish", "stop"], "prompt": "Publish **v{input.version}** now?", "reads": ["tour", "skipped"],
                "shows": ["tour.stdout", "skipped"], "portDescriptions": {"publish": "Tags v{input.version}.", "stop": "Ends the run."}}],
    "connections": [{"from": "start", "port": "next", "to": "tour"}, {"from": "tour", "port": "pass", "to": "check"}, {"from": "check", "port": "pass", "to": "approval"},
                    {"from": "check", "port": "fail", "to": "skipped"}, {"from": "skipped", "port": "pass", "to": "end"},
                    {"from": "approval", "port": "publish", "to": "end"}, {"from": "approval", "port": "stop", "to": "end"}]}


# A decision that can send the work back, with a limit: the counter of that way back counts anew in the run itself.
REWORK = {
    "version": 3, "displayName": "Rework", "worktree": True, "maxReturns": 2,
    "layout": {"start": [0, 0], "changes": [300, 0], "approval": [600, 90], "end": [900, 90]},
    "blocks": [{"id": "changes", "type": "command", "command": "git log --oneline -1"},
               {"id": "approval", "type": "wait", "ports": ["approve", "rework"], "agentDecides": True, "prompt": "Approve, or send it back?"}],
    "connections": [{"from": "start", "port": "next", "to": "changes"}, {"from": "changes", "port": "pass", "to": "approval"},
                    {"from": "approval", "port": "approve", "to": "end"}, {"from": "approval", "port": "rework", "to": "changes"}]}


# Two blocks one after the other, each working until the test lets it finish: it waits for a file of its name in the
# folder signals (which the test makes to let it finish), two minutes at most, after which it fails, so that no run hangs. A run
# paused while the first works stands once it is done, and the second waits for the pause to be lifted. In a worktree of
# its own, so that the paused run can be manipulated.
def pause_workflow(signals):
    def works_until_released(name):
        released = shlex.quote(os.path.join(signals, name))
        return f"i=0; while [ ! -f {released} ] && [ $i -lt 1200 ]; do sleep 0.1; i=$((i+1)); done; [ -f {released} ]"
    return {
        "version": 2, "displayName": "Pause", "worktree": True,
        "layout": {"start": [0, 0], "slow": [250, 0], "after": [600, 0], "end": [900, 0]},
        "blocks": [{"id": "slow", "type": "command", "command": works_until_released("slow")}, {"id": "after", "type": "command", "command": works_until_released("after")}],
        "connections": [{"from": "start", "port": "next", "to": "slow"}, {"from": "slow", "port": "pass", "to": "after"}, {"from": "after", "port": "pass", "to": "end"}]}


REPOS = {
    "version": 2, "displayName": "Library check", "worktree": False, "repos": [{"name": "lib", "label": "Library", "branch": "main"}],
    "blocks": [{"id": "log", "type": "command", "repo": "lib", "command": "git log --oneline -1"}],
    "connections": [{"from": "start", "port": "next", "to": "log"}, {"from": "log", "port": "pass", "to": "end"}]}


def prepare(base, agent):
    project = os.path.join(base, "project")
    flows = os.path.join(project, ".alta", "factory", "workflows", "release")
    os.makedirs(flows)
    subprocess.run(["git", "init", "-q"], cwd=project, check=True)
    subprocess.run(["git", "-c", "user.name=smoke", "-c", "user.email=smoke@example.invalid", "commit", "-q", "--allow-empty", "-m", "init"],
                   cwd=project, check=True)
    # In a worktree of its own: only a run that has one can be continued, and its preview is a step.
    workflow = {
        "version": 2, "displayName": "Release check", "worktree": True,
        "layout": {"start": [0, 0], "changes": [300, 0], "approval": [600, 90], "end": [900, 90]},
        "blocks": [{"id": "changes", "type": "command", "command": "git log --oneline -1"},
                   {"id": "approval", "type": "wait", "ports": ["approve", "reject"], "prompt": "Approve the release of **these changes**?"}],
        "connections": [{"from": "start", "port": "next", "to": "changes"}, {"from": "changes", "port": "pass", "to": "approval"},
                        {"from": "approval", "port": "approve", "to": "end"}, {"from": "approval", "port": "reject", "to": "end"}]}
    with open(os.path.join(flows, "workflow.json"), "w") as f:
        json.dump(workflow, f, indent=2)
    future = os.path.join(os.path.dirname(flows), "unsupported")
    os.makedirs(future)
    with open(os.path.join(future, "workflow.json"), "w") as f:
        json.dump({"version": 99, "blocks": {"futureField": True}}, f)
    # An agent preset the palette offers.
    os.makedirs(os.path.join(project, ".alta", "factory", "agents"))
    with open(os.path.join(project, ".alta", "factory", "agents", "check.md"), "w") as f:
        f.write("---\ndisplayName: Check\ndescription: Checks the release notes.\nports: pass, rework\n---\nCheck the release notes against the commits.\n")
    # A workflow that works in a further repository as well, whose folder the start dialog asks for.
    library = os.path.join(base, "library")
    subprocess.run(["git", "init", "-q", "--bare", "-b", "main", library + ".git"], check=True)
    subprocess.run(["git", "init", "-q", "-b", "main", library], check=True)
    subprocess.run(["git", "-c", "user.name=smoke", "-c", "user.email=smoke@example.invalid", "commit", "-q", "--allow-empty", "-m", "library"], cwd=library, check=True)
    subprocess.run(["git", "remote", "add", "origin", library + ".git"], cwd=library, check=True)
    subprocess.run(["git", "push", "-q", "origin", "main"], cwd=library, check=True)
    os.makedirs(os.path.join(project, ".alta", "factory", "workflows", "relay"))
    with open(os.path.join(project, ".alta", "factory", "workflows", "relay", "workflow.json"), "w") as f:
        json.dump(RELAY, f, indent=2)
    os.makedirs(os.path.join(project, ".alta", "factory", "workflows", "rework"))
    with open(os.path.join(project, ".alta", "factory", "workflows", "rework", "workflow.json"), "w") as f:
        json.dump(REWORK, f, indent=2)
    os.makedirs(os.path.join(project, ".alta", "factory", "workflows", "pause"))
    with open(os.path.join(project, ".alta", "factory", "workflows", "pause", "workflow.json"), "w") as f:
        json.dump(pause_workflow(os.path.join(base, "signals")), f, indent=2)
    os.makedirs(os.path.join(project, ".alta", "factory", "workflows", "repos"))
    with open(os.path.join(project, ".alta", "factory", "workflows", "repos", "workflow.json"), "w") as f:
        json.dump(REPOS, f, indent=2)
    os.makedirs(os.path.join(project, ".alta", "factory", "workflows", "publish"))
    with open(os.path.join(project, ".alta", "factory", "workflows", "publish", "workflow.json"), "w") as f:
        json.dump(PUBLISH, f, indent=2)
    # The tour a decision shows, with a picture of the repository: one pixel.
    with open(os.path.join(project, "pixel.png"), "wb") as f:
        f.write(base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="))
    with open(os.path.join(project, "tour.md"), "w") as f:
        f.write("# The 1.2.0 tour\n\n![One pixel](pixel.png)\n\nWhat is **new**.\n")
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

    # Claude Code signs in through the claude CLI: the profile names the provider, and holds no credential.
    config = '[providers.claude-code]\ntype = "claude-code"\n' if args.agent else ""
    config += '[providers.factory-worker]\ntype = "factory-worker"\nmodel = "worker"\n'
    instance = Instance(args.alta, lambda base: prepare(base, args.agent), config, args.keep)
    with instance:
        run_steps(instance.window, instance.project, args.agent)

    for status, name, detail in results:
        print(f"{status:5}  {name}" + (f"  — {detail}" if detail else ""))
    if args.keep:
        print("Kept " + instance.base)
    sys.exit(1 if any(status == "FAIL" for status, _, _ in results) else 0)


SELECT = """(name) => { const select = document.querySelector('.ff-dialog select');
    Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(select, name);
    select.dispatchEvent(new Event('change', {bubbles: true})); return select.value === name; }"""

TYPE = """(selector, text) => { const area = document.querySelector(selector);
    Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(area, text);
    area.dispatchEvent(new Event('input', {bubbles: true})); return true; }"""


def run_steps(window, project, agent):
    def opens():
        open_canvas(window, project)
        window.until("() => document.querySelector('.ff-app').innerText.includes('Release check · release')", "the editor lists the workflow")

    def theme_and_history():
        window.until("() => !!document.querySelector('.ff-node')", "editor cards")
        window.eval("""() => {
            window.openFactory = document.querySelector('.ff-app');
            window.historyButton = action => openFactory.querySelector('.react-flow__controls button[aria-label="'+action+'"]');
            return true;
        }""")
        colors = []
        for mode in ("light", "dark", "light"):
            window.alta("settings", "set", "appearance.theme", mode)
            window.until(f"""() => document.documentElement.dataset.theme === '{mode}' &&
                openFactory === document.querySelector('.ff-app') && getComputedStyle(openFactory).colorScheme === '{mode}'""", "live " + mode)
            colors.append(window.eval("""() => {
                const s = getComputedStyle(openFactory.querySelector('.ff-node'));
                return [s.backgroundColor, s.color];
            }"""))
        assert colors[0] == colors[2] and all(a != b for a,b in zip(colors[0], colors[1])), colors
        assert window.eval("() => historyButton('Undo').disabled && historyButton('Redo').disabled")
        # Manual zoom survives a change in the space available to the board.
        window.eval("() => { document.querySelector('.react-flow__controls-zoomin').click(); return true; }")
        time.sleep(.35)
        viewport = "() => document.querySelector('.react-flow__viewport').style.transform"
        manual = window.eval(viewport)
        for hidden in ("true", "false"):
            window.eval("""() => { document.querySelector('.ff-bar button[aria-label="Inspector"]').click(); return true; }""")
            window.until(f"() => !document.querySelector('.ff-panel') === {hidden}", "toggle inspector")
            assert window.eval(viewport) == manual, "resizing the board reset a manual viewport"
        click(window, ".ff-layouts button", "Vertical")
        window.until("() => !historyButton('Undo').disabled", "undo enabled")
        assert window.eval("""() => {
            const tools = openFactory.querySelectorAll('.react-flow__controls button svg[fill="none"]');
            const style = action => getComputedStyle(historyButton(action).querySelector('svg'));
            return tools.length >= 5 && [...tools].every(svg => getComputedStyle(svg).fill === 'none')
                && Number(style('Undo').opacity) > Number(style('Redo').opacity);
        }"""), "editor tools keep their outlines and distinguish disabled actions"
        window.eval("() => { historyButton('Undo').click(); return true; }")
        window.until("() => !document.querySelector('.ff-unsaved') && !historyButton('Redo').disabled", "undo restores clean state")
        window.eval("() => { historyButton('Redo').click(); return true; }")
        window.until("() => !!document.querySelector('.ff-unsaved')", "redo layout")
        for redo in ("false", "true"):
            window.eval(f"""() => {{ openFactory.dispatchEvent(new KeyboardEvent('keydown', {{key:'z',ctrlKey:true,shiftKey:{redo},bubbles:true}})); return true; }}""")
            window.until(f"() => !!document.querySelector('.ff-unsaved') === {redo}", "keyboard history")
        click(window, ".ff-app button", "Discard")
        window.until("() => historyButton('Undo')?.disabled && historyButton('Redo')?.disabled", "discard clears history")

    def protects_formats():
        choose = SELECT.replace(".ff-dialog select", ".ff-bar select")
        window.until(f"() => ({choose})('unsupported')", "select unsupported workflow")
        schema = next(r['result'] for r in window.alta('factory', 'schema') if r.get('type') == 'factory.schema')
        versions = ', '.join(map(str, schema['readable']))
        window.until(f"""() => document.querySelector('.ff-read-only pre')?.textContent.includes('futureField')
            && document.querySelector('.ff-read-only').innerText.includes('Unknown format.')
            && /format versions? {versions}[.]/.test(document.querySelector('.ff-read-only').innerText)
            && !document.querySelector('.ff-board, .ff-panel')
            && ![...document.querySelectorAll('.ff-bar button')].some(b => ['Save','Run'].includes(b.textContent.trim()))""",
            "source without editing actions")
        window.until(f"() => ({choose})('release')", "return to format 2")

    def chooses_decision_mode():
        # This is an editor test: never start a delegated agent or change a saved approval.
        card = ".react-flow__node[data-id=approval]"
        window.until(f"""() => {{
            const node = document.querySelector('{card}');
            if (!node) return false;
            node.click(); return true;
        }}""", "select the human decision")
        mode = SELECT.replace('.ff-dialog select', '.ff-panel select[aria-label="Decision mode"]')
        port = SELECT.replace('.ff-dialog select', '.ff-panel select[aria-label="Skip to port"]')
        window.until("""() => document.querySelector('.ff-panel select[aria-label="Decision mode"]')?.value === 'manual'""", "manual by default")
        window.eval(f"() => ({mode})('agent')")
        window.until(f"""() => document.querySelector('{card} .ff-mode-agent')?.textContent === 'Agent'
            && document.querySelector('{card}').innerText.includes('Human decision')
            && document.querySelector('.ff-panel').innerText.includes('Acceptance instructions')""", "agent badge and criteria")
        window.eval(f"() => ({mode})('skip')")
        window.until("""() => document.querySelector('.ff-panel select[aria-label="Skip to port"]')?.value === ''
            && !!document.querySelector('.ff-panel [role=alert]')""", "skip has no implicit approval")
        window.eval(f"() => ({port})('reject')")
        window.until(f"() => document.querySelector('{card} .ff-mode-skip')?.textContent === 'Skip → reject'", "explicit skip badge")
        window.eval(f"() => ({mode})('manual')")
        window.until(f"() => !document.querySelector('{card} .ff-mode') && document.querySelector('{card} .ff-outputs')?.innerText.includes('approve')", "manual again")
        window.eval(f"() => ({CLICK})('.ff-bar button', 'Discard')")
        window.eval("() => { document.querySelector('.react-flow__pane')?.dispatchEvent(new MouseEvent('click', {bubbles: true})); return true; }")

    def arranges_blocks():
        window.until("() => document.querySelector('.react-flow__node[data-id=approval] .ff-outputs')?.innerText.includes('reject')", "the decision shows its outputs")
        for mode, axis in (("Vertical", "top"), ("Horizontal", "left"), ("Compact", "left")):
            click(window, ".ff-layouts button", mode)
            window.until("() => { const at = id => document.querySelector('.react-flow__node[data-id=' + id + ']').getBoundingClientRect();"
                         f" return at('approval').{axis} > at('changes').{axis}; }}", mode + " placement")
        window.eval("() => { document.querySelector('.react-flow__edge').dispatchEvent(new MouseEvent('mouseover', {bubbles:true})); return true; }")
        window.until("() => !!document.querySelector('.ff-ptag:not(.ff-ptag-open)')", "hover shows the port name")
        assert window.eval("""() => [...document.querySelectorAll('.react-flow__node, .react-flow__edge-path')]
            .every(el => getComputedStyle(el).opacity === '1')"""), "hover dimmed the board"
        window.eval("() => { document.querySelector('.react-flow__edge').dispatchEvent(new MouseEvent('mouseout', {bubbles:true})); return true; }")
        handle = ".react-flow__node[data-id=start] .react-flow__handle.source"
        assert window.eval(f"""() => document.querySelector('.ff-attach-hint')?.innerText.includes('Right-click')
            && document.querySelector('{handle}').title.includes('Drag this handle')"""), "the legend and handle explain how to move connections"
        for side, expected in (("bottom", "bottom"), ("", "right")):
            window.eval(f"""() => {{ document.querySelector('{handle}').dispatchEvent(new MouseEvent('contextmenu', {{bubbles:true}})); return true; }}""")
            window.until("() => !!document.querySelector('.ff-sides select')", "the output side menu")
            window.eval(f"""() => {{ const s = document.querySelector('.ff-sides select');
                Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, '{side}');
                s.dispatchEvent(new Event('change', {{bubbles:true}})); return true; }}""")
            window.until(f"() => !!document.querySelector('{handle}.react-flow__handle-{expected}')", "the output moves to " + expected)
        click(window, ".ff-app button", "Discard")

    def styles_block():
        window.until("() => !document.querySelector('.ff-unsaved')", "clean editor")
        window.eval("""() => {
            window.card = () => document.querySelector('.react-flow__node[data-id=changes]');
            card().click(); return true;
        }""")
        window.until("() => !!card().querySelector('.react-flow__resize-control.top.left.handle')", "resize corners", 5)
        window.eval("""() => {
            document.querySelector('.ff-appearance').open = true;
            const input = document.querySelector('.ff-appearance input');
            Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, 'Review release');
            input.dispatchEvent(new Event('input', {bubbles:true}));
            return true;
        }""")
        window.eval(f"() => ({TYPE})('.ff-appearance textarea', 'Check the latest commit.')")
        assert window.eval("""() => document.querySelector('.ff-appearance textarea').dispatchEvent(
            new KeyboardEvent('keydown', {key:'z', metaKey:true, bubbles:true, cancelable:true}))"""), "text fields keep native undo"
        for title in ("Violet", "video"):
            window.eval(f"""() => {{ document.querySelector('.ff-appearance button[title="{title}"]').click(); return true; }}""")
        window.eval("""() => {
            const grip = card().querySelector('.react-flow__resize-control.top.left.handle');
            const r = grip.getBoundingClientRect();
            const before = card().getBoundingClientRect();
            window.rightBefore = before.right;
            const drag = (target, type, delta) => target.dispatchEvent(new MouseEvent(type, {view:window, bubbles:true,
                cancelable:true, clientX:r.left+4+delta, clientY:r.top+4+delta, buttons:type==='mouseup'?0:1}));
            drag(grip, 'mousedown', 0);
            drag(window, 'mousemove', -20);
            drag(window, 'mousemove', -45);
            drag(window, 'mouseup', -45);
            return true;
        }""")
        window.until("""() => card().offsetWidth > 240 && card().offsetHeight > 120 &&
            Math.abs(card().getBoundingClientRect().right-rightBefore)<2 &&
            card().querySelector('.ff-violet .ff-description')?.innerText === 'Check the latest commit.'""", "resize from top left", 5)
        window.eval("() => { historyButton('Undo').click(); return true; }")
        window.until("() => card().offsetWidth === 230 && card().querySelector('strong').innerText === 'Review release'", "one undo per resize")
        window.eval("() => { historyButton('Redo').click(); return true; }")
        window.until("() => card().offsetWidth > 240", "redo resize")
        click(window, ".ff-bar button", "Save")
        window.until("() => !document.querySelector('.ff-unsaved')", "saved appearance")
        with open(os.path.join(project, ".alta", "factory", "workflows", "release", "workflow.json")) as stream:
            block = json.load(stream)["blocks"][0]
        assert block["id"] == "changes" and block["label"] == "Review release" and block["appearance"]["icon"] == "video", block
        window.eval("() => { card().click(); return true; }")
        click(window, ".ff-appearance button", "Reset appearance")
        window.until("() => card().offsetWidth === 230 && card().querySelector('strong').innerText === 'changes'", "automatic size and title")
        click(window, ".ff-bar button", "Discard")
        window.until("() => card().offsetWidth > 240 && card().querySelector('strong').innerText === 'Review release'", "reload appearance")
        window.eval("() => { card().click(); return true; }")
        window.until("() => !!document.querySelector('.ff-appearance')", "appearance inspector")
        window.eval("() => { document.querySelector('.ff-appearance').open = true; return true; }")
        click(window, ".ff-appearance button", "Reset appearance")
        click(window, ".ff-bar button", "Save")
        window.until("() => !document.querySelector('.ff-unsaved')", "reset saved")

    def shares_the_keyboard():
        # The prompt of CodeAlta is a textbox React Flow does not know as a field; a stand-in for it is there in every
        # build, whatever tab is beside the canvas.
        window.until("() => !document.querySelector('.ff-unsaved') && !!document.querySelector('.react-flow__node[data-id=changes]')", "clean editor")
        window.eval("""() => {
            const prompt = document.body.appendChild(Object.assign(document.createElement('div'), {id: 'smoke-prompt', tabIndex: 0}));
            prompt.setAttribute('role', 'textbox');
            // True when nothing took the key.
            window.typeKey = (target, type, key) => target.dispatchEvent(new KeyboardEvent(type, {key, code: {' ': 'Space', Shift: 'ShiftLeft'}[key] ?? key,
                shiftKey: key === 'Shift' && type === 'keydown', bubbles: true, cancelable: true}));
            window.boardBlock = () => document.querySelector('.react-flow__node[data-id=changes]');
            boardBlock().click(); return true;
        }""")
        prompt, board = "document.querySelector('#smoke-prompt')", "document.querySelector('.ff-board')"
        framing = "document.querySelector('.ff-board .react-flow__pane').classList.contains('selection')"
        window.until("() => boardBlock().classList.contains('selected')", "the block is selected")
        window.eval(f"() => {{ {prompt}.focus(); return true; }}")
        time.sleep(.2)
        for key in (" ", "Backspace"):
            assert window.eval(f"() => {{ const free = typeKey({prompt}, 'keydown', '{key}'); typeKey({prompt}, 'keyup', '{key}'); return free; }}"), f"the board took {key!r} from the prompt"
        time.sleep(.2)
        assert window.eval("() => !!boardBlock()"), "Backspace in the prompt deleted the selected block"
        # Shift with a frame marks blocks, also right after typing in the prompt.
        window.eval(f"() => {{ typeKey({prompt}, 'keydown', 'Shift'); return true; }}")
        window.until(f"() => {framing}", "Shift held in the prompt draws a frame on the board", 5)
        window.eval(f"() => {{ typeKey({prompt}, 'keyup', 'Shift'); {prompt}.blur(); return true; }}")
        window.until(f"() => !{framing}", "Shift let go in the prompt", 5)
        # A key that goes down on the board and up in the prompt is up, as with a capital letter typed on the board.
        window.eval(f"() => {{ typeKey({board}, 'keydown', 'Shift'); return true; }}")
        window.until(f"() => {framing}", "Shift held on the board", 5)
        window.eval(f"() => {{ {prompt}.focus(); return true; }}")
        time.sleep(.2)
        window.eval(f"() => {{ typeKey({prompt}, 'keyup', 'Shift'); {prompt}.blur(); return true; }}")
        window.until(f"() => !{framing}", "Shift pressed on the board and let go in the prompt is up", 5)
        window.eval(f"() => {{ {prompt}.remove(); typeKey({board}, 'keydown', 'Backspace'); typeKey({board}, 'keyup', 'Backspace'); return true; }}")
        window.until("() => !boardBlock() && !!document.querySelector('.ff-unsaved')", "Backspace on the board deletes the selected block", 5)
        click(window, ".ff-app button", "Discard")
        window.until("() => !!boardBlock() && !document.querySelector('.ff-unsaved')", "the block is back")

    def edits_lines():
        # Synthetic DOM events have no OS pointer to capture. Dispatch move/up to the
        # board ourselves; only the browser's capture call is replaced for this test.
        window.until("() => !document.querySelector('.ff-unsaved') && !!document.querySelector('.react-flow__edge-interaction')", "clean editor")
        window.eval("""() => {
            window.lineTest = (action, dy = 0) => {
                const board = document.querySelector('.ff-board');
                const line = document.querySelector('.react-flow__edge[data-id="start|next|changes"] .react-flow__edge-interaction');
                const r = line.getBoundingClientRect();
                if (action === 'down') {
                    window.lineOrigin = [r.left + r.width/2, r.top + r.height/2];
                    board.setPointerCapture = () => {};
                }
                const target = action === 'down' ? line : board;
                target.dispatchEvent(new PointerEvent('pointer'+action, {bubbles:true, cancelable:true, pointerId:42, isPrimary:true,
                    clientX:window.lineOrigin[0], clientY:window.lineOrigin[1]+dy, button:0, buttons:action==='up'?0:1}));
                delete board.setPointerCapture;
                return true;
            };
            return true;
        }""")
        # Pick the short first leg by its screen position, not by dispatching to a
        # preselected edge. Check that the actual output follows and the input stays.
        window.eval("""() => {
            const board = document.querySelector('.ff-board');
            const source = document.querySelector('.react-flow__node[data-id=changes] .source[data-handleid=pass]');
            const target = document.querySelector('.react-flow__node[data-id=approval] .target');
            const a = source.getBoundingClientRect(), b = target.getBoundingClientRect();
            const x = (a.left+a.width/2)*.75 + (b.left+b.width/2)*.25, y = a.top+a.height/2;
            // Below 50% the anchor can reach the 12-unit corner margin before the pointer moves 10 px.
            const zoom = a.height / source.offsetHeight;
            window.portTravel = Math.min(10, (parseFloat(source.style.top) - 12) * zoom);
            window.portMotion = () => [source.getBoundingClientRect().top-a.top, target.getBoundingClientRect().top-b.top];
            board.setPointerCapture = () => {};
            document.elementFromPoint(x,y).dispatchEvent(new PointerEvent('pointerdown', {bubbles:true, cancelable:true,
                pointerId:43, isPrimary:true, clientX:x, clientY:y, button:0, buttons:1}));
            delete board.setPointerCapture;
            board.dispatchEvent(new PointerEvent('pointermove', {bubbles:true, pointerId:43, isPrimary:true,
                clientX:x, clientY:y-10, buttons:1}));
            return true;
        }""")
        window.until("() => portTravel > 0 && Math.abs(portMotion()[0]+portTravel)<1 && Math.abs(portMotion()[1])<1", "only the source follows its short leg", 5)
        window.eval("() => { document.dispatchEvent(new KeyboardEvent('keydown', {key:'Escape', bubbles:true})); return true; }")
        window.until("() => Math.abs(portMotion()[0])<1", "Escape restores the port", 5)
        for zoom in ("zoomin", "zoomout"):
            window.eval(f"() => {{ document.querySelector('.react-flow__controls-{zoom}').click(); return true; }}")
            time.sleep(.35)
            window.eval("() => lineTest('down')")
            window.eval("() => lineTest('move', 90)")
            window.until("""() => document.querySelector('.react-flow__edge[data-id="start|next|changes"] .react-flow__edge-path')
                ?.getAttribute('d').includes('Q')""", "moving beyond the card adds bends", 5)
            window.eval("() => lineTest('move', 0)")
            window.until("""() => !document.querySelector('.react-flow__edge[data-id="start|next|changes"] .react-flow__edge-path')
                ?.getAttribute('d').includes('Q')""", "returning straightens the line", 5)
            window.eval("() => lineTest('move', 20)")
            window.until("() => !!document.querySelector('.ff-line-tools')", "segment grip during preview", 5)
            assert window.eval("() => !document.querySelector('.ff-unsaved')"), "a preview must not change the draft"
            window.eval("() => { document.dispatchEvent(new KeyboardEvent('keydown', {key:'Escape', bubbles:true})); return true; }")
            window.until("() => !document.querySelector('.ff-line-tools') && !document.querySelector('.ff-unsaved')", "Escape cancels preview", 5)
        window.eval("() => lineTest('down')")
        window.eval("() => lineTest('move', 20)")
        window.eval("() => lineTest('up', 20)")
        window.until("() => !!document.querySelector('.ff-unsaved')", "release commits the line", 5)
        click(window, ".ff-bar button", "Save")
        window.until("() => !document.querySelector('.ff-unsaved')", "the line is saved", 10)
        file = os.path.join(project, ".alta", "factory", "workflows", "release", "workflow.json")
        with open(file) as stream:
            c = json.load(stream)["connections"][0]
        assert c["fromSide"] == "right" and c["fromOffset"] != .5, c
        # Explicit arrangement releases even a pinned offset on an already horizontal line.
        click(window, ".ff-layouts button", "Compact")
        window.until("""() => {
            const h = document.querySelector('.react-flow__node[data-id=start] .react-flow__handle-right.source');
            return h && Math.abs(parseFloat(h.style.top) - h.closest('.ff-node').offsetHeight / 2) < 1;
        }""", "Compact resets manual attachment positions", 5)
        window.eval("() => { historyButton('Undo').click(); return true; }")
        window.until("""() => {
            const h = document.querySelector('.react-flow__node[data-id=start] .react-flow__handle-right.source');
            return !document.querySelector('.ff-unsaved') && Math.abs(parseFloat(h.style.top) - h.closest('.ff-node').offsetHeight / 2) > 1;
        }""", "undo brings back the saved manual route")
        # Discard another layout to force a reload from the saved workflow.
        click(window, ".ff-layouts button", "Vertical")
        click(window, ".ff-bar button", "Discard")
        window.until("""() => {
            const h = document.querySelector('.react-flow__node[data-id=start] .react-flow__handle-right.source');
            return h && parseFloat(h.style.top) > h.closest('.ff-node').offsetHeight / 2 + 5;
        }""", "the saved handle offset survives a reload", 10)
        window.eval("""() => {const edge = document.querySelector('.react-flow__edge[data-id="start|next|changes"]');
            edge.focus(); edge.dispatchEvent(new KeyboardEvent('keydown', {key:'ArrowUp', bubbles:true, cancelable:true})); return true;}""")
        window.until("() => !!document.querySelector('.ff-line-tools') && !!document.querySelector('.ff-unsaved')", "keyboard moves a segment", 5)
        window.eval("""() => {document.querySelector('.react-flow__edge[data-id="start|next|changes"]').dispatchEvent(
            new MouseEvent('contextmenu', {bubbles:true})); return true;}""")
        click(window, ".ff-sides button", "Reset route")
        click(window, ".ff-bar button", "Save")
        window.until("() => !document.querySelector('.ff-unsaved')", "reset is saved")
        with open(file) as stream:
            assert set(json.load(stream)["connections"][0]) == {"from", "to", "port"}

    def moves_handles():
        # Move the input around the same card without changing its logical edge.
        window.eval("""() => {
            const board = document.querySelector('.ff-board');
            const card = id => document.querySelector('.react-flow__node[data-id='+id+']');
            window.dragDot = (selector, id, u, v) => {
                const h = document.querySelector(selector);
                const r = h.getBoundingClientRect(), box = card(id).getBoundingClientRect();
                const send = (target, type, x, y) => target.dispatchEvent(new PointerEvent(type, {
                    bubbles:true, cancelable:true, pointerId:44, isPrimary:true, button:0, buttons:type==='pointerup'?0:1,
                    clientX:x, clientY:y}));
                board.setPointerCapture = () => {};
                send(h,'pointerdown',r.x+r.width/2,r.y+r.height/2);
                delete board.setPointerCapture;
                const x=box.x+box.width*u, y=box.y+box.height*v;
                send(board,'pointermove',x,y);
                window.dropDot = () => {
                    const current = card(id).getBoundingClientRect();
                    send(board,'pointerup',x,y);
                    return Math.abs(current.x - box.x) < 1 && Math.abs(current.y - box.y) < 1;
                };
                return true;
            };
            return true;
        }""")
        handle = ".react-flow__node[data-id=approval] .target"
        board_top = "() => document.querySelector('.ff-board').getBoundingClientRect().top"
        clean_top = window.eval(board_top)
        for side, u, v in (("bottom", .6, 1), ("left", 0, .35)):
            window.eval(f"() => dragDot('{handle}', 'approval', {u}, {v})")
            window.until(f"() => !!document.querySelector('{handle}.react-flow__handle-{side}')", "input preview on " + side, 5)
            assert window.eval("() => dropDot()"), "viewport moved during a handle drag"
            assert window.eval(board_top) == clean_top, "unsaved controls shifted the board"
        click(window, ".ff-bar button", "Save")
        window.until("() => !document.querySelector('.ff-unsaved')", "the new input position is saved")
        with open(os.path.join(project, ".alta", "factory", "workflows", "release", "workflow.json")) as stream:
            edges = json.load(stream)["connections"]
        c = next(c for c in edges if c["from"] == "changes")
        assert len(edges) == 4 and c["port"] == "pass" and c["to"] == "approval" and c["toSide"] == "left" and abs(c["toOffset"]-.35)<.03, c
        # Fit must make every card visible without hiding the inspector on narrow boards.
        window.eval("() => { document.querySelector('.react-flow__controls-fitview').click(); return true; }")
        window.until("""() => {
            const box = document.querySelector('.ff-board').getBoundingClientRect();
            return !!document.querySelector('.ff-panel') && [...document.querySelectorAll('.react-flow__node')].every(node => {
                const r = node.getBoundingClientRect();
                return r.left >= box.left && r.right <= box.right && r.top >= box.top && r.bottom <= box.bottom;
            });
        }""", "all cards fit with inspector open", 5)
        window.until("""() => { const end = document.querySelector('.react-flow__node[data-id=end]');
            const r = end.getBoundingClientRect();
            return end.contains(document.elementFromPoint(r.x + r.width/2, r.y + r.height/2)); }""", "End is visible for the drop", 5)
        window.eval(f"() => dragDot('{handle}', 'end', .5, .5)")
        window.until("""() => !!document.querySelector('.react-flow__edge[data-id="changes|pass|end"]')""", "preview redirects to another card", 5)
        window.eval("() => dropDot()")
        window.until("() => !!document.querySelector('.ff-unsaved')", "drop redirects the line", 5)
        click(window, ".ff-app button", "Discard")

    def starts_a_run(task=TASK):
        click(window, ".ff-seg button", "Runs")
        click(window, ".ff-app button", "New run")
        window.until("() => !!document.querySelector('.ff-dialog')", "the start dialog")
        assert window.eval("() => !document.querySelector('[aria-modal=\"true\"]')"), "the start dialog is modal and holds the window"
        window.until(f"() => ({SELECT})('release')", "the workflow release is chosen")
        window.eval(f"() => ({TYPE})('.ff-dialog textarea', {json.dumps(task)})")
        click(window, ".ff-dialog-foot button", "Start run")
        window.until("() => !document.querySelector('.ff-dialog')", "the dialog closes")

    def drawn(what):
        """A step that opens the preview of a run: it moves and reads tokens, points and masses, and the board fits as the
        preview opens and ends. All of that needs frames, so the step runs with the page drawn (Window.in_front) and fails
        with "the page is hidden" when it is covered meanwhile, instead of on what it reads."""
        def wrap(step):
            def run():
                with window.in_front(what):
                    return step()
            return run
        return wrap

    @drawn("the view Manipulate of the waiting run")
    def previews_continuing():
        # The view Manipulate of the run that waits, before it is decided: the band and the token, what Apply does before and
        # after the token is moved (the workflow release has no way back, so no counter to count anew in this run), the token moved by
        # the pointer onto a point and back by the list "Go on at", released beside a point and put there, released far from
        # every point and put nowhere, a token added and taken away, and Escape gives the run
        # back as it was, with the focus on the button that opened the preview. Any error in the console fails the step it
        # came in: on 2026-12-15 the board threw a ReferenceError as soon as a token was moved, and nothing else renders it.
        known = len(window.console_errors())

        def sees(condition, what, seconds=30):
            try:
                window.until(condition, what, seconds)
            except AssertionError as failure:
                # What the run showed instead: its head, and the tokens and points of the board.
                shown_then = window.eval("""() => [document.querySelector('.ff-detail-head')?.innerText.replace(/\\s+/g, ' '),
                    [...document.querySelectorAll('.ff-board .ff-mass, .ff-point')].map(t => t.getAttribute('class') + (t.dataset.place ? '@' + t.dataset.place : '')).join(' / '),
                    document.querySelector('.ff-preview-band .ff-preview-why')?.innerText, document.querySelector('.ff-entries')?.innerText]""")
                raise AssertionError(f"{failure}; the canvas showed: {json.dumps(shown_then)[:600]}") from None
            finally:
                errors = window.console_errors()[known:]
                if errors:
                    raise AssertionError(f"the console holds an error at: {what}: " + " | ".join(errors)[:600])

        entries = "[...document.querySelectorAll('.ff-entries .ff-entry-name')].map(e => e.textContent.trim()).sort().join(', ')"
        def goes_on_at(*places):
            return f"() => ({PREVIEW_READ})() && {entries} === {json.dumps(', '.join(sorted(places)))}"
        sees("() => !!document.querySelector('[data-continue=\"head\"]') && !!document.querySelector('.ff-board .ff-mass-waiting[data-mass=\"round\"]')",
             "the run waits at approval, with Manipulate… in its head", 45)
        assert window.eval("() => document.querySelector('[data-continue=\"head\"]').textContent.trim()") == "Manipulate…", "a run that stands offers to manipulate it, not to continue"
        # A click of a person gives the button the focus, which the view gives back when it ends. The view of a run that
        # stands opens with its token to move: the points show without a further click.
        window.eval("() => { const b = document.querySelector('[data-continue=\"head\"]'); b.focus(); b.click(); return true; }")
        sees(f"() => ({PREVIEW_READ})() && !!document.querySelector('.ff-preview-band h2') && !!document.querySelector('.ff-board-preview .ff-mass-waiting[data-mass=\"before\"]')"
             " && !!document.querySelector('.ff-entries-none')", "the band of the preview, and the token where the run stood")
        # The band says what Apply does: nothing, while nothing is asked, and Apply is off.
        effect = """() => { const says = document.querySelector('.ff-preview-band .ff-preview-says'), apply = [...document.querySelectorAll('.ff-preview-band button')].find(b => b.textContent.trim() === 'Apply');
            return {title: document.querySelector('.ff-preview-band h2')?.textContent.trim(), effect: says?.dataset.effect, line: says?.textContent.trim(), apply: apply ? !apply.disabled : null}; }"""
        def says(expected, what):
            sees(f"() => ({PREVIEW_READ})() && JSON.stringify(({effect})()) === {json.dumps(json.dumps(expected, separators=(',', ':'), ensure_ascii=False))}", what)
        says({"title": "Manipulate – nothing changes yet", "effect": "none", "line": "Nothing changed.", "apply": False}, "the band says that nothing changed, with Apply off")
        sees("() => document.querySelectorAll('.ff-point').length >= 3 && !!document.querySelector('[data-place=\"approval\"]')"
             " && [...document.querySelectorAll('.ff-preview-band button[aria-pressed=\"true\"]')].some(b => b.textContent.trim() === 'Move token')",
             "the points of the connections, with Move token on in the band")
        drag(window, '.ff-mass[data-place="approval"]', '.ff-point-end[data-point="changes"]', "the token dragged before changes")
        sees(goes_on_at("before changes"), 'the list "Go on at" follows the token moved before changes')
        says({"title": "Manipulate – nothing changes yet", "effect": "new", "line": "A new run takes over in this worktree. This run ends as continued.", "apply": True},
             "the band says that a new run takes over once the token is moved, with Apply on")

        def back_to_approval():
            window.until("""() => { const s = document.querySelector('.ff-entries select'); if (!s) return false;
                Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, 'approval');
                s.dispatchEvent(new Event('change', {bubbles: true})); return true; }""", 'the list "Go on at" of the token', 20)
            sees(goes_on_at("before approval"), 'the token moved back before approval by the list "Go on at"')
        back_to_approval()
        # Held beside the point before changes, outside its box and within its reach (REACH in line-gesture.js), as the page
        # measures it: the point is meant, and the mass a token there would be reaches out for the drop at the pointer;
        # released there, the token goes on before changes.
        press(window, '.ff-mass[data-place="approval"]', "the token pressed")
        move(window, '.ff-point-end[data-point="changes"]', "the token held beside the point before changes", (14, 20))
        beside = window.eval("""() => { const at = factoryPointer.where(), box = document.querySelector('.ff-point-end[data-point="changes"]').getBoundingClientRect();
            return {outside: at.x < box.left || at.x > box.right || at.y < box.top || at.y > box.bottom,
                distance: Math.hypot(at.x - (box.left + box.width / 2), at.y - (box.top + box.height / 2))}; }""")
        assert beside["outside"] and beside["distance"] <= 40, f"the pointer is not beside the point before changes, within its reach: {beside}"
        sees("() => !!document.querySelector('.ff-point-over[data-point=\"changes\"]') && !!document.querySelector('.ff-masses [data-reach=\"before\"]')"
             " && !!document.querySelector('.ff-mass-drop circle') && !!document.querySelector('.ff-mass-dragged[data-place=\"approval\"]')",
             "the point before changes reaches out for the token held beside it", 10)
        # What is held merges and glows by the CSS filter of the SVG of its layer, as the masses do (mass.js), and the mass
        # dragged lies in a layer without one; nothing inside them has a filter of its own.
        layers = window.eval("""() => [...document.querySelectorAll('.ff-board .ff-masses')].map(layer => ({
            held: layer.classList.contains('ff-masses-held'), dragged: !!layer.querySelector('.ff-mass-dragged'),
            filter: /url\\(["']?#[^"')]+["']?\\)/.test(layer.style.filter), inside: !!layer.querySelector('[filter]')}))""")
        assert any(layer["held"] and layer["filter"] for layer in layers) and all(layer["filter"] != layer["dragged"] and not layer["inside"] for layer in layers), \
            f"the layers of masses do not take their filter as the CSS filter of their SVG, or the mass dragged takes one: {layers}"
        release(window)
        sees(goes_on_at("before changes"), "the token released beside the point before changes goes on there")
        back_to_approval()
        # Held and released far from every point, on the board the mass was taken on: nothing is meant, and nothing is
        # put, so that the preview is not asked again (it would read, and the board says so at once).
        press(window, '.ff-mass[data-place="approval"]', "the token pressed")
        move(window, '.react-flow__node[data-id="start"]', "the token held far from every point")
        far = window.eval("""() => { const at = factoryPointer.where(), mass = document.querySelector('.ff-mass[data-place="approval"]');
            const centres = [...document.querySelectorAll('.ff-point')].map(p => { const box = p.getBoundingClientRect(); return [box.left + box.width / 2, box.top + box.height / 2]; });
            return {board: document.elementFromPoint(at.x, at.y)?.closest('.react-flow') === mass.closest('.react-flow'),
                nearest: Math.min(...centres.map(([x, y]) => Math.hypot(x - at.x, y - at.y)))}; }""")
        assert far["board"] and far["nearest"] > 40, f"the pointer is not on the board the token was taken on, farther than the reach from every point: {far}"
        sees("() => !!document.querySelector('.ff-mass-drop circle') && !document.querySelector('.ff-point-over, .ff-masses [data-reach]')",
             "no point reaches out for the token held far from every point", 10)
        release(window)
        asked = window.eval("() => ({reading: !!document.querySelector('.ff-board-reading'), busy: document.querySelector('.ff-continue-panel')?.getAttribute('aria-busy')})")
        assert asked == {"reading": False, "busy": "false"}, f"the token released far from every point asked for a preview: {asked}"
        sees(f"() => !document.querySelector('.ff-mass-drop') && ({goes_on_at('before approval')})()", "the token released far from every point stays where it was")
        click(window, ".ff-preview-band button", "Add token")
        sees(f"() => ({PREVIEW_READ})() && !!document.querySelector('.ff-board-adding .ff-point-end[data-point=\"changes\"]')", "the points take a token to add")
        drag(window, '.ff-point-end[data-point="changes"]', None, "a click on the point before changes")
        sees(f"() => ({goes_on_at('before approval', 'before changes')})() && !document.querySelector('.ff-board-adding')"
             " && !!document.querySelector('.ff-board .ff-mass[data-place=\"changes\"]')", "a token added before changes")
        drag(window, '.ff-board .ff-mass[data-place="changes"]', None, "a click on the token added")
        sees(goes_on_at("before approval"), "the token added is taken away by a click")
        window.eval("() => { document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true})); return true; }")
        sees("() => !document.querySelector('.ff-preview-band, .ff-continue-panel, .ff-board-preview')"
             " && document.activeElement?.dataset.continue === 'head'", "Escape ends the preview, and the focus is on Manipulate… again")

    # Where the board of the waiting run is, and the board where it is still: read once it has held still for a second.
    VIEW = "() => document.querySelector('.react-flow__viewport')?.style.transform"

    def still_view():
        view, deadline = window.eval(VIEW), time.time() + 10
        while time.time() < deadline:
            time.sleep(1)
            now = window.eval(VIEW)
            if now == view:
                return view
            view = now
        raise AssertionError(f"the board does not hold still: {view}")

    def previews_and_escapes(what):
        """Opens the preview of the run from its head and ends it with Escape, once it is read; the board as it is then."""
        window.eval("() => { const b = document.querySelector('[data-continue=\"head\"]'); b.focus(); b.click(); return true; }")
        window.until(PREVIEW_READ, "the preview, " + what, 30)
        window.eval("() => { document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true})); return true; }")
        window.until("() => !document.querySelector('.ff-preview-band') && document.activeElement?.dataset.continue === 'head'", "Escape ends the preview, " + what, 10)

    # How often the two steps below open the preview and end it with Escape: on 2026-12-17 the board stayed on the view of
    # a preview after it ended in 2 of 9 runs, once each (task mnfd).
    ROUNDS = 3
    # Where the waiting run stands on the board: the view of the run opened afresh, once its fit has ended (standing_view).
    standing = {}

    def standing_view():
        """The board of the waiting run as it shows when the run is opened afresh: back to the list of all runs and into
        the run again, which fits it where it stands, and read once it holds still. No preview comes before it, so a view a
        preview left on the board does not count as where the run stands."""
        click(window, ".ff-app button", "All runs")
        window.until("() => !document.querySelector('.ff-board .react-flow__viewport')", "the list of all runs, without the board of the run")
        row = "[...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes(%s))" % json.dumps(TASK)
        window.until(f"() => {{ const row = {row}; if (!row) return false; row.click(); return true; }}", "the waiting run in the list", 20)
        window.until("() => !!document.querySelector('[data-continue=\"head\"]') && !!document.querySelector('.ff-board .ff-mass-waiting[data-mass=\"round\"]')",
                     "the waiting run opened again", 20)
        return still_view()

    def comes_back_after_preview():
        # A board that follows where the run stands fits there again when the preview ends; the preview fitted the whole
        # workflow. Its fits animate, so the page has to draw. The board has to stand there before each preview too: as the
        # step before left it, and after each Escape. Otherwise a board still on the view of an earlier preview passes.
        with window.in_front("the view of the board after the preview"):
            left = still_view()
            standing["view"] = standing_view()
            assert left == standing["view"], f"after the preview of the step before, the board is not where the run stands: {left}; where it stands: {standing['view']}"
            for round_ in range(1, ROUNDS + 1):
                previews_and_escapes(f"at a board that follows the run, {round_} of {ROUNDS}")
                try:
                    window.until(f"() => ({VIEW})() === {json.dumps(standing['view'])}", f"the board where the run stands again, {round_} of {ROUNDS}", 10)
                except AssertionError as failure:
                    raise AssertionError(f"{failure}; where it stands: {standing['view']}; now: {window.eval(VIEW)}") from None

    def keeps_a_panned_board_after_preview():
        # A board a person moved stays where they moved it, through each preview of the run.
        assert standing, "the step before did not find where the run stands"
        with window.in_front("the view of a board moved by hand after the preview"):
            left = still_view()
            assert left == standing["view"], f"the board is not where the run stands before it is moved: {left}; where it stands: {standing['view']}"
            window.eval("""() => { const pane = document.querySelector('.ff-board .react-flow__pane'), r = pane.getBoundingClientRect();
                const x = r.left + r.width / 2, y = r.top + r.height - 30;
                const send = (target, type, dx) => target.dispatchEvent(new MouseEvent(type, {view: window, bubbles: true, cancelable: true, button: 0,
                    buttons: type === 'mouseup' ? 0 : 1, clientX: x + dx, clientY: y}));
                send(pane, 'mousedown', 0); send(window, 'mousemove', 40); send(window, 'mousemove', 90); send(window, 'mouseup', 90); return true; }""")
            panned = still_view()
            assert panned != standing["view"], f"the drag did not move the board: {panned}"
            for round_ in range(1, ROUNDS + 1):
                previews_and_escapes(f"at a board moved by hand, {round_} of {ROUNDS}")
                try:
                    window.until(f"() => ({VIEW})() === {json.dumps(panned)}", f"the board where it was moved to, {round_} of {ROUNDS}", 10)
                except AssertionError as failure:
                    raise AssertionError(f"{failure}; moved to: {panned}; now: {window.eval(VIEW)}") from None

    @drawn("the view Manipulate at a block of the waiting run")
    def manipulates_from_a_block():
        # Continue from here… at a block of the run that stands opens the view Manipulate with that block as where a new
        # run goes on, Move token on, and a new run that takes over; Escape gives the focus back to the button at the block.
        window.until("() => { const node = document.querySelector('.ff-board .react-flow__node[data-id=\"changes\"]'); if (!node) return false; node.click(); return true; }",
                     "the block changes of the waiting run", 20)
        window.until("() => { const b = document.querySelector('.ff-resume'); if (!b) return false; b.focus(); b.click(); return true; }", "Continue from here at changes", 20)
        window.until(f"""() => ({PREVIEW_READ})() && document.querySelector('.ff-preview-band h2')?.textContent.trim() === 'Manipulate – nothing changes yet'
            && document.querySelector('.ff-preview-band .ff-preview-says')?.dataset.effect === 'new'
            && [...document.querySelectorAll('.ff-entries .ff-entry-name')].map(e => e.textContent.trim()).join() === 'before changes'
            && [...document.querySelectorAll('.ff-preview-band button[aria-pressed="true"]')].some(b => b.textContent.trim() === 'Move token')
            && document.querySelectorAll('.ff-point').length >= 3""", "the view Manipulate at changes, with Move token on and a new run to take over", 30)
        window.eval("() => { document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true})); return true; }")
        window.until("() => !document.querySelector('.ff-preview-band') && document.activeElement?.dataset.continue === 'block'",
                     "Escape ends the view, and the focus is on Continue from here… again", 10)

    @drawn("the view Manipulate that counts a way back anew")
    def applies_counters_in_the_run():
        # The run goes its way back once, so that its counter says 1 of 2. Then only that counter is asked to count anew:
        # Apply resets it in the run itself. The view ends, the run is the same, nothing continues it, the counter says
        # 0 of 2, and its events say that the ways back of the port count anew. The run is cancelled after.
        records = [json.loads(line) for line in window.call("alta", {"args": ["factory", "start", "--workflow", "rework", "--project", project, "--stdin"],
                                                                      "stdin": "Smoke test: count a way back anew"}).splitlines() if line.startswith("{")]
        run = next((r["result"]["id"] for r in records if r.get("type") == "factory.start"), None)
        assert run, f"the workflow rework did not start: {json.dumps(records)[:600]}"
        try:
            click(window, ".ff-seg button", "Runs")
            window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
            window.until("() => { const row = [...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes('count a way back anew'));"
                         " if (!row || ![...row.querySelectorAll('button')].some(b => b.textContent.trim() === 'Decide…')) return false; row.click(); return true; }",
                         "the run of rework waits for a decision", 45)
            window.alta("factory", "decide", run, "--block", "approval", "--port", "rework")
            counter = "[...document.querySelectorAll('.ff-board .ff-counter')].map(c => c.textContent.trim()).join()"
            window.until(f"() => document.querySelector('[data-continue=\"head\"]')?.textContent.trim() === 'Manipulate…' && ({counter}).includes('1 of 2')",
                         "the run went its way back once and waits again, its counter at 1 of 2, with Manipulate… in its head", 45)
            window.eval("() => { document.querySelector('[data-continue=\"head\"]').click(); return true; }")
            window.until(f"() => ({PREVIEW_READ})() && !!document.querySelector('.ff-board-preview .ff-counter')", "the view, with the counter of the way back", 30)
            window.eval("() => { document.querySelector('.ff-board-preview .ff-counter').click(); return true; }")
            click(window, ".ff-app button", "Count anew")
            window.until(f"""() => ({PREVIEW_READ})() && document.querySelector('.ff-preview-band .ff-preview-says')?.dataset.effect === 'run'
                && document.querySelector('.ff-preview-band .ff-preview-says').textContent.trim() === 'Acts in this run: approval.rework count anew.'
                && document.querySelector('.ff-continue-panel .ff-continue-effect')?.dataset.effect === 'run'
                && !![...document.querySelectorAll('.ff-preview-band button')].find(b => b.textContent.trim() === 'Apply' && !b.disabled)""",
                         "the band says that Apply acts in this run, with Apply on", 30)
            click(window, ".ff-preview-band button", "Apply")
            window.until("() => !document.querySelector('.ff-preview-band, .ff-continue-panel')", "Apply ends the view", 20)
            shown = window.eval("() => ({head: document.querySelector('.ff-detail-meta')?.innerText ?? '', manipulate: document.querySelector('[data-continue=\"head\"]')?.textContent.trim()})")
            assert run in shown["head"] and "continued by" not in shown["head"], f"the run is not the same, or something continues it: {shown}"
            window.until(f"() => ({counter}).includes('0 of 2')", "the counter of the way back at 0 of 2 on the graph of the run", 20)
            click(window, ".ff-tabs button", "Events")
            window.until("() => (document.querySelector('.ff-events')?.innerText ?? '').includes('The ways back of approval.rework count anew')",
                         "the events of the run say that approval.rework counts anew", 20)
        finally:
            window.alta("factory", "cancel", run)

    # A run of rework that waits for its owner while its workflow got a newer version: a block more before the owner. The
    # two steps below share it; the second ends it, and gives the workflow back as it was.
    migrating = {}
    rework_file = os.path.join(project, ".alta", "factory", "workflows", "rework", "workflow.json")
    workflow_row = "[...document.querySelectorAll('.ff-continue-panel .ff-happens')].find(h => h.querySelector('summary b')?.textContent.trim() === 'Workflow')"
    migrate_label = "[...document.querySelectorAll('.ff-continue-panel label.ff-check')].find(l => /^Migrate to /.test(l.innerText.trim()))"
    migrate_box = f"({migrate_label})?.querySelector('input')"
    moving_on = "[...document.querySelectorAll('.ff-preview-band button[aria-pressed=\"true\"]')].some(b => b.textContent.trim() === 'Move token')"
    says_effect = "document.querySelector('.ff-preview-band .ff-preview-says')"
    apply_on = "!![...document.querySelectorAll('.ff-preview-band button')].find(b => b.textContent.trim() === 'Apply' && !b.disabled)"

    @drawn("the view Manipulate that offers to migrate")
    def offers_to_migrate():
        # While the workflow of the run is unchanged, the view Manipulate offers to migrate to another workflow, and ticked
        # it shows the field to choose one. The notice of the changed workflow only reports it and leads into the view,
        # where nothing changed until Migrate to it is ticked: then a new run takes over, and the board marks the block
        # new in the workflow. Move token stays on through either.
        records = [json.loads(line) for line in window.call("alta", {"args": ["factory", "start", "--workflow", "rework", "--project", project, "--stdin"],
                                                                      "stdin": "Smoke test: migrate a changed workflow"}).splitlines() if line.startswith("{")]
        run = next((r["result"]["id"] for r in records if r.get("type") == "factory.start"), None)
        assert run, f"the workflow rework did not start: {json.dumps(records)[:600]}"
        migrating["run"] = run
        deadline = time.time() + 45
        while "approval" not in (next((r["result"] for r in window.alta("factory", "show", run) if r.get("type") == "factory.show"), {}).get("waiting") or []):
            assert time.time() < deadline, "the run of rework waits for its owner"
            time.sleep(1)

        def opens_the_run():
            click(window, ".ff-seg button", "Runs")
            window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
            window.until("() => { const row = [...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes('migrate a changed workflow'));"
                         " if (!row) return false; row.click(); return true; }", "the run of rework in the list", 30)
        opens_the_run()
        window.until("() => document.querySelector('[data-continue=\"head\"]')?.textContent.trim() === 'Manipulate…' && !document.querySelector('.ff-notices')",
                     "the run whose workflow is unchanged, with Manipulate… in its head and no notice", 30)
        window.eval("() => { document.querySelector('[data-continue=\"head\"]').click(); return true; }")
        window.until(f"""() => ({PREVIEW_READ})() && ({workflow_row})?.querySelector('.ff-happens-line')?.innerText.trim() === 'stays on the version this run started with'
            && ({migrate_label})?.innerText.trim() === 'Migrate to another workflow' && ({migrate_box}).checked === false && !({migrate_box}).disabled
            && !({workflow_row}).querySelector('select') && {moving_on}""",
                     "the unchanged workflow: the view offers to migrate to another workflow, with Move token on", 30)
        window.eval(f"() => {{ ({migrate_box}).click(); return true; }}")
        window.until(f"""() => ({PREVIEW_READ})() && ({migrate_box})?.checked === true && !!({workflow_row})?.querySelector('select')
            && {says_effect}?.dataset.effect === 'new' && {moving_on} && document.querySelectorAll('.ff-board-preview .ff-point').length >= 3""",
                     "ticked, the row shows the field to choose a workflow, a new run takes over, and Move token stays on with its points", 30)
        window.eval("() => { document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true})); return true; }")
        window.until("() => !document.querySelector('.ff-preview-band')", "Escape ends the view", 10)

        later = json.loads(json.dumps(REWORK))
        later["blocks"].insert(1, {"id": "lint", "type": "command", "command": "git status --short"})
        later["connections"] = [c for c in later["connections"] if c["from"] != "changes"] + [{"from": "changes", "port": "pass", "to": "lint"}, {"from": "lint", "port": "pass", "to": "approval"}]
        later["layout"]["lint"] = [450, 0]
        with open(rework_file, "w") as f:
            json.dump(later, f, indent=2)
        opens_the_run()
        window.until("""() => (document.querySelector('.ff-notices')?.innerText ?? '').includes('The workflow has a newer version. This run goes on with the version it started with.')
            && document.querySelector('[data-continue="notice"]')?.textContent.trim() === 'Manipulate…' && !document.querySelector('[data-continue="head"]')""",
                     "the notice says that the run goes on with its version, with Manipulate… in it and not in the head", 30)
        window.eval("() => { document.querySelector('[data-continue=\"notice\"]').click(); return true; }")
        window.until(f"""() => ({PREVIEW_READ})() && {says_effect}?.dataset.effect === 'none' && {says_effect}.textContent.trim() === 'Nothing changed.'
            && ({workflow_row})?.querySelector('.ff-happens-line')?.innerText.includes('stays on the version this run started with')
            && ({workflow_row}).querySelector('.ff-happens-line').innerText.includes('A newer version exists: 1 block new')
            && ({migrate_label})?.innerText.trim() === 'Migrate to it' && ({migrate_box}).checked === false && !document.querySelector('.ff-board-preview .react-flow__node[data-id="lint"]')""",
                     "the view Manipulate stays on the version of the run, says nothing changed, and offers Migrate to it", 30)
        window.eval(f"() => {{ ({migrate_box}).click(); return true; }}")
        window.until(f"""() => ({PREVIEW_READ})() && {says_effect}?.dataset.effect === 'new' && {apply_on} && ({migrate_box})?.checked === true
            && !!document.querySelector('.ff-board-preview .react-flow__node[data-id="lint"] .ff-change-tag-new') && {moving_on}""",
                     "Migrate to it makes a new run take over, with Apply on, the block lint new on the board and Move token still on", 30)
        window.eval("() => { document.dispatchEvent(new KeyboardEvent('keydown', {key: 'Escape', bubbles: true})); return true; }")
        window.until("() => !document.querySelector('.ff-preview-band') && !!document.querySelector('[data-continue=\"notice\"]')", "Escape ends the view, and the notice is there again", 10)

    @drawn("the view Manipulate that continues without migrating")
    def continues_without_migrating():
        # Without migrating, a token moved and Apply: the new run goes on with the version of the run before, not the
        # workflow as its file is now. It shows the notice of a newer version itself, and runs no block lint.
        run = migrating.get("run")
        assert run, "the run of the step before is not there"
        next_run = None
        try:
            window.eval("() => { document.querySelector('[data-continue=\"notice\"]').click(); return true; }")
            window.until(f"() => ({PREVIEW_READ})() && ({migrate_box})?.checked === false && {says_effect}?.dataset.effect === 'none'", "the view opens again without migrating", 30)
            window.until("""() => { const s = document.querySelector('.ff-entries select'); if (!s) return false;
                Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, 'changes');
                s.dispatchEvent(new Event('change', {bubbles: true})); return true; }""", 'the list "Go on at" of the token', 20)
            window.until(f"""() => ({PREVIEW_READ})() && [...document.querySelectorAll('.ff-entries .ff-entry-name')].map(e => e.textContent.trim()).join() === 'before changes'
                && {says_effect}?.dataset.effect === 'new' && {apply_on}""", "the token moved before changes, and a new run would take over", 30)
            click(window, ".ff-preview-band button", "Apply")
            window.until(f"() => !document.querySelector('.ff-preview-band') && (document.querySelector('.ff-detail-meta')?.innerText ?? '').includes('continues {run[:6]}')",
                         "Apply opens the new run, which continues the run of rework", 30)
            next_run = next((r["result"] for r in window.alta("factory", "show", run) if r.get("type") == "factory.show"), {}).get("continuedBy")
            assert next_run, "the run of rework names no run that continues it"
            deadline = time.time() + 45
            while True:
                shown = next((r["result"] for r in window.alta("factory", "show", next_run) if r.get("type") == "factory.show"), {})
                if "approval" in (shown.get("waiting") or []):
                    break
                assert time.time() < deadline, f"the new run waits for its owner: {json.dumps(shown)[:400]}"
                time.sleep(1)
            ran = [b["block"] for b in shown["blocks"]]
            assert "lint" not in ran and shown.get("workflowChanged") is True, f"the new run did not go on with the version of the run before: {ran}, workflowChanged {shown.get('workflowChanged')}"
            window.until("() => (document.querySelector('.ff-notices')?.innerText ?? '').includes('The workflow has a newer version.')",
                         "the new run says itself that its workflow has a newer version", 30)
        finally:
            for ending in (next_run, run):
                if ending:
                    try:
                        window.alta("factory", "cancel", ending)
                    except RuntimeError:
                        pass
            with open(rework_file, "w") as f:
                json.dump(REWORK, f, indent=2)

    @drawn("a run that is paused and let run")
    def pauses_and_lets_run():
        # A run whose block works is paused in its head: it is pausing while slow works, and stands once slow is done, with
        # its token at the port slow left by, after held and not begun, Manipulate… in its head, and the run under Needs
        # you in the list. Let it run in its row lifts the pause: after begins. Paused again while after works, Let it run
        # in its head lifts the pause before it holds, and the run ends. Its events keep both pauses and who lifted them.
        # Each block works until the step lets it finish (pause_workflow), so that it surely works while it is paused. Any
        # error in the console fails the step.
        known = len(window.console_errors())
        signals = os.path.join(os.path.dirname(project), "signals")
        os.makedirs(signals, exist_ok=True)

        def finish(name):
            with open(os.path.join(signals, name), "w"):
                pass
        task = "Smoke test: pause a run"
        records = [json.loads(line) for line in window.call("alta", {"args": ["factory", "start", "--workflow", "pause", "--project", project, "--stdin"],
                                                                      "stdin": task}).splitlines() if line.startswith("{")]
        run = next((r["result"]["id"] for r in records if r.get("type") == "factory.start"), None)
        assert run, f"the workflow pause did not start: {json.dumps(records)[:600]}"
        tag = "document.querySelector('.ff-detail-head .bp6-tag')?.textContent.trim()"
        button = "(name) => document.querySelector('[data-pause=\"' + name + '\"]')"
        masses = "[...document.querySelectorAll('.ff-board .ff-mass:not(.ff-flow)')].map(m => m.dataset.key + '=' + m.getAttribute('class')).join(' ')"
        row = "[...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes(%s))" % json.dumps(task)
        # What the page and the service show, said with a step that fails.
        page = f"""() => ({{tag: {tag}, hint: document.querySelector('.ff-detail-head .ff-pausing')?.innerText ?? null,
            head: [...document.querySelectorAll('.ff-detail-head button')].map(b => b.textContent.trim()).filter(Boolean), masses: ({masses}),
            sign: !!document.querySelector('.ff-board .ff-mass-pause'), flowing: !!document.querySelector('.ff-board .ff-flow'),
            manipulate: document.querySelector('[data-continue=\"head\"]')?.textContent.trim() ?? null, let: !!({button})('let'),
            notice: document.querySelector('.ff-paused-notice')?.innerText ?? null,
            card: document.querySelector('.ff-board .react-flow__node[data-id="after"] .ff-node')?.className ?? null,
            state: document.querySelector('.ff-board .react-flow__node[data-id="after"] .ff-node-state .bp6-tag')?.textContent.trim() ?? null,
            step: document.querySelector('.ff-tl.ff-paused')?.innerText ?? null, failure: document.querySelector('.ff-app [role=alert]')?.innerText ?? null}})"""
        try:
            click(window, ".ff-seg button", "Runs")
            window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
            window.until(f"() => {{ const r = {row}; r?.click(); return !!r; }}", "the row of the run of pause", 30)
            window.until(f"() => ({button})('head')?.textContent.trim() === 'Pause' && {tag} === 'running' && !document.querySelector('[data-continue=\"head\"]')",
                         "slow works: Pause in the head, and no Manipulate…", 30)
            window.eval(f"() => {{ ({button})('head').click(); return true; }}")
            window.until(f"""() => {tag} === 'pausing' && document.querySelector('.ff-detail-head .ff-pausing')?.innerText.trim() === 'Pausing – slow still works'
                && ({button})('let')?.textContent.trim() === 'Let it run' && !({button})('head')""",
                         "pausing while slow works: the head names slow, with Let it run and no Pause", 15)
            finish("slow")
            window.until(f"""() => {{ const s = ({page})(); return s.tag === 'paused' && s.masses === 'behind:slow:slow|pass|after=ff-mass ff-mass-paused' && s.sign && !s.flowing
                && s.manipulate === 'Manipulate…' && s.let && (s.notice ?? '').includes('holds after') && (s.card ?? '').split(' ').includes('ff-paused')
                && s.state === 'held' && (s.step ?? '').includes('Held by the pause'); }}""",
                         "slow is done: the run is paused, its token alone at the port of slow with the sign of a pause, after held, Manipulate… and Let it run in the head", 30)
            shown = next((r["result"] for r in window.alta("factory", "show", run) if r.get("type") == "factory.show"), {})
            after = [b for b in shown.get("blocks", []) if b["block"] == "after"]
            assert shown.get("pause", {}).get("state") == "paused" and [b["status"] for b in after] == ["paused"], \
                f"the service does not hold after: {json.dumps({'pause': shown.get('pause'), 'after': after})}"
            click(window, ".ff-app button", "All runs")
            window.until(f"""() => {{ const r = {row}; return !!r && r.closest('.ff-group')?.getAttribute('aria-label') === 'Needs you'
                && r.querySelector('.bp6-tag')?.textContent.trim() === 'paused' && r.querySelector('[data-pause="row"]')?.textContent.trim() === 'Let it run'; }}""",
                         "the run is under Needs you, paused, with Let it run in its row", 20)
            window.eval(f"() => {{ {row}.querySelector('[data-pause=\"row\"]').click(); return true; }}")
            window.until(f"() => {{ const r = {row}; return !!r && r.querySelector('.bp6-tag')?.textContent.trim() === 'running' && !r.querySelector('[data-pause]'); }}",
                         "Let it run in the row: the run runs again", 20)
            window.until(f"() => {{ const r = {row}; r?.click(); return !!r; }}", "the row of the run of pause", 10)
            window.until(f"() => ({masses}) === 'round:after:=ff-mass ff-mass-working' && !document.querySelector('.ff-board .ff-mass-pause') && ({button})('head')?.textContent.trim() === 'Pause'",
                         "after works, its mass alone on the board, and the head offers Pause again", 30)
            window.eval(f"() => {{ ({button})('head').click(); return true; }}")
            window.until(f"() => {tag} === 'pausing' && document.querySelector('.ff-detail-head .ff-pausing')?.innerText.trim() === 'Pausing – after still works' && !!({button})('let')",
                         "paused again while after works", 15)
            window.eval(f"() => {{ ({button})('let').click(); return true; }}")
            window.until(f"() => !document.querySelector('.ff-detail-head .ff-pausing') && !({button})('let') && ({tag} === 'running' || {tag} === 'finished')",
                         "Let it run in the head lifts the pause before it holds", 15)
            finish("after")
            window.until(f"() => {tag} === 'finished' && !({button})('head')", "the run ends", 30)
            click(window, ".ff-tabs button", "Events")
            window.until("""() => { const text = document.querySelector('.ff-events')?.innerText ?? '';
                return (text.match(/Paused, in the canvas/g) ?? []).length === 2 && (text.match(/Pause lifted, in the canvas/g) ?? []).length === 2; }""",
                         "the events keep both pauses and that the canvas lifted them", 20)
            errors = window.console_errors()[known:]
            assert not errors, f"the console says: {errors}"
        except AssertionError as failed:
            shown = next((r["result"] for r in window.alta("factory", "show", run) if r.get("type") == "factory.show"), {})
            service = {"status": shown.get("status"), "pause": shown.get("pause"), "error": shown.get("error"),
                       "blocks": [(b["block"], b["round"], b["status"]) for b in shown.get("blocks", [])]}
            raise AssertionError(f"{failed}; the page shows {json.dumps(window.eval(page))}; the service {json.dumps(service)}") from None
        finally:
            for name in ("slow", "after"):
                finish(name)
            try:
                window.alta("factory", "cancel", run)
            except RuntimeError:
                pass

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

    def shows_what_is_decided():
        # The block before the decision is not the one with the tour: the workflow names what is shown, and what follows from each port.
        click(window, ".ff-seg button", "Runs")
        records = [json.loads(line) for line in window.call("alta", {"args": ["factory", "start", "--workflow", "publish", "--project", project, "--input", "version=1.2.0", "--stdin"],
                                                                     "stdin": "Publish the version"}).splitlines()]
        run = next(r["result"]["id"] for r in records if r.get("type") == "factory.start")
        row = "[...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes('Publish the version'))"
        try:
            window.until(f"() => {{ const b = [...({row}?.querySelectorAll('button') ?? [])].find(b => b.textContent.trim() === 'Decide…'); b?.click(); return !!b; }}", "the run waits for its decision", 45)
            window.until("""() => { const d = document.querySelector('.ff-stepview .ff-decision'); if (!d) return false;
                const picture = d.querySelector('[data-shown="tour.stdout"] img');
                return d.querySelector('.ff-ask').innerText.includes('Publish v1.2.0 now?') && d.querySelector('[data-shown="tour.stdout"] h1')?.innerText === 'The 1.2.0 tour'
                    && picture?.src.startsWith('data:image/png') && picture.naturalWidth === 1
                    && d.querySelector('[data-shown="skipped"]').innerText.includes('There is no current result here')
                    && [...d.querySelectorAll('.ff-result-row')].map(r => r.dataset.result + ':' + r.open).join() === 'tour:false,skipped:false,check:false'
                    && d.querySelector('[data-result="skipped"]').innerText.includes('did not run')
                    && [...d.querySelectorAll('.ff-choices > div')].map(c => c.innerText.replace(/\\s+/g, ' ').trim()).join('|') === 'publish Tags v1.2.0.|stop Ends the run.'; }""",
                         "the decision shows its question, the tour with its picture, what is missing, the results in a line each and what follows from each port", 30)
            click(window, ".ff-stepview .ff-choices button", "stop")
            window.until("() => !document.querySelector('.ff-stepview')", "the step closes after the decision")
        finally:
            for record in window.alta("factory", "show", run):
                if record.get("type") == "factory.show" and record["result"]["status"] == "running":
                    window.alta("factory", "cancel", run)

    def reports():
        window.eval("() => { [...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes(%s)).click(); return true; }" % json.dumps(TASK))
        click(window, ".ff-tabs button", "Report")
        window.until("() => !!document.querySelector('.ff-report h3')", "the report of the finished run")

    def shows_output_to_read():
        click(window, ".ff-tabs button", "Steps")
        window.until("""() => { const step = [...document.querySelectorAll('.ff-step')].find(s => s.querySelector('header strong')?.textContent === 'changes');
            const show = step && [...step.querySelectorAll('button')].find(b => b.textContent.trim() === 'Show output');
            if (!show) return false; show.click(); return true; }""", "the changes step is visible after switching tabs")
        try:
            window.until("""() => { const out = document.querySelector('.ff-stepview .ff-output');
                return !!out && out.innerText.includes('init') && out.innerText.includes('exit code 0') && !out.innerText.includes('"exitCode"'); }""",
                         "the output of the command shows as text with its exit code, not as JSON")
        except AssertionError as error:
            shown = window.eval("() => document.querySelector('.ff-stepview')?.innerText.slice(0, 1000) ?? '(no step dialog)'")
            raise AssertionError(f"{error}; rendered step: {shown!r}") from error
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

        click(window, ".ff-app button", "New automation…")
        window.eval(f"() => ({TYPE.replace('HTMLTextAreaElement', 'HTMLInputElement')})('.ff-auto-form input', 'ready-for-test')")
        click(window, ".ff-auto-form label", "Take ready issues as a worker")
        window.until("() => document.querySelector('.ff-auto-form')?.innerText.includes('factory-worker:worker')", "worker mode")
        click(window, ".ff-auto-form button", "Create")
        window.until("() => [...document.querySelectorAll('.ff-auto')].some(a => a.innerText.includes('ready-for-test'))", "worker listed")
        workers = [r for r in window.alta("automation", "list") if r.get("script") == "factory/worker"]
        assert len(workers) == 1 and workers[0]["triggers"] == ["issue@ready:ready-for-test"] and not workers[0]["enabled"], workers
        assert workers[0]["model"] == "factory-worker:worker", workers

    def starts_a_run_with_a_repository():
        click(window, ".ff-seg button", "Runs")
        window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
        click(window, ".ff-app button", "New run")
        window.until(f"() => ({SELECT})('repos')", "the workflow repos is chosen")
        window.until("() => [...document.querySelectorAll('.ff-dialog .ff-field')].some(f => f.innerText.includes('Repository Library'))", "the dialog asks where the repository lies")
        window.eval(f"() => ({TYPE})('.ff-dialog textarea', 'Look at the library.')")
        assert window.eval("() => [...document.querySelectorAll('.ff-dialog-foot button')].find(b => b.textContent.includes('Start run')).disabled"), \
            "the dialog starts a run without the folder of the repository"
        library = os.path.join(os.path.dirname(project), "library")
        window.eval(f"() => ({TYPE.replace('HTMLTextAreaElement', 'HTMLInputElement')})('.ff-dialog input[placeholder=\"Full path of its folder, or a project\"]', {json.dumps(library)})")
        click(window, ".ff-dialog-foot button", "Start run")
        window.until("() => !document.querySelector('.ff-dialog')", "the dialog closes")
        # The run opens: its details list the repository, with its target branch and its folder.
        click(window, ".ff-tabs button", "Details")
        window.until("() => [...document.querySelectorAll('.ff-fact')].some(f => f.innerText.startsWith('Repositories') && f.innerText.includes('lib') && f.innerText.includes('main')"
                     " && f.innerText.includes('library'))", "the details list the repository", 45)
        # The state tag beside the title of the run says how it ended, in lower case.
        state = "() => [...document.querySelectorAll('h2')].find(h => h.title === 'Look at the library.')?.nextElementSibling?.innerText.trim() ?? ''"
        window.until(f"() => ['finished', 'failed', 'blocked', 'cancelled'].some(s => ({state})().startsWith(s))", "the run in the library ends", 45)
        ended = window.eval(state)
        assert ended == "finished", f"the run in the library ended as {ended!r}"

    def moves_to_its_own_window():
        # The canvas comes back where it was: in the runs, which it shows when it opens in the other window.
        click(window, ".ff-seg button", "Runs")
        lost = move_canvas(window, "new", "the canvas connects in its own window")
        window.until("() => document.querySelector('.ff-app')?.innerText.includes('New run')", "the runs it showed before")
        return LOST_NOTE.format(times=lost) if lost else None

    def moves_back():
        lost = move_canvas(window, "main", "the canvas connects again in the main window")
        return LOST_NOTE.format(times=lost) if lost else None

    def opens_the_same_invocation_as_cli():
        # A local fixture: no provider, repository, merge or native approval is used.
        # The manual wait explicitly allows `decide` from a command.
        noise = "x" * 5000
        bad_format = (f"echo {noise} & echo local-format-diagnostic & exit /b 1" if os.name == "nt"
                      else f"echo {noise}; echo local-format-diagnostic; exit 1")
        files = {
            "fixture-child": {
                "version": 4,
                "blocks": [{"id": "owner", "type": "wait", "agentDecides": True, "ports": ["accept"]},
                           {"id": "checks", "type": "checks", "checks": [
                               {"name": "build", "command": "echo built"},
                               {"name": "format", "command": bad_format},
                               {"name": "tests", "command": "echo not reached"},
                           ]},
                           {"id": "done", "type": "exit", "returns": {"summary": "Local fixture accepted."}}],
                "connections": [{"from": "start", "port": "next", "to": "owner"},
                                {"from": "owner", "port": "accept", "to": "checks"},
                                {"from": "checks", "port": "pass", "to": "done"},
                                {"from": "checks", "port": "fail", "to": "done"}]
            },
            "fixture-caller": {
                "version": 4,
                "blocks": [{"id": "nested", "type": "flow", "flow": "fixture-child", "ports": ["done"]}],
                "connections": [{"from": "start", "port": "next", "to": "nested"}, {"from": "nested", "port": "done", "to": "end"}]
            }
        }
        for name, definition in files.items():
            folder = os.path.join(project, ".alta", "factory", "workflows", name)
            os.makedirs(folder)
            with open(os.path.join(folder, "workflow.json"), "w") as f:
                json.dump(definition, f)
        text = window.call("alta", {"args": ["factory", "start", "--workflow", "fixture-caller", "--project", project, "--stdin"],
                                    "stdin": "Inspect the local invocation fixture."})
        run = next(json.loads(line)["result"]["id"] for line in text.splitlines() if line.startswith('{"type":"factory.start"'))
        click(window, ".ff-seg button", "Runs")
        window.eval(f"""() => {{
            const all = [...document.querySelectorAll('.ff-app button')].find(button => button.textContent.trim() === 'All runs');
            all?.click(); return true;
        }}""")
        # The subflow stands under its run, with the action; closed, the row of the run has the way to it.
        group = f"[...document.querySelectorAll('.ff-run-rows')].find(item => item.innerText.includes('{run}'))"
        window.until(f"() => {{ const s = {group}?.querySelector('.ff-subflow-row'); return s && s.innerText.includes('nested') && s.innerText.includes('Decide…'); }}",
                     "the subflow that waits stands under its run", 20)
        assert "Open invocation" not in window.eval(f"() => {group}.querySelector('.ff-row').innerText")
        window.eval(f"() => {{ {group}.querySelector('.ff-subflow-toggle').click(); return true; }}")
        window.until(f"() => !{group}.querySelector('.ff-subflow-row') && {group}.querySelector('.ff-row').innerText.includes('Open invocation')",
                     "the subflows of the run close", 10)
        click(window, ".ff-seg button", "All open")
        window.until(f"() => !!{group}.querySelector('.ff-subflow-row')", "choosing for all runs opens them again", 10)
        window.eval(f"() => {{ {group}.querySelector('.ff-subflow-row button').click(); return true; }}")
        window.until("() => document.querySelector('[data-invocation]')?.innerText.includes('owner')", "its row opens the subflow in its run", 20)
        click(window, ".ff-app button", "All runs")
        window.until(f"""() => {{
            const row = [...document.querySelectorAll('.ff-row')].find(item => item.innerText.includes('{run}'));
            if (!row) return false; row.click(); return true;
        }}""", "the locally started invocation appears as one run", 20)
        window.until("""() => {
            const card = document.querySelector('.react-flow__node[data-id="nested"] .ff-node');
            if (!card || card.classList.contains('ff-idle')) return false; card.click(); return true;
        }""", "open the actual subflow from the caller card", 20)
        window.until("() => document.querySelector('[data-invocation]')?.innerText.includes('owner')", "the child decision renders", 20)
        invocation = window.eval("() => document.querySelector('[data-invocation]').dataset.invocation")
        detail = next(row["result"] for row in window.alta("factory", "show", run, "--invocation", invocation) if row.get("type") == "factory.show")
        assert detail["invocation"]["id"] == invocation and detail["invocation"]["needsInput"]
        block = next(step for step in detail["steps"] if step["block"]["block"] == "owner")
        window.alta("factory", "decide", run, "--invocation", invocation, "--block", "owner",
                    "--round", str(block["block"]["round"]), "--attempt", str(detail["invocation"]["attempt"]),
                    "--generation", str(block["generation"]), "--port", "accept")
        window.until(f"""() => {{
            const panel = document.querySelector('[data-invocation="{invocation}"]');
            return panel && panel.innerText.includes('accept') && !panel.innerText.includes('Needs input');
        }}""", "the CLI decision updates the same attempt in the canvas", 20)
        window.until("""() => {
            const panel = document.querySelector('[data-invocation]');
            const checks = panel?.querySelector('.ff-checks-run');
            const error = checks?.querySelector('.ff-crun-fail pre');
            return checks?.querySelector('.ff-crun-pass b')?.textContent === 'build'
                && checks.querySelector('.ff-crun-skip b')?.textContent === 'tests'
                && error?.innerText.includes('local-format-diagnostic')
                && error.scrollWidth <= error.clientWidth && checks.innerText.includes('The output is shortened.')
                && !checks.innerText.includes('runs again, round');
        }""", "the invocation shows bounded check rows and the failure tail, not a parent follow-up", 20)
        click(window, "[data-invocation] button", "Back")
        click(window, ".ff-app button", "All runs")
        return run

    def decides_inside_a_subflow():
        # The decision of a subflow is read as one of the run itself: its question with the input of the call, the results
        # it names in full, what follows from each port, and a note. agentDecides: no native approval is asked here.
        child = {**PUBLISH, "version": 4, "blocks": [{**b, "agentDecides": True} if b["id"] == "approval" else b for b in PUBLISH["blocks"]]
                 + [{"id": "published", "type": "exit"}, {"id": "stopped", "type": "exit"}],
                 "connections": [{**c, "to": "stopped" if c["port"] == "stop" else "published"} if c["to"] == "end" else c for c in PUBLISH["connections"]]}
        caller = {"version": 4, "worktree": False,
                  "blocks": [{"id": "release", "type": "flow", "flow": "publish-inside", "ports": ["published", "stopped"], "arguments": {"version": "3.4.5"}}],
                  "connections": [{"from": "start", "port": "next", "to": "release"}, {"from": "release", "port": "published", "to": "end"}, {"from": "release", "port": "stopped", "to": "end"}]}
        for key in ("worktree", "displayName"):
            child.pop(key)
        for name, definition in {"publish-inside": child, "publish-caller": caller}.items():
            folder = os.path.join(project, ".alta", "factory", "workflows", name)
            os.makedirs(folder)
            with open(os.path.join(folder, "workflow.json"), "w") as f:
                json.dump(definition, f)
        text = window.call("alta", {"args": ["factory", "start", "--workflow", "publish-caller", "--project", project, "--stdin"], "stdin": "Decide inside a subflow"})
        run = next(json.loads(line)["result"]["id"] for line in text.splitlines() if line.startswith('{"type":"factory.start"'))
        shown = """() => { const d = document.querySelector('.ff-stepview .ff-decision'); if (!d) return false;
            const picture = d.querySelector('[data-shown="tour.stdout"] img');
            return document.querySelector('.ff-stepview-title').innerText.includes('approval') && d.querySelector('.ff-ask').innerText.includes('Publish v3.4.5 now?')
                && d.querySelector('[data-shown="tour.stdout"] h1')?.innerText === 'The 1.2.0 tour' && picture?.src.startsWith('data:image/png')
                && d.querySelector('[data-shown="skipped"]').innerText.includes('There is no current result here')
                && [...d.querySelectorAll('.ff-result-row')].map(r => r.dataset.result).join() === 'tour,skipped,check'
                && [...d.querySelectorAll('.ff-choices > div')].map(c => c.innerText.replace(/\\s+/g, ' ').trim()).join('|') === 'publish Tags v3.4.5.|stop Ends the run.'; }"""
        try:
            click(window, ".ff-seg button", "Runs")
            window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
            window.until(f"""() => {{ const rows = [...document.querySelectorAll('.ff-run-rows')].find(item => item.innerText.includes('{run}'));
                const b = [...(rows?.querySelectorAll('.ff-subflow-row button') ?? [])].find(b => b.textContent.trim() === 'Decide…'); b?.click(); return !!b; }}""",
                         "the subflow waits for its decision in its row", 45)
            window.until(shown, "Decide… of its row opens the decision with everything it is about", 30)
            click(window, ".ff-stepview-head button[aria-label=\"Close\"]", "", "the close button of the decision")
            window.until("() => !document.querySelector('.ff-stepview') && document.querySelector('[data-invocation]')?.innerText.includes('approval')", "the attempt stands behind it")
            click(window, "[data-invocation] .ff-step button", "Decide…")
            window.until(shown, "Decide… of the step opens it again", 30)
            window.eval(f"() => ({TYPE.replace('HTMLTextAreaElement', 'HTMLInputElement')})('.ff-stepview .ff-foot input', 'Good to go.')")
            click(window, ".ff-stepview .ff-choices button", "publish")
            window.until("() => !document.querySelector('.ff-stepview') && document.querySelector('[data-invocation]')?.innerText.includes('→ publish')",
                         "the decision closes and the attempt says its port", 20)
            invocation = window.eval("() => document.querySelector('[data-invocation]').dataset.invocation")
            detail = next(r["result"] for r in window.alta("factory", "show", run, "--invocation", invocation) if r.get("type") == "factory.show")
            output = json.loads(next(s["block"]["output"] for s in detail["steps"] if s["block"]["block"] == "approval"))
            assert output["port"] == "publish" and output["note"] == "Good to go.", output
            click(window, "[data-invocation] button", "Back")
            click(window, ".ff-app button", "All runs")
        finally:
            for record in window.alta("factory", "show", run):
                if record.get("type") == "factory.show" and record["result"]["status"] == "running":
                    window.alta("factory", "cancel", run)

    def counts_checks_at_their_own_level():
        click(window, ".ff-seg button", "Insights")
        window.until(f"""() => {{
            const s = document.querySelectorAll('.ff-ins-tools select')[2];
            const value = 'run:{invocation_run}';
            if (!s || ![...s.options].some(o => o.value === value)) {{
                const workflow = document.querySelector('.ff-ins-tools select');
                const fixture = [...(workflow?.options ?? [])].find(o => o.value.endsWith('fixture-caller'));
                if (fixture && workflow.value !== fixture.value) {{
                    Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(workflow, fixture.value);
                    workflow.dispatchEvent(new Event('change', {{bubbles:true}}));
                }}
                return false;
            }}
            Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, value);
            s.dispatchEvent(new Event('change', {{bubbles:true}}));
            return true;
        }}""", "select the single run with checks and a decision only in its subflow", 20)
        window.until("""() => {
            const boxes = [...document.querySelectorAll('.ff-ins-box')];
            const section = name => boxes.find(box => box.querySelector('h2')?.firstChild?.textContent === name);
            const checks = section('Checks'), decisions = section('Decisions'), child = section('Subflow checks'),
                chosen = section('Subflow decisions');
            return checks?.innerText.includes('Root runs only') && checks.innerText.includes('No checks recorded at the root level')
                && decisions?.innerText.includes('Root runs only') && decisions.innerText.includes('No decisions recorded at the root level')
                && child?.innerText.includes('fixture-child') && child.innerText.includes('format')
                && !child.innerText.includes('local-format-diagnostic')
                && chosen?.innerText.includes('fixture-child') && chosen.innerText.includes('owner') && chosen.innerText.includes('accept');
        }""", "root checks and decisions stay empty while those of the child are counted separately", 20)

    def suggests_migration_without_running_an_agent():
        click(window, ".ff-seg button", "Editor")
        window.until("() => document.querySelector('.ff-bar select') && !document.querySelector('.ff-migration')",
                     "a legacy flat workflow by itself needs no migration")
        files = {
            "migration-child": {
                "version": 3, "blocks": [{"id": "done", "type": "exit"}],
                "connections": [{"from": "start", "port": "next", "to": "done"}]
            },
            "migration-caller": {
                "version": 4,
                "blocks": [{"id": "call", "type": "flow", "flow": "migration-child", "ports": ["done"], "arguments": {}}],
                "connections": [{"from": "start", "port": "next", "to": "call"}, {"from": "call", "port": "done", "to": "end"}]
            }
        }
        for name, definition in files.items():
            folder = os.path.join(project, ".alta", "factory", "workflows", name)
            os.makedirs(folder)
            with open(os.path.join(folder, "workflow.json"), "w") as f:
                json.dump(definition, f)
        # A visible Canvas rechecks its files; a CLI migration later refreshes it while it is open.
        click(window, ".ff-seg button", "Runs")
        click(window, ".ff-seg button", "Editor")
        window.until("() => document.querySelector('.ff-migration')?.innerText.includes('1 workflow needs migration to format 4')",
                     "the current caller requires its older child")
        click(window, ".ff-migration button", "Show migration details")
        window.until("() => document.querySelector('.ff-migration li')?.innerText.includes('migration-child · Format 3 · Called by migration-caller')",
                     "the notice describes the exact child and caller")

        # Never click the migration action in a real host, including a disposable profile. A Fake-Host tests the send.
        choose = SELECT.replace(".ff-dialog select", ".ff-bar select")
        window.until(f"() => ({choose})('release')", "select the existing editable workflow")
        click(window, ".ff-layouts button", "Vertical")
        window.until("""() => document.querySelector('.ff-unsaved') &&
            [...document.querySelectorAll('.ff-migration button')].some(button => button.textContent.trim() === 'Start migration with an agent' && button.disabled)""",
                     "a dirty draft disables opening a migration session")
        click(window, ".ff-bar button", "Discard")
        window.until("""() => {
            const notice = document.querySelector('.ff-migration');
            return notice?.innerText.includes('may use tokens') && [...notice.querySelectorAll('button')]
                .some(button => button.textContent.trim() === 'Start migration with an agent' && !button.disabled);
        }""", "the explicit agent action is offered with its cost and review notice")
        broken = os.path.join(project, ".alta", "factory", "workflows", "migration-broken")
        os.makedirs(broken)
        with open(os.path.join(broken, "workflow.json"), "w") as f:
            f.write("{")
        click(window, ".ff-seg button", "Runs")
        click(window, ".ff-seg button", "Editor")
        window.until("""() => document.querySelector('.ff-migration-error')?.innerText.includes('migration-broken') &&
            [...document.querySelectorAll('.ff-migration button')].some(button => button.textContent.trim() === 'Start migration with an agent' && button.disabled)""",
                     "an incomplete inventory shows the unreadable file and preserves the verified migration need")
        shutil.rmtree(broken)
        click(window, ".ff-migration-error button", "Retry")
        window.until("() => !document.querySelector('.ff-migration-error') && !!document.querySelector('.ff-migration')",
                     "Retry clears the incomplete check, but not the verified migration need")
        skill = window.call("alta", {"args": ["skill", "show", "codealta-factory-migrate"]})
        assert "codealta-factory-migrate" in skill and "Factory workflow migration" in skill, skill[:600]

        def result(*args):
            return next(row["result"][0] for row in window.alta("factory", "migrate", "migration-child", "--project", project, *args)
                        if row.get("type") == "factory.migrate")
        # A synthetic workflow in this disposable project, not a user migration or a human approval.
        preview = result("--dry-run")
        assert preview["confirmation"] and preview["diff"], preview
        applied = result("--confirm", preview["confirmation"], "--to", "4")
        assert applied["backup"], applied
        window.until("() => !document.querySelector('.ff-migration')", "the CLI migration clears the notice without reopening the Canvas")

    check("The canvas opens, connects and shows the workflow", opens)
    check("Theme, undo and redo work in the open editor", theme_and_history)
    check("An unsupported workflow opens as read-only source", protects_formats)
    check("Human decision shows Agent or the chosen Skip port and switches back to Manual", chooses_decision_mode)
    check("The editor arranges blocks and highlights a connection", arranges_blocks)
    check("The prompt keeps Space and Backspace, Shift marks blocks from there and is never stuck, and Backspace on the board deletes", shares_the_keyboard)
    check("A line previews, cancels, saves and resets without a modifier", edits_lines)
    check("A connected input rounds a corner and can redirect to a different block", moves_handles)
    check("A block resizes, saves, reloads and resets without changing its id", styles_block)
    check("A run starts from the dialog, which does not hold the window", starts_a_run)
    check("Manipulate… at the waiting run says what Apply does, moves, adds and takes away tokens, and Escape gives the run back", previews_continuing)
    check("After the preview the board is where the run stands again", comes_back_after_preview)
    check("After the preview a board moved by hand is where it was moved to", keeps_a_panned_board_after_preview)
    check("Continue from here… at a block of the waiting run opens Manipulate there, with its token to move", manipulates_from_a_block)
    check("The row of a waiting run decides, and the run finishes", decides)
    check("The report of the finished run renders", reports)
    check("The output of a command reads as text, not JSON", shows_output_to_read)
    check("A finished run takes a verdict, and its events say what happened to it", judges)
    check("Insights counts the runs: what was decided, and where", counts_the_runs)
    check("A decision shows the results its workflow names, with their pictures, and what follows from each port", shows_what_is_decided)
    check("A run is cancelled with a reason, and its row says it", cancels_with_a_reason)
    check("Manipulate with only a counter to count anew applies it in the run itself", applies_counters_in_the_run)
    check("Manipulate offers to migrate, to another workflow while the workflow is unchanged, and the notice of a changed one leads there to Migrate to it; Move token stays on", offers_to_migrate)
    check("Without migrating, a token moved and Apply give a new run with the version of the run before", continues_without_migrating)
    check("Pause in the head of a working run: pausing, then paused with its token at the port it left, the next block held, Manipulate…, under Needs you; Let it run in the row and in the head", pauses_and_lets_run)
    check("The palette offers an agent preset; its open ports are problems, and the inspector connects them", offers_presets)
    check("The palette adds labels and git blocks from their templates, and a Quality gates block", adds_git_and_github_blocks)
    check("The workflow menu duplicates and deletes a workflow", duplicates_and_deletes)
    check("The workflow settings create an automation that starts the workflow", creates_an_automation)
    check("The start dialog asks where a further repository lies, and the run lists it", starts_a_run_with_a_repository)
    def cleans_up_runs():
        click(window, ".ff-seg button", "Runs")
        window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
        click(window, ".ff-app button", "Clean up…")
        window.eval("""() => { const i = document.querySelector('.ff-dialog input'); Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(i, '0');
            i.dispatchEvent(new Event('input', {bubbles: true})); return true; }""")
        window.until("() => /Remove \\d+ runs?/.test(document.querySelector('.ff-dialog-foot').innerText)", "the dialog counts the finished runs")
        click(window, ".ff-dialog-foot button", "Remove")
        window.until("() => !document.querySelector('.ff-dialog') && document.querySelector('.ff-app').innerText.includes('No runs yet')", "the finished runs are gone")

    def flows_and_rests():
        # A decision moves the token of a run the board shows: its mass flows from the first block to the second. A flow is
        # decoration: whatever ends it, the board holds the masses of now. Its animations are paused as they start, so
        # that no frame ends them, and once the time of the flow is over the layer holds the mass round the second block,
        # whole and seen, and nothing of the flow. Both need the page to draw: a page that draws no frames starts no flow.
        # The page is made to draw right before each decision, as late as it can be, and has to draw on while the flow is
        # followed (Window.in_front).

        def start(task):
            records = [json.loads(line) for line in window.call("alta", {"args": ["factory", "start", "--workflow", "relay", "--project", project, "--stdin"],
                                                                          "stdin": task}).splitlines() if line.startswith("{")]
            return next(r["result"]["id"] for r in records if r.get("type") == "factory.start")

        # First a real flow, nothing paused, on cards of their natural size: the card of second grows as it gets its state,
        # in the change that makes the mass flow there, and the flow goes on along the card as it is measured then. So
        # 120 ms after its start it still runs, and once the card is measured the frame it grows lies round the card as it
        # is now. Then the card is made taller under the running flow: the frame follows it, and its animation is the same
        # flow, of the same time and no earlier in it, not one begun again.
        followed = start("Follow the token as it is handed on")
        window.until("() => { const r = [...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes('Follow the token as it is handed on')); r?.click(); return !!r; }",
                     "the row of the run whose flow is followed", 30)
        window.until("() => !!document.querySelector('.ff-board .ff-mass[data-key=\"round:first:\"]')", "the mass at rest round first", 30)
        with window.in_front("the flow to second, followed frame by frame"):
            window.eval("""() => { window.followSeen = null; const t0 = performance.now(), frame = () => new Promise(r => requestAnimationFrame(r));
                const node = () => document.querySelector('.ff-board .react-flow__node[data-id="second"]'), flows = () => !!document.querySelector('.ff-board .ff-flow');
                const card = () => { const n = node(), at = /translate\\(([-\\d.]+)px, ([-\\d.]+)px\\)/.exec(n.style.transform);
                    return [+at[1], +at[2], n.offsetWidth, n.offsetHeight].map(Math.round).join(','); };
                const box = p => { const b = p.getBBox(); return [b.x, b.y, b.width, b.height].map(Math.round).join(','); };
                const frames = () => [...document.querySelectorAll('.ff-board .ff-flow .ff-mass-frame')];
                const round = () => frames().some(p => box(p) === card());
                const growing = () => { const a = frames().find(p => box(p) === card())?.getAnimations()[0]; return a ? {at: Math.round(a.currentTime), time: a.effect.getTiming().duration} : null; };
                const before = card();
                (async () => {
                    while (!flows()) { if (performance.now() - t0 > 20000) { window.followSeen = {started: false}; return; } await frame(); }
                    const began = performance.now(), passed = () => Math.round(performance.now() - began);
                    const until = async (test, ms) => { while (!test() && passed() < ms) await frame(); };
                    await until(() => passed() >= 120, 120);
                    await until(() => !flows() || card() === before || round(), 400);
                    const natural = {after: passed(), running: flows(), grew: card() !== before, round: round(), card: card(), frames: frames().map(box)};
                    const first = growing();
                    node().style.minHeight = (node().offsetHeight + 24) + 'px';
                    const taller = card();
                    await frame();
                    await until(() => !flows() || round(), 2000);
                    const induced = {after: passed(), running: flows(), round: round(), card: taller, frames: frames().map(box), first, second: growing()};
                    node().style.minHeight = '';
                    window.followSeen = {started: true, natural, induced};
                })(); return true; }""")
            window.alta("factory", "decide", followed, "--block", "first", "--port", "next")
            try:
                window.until("() => window.followSeen != null", "the flow to second is followed", 25)
            except AssertionError:
                # The page follows the flow frame by frame: one that stops drawing says nothing, which is told from a flow that fails.
                state = window.eval("""() => ({visibility: document.visibilityState, flows: document.querySelectorAll('.ff-board .ff-flow').length,
                    masses: [...document.querySelectorAll('.ff-board .ff-mass')].map(m => m.dataset.key)})""")
                raise AssertionError(f"the flow to second was not followed to its end, the page says: {state}")
            follow = window.eval("() => window.followSeen")
            assert follow.get("started"), "no flow started when first was decided"
            natural, induced = follow["natural"], follow["induced"]
            assert natural["running"] and (natural["round"] or not natural["grew"]), \
                f"the flow to second does not run on along the card of second as it grew with its state: {follow}"
            first, second = induced["first"], induced["second"]
            assert induced["running"] and induced["round"] and first and second and second["time"] == first["time"] and second["at"] >= first["at"], \
                f"the flow to second does not go on, where it was, along the card of second made taller under it: {follow}"
        window.alta("factory", "decide", followed, "--block", "second", "--port", "done")
        click(window, ".ff-app button", "All runs")

        run = start("Relay the token")
        window.until("() => { const r = [...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes('Relay the token')); r?.click(); return !!r; }",
                     "the row of the relay run", 30)
        mass = "() => [...document.querySelectorAll('.ff-board .ff-mass')].map(m => m.dataset.key + '=' + m.getAttribute('class')).join(' ')"
        window.until(f"() => ({mass})() === 'round:first:=ff-mass ff-mass-waiting'", "the mass at rest round first, waiting", 30)
        window.eval("""() => { const animate = window.unpausedAnimate = Element.prototype.animate; window.flowSeen = null;
            Element.prototype.animate = function (...args) {
                const animation = animate.apply(this, args);
                if (!this.closest?.('.ff-masses')) return animation;
                animation.pause();
                if (!window.flowSeen) {
                    window.flowSeen = {animations: 0};
                    queueMicrotask(() => { const grows = document.querySelector('.ff-board .ff-mass[data-key="round:second:"]');
                        Object.assign(window.flowSeen, {pieces: document.querySelectorAll('.ff-board .ff-flow').length,
                            hidden: !!grows && grows.getAnimations().length > 0 && getComputedStyle(grows).opacity === '0'}); });
                }
                window.flowSeen.animations++;
                return animation;
            }; return true; }""")
        try:
            with window.in_front("the paused flow to second"):
                window.alta("factory", "decide", run, "--block", "first", "--port", "next")
                window.until("() => window.flowSeen?.pieces != null", "a flow starts when first is decided", 20)
                seen = window.eval("() => window.flowSeen")
                assert seen["animations"] > 0 and seen["pieces"] > 0 and seen["hidden"], f"no whole flow started: {seen}"
                window.until("""() => !document.querySelector('.ff-board .ff-flow') && document.getAnimations().every(a => a instanceof CSSAnimation
                    || !a.effect?.target?.closest?.('.ff-masses'))""", "nothing of the paused flow left once its time is over", 5)
                rest = window.eval(f"() => [({mass})(), getComputedStyle(document.querySelector('.ff-board .ff-mass')).opacity]")
                assert rest == ["round:second:=ff-mass ff-mass-waiting", "1"], f"the board does not hold the mass of now, whole: {rest}"
            # The look of the mass at rest, as massLook (styles.js) says it: the filter of its layer makes the merged mass as
            # opaque as its opacity and its glow a blur of 3 + 6 x glow, as strong as 1.1 x glow. That filter is the CSS
            # filter of the SVG of the layer, and nothing inside it has one (layered): with the filter on a group in its
            # SVG, a strip of glow stayed beside a block the token had left, on a board that stood still (mass.js). The strip
            # itself is not checked: a screenshot of the page paints it afresh, and only a picture of the screen would show
            # it. The layer stands over every block, the selected one too, and leaves the pointer to the block: pressed on its
            # frame, on the border of the card (2 pixels inside it, which the stroke covers, as a point on the very edge is the
            # card's or not by rounding), the pointer meets the block.
            with open(os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "plugin", "factory", "ui", "styles.js")) as f:
                opacity, glow = (float(n) for n in re.search(r"massLook = \{\s*opacity: ([\d.]+), glow: ([\d.]+)", f.read()).groups())
            window.eval("() => { document.querySelector('.ff-board .react-flow__node[data-id=\"second\"]').dispatchEvent(new MouseEvent('click', {bubbles: true})); return true; }")
            window.until("() => document.querySelector('.ff-board .react-flow__node[data-id=\"second\"]').classList.contains('selected')", "the block second selected", 5)
            look = window.eval("""() => { const mass = document.querySelector('.ff-board .ff-mass[data-key="round:second:"]'), path = mass.querySelector('.ff-mass-frame');
                const own = mass.closest('.ff-masses'), at = path.getPointAtLength(0).matrixTransform(path.getScreenCTM()), id = /url\\(["']?#([^"')]+)["']?\\)/.exec(own.style.filter)?.[1];
                const card = document.querySelector('.ff-board .react-flow__node[data-id="second"]').getBoundingClientRect(), x = at.x + Math.sign(card.left + card.width / 2 - at.x) * 2;
                const filter = id && document.getElementById(id), number = (selector, name) => Number(filter?.querySelector(selector)?.getAttribute(name));
                const layer = Number(getComputedStyle(own).zIndex), blocks = [...document.querySelectorAll('.ff-board .react-flow__node')].map(n => Number(getComputedStyle(n).zIndex) || 0);
                return {opacity: number('[result="mass"] feFuncA', 'slope'), glow: number('[result="glow"] feFuncA', 'slope'), spread: number('[result="spread"]', 'stdDeviation'),
                    layered: !!filter && own.contains(filter) && getComputedStyle(own).filter !== 'none' && !own.querySelector('[filter]'),
                    over: layer > Math.max(...blocks) && Math.max(...blocks) >= 1000, block: document.elementFromPoint(x, at.y)?.closest('.react-flow__node')?.dataset.id ?? null}; }""")
            wanted = {"opacity": opacity, "glow": round(min(1, 1.1 * glow), 6), "spread": round(3 + 6 * glow, 6), "layered": True, "over": True, "block": "second"}
            look = {key: round(value, 6) if isinstance(value, float) else value for key, value in look.items()}
            assert look == wanted, f"the mass at rest does not look as massLook says, lies under a selected block, or takes the pointer from it: {look}, not {wanted}"
        finally:
            window.eval("() => { if (window.unpausedAnimate) Element.prototype.animate = window.unpausedAnimate; return true; }")
        window.alta("factory", "decide", run, "--block", "second", "--port", "done")
        return f"a real flow ran on round the card grown to {natural['card']} and made taller to {induced['card']}, from {first['at']} to {second['at']} of {first['time']} ms; {seen['animations']} animations and {seen['pieces']} pieces of a paused flow left the mass round second"

    def manages_the_plugin():
        # The settings page of the Factory, in the Settings of CodeAlta: the service runs, the samples install into the
        # shared folder of this test, and the skill of the plugin is there.
        window.eval("() => { document.querySelector('button[title^=\"Settings\"]').click(); return true; }")
        window.until("() => [...document.querySelectorAll('nav[aria-label=\"Settings pages\"] button')].some(b => b.textContent.trim() === 'Factory')", "Factory in the Settings")
        window.eval("() => { [...document.querySelectorAll('nav[aria-label=\"Settings pages\"] button')].find(b => b.textContent.trim() === 'Factory').click(); return true; }")
        window.until("() => /Running/.test(document.querySelector('.ff-settings .ff-card-head')?.innerText ?? '')", "the service runs", 30)
        window.until("() => document.querySelector('.ff-skill')?.closest('.ff-card').innerText.includes('available')", "the skill of the plugin")
        window.until("""() => document.querySelector('.ff-updates')?.innerText.includes('Automatic checks are off')
            && !document.querySelector('.ff-update') && document.querySelector('.ff-updates').innerText.includes('Check for updates')
            && !document.querySelector('.ff-updates').innerText.includes('Update now')""", "development builds do not offer automatic updates")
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
    check("A decision makes the mass flow to the next block and on along its card as that grows, a flow no frame ends leaves the masses of now, and the mass at rest is translucent and glows as massLook says, over its block, a selected one too", flows_and_rests)
    check("The settings page shows the service, installs the samples and finds the skill", manages_the_plugin)
    if agent:
        check("An agent asks, the Steps tab answers, its result reads as Markdown, and its archived session opens", answers_a_question)
    # The additional fixture workflows and run must not change the legacy editor/list checks.
    invocation_run = None

    def invocation_details():
        nonlocal invocation_run
        invocation_run = opens_the_same_invocation_as_cli()

    check("The caller card and CLI show the same invocation and decision, with structured check output", invocation_details)
    check("Insights separates root checks and decisions from those of its subflows", counts_checks_at_their_own_level)
    check("A decision inside a subflow shows what it is about and takes a note, from its row and from its step", decides_inside_a_subflow)
    check("Factory detects a legacy child, offers the migration skill and refreshes after migration", suggests_migration_without_running_an_agent)
    check("The canvas works in a window of its own, in the view it was in", moves_to_its_own_window)
    check("The canvas works again when moved back to the main window", moves_back)


if __name__ == "__main__":
    main()