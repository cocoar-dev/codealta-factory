import assert from "node:assert/strict";
import {actionOf, cleanupText, countsOf, flowOf, groupRuns, headline, inputError, inputsOf, lastRepos, outcomeOf, repoError, reposOf, runState, sourceOf, worktreesOf} from "../ui/runs.js";

const block = (name, status, more = {}) => ({block: name, round: 0, status, ...more});
const run = (id, status, blocks, more = {}) => ({id, status, blocks, workflow: "projects/shop/issue-fix", task: "Task " + id,
    createdAt: "2026-12-09T08:0" + id.length + ":00", ...more});
const workflows = [{name: "issue-fix", displayName: "Issue fix"}, {name: "release"}, {name: "shared/issue-fix"}];

// The state a run is shown in.
assert.equal(runState(run("a", "running", [block("triage", "done"), block("implement", "running")])), "running");
assert.equal(runState(run("a", "running", [block("triage", "asking")])), "asking");
assert.equal(runState(run("a", "running", [block("approval", "waiting")])), "waiting");
assert.equal(runState(run("a", "running", [block("lint", "failed")])), "failed");
assert.equal(runState(run("a", "blocked", [block("lint", "done")])), "failed");
// A block still at work wins over one that waits beside it.
// What needs a person comes first, also while another branch still works.
assert.equal(runState(run("a", "running", [block("approval", "waiting"), block("docs", "running")])), "waiting");
assert.equal(runState(run("a", "running", [block("docs", "running"), block("triage", "asking")])), "asking");
assert.equal(actionOf(run("a", "running", [block("approval", "waiting"), block("docs", "running")]), null).kind, "decide");
assert.equal(runState(run("a", "finished", [block("merge", "done")])), "finished");

// The workflow of a run is the longest name its address ends with.
assert.equal(flowOf({workflow: "projects/shop/issue-fix"}, workflows), "issue-fix");
assert.equal(flowOf({workflow: "shared/issue-fix"}, workflows), "shared/issue-fix");
assert.equal(flowOf({workflow: "projects/shop/gone"}, workflows), "gone");

// The tiles count the runs of the chosen workflow.
const asking = run("ask", "running", [block("triage", "asking", {questionUrl: "https://github.com/acme/shop/issues/7#c1", session: "s1"})],
    {source: {kind: "issue", id: "7", title: "Tooltip stays open"}});
const waiting = run("wait", "running", [block("approval", "waiting")], {workflow: "projects/shop/release", concurrencyKey: "release"});
const failed = run("fail1", "blocked", [block("lint", "failed")]);
const working = run("work12", "running", [block("implement", "running")], {source: {kind: "pr", id: "31", title: "Close the tooltip"}});
const done = run("done123", "finished", [block("merge", "done")]);
const stopped = run("stop1234", "cancelled", [block("triage", "done")]);
const runs = [asking, waiting, failed, working, done, stopped];
assert.deepEqual(countsOf(runs, "", workflows), {all: 6, needs: 3, running: 1, failed: 1, finished: 1, cancelled: 1});
assert.deepEqual(countsOf(runs, "release", workflows), {all: 1, needs: 1, running: 0, failed: 0, finished: 0, cancelled: 0});

// Grouped by state: what needs you first, then running, finished, cancelled; newest first inside a group.
const byState = groupRuns(runs, {query: "", filter: "all", workflow: "", group: "status"}, workflows);
assert.deepEqual(byState.map(g => [g.key, g.runs.map(r => r.id)]),
    [["needs", ["fail1", "wait", "ask"]], ["running", ["work12"]], ["finished", ["done123"]], ["cancelled", ["stop1234"]]]);
// The search looks at task, id, source title, #number and concurrency key; the filter keeps what its tile counts.
const search = query => groupRuns(runs, {query, filter: "all", workflow: "", group: "none"}, workflows).flatMap(g => g.runs.map(r => r.id));
assert.deepEqual(search("#7"), ["ask"]);
assert.deepEqual(search("TOOLTIP"), ["work12", "ask"]);
assert.deepEqual(search("release"), ["wait"]);
assert.deepEqual(groupRuns(runs, {query: "", filter: "needs", workflow: "issue-fix", group: "none"}, workflows).flatMap(g => g.runs.map(r => r.id)),
    ["fail1", "ask"]);
assert.deepEqual(groupRuns(runs, {query: "", filter: "all", workflow: "", group: "key"}, workflows).map(g => g.key), ["release", ""]);
assert.equal(groupRuns(runs, {query: "nothing", filter: "all", workflow: "", group: "status"}, workflows).length, 0);

// What a row offers.
assert.deepEqual(actionOf(asking), {kind: "answer", block: "triage"});
const release = {blocks: [{id: "approval", type: "wait", ports: ["approve", "reject"]}], connections: []};
assert.deepEqual(actionOf(waiting, release), {kind: "decide", block: "approval", ports: ["approve", "reject"]});
assert.deepEqual(actionOf(waiting), {kind: "decide", block: "approval", ports: []});
assert.deepEqual(actionOf(failed), {kind: "retry", block: "lint"});
assert.deepEqual(actionOf(working), {kind: "cancel"});
assert.equal(actionOf(done), null);
assert.equal(actionOf(stopped), null);

// What a run is about.
assert.equal(headline(asking), "Tooltip stays open");
assert.equal(headline(failed), "Task fail1");
assert.equal(sourceOf(working), "Pull request #31");
assert.equal(sourceOf(failed), null);

// How a finished run ended: only stopped and failed are told apart from success.
assert.equal(outcomeOf(run("a", "finished", [block("stop", "done")], {outcome: "stopped"})), "stopped");
assert.equal(outcomeOf(run("a", "finished", [block("stop", "done")], {outcome: "failed"})), "failed");
assert.equal(outcomeOf(run("a", "finished", [block("merge", "done")], {outcome: "success"})), null);
assert.equal(outcomeOf(run("a", "running", [block("merge", "running")], {outcome: "failed"})), null);

// The values of the inputs of a start, checked as the service checks them.
const version = {name: "version", label: "Version", required: true, pattern: "v?\\d+\\.\\d+\\.\\d+"};
const channel = {name: "channel", choices: ["beta", "stable"], default: "beta"};
assert.deepEqual(inputError(version, " "), {message: "Enter {label}.", params: {label: "Version"}});
assert.deepEqual(inputError(version, "1.2"), {message: "{label} does not have the form {pattern}.", params: {label: "Version", pattern: version.pattern}});
assert.equal(inputError(version, "v1.2.3"), null);
assert.equal(inputError({...version, default: "1.0.0"}, ""), null);
assert.equal(inputError(channel, ""), null);
assert.deepEqual(inputError(channel, "nightly"), {message: "{label} is one of: {choices}.", params: {label: "channel", choices: "beta, stable"}});
assert.equal(inputError({name: "x", pattern: "(unclosed"}, "anything"), null);
assert.equal(inputError({name: "x"}, "a\nb")?.message, "{label}: a value has at most 2000 characters and no line break.");
// A start sends what was filled in; the service takes the defaults for the rest.
assert.deepEqual(inputsOf([version, channel], {version: " v1.2.3 ", channel: ""}), {version: "v1.2.3"});
assert.equal(inputsOf([version, channel], {}), null);
console.log("PASS the runs of a project");

// A run that waits in line, in a project with one run at a time, counts as on its way and can be cancelled.
{
    const queued = run("q", "queued", []);
    assert.equal(runState(queued), "queued");
    assert.deepEqual(actionOf(queued, null), {kind: "cancel"});
    assert.equal(countsOf([queued], "", []).running, 1);
}

// The folders of the further repositories a start gives: each one, trimmed; a repository without one refuses the start.
const repos = [{name: "svc", label: "Service"}, {name: "lib"}];
assert.deepEqual(reposOf(repos, {svc: " /src/svc ", lib: "lib-project"}), {svc: "/src/svc", lib: "lib-project"});
assert.equal(reposOf([], {}), null);
assert.deepEqual(repoError(repos[0], " "), {message: "Give the folder of {label}.", params: {label: "Service"}});
assert.equal(repoError(repos[1], "/src/lib"), null);
assert.equal(repoError(repos[1], "a\nb")?.message, "{label}: a folder has no line break.");
// What the dialog offers: the folders of the latest run of that workflow that had them.
const withRepos = (id, createdAt, folders) => run(id, "finished", [], {workflow: "projects/shop/release", createdAt,
    repos: Object.entries(folders).map(([name, directory]) => ({name, directory, targetBranch: "main", targetCommit: "abc", worktree: null}))});
assert.deepEqual(lastRepos([withRepos("a", "2026-12-09T08:00:00", {svc: "/old"}), withRepos("bb", "2026-12-10T08:00:00", {svc: "/new", lib: "/lib"}),
    run("c", "finished", [], {createdAt: "2026-12-11T08:00:00"})], "release", workflows), {svc: "/new", lib: "/lib"});
assert.deepEqual(lastRepos([], "release", workflows), {});
// The worktrees of a run: its own and those of its repositories that are there.
assert.deepEqual(worktreesOf({worktree: "/w/run", repos: [{name: "svc", worktree: "/w/svc"}, {name: "lib", worktree: null}]}),
    [{repo: null, path: "/w/run"}, {repo: "svc", path: "/w/svc"}]);
assert.deepEqual(worktreesOf({worktree: null}), []);
// What a clean-up of runs says: how many went, and why each that stayed stayed, as the service gives the reason.
assert.equal(cleanupText({removed: ["a", "b"], kept: []}), "Removed 2 runs.");
assert.equal(cleanupText({removed: ["a"], kept: ["k"], reasons: {k: {en: "The worktree of the repository 'svc' stays: dirty.", de: "x"}}}),
    "Removed 1 runs; kept 1: k: The worktree of the repository 'svc' stays: dirty.");
assert.equal(cleanupText({removed: [], kept: ["k"]}), "Removed 0 runs; kept 1: their worktree has changes not committed.");
console.log("PASS repositories of a start and of a run");
