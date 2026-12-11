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
export const outcomeOf = run => run.status === "finished" && (run.outcome === "stopped" || run.outcome === "failed") ? run.outcome : null;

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

// The worktrees of a run that are there: its own (repo null), and those of its further repositories.
export const worktreesOf = run => [...(run.worktree ? [{repo: null, path: run.worktree}] : []),
    ...(run.repos ?? []).filter(repo => repo.worktree).map(repo => ({repo: repo.name, path: repo.worktree}))];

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
