// The runs: the list of all runs, the head and panel of one run, and a step read over the board.
import {language, said, t} from "./i18n.js";
import {END, START, depthsOf, invocationNode, latestBlocks, limitsReturns, portsOf, returnLimit, subflowState, viewOf} from "./graph.js";
import {useEffect, useRef, useState} from "react";
import {Callout, InputGroup, NonIdealState, Spinner, Tag, TextArea} from "@blueprintjs/core";
import {Code, Markdown, html} from "codealta";
import {checksOf, shownSections} from "./outputs.js";
import {ChecksResult, Output, PlainOutput} from "./step-output.js";
import {actionOf, asksOnCard, at, basisOf, cancelNote, cancelOf, changedFiles, checkpointStates, continuable, countsOf, decisionOf, displayOf, drawn, escalationOf, flowOf, groupRuns, happenings, headline, heldOf, invocationNeedingInput, kindOfSource, manualSummary, outcomeOf, partsOf, ranHere, roundType, runState, sentBack, stands, subflowAction, subflowsShown, usageOf, waitedOf, withInputs, worktreesOf} from "./runs.js";
import {faultName, spent, tokens, whyName} from "./stats.js";
import {Action, Chip, Field, Segmented, Select, Text, arrowTo, icon, rich, useDialog} from "./controls.js";
import {intents, outcomeIntents, outcomes, StateTag, live, span, states} from "./catalog.js";
import {Attempts, InvocationPanel, measureLine, MergeReviews} from "./invocations.js";

export function reportMarkdown(report) {
    return "# " + report.title + "\n" + report.sections.map(section =>
        "\n## " + said(section.heading) + "\n" + section.lines.map(line => (section.lines.length === 1 ? "" : "- ") + line + "\n").join("")).join("");
}
// A choice among a few values as a row of buttons, as CodeAlta shows the views of a tab.
export const sourceSymbols = {issue: "circle-dot", pr: "git-pull-request", workItem: "list-todo", text: "text"};
// Where a run comes from: Issue #12, PR #15, a work item, or free text.
export function SourceChip({run}) {
    const kind = kindOfSource(run);
    return html`<${Chip} symbol=${sourceSymbols[kind]} title=${run.source?.title}>${kind === "text" ? t("Text")
        : html`${kind === "issue" ? t("Issue") : kind === "pr" ? t("PR") : t("Work item")} <b>${kind === "workItem" ? "" : "#"}${run.source.id}</b>`}<//>`;
}
// How a run was started: in the canvas, by an agent in its session, or with alta factory
// start without a session (a terminal, or a script of an automation).
export const originSymbols = {canvas: "mouse-pointer-click", trigger: "zap", agent: "bot", alta: "terminal"};
export function originOf(run) {
    const origin = run.origin;
    if (!origin) return null;
    if (origin.kind === "canvas") return {symbol: originSymbols.canvas, text: t("Canvas"), title: t("Started in the Factory canvas")};
    if (origin.kind === "trigger") return {symbol: originSymbols.trigger, text: t("Trigger {id}", {id: origin.id ?? ""}), title: t("Started by a rule of triggers.json, in an earlier version")};
    if (origin.kind === "agent") return {symbol: originSymbols.agent, text: t("Agent"), title: t("Started by an agent in its session")};
    return {symbol: originSymbols.alta, text: t("alta command"), title: t("Started with alta factory start, from a terminal or a script of an automation")};
}
export const OriginChip = ({run}) => {
    const origin = originOf(run);
    return origin && html`<${Chip} symbol=${origin.symbol} title=${origin.title}>${origin.text}<//>`;
};
export const when = time => new Date(time).toLocaleString(language(), {dateStyle: "short", timeStyle: "short"});
export function ago(time, now) {
    const minutes = Math.round((now - time) / 60000);
    return minutes < 1 ? t("just now") : minutes < 60 ? t("{count} min ago", {count: minutes})
        : minutes < 1440 ? t("{count} h ago", {count: Math.round(minutes / 60)}) : when(time);
}
export const lasted = (run, now) => span(at(run.createdAt), run.endedAt ? at(run.endedAt) : now);
// Who did something to a run, in words; empty where it was not kept.
export const who = by => by?.kind === "canvas" ? t("in the canvas") : by?.kind === "agent" ? t("by an agent") : by?.kind === "alta" ? t("with an alta command")
    : by?.kind === "delegated" ? t("by the delegated agent") : by?.kind === "skip" ? t("automatically (Skip)") : "";
export const verdictName = value => ({good: t("good"), acceptable: t("acceptable"), bad: t("bad")})[value] ?? value;
// How the result of a run was judged afterwards; its note and who judged it are in the title.
export const VerdictChip = ({verdict}) => html`<span className=${"ff-chip ff-verdict-" + verdict.value} title=${[verdict.note, who(verdict.by)].filter(Boolean).join(" · ")}>${verdictName(verdict.value)}</span>`;
// The marks of the bar of a run: every block of its workflow in the order of the flow, or without the workflow the
// blocks it reached. A subflow is one mark, in the most urgent state of its blocks.
export function marksOf(run, definition) {
    const latest = latestBlocks(run);
    const scoped = run.invocations != null || definition?.version >= 4;
    let ids = [...new Set(run.blocks.map(b => scoped ? b.block : b.block.split(".")[0]))];
    if (definition) {
        const view = viewOf(definition).definition;
        const depth = depthsOf(view);
        ids = view.blocks.filter(b => b.type !== "exit").map(b => b.id).sort((a, b) => depth[a] - depth[b]);
    }
    return ids.map(id => ({id, status: scoped ? invocationNode(run, id, latest[id])?.status
        : subflowState({blocks: Object.keys(latest).filter(k => k === id || k.startsWith(id + "."))}, latest)?.status}));
}
const Marks = ({marks}) => html`<div className="ff-marks" aria-hidden="true">${marks.map(mark => html`<i key=${mark.id} className=${mark.status ? "ff-mark-" + mark.status : ""} title=${mark.id}></i>`)}</div>`;
// Where a run stands in words, and the bar of its blocks.
export function Standing({run, marks}) {
    const input = invocationNeedingInput(run);
    const last = input ?? [...run.blocks].reverse().find(b => live.includes(b.status) || b.status === "failed");
    const verbs = {running: t("works"), asking: t("asks you"), waiting: t("waits for your decision"), failed: t("failed")};
    const back = sentBack(run).length;
    const note = cancelNote(run);
    const held = heldOf(run).map(b => b.block);
    return html`<div className="ff-stands" title=${note ?? undefined}>${run.status === "finished" ? html`${t("Finished")} · <b>${t("{count} steps", {count: ranHere(run.blocks).length})}</b>${back > 0
            && html` · <span className="ff-back">${back === 1 ? t("sent back once") : t("sent back {count} times", {count: back})}</span>`}`
        : run.status === "cancelled" ? html`${t("Cancelled at")} <b>${run.blocks[run.blocks.length - 1]?.block ?? "—"}</b>${note && " · “" + note + "”"}`
        : last ? html`<b>${last.block}</b> ${verbs[input?.inputStatus ?? last.status]}${last.round > 0 ? " · " + t("round {round}", {round: last.round + 1}) : ""}`
        : run.pause?.state === "paused" ? html`${t("Paused")}${held.length > 0 && html` · ${rich("holds {blocks}", {blocks: html`<b>${held.join(", ")}</b>`})}`}` : ""}</div>
        <${Marks} marks=${marks}/>`;
}
// What a person can do with a run from its row: answer, decide, retry, let it run once it is paused, or stop it.
export function RowActions({run, definition, invoke, busy, answer, decide, cancel, openInvocation}) {
    const action = actionOf(run, definition);
    if (action?.kind === "answer") return html`<${Action} intent="primary" symbol="message-square" iconSize=${13} onClick=${() => answer(run.id, action.block)} text=${t("Answer")}/>`;
    if (action?.kind === "decide") return html`<${Action} intent="primary" symbol="hand" iconSize=${13} onClick=${() => decide(run.id, action.block)} text=${t("Decide…")}/>`;
    if (action?.kind === "invocation") return html`<${Action} intent="primary" symbol="workflow" iconSize=${13}
        onClick=${() => openInvocation([action.invocation])} text=${t("Open invocation")}/>`;
    if (action?.kind === "retry") return html`<${Action} symbol="rotate-cw" iconSize=${13} disabled=${busy}
        onClick=${() => invoke("runs.retry", {runId: run.id, block: action.block, retryRound: action.round})} text=${t("Retry")}/>`;
    if (action?.kind === "unpause") return html`<${Action} intent="primary" symbol="play" iconSize=${13} disabled=${busy} data-pause="row"
        onClick=${() => invoke("runs.resume", {runId: run.id})} text=${t("Let it run")}/>`;
    if (action?.kind === "cancel") return html`<${Action} variant="minimal" symbol="square" iconSize=${12} title=${t("Cancel the run…")} aria-label=${t("Cancel the run…")} onClick=${() => cancel(run)}/>`;
    return null;
}
// The subflows of a run under its row, those inside another further in.
function SubflowRows({run, workflows, open}) {
    const labels = {answer: t("Answer"), decide: t("Decide…"), failed: t("Open invocation")};
    const verbs = {running: t("works"), asking: t("asks you"), waiting: t("waits for your decision"), failed: t("failed")};
    return run.subflows.map((subflow, index) => {
        const depth = subflow.path.length;
        const last = [...subflow.blocks].reverse().find(b => live.includes(b.status) || b.status === "failed");
        const action = subflowAction(run, subflow);
        const cost = spent(subflow.usage);
        // The lines of the tree go on past this row, at each depth where a later subflow stands beside it or one around it.
        const after = run.subflows.slice(index + 1);
        const goesOn = level => { const next = after.find(s => s.path.length <= level); return next?.path.length === level; };
        return html`<div role="row" tabIndex="0" key=${subflow.path.at(-1)} className="ff-subflow-row" data-subflow=${subflow.path.at(-1)}
            onClick=${() => open(subflow.path)} onKeyDown=${e => { if (e.key === "Enter" && e.target === e.currentTarget) open(subflow.path); }}>
            <span role="cell"><${StateTag} status=${subflow.status}/></span>
            <div role="cell" className="ff-subflow-name">${Array.from({length: depth}, (_, level) => html`<i key=${level} aria-hidden="true"
                className=${(level === depth - 1 ? "ff-branch" : "") + (goesOn(level + 1) ? " ff-goes-on" : "")}></i>`)}<b>${subflow.block}</b>${subflow.round > 0
                && html`<span className="ff-hint">${t("round {round}", {round: subflow.round + 1})}</span>`}</div>
            <div role="cell" className="ff-cell ff-c-wf"><b>${displayOf(subflow.workflow, workflows)}</b><div className="ff-mono">${subflow.workflow}</div></div>
            <div role="cell" className="ff-cell"><div className="ff-stands">${last ? html`<b>${last.block}</b> ${verbs[last.status]}${last.round > 0 ? " · " + t("round {round}", {round: last.round + 1}) : ""}`
                : subflow.port && html`<b>${subflow.port}</b>`}${subflow.before && html` · <span className="ff-back">${t("round {round}: {port}", {round: subflow.round, port: subflow.before})}</span>`}</div>
                <${Marks} marks=${subflow.blocks.map(b => ({id: b.block, status: b.status}))}/></div>
            <div role="cell" className="ff-cell ff-c-cost" title=${t("Part of the cost of the run, over all rounds")}>${cost ? html`<b>${cost}</b>` : "–"}</div>
            <div role="cell" className="ff-cell"></div>
            <div role="cell" className="ff-cell" title=${t("Over all rounds")}><div className="ff-inline">${icon("clock", 12)}${span(0, subflow.seconds * 1000)}</div></div>
            <div role="cell" className="ff-row-actions" onClick=${e => e.stopPropagation()}>${action && html`<${Action} intent=${action === "failed" ? undefined : "primary"}
                symbol=${{answer: "message-square", decide: "hand", failed: "workflow"}[action]} iconSize=${13} onClick=${() => open(subflow.path)} text=${labels[action]}/>`}</div>
        </div>`;
    });
}
export function RunRow({run, definition, workflows, now, open, openInvocation, subflows, toggle, ...acts}) {
    const flow = flowOf(run, workflows);
    const stop = e => e.stopPropagation();
    const cost = spent(usageOf(run.blocks));
    const count = run.subflows?.length ?? 0;
    // Where the subflow that needs a person has a row of its own, the action stands there.
    const below = subflows && run.subflows.some(s => subflowAction(run, s)) && actionOf(run, definition)?.kind === "invocation";
    return html`<div role="rowgroup" className="ff-run-rows"><div role="row" tabIndex="0" className="ff-row" onClick=${open} onKeyDown=${e => { if (e.key === "Enter") open(); }}>
        <span role="cell"><${StateTag} status=${runState(run)} outcome=${outcomeOf(run)}/></span>
        <div role="cell" className="ff-row-task"><b title=${run.task}>${headline(run)}</b>
            <div className="ff-sub">${count > 0 && html`<button type="button" className="ff-chip ff-subflow-toggle" aria-expanded=${subflows} onKeyDown=${stop}
                    onClick=${e => { stop(e); toggle(); }}>${icon(subflows ? "chevron-down" : "chevron-right", 12)}${count === 1 ? t("1 subflow") : t("{count} subflows", {count})}
                    ${run.subflows.map(s => html`<i key=${s.path.at(-1)} className=${"ff-mark-" + s.status} title=${s.block + ": " + t(states[s.status])}></i>`)}</button>`}<${SourceChip} run=${run}/><${OriginChip} run=${run}/>
                ${run.concurrencyKey && run.concurrencyKey !== "default" && html`<${Chip} symbol="key-round" title=${t("Concurrency key")}>${run.concurrencyKey}<//>`}
                ${run.restartOf && html`<${Chip} symbol="rotate-ccw" mono title=${t("Started in the place of run {id}, which was cancelled for it.", {id: run.restartOf})}>${t("restart of {id}", {id: run.restartOf.slice(0, 6)})}<//>`}
                <span className="ff-mono ff-hint">${run.id}</span></div></div>
        <div role="cell" className="ff-cell ff-c-wf"><b>${displayOf(flow, workflows)}</b><div className="ff-mono">${flow}</div></div>
        <div role="cell" className="ff-cell"><${Standing} run=${run} marks=${marksOf(run, definition)}/></div>
        <div role="cell" className="ff-cell ff-c-cost">${cost ? html`<b>${cost}</b>` : "–"}</div>
        <div role="cell" className="ff-cell">${run.verdict ? html`<${VerdictChip} verdict=${run.verdict}/>` : "–"}</div>
        <div role="cell" className="ff-cell">${ago(at(run.createdAt), now)}<div className="ff-inline">${icon("clock", 12)}${lasted(run, now)}</div></div>
        <div role="cell" className="ff-row-actions" onClick=${stop} onKeyDown=${stop}>${!below && html`<${RowActions} run=${run} definition=${definition} openInvocation=${openInvocation} ...${acts}/>`}</div>
    </div>${subflows && html`<${SubflowRows} run=${run} workflows=${workflows} open=${openInvocation}/>`}</div>`;
}
// All runs of the project: counts that filter, a search, and groups. A click on a run shows it on its workflow.
export function RunsOverview({runs, workflows, plans, listing, change, open, now, ...acts}) {
    const [closed, setClosed] = useState([]);
    // The runs whose subflows the person opened or closed by hand; choosing for all runs again takes that back.
    const [turned, setTurned] = useState({});
    const set = patch => change({...listing, ...patch});
    const counts = countsOf(runs, listing.workflow, workflows);
    // What narrows the list, in words: the workflow, the tile and the search.
    const tileNames = {needs: t("Need you"), running: t("Running"), failed: t("Failed"), finished: t("Finished")};
    const filtered = [listing.workflow && displayOf(listing.workflow, workflows), listing.filter !== "all" && tileNames[listing.filter],
        listing.query.trim() && "“" + listing.query.trim() + "”"].filter(Boolean);
    const groups = groupRuns(runs, listing, workflows);
    const tiles = [["needs", "ff-tile-warn", t("Need you")], ["running", "ff-tile-run", t("Running")], ["failed", "ff-tile-bad", t("Failed")],
        ["finished", "ff-tile-ok", t("Finished")], ["all", "", t("All runs")]];
    const head = html`<div className="ff-row ff-row-head" role="row">${[t("State"), t("Run"), t("Workflow"), t("Where it stands"), t("Cost"), t("Verdict"), t("Started"), ""]
        .map((label, index) => html`<span key=${index} role="columnheader" className=${index === 2 ? "ff-c-wf" : index === 4 ? "ff-c-cost" : ""}>${label}</span>`)}</div>`;
    return html`<div className="ff-runs">
        <div className="ff-tiles">${tiles.map(([filter, tone, label]) => html`<button type="button" key=${filter} className=${"ff-tile " + tone}
            aria-pressed=${listing.filter === filter} onClick=${() => set({filter})}><b>${counts[filter]}</b><span>${label}</span></button>`)}</div>
        <div className="ff-runs-tools">
            <${InputGroup} type="search" className="ff-search" value=${listing.query} placeholder=${t("Search task, issue, run id")} aria-label=${t("Search runs")}
                onChange=${e => set({query: e.target.value})}/>
            <label className="ff-tool">${t("Workflow")}<${Select} fill=${false} value=${listing.workflow} change=${value => set({workflow: value})}
                options=${[{value: "", label: t("All workflows")}, ...workflows.map(w => ({value: w.name, label: displayOf(w.name, workflows)}))]}/></label>
            <span className="ff-tool">${t("Group by")}<${Segmented} label=${t("Group by")} value=${listing.group} change=${group => set({group})}
                options=${[{value: "status", label: t("State")}, {value: "day", label: t("Day")}, {value: "source", label: t("Source")}, {value: "item", label: t("Issue / PR")},
                    {value: "workflow", label: t("Workflow")}, {value: "key", label: t("Key")}, {value: "none", label: t("None")}]}/></span>
            ${runs.some(run => run.subflows?.length > 0) && html`<span className="ff-tool">${t("Subflows")}<${Segmented} label=${t("Subflows")} value=${listing.subflows}
                change=${subflows => { setTurned({}); set({subflows}); }} options=${[{value: "all", label: t("All open")}, {value: "active", label: t("Only active")}, {value: "none", label: t("All closed")}]}/></span>`}
            <span className="ff-grow"></span>
        </div>
        ${filtered.length > 0 && html`<div className="ff-filtered" role="status">${icon("filter", 13)}<span>${t("Filtered:")} <b>${filtered.join(" · ")}</b></span>
            <span className="ff-hint">${t("{shown} of {all} runs", {shown: groups.reduce((n, g) => n + g.runs.length, 0), all: runs.length})}</span>
            <${Action} variant="minimal" symbol="x" onClick=${() => set({filter: "all", query: "", workflow: ""})} text=${t("Show all")}/></div>`}
        ${runs.length === 0 ? html`<div className="ff-runs-empty"><${NonIdealState} icon=${icon("list", 40)} description=${t("No runs yet")}/></div>`
        : groups.length === 0 ? html`<div className="ff-runs-empty"><${NonIdealState} icon=${icon("search", 40)} description=${t("No run matches")}/></div>`
        : groups.map(group => {
            const expanded = !closed.includes(group.key);
            return html`<section key=${listing.group + ":" + group.key} className="ff-group" role="table" aria-label=${group.title}>
                <button type="button" className="ff-group-head" aria-expanded=${expanded}
                    onClick=${() => setClosed(expanded ? [...closed, group.key] : closed.filter(key => key !== group.key))}>
                    ${icon(expanded ? "chevron-down" : "chevron-right", 14)}<b>${group.title}</b><span className="ff-hint">${group.runs.length}${group.hint ? " · " + group.hint : ""}</span></button>
                ${expanded && head}
                ${expanded && group.runs.map(run => {
                    const subflows = turned[run.id] ?? subflowsShown(run, listing.subflows);
                    return html`<${RunRow} key=${run.id} run=${run} definition=${plans[run.id]} workflows=${workflows} now=${now} subflows=${subflows}
                        toggle=${() => setTurned({...turned, [run.id]: !subflows})} open=${() => open(run.id)} openInvocation=${path => open(run.id, path)} ...${acts}/>`;
                })}
            </section>`;
        })}
    </div>`;
}
// The head of a run on its board: back to all runs, the run and its state, the way to the runs beside it, and what it comes from.
// What a run cost, and how it turned out: under the head of a run that has ended a person says with one click whether
// its result was good, with a few words why when they like; it is what alta factory verdict says.
function RunSummary({run, definition, invoke, busy, now}) {
    const saved = run.verdict?.note ?? "";
    const [note, setNote] = useState(saved);
    useEffect(() => setNote(saved), [run.id, run.verdict?.at]);
    const ended = run.status === "finished" || run.status === "cancelled";
    const usage = usageOf(run.blocks);
    if (!ended && !usage) return null;
    const waited = waitedOf(run, definition, now);
    const judge = value => invoke("runs.verdict", {runId: run.id, verdict: value, note: note.trim() || null});
    const changed = run.verdict && note.trim() !== saved;
    return html`<div className="ff-summary">
        ${ended && html`<b>${t("How did it turn out?")}</b>
            <span className="ff-seg" role="group" aria-label=${t("Verdict")}>${["good", "acceptable", "bad"].map(value => html`<button type="button" key=${value}
                data-value=${value} aria-pressed=${run.verdict?.value === value} disabled=${busy} onClick=${() => judge(value)}>${verdictName(value)}</button>`)}</span>
            <${InputGroup} className="ff-summary-note" value=${note} placeholder=${t("Why, in a few words (optional)")} aria-label=${t("Why, in a few words (optional)")}
                onChange=${e => setNote(e.target.value)} onKeyDown=${e => { if (e.key === "Enter" && changed) judge(run.verdict.value); }}/>
            ${changed ? html`<${Action} variant="minimal" symbol="check" disabled=${busy} onClick=${() => judge(run.verdict.value)} text=${t("Save note")}/>`
                : run.verdict ? html`<span className="ff-hint">${who(run.verdict.by)}</span>`
                : html`<span className="ff-hint">${t("A verdict is the only sign of whether a run that passed was also good.")}</span>`}`}
        <span className="ff-grow"></span>
        <span className="ff-hint ff-summary-sum">${t("Whole run:")} ${usage && html`<b>${spent(usage)}</b> · ${usage.cost != null ? tokens(usage.inputTokens + usage.outputTokens) + " " + t("tokens") + " · " : ""}`}${lasted(run, now)}${waited >= 1000
            && ", " + t("{time} of it waiting for you", {time: span(0, waited)})}</span>
    </div>`;
}
// previewing: the run is previewed as continued: the band of the preview stands in the place of the ways on, which it is.
export function RunHead({run, definition, previewing, workflows, position, count, step, back, toEditor, openLink, invoke, busy, now, restart, cancel, resume, open}) {
    const [restarting, setRestarting] = useState(false);
    useEffect(() => setRestarting(false), [run.id]);
    const active = run.status === "running" || run.status === "blocked" || run.status === "queued";
    // While the notice of a changed workflow is shown, it holds both ways on, each with what follows from it.
    const changed = run.workflowChanged && active && !previewing;
    // A run on its way whose blocks work or ask can be paused: nothing new of it begins, and it stands once they are
    // done. Its pause is requested while they work, and holds once none does; either way it can be let run again. Not
    // while it is previewed: the preview is of the run as it stands.
    const onWay = (run.status === "running" || run.status === "blocked") && !run.continuedBy && !previewing;
    const pause = onWay ? run.pause ?? null : null;
    const pausable = onWay && !run.pause && !stands(run);
    const scoped = definition?.version >= 4 && definition.blocks.some(block => block.type === "flow");
    const flow = flowOf(run, workflows);
    const kind = kindOfSource(run);
    return html`<div className="ff-detail-head">
            <${Action} variant="minimal" symbol="arrow-left" onClick=${back} text=${t("All runs")}/>
            <span className="ff-divider"></span>
            <h2 title=${run.task}>${headline(run)}</h2><${StateTag} status=${runState(run)} outcome=${outcomeOf(run)}/>
            <span className="ff-grow"></span>
            ${position >= 0 && html`<span className="ff-hint">${t("{index} of {count}", {index: position + 1, count})}</span>`}
            <${Action} variant="minimal" symbol="chevron-left" disabled=${position <= 0} title=${t("Previous run")} aria-label=${t("Previous run")} onClick=${() => step(-1)}/>
            <${Action} variant="minimal" symbol="chevron-right" disabled=${position < 0 || position >= count - 1} title=${t("Next run")} aria-label=${t("Next run")} onClick=${() => step(1)}/>
            ${run.source?.url && html`<${Action} symbol="external-link" iconSize=${13} title=${run.source.url} onClick=${() => openLink(run.source.url)}
                text=${kind === "pr" ? t("PR #{number}", {number: run.source.id}) : kind === "issue" ? t("Issue #{number}", {number: run.source.id}) : t("Open source")}/>`}
            <${Action} symbol="pencil" disabled=${!workflows.some(w => w.name === flow)} title=${workflows.some(w => w.name === flow) ? "" : t("The workflow of this run no longer exists.")}
                onClick=${() => toEditor(flow)} text=${t("Open in editor")}/>
            ${pause?.state === "requested" && html`<span className="ff-hint ff-pausing" role="status">${icon("pause", 12)}<span>${rich(pause.waitsFor.length === 1 ? "Pausing – {blocks} still works" : "Pausing – {blocks} still work",
                {blocks: html`<b>${pause.waitsFor.join(", ")}</b>`})}</span></span>`}
            ${continuable(run) && !changed && !previewing && (!scoped && stands(run)
                // A person reaches into a run that stands, with its token ready to move; a run that ended is continued by a
                // new run; while a block works or asks, neither.
                ? html`<${Action} symbol="move" iconSize=${13} data-continue="head" onClick=${() => resume(run, true)} text=${t("Manipulate…")}
                    title=${t("Move its token, or count a way back anew, and see what that does before it is applied.")}/>`
                : (!active || scoped) && html`<${Action} symbol="redo-2" iconSize=${13} data-continue="head" onClick=${() => resume(run)} text=${t("Continue…")}
                    title=${t("Go on in the worktree of this run as a new run, with the version of the workflow it started with or migrated to the workflow as it is now. Shows first what that would do.")}/>`)}
            ${pausable && html`<${Action} symbol="pause" iconSize=${13} disabled=${busy} data-pause="head" onClick=${() => invoke("runs.pause", {runId: run.id, note: null})} text=${t("Pause")}
                title=${t("Nothing new of the run begins: what works finishes, and the blocks that come next wait. Then it can be manipulated.")}/>`}
            ${pause && html`<${Action} symbol="play" iconSize=${13} disabled=${busy} data-pause="let" onClick=${() => invoke("runs.resume", {runId: run.id})} text=${t("Let it run")}
                title=${t("Lifts the pause: the blocks it holds begin.")}/>`}
            ${active && html`<${Action} symbol="square" iconSize=${12} onClick=${() => cancel(run)} text=${t("Cancel the run…")}/>`}
        </div>
        <div className="ff-detail-meta">
            <${SourceChip} run=${run}/>
            <${OriginChip} run=${run}/>
            <${Chip} symbol="workflow"><b>${displayOf(flow, workflows)}</b><//>
            <${Chip} mono>${run.id}<//>
            ${run.targetCommit && html`<${Chip} symbol="git-branch">${run.targetBranch} · ${run.targetCommit.slice(0, 10)}<//>`}
            <${Chip} symbol="clock" title=${when(at(run.createdAt))}>${ago(at(run.createdAt), now)} · ${lasted(run, now)}<//>
            ${run.concurrencyKey && html`<${Chip} symbol="key-round" title=${t("Concurrency key")}>${run.concurrencyKey}<//>`}
            ${run.restartOf && html`<${Chip} symbol="rotate-ccw" mono title=${t("Started in the place of run {id}, which was cancelled for it.", {id: run.restartOf})}>${t("restart of {id}", {id: run.restartOf.slice(0, 6)})}<//>`}
            ${run.continues && html`<button type="button" className="ff-chip-link" onClick=${() => open(run.continues)} title=${t("Goes on in the worktree of run {id}, with the workflow as it was when this run began.", {id: run.continues})}>
                <${Chip} symbol="redo-2" mono>${t("continues {id}", {id: run.continues.slice(0, 6)})}<//></button>`}
            ${run.continuedBy && html`<button type="button" className="ff-chip-link" onClick=${() => open(run.continuedBy)} title=${t("Run {id} took over the worktree of this run and goes on there.", {id: run.continuedBy})}>
                <${Chip} symbol="redo-2" mono>${t("continued by {id}", {id: run.continuedBy.slice(0, 6)})}<//></button>`}
            ${Object.entries(run.inputs ?? {}).filter(([, value]) => value).map(([name, value]) => html`<${Chip} key=${"input/" + name} symbol="text-cursor-input" mono
                title=${t("Input {name} of the run", {name})}>${name} = ${value}<//>`)}
        </div>
        <${RunSummary} run=${run} definition=${definition} invoke=${invoke} busy=${busy} now=${now}/>
        ${pause?.state === "paused" && html`<div className="ff-notices"><${Callout} compact className="ff-paused-notice"><p className="ff-inline">${icon("pause", 14)}<span>
            ${[t("Paused {when}", {when: ago(at(pause.at), now)}) + (who(pause.by) ? ", " + who(pause.by) : ""), pause.note && "“" + pause.note + "”",
                heldOf(run).length > 0 && t("holds {blocks}", {blocks: heldOf(run).map(b => b.block).join(", ")})].filter(Boolean).join(" · ")}.
            ${" " + t("It keeps its place in the line until it goes on, is manipulated or cancelled.")}</span></p><//></div>`}
        ${run.status === "queued" && html`<div className="ff-notices"><${Callout} compact intent="primary">
            ${t("Waits in line: the project runs one run at a time, and this one starts when the one on its way ends. Settings of a workflow, Runs.")}<//></div>`}
        ${changed && html`<div className="ff-notices"><${Callout} compact intent="primary">
            <p>${t("The workflow has a newer version. This run goes on with the version it started with.")}</p>
            ${!continuable(run) ? html`<p className="ff-hint">${t("This run has no worktree of its own to continue in. So it can only start again.")}</p>`
                // Migrating is a choice in the view "Manipulate", which opens as from the head, nothing chosen.
                : scoped || stands(run) ? html`<div className="ff-notice-way"><${Action} intent="primary" symbol=${scoped ? "redo-2" : "move"} iconSize=${13}
                    data-continue="notice" onClick=${() => resume(run, !scoped)} text=${scoped ? t("Continue…") : t("Manipulate…")}/>
                    <span className="ff-hint">${t("migrate there; the work in the worktree stays")}</span></div>`
                : html`<p className="ff-hint">${run.pause ? t("It can be migrated once the pause holds.") : t("Pause the run to migrate it.")}</p>`}
            <div className="ff-notice-way">${restarting
                ? html`<${Action} intent="warning" disabled=${busy} onClick=${async () => { setRestarting(false); await restart(); }} text=${t("Cancel this run and start a new one")}/>
                    <${Action} variant="minimal" onClick=${() => setRestarting(false)} text=${t("Keep the run")}/>`
                : html`<${Action} symbol="rotate-ccw" iconSize=${12} disabled=${busy} onClick=${() => setRestarting(true)} text=${t("Discard and start again…")}/>
                    <span className="ff-hint">${continuable(run) ? t("does not take over the worktree of this run") : t("the same task, with the workflow as it is now")}</span>`}</div>
        <//></div>`}`;
}
export const answeredIn = {source: "Answer in the issue", session: "Answer in the session", canvas: "Answer in the canvas"};
// What an agent of a block asked and what the person answered, and while it asks, the field for the answer. An
// answer goes to the agent's session; for a run from an issue or pull request it goes there too. A question on a card of
// the session is answered on that card, so here is the way to it.
export function Dialog({run, block, source, invoke, busy, sent, openSession}) {
    const [answer, setAnswer] = useState("");
    // A run of a service before the dialog was kept has only the open question.
    const entries = block.dialog?.length ? block.dialog : block.question ? [{question: block.question}] : [];
    if (entries.length === 0) return null;
    const send = async () => { if (await invoke("runs.answer", {runId: run.id, block: block.block, round: block.round, answer})) { setAnswer(""); sent?.(); } };
    return html`<div className="ff-qa-list">${entries.map((entry, index) => html`<div key=${index} className="ff-qa">
            <div className="ff-q"><span className="ff-label">${t("Question")}</span><div className="ff-md"><${Markdown} source=${entry.question}/></div></div>
            ${entry.answer != null && html`<div className="ff-a"><span className="ff-label">${t(entry.answeredIn === "source" && source?.kind === "pr" ? "Answer in the pull request" : answeredIn[entry.answeredIn] ?? "Answer in the session")}</span>
                ${entry.answer ? html`<div className="ff-md"><${Markdown} source=${entry.answer}/></div>` : html`<p className="ff-hint">${t("Marked as answered without a comment.")}</p>`}</div>`}
        </div>`)}
        ${asksOnCard(block) ? html`<div className="ff-answer ff-foot">
            <div className="ff-actions"><${Action} intent="primary" symbol="message-square" onClick=${() => openSession(block.session)} text=${t("Answer on the card")}/></div>
        </div>` : block.status === "asking" && html`<div className="ff-answer ff-foot">
            <${TextArea} fill className="ff-prose" value=${answer} placeholder=${t("Your answer")} aria-label=${t("Your answer")} onChange=${e => setAnswer(e.target.value)}/>
            ${block.questionUrl && html`<p className="ff-hint">${t("The answer also goes to {source} as a comment, and the label {tag} is removed.",
                {source: (source?.kind === "pr" ? t("pull request") : t("issue")) + " #" + (source?.id ?? ""), tag: run.questionTag || "needs-info"})}</p>`}
            <div className="ff-actions"><${Action} intent="primary" symbol="send" disabled=${busy || !answer.trim()} onClick=${send} text=${t("Send answer")}/></div>
        </div>`}
    </div>`;
}
// What a round carried over from the run before is, wherever it is shown: carried, the id its block had when that was
// another (a person gave the result to the block it is now), the run that made it when that is not the run this one
// continues (after two continues), and what the preview said of it when it was carried.
// open: goes to a run; without it the run is named.
export function CarriedMarks({run, block, open}) {
    if (!block.carriedFrom) return null;
    const made = block.carriedFrom;
    return html`<p className="ff-carried-marks"><${Chip} symbol="redo-2" title=${t("Carried over from run {id}: a result of that run, as this run's own.", {id: made})}>${t("carried")}<//>
        ${block.carriedWas && html`<span className="ff-hint" title=${t("Made by the block {block}, whose id changed since: the result was given to this block when the run was continued.", {block: block.carriedWas})}>${rich("was {block}", {block: html`<span className="ff-mono">${block.carriedWas}</span>`})}</span>`}
        ${made !== run.continues && html`<span className="ff-hint">${rich("made in run {id}", {id: open
            ? html`<button type="button" className="ff-link ff-mono" title=${made} onClick=${() => open(made)}>${made.slice(0, 6)}</button>` : html`<span className="ff-mono">${made.slice(0, 6)}</span>`})}</span>`}
        ${block.carriedChanged && html`<span className="ff-hint">${t("its block was changed since, or is given other values")}</span>`}
        ${block.carriedUnconfirmed && html`<span className="ff-hint">${t("a later round of its block did not end as done; a merge does not take it as a passed check")}</span>`}</p>`;
}
// Markdown of a result with its pictures. The files of the run have a picture of its repository also before the tag its
// address names is there; of any other picture the text shows its words.
function ResultMarkdown({run, source, invoke}) {
    const [found, setFound] = useState({});
    const parts = partsOf(source);
    const addresses = [...new Set(parts.map(part => part.address).filter(Boolean))].join("\n");
    useEffect(() => {
        let current = true;
        setFound({});
        for (const name of addresses ? addresses.split("\n") : [])
            invoke("runs.picture", {runId: run.id, name}, false).then(data => { if (current && data) setFound(known => ({...known, [name]: data})); }, () => {});
        return () => { current = false; };
    }, [run.id, addresses]);
    return html`<div className="ff-md">${drawn(parts, found).map((part, index) => part.src
        ? html`<img key=${index} src=${part.src} alt=${part.alt}/>` : html`<${Markdown} key=${index} source=${part.text}/>`)}</div>`;
}
// One result the workflow shows for the decision, in full. What is not there is said, never left out.
function Shown({run, entry, output, invoke}) {
    const {name, block, field, row} = entry;
    const {missing, sections} = output ? shownSections(output.text, field) : {missing: false, sections: null};
    return html`<div className="ff-basis ff-shown" data-shown=${name}><span className="ff-label">${field ? block + " · " + field : block}</span>
        ${row && html`<${CarriedMarks} run=${run} block=${row}/>`}
        ${row?.status !== "done" || missing ? html`<${Callout} compact intent="warning">${t("There is no current result here. Check why before you decide.")}<//>`
            : !sections ? html`<${Spinner} size=${16}/>`
            : sections.length === 0 ? html`<p className="ff-hint">${t("Empty: the block noted nothing here.")}</p>`
            : sections.map((part, index) => html`<div key=${index}>${part.title && html`<h4>${part.title}</h4>`}
                ${part.kind === "markdown" ? html`<${ResultMarkdown} run=${run} source=${part.content} invoke=${invoke}/>` : html`<${Code} code=${part.content} language=${part.language}/>`}</div>`)}
        ${output?.shortened && html`<p className="ff-hint">${t("The output is shortened.")}</p>`}</div>`;
}
// A result in one line, to open: where its block stands, in its latest round.
function ResultRow({run, block, row, type, output}) {
    const checks = checksOf(output?.text, type);
    return html`<details className="ff-result-row" data-result=${block}><summary><b className="ff-mono">${block}</b>
            ${row ? html`<${StateTag} status=${row.status} round>${row.port ? " → " + row.port : ""}<//>` : html`<${Tag} minimal round intent="warning">${t("did not run")}<//>`}
            ${row?.round > 0 && html`<span className="ff-hint">${t("Round {round}", {round: row.round + 1})}</span>`}</summary>
        ${row && html`<${CarriedMarks} run=${run} block=${row}/>`}
        ${checks ? html`<${ChecksResult} result=${checks} shortened=${output.shortened}/>` : output ? html`<${Output} text=${output.text} shortened=${output.shortened} type=${type}/>`
            : html`<p className="ff-hint">${row?.status === "done" ? t("Loading…") : t("No output")}</p>`}</details>`;
}
// What a person decides at a wait block: its text, what the workflow shows for it (shows) or the outputs of the blocks
// that lead to it, a note for the blocks that follow, and its ports, each with what follows from it.
export function Decision({run, block, definition, invoke, busy, decided}) {
    const [note, setNote] = useState("");
    const [outputs, setOutputs] = useState({});
    const [showBasis, setShowBasis] = useState(false);
    const spec = definition?.blocks.find(b => b.id === block.block);
    const {shown, results} = basisOf(run, definition, block.block);
    const keyOf = row => row.block + "#" + row.round;
    const rows = [...new Map([...shown, ...results].filter(({row}) => row?.status === "done").map(({row}) => [keyOf(row), row])).values()];
    useEffect(() => {
        rows.forEach(async row => {
            const output = await invoke("runs.output", {runId: run.id, block: row.block, round: row.round}, false);
            if (output) setOutputs(current => ({...current, [keyOf(row)]: output}));
        });
    }, [run.id, rows.map(keyOf).join(",")]);
    const outputOf = row => row ? outputs[keyOf(row)] : null;
    const ports = definition ? portsOf(block.block, definition) : [];
    const decide = async port => { if (await invoke("runs.decide", {runId: run.id, block: block.block, round: block.round, port, note: note || null})) decided?.(); };
    // With a brief, the outputs it was written from are folded; without one they are what the person decides on.
    const summing = manualSummary(spec, escalationOf(run, block));
    const folded = summing && !showBasis;
    const button = (port, index) => html`<${Action} key=${port} intent=${index === 0 ? "primary" : "none"} disabled=${busy} onClick=${() => decide(port)} text=${port}/>`;
    return html`<div className="ff-decision">
        ${spec?.prompt && html`<div className="ff-md ff-ask"><${Markdown} source=${withInputs(spec.prompt, run)}/></div>`}
        ${summing && block.brief ? html`<div className="ff-brief"><span className="ff-label">${t("What it is about")}</span><div className="ff-md"><${Markdown} source=${block.brief}/></div></div>`
            : summing && !block.reason && html`<p className="ff-hint ff-inline"><${Spinner} size=${12}/>${t("An agent sums up what the decision is about…")}</p>`}
        ${shown.length > 0 ? html`
            <div className="ff-basis ff-results"><span className="ff-label">${t("Results so far")}</span>
                ${results.map(({block: id, row}) => html`<${ResultRow} key=${id} run=${run} block=${id} row=${row} output=${outputOf(row)}
                    type=${definition.blocks.find(b => b.id === id)?.type}/>`)}</div>
            ${shown.map(entry => html`<${Shown} key=${entry.name} run=${run} entry=${entry} output=${outputOf(entry.row)} invoke=${invoke}/>`)}`
        : html`
            ${summing && results.length > 0 && html`<${Action} variant="minimal" symbol=${showBasis ? "chevron-down" : "chevron-right"} iconSize=${12} onClick=${() => setShowBasis(!showBasis)}
                text=${t("The outputs it is based on: {blocks}", {blocks: results.map(result => result.block).join(", ")})}/>`}
            ${!folded && results.map(({block: id, row}) => html`<div key=${id} className="ff-basis"><span className="ff-label">${t("From {block}", {block: id})}</span>
                <${CarriedMarks} run=${run} block=${row}/>
                ${outputOf(row) ? html`<${Output} text=${outputOf(row).text} shortened=${outputOf(row).shortened}/>` : html`<${Spinner} size=${16}/>`}</div>`)}`}
        <div className="ff-foot"><${Field} label=${t("Note for the blocks that follow")}><${Text} value=${note} change=${setNote}/><//>
            ${ports.some(port => spec?.portDescriptions?.[port]) ? html`<div className="ff-choices">${ports.map((port, index) => html`<div key=${port}>${button(port, index)}
                <span>${withInputs(spec.portDescriptions[port], run)}</span></div>`)}</div>`
            : html`<div className="ff-actions">${ports.map(button)}</div>`}</div>
    </div>`;
}
// One step of a run to read in full, in a large dialog over the canvas like the one that starts a run: what its agent
// asked and was answered, its result or the output of its command, or what a person decides there, with the answer
// field or the decision at its foot. The arrows go to the step before or after it. Not aria-modal: CodeAlta holds every
// tab of the window while a modal dialog is open.
// Where the root workflow goes on after failed checks. An invocation may exit instead of taking this path.
function ChecksFollowup({failed, run, block, definition}) {
    if (!failed || block.carriedFrom) return null;
    // Where fail leads to a block, that block runs again with the output; to the end, the run simply ends.
    const back = definition?.connections.find(c => c.from === block.block && c.port === "fail");
    const to = back?.to;
    const next = to && to !== END ? to : null;
    if (!next) return null;
    // The round these checks started, when it ran already; else the one that comes.
    const started = run.blocks.find(b => b.block === next && b.cause?.block === block.block && b.cause?.round === block.round);
    const round = started ? started.round + 1 : Math.max(-1, ...run.blocks.filter(b => b.block === next).map(b => b.round)) + 2;
    return html`<div className="ff-info">${icon("undo-2", 14)}<span>${limitsReturns(definition)
            ? rich("{block} runs again, round {round}, with the output of {check}.", {block: html`<b>${next}</b>`, round: String(round), check: html`<b>${failed}</b>`})
            : rich("{block} runs again, round {round}, with the output of {check}. The run stops when a block reaches the round limit ({limit}).",
                {block: html`<b>${next}</b>`, round: String(round), check: html`<b>${failed}</b>`, limit: String(definition?.maxRounds || 3)})}
            ${limitsReturns(definition) && returnLimit(definition, back) > 0 && " " + t("The run stops when these checks have sent the work back {limit} times.", {limit: returnLimit(definition, back)})}</span></div>`;
}
function StepReason({run, block, compact}) {
    const escalation = escalationOf(run, block);
    const reason = said(block.reason ?? escalation?.detail);
    if (!escalation && !reason) return null;
    return html`<p className=${"ff-reason" + (compact ? " ff-step-line" : "")} title=${reason}>
        ${escalation && html`<b>${block.status === "waiting" ? t("Escalated: only a person can decide now.") : t("Escalated to a person.")}</b> `}${reason}</p>`;
}
export function StepView({run, block, definition, invoke, busy, failure, close, go, openSession, openLink, open}) {
    const box = useRef(null);
    useDialog(box);
    const [output, setOutput] = useState(null);
    const spec = definition?.blocks.find(b => b.id === block.block);
    // What the output is of: the block that made the round, which for one carried over may be another type than now.
    const type = roundType(block, definition);
    // A Quality gates block keeps what its checks found also when its fail leads nowhere and it failed.
    const gates = type === "checks";
    const checks = checksOf(output?.text, type);
    useEffect(() => {
        setOutput(null);
        if (block.status === "done" || (gates || type === "merge") && block.status === "failed")
            invoke("runs.output", {runId: run.id, block: block.block, round: block.round}, false).then(result => setOutput(result));
    }, [run.id, block.block, block.round, block.status]);
    const source = run.source && run.source.kind !== "text" ? run.source : null;
    // The steps as the Steps tab lists them, the newest first.
    const order = [...run.blocks].reverse();
    const place = order.findIndex(b => b.block === block.block && b.round === block.round);
    const neighbour = delta => order[place + delta] && go(order[place + delta]);
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section ref=${box} className="ff-dialog ff-stepview" role="dialog" aria-label=${block.block} onKeyDown=${e => { if (e.key === "Escape") close(); }}>
        <header className="ff-stepview-head">
            <div className="ff-stepview-title"><h2>${block.block}</h2><${StateTag} status=${block.status} round>${block.port && type !== "end" ? " → " + block.port : ""}<//>
                ${spec?.use && html`<${Chip} symbol="bot" title=${t("The version of the preset this run started with")}>${t("Preset {name}", {name: spec.use})}${spec.useVersion ? " · " + spec.useVersion : ""}<//>`}
                <span className="ff-hint">${headline(run)}${block.round > 0 ? " · " + t("Round {round}", {round: block.round + 1}) : ""}</span></div>
            <div className="ff-actions">
                ${block.questionUrl && html`<${Action} variant="minimal" symbol="external-link" iconSize=${13} title=${block.questionUrl} onClick=${() => openLink(block.questionUrl)}
                    text=${t(source?.kind === "pr" ? "Question in pull request #{number}" : "Question in issue #{number}", {number: source?.id ?? ""})}/>`}
                ${block.session && html`<${Action} variant="minimal" symbol="message-square" iconSize=${13} title=${t("The whole conversation of the agent")}
                    onClick=${() => openSession(block.session)} text=${t("View in session")}/>`}
                <${Action} variant="minimal" symbol="chevron-up" disabled=${place <= 0} title=${t("Newer step")} aria-label=${t("Newer step")} onClick=${() => neighbour(-1)}/>
                <${Action} variant="minimal" symbol="chevron-down" disabled=${place < 0 || place >= order.length - 1} title=${t("Older step")} aria-label=${t("Older step")} onClick=${() => neighbour(1)}/>
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></div>
        </header>
        <div className="ff-stepview-body"><div className="ff-reading">
            <${CarriedMarks} run=${run} block=${block} open=${open}/>
            ${heldText(block) && html`<p className="ff-hint">${heldText(block)}</p>`}
            <${StepReason} run=${run} block=${block}/>
            <${Dialog} key=${"q/" + run.id + "/" + block.block + "/" + block.round} run=${run} block=${block} source=${source} invoke=${invoke} busy=${busy} sent=${close} openSession=${openSession}/>
            ${block.status === "waiting" && (definition
                ? html`<${Decision} key=${"d/" + run.id + "/" + block.block + "/" + block.round} run=${run} block=${block} definition=${definition} invoke=${invoke} busy=${busy} decided=${close}/>`
                : html`<p className="ff-hint ff-inline"><${Spinner} size=${12}/>${t("The decision is being read…")}</p>`)}
            ${failure && html`<${Callout} compact intent="danger" role="alert" style=${{marginTop: 12}}>${failure}<//>`}
            ${gates && (block.status === "done" || block.status === "failed") && output?.text ? checks
                ? html`<${ChecksResult} result=${checks} shortened=${output.shortened}><${ChecksFollowup} failed=${checks.failed} run=${run} block=${block} definition=${definition}/><//>`
                : html`<${PlainOutput} text=${output.text}/>`
                : (block.status === "done" || type === "merge" && block.status === "failed") && (output ? html`<${Output} text=${output.text} shortened=${output.shortened} type=${type}/>` : html`<${Spinner} size=${20}/>`)}
            ${block.status === "failed" && (type !== "flow" || block.notRun &&
                !run.invocations?.some(i => i.block === block.block && i.round === block.round)) && html`<div className="ff-foot"><div className="ff-actions"><${Action} symbol="rotate-cw" iconSize=${13} disabled=${busy}
                title=${t("Goes on from the failure: what the block did before, such as a comment it posted, is not done again.")}
                onClick=${async () => { if (await invoke("runs.retry", {runId: run.id, block: block.block, retryRound: block.round})) close(); }} text=${t("Retry")}/>
                ${!block.notRun && html`<${Action} variant="minimal" symbol="skip-back" iconSize=${13} disabled=${busy}
                title=${t("Runs every step of the block again, also those that had a result.")}
                onClick=${async () => { if (await invoke("runs.retry", {runId: run.id, block: block.block, fromStart: true, retryRound: block.round})) close(); }} text=${t("Run again from the start")}/>`}</div></div>`}
        </div></div>
    </section>`;
}
// What a round a pause held says: it waits for the run to go on, or it never began, as the run ended before.
const heldText = block => block.status === "paused" ? t("Held by the pause: it begins when the run goes on.")
    : block.neverBegan ? t("Never began: the pause held it until the run ended.") : null;
// What the card of a step says in one or two lines, and the button that opens it to read.
export function stepLine(block, type, mode) {
    if (type === "wait" && mode === "agent" && block.status === "running") return {line: t("An agent is choosing a port."), action: null};
    const open = block.dialog?.findLast?.(entry => entry.answer == null)?.question ?? block.question;
    if (block.status === "asking") return {line: open ?? t("asks you something"), action: t("Answer…"), symbol: "message-square", primary: true};
    if (block.status === "waiting") return {line: t("waits for your decision"), action: t("Decide…"), symbol: "hand", primary: true};
    if (block.status === "done") return {line: null, action: type === "agent" || type === "wait" ? t("Read") : t("Show output"), symbol: type === "agent" ? "book-open" : "file-output"};
    if (block.status === "failed") return {line: null, action: t("Details"), symbol: "file-output"};
    return {line: null, action: null};
}
// What the agents of a round of a block cost, in one line: the models, the turns and the tokens; the rest is in the title.
const usageLine = usage => [usage.models?.join(", "), usage.turns === 1 ? t("1 turn") : t("{count} turns", {count: usage.turns}),
    t("{input} in, {output} out", {input: tokens(usage.inputTokens), output: tokens(usage.outputTokens)})].filter(Boolean).join(" · ");
const usageTitle = usage => t("Tokens read from the cache: {cached} · for reasoning: {reasoning} · tool calls: {calls} · prompt of the Factory: {chars} characters",
    {cached: tokens(usage.cachedInputTokens ?? 0), reasoning: tokens(usage.reasoningTokens ?? 0), calls: usage.toolCalls ?? 0, chars: tokens(usage.promptChars ?? 0)});
// The colour of something that happened to a run: what failed is red, what a person had to do amber.
// When a checkpoint was taken, as its kind says it.
const checkpointKinds = {manual: "kept by hand", wait: "when a person was asked", continue: "handed over"};
const eventTone = event => event.kind === "failed" ? "bad" : event.kind === "round-limit" || event.kind === "retry" || event.kind === "cancel" || event.kind === "returns-reset" || event.kind === "pause" || event.kind === "escalate" ? "warn"
    : event.kind === "verdict" ? {good: "ok", acceptable: "warn", bad: "bad"}[event.detail] ?? "ok"
    : event.kind === "finish" ? {failed: "bad", stopped: "warn"}[event.detail] ?? "ok" : event.kind === "decide" ? "ok" : "run";
// Something that happened to a run, in a sentence.
function eventLine(event, run) {
    const block = html`<b>${event.block}</b>`;
    const round = event.round > 0 ? " · " + t("round {round}", {round: event.round + 1}) : "";
    const by = who(event.by) && ", " + who(event.by);
    switch (event.kind) {
        case "start": return html`${t("Started")}${originOf(run) && " · " + originOf(run).text}`;
        case "restart": return rich("In the place of run {id}", {id: html`<span className="ff-mono">${event.detail}</span>`});
        case "failed": return html`${rich("{block} failed", {block})}${round}${event.detail && ": " + said(event.detail)}`;
        case "round-limit": return html`${rich("{block} reached the limit of its workflow and did not run", {block})}${round}`;
        case "retry": return html`${rich(event.detail.fromStart ? "Retry of {block} from the start" : "Retry of {block}", {block})}${by}`;
        case "escalate": return html`${rich("Escalated {block} to a person", {block})}${round}${event.detail && ": " + said(event.detail)}`;
        case "decide": return html`${rich("Decided {port} at {block}", {port: html`<b>${event.detail}</b>`, block})}${round}${by}`;
        case "pause": return html`${t("Paused")}${by}${event.detail && ": “" + event.detail + "”"}`;
        case "resume": return html`${t("Pause lifted")}${by}`;
        case "cancel": {
            const {restart, note} = cancelOf(event);
            return html`${t("Cancelled")}${by}${restart ? ", " + t("to start again with the workflow as it is now") : note && ": “" + note + "”"}`;
        }
        case "verdict": return html`${rich("Verdict {value}", {value: html`<b>${verdictName(event.detail)}</b>`})}${by}`;
        case "checkpoint": return html`${rich("Checkpoint {number}", {number: html`<b>#${event.detail.number}</b>`})} · ${t(checkpointKinds[event.detail.kind] ?? "kept by hand")} · ${t(checkpointStates[event.detail.state ?? "complete"] ?? event.detail.state)}${by}`;
        case "continue": return event.detail.to
            ? html`${rich("Continued by run {id}", {id: html`<span className="ff-mono">${event.detail.to}</span>`})}${by}`
            : html`${rich("Continues run {id}", {id: html`<span className="ff-mono">${event.detail.from}</span>`})}${event.detail.migrated ? " · " + t("migrated") : ""}`;
        case "returns-reset": return html`${rich("The ways back of {port} count anew", {port: html`<b>${event.block}.${event.detail.port}</b>`})}${by}`;
        case "finish": return html`${t("Finished")}${outcomes[event.detail] && " · " + t(outcomes[event.detail])}`;
        default: return event.kind;
    }
}
// The run beside its board: its steps as a timeline, its details, what happened to it, and the completion report.
export function RunPanel({run, definition, workflows, invoke, busy, back, view, reading, now, highlight, openSession, open,
    invocations = [], openInvocation, closeInvocation}) {
    const [tab, setTab] = useState("steps");
    const [report, setReport] = useState(null);
    const [deleting, setDeleting] = useState(false);
    const [rootStop, setRootStop] = useState(null);
    const [rootMerges, setRootMerges] = useState(null);
    const list = useRef(null);
    useEffect(() => { setReport(null); setTab("steps"); setDeleting(false); setRootStop(null); setRootMerges(null); }, [run.id]);
    useEffect(() => { if (highlight) setTab("steps"); }, [highlight]);
    useEffect(() => {
        if (tab === "report" && run.status === "finished" && !report) invoke("runs.report", {runId: run.id}, false).then(result => setReport(result));
    }, [tab, run.id, run.status]);
    useEffect(() => { list.current?.querySelector(".ff-hl")?.scrollIntoView({block: "nearest"}); }, [highlight, tab]);
    if (invocations.length > 0) return html`<${InvocationPanel} key=${run.id + "/" + invocations.at(-1)} run=${run} invocation=${invocations.at(-1)}
        open=${openInvocation} back=${closeInvocation} busy=${busy} invoke=${invoke} openSession=${openSession}/>`;
    const source = run.source && run.source.kind !== "text" ? run.source : null;
    const state = runState(run);
    const outcome = outcomeOf(run);
    // The step a click on the board points at: the newest of the block, or of the blocks of a subflow.
    const pointed = highlight ? [...run.blocks].reverse().find(b => b.block === highlight || run.invocations == null && b.block.startsWith(highlight + ".")) : null;
    const flow = flowOf(run, workflows);
    const ways = sentBack(run);

    // A step of the timeline; one carried over from the run this one continues says so, and when the preview said its
    // block was changed since or a later round of it failed.
    const stepCard = block => {
        const key = block.block + "#" + block.round;
        const attempts = block.carriedFrom ? [] : run.invocations?.filter(i => i.block === block.block && i.round === block.round) ?? [];
        const {line, action, symbol, primary} = stepLine(block, roundType(block, definition), definition?.blocks.find(b => b.id === block.block)?.decisionMode);
        const time = block.status === "cancelled" || block.status === "paused" ? "" : block.endedAt ? t("took {time}", {time: span(at(block.startedAt), at(block.endedAt))}) : block.status === "failed" ? "" : t("for {time}", {time: span(at(block.startedAt), now)});
        return html`<div key=${key} className=${"ff-tl ff-" + block.status + (block === pointed ? " ff-hl" : "") + (key === reading ? " ff-reading-now" : "")}>
            <section className="alta-card bp6-card ff-step">
            <header><strong title=${block.block}>${block.block}</strong><${StateTag} status=${invocationNode(run, block.block, block)?.status ?? block.status} round>${block.port && roundType(block, definition) !== "end" ? " → " + block.port : ""}<//></header>
            <${CarriedMarks} run=${run} block=${block} open=${open}/>
            <p className="ff-hint">${[block.round > 0 ? t("Round {round}", {round: block.round + 1}) : "", time,
                decisionOf(run, block) && t("decided {where}", {where: who(decisionOf(run, block).by) || t("somewhere else")})].filter(Boolean).join(" · ")}</p>
            ${block.usage && html`<p className="ff-hint" title=${usageTitle(block.usage)}><b className="ff-cost">${spent(block.usage)}</b> · ${usageLine(block.usage)}</p>`}
            ${block.invocation && html`<p className="ff-hint">${measureLine(block.invocation)}</p>`}
            ${ways.includes(block) && block.cause && html`<p className="ff-hint ff-inline ff-back">${icon("undo-2", 12)}<span>${rich("Came back from {block} · {port}",
                {block: html`<b>${block.cause.block}</b>`, port: block.cause.port})}</span></p>`}
            ${(block.problem || block.fault || block.reasons) && html`<p className="ff-said">${block.problem && html`<b>${t("Problem:")}</b> ${block.problem} `}${block.fault
                && html`<span className=${"ff-chip ff-fault-" + block.fault} title=${t("Where the fault lay, as the block said it")}>${t("Fault: {where}", {where: faultName(block.fault)})}</span>`}${block.reasons?.map((reason, index) => html`<span key=${index} className=${"ff-chip ff-why-" + reason.why}
                    title=${t("Why the work came back, as the agent that sent it judged it")}>${whyName(reason.why)}${reason.criterion ? " · " + reason.criterion : ""}</span> `)}</p>`}
            ${line && html`<p className="ff-step-line">${line}</p>`}
            ${heldText(block) && html`<p className="ff-hint ff-step-line">${heldText(block)}</p>`}
            <${StepReason} run=${run} block=${block} compact/>
            ${(attempts.length || action || block.status === "failed" || block.session) && html`<div className="ff-actions" style=${{marginTop: 8}}>
                <${Attempts} attempts=${attempts} open=${openInvocation}/>
                ${action && html`<${Action} intent=${primary ? "primary" : "none"} variant=${primary ? undefined : "minimal"} symbol=${symbol} iconSize=${13}
                    onClick=${() => view(block)} text=${action}/>`}
                ${block.session && html`<${Action} variant="minimal" symbol="message-square" iconSize=${13} title=${t("The whole conversation of the agent")}
                    onClick=${() => openSession(block.session)} text=${t("Open session")}/>`}
                ${block.status === "failed" && attempts.length === 0 && (roundType(block, definition) !== "flow" || block.notRun) &&
                    html`<${Action} symbol="rotate-cw" iconSize=${13} disabled=${busy}
                        onClick=${() => invoke("runs.retry", {runId: run.id, block: block.block, retryRound: block.round})} text=${t("Retry")}/>`}
            </div>`}
            </section></div>`;
    };
    const carried = run.blocks.filter(b => b.carriedFrom);

    const steps = html`
        ${run.error && html`<p className="ff-reason" style=${{marginBottom: 8}}>${said(run.error)}</p>`}
        <${Callout} compact className="ff-now" intent=${outcome ? outcomeIntents[outcome] : intents[state] ?? "none"} icon=${null} title=${t("Now")}>
            ${run.status === "finished" ? html`<p>${icon(outcome === "failed" ? "circle-x" : outcome === "stopped" ? "circle-slash" : "circle-check", 14)}${t("Finished after {time}", {time: lasted(run, now)})}${outcome ? " · " + t(outcomes[outcome]) : ""}</p>`
            : run.status === "cancelled" ? html`<p>${icon("circle-slash", 14)}${t("Cancelled after {time}", {time: lasted(run, now)})}</p>`
            : html`${run.pause && html`<p>${icon("pause", 14)}<span className="ff-now-text">${run.pause.state === "paused" ? t("Paused: no block works.") : t("Pausing: nothing new begins once the blocks that work are done.")}</span></p>`}
                ${run.blocks.filter(block => live.includes(block.status) || block.status === "failed" || block.status === "paused").map(block => html`<p key=${block.block + "#" + block.round}>
                ${block.status === "running" ? html`<${Spinner} size=${12}/>` : icon(block.status === "failed" ? "circle-x" : block.status === "paused" ? "circle-pause" : "circle-help", 14)}
                <b>${block.block}</b> ${block.status === "running" ? t("works for {time}", {time: span(at(block.startedAt), now)})
                    : block.status === "asking" ? t("asks you something") : block.status === "waiting" ? t("waits for your decision")
                    : block.status === "paused" ? t("is held") : t("has failed")}
                ${block.round > 0 ? " · " + t("round {round}", {round: block.round + 1}) : ""}</p>`)}`}
        <//>
        ${run.stopReviewPending && html`<div className="ff-actions">
            <${Action} disabled=${busy} text=${t("Preview stop review")}
                onClick=${async () => { const result = await invoke("runs.stop.preview", {runId: run.id}, false); if (result) setRootStop(result); }}/>
        </div>`}
        ${run.stopReviewPending && rootStop && html`<${Callout} compact title=${t("Stop review")}>
            ${rootStop.unsettledChildren.length > 0 && html`<p>${t("Review unfinished child stops first.")}</p>`}
            ${rootStop.unsettledChildren.map(id => html`<${Action} key=${id} variant="minimal" symbol="workflow" text=${id} onClick=${() => openInvocation(id)}/>`)}
            <ul>${rootStop.openCalls.map(call => html`<li key=${call}><code>${call}</code></li>`)}</ul>
            <${Action} disabled=${busy || rootStop.unsettledChildren.length > 0} text=${t("Review in CodeAlta")}
                onClick=${async () => { if (await invoke("runs.stop.review", {runId: run.id})) setRootStop(null); }}/>
            <${Action} variant="minimal" text=${t("Close")} onClick=${() => setRootStop(null)}/>
        <//>`}
        ${["blocked", "cancelled"].includes(run.status) && run.blocks.some(block => !block.carriedFrom && roundType(block, definition) === "merge") && html`
            <div className="ff-actions"><${Action} disabled=${busy} text=${t("Review uncertain merges")}
                onClick=${async () => setRootMerges(await invoke("runs.merge.list", {runId: run.id}, false))}/></div>`}
        ${rootMerges?.length === 0 && html`<p className="ff-hint">${t("No uncertain root merge.")}</p>`}
        <${MergeReviews} items=${rootMerges} busy=${busy} review=${async (mergeCall, mergeApplied) => {
            if (await invoke("runs.merge.review", {runId: run.id, mergeCall, mergeApplied}))
                setRootMerges(await invoke("runs.merge.list", {runId: run.id}, false));
        }}/>
        <h3>${t("Steps, the newest first")}</h3>
        <div className="ff-timeline" ref=${list}>${[...ranHere(run.blocks)].reverse().map(stepCard)}
            ${carried.length > 0 && html`<p className="ff-carried-divider">${rich("Carried over from run {id}", {id: html`<button type="button"
                className="ff-link ff-mono" onClick=${() => open(run.continues)} title=${run.continues}>${run.continues?.slice(0, 6)}</button>`})}</p>`}
            ${[...carried].reverse().map(stepCard)}</div>`;


    const fact = (label, value) => value && html`<div className="ff-fact"><span>${label}</span><div>${value}</div></div>`;
    const details = html`
        ${fact(t("Task"), html`<p className="ff-prose-text">${run.task}</p>`)}
        ${fact(t("Source"), html`<${SourceChip} run=${run}/>${source?.title ? " " + source.title : ""}`)}
        ${fact(t("Outcome"), run.status === "finished" && outcomes[run.outcome] && html`<${Tag} minimal round intent=${outcomeIntents[run.outcome]}>${t(outcomes[run.outcome])}<//>`)}
        ${fact(t("Inputs"), Object.keys(run.inputs ?? {}).length > 0 && html`<div className="ff-mono">${Object.entries(run.inputs).map(([name, value]) => html`<div key=${name}>${name} = ${value || html`<span className="ff-hint">—</span>`}</div>`)}</div>`)}
        ${fact(t("Started by"), originOf(run) && html`<span title=${originOf(run).title}>${originOf(run).text}</span>
            ${run.origin.kind === "agent" && run.origin.id && html` <${Action} variant="minimal" symbol="message-square" iconSize=${13} onClick=${() => openSession(run.origin.id)} text=${t("Open session")}/>`}`)}
        ${fact(t("Workflow"), html`${displayOf(flow, workflows)} <span className="ff-hint">· ${t("version of the run")}</span>`)}
        ${fact(t("Base"), run.targetCommit && html`<span className="ff-mono">${run.targetBranch} · ${run.targetCommit.slice(0, 10)}</span>`)}
        ${fact(t("Concurrency key"), run.concurrencyKey && html`<span className="ff-mono">${run.concurrencyKey}</span>`)}
        ${fact(t("Worktree"), run.worktree && html`<span className="ff-mono">${run.worktree}</span>
            ${run.continuedBy && html`<div className="ff-hint">${t("Handed over to run {id}: this run worked here, and no longer owns it.", {id: run.continuedBy})}</div>`}`)}
        ${fact(t("Checkpoints"), (run.checkpoints ?? []).length > 0 && html`<div>${run.checkpoints.map(kept => html`<div key=${kept.number} className="ff-checkpoint">
            <${Tag} minimal round intent=${kept.state === "complete" ? "success" : kept.state === "incomplete" ? "warning" : kept.state === "failed" ? "danger" : "none"}>${t(checkpointStates[kept.state] ?? kept.state)}<//>
            <b>#${kept.number}</b> · ${t(checkpointKinds[kept.kind] ?? kept.kind)}${kept.label ? " · " + kept.label : ""} · ${when(at(kept.at))}
            ${kept.afterBlock && html` <span className="ff-hint">· ${t("after {block}", {block: kept.afterBlock})}</span>`}
            ${kept.problem && html`<div className="ff-reason">${said(kept.problem)}</div>`}
            ${kept.repos.map(repo => html`<div key=${repo.name} className="ff-hint ff-mono">${repo.name ? repo.name + " · " : ""}${repo.ref} · ${changedFiles(repo.files)}
                ${repo.gaps.length > 0 && html`<div>${t("Not kept:")} ${repo.gaps.map(gap => gap.path).join(", ")}</div>`}</div>`)}</div>`)}</div>`)}
        ${continuable(run) && html`<div className="ff-actions"><${Action} symbol="bookmark-plus" disabled=${busy} onClick=${() => invoke("runs.checkpoint", {runId: run.id})} text=${t("Keep a checkpoint")}
            title=${t("Keeps the files of the worktree as they are now, in git under a reference of the Factory: in no branch, and nothing in the worktree changes.")}/></div>`}
        ${fact(t("Repositories"), (run.repos ?? []).length > 0 && html`<div className="ff-mono">${run.repos.map(repo => html`<div key=${repo.name}>
            <b>${repo.name}</b> · ${repo.targetBranch ?? html`<span className="ff-hint">${t("default branch")}</span>`}${repo.targetCommit ? " · " + repo.targetCommit.slice(0, 10) : ""}
            <div className="ff-hint">${repo.directory}${repo.worktree ? " → " + repo.worktree : ""}</div></div>`)}</div>`)}
        ${fact(t("Started"), when(at(run.createdAt)))}
        ${fact(t("Run"), html`<span className="ff-mono">${run.id}</span>`)}
        ${(run.status === "finished" || run.status === "cancelled") && html`<div className="ff-actions" style=${{marginTop: 16}}>
            ${worktreesOf(run).length > 0 && html`<${Action} symbol="folder-minus" disabled=${busy} onClick=${() => invoke("runs.cleanup", {runId: run.id})}
                text=${worktreesOf(run).length === 1 ? t("Remove worktree") : t("Remove {count} worktrees", {count: worktreesOf(run).length})}/>`}
            ${deleting
                ? html`<${Action} symbol="trash-2" intent="danger" disabled=${busy} title=${t("The run and its history go; its worktree, its sessions and its branch stay.")}
                        onClick=${async () => { if (await invoke("runs.delete", {runId: run.id})) back(); }} text=${t("Delete the run and its history")}/>
                    <${Action} variant="minimal" symbol="x" title=${t("Keep it")} aria-label=${t("Keep it")} onClick=${() => setDeleting(false)}/>`
                : html`<${Action} symbol="trash-2" variant="minimal" intent="danger" disabled=${busy} onClick=${() => setDeleting(true)} text=${t("Delete run")}/>`}
        </div>`}`;

    const first = at(run.createdAt);
    // The time of a day; with the day for what happened on another day than the start.
    const clock = time => new Date(time).toDateString() === new Date(first).toDateString() ? new Date(time).toLocaleTimeString(language(), {timeStyle: "medium"}) : when(time);
    const events = html`<p className="ff-hint">${t("What happened to the run besides the results of its blocks, the oldest first.")}</p>
        <div className="ff-events">${happenings(run).map((event, index) => html`<div key=${index} className=${"ff-event ff-event-" + eventTone(event)}>
            <time title=${when(at(event.at))}>${clock(at(event.at))}</time><i aria-hidden="true"></i><span>${eventLine(event, run)}</span></div>`)}</div>`;

    const reportView = run.status !== "finished" ? html`<p className="ff-hint">${t("The report is written when the run is finished.")}</p>`
        : !report ? html`<${Spinner} size=${20}/>`
        : html`<section className="alta-card bp6-card ff-step ff-report"><strong>${report.title}</strong>
            ${report.sections.map((section, index) => html`<div key=${index}><h3>${said(section.heading)}</h3>
                ${section.lines.length === 1 ? html`<p>${section.lines[0]}</p>` : html`<ul>${section.lines.map((line, at) => html`<li key=${at}>${line}</li>`)}</ul>`}</div>`)}
            <h3>${t("As Markdown, to copy")}</h3><${Code} code=${reportMarkdown(report)} language="markdown"/></section>`;

    return html`<aside className="ff-panel ff-run-panel">
        <div className="ff-tabs" role="tablist">${[["steps", t("Steps")], ["details", t("Details")], ["events", t("Events")], ["report", t("Report")]].map(([key, label]) => html`<button type="button"
            role="tab" key=${key} id=${"ff-tab-" + key} data-value=${key} aria-selected=${tab === key} aria-controls="ff-tab-panel" tabIndex=${tab === key ? 0 : -1}
            onKeyDown=${e => arrowTo(e, ["steps", "details", "events", "report"], tab, setTab)} onClick=${() => setTab(key)}>${label}</button>`)}</div>
        <div id="ff-tab-panel" role="tabpanel" aria-labelledby=${"ff-tab-" + tab}>${tab === "steps" ? steps : tab === "details" ? details : tab === "events" ? events : reportView}</div>
    </aside>`;
}
