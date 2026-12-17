#!/usr/bin/env python3
"""Continues a run with a changed workflow, with real agents, in a throwaway CodeAlta profile.

A small product stands in for a real one: a lead agent builds it in the worktree of its run and commits nothing, a
gate (a command) checks it and leaves evidence git ignores, with an id of its own, a reviewer who reads only the gate
reviews it, a recorder writes the record, and the run waits for its owner. Then the project moves on: the workflow gets
a stricter reviewer and one more, in the format after, a tool changes, and the project adds a file the worktree has too.
The run is continued from the start (--fresh), migrated to the workflow as it is now (--migrate): first as a preview that
must change nothing, after one without --migrate that must stay on the version of the run and name the newer one, then for
real, with a small task: change one label, keep everything else. The new run must go on in the same worktree, on the same product, with the
gate and every review anew, with reviewers who are told no earlier verdict and judge by the evidence of this run, up to
its own owner.

Then the recorder is told more, and that run is continued where it stood, migrated: at its owner, with the results of its blocks
carried over and its task kept. The owner sends the work back with a note. The lead must be told the carried results
and the note, and the reviewers that follow only the gate they read.

Last, the recorder is told something else, and that run is continued without --migrate behind its owner, at the
beginning of its way back (--from owner.rework): the new run goes on with the version the run had, so its recorder is not
told the new words; it crosses that connection, which counts as its second way back, across the runs, and its lead is told
who put the token there.

Installs the plugin and the service of this checkout into the throwaway profile (scripts/factory_window.py) and starts
CodeAlta Desktop on it beside the one in use. Nothing of ~/.alta is used. The agents are Claude Code, through the
signed-in claude CLI: this costs some cents and takes several minutes.

Usage: scripts/continue-smoke.py [--alta <path of alta>] [--keep] [--model claude-code:sonnet]
"""
import argparse, glob, hashlib, json, os, re, shutil, subprocess, sys, time

from factory_window import Instance

results = []


def check(name, passed, detail=""):
    results.append(("PASS" if passed else "FAIL", name, "" if passed else detail))
    return passed


def git(folder, *args):
    return subprocess.run(["git", "-c", "user.name=smoke", "-c", "user.email=smoke@example.invalid", *args], cwd=folder, check=True, capture_output=True, text=True).stdout.strip()


def digest(path):
    with open(path, "rb") as f:
        return hashlib.sha256(f.read()).hexdigest()


# The gate of the product. It fails when the level is gone or shorter than it was built, or when the sentinel, a new
# file deep in the product that git does not know, is gone or reads otherwise than the first time the gate saw it. Each
# time it runs it leaves evidence under an id of its own, which git ignores, and says the label it observed.
CHECK = '''import hashlib, json, os, sys, uuid
problems = []
rows = [line for line in open("Game/level.txt").read().splitlines() if line.strip()] if os.path.exists("Game/level.txt") else []
if len(rows) < 5: problems.append("the level has fewer than five rows")
sentinel = "Game/Assets/deep/sentinel.txt"
seen = hashlib.sha256(open(sentinel, "rb").read()).hexdigest() if os.path.exists(sentinel) else None
os.makedirs("Evidence", exist_ok=True)
first = os.path.join("Evidence", "sentinel.sha256")
if seen is None: problems.append("the sentinel is gone")
elif not os.path.exists(first): open(first, "w").write(seen)
elif open(first).read() != seen: problems.append("the sentinel changed")
label = open("Game/hud.txt").read().strip().split(":", 1)[-1].strip() if os.path.exists("Game/hud.txt") else ""
gate = "gate-" + uuid.uuid4().hex[:8]
os.makedirs(os.path.join("Evidence", gate))
os.makedirs("cache", exist_ok=True)
path = os.path.join("Evidence", gate, "metrics.json")
json.dump({"gate": gate, "label": label, "rows": len(rows), "sentinel": seen, "problems": problems, "tool": "%s"}, open(path, "w"))
open(os.path.join("Evidence", "current.txt"), "w").write(gate)
open(os.path.join("cache", "import.bin"), "w").write("cache")
print("evidence:", path, "gate:", gate, "label:", label, "problems:", problems or "none")
sys.exit(1 if problems else 0)
'''

def workflow(model, version, later):
    """The workflow of the product: as the first run has it, in the format before, and as it is later."""
    agent = lambda id, prompt, ports, reads=None: {"id": id, "type": "agent", "model": model, "reasoning": "low", "prompt": prompt, "ports": ports, **({"reads": reads} if reads else {})}
    reviewers = [agent("visual", "Judge only the files as they are now. Name, from the evidence the gate produced just now, its path, the id of the gate and the label it observed. "
                                 "Choose rework when there is no evidence of now, or when it contradicts the task." if later
                       else "Read Game/level.txt and say what you saw.", ["pass", "rework"], ["unity"])]
    if later:
        reviewers.append(agent("play", "Judge only the files as they are now: is there a way from S to E in Game/level.txt? Choose rework when there is none.", ["pass", "rework"], ["unity"]))
    blocks = [agent("lead", "Do what the task says, in this worktree. Do not commit, and do not run tools/check.py.", ["verify"]),
              {"id": "unity", "type": "command", "command": "python3 tools/check.py"}, *reviewers,
              agent("record", "Append one line to docs/playtests.md that says what was built and checked in this round. Change nothing else.", ["ready"]),
              {"id": "owner", "type": "wait", "ports": ["approve", "rework"]}]
    ids = [r["id"] for r in reviewers]
    connections = [("start", "next", "lead"), ("lead", "verify", "unity"), ("unity", "fail", "lead"), ("unity", "pass", ids[0])]
    for index, id in enumerate(ids):
        connections += [(id, "rework", "lead"), (id, "pass", ids[index + 1] if index + 1 < len(ids) else "record")]
    connections += [("record", "ready", "owner"), ("owner", "rework", "lead"), ("owner", "approve", "end")]
    return {"version": version, "displayName": "Develop, review and decide", "worktree": True, "keepWorktree": True, "runsChecks": True,
            "inputs": [{"name": "target", "choices": ["game", "editor"], "default": "editor"}],
            "blocks": blocks, "connections": [{"from": f, "port": p, "to": t} for f, p, t in connections]}


def prepare(base, model):
    """A local project in git without an origin: a prompt, a label, a tool, a record, and the workflow in the format before."""
    project = os.path.join(base, "little-game")
    for folder in ("docs", "tools", "Game", os.path.join(".alta", "factory", "workflows", "develop")):
        os.makedirs(os.path.join(project, folder))
    files = {".gitignore": "Evidence/\ncache/\n", "README.md": "# A little game\n", "docs/playtests.md": "# Playtests\n", "Game/hud.txt": "label: Score\n",
             "PROMPT.md": "The game is one level, a text map in Game/level.txt: rows of the same width, '#' for walls, '.' for floor, one S and one E, with a way between them. "
                          "Beside it write Game/level.txt.meta with one line `guid: level-1`, docs/limits.json with `{\"rows\": <number of rows>}`, "
                          "and Game/Assets/deep/sentinel.txt with one line `sentinel 7341`. Add a line about the level to README.md.\n",
             "tools/check.py": CHECK % "v1"}
    for path, text in files.items():
        with open(os.path.join(project, path), "w") as f:
            f.write(text)
    with open(os.path.join(project, ".alta", "factory", "workflows", "develop", "workflow.json"), "w") as f:
        json.dump(workflow(model, 2, False), f, indent=2)
    git(project, "init", "-q", "-b", "main")
    git(project, "add", "-A")
    git(project, "commit", "-q", "-m", "A little game")
    return project


def main():
    options = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    options.add_argument("--alta", default=shutil.which("alta") or "alta", help="the alta of CodeAlta Desktop")
    options.add_argument("--keep", action="store_true", help="keep the profile, the project and the service folder")
    options.add_argument("--model", default="claude-code:sonnet", help="the model of the agents")
    args = options.parse_args()
    instance = Instance(args.alta, lambda base: prepare(base, args.model), '[providers.claude-code]\ntype = "claude-code"\n', args.keep)
    with instance:
        try:
            steps(instance.window, instance.project, instance.home, args.model)
        except (AssertionError, TypeError, KeyError, OSError) as error:
            check("The run got as far as the next step", False, f"{type(error).__name__}: {error}")
    for status, name, detail in results:
        print(f"{status:5}  {name}" + (f"  — {detail}" if detail else ""))
    if args.keep:
        print("Kept " + instance.base)
    sys.exit(1 if any(status == "FAIL" for status, _, _ in results) else 0)


def steps(window, project, home, model):
    def factory(*args, stdin=None):
        """An alta factory command of the window, as a person in a terminal runs it: its result, or its error as a text."""
        text = window.call("alta", {"args": ["factory", *args, "--project", project] if args[0] in ("start", "list") else ["factory", *args], **({"stdin": stdin} if stdin is not None else {})})
        for line in text.splitlines():
            if line.startswith('{"type":"factory.'):
                record = json.loads(line)
                return record.get("result", record.get("message"))
        return text

    def at_owner(run, minutes):
        deadline = time.time() + minutes * 60
        while time.time() < deadline:
            shown = factory("show", run)
            if shown["status"] == "blocked":
                raise AssertionError(f"the run {run} stopped: {shown.get('error')}")
            if "owner" in shown["waiting"] and any(b["block"] == "owner" and b["status"] == "waiting" for b in shown["blocks"]):
                return shown
            time.sleep(5)
        raise AssertionError(f"waited in vain: the run {run} reaches its owner")

    # Everything a session was told and said is in its file of the profile: of the latest round the run ran itself, not
    # of one it carried over.
    def session(run, block):
        id = [b["session"] for b in run["blocks"] if b["block"] == block and not b.get("carriedFrom")][-1]
        return open(glob.glob(os.path.join(os.path.dirname(home), "profile", "sessions", "**", id + ".jsonl"), recursive=True)[0]).read()

    # The latest result of a block of a run.
    said = lambda run, block: next((b.get("output") or "" for b in reversed(run["blocks"]) if b["block"] == block), "")

    # The blocks a prompt names among the results of the blocks so far, as the session file keeps the prompt: a string of
    # JSON, its line breaks written as \n. Empty when the section is not there, or the file keeps it otherwise.
    def results_told(text):
        named = []
        for part in text.split("Results of the blocks so far (the latest of each, the newest last):")[1:]:
            # The section ends at an empty line, or where the string of the prompt ends: at a quote that is not escaped.
            section = re.split(r'(?<!\\)"', part.split("\\n\\n")[0])[0]
            named += re.findall(r"\\n- ([A-Za-z0-9_.-]+) \(", section)
        return named

    # Whether a prompt gave the result of the gate that wrote this evidence: among the results, or as the reason the block
    # runs. Not the evidence anywhere in the session, which an agent may have read in the worktree itself. The file may
    # write an apostrophe as \u0027, as .NET does.
    def gate_told(text, gate):
        return any(gate in part.split("\\n")[0] for part in re.split(r"\\n- unity \(|because (?:'|\\u0027)unity(?:'|\\u0027) chose", text)[1:])

    # What marks the result of an agent wherever it is written, also inside the text of a file of JSON: the longest run
    # of plain characters of its summary.
    def mark(run, block):
        summary = json.loads(said(run, block) or "{}").get("summary") or ""
        return max(re.findall(r"[A-Za-z0-9 ,.:;()/_-]{12,}", summary), key=len, default="")

    deadline = time.time() + 60
    while not any(r.get("type") == "factory.list" for r in window.alta("factory", "list", "--project", project)):
        assert time.time() < deadline, "the Factory service answers"
        time.sleep(0.5)

    # The first run builds the product and waits for its owner.
    first = factory("start", "--workflow", "develop", "--input", "target=game", "--stdin", stdin="GAME: read PROMPT.md and build what it says: a first level of five rows of seven characters.")["id"]
    before = at_owner(first, 12)
    worktree = before["worktree"]
    inside = lambda *path: os.path.join(worktree, *path)
    check("The first run built the product in a worktree of its own and waits for its owner",
          worktree and all(os.path.exists(inside(*p)) for p in (("Game", "level.txt"), ("Game", "Assets", "deep", "sentinel.txt"))) and git(worktree, "status", "--porcelain") != "", json.dumps(before["waiting"]))
    marks = [mark(before, block) for block in ("lead", "visual", "record")]
    check("Its lead, its reviewer and its recorder each said what they did", all(marks), json.dumps(marks))
    time.sleep(3)
    kept = (factory("show", first).get("checkpoints") or [{}])[-1]
    changed = (kept.get("repos") or [{}])[0].get("changed") or []
    check("The checkpoint of the wait block holds the files as they are there, the record after the gate included, and nothing git ignores",
          kept.get("kind") == "wait" and {"docs/playtests.md", "Game/level.txt", "Game/Assets/deep/sentinel.txt", "README.md"} <= set(changed)
          and not any(p.startswith(("Evidence/", "cache/")) for p in changed), json.dumps(kept)[:400])
    evidence = open(inside("Evidence", "current.txt")).read()
    product = {path: digest(inside(*path.split("/"))) for path in ("Game/level.txt", "Game/level.txt.meta", "Game/Assets/deep/sentinel.txt", "README.md", "docs/limits.json")}

    # The project moves on: a stricter reviewer and one more, in the format after; a tool; a file of its own at a path the worktree has too.
    with open(os.path.join(project, ".alta", "factory", "workflows", "develop", "workflow.json"), "w") as f:
        json.dump(workflow(model, 3, True), f, indent=2)
    with open(os.path.join(project, "tools", "check.py"), "w") as f:
        f.write(CHECK % "v2")
    with open(os.path.join(project, "docs", "limits.json"), "w") as f:
        f.write('{"rows": 9}\n')
    git(project, "add", "tools/check.py", "docs/limits.json")
    git(project, "commit", "-q", "-m", "A stricter check")
    with open(os.path.join(project, "PROMPT.md"), "a") as f:
        f.write("A second level may follow.\n")

    def state():
        return (git(project, "for-each-ref", "--format=%(refname) %(objectname)"), git(worktree, "status", "--porcelain"), git(worktree, "rev-parse", "HEAD", "--abbrev-ref", "HEAD"),
                open(git(worktree, "rev-parse", "--path-format=absolute", "--git-path", "index"), "rb").read(), factory("show", first)["status"])
    seen = state()
    # Without --migrate, the run would go on with the version it has: the preview names the newer one beside it.
    kept_version = factory("continue", first, "--dry-run", "--fresh")
    check("Without --migrate the preview stays on the version of the run and names the newer one",
          kept_version.get("migrate") is False and "play" in ((kept_version.get("changes") or {}).get("added") or [])
          and "play" not in [b["id"] for b in kept_version.get("blocks") or []] and not kept_version.get("migrateFaults") and not kept_version.get("faults"),
          json.dumps({k: kept_version.get(k) for k in ("migrate", "changes", "migrateFaults", "faults")})[:500])
    preview = factory("continue", first, "--dry-run", "--fresh", "--migrate")
    drift = preview.get("drift") or {}
    check("The preview can continue the run and says where the workflow comes from and where the new run works",
          preview.get("refused") is None and not preview.get("faults") and preview.get("worktree") == worktree and preview.get("workflowFolder", "").startswith(os.path.realpath(project)), json.dumps(preview)[:400])
    check("The preview says the value the new run starts with, and that it comes from the run", preview.get("inputs") == [{"name": "target", "value": "game", "from": "run"}], json.dumps(preview.get("inputs")))
    check("The preview tells what the project has that the worktree does not, what is not committed there, and the one path changed on both sides",
          "tools/check.py" in drift.get("project", []) and "PROMPT.md" in drift.get("uncommitted", []) and drift.get("overlap") == ["docs/limits.json"], json.dumps(drift)[:400])
    check("The preview names nothing as acting outward, and the agents and the gate as blocks it cannot judge, of the workflow and of the run",
          not preview.get("possible") and preview.get("unclear") == ["lead", "unity", "visual", "play", "record"] and preview.get("unclearRan") == ["lead", "unity", "visual", "record"],
          json.dumps({k: preview.get(k) for k in ("possible", "unclear", "unclearRan")}))
    check("The preview changed nothing: not the references, not the worktree, not its index, not the run", state() == seen)
    task = "HUD: work on what is there. Change only the label in Game/hud.txt from Score to Points. Keep every other change and every new file as it is. Do not commit, act outward or approve anything."
    stale = factory("continue", first, "--confirm", "0" * 64, "--fresh", "--migrate", "--stdin", stdin=task)
    check("A confirmation that is not of this preview continues nothing", isinstance(stale, str) and "changed since the preview" in stale and factory("show", first)["status"] == "running", str(stale)[:200])
    aimed = factory("continue", first, "--confirm", preview["confirmation"], "--fresh", "--migrate", "--input", "target=editor", "--stdin", stdin=task)
    check("Nor does the confirmation of this preview with another value of an input", isinstance(aimed, str) and "changed since the preview" in aimed and factory("show", first)["status"] == "running", str(aimed)[:200])
    unmigrated = factory("continue", first, "--confirm", preview["confirmation"], "--fresh", "--stdin", stdin=task)
    check("Nor without --migrate", isinstance(unmigrated, str) and "changed since the preview" in unmigrated and factory("show", first)["status"] == "running", str(unmigrated)[:200])

    # Continued: a new run with the workflow as it is now, in the same worktree.
    next_run = factory("continue", first, "--confirm", preview["confirmation"], "--fresh", "--migrate", "--stdin", stdin=task)
    check("Continuing gives a new run that continues the first, in its worktree, with its value of the input",
          isinstance(next_run, dict) and next_run.get("continues") == first and next_run.get("worktree") == worktree and (next_run.get("inputs") or {}).get("target") == "game", str(next_run)[:300])
    ended = factory("show", first)
    check("The first run ended as continued, names its successor and keeps where it worked",
          (ended["status"], ended.get("outcome"), ended.get("continuedBy"), ended.get("worktree")) == ("finished", "continued", next_run["id"], worktree), json.dumps({k: ended.get(k) for k in ("status", "outcome", "continuedBy")}))
    check("The worktree is on the same commit and branch as before", git(worktree, "rev-parse", "HEAD", "--abbrev-ref", "HEAD") == seen[2])
    after = at_owner(next_run["id"], 15)
    blocks = [b["block"] for b in after["blocks"]]
    check("The gate and every block of the new workflow ran afresh, the new reviewer too, and the run stops at its own owner",
          blocks[:2] == ["lead", "unity"] and {"visual", "play", "record"} <= set(blocks) and blocks[-1] == "owner", json.dumps(blocks))
    sessions = lambda run: {b["session"] for b in run["blocks"] if b.get("session")}
    check("The agents of the new run work in sessions of their own", sessions(after) and not (sessions(after) & sessions(before)), json.dumps(sorted(sessions(after))))

    # What the agents of the new run were told: the lead the history, a reviewer the gate of then and of now, and no verdict.
    lead, reviews = session(after, "lead"), [session(after, "visual"), session(after, "play")]
    check("The lead of the new run was told what the first run left, as history", f"continues the run {first}" in lead and "history, not an approval" in lead and all(said in lead for said in marks), json.dumps(marks))
    check("A reviewer of the new run was told of the gate of the first run, and of no result of its lead, its reviewer or its recorder",
          all(f"continues the run {first}" in told and evidence in told and not any(said in told for said in marks) for told in reviews), json.dumps(marks))
    current = open(inside("Evidence", "current.txt")).read()
    judged = said(after, "visual")
    check("The reviewer judged by the evidence of this run: it names its gate and the label it observed, not the gate of the first run",
          current != evidence and current in judged and "Points" in judged and evidence not in judged, judged[:400])

    # The product: the one label changed, everything else as it was, nothing committed.
    check("The lead changed the label and nothing else of the product", open(inside("Game", "hud.txt")).read().strip() == "label: Points"
          and {path: digest(inside(*path.split("/"))) for path in product} == product, git(worktree, "status", "--porcelain"))
    gates = [name for name in os.listdir(inside("Evidence")) if name.startswith("gate-")]
    metrics = json.load(open(inside("Evidence", current, "metrics.json")))
    check("The evidence of the first run is still there, beside that of this run, which the gate wrote for the files as they are now",
          evidence in gates and current in gates and (metrics.get("label"), metrics.get("problems")) == ("Points", []), json.dumps(metrics))
    check("The worktree still has its own copy of the tool: the Factory copied nothing there", metrics.get("tool") == "v1" and "v1" in open(inside("tools", "check.py")).read())
    refused = factory("cleanup", first)
    check("Cleaning up after the first run leaves the worktree to the run that continues it", isinstance(refused, str) and next_run["id"] in refused and os.path.isdir(worktree), str(refused)[:200])
    reference = (ended.get("checkpoints") or [{}])[-1].get("repos", [{}])[0].get("ref", "")
    check("What the first run handed over is kept in git, in no branch", reference.startswith(f"refs/factory/{first}/") and git(project, "rev-parse", "--verify", reference) != ""
          and git(project, "branch", "--all", "--contains", reference) == "", reference)

    # Where it stood: the recorder is told more, and the run that waits for its owner goes on there, with what its blocks gave.
    second = next_run["id"]
    path = os.path.join(project, ".alta", "factory", "workflows", "develop", "workflow.json")
    changed_flow = json.load(open(path))
    next(b for b in changed_flow["blocks"] if b["id"] == "record")["prompt"] += " Name the label of the HUD in that line."
    with open(path, "w") as f:
        json.dump(changed_flow, f, indent=2)
    stood = factory("continue", second, "--dry-run", "--migrate")
    carried = {c["block"]: c for c in stood.get("carried") or []}
    check("The preview goes on where the run stood, at its owner, and carries the result of every block before it, the changed recorder named so",
          not stood.get("fresh") and stood.get("entries") == ["owner"] and set(carried) == {"lead", "unity", "visual", "play", "record"}
          and carried["record"].get("changed") and not any(c.get("changed") for b, c in carried.items() if b != "record") and not stood.get("faults"),
          json.dumps({k: stood.get(k) for k in ("fresh", "entries", "carried", "faults", "refused")})[:600])
    third = factory("continue", second, "--confirm", stood["confirmation"], "--migrate")
    check("Continuing without a task gives a run that keeps the task, stands at the owner and carries the results",
          isinstance(third, dict) and third.get("continues") == second and third.get("task") == after.get("task")
          and {b["block"] for b in third["blocks"] if b.get("carriedFrom") == second} == set(carried), str(third)[:400])
    third = at_owner(third["id"], 3)
    note = "NOTE-4712: the HUD label must read Points everywhere, also in README.md."
    factory("decide", third["id"], "--block", "owner", "--port", "rework", "--note", note)
    deadline = time.time() + 120
    while not any(b["block"] == "lead" and not b.get("carriedFrom") for b in factory("show", third["id"])["blocks"]):
        assert time.time() < deadline, "the owner sends the work back to the lead"
        time.sleep(3)
    reworked = at_owner(third["id"], 15)
    gave = [mark(after, block) for block in ("lead", "visual", "play", "record")]
    lead = session(reworked, "lead")
    check("The lead was told why it runs, the note of the owner, and the results its run carried over, named so",
          note in lead and f"carried over from run {second}" in lead and all(said in lead for said in gave), json.dumps(gave))
    # Each reviewer was told, among the results, nothing but the gate (the block that led here is said as why it runs, and
    # left out of them), and the gate of now: the evidence the latest gate wrote. Nothing of the lead, the recorder or the
    # other reviewer, of this run or the one before, nor the owner's note.
    latest = open(inside("Evidence", "current.txt")).read()
    fresh = {block: mark(reworked, block) for block in ("lead", "visual", "play", "record")}
    for reviewer, other in (("visual", "play"), ("play", "visual")):
        told = session(reworked, reviewer)
        kept_apart = [said for said in gave + [fresh["lead"], fresh[other]] if said and said in told]
        check(f"The reviewer {reviewer} was told the latest gate and its evidence, and no result of the lead, the recorder or the other reviewer, carried or new",
              set(results_told(told)) <= {"unity"} and gate_told(told, latest) and not kept_apart and note not in told,
              json.dumps({"results": results_told(told), "latest": latest, "found": kept_apart}))
    ran = [b["block"] for b in reworked["blocks"] if not b.get("carriedFrom")]
    check("The run ran from the owner's way back on, and stands at its owner again", ran[0] == "owner" and ran[1] == "lead" and ran[-1] == "owner", json.dumps(ran))

    # Behind the owner, without --migrate: the token goes on at the beginning of its way back to the lead, which counts,
    # with the version of the workflow the run has, although the recorder is told something new in the file now.
    fourth_from = reworked["id"]
    counted = [r for r in reworked.get("returns") or [] if (r["from"], r["port"], r["to"]) == ("owner", "rework", "lead")]
    check("The run counts the one way back its owner took", [(r["count"], r["limit"]) for r in counted] == [(1, 2)], json.dumps(reworked.get("returns")))
    unmigrated_word = "UNMIGRATED-5521"
    changed_flow = json.load(open(path))
    next(b for b in changed_flow["blocks"] if b["id"] == "record")["prompt"] += f" Begin the line with {unmigrated_word}."
    with open(path, "w") as f:
        json.dump(changed_flow, f, indent=2)
    behind = factory("continue", fourth_from, "--dry-run", "--from", "owner.rework")
    check("The preview without --migrate stays on the version of the run and names the recorder as changed in the file",
          behind.get("migrate") is False and [c["block"] for c in (behind.get("changes") or {}).get("changed") or []] == ["record"], json.dumps(behind.get("changes"))[:400])
    check("The preview behind the owner crosses its way back to the lead, as the second of two, and passes the owner by rework",
          not behind.get("faults") and behind.get("refused") is None and behind.get("entries") == []
          and behind.get("crossed") == [{"from": "owner", "port": "rework", "to": "lead", "back": True, "count": 2, "limit": 2}]
          and (behind.get("passed") or [{}])[-1] == {"block": "owner", "port": "rework", "rerouted": False}
          and [t["at"] for t in behind.get("tokens") or []] == ["lead"], json.dumps({k: behind.get(k) for k in ("faults", "refused", "entries", "crossed", "passed", "tokens")})[:600])
    fourth = factory("continue", fourth_from, "--confirm", behind.get("confirmation", ""), "--from", "owner.rework")
    check("Continuing behind the owner gives a run whose walk says the crossing", isinstance(fourth, dict) and (fourth.get("walk") or {}).get("crossed") == behind.get("crossed"), str(fourth)[:400])
    fourth = at_owner(fourth["id"], 15)
    check("That run went on with the version of the run before: its recorder was not told the words new in the file, whose change it names",
          unmigrated_word not in session(fourth, "record") and fourth.get("workflowChanged") is True and f"continues the run {fourth_from}" in session(fourth, "lead")
          and "with the same workflow" in session(fourth, "lead"), json.dumps({"workflowChanged": fourth.get("workflowChanged")}))
    lead = session(fourth, "lead")
    check("The lead of that run was told that a person put the token behind the owner by rework, and the note of that decision",
          re.search(r"A person put the token behind (?:'|\\u0027)owner(?:'|\\u0027) by (?:'|\\u0027)rework(?:'|\\u0027) when continuing the run", lead) is not None and note in lead, lead[-600:])
    first_lead = next(b for b in fourth["blocks"] if b["block"] == "lead" and not b.get("carriedFrom"))
    check("The round of the lead came back by the crossing, and the connection counts it",
          first_lead.get("sentBack") and (first_lead.get("cause") or {}).get("crossed") is True
          and [(r["count"], r["limit"]) for r in fourth.get("returns") or [] if (r["from"], r["port"], r["to"]) == ("owner", "rework", "lead")] == [(2, 2)],
          json.dumps({"cause": first_lead.get("cause"), "returns": fourth.get("returns")}))


if __name__ == "__main__":
    main()
