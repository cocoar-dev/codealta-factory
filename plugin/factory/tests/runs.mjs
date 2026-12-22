import assert from "node:assert/strict";
import {actionOf, asksOnCard, basisOf, drawn, partsOf, withInputs, versionsApart, cancelNote, cancelOf, cleanupText, continueAsked, continueRequest, continuedTo, countsOf, effectsAgreed, exitsOf, gatesAgreed, freshChoice, previewAsked, previewChange, previewCurrent, previewIdle, previewRead, previewRun, givenTo, resetEach, resetSaid, runStanding,
    heldOf, manipulation, needsYou, filters, groupOf, placeOf, placesNamed, placesEditable, putAt, stands, addAt, takeAway, dropCounts, pointsOf, placeChoices, countersOf, resetsOffered, resetsShown, resetAnswered, resetAsked, mapRows, mappedTo, decisionActor, decisionOf, escalationOf, manualSummary, flowOf, groupRuns, happenings, headline, inputError, inputsOf, lastRepos, outcomeOf, repoError, reposOf, runState, sentBack, sourceOf, subflowAction, subflowsShown, usageOf, waitedOf,
    worktreesOf} from "../ui/runs.js";
import {announcement, flowsOf, massesOf, newTokens, pointBefore, pointMeant, standsAt, tokenKey, tokenLine, tokenPlaces, tokenText} from "../ui/tokens.js";
import {edgeKey, invocationNode, recordedEdge, viewOf} from "../ui/graph.js";

// What a decision stands on: the latest round of what the workflow shows and reads, never an older result in its place.
{
    const definition = {blocks: [{id: "gates"}, {id: "notes"}, {id: "audit"}, {id: "approval", type: "wait", reads: ["gates", "notes", "audit"], shows: ["notes.tour", "audit"]}],
        connections: [{from: "audit", port: "pass", to: "approval"}]};
    const row = (block, round, status = "done") => ({block, round, status});
    const run = {inputs: {version: "0.5.0"}, blocks: [row("notes", 0), row("audit", 0), row("notes", 1), row("audit", 1, "failed")]};
    const basis = basisOf(run, definition, "approval");
    assert.deepEqual(basis.shown, [{name: "notes.tour", block: "notes", field: "tour", row: run.blocks[2]}, {name: "audit", block: "audit", field: null, row: run.blocks[3]}]);
    assert.deepEqual(basis.results, [{block: "gates", row: null}, {block: "notes", row: run.blocks[2]}, {block: "audit", row: run.blocks[3]}]);
    // Without shows: the last result of each block that leads there, as before.
    const plain = {...definition, blocks: definition.blocks.map(({shows, ...b}) => b)};
    assert.deepEqual(basisOf(run, plain, "approval"), {shown: [], results: [{block: "audit", row: run.blocks[1]}]});
    assert.equal(withInputs("v{input.version}, {input.other}, {notes.tour}", run), "v0.5.0, {input.other}, {notes.tour}");
    const text = "# Tour\n\n![A](https://x/a.webp)\n\nWords with ![B](b.png) in them.\n```md\n![code](c.png)\n```\n![D](d.png)";
    const parts = partsOf(text);
    assert.deepEqual(parts.map(p => p.address ?? null), [null, "https://x/a.webp", null, "d.png"]);
    assert.deepEqual(drawn(parts, {}), [{text}]);
    assert.deepEqual(drawn(parts, {"https://x/a.webp": "data:1"}), [{text: "# Tour\n"}, {alt: "A", src: "data:1"},
        {text: "\nWords with ![B](b.png) in them.\n```md\n![code](c.png)\n```\n![D](d.png)"}]);
}

const projected = usageOf([
    {usage: {costs: {USD: 0.35, EUR: 0.12}, cost: null}},
    {usage: {cost: 1, costUnit: null}},
    {usage: {cost: 0.5, costUnit: "usd", costs: {USD: 0.5}}}
]);
assert.deepEqual(projected.costs, {USD: 1.85, EUR: 0.12});
assert.equal(projected.cost, null);
assert.equal(usageOf([{usage: {cost: 0.5, costUnit: null}}]).costUnit, "USD");

const caller = {block: "flow", round: 1, status: "running", cause: {block: "prepare", round: 0, port: "pass"}, invocation: {seconds: 24}};
const graphRun = {status: "running", blocks: [caller], invocations: [
    {block: "flow", round: 0, attempt: 9, id: "superseded-round", needsInput: false},
    {block: "flow", round: 1, attempt: 0, id: "previous", needsInput: false},
    {block: "flow", round: 1, attempt: 1, id: "current", needsInput: true, inputStatus: "waiting"}
]};
assert.deepEqual(invocationNode(graphRun, "flow", caller),
    {invocation: "current", reached: true, status: "waiting", round: 1, port: undefined, seconds: 24});
assert.equal(runState(graphRun), "waiting");
assert.deepEqual(actionOf(graphRun), {kind: "invocation", invocation: "current"});
// The subflows under a run: which runs show them, and where the action stands: at the innermost that needs a person.
{
    const outer = {path: ["a"], status: "waiting"}, inner = {path: ["a", "b"], status: "waiting"}, beside = {path: ["c"], status: "done"};
    const run = {...graphRun, subflows: [outer, inner, beside]};
    assert.deepEqual(run.subflows.map(s => subflowAction(run, s)), [null, "decide", null]);
    assert.equal(subflowAction({...run, subflows: [outer, beside]}, outer), "decide");
    assert.equal(subflowAction({...run, subflows: [{...outer, status: "asking"}]}, {...outer, status: "asking"}), "answer");
    const ended = {status: "cancelled", blocks: [], subflows: [{path: ["a"], status: "failed"}]};
    assert.equal(subflowAction(ended, ended.subflows[0]), null);
    const finished = {status: "finished", blocks: [], subflows: [beside]};
    assert.deepEqual(["all", "active", "none"].map(choice => [run, finished, ended, {status: "running", blocks: []}].map(r => !!subflowsShown(r, choice))),
        [[true, true, true, false], [true, false, false, false], [false, false, false, false]]);
}
assert.deepEqual(recordedEdge(graphRun, {from: "prepare", port: "pass", to: "flow"}, {flow: caller}, false),
    {taken: true, active: true});
assert.deepEqual(recordedEdge(graphRun, {from: "parallel", port: "pass", to: "flow"}, {flow: caller}, false),
    {taken: false, active: false});
const returned = {...caller, status: "done", port: "passed"};
const next = {block: "next", round: 0, status: "done", cause: {block: "flow", port: "passed", round: 1}};
assert.equal(invocationNode(graphRun, "flow", returned).port, "passed");
assert.deepEqual(recordedEdge({...graphRun, blocks: [returned, next]}, {from: "flow", port: "passed", to: "next"}, {flow: returned, next}, false),
    {taken: true, active: false});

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

// Only a manual decision starts a summary. An automatic one needs no person until it escalates this round.
{
    const manual = {...release.blocks[0], summarize: true};
    const agent = {...manual, decisionMode: "agent"};
    const definition = {blocks: [agent], connections: []};
    assert.equal(manualSummary(manual), true);
    assert.equal(manualSummary({...manual, decisionMode: "manual"}), true);
    assert.equal(manualSummary(agent), false);
    assert.equal(manualSummary({...manual, decisionMode: "skip"}), false);
    const step = block("approval", "running", {startedAt: "2026-12-09T08:01:00"});
    const auto = run("a", "running", [step]);
    const now = Date.parse("2026-12-09T08:05:00Z");
    assert.equal(runState(auto), "running");
    assert.notEqual(actionOf(auto, definition)?.kind, "decide");
    assert.equal(waitedOf(auto, definition, now), 0);
    const event = {at: "2026-12-09T08:03:00", kind: "escalate", block: "approval", round: 0, detail: "Missing evidence"};
    const handed = {...auto, blocks: [{...step, status: "waiting", reason: event.detail}], events: [event]};
    assert.equal(escalationOf(handed, step), event);
    assert.equal(escalationOf(handed, {...step, round: 1}), undefined);
    assert.equal(manualSummary(manual, event), false);
    assert.deepEqual(actionOf(handed, definition), {kind: "decide", block: "approval", ports: manual.ports});
    assert.equal(waitedOf(handed, definition, now), 120000);
    const done = {...auto, blocks: [{...step, status: "done", endedAt: "2026-12-09T08:04:00"}]};
    const decide = {...event, kind: "decide", at: done.blocks[0].endedAt, detail: "reject", by: {kind: "canvas"}};
    const human = {...done, events: [event, decide]};
    assert.equal(waitedOf(human, definition, now), 60000);
    assert.deepEqual(happenings(human).slice(1), [event, decide]);
    for (const kind of ["delegated", "skip"]) {
        const automatic = {...done, events: [{...decide, by: {kind}}]};
        assert.equal(waitedOf(automatic, null, now), 0);
        assert.equal(decisionOf(automatic, step).by.kind, kind);
        assert.notEqual(decisionActor(kind), decisionActor("agent"));
    }
}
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

// A question on a card of the session takes its answer there, until it has one.
assert.equal(asksOnCard(block("triage", "asking", {dialog: [{question: "Which?", answer: "This."}, {question: "And?", card: true}]})), true);
assert.equal(asksOnCard(block("triage", "asking", {dialog: [{question: "Which?", card: true, answer: "This."}, {question: "And?"}]})), false);
assert.equal(asksOnCard(block("triage", "running", {dialog: [{question: "Which?", card: true}]})), false);
assert.equal(asksOnCard(block("triage", "asking")), false);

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
    // Only the mark of the service makes a cancel a restart: a person may give "restart" as the reason.
    const typed = {kind: "cancel", detail: "restart"}, replaced = {kind: "cancel", restart: true};
    assert.equal(cancelNote({...old, events: [typed]}), "restart");
    assert.deepEqual(cancelOf(typed), {restart: false, note: "restart"});
    assert.equal(cancelNote({...old, events: [replaced]}), null);
    assert.deepEqual(cancelOf(replaced), {restart: true, note: null});
    assert.deepEqual(cancelOf(happenings(old)[1]), {restart: false, note: null});
}
console.log("PASS the runs of a project");

// A run that waits in line, in a project with one run at a time, counts as on its way and can be cancelled.
{
    const queued = run("q", "queued", []);
    assert.equal(runState(queued), "queued");
    assert.deepEqual(actionOf(queued, null), {kind: "cancel"});
    assert.equal(countsOf([queued], "", []).running, 1);
}

// A paused run: pausing while a block works or asks, paused once none does, with the rounds it holds. What needs a
// person beside it comes first; a paused run stands, needs a person, and is let run from its row.
{
    const requested = {state: "requested", by: {kind: "canvas"}, at: "2026-12-17T08:00:00Z", note: null, waitsFor: ["implement"]};
    const holding = {...requested, state: "paused", waitsFor: []};
    const pausing = run("p", "running", [block("triage", "done"), block("implement", "running")], {pause: requested});
    const paused = run("pp", "running", [block("implement", "done"), block("review", "paused", {cause: {block: "implement", port: "next", round: 0}})], {pause: holding});
    assert.deepEqual([runState(pausing), runState(paused)], ["pausing", "paused"]);
    assert.equal(runState({...pausing, blocks: [...pausing.blocks, block("docs", "asking")]}), "asking");
    assert.equal(runState({...paused, blocks: [...paused.blocks, block("approval", "waiting")]}), "waiting");
    assert.equal(runState({...paused, status: "blocked"}), "failed");
    // A pause of a run that ended is none: the service gives none, and the run is shown as it ended.
    assert.equal(runState({...paused, status: "cancelled", pause: null}), "cancelled");
    assert.deepEqual([stands(pausing), stands(paused)], [false, true]);
    assert.deepEqual(heldOf(paused).map(b => b.block), ["review"]);
    assert.deepEqual([needsYou(pausing), needsYou(paused)], [false, true]);
    assert.deepEqual([filters.running(pausing), filters.running(paused)], [true, false]);
    assert.deepEqual([countsOf([pausing, paused], "", workflows).needs, countsOf([pausing, paused], "", workflows).running], [1, 1]);
    assert.equal(groupOf(paused, "status", workflows).key, "needs");
    assert.equal(groupOf(pausing, "status", workflows).key, "running");
    assert.deepEqual(actionOf(paused, null), {kind: "unpause"});
    assert.deepEqual(actionOf(pausing, null), {kind: "cancel"});
    // A held round has not begun, and one held until its run ended never did: neither waited for a person, though a
    // wait block it is.
    const hold = {blocks: [{id: "hold", type: "wait"}]};
    const holdHeld = run("h", "running", [block("hold", "paused", {startedAt: "2026-12-09T08:00:00"})], {pause: holding});
    assert.equal(waitedOf(holdHeld, hold, Date.parse("2026-12-09T08:05:00Z")), 0);
    const neverBegan = run("n", "cancelled", [block("hold", "cancelled", {neverBegan: true, startedAt: "2026-12-09T08:00:00", endedAt: "2026-12-09T08:05:00"})],
        {endedAt: "2026-12-09T08:05:00"});
    assert.equal(waitedOf(neverBegan, hold, 0), 0);
    // The pause and its lifting are events of the run, the pause with its note.
    const events = happenings({...paused, events: [{at: "2026-12-09T08:03:00", kind: "pause", by: {kind: "canvas"}, detail: "Change the review."},
        {at: "2026-12-09T08:04:00", kind: "resume", by: {kind: "alta"}, detail: null}]});
    assert.deepEqual(events.map(e => [e.kind, e.detail ?? null]), [["start", null], ["pause", "Change the review."], ["resume", null]]);
}
console.log("PASS a paused run in the list of runs");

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


// The tokens of a run on a board: the block shown each is at, and the connection shown it came by.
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
assert.equal(tokenText(token("b", "lead", "next", "working"), forked, true), "A new run would go on at b: it would work");
assert.equal(tokenText(token("j", null, null, "waiting", 1), forked, true), "A new run would go on at Approval: it would wait for you · Round 2");
assert.equal(tokenText(token("j", "a", "pass", "held"), forked, true), "Came from Security: would wait at Approval for the other branches");

const before = [token("b", "lead", "next", "waiting"), token("j", "a", "pass", "held")];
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

// A point sits back from the end of its line, round its corners.
const bent = [[0, 0], [100, 0], [100, 50]];
assert.deepEqual(pointBefore(bent, 24), [100, 26]);
assert.deepEqual(pointBefore(bent, 80), [70, 0]);
assert.deepEqual(pointBefore([[0, 0], [10, 0]], 24), [0, 0]);
// The masses of a board, as the table of the plan has them: [kind, block, connections, colour, count]. In a preview the
// points of the connections are those the canvas gives (pointsOf), by the connections of the workflow each stands for.
const pointsFor = (definition, prefix, blocks) => {
    const {definition: drawn, merged} = viewOf(definition);
    const full = id => id === "start" || id === "end" ? id : prefix + id;
    return pointsOf(drawn.connections.map(c => ({key: edgeKey(c), parts: (merged[edgeKey(c)] ?? [edgeKey(c)]).map(key => {
        const [from, port, to] = key.split("|");
        return {from: full(from), port, to: full(to)};
    })})), blocks);
};
const readAt = (tokens, options = {}, definition = forked, prefix = "") => {
    const {definition: drawn, merged} = viewOf(definition);
    const blocks = options.blocks ?? forked.blocks;
    return massesOf(tokens, drawn, merged, prefix, {definition: forked, blocks, points: options.preview ? pointsFor(definition, prefix, blocks) : {}, ...options});
};
const massesAt = (...args) => readAt(...args).masses;
const shapes = (...args) => massesAt(...args).map(m => [m.kind, m.node, m.edges, m.tone, m.count]);
// In a run a token that works, waits for a person or stands still is round its block; one held for other branches lies
// at the end of the connection it came by; one that no connection shown led to is round its block as any other. Masses
// round a block come after the others.
assert.deepEqual(shapes([token("b", "lead", "next", "working"), token("a", "lead", "next", "waiting"), token("lead", null, null, "stopped"), token("j", "a", "pass", "held")]),
    [["before", "j", ["a|pass|j"], "held", 1], ["round", "b", [], "working", 1], ["round", "a", [], "waiting", 1], ["round", "lead", [], "stopped", 1]]);
assert.deepEqual(shapes([token("j", null, null, "held")]), [["round", "j", [], "held", 1]]);
// The place of a held token is the end of its connection: two held on two connections into one block are two masses,
// two on the same connection one with their count. A round of the block that waits beside one held before it is a mass
// of its own: both are drawn, each with its count, the round last.
assert.deepEqual(shapes([token("j", "a", "pass", "held"), token("j", "b", "pass", "held")]), [["before", "j", ["a|pass|j"], "held", 1], ["before", "j", ["b|pass|j"], "held", 1]]);
assert.deepEqual(shapes([token("j", "a", "pass", "held"), token("j", "a", "pass", "held", 1)]), [["before", "j", ["a|pass|j"], "held", 2]]);
assert.deepEqual(shapes([token("j", "b", "pass", "waiting", 1), token("j", "a", "pass", "held"), token("j", "a", "pass", "held", 2)]),
    [["before", "j", ["a|pass|j"], "held", 2], ["round", "j", [], "waiting", 1]]);
// The keys of two masses at one block differ, as React needs them to.
assert.equal(new Set(massesAt([token("j", "a", "pass", "held"), token("j", "b", "pass", "held")]).map(m => m.key)).size, 2);
// Several round one block take the colour of the most urgent: stopped, then waiting, then working, then held; the texts name all.
const several = massesAt([token("gates.fix", "gates.look", "fail", "working"), token("gates.look", "j", "pass", "waiting"), token("gates.look", "gates.fix", "next", "stopped", 1)]);
assert.deepEqual(several.map(m => [m.kind, m.node, m.tone, m.count]), [["round", "gates", "stopped", 3]]);
assert.deepEqual(several[0].texts, ["gates.fix works", "gates.look waits for your decision", "The run stands still at gates.look · Round 2"]);
// A subflow shown as one block is one block: two working inside it are one mass round it.
assert.deepEqual(shapes([token("gates.fix", "gates.look", "fail", "working"), token("gates.look", "j", "pass", "working")]), [["round", "gates", [], "working", 2]]);
// The board of the opened subflow has its own blocks; a token outside is not on it.
assert.deepEqual(shapes([token("gates.look", "gates.fix", "next", "held"), token("gates.fix", "gates.look", "fail", "working"), token("j", "a", "pass", "held")], {}, sub, "gates."),
    [["before", "look", ["fix|next|look"], "held", 1], ["round", "fix", [], "working", 1]]);

// In a preview nothing is round a block. A token before one lies at the end of all the connections the service names for
// its place, counted once, and holds its entry alone when none is shown; one behind a block lies at its port and on every
// connection of that port, once for the place, wherever it crosses to.
const put = (at, from, port, state, place, round = 0) => ({...token(at, from, port, state, round), place});
assert.deepEqual(shapes([put("j", "a", "pass", "waiting", "j"), put("j", "b", "pass", "waiting", "j"), put("lead", null, null, "waiting", "lead"),
    put("a", "lead", "next", "working", "lead.next"), put("b", "lead", "next", "working", "lead.next")], {preview: true}),
    [["behind", "lead", ["lead|next|a", "lead|next|b"], "working", 1], ["before", "j", ["a|pass|j", "b|pass|j"], "waiting", 1], ["before", "lead", [], "waiting", 1]]);
// Behind a block of the opened subflow whose connection leads outside, on that board.
assert.deepEqual(shapes([put("end", "gates.look", "pass", "working", "gates.look.pass")], {preview: true}, sub, "gates."), [["behind", "look", ["look|pass|pass"], "working", 1]]);
// Behind a block inside a subflow shown as one block: at the subflow, on the connection drawn for the one it leaves by.
assert.deepEqual(shapes([put("end", "gates.look", "pass", "working", "gates.look.pass")], {preview: true}), [["behind", "gates", ["gates|pass|end"], "working", 1]]);
// The block a token put behind another arrives at tells of it, with no mass of its own: also on a board that has not the
// block it was put behind, as the opened subflow entered from outside, where nothing is drawn of it.
assert.deepEqual(readAt([put("a", "lead", "next", "working", "lead.next"), put("b", "lead", "next", "working", "lead.next")], {preview: true}).arrivals,
    [{node: "a", text: "The token put behind lead, at next, arrives here."}, {node: "b", text: "The token put behind lead, at next, arrives here."}]);
assert.deepEqual(readAt([put("gates.look", "j", "pass", "waiting", "j.pass")], {preview: true}, sub, "gates."),
    {masses: [], arrivals: [{node: "look", text: "The token put behind Approval, at pass, arrives here."}], held: null});

// A port of a block inside a subflow: look leaves by fail to fix inside it, and fix by fail to after outside; the subflow
// shown as one block has a port fail, which stands for fix only, and a port out, which both leave by to after.
const boxed = {blocks: [{id: "lead", type: "wait"}, {id: "gates.look", type: "wait"}, {id: "gates.fix", type: "agent"}, {id: "after", type: "agent"}, {id: "gates", type: "flow"}],
    connections: [{from: "start", port: "next", to: "lead"}, {from: "lead", port: "next", to: "gates.look"}, {from: "gates.look", port: "fail", to: "gates.fix"},
        {from: "gates.fix", port: "next", to: "gates.look"}, {from: "gates.fix", port: "fail", to: "after"}, {from: "gates.look", port: "out", to: "after"},
        {from: "gates.fix", port: "out", to: "after"}, {from: "gates.look", port: "pass", to: "end"}, {from: "after", port: "next", to: "end"}],
    subflows: [{id: "gates", blocks: ["gates.look", "gates.fix"], definition: {blocks: [{id: "look", type: "wait"}, {id: "fix", type: "agent"},
        {id: "fail", type: "exit"}, {id: "out", type: "exit"}, {id: "pass", type: "exit"}],
        connections: [{from: "start", port: "next", to: "look"}, {from: "look", port: "fail", to: "fix"}, {from: "fix", port: "next", to: "look"},
            {from: "fix", port: "fail", to: "fail"}, {from: "look", port: "out", to: "out"}, {from: "fix", port: "out", to: "out"}, {from: "look", port: "pass", to: "pass"}]}}]};
const inBox = {preview: true, blocks: boxed.blocks};
const behindLook = put("gates.fix", "gates.look", "fail", "working", "gates.look.fail");
// Collapsed, the board has no port for look.fail, and not the outward fail of fix beside it: the token lies where the
// service says it is, at the entry of the subflow. Opened, it lies at the port of look, and fix tells of it.
assert.deepEqual(shapes([behindLook], inBox, boxed), [["before", "gates", [], "working", 1]]);
assert.deepEqual(readAt([behindLook], inBox, boxed).arrivals, []);
const opened = readAt([behindLook], inBox, boxed.subflows[0].definition, "gates.");
assert.deepEqual(opened.masses.map(m => [m.kind, m.node, m.edges]), [["behind", "look", ["look|fail|fix"]]]);
assert.deepEqual(opened.arrivals, [{node: "fix", text: "The token put behind gates.look, at fail, arrives here."}]);
// The outward fail of fix has its port on the collapsed board.
assert.deepEqual(shapes([put("after", "gates.fix", "fail", "working", "gates.fix.fail")], inBox, boxed), [["behind", "gates", ["gates|fail|after"], "working", 1]]);
// Two places drawn at one spot, before after on the connection out of the subflow that stands for both, are one mass: it
// counts both, is red when one is refused, is grabbed by neither on this board and says how to move one.
const both = massesAt([put("after", "gates.look", "out", "working", "gates.look.out"), put("after", "gates.fix", "out", "waiting", "gates.fix.out")],
    {...inBox, refused: ["gates.fix.out"], moving: true}, boxed);
assert.deepEqual(both.map(m => [m.kind, m.node, m.edges, m.tone, m.faulty, m.count, m.place]), [["before", "after", ["gates|out|after"], "stopped", true, 2, null]]);
assert.equal(both[0].texts.at(-1), "Several tokens lie here: open the subflow to move one of them.");
// Two tokens put at the entry of the subflow, by two places inside it that the board has no port for, are one mass too.
assert.deepEqual(shapes([behindLook, put("gates.look", "gates.fix", "next", "waiting", "gates.fix.next")], inBox, boxed), [["before", "gates", [], "waiting", 2]]);

// A place the service refuses shows its mass red. While tokens are moved a mass of a place is grabbed by it, and says how;
// one the service put of its own is not, and lies apart where it lies on other connections.
const refused = massesAt([put("j", "a", "pass", "held", "j"), put("j", "b", "pass", "held", null)], {preview: true, refused: ["j"], moving: true, dragged: "j"});
assert.deepEqual(refused.map(m => [m.node, m.tone, m.faulty, m.place, m.dragged]), [["j", "stopped", true, "j", true], ["j", "held", false, null, false]]);
assert.equal(refused[0].texts[0], "Came from Security: would wait at Approval for the other branches · Drag it to a point to move it, or click it to take it away.");
assert.deepEqual(massesAt([put("j", "a", "pass", "held", "j")], {preview: true}).map(m => m.place), [null]);
assert.deepEqual(massesAt([put("a", "lead", "next", "working", "lead.next"), put("b", "lead", "next", "working", "lead.next")], {preview: true}).map(m => m.texts),
    [["The token lies behind lead, at next; the new run crosses to Security, b."]]);

// The point a pointer means while a token is dragged: the nearest within reach, on the screen, with the connection it lies
// on, and how near; none beyond.
const near = [{name: "j", edge: "a|pass|j", x: 100, y: 100}, {name: "lead.next", edge: "lead|next|a", x: 130, y: 100}];
assert.deepEqual(pointMeant(near, [104, 103], 40), {name: "j", edge: "a|pass|j", near: 1 - 5 / 40});
assert.deepEqual(pointMeant(near, [120, 100], 40), {name: "lead.next", edge: "lead|next|a", near: 0.75});
assert.deepEqual(pointMeant(near, [100, 100], 40), {name: "j", edge: "a|pass|j", near: 1});
assert.deepEqual(pointMeant(near, [100, 140], 40), {name: "j", edge: "a|pass|j", near: 0});
assert.equal(pointMeant(near, [100, 141], 40), null);
assert.equal(pointMeant([], [0, 0], 40), null);
// Two points of one place, before j at the ends of two connections: the one nearer the pointer, by its connection.
const ends = [{name: "j", edge: "a|pass|j", x: 100, y: 100}, {name: "j", edge: "b|pass|j", x: 100, y: 140}];
assert.equal(pointMeant(ends, [100, 130], 40).edge, "b|pass|j");
assert.equal(pointMeant(ends, [100, 108], 40).edge, "a|pass|j");
// Two points at the same distance: the first of them. The point right under the pointer is meant before a nearer one,
// also when its centre is cut off and not among the points seen; not while the pointer is over what covers the board
// (covers), and a point whose centre lies under that is not seen.
assert.deepEqual(pointMeant([{name: "a", x: 0, y: 0}, {name: "b", x: 20, y: 0}], [10, 0], 40), {name: "a", edge: null, near: 0.75});
assert.deepEqual(pointMeant(near, [129, 100], 40, {under: {name: "j", edge: "a|pass|j"}}), {name: "j", edge: "a|pass|j", near: 1});
assert.deepEqual(pointMeant([], [129, 100], 40, {under: {name: "j", edge: "b|pass|j"}}), {name: "j", edge: "b|pass|j", near: 1});
const hint = {left: 110, top: 90, right: 200, bottom: 120};
assert.deepEqual(pointMeant(near, [129, 100], 40, {under: {name: "lead.next", edge: "lead|next|a"}, covers: [hint]}), {name: "j", edge: "a|pass|j", near: 1 - 29 / 40});
assert.equal(pointMeant(near, [129, 100], 40, {covers: [hint, {left: 90, top: 90, right: 105, bottom: 105}]}), null);
// A token held: its colour, and the mass the point meant reaches out for it with, where the pointer puts it. Before a
// block at the end of the connection of the point meant, alone, or of the first ending at that place where none is named;
// behind one at its port and on every connection of that port; red where the service refuses the place, and nothing where
// the board has no point of it.
const holding = (to, refused = [], edge = null) => readAt([put("j", "a", "pass", "waiting", "j")], {preview: true, moving: true, dragged: "j", refused, holding: {from: "j", to, edge}}).held;
const reached = held => held.reach && [held.tone, held.reach.kind, held.reach.node, held.reach.edges, held.reach.tone];
assert.deepEqual(reached(holding("j", [], "b|pass|j")), ["waiting", "before", "j", ["b|pass|j"], "waiting"]);
assert.deepEqual(reached(holding("j", [], "a|pass|j")), ["waiting", "before", "j", ["a|pass|j"], "waiting"]);
assert.deepEqual(reached(holding("j")), ["waiting", "before", "j", ["a|pass|j"], "waiting"]);
assert.deepEqual(reached(holding("lead.next", [], "lead|next|b")), ["waiting", "behind", "lead", ["lead|next|a", "lead|next|b"], "waiting"]);
assert.deepEqual(reached(holding("lead.next", ["lead.next"])), ["waiting", "behind", "lead", ["lead|next|a", "lead|next|b"], "stopped"]);
assert.deepEqual(reached(holding("j", ["j"], "b|pass|j")), ["stopped", "before", "j", ["b|pass|j"], "stopped"]);
assert.deepEqual(holding(null), {tone: "waiting", reach: null});
assert.deepEqual(holding("nowhere.else"), {tone: "waiting", reach: null});
assert.equal(readAt([put("j", "a", "pass", "waiting", "j")], {preview: true}).held, null);
// On the board of an opened subflow (a prefix): before a block of it, and behind one, by the points of its connections.
const heldIn = (to, definition, prefix) => readAt([put("gates.look", "j", "pass", "waiting", "gates.look")], {preview: true, moving: true, holding: {from: "gates.look", to}}, definition, prefix).held.reach;
assert.deepEqual([heldIn("gates.fix", sub, "gates.")].map(r => [r.kind, r.node, r.edges]), [["before", "fix", ["look|fail|fix"]]]);
assert.deepEqual([heldIn("gates.look.fail", sub, "gates.")].map(r => [r.kind, r.node, r.edges]), [["behind", "look", ["look|fail|fix"]]]);
// With the subflow shown as one block: before it, on the connection into it; a place inside it has no point there.
assert.deepEqual([heldIn("gates.look", forked, "")].map(r => [r.kind, r.node, r.edges]), [["before", "gates", ["j|pass|gates"]]]);
assert.equal(heldIn("gates.fix", forked, ""), null);
// Holding leaves the masses of the tokens as they are, but for the one taken, faint: the layer has nothing to flow.
const lying = [put("j", "a", "pass", "waiting", "j"), put("a", "lead", "next", "working", "lead.next")];
const resting = massesAt(lying, {preview: true, moving: true}), holdingNow = massesAt(lying, {preview: true, moving: true, dragged: "j", holding: {from: "j", to: "lead.next"}});
assert.deepEqual(holdingNow.map(m => [m.key, m.count, m.tone]), resting.map(m => [m.key, m.count, m.tone]));
assert.deepEqual(flowsOf(resting, holdingNow), {flows: [], fades: []});
// A place taken that no token stands for, as one the service refuses and draws no token at: red.
assert.equal(readAt([], {preview: true, moving: true, refused: ["lead"], holding: {from: "lead", to: null}}).held.tone, "stopped");

// The tokens new since the board showed the run last: none when it shows it first.
assert.deepEqual([...newTokens(null, ["a#0|lead.next"])], []);
assert.deepEqual([...newTokens(["a#0|lead.next"], ["a#0|lead.next", "j#0|a.pass"])], ["j#0|a.pass"]);
// Each mass knows its tokens, the connection each came by and the block it leaves.
assert.deepEqual(massesAt([token("j", "a", "pass", "held"), token("b", "lead", "next", "working")]).map(m => m.came),
    [[{key: "j#0|a.pass", state: "held", edge: "a|pass|j", from: "a"}], [{key: "b#0|lead.next", state: "working", edge: "lead|next|b", from: "lead"}]]);
// What flows from the masses a board showed to those it shows now: [mass, connection, from, block left, grows], and the
// masses that fade. Nothing when the board shows the run first.
const flowing = (before, now, ...args) => {
    const {flows, fades} = flowsOf(before && massesAt(before, ...args), massesAt(now, ...args));
    return [flows.map(f => [f.mass, f.edge, f.from, f.left, f.grows]), fades];
};
const leadWaits = [token("lead", "start", "next", "waiting")];
assert.deepEqual(flowing(null, leadWaits), [[], []]);
// A token on a connection shown from the start to its block: the mass comes along it, and its frame grows.
assert.deepEqual(flowing([], leadWaits), [[["round:lead:", "start|next|lead", "line", null, true]], []]);
// A port with two connections: the mass leaves the frame of lead and parts, one flow along each.
const parted = [token("a", "lead", "next", "working"), token("b", "lead", "next", "working")];
assert.deepEqual(flowing(leadWaits, parted), [[["round:a:", "lead|next|a", "line", "lead", true], ["round:b:", "lead|next|b", "line", "lead", true]], []]);
// A token held before a join crosses its connection and comes to rest at its end; b still works and does not flow.
const heldAtJ = [token("j", "a", "pass", "held"), token("b", "lead", "next", "working")];
assert.deepEqual(flowing(parted, heldAtJ), [[["before:j:a|pass|j", "a|pass|j", "line", "a", true]], []]);
// The join begins: the held mass grows round its block from where it held, and the token that completes it comes along
// its own connection out of the frame of b.
const joined = [token("j", "b", "pass", "waiting")];
assert.deepEqual(flowing(heldAtJ, joined), [[["round:j:", "a|pass|j", "held", null, true], ["round:j:", "b|pass|j", "line", "b", true]], []]);
// The same, when the token that begins the join came by the connection that was held: it grows from there, and b fades.
assert.deepEqual(flowing(heldAtJ, [token("j", "a", "pass", "waiting")]), [[["round:j:", "a|pass|j", "held", null, true]], ["round:b:"]]);
// A way back, on the board of the opened subflow: from fix back to look, a round later.
assert.deepEqual(flowing([token("gates.fix", "gates.look", "fail", "working")], [token("gates.look", "gates.fix", "next", "waiting", 1)], {}, sub, "gates."),
    [[["round:look:", "fix|next|look", "line", "fix", true]], []]);
// A mass that stays takes in what is new in it: a second token held on the same connection comes along it; one that moves
// inside a subflow shown as one block flows nowhere, and a change of colour alone flows nowhere.
assert.deepEqual(flowing([token("j", "a", "pass", "held")], [token("j", "a", "pass", "held"), token("j", "a", "pass", "held", 1)]),
    [[["before:j:a|pass|j", "a|pass|j", "line", null, false]], []]);
assert.deepEqual(flowing([token("gates.look", "j", "pass", "working")], [token("gates.fix", "gates.look", "fail", "working")]), [[], []]);
assert.deepEqual(flowing([token("b", "lead", "next", "working")], [token("b", "lead", "next", "stopped")]), [[], []]);
// A block that keeps a mass round it is not left: a token that goes on from it while another works there leaves its frame whole.
assert.deepEqual(flowing([token("a", "lead", "next", "working")], [token("a", "lead", "next", "working", 1), token("j", "a", "pass", "held")]),
    [[["before:j:a|pass|j", "a|pass|j", "line", null, true], ["round:a:", "lead|next|a", "line", null, false]], []]);
// No connection shown led the token to its block: its frame grows from the entry.
assert.deepEqual(flowing([], [token("j", null, null, "waiting")]), [[["round:j:", null, "entry", null, true]], []]);
// The run ends, or its token goes on into another board: the mass fades, and nothing flows into the end.
assert.deepEqual(flowing(leadWaits, []), [[], ["round:lead:"]]);
// Cancelled, as the service gives it: every token stands still where it was, and one held before the join is stopped round
// it under the same name. Nothing flows, nothing fades: the masses appear as they are, and none says the run went on.
assert.deepEqual(flowing(heldAtJ, [token("j", "a", "pass", "stopped"), token("b", "lead", "next", "stopped")]), [[], []]);
// A block fails while a token is held before the join it leads to: its mass turns red where it is, the held one stays.
assert.deepEqual(flowing(heldAtJ, [token("j", "a", "pass", "held"), token("b", "lead", "next", "stopped")]), [[], []]);
// A token that arrives at a block that stands still at once comes along its line no more than one held there does.
assert.deepEqual(flowing(parted, [token("j", "a", "pass", "stopped"), token("b", "lead", "next", "working")])[0], []);
assert.deepEqual(flowing([token("gates.fix", "gates.look", "fail", "working")], [token("j", "a", "pass", "held")], {}, sub, "gates."), [[], ["round:fix:"]]);

// A token a pause holds lies behind the block it left, at the port it left by and on the connection it came by, grey as a
// token held for other branches and told apart from it as paused; round its block where that connection is not shown, as
// out of a block inside a collapsed subflow.
assert.deepEqual(shapes([token("j", "a", "pass", "paused"), token("b", "lead", "next", "working")]),
    [["behind", "a", ["a|pass|j"], "paused", 1], ["round", "b", [], "working", 1]]);
assert.deepEqual(shapes([token("gates.look", "j", "pass", "paused")]), [["behind", "j", ["j|pass|gates"], "paused", 1]]);
assert.deepEqual(shapes([token("gates.look", "gates.fix", "next", "paused", 1)]), [["round", "gates", [], "paused", 1]]);
assert.deepEqual(shapes([token("gates.look", "gates.fix", "next", "paused", 1)], {}, sub, "gates."), [["behind", "fix", ["fix|next|look"], "paused", 1]]);
assert.deepEqual(shapes([token("lead", null, null, "paused")]), [["round", "lead", [], "paused", 1]]);
// Two branches a pause holds out of one port are a mass on each connection.
assert.deepEqual(shapes([token("a", "lead", "next", "paused"), token("b", "lead", "next", "paused")]),
    [["behind", "lead", ["lead|next|a"], "paused", 1], ["behind", "lead", ["lead|next|b"], "paused", 1]]);
assert.deepEqual(massesAt([token("j", "a", "pass", "paused")])[0].came, [{key: "j#0|a.pass", state: "paused", edge: "a|pass|j", from: "a"}]);
// What it says, and a screen reader is told when the pause takes hold.
assert.equal(tokenText(token("j", "a", "pass", "paused"), forked), "Paused: left Security by pass; Approval begins when the run goes on");
assert.equal(tokenText(token("lead", null, null, "paused"), forked), "Paused: lead begins when the run goes on");
assert.equal(announcement([token("a", "lead", "next", "working")], [token("j", "a", "pass", "paused")], forked), "Paused: left Security by pass; Approval begins when the run goes on");
// The block it left is done: its frame draws together to the port, and the mass holds there (port). Let run, it goes on
// from there along its line (behind), and nothing fades; cancelled, it stands still round the block it never began, and
// the mass behind fades.
const aWorks = [token("a", "lead", "next", "working")], pausedAtA = [token("j", "a", "pass", "paused")];
assert.deepEqual(flowing(aWorks, pausedAtA), [[["behind:a:a|pass|j", "a|pass|j", "port", "a", true]], []]);
assert.deepEqual(flowing(pausedAtA, [token("j", "a", "pass", "waiting")]), [[["round:j:", "a|pass|j", "behind", "a", true]], []]);
assert.deepEqual(flowing(pausedAtA, [token("j", "a", "pass", "held"), token("b", "lead", "next", "working")])[0][0], ["before:j:a|pass|j", "a|pass|j", "behind", "a", true]);
assert.deepEqual(flowing(pausedAtA, [token("j", "a", "pass", "stopped")]), [[], ["behind:a:a|pass|j"]]);
// A board that follows the run shows where its tokens are: a token a pause holds on its way back from review to
// implement shows both, review, where its mass lies, and implement; each block once.
assert.deepEqual(standsAt([token("implement", "review", "rework", "paused", 1), token("docs", "lead", "next", "working"), token("implement", "lead", "next", "held")]),
    ["review", "implement", "docs"]);
assert.deepEqual(standsAt([token("lead", null, null, "paused")]), ["lead"]);
assert.deepEqual(standsAt(null), []);
// A mass a pause holds that stays flows nowhere.
assert.deepEqual(flowing(pausedAtA, pausedAtA), [[], []]);
console.log("PASS where the tokens of a run are drawn and what they say");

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
    // And whether it migrates, as it was asked.
    const migrating = {name: null, migrate: true, fresh: false, entries: null, map: null, reset: null};
    const read = previewRead(ask(state, 6, migrating), 6, {confirmation: "c3"});
    assert.deepEqual([continueRequest({id: "r1"}, read.shown, "", false, "en").migrate, continueRequest({id: "r1"}, read.shown, "", false, "en").confirmation], [true, "c3"]);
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
        tokens: [token("gate", "build", "pass", "working")], changes: {added: ["gates.lint"], changed: [{block: "gate", what: ["checks"]}], removed: ["work"]}, migrate: true};
    const board = previewRun(ran, shown);
    // Blocks are marked new or changed only when it migrates: without, the board shows the version of the run.
    assert.equal(board.changes, shown.changes);
    assert.equal(previewRun(ran, {...shown, migrate: false}).changes, null);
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

// A run stands while it is on its way and no block of it works or asks: a person can reach into it then.
assert.equal(stands(run("a", "running", [block("triage", "done"), block("approval", "waiting")])), true);
assert.equal(stands(run("a", "blocked", [block("lint", "failed")])), true);
assert.equal(stands(run("a", "running", [block("approval", "waiting"), block("docs", "running")])), false);
assert.equal(stands(run("a", "running", [block("triage", "asking")])), false);
assert.equal(stands(run("a", "finished", [block("merge", "done")])), false);
assert.equal(stands(run("a", "cancelled", [block("merge", "done")])), false);
assert.equal(stands(run("a", "queued", [])), false);

// What applying a manipulation does: nothing, in this run (only counters count anew), or a new run takes over.
{
    const nothing = {fresh: false, entries: [], map: [], reset: []};
    assert.equal(manipulation(nothing, "", false), "none");
    assert.equal(manipulation(nothing, "  ", false), "none");
    assert.equal(manipulation({...nothing, reset: ["review.rework"]}, "", false), "run");
    assert.equal(manipulation({...nothing, reset: ["review.rework", "check.fail"]}, "", false), "run");
    assert.equal(manipulation({...nothing, entries: ["approval"]}, "", false), "new");
    assert.equal(manipulation({...nothing, fresh: true}, "", false), "new");
    assert.equal(manipulation({...nothing, map: [{from: "review", to: "code-review"}]}, "", false), "new");
    assert.equal(manipulation(nothing, "Fix the tests", false), "new");
    // The workflow as it is now differs from the run's, or another is chosen: a new run takes over, without anything else.
    assert.equal(manipulation(nothing, "", true), "new");
    // Where a new run takes over, it counts anew what is asked.
    assert.equal(manipulation({...nothing, entries: ["review.rework"], reset: ["review.rework"]}, "", false), "new");
    assert.equal(manipulation({...nothing, reset: ["review.rework"]}, "", true), "new");
    assert.equal(manipulation({fresh: false, entries: [], map: []}, "", false), "none");
}

// A preview holds for the state of the run it was read in: once the run changes (a decision, a block that begins, a
// cancel), it is no longer the preview of what is asked, until it is read again.
{
    const waits = run("a", "running", [block("lead", "done"), block("approval", "waiting")]);
    const works = run("a", "running", [block("lead", "done"), block("approval", "done"), block("merge", "running")]);
    const cancelled = {...waits, status: "cancelled"};
    assert.notEqual(runStanding(waits), runStanding(works));
    assert.notEqual(runStanding(waits), runStanding(cancelled));
    assert.equal(runStanding(waits), runStanding(run("a", "running", [block("lead", "done"), block("approval", "waiting")])));
    assert.equal(runStanding(null), null);
    // A pause of a run that waits holds no round of it, and changes how it stands all the same: paused and let run.
    const paused = {...waits, pause: {state: "paused", by: {kind: "canvas"}, at: "2026-12-17T08:00:00Z", note: null, waitsFor: []}};
    assert.notEqual(runStanding(waits), runStanding(paused));
    assert.notEqual(runStanding(paused), runStanding({...paused, pause: {...paused.pause, state: "requested"}}));
    assert.equal(runStanding({...paused, pause: null}), runStanding(waits));
    // A run that ended changes nothing of its own when it is continued elsewhere, but for the run that continues it.
    const ended = run("a", "cancelled", [block("lead", "done")]);
    assert.notEqual(runStanding(ended), runStanding({...ended, continuedBy: "b"}));
    const asking = {name: "release", fresh: false, entries: null, map: null, reset: null};
    const read = previewRead(previewAsked(previewIdle, 1, asking, runStanding(waits)), 1, {confirmation: "c1"});
    assert.equal(previewCurrent(read, asking, runStanding(waits)).confirmation, "c1");
    assert.equal(previewCurrent(read, asking, runStanding(works)), null);
    assert.equal(previewCurrent(read, asking, runStanding(cancelled)), null);
}

// Apply resets the ports one after the other; the first that fails ends it, and what is left is said with what was done.
{
    const calls = [];
    const answers = {"review.rework": {retry: ["implement"]}, "check.fail": {retry: []}, "gates.fail": null};
    const reset = async port => { calls.push(port); return answers[port]; };
    const all = await resetEach(["review.rework", "check.fail"], reset);
    assert.deepEqual(all, {done: [{port: "review.rework", answer: {retry: ["implement"]}}, {port: "check.fail", answer: {retry: []}}], left: []});
    assert.deepEqual(calls, ["review.rework", "check.fail"]);
    calls.length = 0;
    const partly = await resetEach(["review.rework", "gates.fail", "check.fail"], reset);
    assert.deepEqual(partly.done.map(d => d.port), ["review.rework"]);
    assert.deepEqual(partly.left, ["gates.fail", "check.fail"]);
    assert.deepEqual(calls, ["review.rework", "gates.fail"]);
    const none = await resetEach(["gates.fail", "review.rework"], reset);
    assert.deepEqual(none, {done: [], left: ["gates.fail", "review.rework"]});
    assert.equal(resetSaid(all), "review.rework, check.fail count anew. Its limit had stopped implement: it goes on once retried.");
    assert.equal(resetSaid(partly), "review.rework count anew. The reset of gates.fail, check.fail is not confirmed: the run shows how they count. Its limit had stopped implement: it goes on once retried.");
    assert.equal(resetSaid({done: [{port: "check.fail", answer: {retry: []}}], left: []}), "check.fail count anew.");
}
console.log("PASS the preview of continuing a run on its graph");

{
    // The canvas tells when the service and the plugin are of different versions; not when the service could not say.
    assert.equal(versionsApart({serviceVersion: "0.3.0", pluginVersion: "0.4.0"}), true);
    assert.equal(versionsApart({serviceVersion: "0.4.0", pluginVersion: "0.4.0"}), false);
    assert.equal(versionsApart({serviceVersion: "0.0.0-dev", pluginVersion: "0.0.0-dev"}), false);
    assert.equal(versionsApart({serviceVersion: null, pluginVersion: "0.4.0"}), false);
    assert.equal(versionsApart(undefined), false);
}
console.log("PASS the versions of the service and the plugin");
