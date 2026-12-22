#!/usr/bin/env python3
"""The pictures of the docs (docs/img), taken from a CodeAlta Desktop of their own.

Starts CodeAlta Desktop on a throwaway profile with the Factory of this checkout (scripts/factory_window.py), puts the
runs of a made-up project into the database of its service, and takes each picture in the dark and in the light theme.
No agent runs and nothing is asked of a model: what the runs show (their steps, what they cost, what a review found,
what a person decided) is written by this script, so a picture is the same each time it is taken. Nothing of ~/.alta
is used.

Usage: scripts/doc-pictures.py [--alta <path of alta>] [--only <name>,<name>] [--out <folder>] [--hold]
Needs CodeAlta Desktop (alta on PATH, or --alta), the .NET SDK, git, python3, cwebp (the WebP tools) and a screen of
scale 1 whose work area holds a picture: the window goes there, and a capture of another size is refused. The pictures are
listed in docs/operations.md, "The pictures of the docs". --hold keeps the window open after the pictures, to work on
a scene: it writes where the window is to the file it names and ends when that file is removed.
"""
import argparse, base64, datetime, json, os, shutil, sqlite3, subprocess, sys, tempfile, time

from factory_window import PREVIEW_READ, Instance, drag, open_canvas

# A picture is 1680x1050: the window at 1344x840 points, zoomed to 125% so that its texts read well in a page of the docs.
WIDTH, HEIGHT, ZOOM = 1680, 1050, "125%"
CLICK = """(selector, text) => { const el = [...document.querySelectorAll(selector)].find(e => e.textContent.trim().startsWith(text));
    if (!el) return false; el.click(); return true; }"""


def click(window, selector, text, what=None):
    window.until(f"() => ({CLICK})({json.dumps(selector)}, {json.dumps(text)})", what or f"{text} in {selector}", 20)


# ----------------------------------------------------------------------------------------------------------------------
# The project and its runs
# ----------------------------------------------------------------------------------------------------------------------

def prepare(base):
    """The project of the pictures: a small library of books, with the sample workflows of the Factory."""
    project = os.path.join(base, "bookshelf")
    os.makedirs(os.path.join(project, "src"))
    with open(os.path.join(project, "README.md"), "w") as f:
        f.write("# bookshelf\n\nA small library: the books of a household, and who borrowed which.\n")
    with open(os.path.join(project, "src", "library.js"), "w") as f:
        f.write("export class Library {\n    constructor() { this.books = new Map(); }\n    add(isbn, title) { this.books.set(isbn, {title, lentTo: null}); }\n}\n")
    subprocess.run(["git", "init", "-q"], cwd=project, check=True)
    subprocess.run(["git", "add", "-A"], cwd=project, check=True)
    subprocess.run(["git", "-c", "user.name=bookshelf", "-c", "user.email=bookshelf@example.invalid", "commit", "-q", "-m", "A library of books"], cwd=project, check=True)
    return project


def product(home, base, project, run):
    """Gives a run that waits for its owner what a run that works leaves: a worktree of its own with work that is not
    committed, while the project moved on. Such a run can be continued in its worktree."""
    def git(folder, *args):
        subprocess.run(["git", "-c", "user.name=bookshelf", "-c", "user.email=bookshelf@example.invalid", *args], cwd=folder, check=True, stdout=subprocess.DEVNULL)
    with open(os.path.join(project, ".gitignore"), "w") as f:
        f.write("coverage/\n")
    git(project, "add", "-A")
    git(project, "commit", "-q", "-m", "The workflows of the Factory")
    worktree = os.path.join(base, "worktrees", "quiet-harbor")
    git(project, "worktree", "add", "-q", "-b", "alta/quiet-harbor", worktree)
    with open(os.path.join(worktree, "src", "library.js"), "a") as f:
        f.write("\nexport function borrowedBy(library, isbn) { return library.books.get(isbn)?.lentTo ?? null; }\n")
    with open(os.path.join(worktree, "src", "library.test.js"), "w") as f:
        f.write("import {borrowedBy} from './library.js';\n")
    os.makedirs(os.path.join(worktree, "coverage"))
    with open(os.path.join(worktree, "coverage", "lcov.info"), "w") as f:
        f.write("TN:\n")
    os.makedirs(os.path.join(project, "docs"))
    with open(os.path.join(project, "docs", "review-checklist.md"), "w") as f:
        f.write("# What a review checks\n")
    git(project, "add", "-A")
    git(project, "commit", "-q", "-m", "A checklist for reviews")
    db = sqlite3.connect(os.path.join(home, "factory.db"), timeout=30)
    db.execute("update runs set Worktree = ?, WorktreeBranch = ? where Id = ?", (os.path.realpath(worktree), "alta/quiet-harbor", run))
    db.commit()
    db.close()


def stamp(now, minutes):
    """A time of the database: so many minutes before now, in UTC."""
    return (now - datetime.timedelta(minutes=minutes)).strftime("%Y-%m-%d %H:%M:%S.%f")


def usage(model, input_tokens, output_tokens, cost, seconds, turns=1, tools=12):
    return {"turns": turns, "models": [model], "inputTokens": input_tokens, "outputTokens": output_tokens, "cachedInputTokens": int(input_tokens * 0.8),
            "reasoningTokens": int(output_tokens * 0.3), "cost": cost, "costUnit": "USD", "toolCalls": tools, "durationMs": seconds * 1000, "promptChars": 6200}


CHECKS = lambda failed=None: {"revision": {"head": "6550c0a1462edd48aee52b0b3dee2500113ffb53", "tree": "63c801be4ed3acb35b72158ce4afa82492ebd724", "changed": False},
    "summary": "3 of 3 checks passed." if not failed else f"{failed} failed.", **({"failed": failed} if failed else {}), "checks": [
    {"name": "build", "status": "pass", "seconds": 6.1, "output": "Built 14 modules in 5.9 s."},
    {"name": "format", "status": "fail" if failed == "format" else "pass", "seconds": 1.4, **({"output": "src/library.js: line 41 is not formatted."} if failed == "format" else {})},
    {"name": "tests", "status": "skip" if failed == "format" else "fail" if failed == "tests" else "pass", "seconds": 0 if failed == "format" else 9.8,
     **({"output": "1 failing: Library.return leaves the book lent when the friend is unknown."} if failed == "tests" else {})}]}
BRIEF = ("**{title}**\n\nThe change adds `{method}` to `src/library.js` with tests for a book that is lent, one that is not, and an unknown ISBN. "
         "The checks passed and the review found nothing missing. The pull request is {pr}.\n\n**approve** merges it once its checks are green.")


def story(kind, number, title, method, minutes, model="claude-opus-5-5"):
    """The rows of one run of issue-to-merge, as (block, round, status, port, output, started, ended, more) with the
    times in minutes before now. kind: what happened to it."""
    pr = f"https://github.com/example/bookshelf/pull/{number + 20}"
    t = minutes
    rows, events = [], []

    def add(block, round, status, port, output, took, **more):
        nonlocal t
        rows.append((block, round, status, port, output, t, None if status in ("running", "waiting", "asking") else t - took, more))
        t -= took

    if kind == "asking":
        asked = "Should `" + method + "` count the days from the day the book was lent, or from the day it was due back? The issue says \"overdue since\", and the tests would differ."
        add("implement", 0, "asking", None, None, 0, question=asked, dialog=[{"question": asked, "askedAt": "{asked}"}],
            usage=usage(model, 143000, 5200, 0.27, 95))
        return rows, events

    implement = lambda round, more=None, **extra: add("implement", round, "done", "next", {"summary": f"Added {method} with its tests.", **(more or {})}, 2.6 if round == 0 else 1.2,
        usage=usage(model, 212000 if round == 0 else 96000, 9100 if round == 0 else 3800, 0.41 if round == 0 else 0.19, 150 if round == 0 else 70), **extra)
    def gates(round, failed=None, **extra):
        private = CHECKS(failed)
        public = {"summary": private["summary"]}
        if failed:
            public["detail"] = next(c["output"] for c in private["checks"] if c["status"] == "fail")
        add("gates", round, "done", "fail" if failed else "pass", public, 0.3, gate_checks=private, **extra)
    review = lambda round, port, more=None, **extra: add("review", round, "done", port, {"summary": "Nothing essential is missing." if port == "pass" else "A test is missing.", **(more or {})}, 0.5,
        usage=usage("claude-fable-5-2", 68000, 1900, 0.14 if round == 0 else 0.11, 26, tools=6), **extra)
    after = lambda block, port, round=0: {"cause": {"block": block, "port": port, "round": round}}

    implement(0)
    if kind == "running":
        add("gates", 0, "running", None, None, 0, **after("implement", "next"))
        return rows, events
    if kind == "format":
        gates(0, "format", **after("implement", "next"))
        implement(1, {"problem": "A line of the new method was not formatted.", "fault": "work"}, **after("gates", "fail"))
        gates(1, **after("implement", "next", 1))
        review(1, "pass", **after("gates", "pass", 1))
    elif kind == "rework":
        gates(0, **after("implement", "next"))
        review(0, "rework", {"findings": f"- No test covers `{method}` for a book nobody borrowed.", "problem": f"No test covers {method} for a book nobody borrowed.",
            "reasons": REASONS[number % len(REASONS)]}, **after("gates", "pass"))
        implement(1, {"problem": "The test for a book nobody borrowed was missing: the task did not name the case.", "fault": "work"}, **after("review", "rework"))
        gates(1, **after("implement", "next", 1))
        review(1, "pass", **after("gates", "pass", 1))
    else:
        gates(0, **after("implement", "next"))
        review(0, "pass", **after("gates", "pass"))
    last = max(r[1] for r in rows if r[0] == "review")
    if kind == "rework" and number == SHOWN:
        # In the run the pictures open, the first try to publish failed and a person had it tried again: both stay in
        # the events of the run.
        events.append((t, "failed", "publish", 0, None, json.dumps({"de": "Der Turn des Agenten endete als gescheitert.", "en": "The turn of the agent ended as failed."})))
        events.append((t - 0.2, "retry", "publish", 0, {"kind": "canvas"}, json.dumps({"reason": "The turn of the agent ended as failed.", "was": "failed", "fromStart": False})))
        t -= 0.4
    add("publish", 0, "done", "next", {"summary": f"Opened {pr}.", "pullRequest": pr, "head": "4f1c2aa9d0e7b6c5a4f3e2d1c0b9a8f7e6d5c4b3"}, 0.5,
        usage=usage("claude-sonnet-5-5", 41000, 900, 0.05, 31, tools=5), **after("review", "pass", last))
    if kind == "waiting":
        add("approval", 0, "waiting", None, None, 0, brief=BRIEF.format(title=title, method=method, pr=pr), **after("publish", "next"))
        return rows, events
    if kind == "cancelled":
        add("approval", 0, "cancelled", None, None, 1.5, **after("publish", "next"))
        events.append((t, "cancel", None, None, {"kind": "canvas"}, "The issue was a duplicate of #9."))
        return rows, events
    waited = 4.2 if kind != "stopped" else 11
    add("approval", 0, "done", "stop" if kind == "stopped" else "approve", {"port": "stop" if kind == "stopped" else "approve", "by": {"kind": "canvas"}}, waited,
        usage=usage("claude-haiku-5-5", 18000, 420, 0.02, 9, tools=0), **after("publish", "next"))
    events.append((t, "decide", "approval", 0, {"kind": "canvas"}, "stop" if kind == "stopped" else "approve"))
    if kind == "stopped":
        return rows, events
    add("merge", 0, "done", "merged", {"pullRequest": pr, "head": "4f1c2aa9d0e7b6c5a4f3e2d1c0b9a8f7e6d5c4b3", "mergeCommit": "9a8b7c6d5e4f3a2b1c0d9e8f7a6b5c4d3e2f1a0b", "checks": "passed", "branchDeleted": True}, 1.1,
        **after("approval", "approve"))
    add("summarize", 0, "done", "next", {"text": f"{title.rstrip('.')}: `{method}` is there, with tests."}, 0.2, usage=usage("claude-haiku-5-5", 9000, 160, 0.01, 6, tools=0), **after("merge", "merged"))
    add("post", 0, "done", "next", {"url": f"https://github.com/example/bookshelf/issues/{number}#issuecomment-1"}, 0.05, **after("summarize", "next"))
    return rows, events


# Why the review of a run sent the work back, one of these for each run of the kind "rework".
REASONS = [[{"why": "untested", "criterion": "AC-2"}], [{"why": "missing"}], [{"why": "missing"}, {"why": "untested", "criterion": "AC-3"}]]

# (kind, the number of the issue, its title, the method it asks for, minutes ago, verdict). The first six are the runs
# the list shows at its top; the others are the history the Insights view counts, the oldest on an earlier version of
# the workflow.
RUNS = [
    ("waiting", 12, "Show who has a book", "Library.borrowedBy(isbn)", 9, None),
    ("waiting", 14, "Let a friend return a borrowed book", "Library.return(isbn)", 8, None),
    ("asking", 16, "Say since when a book is overdue", "Library.overdueSince(isbn)", 6, None),
    ("running", 15, "Search the books by title", "Library.find(text)", 3.2, None),
    ("rework", 11, "Lend a book to a friend", "Library.lend(isbn, friend)", 31, ("good", "Merged as it was.")),
    ("format", 9, "Keep the ISBN of a book free of spaces", "Library.normalize(isbn)", 52, ("acceptable", "The pull request needed a second look.")),
    ("clean", 10, "Sort the list of books by title", "Library.sorted()", 84, ("good", None)),
    ("cancelled", 13, "List the books a friend has", "Library.booksOf(friend)", 190, None),
] + [(kind, 30 + index, f"{title}", method, 60 * 24 * days + 37 * index, verdict) for index, (kind, title, method, days, verdict) in enumerate([
    ("clean", "Count the books of the library", "Library.count()", 1, ("good", None)),
    ("rework", "Remove a book that was given away", "Library.remove(isbn)", 1, ("acceptable", None)),
    ("clean", "Say whether a book is lent", "Library.isLent(isbn)", 2, None),
    ("format", "Rename a friend in every loan", "Library.renameFriend(old, name)", 2, ("good", None)),
    ("clean", "List the books that are free", "Library.free()", 3, None),
    ("stopped", "Export the library as CSV", "Library.toCsv()", 4, ("bad", "Not what the issue asked for.")),
    ("clean", "Find a book by its ISBN", "Library.get(isbn)", 5, ("good", None)),
    ("rework", "Remember when a book was lent", "Library.lentSince(isbn)", 9, None),
    ("rework", "List the friends who borrowed", "Library.friends()", 10, ("acceptable", None)),
    ("format", "Lend a book for a number of days", "Library.lendFor(isbn, friend, days)", 11, None),
    ("rework", "Warn when a book is overdue", "Library.overdue(days)", 12, ("good", None)),
    ("rework", "Add several books at once", "Library.addAll(books)", 13, None),
])]
# The runs of that many days ago and more ran an earlier version of the workflow, whose review was told less.
EARLIER = 8
# The issue of the finished run the pictures open.
SHOWN = 11


def seed(home, window, project):
    """Writes the runs of the pictures into the database of the service. A run of each workflow is started first:
    without a model provider it stops at its first agent, and its row has what a run of the workflow holds (the
    workflow as it started with, its project, its connection), which the made-up runs take over."""
    def start(workflow, task):
        text = window.call("alta", {"args": ["factory", "start", "--workflow", workflow, "--project", project, "--stdin"], "stdin": task})
        return next(json.loads(line)["result"]["id"] for line in text.splitlines() if line.startswith('{"type":"factory.start"'))

    # The model profiles the samples name, as a computer would have them.
    for profile, tier, effort in (("analyze", "complex", "high"), ("build", "standard", None), ("review", "complex", "high"), ("routine", "quick", None)):
        window.alta("factory", "models", "set", profile, "--tier", tier, *(["--reasoning", effort] if effort else []))
    templates = {name: start(name, "A run to take the workflow from.") for name in ("issue-to-merge", "issue-triage", "feature-plan")}
    time.sleep(3)
    db = sqlite3.connect(os.path.join(home, "factory.db"), timeout=30)
    db.row_factory = sqlite3.Row
    rows = {name: dict(db.execute("select * from runs where Id = ?", (run,)).fetchone()) for name, run in templates.items()}
    for run in templates.values():
        for table in ("outputs", "calls", "run_state", "run_events", "flow_invocations"):
            db.execute(f"delete from {table} where RunId = ?", (run,))
        db.execute("delete from runs where Id = ?", (run,))
    now = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)

    def run(workflow, id, status, task, created, ended=None, outcome=None, source=None, verdict=None, definition=None):
        row = {**rows[workflow], "Id": id, "Status": status, "Task": task, "CreatedAt": stamp(now, created), "EndedAt": None if ended is None else stamp(now, ended), "Error": None,
               "Outcome": outcome, "Origin": json.dumps({"kind": "canvas"}), "Source": None if source is None else json.dumps(source), "SourceKey": None if source is None else f"issue:{source['id']}",
               "Verdict": None if verdict is None else json.dumps({"value": verdict[0], **({"note": verdict[1]} if verdict[1] else {}), "by": {"kind": "canvas"}, "at": stamp(now, max(0, (ended or 0) - 2)).replace(" ", "T")})}
        if definition:
            row["Definition"] = definition
        db.execute(f"insert into runs ({', '.join(row)}) values ({', '.join('?' for _ in row)})", list(row.values()))

    def block(id, name, round, status, port, output, started, ended, usage=None, cause=None, brief=None, question=None, dialog=None, invocation=""):
        asked = stamp(now, started - 1.6).replace(" ", "T") + "Z"
        db.execute("insert into outputs (RunId, InvocationId, BlockId, Round, Status, Port, Output, StartedAt, EndedAt, Brief, Cause, Usage, Question, Dialog, NotRun, NeverBegan) values (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 0, 0)",
                   (id, invocation, name, round, status, port, None if output is None else json.dumps(output), stamp(now, started), None if ended is None else stamp(now, ended), brief,
                    None if cause is None else json.dumps(cause), None if usage is None else json.dumps(usage), question,
                    None if dialog is None else json.dumps(dialog).replace("{asked}", asked)))

    def gate_invocation(run_id, round, status, port, started, ended, checks):
        invocation = f"{int(run_id, 16):024x}{round:08x}"
        definition = earlier["resolvedFlows"]["gates"]["definition"]
        end = None if ended is None else stamp(now, ended)
        db.execute("""insert into flow_invocations
            (RunId, Id, ParentId, BlockId, Round, Attempt, Definition, Inputs, State, Status, StartedAt, EndedAt, AcquiredAt)
            values (?, ?, '', 'gates', ?, 0, ?, '{}', '', ?, ?, ?, ?)""",
                   (run_id, invocation, round, json.dumps(definition), "running" if end is None else "finished",
                    stamp(now, started), end, stamp(now, started)))
        block(run_id, "checks", 0, status, port, checks, started, ended, invocation=invocation)
        if port is not None:
            block(run_id, port, 0, "done", "next", {}, ended, ended, cause={"block": "checks", "port": port, "round": 0},
                  invocation=invocation)

    # The earlier version of the workflow: the same blocks, with a shorter task for the review.
    earlier = json.loads(rows["issue-to-merge"]["Definition"])
    next(b for b in earlier["blocks"] if b["id"] == "review")["prompt"] = "Review the diff in the worktree."
    for index, (kind, number, title, method, minutes, verdict) in enumerate(RUNS):
        id = f"{0x5a3c91e7b204 + index * 0x1f3d5b79:012x}"[-12:]
        steps, events = story(kind, number, title, method, minutes)
        ended = None if kind in ("running", "waiting", "asking") else min(e for *_, e, _ in steps if e is not None) if kind != "cancelled" else events[-1][0]
        source = {"kind": "issue", "id": str(number), "title": title, "url": f"https://github.com/example/bookshelf/issues/{number}", "body": f"{title}: add `{method}`.", "labels": ["enhancement"], "comments": []}
        run("issue-to-merge", id, "running" if kind in ("running", "waiting", "asking") else "cancelled" if kind == "cancelled" else "finished", f"Work on GitHub issue #{number}: {title}.", minutes, ended,
            None if kind in ("running", "waiting", "asking", "cancelled") else "stopped" if kind == "stopped" else "success", source, verdict,
            json.dumps(earlier) if minutes >= 60 * 24 * EARLIER else None)
        for name, round, status, port, output, started, done, more in steps:
            checks = more.pop("gate_checks", None)
            block(id, name, round, status, port, output, started, done, **more)
            if name == "gates":
                gate_invocation(id, round, status, port, started, done, checks)
        for at, what, name, round, by, detail in events:
            db.execute("insert into run_events (RunId, At, Kind, BlockId, Round, By, Detail) values (?, ?, ?, ?, ?, ?, ?)", (id, stamp(now, at), what, name, round, None if by is None else json.dumps(by), detail))
        if verdict:
            db.execute("insert into run_events (RunId, At, Kind, By, Detail) values (?, ?, 'verdict', ?, ?)", (id, stamp(now, max(0, ended - 2)), json.dumps({"kind": "canvas"}), verdict[0]))
    # Two runs of the workflows that only read: a triage and a plan.
    for id, workflow, task, minutes, steps in [
        ("e09038a8eb15", "issue-triage", "The list of available books should be sorted by title.", 150, [("triage", 0.4, usage("claude-opus-5-5", 52000, 1400, 0.09, 24)), ("post", 0.05, None), ("mark", 0.05, None)]),
        ("200c24b0c3b4", "feature-plan", "Remind a friend after four weeks to bring a borrowed book back.", 170, [("plan", 0.6, usage("claude-fable-5-2", 88000, 2600, 0.21, 36)), ("post", 0.05, None)])]:
        t = minutes
        for name, took, used in steps:
            block(id, name, 0, "done", "next", {"summary": "Done."}, t, t - took, usage=used)
            t -= took
        run(workflow, id, "finished", task, minutes, t, "success")
    db.commit()
    db.close()
    return {kind: f"{0x5a3c91e7b204 + index * 0x1f3d5b79:012x}"[-12:] for index, (kind, *_rest) in reversed(list(enumerate(RUNS)))}


# ----------------------------------------------------------------------------------------------------------------------
# The scenes
# ----------------------------------------------------------------------------------------------------------------------

def reset(window):
    """The canvas without what a scene opened: no dialog, no step, no form in the side panel."""
    window.eval("""() => {
        document.dispatchEvent(new KeyboardEvent('keydown', {key:'Escape', bubbles:true}));
        document.querySelector('.ff-board')?.dispatchEvent(new PointerEvent('pointermove', {bubbles:true}));
        return true;
    }""")
    window.eval("() => { document.querySelector('.ff-stepview-head button[aria-label=\"Close\"]')?.click(); document.querySelector('.ff-dialog-head button[aria-label=\"Close\"]')?.click();"
                " [...document.querySelectorAll('.ff-auto-form button')].find(b => b.textContent.trim() === 'Cancel')?.click();"
                " [...document.querySelectorAll('.ff-panel button')].find(b => b.textContent.trim() === 'Back to the workflow')?.click(); return true; }")
    time.sleep(0.3)


def view(window, name):
    reset(window)
    click(window, ".ff-seg button", name)
    time.sleep(0.4)


def open_run(window, id):
    view(window, "Runs")
    window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
    window.until(f"() => {{ const row = [...document.querySelectorAll('.ff-row')].find(r => r.innerText.includes('{id}')); if (!row) return false; row.click(); return true; }}", f"the row of {id}", 20)
    window.until("() => !!document.querySelector('.ff-run-panel')", "the run opens", 20)
    time.sleep(1.5)


def edit(window, workflow, block=None):
    """The Editor on a workflow, with a block selected and its inspector, or with none and the settings of the workflow."""
    view(window, "Editor")
    window.until(f"() => {{ const s = document.querySelector('.ff-bar select'); if (!s) return false; if (s.value !== '{workflow}') {{ Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value')"
                 f".set.call(s, '{workflow}'); s.dispatchEvent(new Event('change', {{bubbles: true}})); }} return s.value === '{workflow}'; }}", f"the workflow {workflow} in the editor", 20)
    time.sleep(1)
    if block:
        window.until(f"() => {{ const node = document.querySelector('.react-flow__node[data-id=\"{block}\"]'); if (!node) return false; node.click(); return true; }}", f"the block {block}", 20)
    else:
        window.eval("() => { document.querySelector('.react-flow__pane')?.dispatchEvent(new MouseEvent('click', {bubbles: true})); return true; }")
    time.sleep(0.8)


def factory_settings(window, runs):
    view(window, "Editor")
    window.eval("""() => { document.querySelector('.ff-bar button[aria-label="Workflow actions"]').click(); return true; }""")
    click(window, ".ff-menu button", "Factory settings")
    window.until("() => !!document.querySelector('.ff-settings .ff-updates') && !!document.querySelector('.ff-sgroup')", "Factory updates and samples")
    time.sleep(0.5)


def editor(window, runs):
    edit(window, "issue-to-merge", "review")
    window.until("() => !!document.querySelector('.ff-preset')", "the inspector of the review block", 20)


def editor_sides(window, runs):
    edit(window, "issue-to-merge", "review")
    window.eval("""() => {
        const edge = document.querySelector('.react-flow__edge[data-id="review|pass|publish"]');
        const r = edge.getBoundingClientRect();
        edge.dispatchEvent(new MouseEvent('contextmenu', {bubbles: true, clientX: r.left, clientY: r.top}));
        return true;
    }""")
    window.until("() => document.querySelectorAll('.ff-sides select').length === 2", "both sides of a connection", 10)


def editor_line(window, runs):
    edit(window, "issue-to-merge", "review")
    window.eval("""() => {
        const path = document.querySelector('.react-flow__edge[data-id="approval|rework|implement"] .react-flow__edge-interaction');
        const point = path.getPointAtLength(path.getTotalLength() / 2).matrixTransform(path.getScreenCTM());
        path.dispatchEvent(new PointerEvent('pointermove', {bubbles:true, clientX:point.x, clientY:point.y}));
        return true;
    }""")
    window.until("() => !!document.querySelector('.ff-line-tools')", "the grip on a return path", 10)


def editor_limit(window, runs):
    edit(window, "issue-to-merge", "review")
    window.until("() => { const row = document.querySelector('.ff-conn-limit'); if (!row) return false; row.scrollIntoView({block: 'center'}); return true; }",
                 "the limit of a way back in the inspector", 10)


def editor_appearance(window, runs):
    edit(window, "issue-to-merge", "review")
    window.eval("""() => {
        const panel = document.querySelector('.ff-appearance');
        panel.open = true;
        for (const [selector, value] of [['input', 'Review the fix'], ['textarea', 'Check the patch against the issue.']]) {
            const field = panel.querySelector(selector);
            Object.getOwnPropertyDescriptor(Object.getPrototypeOf(field), 'value').set.call(field, value);
            field.dispatchEvent(new Event('input', {bubbles:true}));
        }
        return true;
    }""")
    for title in ("Mint", "search"):
        window.eval(f"""() => {{ document.querySelector('.ff-appearance button[title="{title}"]').click(); return true; }}""")
    window.until("() => !!document.querySelector('.ff-mint .ff-description')", "custom review card", 10)


def editor_read_only(window, runs):
    edit(window, "unsupported")
    window.until("() => !!document.querySelector('.ff-read-only pre')", "read-only source", 10)


def editor_gates(window, runs):
    edit(window, "quality-gates", "checks")
    window.until("() => !!document.querySelector('.ff-check-row')", "the checks in the inspector", 20)


def editor_decision(window, runs):
    edit(window, "issue-to-merge", "approval")


def decision_choice(window, label, value):
    selector = json.dumps('.ff-panel select[aria-label="' + label + '"]')
    window.until(f"""() => {{
        const s = document.querySelector({selector});
        if (!s) return false;
        Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, '{value}');
        s.dispatchEvent(new Event('change', {{bubbles:true}}));
        return true;
    }}""", label)


def editor_delegated(window, runs):
    editor_decision(window, runs)
    decision_choice(window, "Decision mode", "agent")
    window.until("() => !!document.querySelector('.ff-mode-agent')", "delegated decision")
    time.sleep(0.5)


def editor_skipped(window, runs):
    editor_decision(window, runs)
    decision_choice(window, "Decision mode", "skip")
    decision_choice(window, "Skip to port", "stop")
    window.until("() => document.querySelector('.ff-mode-skip')?.innerText.includes('stop')", "fixed decision port")
    time.sleep(0.5)


def editor_retrospective(window, runs):
    edit(window, "retrospective")


def editor_automations(window, runs):
    edit(window, "issue-to-merge")
    click(window, ".ff-panel button", "New automation")
    window.until("() => { const form = document.querySelector('.ff-auto-form'); if (!form) return false; form.scrollIntoView({block: 'center'}); return true; }", "the form of a new automation", 20)
    time.sleep(0.5)


def model_profiles(window, runs):
    edit(window, "issue-to-merge")
    click(window, ".ff-panel button", "Model profiles")
    window.until("() => (document.querySelector('.ff-panel')?.innerText ?? '').includes('analyze')", "the model profiles", 20)
    time.sleep(0.5)


def runs_list(window, runs):
    view(window, "Runs")
    window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
    window.until("() => document.querySelectorAll('.ff-row').length > 6", "the list of the runs", 20)
    time.sleep(0.5)


def run_running(window, runs):
    open_run(window, runs["running"])


def run_token(window, runs):
    """The tokens of a run where branches run side by side: two reviewers of the parallel review delivered and hold
    their tokens before the synthesis, which waits for all of them, while the third still works. The workflow (the
    sample, started from text here) and the run are there for this picture only, and go after it.

    Where a token lies before a block is the engine's to say, from the state it saved (FlowRunner.Tokens): the run gets a
    real one. A copy of the review whose blocks before the synthesis wait for a person, with the same ids, join and
    connections and so the same graph for the engine, is started and decided up to there; the run then takes the
    definition of the review itself, from a run started of it, and the blocks the picture shows are written here."""
    project, home = runs["project"], runs["home"]
    folder = os.path.join(project, ".alta", "factory", "workflows", "parallel-review")
    with open(os.path.join(project, ".alta", "factory", "workflows", "pr-review", "workflow.json")) as f:
        workflow = json.load(f)
    workflow.pop("sources", None)
    made = []

    def undo():
        db = sqlite3.connect(os.path.join(home, "factory.db"), timeout=30)
        for run in made:
            for table in ("outputs", "calls", "run_state", "run_events", "checkpoints"):
                db.execute(f"delete from {table} where RunId = ?", (run,))
            db.execute("delete from runs where Id = ?", (run,))
        db.commit()
        db.close()
        shutil.rmtree(folder, ignore_errors=True)
    UNDO.append(undo)
    os.makedirs(folder)

    def start(definition):
        with open(os.path.join(folder, "workflow.json"), "w") as f:
            json.dump(definition, f, indent=2)
        text = window.call("alta", {"args": ["factory", "start", "--workflow", "parallel-review", "--project", project, "--stdin"], "stdin": "Review the pull request."})
        run = next(json.loads(line)["result"]["id"] for line in text.splitlines() if line.startswith('{"type":"factory.start"'))
        made.append(run)
        return run
    ports = {"files": ["pass"], "architecture": ["next"], "security": ["next"], "tests-docs": ["next"]}
    waiting = {**workflow, "blocks": [{"id": b["id"], "type": "wait", "ports": ports[b["id"]]} if b["id"] in ports else b for b in workflow["blocks"]]}
    run = start(waiting)
    for block, port in (("files", "pass"), ("architecture", "next"), ("security", "next")):
        for _ in range(40):
            try:
                window.alta("factory", "decide", run, "--block", block, "--port", port)
                break
            except RuntimeError:
                time.sleep(0.25)
        else:
            raise AssertionError(f"waited in vain: {block} of the picture's run waits for a decision")
    # Without a pull request the first block of the review fails: its run gives the definition, and goes.
    shown = start(workflow)
    time.sleep(2)
    now = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)
    db = sqlite3.connect(os.path.join(home, "factory.db"), timeout=30)
    definition = db.execute("select Definition from runs where Id = ?", (shown,)).fetchone()[0]
    for table in ("outputs", "calls", "run_events"):
        db.execute(f"delete from {table} where RunId = ?", (run,))
    source = {"kind": "pr", "id": "31", "title": "Close the tooltip on Escape", "url": "https://github.com/example/bookshelf/pull/31", "body": "Closes the tooltip of a book on Escape.",
              "labels": [], "comments": []}
    db.execute("update runs set Status = 'running', Error = null, Task = ?, Source = ?, SourceKey = ?, CreatedAt = ?, Definition = ? where Id = ?",
               ("Review pull request #31: Close the tooltip on Escape.", json.dumps(source), "pr:" + source["url"], stamp(now, 6.2), definition, run))
    after = json.dumps({"block": "files", "port": "pass", "round": 0})
    for name, status, port, output, started, ended, used, cause in [
            ("files", "done", "pass", {"stdout": "src/library.js\nsrc/tooltip.js\nsrc/tooltip.test.js\n", "summary": "3 files changed."}, 6, 5.9, None, None),
            ("architecture", "done", "next", {"summary": "The change stays inside the tooltip module.", "findings": []}, 5.9, 3.1, usage("claude-fable-5-2", 74000, 2100, 0.15, 160), after),
            ("security", "done", "next", {"summary": "Nothing to report.", "findings": []}, 5.9, 2.4, usage("claude-opus-5-5", 61000, 1500, 0.12, 200), after),
            ("tests-docs", "running", None, None, 5.9, None, None, after)]:
        db.execute("insert into outputs (RunId, BlockId, Round, Status, Port, Output, StartedAt, EndedAt, Cause, Usage, NotRun, NeverBegan) values (?, ?, 0, ?, ?, ?, ?, ?, ?, ?, 0, 0)",
                   (run, name, status, port, None if output is None else json.dumps(output), stamp(now, started), None if ended is None else stamp(now, ended), cause,
                    None if used is None else json.dumps(used)))
    for table in ("outputs", "calls", "run_state", "run_events", "checkpoints"):
        db.execute(f"delete from {table} where RunId = ?", (shown,))
    db.execute("delete from runs where Id = ?", (shown,))
    db.commit()
    # The canvas reads its list of runs again when a run changes in the service, not when its rows are written here: a
    # verdict tells it, and goes again at once.
    window.alta("factory", "verdict", run, "--as", "good")
    db.execute("update runs set Verdict = null where Id = ?", (run,))
    db.execute("delete from run_events where RunId = ? and Kind = 'verdict'", (run,))
    db.commit()
    db.close()
    open_run(window, run)
    # The two held before the synthesis are a mass each, at the end of its connection; the third is round its block.
    window.until("() => document.querySelectorAll('.ff-mass-held[data-mass=\"before\"]').length === 2 && !!document.querySelector('.ff-mass-working[data-mass=\"round\"]')"
                 " && !document.querySelector('.ff-mass-count')", "the three tokens of the run", 20)


def told(window, home, run):
    """The canvas reads its list of runs again when a run changes in the service, not when its rows are written here: a
    verdict tells it, and goes again at once."""
    window.alta("factory", "verdict", run, "--as", "good")
    db = sqlite3.connect(os.path.join(home, "factory.db"), timeout=30)
    db.execute("update runs set Verdict = null where Id = ?", (run,))
    db.execute("delete from run_events where RunId = ? and Kind = 'verdict'", (run,))
    db.commit()
    db.close()


def paused(window, runs, held):
    """The run whose Quality gates run, paused a little while ago from a terminal with a note (alta factory pause --note;
    the canvas takes no note): while its checks run the pause is requested; held, the checks are done, and the review a
    pause holds waits, its round made and not begun, and the run has a worktree of its own, as a run that works in one
    does, so that it can be manipulated. Its rows are put back after the picture, and the worktree goes."""
    run, home, project = runs["running"], runs["home"], runs["project"]
    flat_story(runs, run, update_workflow=True)
    worktree = os.path.join(os.path.dirname(project), "worktrees", "still-pond")
    now = datetime.datetime.now(datetime.timezone.utc).replace(tzinfo=None)
    note = "Sharpen the review first: it does not know the checklist yet."
    mark = json.dumps({"by": {"kind": "alta"}, "at": stamp(now, 0.4).replace(" ", "T") + "Z", "note": note})

    def undo():
        db = sqlite3.connect(os.path.join(home, "factory.db"), timeout=30)
        db.execute("update runs set Pause = null where Id = ?", (run,))
        db.execute("delete from run_events where RunId = ? and Kind = 'pause'", (run,))
        db.execute("delete from outputs where RunId = ? and BlockId = 'review'", (run,))
        db.execute("update outputs set Status = 'running', Port = null, Output = null, EndedAt = null where RunId = ? and BlockId = 'gates'", (run,))
        db.execute("update runs set Worktree = null, WorktreeBranch = null where Id = ?", (run,))
        db.commit()
        db.close()
        if os.path.exists(worktree):
            subprocess.run(["git", "worktree", "remove", "--force", worktree], cwd=project, check=True, stdout=subprocess.DEVNULL)
            subprocess.run(["git", "branch", "-D", "alta/still-pond"], cwd=project, check=True, stdout=subprocess.DEVNULL)
        told(window, home, run)
    UNDO.append(undo)
    if held:
        subprocess.run(["git", "worktree", "add", "-q", "-b", "alta/still-pond", worktree], cwd=project, check=True, stdout=subprocess.DEVNULL)
    db = sqlite3.connect(os.path.join(home, "factory.db"), timeout=30)
    db.execute("update runs set Pause = ? where Id = ?", (mark, run))
    db.execute("insert into run_events (RunId, At, Kind, By, Detail) values (?, ?, 'pause', ?, ?)", (run, stamp(now, 0.4), json.dumps({"kind": "alta"}), note))
    if held:
        db.execute("update outputs set Status = 'done', Port = 'pass', Output = ?, EndedAt = ? where RunId = ? and BlockId = 'gates'", (json.dumps(CHECKS()), stamp(now, 0.2), run))
        db.execute("update runs set Worktree = ?, WorktreeBranch = ? where Id = ?", (os.path.realpath(worktree), "alta/still-pond", run))
        db.execute("insert into outputs (RunId, BlockId, Round, Status, Port, Output, StartedAt, EndedAt, Cause, Usage, NotRun, NeverBegan) values (?, 'review', 0, 'paused', null, null, ?, null, ?, null, 0, 0)",
                   (run, stamp(now, 0.2), json.dumps({"block": "gates", "port": "pass", "round": 0})))
    db.commit()
    db.close()
    told(window, home, run)
    open_run(window, run)


def run_pausing(window, runs):
    paused(window, runs, False)
    window.until("() => !!document.querySelector('.ff-detail-head .ff-pausing') && !!document.querySelector('[data-pause=\"let\"]')", "the head of the run that is pausing", 20)


def run_paused(window, runs):
    paused(window, runs, True)
    window.until("() => !!document.querySelector('.ff-paused-notice') && !!document.querySelector('.ff-board .ff-mass-paused[data-mass=\"behind\"]')"
                 " && document.querySelector('[data-continue=\"head\"]')?.textContent.trim() === 'Manipulate…'"
                 " && !!document.querySelector('.ff-board .ff-mass-pause')", "the paused run, its token at the port of the gates", 20)


def run_waiting(window, runs):
    open_run(window, runs["waiting"])
    window.eval("() => { const step = [...document.querySelectorAll('.ff-step')].find(s => s.querySelector('header strong')?.textContent === 'approval');"
                " [...step.querySelectorAll('button')].find(b => b.textContent.trim().startsWith('Decide')).click(); return true; }")
    window.until("() => !!document.querySelector('.ff-stepview .ff-decision')", "the decision", 20)
    time.sleep(1)


def run_decision(window, runs):
    """The same decision with a workflow that names what it shows and says what follows from each port."""
    database = os.path.join(runs["home"], "factory.db")
    run = runs["waiting"]
    with sqlite3.connect(database, timeout=30) as db:
        definition, = db.execute("select Definition from runs where Id = ?", (run,)).fetchone()
        published = db.execute("select Id, Output from outputs where RunId = ? and InvocationId = '' and BlockId = 'publish'", (run,)).fetchone()

    def undo():
        with sqlite3.connect(database, timeout=30) as back:
            back.execute("update runs set Definition = ? where Id = ?", (definition, run))
            back.execute("update outputs set Output = ? where Id = ?", (published[1], published[0]))
    UNDO.append(undo)
    workflow = json.loads(definition)
    approval = next(b for b in workflow["blocks"] if b["id"] == "approval")
    approval.pop("summarize", None)
    approval.update(prompt="Merge this pull request?", reads=["implement", "gates", "review", "publish"], shows=["review.summary", "publish.changes"],
                    portDescriptions={"approve": "Merges the pull request and closes the issue.", "rework": "Sends your note to implement. The checks and the review run again.",
                                      "stop": "Ends the run. The pull request stays open."})
    output = {**json.loads(published[1]), "changes": "### See who has a book\n\n`Library.borrowedBy(isbn)` names the friend who has a book, or nobody.\n\n"
              "- A book that is not in the library is an error, as in `lend`.\n- The tests cover a lent book, a free one and one that is unknown."}
    with sqlite3.connect(database, timeout=30) as db:
        db.execute("update runs set Definition = ? where Id = ?", (json.dumps(workflow), run))
        db.execute("update outputs set Output = ? where Id = ?", (json.dumps(output), published[0]))
    run_waiting(window, runs)
    window.until("() => document.querySelector('[data-shown=\"publish.changes\"] h3')?.innerText === 'See who has a book' && document.querySelectorAll('.ff-choices > div').length === 3",
                 "what the decision shows and what follows from each port", 20)
    window.eval("() => { document.activeElement?.blur(); return true; }")   # no ring around a button of its head


# What puts back what a scene changed for its picture; take() runs it after the picture, also when the scene fails.
UNDO = []


def flat_story(runs, run, update_workflow=False):
    """Some scenes demonstrate carrying or moving a flat token. Give their synthetic example a direct gate;
    the other scenes keep their real saved subflow attempts. This never expands a workflow in the service."""
    database = os.path.join(runs["home"], "factory.db")
    db = sqlite3.connect(database, timeout=30)
    db.row_factory = sqlite3.Row
    before = db.execute("select Definition from runs where Id = ?", (run,)).fetchone()[0]
    workflow = json.loads(before)
    child = workflow.pop("resolvedFlows")["gates"]["definition"]
    checks = next(b for b in child["blocks"] if b["type"] == "checks")
    for i, block in enumerate(workflow["blocks"]):
        if block["id"] == "gates":
            workflow["blocks"][i] = {**checks, "id": "gates", "label": block.get("label") or "Quality gates"}
    scopes = [dict(row) for row in db.execute("select * from flow_invocations where RunId = ?", (run,))]
    children = [dict(row) for row in db.execute("select * from outputs where RunId = ? and InvocationId != ''", (run,))]
    callers = [dict(row) for row in db.execute("select Id, Round, Output from outputs where RunId = ? and InvocationId = '' and BlockId = 'gates'", (run,))]
    path = os.path.join(runs["project"], ".alta", "factory", "workflows", "issue-to-merge", "workflow.json")
    original = None
    if update_workflow:
        with open(path, "rb") as file:
            original = file.read()

    def undo():
        with sqlite3.connect(database, timeout=30) as back:
            back.execute("update runs set Definition = ? where Id = ?", (before, run))
            for table, rows in (("flow_invocations", scopes), ("outputs", children)):
                for row in rows:
                    back.execute(f"insert into {table} ({', '.join(row)}) values ({', '.join('?' for _ in row)})", list(row.values()))
            back.executemany("update outputs set Output = ? where Id = ?", [(r["Output"], r["Id"]) for r in callers])
        if original is not None:
            with open(path, "wb") as file:
                file.write(original)
    UNDO.append(undo)
    for caller in callers:
        scope = next(i["Id"] for i in scopes if i["Round"] == caller["Round"])
        output = next(b["Output"] for b in children if b["InvocationId"] == scope and b["BlockId"] == "checks")
        db.execute("update outputs set Output = ? where Id = ?", (output, caller["Id"]))
    db.execute("delete from outputs where RunId = ? and InvocationId != ''", (run,))
    db.execute("delete from flow_invocations where RunId = ?", (run,))
    db.execute("update runs set Definition = ? where Id = ?", (json.dumps(workflow), run))
    db.commit()
    db.close()
    if original is not None:
        source = json.loads(original)
        source["blocks"] = [dict(id="gates", type="checks", label="Quality gates", checks=checks["checks"]) if b["id"] == "gates" else b for b in source["blocks"]]
        with open(path, "w") as file:
            json.dump(source, file, indent=2)


def change_workflow(project):
    """Changes the workflow of the runs while they wait: a stricter review, and a limit for every way back. The file is
    put back as it was, byte for byte, after the picture, so that no other picture shows the change."""
    path = os.path.join(project, ".alta", "factory", "workflows", "issue-to-merge", "workflow.json")
    with open(path, "rb") as f:
        before = f.read()
    workflow = json.loads(before)
    review = next(b for b in workflow["blocks"] if b["id"] == "review")
    review["prompt"] += " Go through docs/review-checklist.md as well."
    workflow["maxReturns"] = 1

    def undo():
        with open(path, "wb") as f:
            f.write(before)
    # Before the file is written: a write that ends half way is put back too.
    UNDO.append(undo)
    with open(path, "w") as f:
        json.dump(workflow, f, indent=2)


def rename_block(project, block, to):
    """Gives a block of the workflow of the runs another id, as a person may in the editor: its connections and the
    reads that name it follow. The file is put back as it was, byte for byte, after the picture."""
    path = os.path.join(project, ".alta", "factory", "workflows", "issue-to-merge", "workflow.json")
    with open(path, "rb") as f:
        before = f.read()
    workflow = json.loads(before)
    for b in workflow["blocks"]:
        b["id"] = to if b["id"] == block else b["id"]
        if "reads" in b:
            b["reads"] = [to if read == block else read for read in b["reads"]]
    for c in workflow["connections"]:
        c["from"], c["to"] = (to if c["from"] == block else c["from"]), (to if c["to"] == block else c["to"])

    def undo():
        with open(path, "wb") as f:
            f.write(before)
    UNDO.append(undo)
    with open(path, "w") as f:
        json.dump(workflow, f, indent=2)


def run_changed(window, runs):
    flat_story(runs, runs["waiting"], update_workflow=True)
    change_workflow(runs["project"])
    open_run(window, runs["waiting"])
    window.until("() => !!document.querySelector('[data-continue=\"notice\"]')", "the notice of a changed workflow", 30)


def run_continue(window, runs):
    run_changed(window, runs)
    click(window, ".ff-notices button", "Manipulate…")
    # The run stands, so the notice opens the view Manipulate, with the points of the connections shown, on the version
    # of the run. Migrate to it takes the workflow as it is now: the board shows it with its changed blocks, and the band
    # says that a new run takes over. The task stays empty: where the results are carried, the new run keeps the task of
    # the run. The board fits where the tokens of the preview stand.
    window.until(PREVIEW_READ, "what continuing the run would do", 30)
    window.eval("() => { [...document.querySelectorAll('.ff-continue-panel label.ff-check')].find(l => l.innerText.includes('Migrate to it')).querySelector('input').click(); return true; }")
    window.until(PREVIEW_READ, "what migrating the run would do", 30)
    window.until("() => !!document.querySelector('.ff-change-tag')", "the new and changed blocks on the board", 20)
    # The panel scrolled so far that the row of the workflow, with Migrate to it ticked, is in view at its foot.
    window.eval("() => { const panel = document.querySelector('.ff-continue-panel');"
                " const row = [...panel.querySelectorAll('.ff-happens')].find(r => r.querySelector('summary b')?.textContent === 'Workflow');"
                " panel.scrollTop += row.getBoundingClientRect().bottom - panel.getBoundingClientRect().bottom + 8; return true; }")
    time.sleep(1.2)


def run_token_move(window, runs):
    """Moving the token in the view Manipulate of the waiting run, which Manipulate… in its head opens with the points of
    the connections shown: the token where the run stood, before the approval, is put behind the review, on its way
    back to implement, which the counter of that connection counts, and the band says that a new run takes over."""
    flat_story(runs, runs["waiting"], update_workflow=True)
    open_run(window, runs["waiting"])
    click(window, ".ff-detail-head button", "Manipulate…")
    window.until(PREVIEW_READ, "what continuing the run would do", 30)
    window.until("() => document.querySelectorAll('.ff-point').length > 6", "the points of the connections", 20)
    drag(window, '.ff-mass[data-place="approval"]', '.ff-point-start[data-point="review.rework"]', "the token dragged behind the review")
    window.until("() => [...document.querySelectorAll('.ff-counter')].some(c => c.textContent.includes('1 of 2'))", "the counter of the way back", 30)
    window.until(PREVIEW_READ, "the preview with the token behind the review", 30)
    time.sleep(1.2)


def run_continue_map(window, runs):
    """Migrating a run while a block of the workflow has another id: the review of the waiting run is code-review now,
    and its result, which the run would leave, is given to code-review in the preview, which goes on at publish. Migrating
    begins the places anew, so publish is named after it, by the list "Go on at"."""
    flat_story(runs, runs["waiting"], update_workflow=True)
    rename_block(runs["project"], "review", "code-review")
    open_run(window, runs["waiting"])
    click(window, ".ff-notices button", "Manipulate…")
    window.until(PREVIEW_READ, "what continuing the run would do", 30)
    window.eval("() => { [...document.querySelectorAll('.ff-continue-panel label.ff-check')].find(l => l.innerText.includes('Migrate to it')).querySelector('input').click(); return true; }")
    window.until("() => !!document.querySelector('.ff-left-result select')", "a result to give to the block it is now", 30)
    window.eval("() => { const s = document.querySelector('.ff-entries select'); Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, 'publish');"
                " s.dispatchEvent(new Event('change', {bubbles: true})); return true; }")
    window.until(f"() => ({PREVIEW_READ})() && [...document.querySelectorAll('.ff-entries .ff-entry-name')].map(e => e.textContent.trim()).join() === 'before publish'",
                 "the token moved before publish", 30)
    window.until("() => !!document.querySelector('.ff-left-result select')", "a result to give to the block it is now", 30)
    window.eval("() => { const s = document.querySelector('.ff-left-result select'); Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, 'code-review');"
                " s.dispatchEvent(new Event('change', {bubbles: true})); return true; }")
    window.until("() => (document.querySelector('.ff-continue-panel')?.innerText ?? '').includes('given to the block it is now')", "the result given to code-review", 30)
    window.until(PREVIEW_READ, "the preview with the result given to code-review", 30)
    # The rows of where it goes on and of the results left open, and the panel scrolled to the rows.
    window.eval("() => { for (const row of document.querySelectorAll('.ff-happens')) { const name = row.querySelector('summary b')?.textContent;"
                " if (name === 'Where it goes on' || name === 'Results it leaves') row.querySelector('details').open = true; }"
                " const panel = document.querySelector('.ff-continue-panel'), list = panel.querySelector('.ff-happens-list');"
                " panel.scrollTop += list.getBoundingClientRect().top - panel.getBoundingClientRect().top - 8; return true; }")
    time.sleep(1.2)


def run_carried(window, runs):
    """A run that continues another, with the rounds it carried over: the first of the waiting run are made carried
    over from the run that was cancelled, in the database of the pictures, and put back after the picture. A carried
    round has no usage of its own, as the service copies none, so theirs is cleared for the picture too. The result
    of implement was made by a block called code then, and given to implement when the run was continued; implement is
    selected on the board."""
    flat_story(runs, runs["waiting"])
    db = sqlite3.connect(os.path.join(runs["home"], "factory.db"), timeout=30)
    run, source = runs["waiting"], runs["cancelled"]
    rows = db.execute("select Id, BlockId, CarriedFrom, MadeBy, Usage from outputs where RunId = ? and BlockId in ('implement', 'gates', 'review')", (run,)).fetchall()
    continues, walk = db.execute("select Continues, Walk from runs where Id = ?", (run,)).fetchone()

    def undo():
        back = sqlite3.connect(os.path.join(runs["home"], "factory.db"), timeout=30)
        back.executemany("update outputs set CarriedFrom = ?, MadeBy = ?, Usage = ? where Id = ?", [(carried, made, used, id) for id, _, carried, made, used in rows])
        back.execute("update runs set Continues = ?, Walk = ? where Id = ?", (continues, walk, run))
        back.commit()
        back.close()
    UNDO.append(undo)
    made = lambda type, changed, was=None: json.dumps({"type": type, "repo": None, "outward": False, "changed": changed, "unconfirmed": False, **({"was": was} if was else {})})
    db.executemany("update outputs set CarriedFrom = ?, MadeBy = ?, Usage = null where Id = ?",
                   [(source, made("checks" if block == "gates" else "agent", block == "review", "code" if block == "implement" else None), id) for id, block, *_ in rows])
    # Its token began at publish, and passed the blocks before by the ports of their results.
    passed = [{"block": "implement", "port": "next"}, {"block": "gates", "port": "pass"}, {"block": "review", "port": "pass"}]
    db.execute("update runs set Continues = ?, Walk = ? where Id = ?", (source, json.dumps({"entries": ["publish"], "passed": passed, "beside": []}), run))
    db.commit()
    db.close()
    open_run(window, run)
    window.until("() => { const node = document.querySelector('.react-flow__node[data-id=\"implement\"]'); if (!node) return false; node.click(); return true; }", "the block implement", 20)
    window.until("() => !!document.querySelector('.ff-resume')", "Continue from here at implement", 20)
    window.until("() => { const line = document.querySelector('.ff-carried-divider'); if (!line) return false; line.scrollIntoView({block: 'center'}); return true; }",
                 "the rounds carried over", 30)
    time.sleep(0.8)


def run_finished(window, runs):
    open_run(window, runs["rework"])
    # A click on a block of the board goes to its newest step: the round that ran because the review sent the work back.
    window.eval("() => { document.querySelector('.react-flow__node[data-id=\"implement\"]').click(); return true; }")
    time.sleep(0.8)


def run_events(window, runs):
    open_run(window, runs["rework"])
    click(window, ".ff-tabs button", "Events")
    time.sleep(0.5)


def step(window, runs, kind, block, action, shown):
    """A step of a run opened to read: the first round of a block, by the button of its card."""
    open_run(window, runs[kind])
    window.until(f"() => {{ const card = [...document.querySelectorAll('.ff-step')].find(s => s.querySelector('header strong')?.textContent === '{block}' && !s.innerText.includes('Round 2'));"
                 f" const button = card && [...card.querySelectorAll('button')].find(b => b.textContent.trim().startsWith('{action}')); if (!button) return false; button.click(); return true; }}",
                 f"the step {block} of the run", 20)
    window.until(f"() => !!document.querySelector('.ff-stepview {shown}')", f"the step {block} opens", 20)
    time.sleep(1)


def run_step(window, runs):
    step(window, runs, "rework", "review", "Read", ".ff-output")


def run_checks(window, runs):
    open_run(window, runs["format"])
    click(window, ".ff-step button", "gates · round 1 · attempt 1")
    window.until("""() => {
        const checks = document.querySelector('[data-invocation] .ff-checks-run');
        return checks?.querySelector('.ff-crun-pass b')?.textContent === 'build'
            && checks.querySelector('.ff-crun-skip b')?.textContent === 'tests'
            && checks.querySelector('.ff-crun-fail pre')?.innerText.includes('line 41 is not formatted');
    }""", "structured check results with the failed diagnostic visible")


def run_invocation(window, runs):
    open_run(window, runs["running"])
    window.until("""() => { const card = document.querySelector('.react-flow__node[data-id="gates"] .ff-node');
        if (!card) return false; card.click(); return true; }""", "open the invocation from its caller card")
    window.until("() => document.querySelector('[data-invocation]')?.innerText.includes('checks')", "the real invocation is displayed")


def run_asking(window, runs):
    step(window, runs, "asking", "implement", "Answer", ".ff-qa")


def cancel_dialog(window, runs):
    open_run(window, runs["running"])
    # The ring of the field for the reason shows only while the window has the keyboard.
    window.bring_forward()
    click(window, ".ff-detail-head button", "Cancel the run")
    window.until("() => document.querySelector('.ff-dialog h2')?.textContent === 'Cancel this run?'", "the dialog that cancels a run", 20)
    window.until("() => document.hasFocus() && document.activeElement === document.querySelector('.ff-dialog input')",
                 "the field for the reason with the keyboard: click the window of the pictures, or take the picture when nobody types", 60)
    time.sleep(0.5)


def clean_up(window, runs):
    runs_list(window, runs)
    click(window, ".ff-app button", "Clean up")
    window.until("() => !!document.querySelector('.ff-dialog')", "the clean-up dialog", 20)
    time.sleep(0.5)


def start_inputs(window, runs):
    start_dialog(window, runs)
    window.until("() => { const s = document.querySelector('.ff-dialog select'); if (!s) return false; Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(s, 'retrospective');"
                 " s.dispatchEvent(new Event('change', {bubbles: true})); return s.value === 'retrospective'; }", "the workflow retrospective in the start dialog", 20)
    # Its first input names the workflow to look at.
    window.until("() => { const input = document.querySelector('.ff-dialog input'); if (!input) return false; Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(input, 'issue-to-merge');"
                 " input.dispatchEvent(new Event('input', {bubbles: true})); return true; }", "the inputs of the workflow", 20)
    time.sleep(0.7)


def insights_more(window, runs):
    insights(window, runs)
    window.until("""() => {
        const boxes = [...document.querySelectorAll('.ff-ins-box')];
        const subflow = boxes.find(box => box.querySelector('h2')?.firstChild?.textContent === 'Subflow checks');
        if (!subflow?.innerText.includes('format')) return false;
        boxes.at(-1)?.scrollIntoView({block: 'end'});
        return true;
    }""", "the separate subflow check counts")
    time.sleep(0.7)


def insights(window, runs):
    view(window, "Insights")
    window.until("() => { const tile = [...document.querySelectorAll('.ff-ins .ff-tile')].find(t => t.innerText.includes('Runs')); return Number(tile?.querySelector('b')?.textContent) >= 10; }",
                 "Insights counts the runs", 30)
    time.sleep(1)


def insights_run(window, runs):
    """Insights for one run, of those that started between two moments."""
    insights(window, runs)
    choose = "(select, value) => { Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype, 'value').set.call(select, value); select.dispatchEvent(new Event('change', {bubbles: true})); }"
    window.eval(f"() => {{ ({choose})(document.querySelectorAll('.ff-ins-tools select')[1], 'custom'); return true; }}")
    window.until("() => document.querySelectorAll('.ff-ins-tools .ff-moment').length === 2", "the two moments of the period", 10)
    window.until(f"() => {{ const select = document.querySelectorAll('.ff-ins-tools select')[2]; const run = [...select.options].find(o => o.value === 'run:{runs['rework']}');"
                 f" if (!run) return false; ({choose})(select, run.value); return true; }}", "the run whose work was sent back, to choose", 20)
    window.until("() => { const tile = [...document.querySelectorAll('.ff-ins .ff-tile')].find(t => t.innerText.includes('Runs')); return Number(tile?.querySelector('b')?.textContent) === 1; }",
                 "Insights counts one run", 20)
    window.until(f"""() => {{
        const filter = document.querySelectorAll('.ff-ins-tools select')[2];
        if (filter?.value !== 'run:{runs['rework']}') return false;
        filter.closest('.ff-ins-tools').scrollIntoView({{block: 'start'}});
        const bounds = filter.getBoundingClientRect();
        return bounds.top >= 0 && bounds.bottom <= innerHeight;
    }}""", "the selected run filter is visible at the top")
    time.sleep(1)


def start_dialog(window, runs):
    edit(window, "issue-to-merge")   # the dialog opens on the workflow of the editor
    view(window, "Runs")
    window.eval(f"() => ({CLICK})('.ff-app button', 'All runs')")
    click(window, ".ff-app button", "New run")
    window.until("() => !!document.querySelector('.ff-dialog')", "the start dialog", 20)
    time.sleep(0.7)


def workflow_migration(window, runs):
    # This scene adds files after the Canvas opened. Changing views refreshes its saved workflow list.
    view(window, "Runs")
    edit(window, "legacy-release", "verify")
    window.until("() => document.querySelector('.ff-migration')?.innerText.includes('2 workflows need migration to format 4')",
                 "the format-4 migration notice for the caller and its child")
    if not window.eval("() => !!document.querySelector('.ff-migration li')"):
        click(window, ".ff-migration button", "Show migration details")
    window.until("""() => {
        const rows = [...document.querySelectorAll('.ff-migration li')].map(row => row.innerText);
        return rows.some(row => row.includes('legacy-release') && row.includes('old format'))
            && rows.some(row => row.includes('legacy-verify') && row.includes('Called by legacy-release'));
    }""", "the migration details are visible")


def migration_examples(project):
    for name, definition in {
        "legacy-verify": {"version": 3, "displayName": "Verify the release",
                          "blocks": [{"id": "pass", "type": "exit"}], "connections": [{"from": "start", "port": "next", "to": "pass"}]},
        "legacy-release": {"version": 3, "displayName": "Release the library",
                           "blocks": [{"id": "verify", "type": "flow", "flow": "legacy-verify", "ports": ["pass"]}],
                           "connections": [{"from": "start", "port": "next", "to": "verify"}, {"from": "verify", "port": "pass", "to": "end"}]}
    }.items():
        folder = os.path.join(project, ".alta", "factory", "workflows", name)
        os.makedirs(folder)
        with open(os.path.join(folder, "workflow.json"), "w") as f:
            json.dump(definition, f)
        yield folder


# The pictures, by the name of their files (factory-<name>-dark.webp and -light.webp), in the order they are taken.
SCENES = {"editor": editor, "editor-sides": editor_sides, "editor-line": editor_line, "editor-limit": editor_limit, "editor-appearance": editor_appearance, "editor-gates": editor_gates, "editor-decision": editor_decision, "editor-delegated": editor_delegated, "editor-skipped": editor_skipped, "editor-automations": editor_automations, "editor-retrospective": editor_retrospective, "editor-read-only": editor_read_only,
          "model-profiles": model_profiles, "runs-waiting": runs_list, "start-dialog": start_dialog, "start-inputs": start_inputs, "run-running": run_running, "run-token": run_token, "run-pausing": run_pausing, "run-paused": run_paused, "run-asking": run_asking,
          "run-waiting": run_waiting, "run-decision": run_decision, "run-changed": run_changed, "run-continue": run_continue, "run-token-move": run_token_move, "run-continue-map": run_continue_map, "run-carried": run_carried, "run-finished": run_finished, "run-step": run_step, "run-checks": run_checks, "run-invocation": run_invocation, "run-events": run_events, "cancel-dialog": cancel_dialog,
          "clean-up": clean_up, "insights": insights, "insights-more": insights_more, "insights-run": insights_run, "settings": factory_settings,
          "workflow-migration": workflow_migration}


# The overview shows three views of the canvas in one picture, for the README: the pictures of its parts, joined in the
# window itself, so that it needs no program for images.
OVERVIEW = {"editor": ("Editor", "build the workflow"), "runs-waiting": ("Runs", "follow, answer, decide"), "insights": ("Insights", "see what repeats")}
OVERVIEW_WIDTH, OVERVIEW_HEIGHT = 1680, 640
OVERVIEW_COLORS = {"dark": ("radial-gradient(120% 90% at 50% 0%, #1c2636 0%, #0d1117 72%)", "#d5deea", "#8593a6", "rgba(255,255,255,.14)", "rgba(0,0,0,.6)"),
                   "light": ("radial-gradient(120% 90% at 50% 0%, #ffffff 0%, #e6ebf2 72%)", "#1c2636", "#5c6b7f", "rgba(16,24,40,.16)", "rgba(16,24,40,.28)")}
PICTURES = [*SCENES, "overview"]


def size(window, width, height):
    """Gives the zoomed window the size at which a picture of it is width x height."""
    zoom = int(ZOOM.rstrip("%")) / 100
    answer = window.call("resize_page", {"width": round(width / zoom), "height": round(height / zoom)})
    if "did not take the size" in answer:
        raise SystemExit(f"The window cannot be {width}x{height}: the screen is too small for the pictures. {answer.splitlines()[0]}")


def overview(window, parts, theme, path):
    """Joins the pictures of the three views (parts: name -> file) into one: Runs in front, the Editor and Insights
    behind it to its left and right, each with its name below. Every length is a share of the width of the window."""
    back, ink, soft, line, shade = OVERVIEW_COLORS[theme]
    images = {}
    for name in OVERVIEW:
        with open(parts[name], "rb") as f:
            images[name] = "data:image/webp;base64," + base64.b64encode(f.read()).decode()
    style = (f"#doc-overview {{ position: fixed; inset: 0; z-index: 2147483647; overflow: hidden; background: {back}; color: {ink} }}"
             f" #doc-overview .w {{ position: absolute; border-radius: .6vw; overflow: hidden; border: 1px solid {line}; box-shadow: 0 1vw 2.8vw {shade}, 0 .2vw .6vw {shade} }}"
             " #doc-overview .w img { display: block; width: 100% }"
             " #doc-overview .side { width: 42vw; top: 4.6vw }"
             " #doc-overview .front { width: 49vw; left: 25.5vw; top: 1.7vw }"
             " #doc-overview .cap { position: absolute; top: 33.6vw; width: 24vw; margin-left: -12vw; text-align: center; font-weight: 600; font-size: 1.15vw; line-height: 1.3 }"
             f" #doc-overview .cap small {{ display: block; font-weight: 400; font-size: .82vw; color: {soft}; margin-top: .2vw }}")
    left, front, right = OVERVIEW
    windows = [(left, "side", "left: 1.4vw", "13.5vw"), (right, "side", "right: 1.4vw", "86.5vw"), (front, "front", "", "50vw")]
    body = "".join(f'<div class="w {kind}" style="{place}"><img src="{images[name]}"></div>' for name, kind, place, _ in windows)
    body += "".join(f'<div class="cap" style="left: {middle}">{OVERVIEW[name][0]}<small>{OVERVIEW[name][1]}</small></div>' for name, _, _, middle in windows)
    size(window, OVERVIEW_WIDTH, OVERVIEW_HEIGHT)
    try:
        window.eval("() => { const o = document.createElement('div'); o.id = 'doc-overview';"
                    f" o.innerHTML = {json.dumps('<style>' + style + '</style>' + body)}; document.body.append(o); return true; }}")
        window.until("() => [...document.querySelectorAll('#doc-overview img')].every(i => i.complete && i.naturalWidth > 0)", "the pictures of the overview")
        time.sleep(0.5)
        webp(captured(window, OVERVIEW_WIDTH, OVERVIEW_HEIGHT), path)
    finally:
        window.eval("() => { document.getElementById('doc-overview')?.remove(); return true; }")
        size(window, WIDTH, HEIGHT)


def screen(window):
    """The screen the window is on, as CodeAlta says it: (its name, its scale), and the scale the page reports."""
    item = next((r for r in window.alta("window", "list") if r.get("type") == "alta.window.item" and r.get("main")), {})
    monitor = item.get("monitor") or {}
    scale = next((m.get("scale") for m in window.alta("window", "monitors") if m.get("type") == "alta.window.monitor" and m.get("id") == monitor.get("id")), None)
    return monitor.get("name", "an unknown screen"), scale, window.eval("() => devicePixelRatio")


def place(window):
    """Puts the window on a screen of scale 1 whose work area holds a picture, before it is dressed: on a screen of
    another scale a picture comes out of another size, as 3360 pixels wide on a Retina display."""
    monitors = [m for m in window.alta("window", "monitors") if m.get("type") == "alta.window.monitor"]
    fits = [m for m in monitors if m.get("scale") == 1 and m["workArea"]["width"] >= WIDTH and m["workArea"]["height"] >= HEIGHT]
    if not fits:
        raise SystemExit(f"No screen of scale 1 holds a picture of {WIDTH}x{HEIGHT}: "
                         + "; ".join(f"{m['name']}, scale {m.get('scale')}, work area {m['workArea']['width']}x{m['workArea']['height']}" for m in monitors)
                         + ". Connect one, or set a screen to scale 1, and take the pictures again.")
    window.alta("window", "place", "main", "--monitor", str(fits[0]["number"]), "--state", "normal")
    time.sleep(1)
    # A picture of a window whose page does not draw shows neither focus nor anything that animates to its end.
    window.drawing("the pictures")


def captured(window, width, height):
    """What the window shows now, as the bytes of a PNG of exactly width x height; anything else is refused before it is
    written to docs/img, with the screen the window is on and its scale."""
    png = window.picture()
    got = int.from_bytes(png[16:20], "big"), int.from_bytes(png[20:24], "big")
    if got != (width, height):
        name, scale, ratio = screen(window)
        raise SystemExit(f"A picture came out {got[0]}x{got[1]}, not {width}x{height}: the window is on {name}, of scale {scale} (the page reports {ratio}). "
                         "Nothing of this take was written after it. Take the pictures on a screen of scale 1 whose work area holds the picture.")
    return png


def webp(png, path):
    with tempfile.NamedTemporaryFile(suffix=".png", delete=False) as f:
        f.write(png)
    try:
        subprocess.run(["cwebp", "-quiet", "-q", "88", f.name, "-o", path], check=True)
    finally:
        os.remove(f.name)


def dress(window):
    """The window as the pictures show it: their size, the canvas alone, and the zoom at which its texts read well in a
    page of the docs. Nothing of it outlasts the throwaway profile."""
    window.call("resize_page", {"width": WIDTH, "height": HEIGHT})
    # The title bar folds while we prepare the project. Target its zoom, not the canvas zoom.
    window.alta("settings", "set", "appearance.title_bar_buttons", "always")
    # The Explorer of CodeAlta is closed, and so is its Welcome tab: the pictures show the canvas.
    window.eval("() => { const explorer = document.querySelector('button[title=\"Explorer\"]'); if (explorer?.getAttribute('aria-expanded') === 'true') explorer.click();"
                " const welcome = [...document.querySelectorAll('.flexlayout__tab_button')].find(t => t.textContent.trim() === 'Welcome')?.querySelector('.flexlayout__tab_button_trailing');"
                " if (welcome) { welcome.dispatchEvent(new MouseEvent('mousedown', {bubbles: true})); welcome.click(); } return true; }")
    # Not part of a picture: the toast that says a setting changed, and the tab of a session nobody started. A mass round
    # a block that works does not breathe in them: every take shows it at rest.
    window.eval("() => { let s = document.getElementById('doc-pictures'); if (!s) { s = document.createElement('style'); s.id = 'doc-pictures'; document.head.append(s); }"
                " s.textContent = '.bp6-toast-container, .bp6-overlay-toast-container, #flexlayout-tabbutton-session-draft, #flexlayout-tabbutton-session-draft + .flexlayout__tabset_tab_divider"
                " { display: none !important } .ff-mass-breath { display: none !important }'; return true; }")
    window.until("() => !!document.querySelector('button.window-zoom')", "the zoom of the window")
    window.eval("() => { document.querySelector('button.window-zoom').click(); return true; }")
    for _ in range(8):
        if window.eval("() => document.querySelector('button.window-zoom')?.textContent.trim()") == ZOOM:
            break
        window.eval("""() => { document.querySelector('.window-zoom-steps button[aria-label="Zoom in"]')?.click(); return true; }""")
        time.sleep(0.4)
    else:
        raise AssertionError(f"waited in vain: the zoom of the window at {ZOOM}")
    window.call("press_key", {"key": "Escape"})
    whole(window)
    time.sleep(0.5)


# The window is whole: the buttons of its title bar show in their own room, neither folded into the handle nor over the
# tabs (data-fold is there only in the mode "auto").
WHOLE = "() => { const box = document.querySelector('.window-actions'); return !!box && [undefined, 'shown'].includes(box.dataset.fold); }"


def whole(window):
    window.until(WHOLE, "the buttons of the title bar shown, not folded", 20)


# Where the boards of the canvas show their blocks: the transform of each viewport of React Flow.
VIEWPORTS = "() => [...document.querySelectorAll('.react-flow__viewport')].map(v => v.style.transform).join('|')"


def settled(window, seconds=10):
    """Waits until the canvas stands still: the same viewports in two reads a moment apart, so that no fit or move of a
    board is in flight, no mass of a token flows, and the title bar whole. A board fits again when it gets another size,
    as when a notice comes."""
    window.until("() => !document.querySelector('.ff-flow')", "the masses of the tokens come to rest", seconds)
    deadline = time.time() + seconds
    before = window.eval(VIEWPORTS)
    while True:
        time.sleep(0.5)
        now = window.eval(VIEWPORTS)
        if now == before:
            break
        if time.time() > deadline:
            raise AssertionError("waited in vain: the boards of the canvas stand still")
        before = now
    whole(window)


def take(window, project, runs, names, out):
    """Takes the pictures named. The overview is taken with any of its parts, since it shows them; a part that was not
    asked for is taken for the overview alone, and its own picture stays as it is."""
    joined = "overview" in names or any(name in OVERVIEW for name in names)
    with tempfile.TemporaryDirectory() as aside:
        for theme in ("dark", "light"):
            window.alta("settings", "set", "appearance.theme", theme)
            window.until(f"() => document.documentElement.dataset.theme === '{theme}'", f"the {theme} theme", 20)
            if theme == "dark":
                place(window)
                open_canvas(window, project)
                dress(window)
            window.until(f"() => getComputedStyle(document.querySelector('.ff-app')).colorScheme === '{theme}'", f"the {theme} canvas", 20)
            parts = {}
            for name in SCENES:
                if name not in names and not (joined and name in OVERVIEW):
                    continue
                file = f"factory-{name}-{theme}.webp"
                path = os.path.join(out if name in names else aside, file)
                folders = list(migration_examples(project)) if name == "workflow-migration" else []
                try:
                    SCENES[name](window, runs)
                    settled(window)
                    webp(captured(window, WIDTH, HEIGHT), path)
                finally:
                    while UNDO:
                        UNDO.pop()()
                    for folder in folders:
                        shutil.rmtree(folder)
                if folders:
                    # The editor reads the list of workflows as its view opens: without this, the pictures of the next theme show the notice.
                    view(window, "Runs")
                    edit(window, "issue-to-merge")
                    window.until("() => !document.querySelector('.ff-migration')", "the examples of the migration are gone", 20)
                if name == "settings":
                    window.eval("""() => { document.querySelector('button[aria-label="Close settings"], button[title="Close settings"]')?.click(); return true; }""")
                    window.until("() => !document.querySelector('.ff-settings')", "settings closed")
                if name in ("editor-appearance", "editor-delegated", "editor-skipped"):
                    click(window, ".ff-bar button", "Discard")
                if name in OVERVIEW:
                    parts[name] = path
                if name in names:
                    print(file)
            if joined:
                overview(window, parts, theme, os.path.join(out, f"factory-overview-{theme}.webp"))
                print(f"factory-overview-{theme}.webp")
    reset(window)


def main():
    options = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    options.add_argument("--alta", default=shutil.which("alta") or "alta", help="the alta of CodeAlta Desktop")
    options.add_argument("--only", help="the pictures to take, by name and separated by commas: " + ", ".join(PICTURES))
    options.add_argument("--out", default=os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "docs", "img"), help="the folder of the pictures")
    options.add_argument("--hold", metavar="FILE", help="keep the window open after the pictures: writes where it is to FILE, and ends when FILE is removed")
    args = options.parse_args()
    names = [name.strip() for name in args.only.split(",")] if args.only else PICTURES
    unknown = [name for name in names if name not in PICTURES]
    if unknown:
        raise SystemExit(f"No picture is called {', '.join(unknown)}. The pictures: {', '.join(PICTURES)}.")
    if not shutil.which("cwebp"):
        raise SystemExit("cwebp is not on the PATH: install the WebP tools (brew install webp, apt install webp).")
    os.makedirs(args.out, exist_ok=True)
    with Instance(args.alta, prepare) as instance:
        window = instance.window
        # The plugin can be running before its service accepts the commands in seed.
        # Open the canvas only after seeding: it reads the model profiles on mount.
        deadline = time.time() + 45
        while not any(r.get("type") == "factory.models.list" for r in window.alta("factory", "models", "list")):
            if time.time() > deadline:
                raise AssertionError("waited in vain: the Factory service lists model profiles")
            time.sleep(0.5)
        window.alta("factory", "samples", "install", "--project", instance.project)
        runs = seed(instance.home, window, instance.project)
        product(instance.home, instance.base, instance.project, runs["waiting"])
        runs["project"], runs["home"] = instance.project, instance.home
        if "editor-read-only" in names:
            folder = os.path.join(instance.project, ".alta", "factory", "workflows", "unsupported")
            os.makedirs(folder)
            with open(os.path.join(folder, "workflow.json"), "w") as f:
                json.dump({"version": 99, "displayName": "Release review", "blocks": [], "connections": []}, f, indent=2)
        take(window, instance.project, runs, names, args.out)
        if args.hold:
            with open(args.hold, "w") as f:
                json.dump({"port": instance.mcp_port, "home": instance.home, "project": instance.project, "runs": runs}, f)
            print(f"The window stays open: remove {args.hold} to end.")
            while os.path.exists(args.hold):
                time.sleep(1)


if __name__ == "__main__":
    main()
