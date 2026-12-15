import assert from "node:assert/strict";
import {actionOf, cancelNote, cleanupText, continueAsked, continueRequest, continuedTo, countsOf, effectsAgreed, exitsOf, gatesAgreed, freshChoice, previewAsked, previewChange, previewCurrent, previewIdle, previewRead, previewRun, givenTo,
    placeOf, placesNamed, placesEditable, putAt, addAt, takeAway, dropCounts, pointsOf, placeChoices, countersOf, resetsOffered, resetsShown, resetAnswered, resetAsked, mapRows, mappedTo, decisionOf, flowOf, groupRuns, happenings, headline, inputError, inputsOf, lastRepos, outcomeOf, repoError, reposOf, runState, sentBack, sourceOf, usageOf, waitedOf,
    worktreesOf} from "../ui/runs.js";
import {announcement, arrivals, pointBefore, rideOf, tokenKey, tokenLine, tokenPlaces, tokenText} from "../ui/tokens.js";
import {viewOf} from "../ui/graph.js";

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

// What a run cost, where its work went back, how long it waited for a person, and what happened to it.
{
    const usage = (cost, more = {}) => ({turns: 1, models: ["fable"], inputTokens: 1000, outputTokens: 100, cost, costUnit: cost == null ? null : "USD", ...more});
    const told = run("t", "finished", [
        block("implement", "done", {port: "next", usage: usage(0.4), startedAt: "2026-12-09T08:00:00", endedAt: "2026-12-09T08:03:00"}),
        block("gates", "done", {port: "pass", cause: {block: "implement", port: "next", round: 0}}),
        block("review", "done", {port: "rework", usage: usage(0.1, {models: ["opus"]}), cause: {block: "gates", port: "pass", round: 0}}),
        block("implement", "done", {round: 1, port: "next", usage: usage(0.2), cause: {block: "review", port: "rework", round: 0}, sentBack: true,
            dialog: [{question: "Which?", askedAt: "2026-12-09T08:05:00", answer: "This.", answeredAt: "2026-12-09T08:07:00"}]}),
        // The rounds that follow in the loop are not ways back, and a round the limit refused did not run.
        block("gates", "done", {round: 1, port: "pass", cause: {block: "implement", port: "next", round: 1}}),
        block("review", "done", {round: 1, port: "pass", cause: {block: "gates", port: "pass", round: 1}}),
        block("implement", "failed", {round: 2, notRun: true, cause: {block: "review", port: "rework", round: 1}}),
        block("approval", "done", {port: "approve", startedAt: "2026-12-09T08:10:00", endedAt: "2026-12-09T08:13:00"})],
        {createdAt: "2026-12-09T08:00:00", endedAt: "2026-12-09T08:13:00", outcome: "success", origin: {kind: "canvas"}, events: [
            {at: "2026-12-09T08:04:00", kind: "retry", block: "review", round: 0, by: {kind: "canvas"}, detail: '{"reason":"exit 1","fromStart":true}'},
            {at: "2026-12-09T08:13:00", kind: "decide", block: "approval", round: 0, by: {kind: "canvas"}, detail: "approve"},
            {at: "2026-12-09T08:20:00", kind: "verdict", by: {kind: "canvas"}, detail: "good"}]});
    const all = usageOf(told.blocks);
    assert.deepEqual([all.turns, all.models, all.inputTokens, all.outputTokens, all.costUnit], [3, ["fable", "opus"], 3000, 300, "USD"]);
    assert.ok(Math.abs(all.cost - 0.7) < 1e-9);
    assert.equal(usageOf([block("lint", "done")]), null);
    // Costs in two units are no sum, and a provider that reports no cost leaves the tokens.
    assert.equal(usageOf([{usage: usage(1)}, {usage: usage(1, {costUnit: "EUR"})}]).cost, null);
    assert.equal(usageOf([{usage: usage(null)}]).cost, null);
    assert.equal(usageOf([{usage: usage(null)}, {usage: usage(0.5)}]).cost, 0.5);

    assert.deepEqual(sentBack(told).map(b => b.block + "#" + b.round), ["implement#1"]);

    assert.equal(decisionOf(told, told.blocks.at(-1)).detail, "approve");
    assert.equal(decisionOf(told, told.blocks[0]), undefined);
    // The question waited two minutes and the wait block three; a block that is one by its workflow counts without a decision.
    assert.equal(waitedOf(told, null, 0), 5 * 60000);
    const open = run("w", "running", [block("hold", "running", {startedAt: "2026-12-09T08:00:00"})]);
    assert.equal(waitedOf(open, null, Date.parse("2026-12-09T08:02:00Z")), 0);
    assert.equal(waitedOf(open, {blocks: [{id: "hold", type: "wait"}]}, Date.parse("2026-12-09T08:02:00Z")), 2 * 60000);
    assert.equal(waitedOf({...open, endedAt: "2026-12-09T08:01:00"}, {blocks: [{id: "hold", type: "wait"}]}, Date.parse("2026-12-09T09:00:00Z")), 60000);

    // A round carried over from the run before counts for no cost, wait or way back of this run.
    const carried = {...told, blocks: [...told.blocks.map(b => ({...b, carriedFrom: "a1b2c3d4e5f6", sentBack: false})), block("approval", "waiting", {round: 1, startedAt: "2026-12-09T09:00:00"})],
        endedAt: "2026-12-09T09:01:00"};
    assert.equal(usageOf(carried.blocks), null);
    assert.deepEqual(sentBack(carried), []);
    assert.equal(waitedOf(carried, null, 0), 60000);

    // The end of the run stands where it happened: after the decision that led to it, before the verdict on it.
    assert.deepEqual(happenings(told).map(e => e.kind), ["start", "retry", "decide", "finish", "verdict"]);
    assert.deepEqual(happenings(told)[1].detail, {reason: "exit 1", fromStart: true});
    assert.deepEqual([happenings(told)[0].by.kind, happenings(told)[3].detail], ["canvas", "success"]);
    // A counter reset says its port.
    assert.deepEqual(happenings({...told, events: [{at: "2026-12-09T08:01:00", kind: "returns-reset", block: "owner", detail: "{\"port\":\"rework\",\"after\":4}"}]})[1].detail,
        {port: "rework", after: 4});
    // A run cancelled before the events were kept still ends with its cancel; one with the event shows it once.
    const old = run("o", "cancelled", [block("hold", "cancelled")], {endedAt: "2026-12-09T08:01:00"});
    assert.deepEqual(happenings(old).map(e => e.kind), ["start", "cancel"]);
    const noted = {...old, events: [{at: "2026-12-09T08:01:00", kind: "cancel", by: {kind: "canvas"}, detail: "Wrong issue."}]};
    assert.deepEqual(happenings(noted).map(e => e.kind), ["start", "cancel"]);
    assert.equal(cancelNote(noted), "Wrong issue.");
    assert.equal(cancelNote(old), null);
    assert.equal(cancelNote({...old, events: [{kind: "cancel", detail: "restart"}]}), null);
}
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
// A run that was continued has only the worktrees of repositories the run that continues it did not take over.
assert.deepEqual(worktreesOf({worktree: "/w/run", continuedBy: "b", repos: [{name: "svc", worktree: "/w/svc", handedTo: "b"}, {name: "lib", worktree: "/w/lib"}]}),
    [{repo: "lib", path: "/w/lib"}]);
// What a clean-up of runs says: how many went, and why each that stayed stayed, as the service gives the reason.
assert.equal(cleanupText({removed: ["a", "b"], kept: []}), "Removed 2 runs.");
assert.equal(cleanupText({removed: ["a"], kept: ["k"], reasons: {k: {en: "The worktree of the repository 'svc' stays: dirty.", de: "x"}}}),
    "Removed 1 runs; kept 1: k: The worktree of the repository 'svc' stays: dirty.");
assert.equal(cleanupText({removed: [], kept: ["k"]}), "Removed 0 runs; kept 1: their worktree has changes not committed.");
console.log("PASS repositories of a start and of a run");

// What continuing is asked with: a list only when it names something, and the same for the preview and the run.
assert.deepEqual(continueAsked({fresh: false, entries: [], map: []}), {fresh: false, entries: null, map: null, reset: null});
assert.deepEqual(continueAsked({fresh: false, entries: ["lead", "gates.checks"], map: [{from: "implement", to: "build", label: "x"}], reset: ["owner.rework"]}),
    {fresh: false, entries: ["lead", "gates.checks"], map: [{from: "implement", to: "build"}], reset: ["owner.rework"]});
// A result goes to one block: another choice replaces the one before, none leaves it.
assert.deepEqual(mappedTo([{from: "a", to: "x"}, {from: "b", to: "y"}], "a", "z"), [{from: "b", to: "y"}, {from: "a", to: "z"}]);
assert.deepEqual(mappedTo([{from: "a", to: "x"}], "a", ""), []);
// The rows of the results left come from the preview shown, in the order of their ids: a result it leaves, with the
// blocks it names, and one it took as given, with the blocks it names for that one; none offers what another row has.
const why = {en: "No block has this id.", de: "x"};
const preview = (left, mapped = [], more = {}) => ({faults: [], entries: [], carried: [], left, mapped, ...more});
const first = preview([{block: "implement", round: 1, why, targets: ["lead", "build"], stood: null}, {block: "fin", round: 0, why, targets: null, stood: null},
    {block: "check", round: 0, why, targets: ["lead", "build"], stood: 0}]);
assert.deepEqual(mapRows(first, []).map(r => [r.block, r.to, r.targets, r.stood]),
    [["check", "", ["lead", "build"], 0], ["fin", "", null, null], ["implement", "", ["lead", "build"], null]]);
// While the next preview is read, a block chosen for one row is offered to no other.
assert.deepEqual(mapRows(first, [{from: "implement", to: "lead"}]).map(r => r.targets), [["build"], null, ["lead", "build"]]);
// implement goes to lead: the next preview takes it, with what it may go to instead, and keeps its row in its place.
const second = preview([{block: "fin", round: 0, why, targets: null, stood: null}, {block: "check", round: 0, why, targets: ["build"], stood: 0}],
    [{from: "implement", to: "lead", round: 1, stood: null, targets: ["lead", "build"]}], {carried: [{block: "lead", round: 1, was: "implement"}]});
assert.deepEqual(mapRows(second, [{from: "implement", to: "lead"}]).map(r => [r.block, r.to, r.targets]),
    [["check", "", ["build"]], ["fin", "", null], ["implement", "lead", ["lead", "build"]]]);
// The last result mapped keeps its other choices, as the preview names them for the workflow it read: publish now, not build.
const alone = preview([], [{from: "implement", to: "lead", round: 1, stood: null, targets: ["lead", "publish"]}], {carried: [{block: "lead", round: 1}]});
assert.deepEqual(mapRows(alone, [{from: "implement", to: "lead"}]).map(r => [r.block, r.to, r.targets]), [["implement", "lead", ["lead", "publish"]]]);
// A mapping asked that the preview neither leaves nor took, as when it could not read the workflow, is a row to take back.
assert.deepEqual(mapRows(preview([]), [{from: "implement", to: "lead"}]).map(r => [r.block, r.to, r.targets]), [["implement", "lead", ["lead"]]]);
// Given to a block only as the preview carries it: it can continue, and brings the result there, or goes on there.
assert.equal(givenTo(alone, "implement"), "lead");
assert.equal(givenTo({...alone, faults: [why]}, "implement"), null);
assert.equal(givenTo(preview([], [], {map: [{from: "implement", to: "lead"}]}), "implement"), null);
assert.equal(givenTo(preview([], [{from: "owner", to: "judge", round: 0, stood: 0, targets: ["judge"]}], {entries: ["plan"]}), "owner"), null);
assert.equal(givenTo(preview([], [{from: "owner", to: "judge", round: 0, stood: 0, targets: ["judge"]}], {entries: ["judge"]}), "owner"), "judge");
console.log("PASS where a run that continues goes on, and the results it gives to blocks of another id");


// The tokens of a run on a board: on the connection shown they came by, else beside the input of their block.
const forked = {blocks: [{id: "lead", type: "wait"}, {id: "a", type: "agent", label: "Security"}, {id: "b", type: "agent"}, {id: "j", type: "wait", join: "all", label: "Approval"},
    {id: "gates.look", type: "wait"}, {id: "gates.fix", type: "agent"}],
    connections: [{from: "start", port: "next", to: "lead"}, {from: "lead", port: "next", to: "a"}, {from: "lead", port: "next", to: "b"}, {from: "a", port: "pass", to: "j"},
        {from: "b", port: "pass", to: "j"}, {from: "j", port: "pass", to: "gates.look"}, {from: "gates.look", port: "fail", to: "gates.fix"}, {from: "gates.fix", port: "next", to: "gates.look"},
        {from: "gates.look", port: "pass", to: "end"}],
    subflows: [{id: "gates", label: "Gates", flow: "gates", blocks: ["gates.look", "gates.fix"],
        definition: {blocks: [{id: "look", type: "wait"}, {id: "fix", type: "agent"}, {id: "pass", type: "exit"}],
            connections: [{from: "start", port: "next", to: "look"}, {from: "look", port: "fail", to: "fix"}, {from: "fix", port: "next", to: "look"}, {from: "look", port: "pass", to: "pass"}]}}]};
const token = (at, from, port, state, round = 0) => ({at, round, from, port, state});
const placed = (tokens, definition = forked, prefix = "") => {
    const {definition: drawn, merged} = viewOf(definition);
    return tokenPlaces(tokens, drawn, merged, prefix).map(p => [p.token.at, p.edge, p.node]);
};
assert.deepEqual(placed([token("b", "lead", "next", "working"), token("j", "a", "pass", "held"), token("lead", null, null, "waiting")]),
    [["b", "lead|next|b", "b"], ["j", "a|pass|j", "j"], ["lead", null, "lead"]]);
// In a collapsed subflow a token is at its block: on the connection into it, or beside it when it came from inside.
assert.deepEqual(placed([token("gates.look", "j", "pass", "waiting"), token("gates.look", "gates.fix", "next", "waiting", 1)]),
    [["gates.look", "j|pass|gates", "gates"], ["gates.look", null, "gates"]]);
// In the opened subflow at its own block: from inside by its connection, from outside by the start; one outside is not there.
const sub = forked.subflows[0].definition;
assert.deepEqual(placed([token("gates.look", "gates.fix", "next", "waiting", 1), token("gates.look", "j", "pass", "waiting"), token("j", "a", "pass", "held")], sub, "gates."),
    [["gates.look", "fix|next|look", "look"], ["gates.look", "start|next|look", "look"]]);
// Two levels: a token in a subflow inside a collapsed subflow is at the outer one, on the connection drawn into it.
const nested = {blocks: [{id: "lead", type: "wait"}, {id: "gates.inner.look", type: "wait"}, {id: "gates.fix", type: "agent"}],
    connections: [{from: "start", port: "next", to: "lead"}, {from: "lead", port: "next", to: "gates.inner.look"}, {from: "gates.inner.look", port: "fail", to: "gates.fix"},
        {from: "gates.fix", port: "next", to: "end"}],
    subflows: [{id: "gates.inner", blocks: ["gates.inner.look"], definition: {blocks: [], connections: []}},
        {id: "gates", blocks: ["gates.inner.look", "gates.fix"], definition: {blocks: [], connections: []}}]};
assert.deepEqual(viewOf(nested).definition.connections.map(c => c.from + "." + c.port + " -> " + c.to), ["start.next -> lead", "lead.next -> gates", "gates.next -> end"]);
assert.deepEqual(placed([token("gates.inner.look", "lead", "next", "waiting"), token("gates.fix", "gates.inner.look", "fail", "working")], nested),
    [["gates.inner.look", "lead|next|gates", "gates"], ["gates.fix", null, "gates"]]);
// The connection a token lies on, which the board draws as taken: in the opened subflow, one from outside lies on its start.
assert.equal(tokenLine(token("gates.look", "j", "pass", "held"), "gates."), "start|next|look");
assert.equal(tokenLine(token("gates.look", "gates.fix", "next", "held"), "gates."), "fix|next|look");
assert.equal(tokenLine(token("gates.look", "j", "pass", "held")), "j|pass|gates.look");
assert.equal(tokenLine(token("j", "a", "pass", "held"), "gates."), null);
assert.equal(tokenLine(token("lead", null, null, "waiting")), null);
// A connection the board does not have, as one of a workflow before, leaves the token beside its block.
assert.deepEqual(placed([token("b", "gone", "next", "waiting")]), [["b", null, "b"]]);

// What a token says, by its state and its block.
assert.equal(tokenText(token("j", null, null, "waiting"), forked), "Approval waits for your decision");
assert.equal(tokenText(token("a", "lead", "next", "waiting"), forked), "Security asks and waits for your answer");
assert.equal(tokenText(token("b", "lead", "next", "working"), forked), "b works");
assert.equal(tokenText(token("j", "a", "pass", "held"), forked), "Came from Security: waits at Approval for the other branches");
assert.equal(tokenText(token("b", "lead", "next", "stopped"), forked), "The run stands still at b");
// In a preview nothing runs yet: a token says what the new run would do there.
assert.equal(tokenText(token("b", "lead", "next", "working"), forked, true), "The new run would go on at b: it would work");
assert.equal(tokenText(token("j", null, null, "waiting", 1), forked, true), "The new run would go on at Approval: it would wait for you · Round 2");
assert.equal(tokenText(token("j", "a", "pass", "held"), forked, true), "Came from Security: would wait at Approval for the other branches");

// A token rides when it is new: at another block, round or connection than the board showed for the run before; never
// when the board shows the run first.
const before = [token("b", "lead", "next", "waiting"), token("j", "a", "pass", "held")];
assert.deepEqual([...arrivals(null, before)], []);
assert.deepEqual([...arrivals(before.map(tokenKey), [token("j", "b", "pass", "waiting")])], ["j#0|b.pass"]);
assert.deepEqual([...arrivals(before.map(tokenKey), [token("b", "lead", "next", "stopped"), token("j", "a", "pass", "stopped")])], []);
assert.deepEqual([...arrivals([tokenKey(token("lead", null, null, "waiting"))], [token("lead", "j", "rework", "waiting", 1)])], ["lead#1|j.rework"]);

// A screen reader is told where a token comes to rest at a person or where the run stands still; not each step of the
// work, not what it was told before, and nothing when the board shows the run first.
assert.equal(announcement(null, [token("j", null, null, "waiting")], forked), "");
assert.equal(announcement(before, [token("b", "lead", "next", "working"), token("j", "a", "pass", "held")], forked), "");
assert.equal(announcement(before, [token("b", "lead", "next", "stopped"), token("j", "b", "pass", "waiting")], forked),
    "The run stands still at b. Approval waits for your decision");
assert.equal(announcement([token("j", "b", "pass", "waiting")], [token("j", "b", "pass", "waiting")], forked), "");
// A block reached again says its round, so that its second arrival is not the words of the first.
assert.equal(tokenText(token("j", "lead", "next", "waiting", 1), forked), "Approval waits for your decision · Round 2");
assert.equal(announcement([token("j", "b", "pass", "waiting")], [token("j", "b", "pass", "waiting", 1)], forked), "Approval waits for your decision · Round 2");

// It sits back from the end of its line, and rides there from the start of the line by its corners.
const bent = [[0, 0], [100, 0], [100, 50]];
assert.deepEqual(pointBefore(bent, 24), [100, 26]);
assert.deepEqual(pointBefore(bent, 80), [70, 0]);
assert.deepEqual(pointBefore([[0, 0], [10, 0]], 24), [0, 0]);
assert.deepEqual(rideOf(bent, 24), [{transform: "translate(-100px, -26px)", offset: 0}, {transform: "translate(0px, -26px)", offset: 100 / 126},
    {transform: "translate(0px, 0px)", offset: 1}]);
assert.deepEqual(rideOf(bent, 80).map(f => f.offset), [0, 1]);
console.log("PASS where the tokens of a run are drawn, what they say and when they ride");

// The preview shown is the latest that was read, with what it was asked with; it stays while the next is read, and an
// answer to a request asked before another is dropped.
{
    const ask = (state, number, asking) => previewAsked(state, number, asking);
    const one = {name: "make", fresh: false, entries: null, map: null}, other = {...one, entries: ["check"]};
    let state = ask(previewIdle, 1, one);
    assert.equal(state.reading, true);
    state = previewRead(state, 1, {confirmation: "c1", fresh: false});
    assert.deepEqual([state.reading, state.reads, state.shown.confirmation, state.shown.asking], [false, 1, "c1", one]);
    state = ask(state, 2, other);
    assert.equal(state.shown.confirmation, "c1");
    // The answer to the first request comes late: it is not shown.
    assert.equal(previewRead(state, 1, {confirmation: "late"}), state);
    state = previewRead(state, 2, {confirmation: "c2", fresh: false});
    assert.deepEqual([state.shown.confirmation, state.shown.asking, state.reads], ["c2", other, 2]);
    // One that could not be read keeps the one before, said as failed with its reason; a late failure of an older request
    // is no failure of the preview.
    const failed = previewRead(ask(state, 3, one), 3, null, "The service is away.");
    assert.deepEqual([failed.failed, failed.reading, failed.shown.confirmation], ["The service is away.", false, "c2"]);
    assert.equal(previewRead(ask(state, 4, one), 3, null, "late").failed, null);
    // Asking anew clears the failure of the read before: it is not shown while the next is read.
    assert.deepEqual([ask(failed, 5, other).failed, ask(failed, 5, other).reading, ask(failed, 5, other).shown.confirmation], [null, true, "c2"]);
    // The preview of what is asked now: none while it is read, after a failure, or for another request.
    assert.equal(previewCurrent(state, other).confirmation, "c2");
    assert.equal(previewCurrent(state, one), null);
    assert.equal(previewCurrent(ask(state, 4, other), other), null);
    assert.equal(previewCurrent(failed, one), null);
    // Continuing sends what the preview shown was asked with, its workflow too, and its confirmation.
    assert.deepEqual(continueRequest({id: "r1"}, state.shown, "Go on.", true, "de"),
        {runId: "r1", name: "make", fresh: false, entries: ["check"], map: null, task: "Go on.", confirmation: "c2", allowEffects: true, allowSkippedGates: false, language: "de"});
    assert.equal(continueRequest({id: "r1"}, state.shown, "", false, "en", true).allowSkippedGates, true);
}

// The graph of a preview: the workflow it read, the results it carries at their blocks as the run that continues will have
// them, read in the run before under the id they had there, the way its token passes, and its tokens; nothing of the
// rounds of the run before.
{
    const ran = run("r1", "blocked", [block("work", "done", {port: "pass"}), block("gate", "failed")], {definition: "{\"blocks\":[]}", tokens: [token("gate", "work", "pass", "stopped")]});
    const shown = {definition: "{\"blocks\":[{\"id\":\"build\"}]}", entries: ["gate"], beside: [], passed: [{block: "build", port: "pass", rerouted: false}],
        carried: [{block: "build", round: 0, port: "pass", changed: true, from: "r0", unconfirmed: false, was: "work", type: "checks"}],
        map: [{from: "work", to: "build"}, {from: "gone", to: "gate"}], mapped: [{from: "work", to: "build"}],
        tokens: [token("gate", "build", "pass", "working")], changes: {added: ["gates.lint"], changed: [{block: "gate", what: ["checks"]}], removed: ["work"]}};
    const board = previewRun(ran, shown);
    assert.deepEqual([board.id, board.preview, board.status, board.definition], ["preview:r1", true, "running", shown.definition]);
    assert.deepEqual(board.blocks, [{block: "build", round: 0, status: "done", port: "pass", carriedFrom: "r0", carriedChanged: true, carriedUnconfirmed: false, carriedWas: "work",
        carriedType: "checks", outputOf: {run: "r1", block: "work"}}]);
    assert.deepEqual([board.tokens, board.walk.passed], [shown.tokens, shown.passed]);
    // A mapping asked that the preview did not take sends no output to another block.
    assert.equal(previewRun(ran, {...shown, carried: [{...shown.carried[0], block: "gate"}]}).blocks[0].outputOf.block, "gate");
    // Without a workflow to show, the workflow of the run with nothing on it: no token, round or way of the run beneath.
    for (const without of [null, {...shown, definition: null}]) {
        const still = previewRun(ran, without);
        assert.deepEqual([still.id, still.preview, still.definition, still.tokens, still.blocks, still.walk], ["preview:r1", true, ran.definition, [], [], null]);
    }
    // New and changed blocks; a subflow shown as one block is changed when a block in it is.
    assert.equal(previewChange("gates.lint", shown.changes), "new");
    assert.equal(previewChange("gate", shown.changes), "changed");
    assert.equal(previewChange("gates", shown.changes, ["gates.lint", "gates.test"]), "changed");
    assert.equal(previewChange("build", shown.changes), null);
    assert.equal(previewChange("gate", null), null);
}
// The word for what acts outward belongs to the preview it was given at: a preview read since, with other outward
// actions, has another confirmation, and is not agreed to; one that asks for no word needs none.
{
    const asks = {needsEffects: true, confirmation: "c1"}, next = {needsEffects: true, confirmation: "c2"};
    assert.equal(effectsAgreed(asks, "c1"), true);
    assert.equal(effectsAgreed(next, "c1"), false);
    assert.equal(effectsAgreed(asks, null), false);
    assert.equal(effectsAgreed({needsEffects: false, confirmation: "c3"}, null), true);
    assert.equal(effectsAgreed(null, "c1"), false);
    // So is the word for the gates the token skips.
    const skips = {skippedGates: ["gate"], confirmation: "c1"};
    assert.equal(gatesAgreed(skips, "c1"), true);
    assert.equal(gatesAgreed({...skips, confirmation: "c2"}, "c1"), false);
    assert.equal(gatesAgreed(skips, null), false);
    assert.equal(gatesAgreed({skippedGates: [], confirmation: "c3"}, null), true);
    assert.equal(gatesAgreed(null, "c1"), false);
}

// The connections crossed, by the block and port the token leaves: a port with two connections is one exit.
{
    const crossed = [{from: "owner", port: "rework", to: "lead", back: true, count: 2, limit: 3}, {from: "owner", port: "rework", to: "docs", back: true, count: 1, limit: 3},
        {from: "unity", port: "pass", to: "visual", back: false}];
    assert.deepEqual(exitsOf(crossed).map(e => [e.from, e.port, e.lines.map(l => l.to)]), [["owner", "rework", ["lead", "docs"]], ["unity", "pass", ["visual"]]]);
    assert.deepEqual(exitsOf(null), []);
}

// From the start shows what is asked; only the preview of exactly that request begins afresh where nothing asked it, for a
// run that stood nowhere, and then it stays so until a block is named. A failed read shows what is asked.
{
    const stood = {fresh: false, entries: [], map: []};
    assert.deepEqual(freshChoice({...stood, fresh: true}, null), {checked: true, locked: false});
    assert.deepEqual(freshChoice(stood, null), {checked: false, locked: false});
    assert.deepEqual(freshChoice(stood, {fresh: true}), {checked: true, locked: true});
    assert.deepEqual(freshChoice({...stood, entries: ["lead"]}, {fresh: true}), {checked: false, locked: false});
    assert.deepEqual(freshChoice({...stood, fresh: true}, {fresh: true}), {checked: true, locked: false});
}

// Moving the token: the graph and the list edit the places to go on at by the same rules. A place is a block (before it)
// or <block>.<port> (behind it), the longest id of a block first, as the service reads it.
{
    const blocks = [{id: "lead", type: "agent"}, {id: "owner", type: "wait"}, {id: "gates", type: "flow"}, {id: "gates.lint", type: "checks"}, {id: "gates.out", type: "exit"},
        {id: "docs", type: "agent"}];
    assert.deepEqual(placeOf("lead", blocks), {name: "lead", block: "lead", port: null});
    assert.deepEqual(placeOf("owner.rework", blocks), {name: "owner.rework", block: "owner", port: "rework"});
    assert.deepEqual(placeOf("gates.lint.fail", blocks), {name: "gates.lint.fail", block: "gates.lint", port: "fail"});
    assert.equal(placeOf("nowhere.x", blocks), null);
    // With none named, the places are where the run stood, as the preview of exactly this request says it, and the first
    // change names them: a drop replaces the place of the token dragged, a click takes it away, and with the last one gone
    // it goes on where the run stood.
    const stood = {fresh: false, entries: [], map: [], reset: []}, current = {fresh: false, entries: ["owner", "docs"]};
    assert.deepEqual(placesNamed(stood, current), ["owner", "docs"]);
    assert.deepEqual(placesNamed(stood, {fresh: true, entries: []}), []);
    assert.deepEqual(putAt(stood, current, "owner", "owner.rework").entries, ["owner.rework", "docs"]);
    assert.deepEqual(addAt({...stood, entries: ["lead"]}, current, "docs").entries, ["lead", "docs"]);
    assert.deepEqual(putAt({...stood, entries: ["lead", "docs"]}, current, "lead", "docs").entries, ["docs"]);
    assert.deepEqual(takeAway(stood, current, "owner").entries, ["docs"]);
    assert.deepEqual(takeAway({...stood, entries: ["lead"]}, current, "lead").entries, []);
    // While the preview of this request is read, where the run stood is not known: nothing is named from the preview of
    // another request, as one read before the last place was taken away, from the start or with another mapping.
    assert.equal(placesNamed(stood, null), null);
    for (const edit of [putAt(stood, null, "owner", "lead"), addAt(stood, null, "lead"), takeAway(stood, null, "owner")]) assert.equal(edit, null);
    // A token of a preview read for another request stands for a place no longer named: nothing moves; nor does a place
    // named already get a second token, or a token put where it lies.
    assert.equal(putAt({...stood, entries: ["lead"]}, current, "gone", "docs"), null);
    assert.equal(putAt({...stood, entries: ["lead"]}, current, "lead", "lead"), null);
    assert.equal(addAt({...stood, entries: ["lead"]}, current, "lead"), null);
    assert.equal(takeAway({...stood, entries: ["lead"]}, current, "docs"), null);
    // The list and the graph change the places under one rule: a workflow chosen and read, not from the start, nothing
    // being sent, and the places known.
    const can = more => placesEditable({where: stood, current, name: "make", blocks, sending: false, ...more});
    assert.equal(can({}), true);
    assert.equal(can({where: {...stood, fresh: true}}), false);
    assert.equal(can({name: ""}), false);
    assert.equal(can({blocks: null}), false);
    assert.equal(can({sending: true}), false);
    assert.equal(can({current: null}), false);
    assert.equal(can({where: {...stood, entries: ["lead"]}, current: null}), true);
    // A drop counts for the preview its drag began on, and not while the next is read.
    assert.equal(dropCounts(3, {reads: 3, reading: false}), true);
    assert.equal(dropCounts(3, {reads: 4, reading: false}), false);
    assert.equal(dropCounts(3, {reads: 3, reading: true}), false);
    // The points of each connection: its end before the block it leads to, and its beginning once per port; none at the
    // start or end of the workflow, at an exit of a subflow, or where the connections a line stands for differ.
    const lines = [
        {key: "start|next|lead", parts: [{from: "start", port: "next", to: "lead"}]},
        {key: "lead|pass|owner", parts: [{from: "lead", port: "pass", to: "owner"}]},
        {key: "owner|rework|lead", parts: [{from: "owner", port: "rework", to: "lead"}]},
        {key: "owner|rework|docs", parts: [{from: "owner", port: "rework", to: "docs"}]},
        {key: "owner|approve|gates", parts: [{from: "owner", port: "approve", to: "gates.lint"}]},
        {key: "gates|pass|end", parts: [{from: "gates.lint", port: "pass", to: "gates.out"}, {from: "gates.lint", port: "pass", to: "end"}]},
        {key: "gates|fail|docs", parts: [{from: "gates.lint", port: "fail", to: "docs"}, {from: "gates.other", port: "fail", to: "docs"}]}];
    assert.deepEqual(pointsOf(lines, blocks), {
        "start|next|lead": {end: "lead", start: null}, "lead|pass|owner": {end: "owner", start: "lead.pass"},
        "owner|rework|lead": {end: "lead", start: "owner.rework"}, "owner|rework|docs": {end: "docs", start: null},
        "owner|approve|gates": {end: "gates.lint", start: "owner.approve"}, "gates|pass|end": {end: null, start: "gates.lint.pass"},
        "gates|fail|docs": {end: "docs", start: null}});
    // The list offers both kinds for every block a token can stand at, in the order of the blocks.
    const definition = {connections: lines.flatMap(l => l.parts)};
    assert.deepEqual(placeChoices(blocks, definition).map(c => c.name), ["lead", "lead.pass", "owner", "owner.rework", "owner.approve", "gates.lint", "gates.lint.pass", "gates.lint.fail", "docs"]);
    assert.deepEqual(placeChoices(null, definition), []);
    // A counter is shown at every connection the service counts, at nothing too, and says whether its port is to count anew.
    const returns = [{from: "owner", port: "rework", to: "lead", count: 0, limit: 3}, {from: "lead", port: "pass", to: "owner", count: 1, limit: 0}];
    assert.deepEqual(countersOf(returns, lines[2].parts), [{from: "owner", port: "rework", to: "lead", count: 0, limit: 3, reset: false}]);
    assert.equal(countersOf(returns, lines[2].parts, ["owner.rework"])[0].reset, true);
    assert.equal(countersOf(returns, lines[1].parts)[0].count, 1);
    assert.deepEqual(countersOf(returns, lines[3].parts), []);
    assert.deepEqual(countersOf(null, lines[2].parts), []);
    // A connection drawn for two, out of a subflow shown as one block, has the counters of both, each with its reset.
    const merged = [{from: "gates.lint", port: "fail", to: "docs", count: 1, limit: 2}, {from: "gates.other", port: "fail", to: "docs", count: 0, limit: 2}];
    assert.deepEqual(countersOf(merged, lines[6].parts, ["gates.other.fail"]).map(c => [c.from, c.count, c.reset]), [["gates.lint", 1, false], ["gates.other", 0, true]]);
    // From the start, asked or because the run had finished, no counter offers to count anew; whatever the request holds is
    // shown all the same, with a way to take it back, as a port no counter stands for.
    assert.equal(resetsOffered(stood, current), true);
    assert.equal(resetsOffered({...stood, fresh: true}, current), false);
    assert.equal(resetsOffered(stood, {fresh: true, entries: []}), false);
    const asking = {...stood, reset: ["owner.rework", "gone.port"]};
    assert.deepEqual(resetsShown(asking, returns, true), {lines: returns, loose: ["gone.port"]});
    assert.deepEqual(resetsShown(asking, returns, false), {lines: [], loose: ["owner.rework", "gone.port"]});
    assert.deepEqual(resetsShown(stood, null, true), {lines: [], loose: []});
    // The answer of a reset at a run belongs to the counter and the run it was asked at: one that comes after another
    // counter or run was opened is dropped.
    const asked = {key: "owner|rework|lead", runId: "r1"}, answer = {block: "owner", port: "rework", retry: ["lead"], run: {id: "r1"}};
    assert.deepEqual(resetAnswered(asked, asked, answer), {...asked, done: answer});
    assert.deepEqual(resetAnswered({...asked, runId: "r2"}, asked, answer), {...asked, runId: "r2"});
    assert.deepEqual(resetAnswered({...asked, key: "x"}, asked, answer), {...asked, key: "x"});
    assert.equal(resetAnswered(null, asked, answer), null);
    // A reset is part of what is asked, once each, and is taken back as it was asked.
    assert.deepEqual(resetAsked(stood, "owner.rework", true).reset, ["owner.rework"]);
    assert.deepEqual(resetAsked(resetAsked(stood, "owner.rework", true), "owner.rework", true).reset, ["owner.rework"]);
    assert.deepEqual(resetAsked({...stood, reset: ["owner.rework", "lead.pass"]}, "owner.rework", false).reset, ["lead.pass"]);
    assert.deepEqual(continueAsked(resetAsked(putAt(stood, current, "owner", "owner.rework"), "owner.rework", true)),
        {fresh: false, entries: ["owner.rework", "docs"], map: null, reset: ["owner.rework"]});
}
console.log("PASS moving the token of a preview");

// The answer to continuing opens the new run only while the preview it was sent from is open; else the person is told.
assert.equal(continuedTo({key: 3}, 3), "open");
assert.equal(continuedTo({key: 4}, 3), "tell");
assert.equal(continuedTo(null, 3), "tell");
console.log("PASS the preview of continuing a run on its graph");
