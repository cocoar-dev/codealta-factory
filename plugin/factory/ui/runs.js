// What the Runs view makes of the runs of a project: the state each one is shown in, the counts of the tiles, the
// filters, the groups, and what a person can do from the row of a run. No rendering: the canvas draws what these say.
import {language, said, t} from "./i18n.js";
import {portsOf} from "./graph.js";

// The times of the service are in UTC and say so only by convention.
export const at = text => new Date(text.endsWith("Z") ? text : text + "Z").getTime();

export const kindOfSource = run => !run.source || run.source.kind === "text" ? "text" : run.source.kind;

// The state a run is shown in: a run stopped by a failed block failed, and one with a block that asks or waits asks or
// waits, also while another branch of it still works: what needs a person comes first.
export function runState(run) {
    if (run.status === "blocked" || run.status === "running" && run.blocks.some(b => b.status === "failed")) return "failed";
    if (run.status !== "running") return run.status;
    return run.blocks.some(b => b.status === "asking") ? "asking" : run.blocks.some(b => b.status === "waiting") ? "waiting" : run.status;
}

// How a finished run ended when that is not success, as its end blocks say: stopped or failed; else null.
export const outcomeOf = run => run.status === "finished" && ["stopped", "failed", "continued"].includes(run.outcome) ? run.outcome : null;

// How a checkpoint says what it holds: the files git knows of, so nothing git ignores, such as evidence beside the product.
export const checkpointStates = {complete: "files in git complete", incomplete: "files in git incomplete", failed: "failed", pending: "pending"};
// How many files of a checkpoint differ from the commit it stands on.
export const changedFiles = count => count === 1 ? t("1 file changed or new") : t("{count} files changed or new", {count});

// Whether a run can be continued in its worktree with the workflow as it is now: it has a worktree that is its own.
// Whether it can right now (no block of it works) is what the preview says.
export const continuable = run => !!run.worktree && !run.continuedBy && run.status !== "queued";

// Where continuing goes on, as the dialog holds it: {fresh, entries, map}, entries the blocks named to go on at (none:
// where the run stood), map the blocks of the run before whose id changed, each given to the block it is now ({from, to}).
// What the preview is asked with, and continuing sends the same: a list only when it names something.
export const continueAsked = where => ({fresh: where.fresh, entries: where.entries.length > 0 ? [...where.entries] : null,
    map: where.map.length > 0 ? where.map.map(({from, to}) => ({from, to})) : null});

// The preview of continuing a run as the canvas holds it: the number of the request asked last, what it asked with,
// whether it is being read, the preview shown (the latest that was read, with what it was asked with, kept while the
// next is read), why the latest read failed (null when it did not), and how many were read. An answer to a request
// asked before another is dropped, a failure as an answer; asking anew clears the failure of the read before.
export const previewIdle = {number: 0, asking: null, reading: false, shown: null, failed: null, reads: 0};
export const previewAsked = (state, number, asking) => ({...state, number, asking, reading: true, failed: null});
export const previewRead = (state, number, result, failure = null) => number !== state.number ? state
    : result ? {...state, reading: false, failed: null, shown: {...result, asking: state.asking}, reads: state.reads + 1}
    : {...state, reading: false, failed: failure ?? ""};

// The preview of exactly what is asked now: none while it is read, when it could not be read, or for another request.
export const previewCurrent = (state, asking) =>
    state.shown && !state.reading && state.failed == null && JSON.stringify(state.shown.asking) === JSON.stringify(asking) ? state.shown : null;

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

// What "From the start, carry nothing" shows: what is asked, unless the preview of exactly that request begins afresh
// though nothing asked it, as for a run that had finished and stood nowhere; then it is locked so (until a block is named).
export const freshChoice = (where, current) => {
    const nowhere = !!current?.fresh && !where.fresh && where.entries.length === 0;
    return {checked: where.fresh || nowhere, locked: nowhere};
};

// What continuing sends: exactly what the preview shown was asked with, the workflow included, with its confirmation.
export const continueRequest = (run, preview, task, allowEffects, language, allowSkippedGates = false) =>
    ({runId: run.id, ...preview.asking, task, confirmation: preview.confirmation, allowEffects, allowSkippedGates, language});

// What becomes of the answer to continuing: the new run opens when the preview it was sent from is still the one open
// (open: the preview open now, sent: the key of the one it was sent from); else the person is told, and nothing shown
// is taken away.
export const continuedTo = (open, sent) => open?.key === sent ? "open" : "tell";

// What the graph of a preview shows, as a run the board draws: the workflow the preview read, the results it carries at
// their blocks as the run that continues will have them, of the type of the block that made them, the blocks its token
// passes on its way, and its tokens; no round of the run before. Until the preview has a workflow to show (while the
// first is read, or when the workflow cannot be loaded), the workflow of the run with nothing on it: never a token of
// the run, which goes on beneath. Its id is not the run's, so that no token rides when the run is shown again. The output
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
        changes: preview.changes};
}

// How a block of the workflow of a preview differs from the one the run ran with: new, changed or neither (null). A
// subflow shown as one block is changed when a block in it is new or changed. members: the blocks of that subflow.
export function previewChange(id, changes, members = []) {
    if (!changes) return null;
    if (changes.added.includes(id)) return "new";
    const changed = new Set(changes.changed.map(c => c.block));
    return changed.has(id) || members.some(member => changes.added.includes(member) || changed.has(member)) ? "changed" : null;
}

// The blocks a person may add to go on at, of those the preview read (a block of a subflow by its dotted id): an exit
// leaves a subflow and holds no token, and one named already is not named twice.
export const entryChoices = (blocks, entries) => (blocks ?? []).filter(b => b.type !== "exit" && b.type !== "flow" && !entries.includes(b.id));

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

// A run needs a person when it asks, waits for a decision or failed.
export const needsYou = run => ["asking", "waiting", "failed"].includes(runState(run));
export const filters = {all: () => true, needs: needsYou, running: run => runState(run) === "running" || run.status === "queued", failed: run => runState(run) === "failed",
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
        case "status": return needsYou(run) ? {key: "needs", order: 0, title: t("Needs you"), hint: t("Answer, decide or retry")}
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
// - cancel: a run on its way;
// null for a run that has ended.
export function actionOf(run, definition) {
    const state = runState(run);
    const asking = run.blocks.find(b => b.status === "asking");
    const waiting = run.blocks.find(b => b.status === "waiting");
    const failed = run.blocks.find(b => b.status === "failed");
    if (state === "asking" && asking) return {kind: "answer", block: asking.block};
    if (state === "waiting" && waiting) return {kind: "decide", block: waiting.block, ports: definition ? portsOf(waiting.block, definition) : []};
    if (state === "failed" && failed) return {kind: "retry", block: failed.block};
    if (run.status === "running" || run.status === "queued") return {kind: "cancel"};
    return null;
}

// What the agents of a run cost together, over the rounds of its blocks: {turns, models, inputTokens, outputTokens,
// cost, costUnit}; null when no round has usage. A cost only where every round that reports one names the same unit.
export function usageOf(blocks) {
    const used = ranHere(blocks).map(b => b.usage).filter(Boolean);
    if (used.length === 0) return null;
    const sum = key => used.reduce((total, usage) => total + (usage[key] ?? 0), 0);
    const priced = used.filter(usage => usage.cost != null);
    const units = new Set(priced.map(usage => (usage.costUnit || "USD").toUpperCase()));
    return {turns: sum("turns"), models: [...new Set(used.flatMap(usage => usage.models ?? []))], inputTokens: sum("inputTokens"), outputTokens: sum("outputTokens"),
        cost: priced.length > 0 && units.size === 1 ? priced.reduce((total, usage) => total + usage.cost, 0) : null, costUnit: priced[0]?.costUnit ?? null};
}

// The rounds of a run that began because work was sent back, as the service says it by the rule of its limits and the
// counts of Insights: a block's round after a later block sent the work to it, or after the block itself did. The rounds
// that follow in the loop, such as the review after the reworked work, are not ways back, and neither is a carried round.
export const sentBack = run => run.blocks.filter(b => b.sentBack);

// The decision of a round of a wait block, as the events of its run keep it; undefined when none was made.
export const decisionOf = (run, block) => run.events?.findLast(e => e.kind === "decide" && e.block === block.block && e.round === block.round);

// How long a run waited for a person, in milliseconds: its wait blocks, and the questions of its agents until they
// were answered. A wait block is one its workflow calls so, or one where a decision was made. What still waits, waits
// until now, or until its run ended.
export function waitedOf(run, definition, now) {
    const span = (from, to) => from ? Math.max(0, (to ?? run.endedAt ? at(to ?? run.endedAt) : now) - at(from)) : 0;
    return ranHere(run.blocks).reduce((total, b) => {
        const waits = definition?.blocks.find(d => d.id === b.block)?.type === "wait" || b.status === "waiting" || decisionOf(run, b);
        return total + (waits ? span(b.startedAt, b.endedAt) : (b.dialog ?? []).reduce((asked, entry) => asked + span(entry.askedAt, entry.answeredAt ?? b.endedAt), 0));
    }, 0);
}

// What happened to a run besides the results of its blocks, in the order it happened, with its start and its end:
// [{at, kind, block, round, by, detail}]. kind: start, the kinds of the events of the run (failed, round-limit, retry,
// decide, cancel, restart, verdict), and finish. A retry has what it cleared as its detail: {reason, fromStart}.
export function happenings(run) {
    const events = (run.events ?? []).map(event => {
        if (!["retry", "checkpoint", "continue"].includes(event.kind)) return event;
        let detail = null;
        try { detail = JSON.parse(event.detail ?? "null"); } catch { detail = null; }
        // A checkpoint says its number and whether it is complete; a continuation, the run it goes to or comes from.
        return {...event, detail: event.kind === "retry" ? {reason: detail?.reason ?? null, fromStart: detail?.fromStart === true} : detail ?? {}};
    });
    const end = run.endedAt ?? run.createdAt;
    const ended = run.status === "finished" ? [{at: end, kind: "finish", detail: run.outcome ?? null}]
        // A run cancelled before the events were kept has none that says so.
        : run.status === "cancelled" && !events.some(e => e.kind === "cancel") ? [{at: end, kind: "cancel"}] : [];
    // A verdict comes after the end of its run.
    return [{at: run.createdAt, kind: "start", by: run.origin ?? null}, ...events, ...ended].sort((a, b) => at(a.at) - at(b.at));
}

// Why a run was cancelled, as the person said it; null without a note, and for a run cancelled to start it again.
export function cancelNote(run) {
    const note = run.events?.findLast(e => e.kind === "cancel")?.detail;
    return note && note !== "restart" ? note : null;
}
