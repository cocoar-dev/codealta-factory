// What the Runs view makes of the runs of a project: the state each one is shown in, the counts of the tiles, the
// filters, the groups, and what a person can do from the row of a run. No rendering: the canvas draws what these say.
import {language, said, t} from "./i18n.js";
import {START, portsOf} from "./graph.js";

// The times of the service are in UTC and say so only by convention.
export const at = text => new Date(text.endsWith("Z") ? text : text + "Z").getTime();

export const kindOfSource = run => !run.source || run.source.kind === "text" ? "text" : run.source.kind;

// The state a run is shown in: a run stopped by a failed block failed, and one with a block that asks or waits asks or
// waits, also while another branch of it still works: what needs a person comes first.
export function invocationNeedingInput(run) {
    const active = run.invocations?.filter(i => i.needsInput) ?? [];
    return active.find(i => i.inputStatus !== "waiting") ?? active[0];
}

// waits, also while another branch of it still works: what needs a person comes first. Then its pause: pausing while
// a block still works (the service says requested), paused once none does; the person paused it, and the step it waits
// for is theirs, after the answer, decision or retry that may stand beside it.
export function runState(run) {
    const input = (run.status === "running" || run.status === "blocked") && invocationNeedingInput(run);
    if (input) return run.blocks.some(b => b.status === "asking") ? "asking" : input.inputStatus ?? "asking";
    if (run.status === "blocked" || run.status === "running" && run.blocks.some(b => b.status === "failed")) return "failed";
    if (run.status !== "running") return run.status;
    return run.blocks.some(b => b.status === "asking") ? "asking" : run.blocks.some(b => b.status === "waiting") ? "waiting"
        : run.pause?.state === "requested" ? "pausing" : run.pause?.state === "paused" ? "paused" : run.status;
}

// The rounds a pause holds: made, and not begun, until the run goes on.
export const heldOf = run => run.blocks.filter(b => b.status === "paused");

// How a finished run ended when that is not success, as its end blocks say: stopped or failed; else null.
export const outcomeOf = run => run.status === "finished" && ["stopped", "failed", "continued"].includes(run.outcome) ? run.outcome : null;

// How a checkpoint says what it holds: the files git knows of, so nothing git ignores, such as evidence beside the product.
export const checkpointStates = {complete: "files in git complete", incomplete: "files in git incomplete", failed: "failed", pending: "pending"};
// How many files of a checkpoint differ from the commit it stands on.
export const changedFiles = count => count === 1 ? t("1 file changed or new") : t("{count} files changed or new", {count});

// Whether a run can be continued in its worktree: it has a worktree that is its own.
// Whether it can right now (no block of it works) is what the preview says.
export const continuable = run => !!run.worktree && !run.continuedBy && run.status !== "queued";

// Whether a run stands: it is on its way, and no block of it works or asks. Only then can a person reach into it: the
// service refuses to continue a run while a block works or asks, whose session still lives.
export const stands = run => (run.status === "running" || run.status === "blocked") && !run.blocks.some(b => b.status === "running" || b.status === "asking");

// What applying a manipulation of a run on its way does: "none" while nothing is asked; "run" when it only asks counters
// to count anew, which the run itself does (runs.returns.reset); "new" when a new run has to take over: a token moved,
// added or taken away, from the start, a result given to another block, a task of its own, or migrating to the workflow
// as it is now (migrate, as the person chose it). Where a new run takes over, it also counts anew what is asked.
export const manipulation = (where, task, migrate) =>
    migrate || where.fresh || where.entries.length > 0 || where.map.length > 0 || !!task?.trim() ? "new"
    : (where.reset ?? []).length > 0 ? "run" : "none";

// Where continuing goes on, as the preview holds it: {fresh, entries, map, reset}, entries the places named to go on at
// (none: where the run stood), each a block (the token before it) or <block>.<port> (the token behind it, on every
// connection of that port); map the blocks of the run before whose id changed, each given to the block it is now
// ({from, to}); reset the ports, as <block>.<port>, whose connections are to count their ways back anew.
// What the preview is asked with, and continuing sends the same: a list only when it names something.
export const continueAsked = where => ({fresh: where.fresh, entries: where.entries.length > 0 ? [...where.entries] : null,
    map: where.map.length > 0 ? where.map.map(({from, to}) => ({from, to})) : null, reset: where.reset?.length > 0 ? [...where.reset] : null});

// The preview of continuing a run as the canvas holds it: the number of the request asked last, what it asked with and
// the state of the run it was asked in (standing), whether it is being read, the preview shown (the latest that was
// read, with what it was asked with and in, kept while the next is read), why the latest read failed (null when it did
// not), and how many were read. An answer to a request asked before another is dropped, a failure as an answer; asking
// anew clears the failure of the read before.
export const previewIdle = {number: 0, asking: null, standing: null, reading: false, shown: null, failed: null, reads: 0};
export const previewAsked = (state, number, asking, standing = null) => ({...state, number, asking, standing, reading: true, failed: null});
export const previewRead = (state, number, result, failure = null) => number !== state.number ? state
    : result ? {...state, reading: false, failed: null, shown: {...result, asking: state.asking, standing: state.standing}, reads: state.reads + 1}
    : {...state, reading: false, failed: failure ?? ""};

// The preview of exactly what is asked now, in the state the run is in now: none while it is read, when it could not be
// read, for another request, or once the run changed since it was read (standing).
export const previewCurrent = (state, asking, standing = null) =>
    state.shown && !state.reading && state.failed == null && JSON.stringify(state.shown.asking) === JSON.stringify(asking)
        && (state.shown.standing ?? null) === standing ? state.shown : null;

// The state of a run a preview holds for: its status, the run that continues it, its pause, and the state of each
// round of its blocks. A decision, a block that begins or ends, a pause or its lifting, a cancel, or a continuing
// elsewhere changes it, and the preview is read again.
export const runStanding = run => run ? run.status + "|" + (run.continuedBy ?? "") + "|" + (run.pause?.state ?? "") + "|"
    + run.blocks.map(b => b.block + "#" + b.round + ":" + b.status).join(",") : null;

// Whether a person agreed that the run may act outward again, as a preview asks it: the word is given for the preview it
// was ticked at, by its confirmation (agreedFor), and counts only while that is the preview of what is asked.
export const effectsAgreed = (current, agreedFor) => !!current && (!current.needsEffects || current.confirmation === agreedFor);

// Whether a person agreed that the token may pass the Quality gates the preview says it skips (skippedGates), in the
// same way: for the preview it was ticked at, and only while that is the preview of what is asked.
export const gatesAgreed = (current, agreedFor) => !!current && ((current.skippedGates ?? []).length === 0 || current.confirmation === agreedFor);

// The connections the token goes on at their beginning, by the block and port they leave (a block named with a port,
// <block>.<port>), each with the connections of that port as the preview crossed them: [{from, port, lines}].
export const exitsOf = crossed => (crossed ?? []).reduce((exits, line) => {
    const exit = exits.find(e => e.from === line.from && e.port === line.port);
    if (exit) exit.lines.push(line);
    else exits.push({from: line.from, port: line.port, lines: [line]});
    return exits;
}, []);

// A place to go on at, by its name in the list: before a block (the block's id: the end of its connections) or behind
// it (<block>.<port>: the beginning of the connections of that port), the longest id of a block of the workflow first,
// as the service reads it. {name, block, port}, port null before a block; null for a name that is neither.
// blocks: those of the workflow the preview read.
export function placeOf(name, blocks) {
    if ((blocks ?? []).some(b => b.id === name)) return {name, block: name, port: null};
    const block = (blocks ?? []).filter(b => name.startsWith(b.id + ".") && name.length > b.id.length + 1).sort((a, b) => b.id.length - a.id.length)[0];
    return block ? {name, block: block.id, port: name.slice(block.id.length + 1)} : null;
}

// The places a token goes on at, as the list "Go on at" holds them: those named, or with none named those where the run
// stood, which the first change names (a run that stood nowhere has none). Where the run stood is what the preview of
// exactly this request says (current, as previewCurrent gives it), never one asked with another request, as before a
// place was taken away, from the start or with another mapping: while it is read, the places are not known (null), and
// nothing is changed.
export const placesNamed = (where, current) => where.entries.length > 0 ? where.entries : current ? (current.fresh ? [] : [...current.entries]) : null;

// Whether the places to go on at can be changed now, by the list and on the graph alike: a workflow is chosen and read,
// it does not begin from the start, nothing is being sent, and the places are known.
export const placesEditable = ({where, current, name, blocks, sending}) => !!name && !!blocks && !where.fresh && !sending && placesNamed(where, current) != null;

// The list after a token was put at a place (to), in the place of the one it stood for (from); after a token was added
// (addAt) beside the others; after the token of a place was taken away (takeAway), and with the last one gone it goes on
// where the run stood. Each names the places where the run stood first, when none were named. Null when nothing changes:
// the places are not known yet, the place the token stood for is not one of them (a token of a preview read for another
// request), or the place is named already. The graph and the list both edit by these.
export function putAt(where, current, from, to) {
    const places = placesNamed(where, current);
    if (!places || !places.includes(from) || from === to) return null;
    return {...where, fresh: false, entries: [...new Set(places.map(place => place === from ? to : place))]};
}
export function addAt(where, current, to) {
    const places = placesNamed(where, current);
    return !places || places.includes(to) ? null : {...where, fresh: false, entries: [...places, to]};
}
export function takeAway(where, current, place) {
    const places = placesNamed(where, current);
    return !places || !places.includes(place) ? null : {...where, fresh: false, entries: places.filter(p => p !== place)};
}

// Whether a token dropped on the graph is put there: only on the preview its drag began on (by the number of previews
// read, held.reads, then); one read since may show the places otherwise, and nothing is done.
export const dropCounts = (begun, held) => begun === held.reads && !held.reading;

// A block a token can stand at: not an exit of a subflow, nor a subflow shown as one block.
const holds = (id, blocks) => (blocks ?? []).some(b => b.id === id && b.type !== "exit" && b.type !== "flow");

// The points the connections of a graph offer to put a token at, by the key of each connection drawn: its end, before the
// block it leads to (the place <block>), and its beginning, the port it leaves (the place <block>.<port>), which a port
// has once however many connections it has: on the first of them drawn. A connection drawn for several of the workflow,
// as into or out of a subflow shown as one block, has the point they share, and none where they differ. Neither at the
// start or the end of the workflow, nor where no token stands. lines: [{key, parts}], parts the connections of the
// workflow it stands for by their whole ids; blocks: those of the workflow the preview read.
export function pointsOf(lines, blocks) {
    const begun = new Set();
    return Object.fromEntries(lines.map(({key, parts}) => {
        const ends = [...new Set(parts.map(c => c.to))], starts = [...new Set(parts.map(c => c.from + "." + c.port))];
        const end = ends.length === 1 && holds(ends[0], blocks) ? ends[0] : null;
        const start = starts.length === 1 && holds(parts[0].from, blocks) && !begun.has(starts[0]) ? starts[0] : null;
        if (start) begun.add(start);
        return [key, {end, start}];
    }));
}

// Every place a person can go on at, for the list: before each block a token can stand at, and behind each of its ports
// that has a connection, in the order of the blocks. definition: the workflow the preview read, for its connections.
export const placeChoices = (blocks, definition) => (blocks ?? []).filter(b => holds(b.id, blocks)).flatMap(b => [{name: b.id, block: b.id, port: null},
    ...[...new Set((definition?.connections ?? []).filter(c => c.from === b.id).map(c => c.port))].map(port => ({name: b.id + "." + port, block: b.id, port}))]);

// The counters a connection of a graph shows, as the service lists them: {from, port, to, count, limit, reset} for every
// connection the service counts, of a run (RunInfo.Returns: one that counted, was crossed or had its port reset, and one
// with a limit that is a way back as the run went, at nothing too) or of a preview (ContinuePreview.Returns, what the new
// run would begin with); none is hidden. A connection drawn for several, as out of a subflow shown as one block, has the
// counters of all of them. reset: the ports asked to count anew.
export const countersOf = (returns, parts, reset = []) => parts.map(c => (returns ?? []).find(l => l.from === c.from && l.port === c.port && l.to === c.to))
    .filter(Boolean).map(line => ({...line, reset: reset.includes(line.from + "." + line.port)}));

// Whether a preview offers to count a connection anew: not from the start, asked or because the run had
// finished, where every connection counts from nothing and the service refuses a reset.
export const resetsOffered = (where, current) => !where.fresh && !current?.fresh;

// What the panel shows of the ports asked to count anew: the counters it offers them at (lines), and every port asked that
// no counter offered stands for (loose), as one the workflow no longer has or one asked before the preview began from the
// start, each to be taken back: whatever the request holds is shown.
export function resetsShown(where, returns, offered) {
    const lines = offered ? returns ?? [] : [];
    return {lines, loose: (where.reset ?? []).filter(port => !lines.some(line => line.from + "." + line.port === port))};
}

// The counter of a run opened on its graph, with the answer of a reset there once it comes: the answer belongs to the
// counter and the run it was asked for, and one that comes after the person opened another counter or run is dropped.
// open: {key, runId}, the counter open now; asked: the one the reset was asked at; answer: ReturnsReset.
export const resetAnswered = (open, asked, answer) =>
    open && open.key === asked.key && open.runId === asked.runId && answer?.run?.id === asked.runId ? {...open, done: answer} : open;

// Apply of the view "Manipulate" where only counters count anew: the ports are reset one after the other; reset(port)
// resolves to the answer of the service, or null when it failed. The first that fails ends it: done holds each port reset
// with its answer, left the one that failed and those not tried.
export async function resetEach(ports, reset) {
    const done = [];
    for (const [index, port] of ports.entries()) {
        const answer = await reset(port);
        if (!answer) return {done, left: ports.slice(index)};
        done.push({port, answer});
    }
    return {done, left: []};
}
// What a person is told once some ports count anew: which do, which were not confirmed (an answer can be lost after
// the service reset the port), and the blocks the limit of a port had stopped, which stay stopped until they are retried.
export function resetSaid({done, left}) {
    const retry = [...new Set(done.flatMap(d => d.answer?.retry ?? []))];
    return [t("{ports} count anew.", {ports: done.map(d => d.port).join(", ")}),
        left.length > 0 ? t("The reset of {ports} is not confirmed: the run shows how they count.", {ports: left.join(", ")}) : null,
        retry.length > 0 ? t("Its limit had stopped {blocks}: it goes on once retried.", {blocks: retry.join(", ")}) : null].filter(Boolean).join(" ");
}

// The list after a person asked a port to count anew, or no longer: the reset is part of what is asked.
export const resetAsked = (where, port, on) => ({...where, reset: on ? [...new Set([...(where.reset ?? []), port])] : (where.reset ?? []).filter(p => p !== port)});

// What "From the start, carry nothing" shows: what is asked, unless the preview of exactly that request begins afresh
// though nothing asked it, as for a run that had finished and stood nowhere; then it is locked so (until a block is named).
export const freshChoice = (where, current) => {
    if (current?.scopedFresh) return {checked: true, locked: true};
    const nowhere = !!current?.fresh && !where.fresh && where.entries.length === 0;
    return {checked: where.fresh || nowhere, locked: nowhere};
};

// What continuing sends: exactly what the preview shown was asked with, the workflow and whether it migrates included,
// with its confirmation.
export const continueRequest = (run, preview, task, allowEffects, language, allowSkippedGates = false) =>
    ({runId: run.id, ...preview.asking, task, confirmation: preview.confirmation, allowEffects, allowSkippedGates, language});

// What becomes of the answer to continuing: the new run opens when the preview it was sent from is still the one open
// (open: the preview open now, sent: the key of the one it was sent from); else the person is told, and nothing shown
// is taken away.
export const continuedTo = (open, sent) => open?.key === sent ? "open" : "tell";

// What the graph of a preview shows, as a run the board draws: the workflow the preview read, the results it carries at
// their blocks as the run that continues will have them, of the type of the block that made them, the blocks its token
// passes on its way, and its tokens; no round of the run before. Blocks are marked new or changed only when it migrates:
// without, the board shows the version of the run, which the changes the preview names do not touch. Until the preview has a workflow to show (while the
// first is read, or when the workflow cannot be loaded), the workflow of the run with nothing on it: never a token of
// the run, which goes on beneath. Its id is not the run's: the board takes it for another run, and tells nothing of it as the run's. The output
// of a carried round is read in the run before, under the id its block had there, as the preview took the mapping
// (outputOf).
export function previewRun(run, preview) {
    const still = {...run, id: "preview:" + run.id, preview: true, status: "running", tokens: [], blocks: [], walk: null, changes: null};
    if (!preview?.definition) return still;
    const was = block => preview.mapped?.find(m => m.to === block)?.from ?? block;
    return {...still, definition: preview.definition, tokens: preview.tokens ?? [],
        walk: {entries: preview.entries, passed: preview.passed, beside: preview.beside},
        blocks: preview.carried.map(c => ({block: c.block, round: c.round, status: "done", port: c.port, carriedFrom: c.from, carriedChanged: c.changed,
            carriedUnconfirmed: c.unconfirmed, carriedWas: c.was ?? null, carriedType: c.type ?? null, outputOf: {run: run.id, block: was(c.block)}})),
        changes: preview.migrate ? preview.changes : null};
}

// How a block of the workflow of a preview differs from the one the run ran with: new, changed or neither (null). A
// subflow shown as one block is changed when a block in it is new or changed. members: the blocks of that subflow.
export function previewChange(id, changes, members = []) {
    if (!changes) return null;
    if (changes.added.includes(id)) return "new";
    const changed = new Set(changes.changed.map(c => c.block));
    return changed.has(id) || members.some(member => changes.added.includes(member) || changed.has(member)) ? "changed" : null;
}

// The block a result of the run before is given to: another one replaces the one before, none leaves the result.
export const mappedTo = (map, from, to) => [...map.filter(m => m.from !== from), ...(to ? [{from, to}] : [])];

// The results of the run before a dialog lists as left, one row each, from the preview shown: those it leaves, those it
// took as given to the block they are now, and one the person asked to give that it neither leaves nor took (it could not
// read the workflow), for the person to take back. In the order of their ids, so that a row keeps its place, and its
// choice the focus, while the next preview is read and when it moves from left to given.
// targets: what the row may be given to, as the preview names it for that result; its own first, and none another row has.
// map: as the next preview is asked.
export function mapRows(read, map) {
    const left = read?.left ?? [], mapped = (read?.mapped ?? []).filter(m => !left.some(l => l.block === m.from));
    const asked = map.filter(m => !left.some(l => l.block === m.from) && !mapped.some(x => x.from === m.from));
    const rows = [...left.map(l => ({block: l.block, round: l.round, why: l.why, stood: l.stood ?? null, targets: l.targets ?? null})),
        ...mapped.map(m => ({block: m.from, round: m.round, why: null, stood: m.stood ?? null, targets: m.targets})),
        ...asked.map(m => ({block: m.from, round: null, why: null, stood: null, targets: []}))];
    return rows.sort((a, b) => a.block < b.block ? -1 : a.block > b.block ? 1 : 0).map(row => {
        const to = map.find(m => m.from === row.block)?.to ?? "";
        const taken = map.filter(m => m.from !== row.block).map(m => m.to);
        return {...row, to, targets: row.targets == null ? null : [...new Set([...(to ? [to] : []), ...row.targets])].filter(id => !taken.includes(id))};
    });
}

// The block a result is given to, as the preview shown carries it: one it took as mapped, when it can continue and
// brings the result as one of that block, or goes on there where the run stood without one. Else none: a mapping asked
// is no mapping done.
export function givenTo(read, from) {
    const mapped = read && read.faults.length === 0 ? read.mapped?.find(m => m.from === from) : null;
    return mapped && (read.carried.some(c => c.block === mapped.to) || read.entries.includes(mapped.to)) ? mapped.to : null;
}

// What is wrong with the value of an input of a workflow for a start, as the service checks it: {message, params}, or
// null. A pattern this window cannot read as a regular expression is left to the service.
export function inputError(input, raw) {
    const value = String(raw ?? "").trim(), label = input.label || input.name;
    if (value.length === 0) return input.required === true && !input.default ? {message: "Enter {label}.", params: {label}} : null;
    if (value.length > 2000 || /[\u0000-\u001f\u007f-\u009f]/.test(value)) return {message: "{label}: a value has at most 2000 characters and no line break.", params: {label}};
    if (input.choices?.length > 0 && !input.choices.includes(value)) return {message: "{label} is one of: {choices}.", params: {label, choices: input.choices.join(", ")}};
    if (input.pattern) {
        let pattern = null;
        try { pattern = new RegExp("^(?:" + input.pattern + ")$"); } catch { pattern = null; }
        if (pattern && !pattern.test(value)) return {message: "{label} does not have the form {pattern}.", params: {label, pattern: input.pattern}};
    }
    return null;
}

// The values of the inputs a start gives: those filled in, the others the service takes from their defaults.
export const inputsOf = (inputs, values) => {
    const given = Object.fromEntries(inputs.map(input => [input.name, String(values[input.name] ?? "").trim()]).filter(([, value]) => value));
    return Object.keys(given).length > 0 ? given : null;
};

// What is wrong with the folder of a further repository for a start: {message, params}, or null. Whether it is a
// repository, or a project of CodeAlta, the plugin and the service check.
export function repoError(repo, raw) {
    const value = String(raw ?? "").trim(), label = repo.label || repo.name;
    if (value.length === 0) return {message: "Give the folder of {label}.", params: {label}};
    if (/[\u0000-\u001f\u007f-\u009f]/.test(value)) return {message: "{label}: a folder has no line break.", params: {label}};
    return null;
}

// The folders of the further repositories a start gives, by name; null for a workflow without repositories.
export const reposOf = (repos, values) => repos.length === 0 ? null
    : Object.fromEntries(repos.map(repo => [repo.name, String(values[repo.name] ?? "").trim()]));

// What the start dialog offers for the repositories of a workflow: the folders of its latest run that had them.
export function lastRepos(runs, flow, workflows) {
    const latest = runs.filter(run => (run.repos ?? []).length > 0 && flowOf(run, workflows) === flow).sort((a, b) => at(b.createdAt) - at(a.createdAt))[0];
    return Object.fromEntries((latest?.repos ?? []).map(repo => [repo.name, repo.directory]));
}

// The worktrees of a run that are there and its own: its own (repo null), and those of its further repositories. A run
// that was continued names where it worked: its own worktree and those it handed over are the next run's, and only those
// of repositories the next run did not take over are still its own.
export const worktreesOf = run => [...(run.worktree && !run.continuedBy ? [{repo: null, path: run.worktree}] : []),
    ...(run.repos ?? []).filter(repo => repo.worktree && !repo.handedTo).map(repo => ({repo: repo.name, path: repo.worktree}))];

// The type of the block that made a round, which its output is of: for a round carried over, what made it then, whatever
// the block of that id is now.
export const roundType = (round, definition) => round.carriedType ?? definition?.blocks.find(b => b.id === round.block)?.type;

// The rounds a run ran itself: a round carried over from the run it continues counts for no cost, time or count of it.
export const ranHere = blocks => blocks.filter(b => !b.carriedFrom);

// What a person reads of a clean-up of runs: how many went, and for each run that stayed, why.
export function cleanupText(outcome) {
    if (outcome.kept.length === 0) return t("Removed {count} runs.", {count: outcome.removed.length});
    const reasons = outcome.kept.filter(id => outcome.reasons?.[id]).map(id => id + ": " + said(outcome.reasons[id])).join("; ");
    return reasons ? t("Removed {count} runs; kept {kept}: {reasons}", {count: outcome.removed.length, kept: outcome.kept.length, reasons})
        : t("Removed {count} runs; kept {kept}: their worktree has changes not committed.", {count: outcome.removed.length, kept: outcome.kept.length});
}

// A run needs a person when it asks, waits for a decision, failed or is paused: it goes on only when a person lets it.
// Whether the service connected is of another version than the plugin, as the state of the canvas says them: a call
// only one of them knows fails. Not when the service could not say its version.
export const versionsApart = state => !!state?.serviceVersion && state.serviceVersion !== state.pluginVersion;

// The question a block asks stands on a card of its agent's session, and only that card takes the answer.
export const asksOnCard = block => block.status === "asking" && block.dialog?.at(-1)?.card === true && block.dialog.at(-1).answer == null;
export const needsYou = run => ["asking", "waiting", "failed", "paused"].includes(runState(run));
export const filters = {all: () => true, needs: needsYou, running: run => ["running", "pausing"].includes(runState(run)) || run.status === "queued", failed: run => runState(run) === "failed",
    finished: run => run.status === "finished", cancelled: run => run.status === "cancelled"};

// The workflow of a run: the longest name of the project its address ends with.
export const flowOf = (run, workflows) => workflows.map(w => w.name).filter(name => run.workflow === name || run.workflow.endsWith("/" + name))
    .sort((a, b) => b.length - a.length)[0] ?? run.workflow.split("/").pop();
export const displayOf = (flow, workflows) => workflows.find(w => w.name === flow)?.displayName || flow;

// The numbers of the tiles: the runs of the chosen workflow (all workflows when none is chosen) that each filter keeps.
export const countsOf = (runs, workflow, workflows) => {
    const scoped = runs.filter(run => !workflow || flowOf(run, workflows) === workflow);
    return Object.fromEntries(Object.entries(filters).map(([name, keeps]) => [name, scoped.filter(keeps).length]));
};

export function dayOf(time, now = Date.now()) {
    const day = new Date(time).toDateString();
    if (day === new Date(now).toDateString()) return t("Today");
    if (day === new Date(now - 864e5).toDateString()) return t("Yesterday");
    return new Date(time).toLocaleDateString(language(), {weekday: "long", day: "numeric", month: "long"});
}

// Where the task of a run comes from, as "GitHub issue #12"; null for a task in free text.
export function sourceOf(run) {
    const kind = kindOfSource(run);
    if (kind === "text") return null;
    return (kind === "issue" ? t("GitHub issue") : kind === "pr" ? t("Pull request") : t("Work item")) + " " + (kind === "workItem" ? "" : "#") + run.source.id;
}

// What a run is about in one line: the title of its source, else its task.
export const headline = run => run.source?.title || run.task;

// The group of the overview a run belongs to. Groups with an order stand in that order, the others as their newest run.
export function groupOf(run, group, workflows) {
    const kind = kindOfSource(run);
    switch (group) {
        case "status": return needsYou(run) ? {key: "needs", order: 0, title: t("Needs you"), hint: t("Answer, decide, retry or let it run")}
            : run.status === "finished" ? {key: "finished", order: 2, title: t("Finished")}
            : run.status === "cancelled" ? {key: "cancelled", order: 3, title: t("Cancelled")} : {key: "running", order: 1, title: t("Running")};
        case "day": { const day = dayOf(at(run.createdAt)); return {key: day, title: day}; }
        case "source": return {key: kind, order: ["issue", "pr", "workItem", "text"].indexOf(kind),
            title: kind === "issue" ? t("GitHub issues") : kind === "pr" ? t("Pull requests") : kind === "workItem" ? t("Work items") : t("Free text")};
        case "item": return kind === "text" ? {key: "", order: 1, title: t("Without a source")}
            : {key: kind + "#" + run.source.id, order: 0, title: sourceOf(run) + (run.source.title ? " · " + run.source.title : ""), hint: t("All runs of this source")};
        case "workflow": { const flow = flowOf(run, workflows); return {key: flow, title: displayOf(flow, workflows), hint: flow}; }
        case "key": return {key: run.concurrencyKey ?? "", order: run.concurrencyKey ? 0 : 1, title: run.concurrencyKey ?? t("No key")};
        default: return {key: "", title: t("All runs")};
    }
}

// The runs the overview shows, newest first, in groups {key, title, hint, runs}.
export function groupRuns(runs, listing, workflows) {
    const query = listing.query.trim().toLowerCase();
    const found = runs.filter(run => (filters[listing.filter] ?? filters.all)(run) && (!listing.workflow || flowOf(run, workflows) === listing.workflow)
        && (!query || [run.task, run.id, run.source?.title, run.source?.id && "#" + run.source.id, run.concurrencyKey]
            .some(value => value != null && String(value).toLowerCase().includes(query))))
        .sort((a, b) => at(b.createdAt) - at(a.createdAt));
    const groups = [];
    for (const run of found) {
        const found = groupOf(run, listing.group, workflows);
        let group = groups.find(g => g.key === found.key);
        if (!group) groups.push(group = {...found, runs: []});
        group.runs.push(run);
    }
    return groups.sort((a, b) => (a.order ?? 0) - (b.order ?? 0));
}

// What a person can do from the row of a run:
// - answer: the block that asks (the canvas answers it in a dialog);
// - decide: the block that waits and its ports (none when the workflow is not known: the run opens);
// - retry: the block that failed;
// - unpause: a paused run, which goes on when it is let run;
// - cancel: a run on its way;
// null for a run that has ended.
export function actionOf(run, definition) {
    const state = runState(run);
    const asking = run.blocks.find(b => b.status === "asking");
    const waiting = run.blocks.find(b => b.status === "waiting");
    const failed = run.blocks.find(b => b.status === "failed");
    if (state === "asking" && asking) return {kind: "answer", block: asking.block};
    const input = invocationNeedingInput(run);
    if ((state === "asking" || state === "waiting") && input)
        return {kind: "invocation", invocation: input.id};
    if (state === "waiting" && waiting) return {kind: "decide", block: waiting.block, ports: definition ? portsOf(waiting.block, definition) : []};
    if (state === "failed" && failed) {
        const invocation = run.invocations?.findLast(i => i.block === failed.block && i.round === failed.round);
        if (invocation) return {kind: "invocation", invocation: invocation.id};
        if (!failed.notRun && roundType(failed, definition) === "flow") return null;
        return {kind: "retry", block: failed.block, ...(failed.notRun ? {round: failed.round} : {})};
    }
    if (state === "paused") return {kind: "unpause"};
    if (run.status === "running" || run.status === "queued") return {kind: "cancel"};
    return null;
}

// Which runs of the list show their subflows under them: all, those with one that is on its way or needs a person, or none.
export const subflowChoices = ["all", "active", "none"];
export const subflowsShown = (run, choice) => run.subflows?.length > 0 && (choice === "all" || choice === "active"
    && ["running", "blocked", "queued"].includes(run.status) && run.subflows.some(s => s.status !== "done"));

// What a person can do at a subflow of a run, from its row: answer, decide, or look at what failed; null where nothing
// is needed, or where a subflow inside it is the one that needs it.
export function subflowAction(run, subflow) {
    const needs = {asking: "answer", waiting: "decide", failed: "failed"};
    const kind = needsYou(run) ? needs[subflow.status] : null;
    const inside = s => s.path.length > subflow.path.length && s.path[subflow.path.length - 1] === subflow.path.at(-1);
    return kind && !run.subflows.some(s => inside(s) && s.status in needs) ? kind : null;
}

// What the agents of a run cost together, over the rounds of its blocks: {turns, models, inputTokens, outputTokens,
// cost, costUnit}; null when no round has usage. A cost only where every round that reports one names the same unit.
export function usageOf(blocks) {
    const used = ranHere(blocks).map(b => b.usage).filter(Boolean);
    if (used.length === 0) return null;
    const sum = key => used.reduce((total, usage) => total + (usage[key] ?? 0), 0);
    const costs = new Map();
    for (const usage of used) {
        const priced = Object.entries(usage.costs ?? {});
        for (const [unit, cost] of priced.length ? priced : [[usage.costUnit || "USD", usage.cost]]) {
            if (!Number.isFinite(cost)) continue;
            const key = (unit || "USD").toUpperCase();
            const amount = (costs.get(key) ?? 0) + cost;
            if (Number.isFinite(amount)) costs.set(key, amount);
        }
    }
    return {turns: sum("turns"), models: [...new Set(used.flatMap(usage => usage.models ?? []))], inputTokens: sum("inputTokens"), outputTokens: sum("outputTokens"),
        cost: costs.size === 1 ? costs.values().next().value : null, costUnit: costs.size === 1 ? costs.keys().next().value : null,
        ...(costs.size > 1 ? {costs: Object.fromEntries(costs)} : {})};
}

// The rounds of a run that began because work was sent back, as the service says it by the rule of its limits and the
// counts of Insights: a block's round after a later block sent the work to it, or after the block itself did. The rounds
// that follow in the loop, such as the review after the reworked work, are not ways back, and neither is a carried round.
export const sentBack = run => run.blocks.filter(b => b.sentBack);

// A delegated agent belongs to the wait block itself, unlike a session using the decide command.
export const decisionActor = kind => kind === "delegated" ? t("delegated agent") : kind === "skip" ? t("fixed port (Skip)")
    : t({canvas: "in the canvas", alta: "alta command", agent: "an agent", unknown: "not recorded"}[kind] ?? "someone else");

// An escalation hands just this round to a person. It never starts the manual summary.
const roundEvent = (run, block, kind) => run.events?.findLast(e => e.kind === kind && e.block === block.block && e.round === block.round);
export const decisionOf = (run, block) => roundEvent(run, block, "decide");
export const escalationOf = (run, block) => roundEvent(run, block, "escalate");
export const manualSummary = (spec, escalation) => spec?.summarize === true && (spec.decisionMode ?? "manual") === "manual" && !escalation;

// The inputs of the run in a text of its workflow, as {input.version}; anything else in braces stays.
export const withInputs = (text, run) => String(text ?? "").replace(/\{input\.([A-Za-z0-9_-]+)\}/g, (all, name) => run.inputs?.[name] ?? all);

// What a person decides on at a wait block. shown: what its workflow names (shows), each a block or a field of its
// result, with the latest round of the block. results: the blocks it reads and those that lead to it, once each. Their
// row is the latest round, null where the block never ran, also when that round is not done: an older result is not
// passed off as the current one. Without shows, only the blocks that lead there, each with its latest result.
export function basisOf(run, definition, id) {
    const spec = definition?.blocks.find(b => b.id === id);
    const before = [...new Set((definition?.connections ?? []).filter(c => c.to === id && c.from !== START).map(c => c.from))];
    if (!spec?.shows?.length) return {shown: [], results: before.map(block => ({block, row: run.blocks.findLast(b => b.block === block && b.status === "done")})).filter(r => r.row)};
    const latest = block => run.blocks.findLast(b => b.block === block) ?? null;
    return {shown: spec.shows.map(name => { const [block, field = null] = name.split("."); return {name, block, field, row: latest(block)}; }),
        results: [...new Set([...(spec.reads ?? []), ...before])].map(block => ({block, row: latest(block)}))};
}

// The parts of a Markdown text: {text}, and {alt, address} for each picture on a line of its own, outside of a block of
// code. The Markdown of the window shows only the words of a picture, so the canvas draws these itself.
export function partsOf(text) {
    const parts = [];
    let fence = null;
    for (const line of String(text ?? "").split(/\r?\n/)) {
        const mark = /^ {0,3}(`{3,}|~{3,})(.*)$/.exec(line);
        const [, alt, address] = fence ? [] : /^ {0,3}!\[([^\]]*)\]\(([^\s)]+)\)\s*$/.exec(line) ?? [];
        if (mark && !fence) fence = mark[1];
        else if (mark && mark[1].startsWith(fence) && !mark[2].trim()) fence = null;
        const last = parts.at(-1);
        if (address) parts.push({alt, address, line});
        else if (last && last.address == null) last.text += "\n" + line;
        else parts.push({text: line});
    }
    return parts;
}
// The parts to draw, with what was found of the pictures (address → data address). One that was not found stays Markdown.
export const drawn = (parts, found) => parts.reduce((all, part) => {
    if (found[part.address]) return [...all, {alt: part.alt, src: found[part.address]}];
    const text = part.line ?? part.text, last = all.at(-1);
    return last?.text != null ? [...all.slice(0, -1), {text: last.text + "\n" + text}] : [...all, {text}];
}, []);

// How long a run waited for a person, in milliseconds: its wait blocks, and the questions of its agents until they
// were answered. A wait block is one its workflow calls so, or one where a decision was made. What still waits, waits
// until now, or until its run ended. A round a pause holds has not begun, and one held until its run ended never did
// (neverBegan): neither waited.
export function waitedOf(run, definition, now) {
    if (run.invocationMeasure) return run.invocationMeasure.humanWaitSeconds * 1000;
    const span = (from, to) => from ? Math.max(0, (to ?? run.endedAt ? at(to ?? run.endedAt) : now) - at(from)) : 0;
    return ranHere(run.blocks).filter(b => b.status !== "paused" && !b.neverBegan).reduce((total, b) => {
        const spec = definition?.blocks.find(d => d.id === b.block);
        const escalation = escalationOf(run, b);
        if (escalation) return total + span(escalation.at, b.endedAt);
        const decision = decisionOf(run, b);
        if (spec?.type === "wait" || b.status === "waiting" || decision) {
            if (["agent", "skip"].includes(spec?.decisionMode) || ["delegated", "skip"].includes(decision?.by?.kind)) return total;
            return total + span(b.startedAt, b.endedAt);
        }
        return total + (b.dialog ?? []).reduce((asked, entry) => asked + span(entry.askedAt, entry.answeredAt ?? b.endedAt), 0);
    }, 0);
}

// What happened to a run besides the results of its blocks, in the order it happened, with its start and its end:
// [{at, kind, block, round, by, detail}]. kind: start, the kinds of the events of the run (failed, round-limit, retry,
// escalate, decide, pause with its note, resume, cancel, restart, verdict, returns-reset), and finish. A retry has what it cleared as its detail: {reason, fromStart}.
export function happenings(run) {
    const events = (run.events ?? []).map(event => {
        if (!["retry", "checkpoint", "continue", "returns-reset"].includes(event.kind)) return event;
        let detail = null;
        try { detail = JSON.parse(event.detail ?? "null"); } catch { detail = null; }
        // A checkpoint says its number and whether it is complete; a continuation, the run it goes to or comes from; a reset
        // of the counters of a port, the port.
        return {...event, detail: event.kind === "retry" ? {reason: detail?.reason ?? null, fromStart: detail?.fromStart === true} : detail ?? {}};
    });
    const end = run.endedAt ?? run.createdAt;
    const ended = run.status === "finished" ? [{at: end, kind: "finish", detail: run.outcome ?? null}]
        // A run cancelled before the events were kept has none that says so.
        : run.status === "cancelled" && !events.some(e => e.kind === "cancel") ? [{at: end, kind: "cancel"}] : [];
    // A verdict comes after the end of its run.
    return [{at: run.createdAt, kind: "start", by: run.origin ?? null}, ...events, ...ended].sort((a, b) => at(a.at) - at(b.at));
}

// What a cancel says: restart, that the run was cancelled to start it again, as the service marks it, or the note of the
// person, which may be any text, "restart" too.
export const cancelOf = event => ({restart: event.restart === true, note: event.detail || null});

// Why a run was cancelled, as the person said it; null without a note, and for a run cancelled to start it again.
export function cancelNote(run) {
    const event = run.events?.findLast(e => e.kind === "cancel");
    return event ? cancelOf(event).note : null;
}
