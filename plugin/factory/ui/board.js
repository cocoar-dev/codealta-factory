// The board: a block and a line of the graph, their details, and the legend.
import {t} from "./i18n.js";
import {MIN_CARD, END, ERROR, START, pathOf, skipPortOf, tagOf} from "./graph.js";
import {useEffect} from "react";
import {NodeResizer, BaseEdge, EdgeLabelRenderer, Handle, useUpdateNodeInternals} from "@xyflow/react";
import {html} from "codealta";
import {icon} from "./controls.js";
import {cardIcon, cardTone, colors, names, outcomes, StateTag} from "./catalog.js";
import {pointAlong, pointBefore} from "./tokens.js";

const attachmentHint = () => t("Drag a line to reshape it. Right-click to reset.");

// Where a handle sits along its side, as the routes placed it.
export const offsetOf = handle => handle.side === "top" || handle.side === "bottom" ? {left: handle.offset} : {top: handle.offset};
// What the second line of a block says: its preset, its task, its command, the labels it changes, its comment.
export function Detail({detail}) {
    if (detail.labels) return html`<small className="ff-detail ff-lbls" title=${[...detail.labels.add.map(l => "+" + l), ...detail.labels.remove.map(l => "−" + l)].join(" ")}>
        ${detail.labels.add.map(l => html`<span key=${"+" + l} className="ff-lbl ff-lbl-add">+${l}</span>`)}${detail.labels.remove.map(l => html`<span key=${"-" + l} className="ff-lbl ff-lbl-rem">−${l}</span>`)}
        ${detail.labels.add.length + detail.labels.remove.length === 0 && t("No label yet")}</small>`;
    if (detail.tool) return html`<small className="ff-detail ff-mono" title=${detail.tool + " " + detail.text}><b className="ff-tool">${detail.tool}</b> ${detail.text}</small>`;
    if (detail.ran) return html`<small className="ff-detail ff-gate-run" title=${detail.text}>
        ${detail.ran.passed > 0 && html`<span className="ff-gr ff-gr-ok">${icon("circle-check", 11)}${detail.ran.passed}</span>`}
        ${detail.ran.failed.map(name => html`<span key=${name} className="ff-gr ff-gr-bad">${icon("circle-x", 11)}${name}</span>`)}
        ${detail.ran.skipped > 0 && html`<span className="ff-gr ff-gr-skip">${icon("circle-minus", 11)}${detail.ran.skipped}</span>`}</small>`;
    if (detail.gate) return html`<small className="ff-detail" title=${detail.text}><span className="ff-pre">${detail.gate}</span><em className=${detail.mono ? "ff-mono" : ""}>${detail.text}</em></small>`;
    if (detail.comment) return html`<small className="ff-detail" title=${detail.text}>${detail.marker && html`<span className="ff-pre">${detail.marker}</span>`}<em className="ff-mono">${detail.text}</em></small>`;
    if (detail.preset != null) return html`<small className="ff-detail" title=${t("Preset {name}", {name: detail.preset})}>
        <span className="ff-pre">${t("Preset")}</span><em>${detail.preset}</em>${detail.extra && html`<span className="ff-plus" title=${t("The workflow adds instructions")}>+</span>`}</small>`;
    return html`<small className=${"ff-detail" + (detail.mono ? " ff-mono" : "") + (detail.missing ? " ff-missing" : "")} title=${detail.text}>${detail.text}</small>`;
}
export function Block({id, data, selected}) {
    // run: where the block stands in the run that is shown: {reached, port, round, since, carried, was, passed}; absent in the editor.
    // carried: its latest round was carried over from the run this one continues, not run here; was: the id of the block
    // that made it, when that was another; passed: the token of a run that continues passed it on its way, without a result.
    // resume: continues the run from this block, offered on the block selected in a run that can be continued.
    // handles: the inputs and ports with their side and place, as the routes have them; open: the ports that lead nowhere.
    // tip: how to connect, beside the first port that leads nowhere; connectFrom: starts a connection by a click.
    // peek: opens a subflow of a run over the board. told: what the masses at the block say, before and behind it too,
    // as its title and for a screen reader, which reads the block; enclosed: a mass is round it, and it has no glow of its own.
    // change: in a preview of continuing a run, new or changed in the workflow it continues with, as the preview says it.
    const {type, label, detail, outputs, tier, join, status, faulty, run, open = [], tip, connectFrom, pending, peek, told, enclosed, change} = data;
    const {fixed, appearance, description, resume} = data;
    const compact = fixed && fixed.height < 84;
    const lines = fixed ? Math.max(1, Math.floor((fixed.height - (run || outputs.length ? 92 : 66)) / 16)) : 1;
    const terminal = id === START || id === END;
    // Use the existing detail line, or the subtitle of a compact card. No extra row or change to the handles.
    const mode = detail.mode === "skip" ? t("Skip") + " → " + (detail.port || "?")
        : detail.mode === "agent" ? (run?.escalated || status === "waiting" ? t("Agent → Manual") : t("Agent")) : null;
    const badge = mode && html`<b className=${"ff-mode ff-mode-" + detail.mode} title=${mode}>${mode}</b>`;
    const updateNode = useUpdateNodeInternals();
    const handles = data.handles.map(handle => ({...handle, open: !handle.target && open.includes(handle.id)}));
    const handleTitle = handle => {
        if (!handle.target && data.portHints?.[handle.id]) return data.portHints[handle.id];
        const label = handle.target ? t("Input") : handle.id;
        return data.menu && !handle.open && handle.id !== "in-left" ? label + "\n" + t("Drag this handle to another side or block.") : label;
    };
    const geometry = JSON.stringify(handles);
    useEffect(() => { updateNode(id); }, [id, geometry, updateNode]);
    const classes = ["ff-node", "ff-" + cardTone(data), fixed && "ff-sized", fixed && run && fixed.height < 116 && "ff-short-run",
        Object.hasOwn(colors, appearance?.color) && "ff-tinted", terminal && "ff-terminal", type === "flow" && "ff-stack",
        selected && "selected", faulty && "faulty", status && "ff-" + status, run && !run.reached && "ff-idle", run?.carried && "ff-carried", enclosed && "ff-enclosed", change && "ff-change-" + change];
    return html`<div className=${classes.filter(Boolean).join(" ")}
        title=${[changes[change] && t(changes[change]), run && !run.reached && t("Not reached yet"), run?.carried && t("Carried over from the run this one continues"),
            run?.was && t("Made by the block {block}, whose id changed since: the result was given to this block when the run was continued.", {block: run.was}), told, description, compact && t(names[type])].filter(Boolean).join("\n") || undefined}>
        ${!terminal && selected && data.menu && html`<${NodeResizer} minWidth=${MIN_CARD.width} minHeight=${MIN_CARD.height} color="var(--tone)"/>`}
        ${faulty && html`<span className="ff-fault" title=${faulty}>!</span>`}
        ${peek && html`<button type="button" className="ff-peek nodrag nopan" title=${t("Show the subflow")} aria-label=${t("Show the subflow")}
            onClick=${e => { e.stopPropagation(); peek(); }}>${icon("search", 13)}</button>`}
        ${resume && html`<button type="button" className="ff-resume nodrag nopan" data-continue="block" title=${t("Go on in the worktree of this run from this block, as a new run. Shows first what that would do.")}
            onClick=${e => { e.stopPropagation(); resume(); }}>${icon("redo-2", 12)}${t("Continue from here…")}</button>`}
        ${told && html`<span className="ff-sr-only">${told}</span>`}
        ${status === "asking" && html`<span className="ff-badge ff-ask" title=${t("The agent asks something in its session")}>?</span>`}
        <div className="ff-node-row"><span className="ff-symbol">${icon(cardIcon(data), 17)}</span>
            <div><strong title=${id}>${terminal ? t(names[type]) : label?.trim() || id}</strong>
                ${compact && badge}
                ${!terminal && !compact && html`<small>${t(names[type])}${detail.mode !== "skip" && tier && " · " + tier}</small>`}</div>
            ${join && html`<span className="ff-join" title=${t("Waits for all incoming branches")}>${icon("merge", 13)}</span>`}</div>
        ${!compact && (badge ? html`<small className="ff-detail">${badge}${(description || detail.text) && html`<em title=${description || detail.text}>${description || detail.text}</em>`}</small>`
            : description?.trim() ? html`<small className="ff-description" style=${{WebkitLineClamp: lines}}>${description}</small>` : html`<${Detail} detail=${detail}/>`)}
        ${!terminal && !run && (!fixed || fixed.height >= 108) && outputs.length > 0 && html`<div className="ff-outputs">
            ${outputs.map(([port, kind]) => html`<span key=${port} className=${"ff-output-" + kind} title=${port}>${port}</span>`)}</div>`}
        ${(status || run?.round > 0 || run?.passed || change) && html`<div className="ff-node-state">
            ${change && html`<span className=${"ff-change-tag ff-change-tag-" + change}>${t(change === "new" ? "new" : "changed")}</span>`}
            ${status && html`<${StateTag} status=${status} round>${run?.port ? " → " + run.port : ""}${run?.block ? " · " + run.block : ""}${run?.since ? " · " + run.since : ""}<//>`}
            ${run?.carried && html`<span className="ff-carried-tag">${t("carried")}</span>`}
            ${run?.was && html`<span className="ff-carried-tag">${t("was {block}", {block: run.was})}</span>`}
            ${run?.passed && html`<span className="ff-carried-tag">${t("passed without a result")}</span>`}
            ${run?.round > 0 && html`<span className="ff-round">${t("Round {round}", {round: run.round + 1})}</span>`}</div>`}
        ${handles.map(handle => html`<${Handle} key=${handle.id} id=${handle.id} type=${handle.target ? "target" : "source"} position=${handle.side}
            onContextMenu=${e => data.menu?.(e, handle)}
            className=${handle.open ? "ff-open" : undefined} title=${handleTitle(handle)} style=${offsetOf(handle)}/>`)}
        ${handles.filter(handle => handle.open).map((handle, index) => html`<span key=${"stub-" + handle.id} className=${"ff-stub ff-stub-" + handle.side}
            style=${offsetOf(handle)}><i></i>
            <button type="button" className="ff-ptag ff-ptag-open nodrag nopan" aria-pressed=${pending === handle.id}
                title=${t("Connect {port}: click a block, or drag from here onto it", {port: handle.id})}
                onClick=${e => { e.stopPropagation(); connectFrom?.(handle.id); }}>${icon("plus", 11)}${handle.id} · ${t("connect")}
                ${tip && index === 0 && html`<span className="ff-tip" role="note">${t("Drag from a port onto a block, or click the port and then the block. The inspector connects it too.")}</span>`}</button></span>`)}
    </div>`;
}
// What a block of a preview is in the workflow it continues with, said in its title.
const changes = {new: "New in the workflow it continues with", changed: "Changed in the workflow it continues with"};
export const types = {block: Block};
// How far back from the end of its line the point before a block sits, clear of the arrow.
const POINT_BACK = 27;
// A point a token can be put at, while it is moved: {name, title, asked, faulty, over, armed}. The end of a line is a ring
// before its arrowhead; its beginning a diamond on the port of the block it leaves, where the line begins, once for the
// port. Both lie over every line, mass and counter. A point a token is asked at stands for that place of the list as its
// mass does, also where the service draws no token, as at a place it refuses: it is dragged and taken away as the mass.
// The keyboard and a screen reader put tokens by the list "Go on at", which does the same: the point is for the pointer.
// edge: the key of the connection it lies on, which a token held near the end of it reaches out from.
function Point({point, edge, start = false, at: [x, y]}) {
    const classes = ["ff-point", start ? "ff-point-start" : "ff-point-end", "nodrag", "nopan", point.asked && "ff-point-asked", point.faulty && "ff-point-faulty",
        point.over && "ff-point-over", point.armed && "ff-point-armed"];
    return html`<span className=${classes.filter(Boolean).join(" ")} data-point=${point.name} data-edge=${edge} data-place=${point.asked ? point.name : undefined} aria-hidden="true" title=${point.title}
        style=${{transform: `translate(-50%, -50%) translate(${x}px, ${y}px)`}}><i></i></span>`;
}
// The counter of a line, as the service counts it, a little before its middle from where it leaves, so that two lines
// side by side the other way show theirs apart: a button that opens what can be done with it (counter.panel, made by the
// canvas), which Escape closes again. index: its place among the counters of a line drawn for several.
function Counter({counter, at: [x, y]}) {
    const classes = ["ff-counter", counter.full && "ff-counter-full", counter.over && "ff-counter-over", counter.reset && "ff-counter-reset", counter.open && "ff-open"];
    return html`<div className="ff-counter-at nodrag nopan" style=${{transform: `translate(-50%, -50%) translate(${x}px, ${y}px)`}}>
        <button type="button" className=${classes.filter(Boolean).join(" ")} aria-expanded=${counter.open} aria-label=${counter.label} title=${counter.label}
            onClick=${e => { e.stopPropagation(); counter.toggle(); }}>${icon(counter.reset ? "rotate-ccw" : "undo-2", 10)}${counter.text}</button>
        ${counter.panel && html`<div className="ff-popover ff-counter-panel" role="group" aria-label=${counter.label}
            onKeyDown=${e => { if (e.key === "Escape") { e.stopPropagation(); counter.toggle(); } }}>${counter.panel}</div>`}</div>`;
}
// The block names its outputs; the line stays clear even on short connections.
// points: its end and its beginning while a token is moved, each null where it has none; counters: its counters, as the
// service counts them. The masses of its tokens are drawn by the board (mass.js).
export function Line({id, markerEnd, style, data}) {
    const {points} = data.route;
    const grip = data.grip;
    if (points.length < 2) return null;
    const [x, y] = data.tag ? tagOf(points) : [0, 0];
    return html`<${BaseEdge} id=${id} path=${pathOf(points)} markerEnd=${markerEnd} style=${style} interactionWidth=${16}/>
        ${grip && html`<g className="ff-line-tools" pointerEvents="none">
            ${grip.guides?.map((v, k) => v != null && html`<line key=${k} x1=${k ? -10000 : v} x2=${k ? 10000 : v}
                y1=${k ? v : -10000} y2=${k ? v : 10000}/>`)}
            <g transform=${"translate(" + grip.point.join(" ") + ") scale(" + 1 / grip.zoom + ")"}>
                ${grip.kind === "segment" ? html`<rect x="-9" y="-3" width="18" height="6" rx="3" transform=${grip.axis ? "" : "rotate(90)"}/>`
                    : html`<circle r="5"/>`}
            </g>
        </g>`}
        ${(data.points?.end || data.points?.start || data.counters?.length > 0) && html`<${EdgeLabelRenderer}>
            ${data.counters?.map((counter, index) => html`<${Counter} key=${counter.key} counter=${counter} at=${pointAlong(points, .4, index * 22)}/>`)}
            ${data.points?.end && html`<${Point} point=${data.points.end} edge=${id} at=${pointBefore(points, POINT_BACK)}/>`}
            ${data.points?.start && html`<${Point} point=${data.points.start} edge=${id} start=${true} at=${points[0]}/>`}<//>`}
        ${data.tag && html`<${EdgeLabelRenderer}><span className=${"ff-ptag" + (data.tag === ERROR ? " ff-ptag-error" : data.route.back ? " ff-ptag-back" : "")}
            style=${{transform: `translate(-50%, -50%) translate(${x}px, ${y}px)`, opacity: style?.opacity}}>${data.route.back && icon("undo-2", 11)}${data.tag}</span><//>`}`;
}
export const lines = {line: Line};
// The legend of the board.
export const Legend = () => html`<div className="ff-legend" aria-label=${t("Legend")}>
    <span><svg viewBox="0 0 26 8" aria-hidden="true"><path d="M1 4h24" className="ff-l-next"/></svg>${t("next step")}</span>
    <span><svg viewBox="0 0 26 8" aria-hidden="true"><path d="M1 4h24" className="ff-l-back"/></svg>${t("loops back")}</span>
    <span><svg viewBox="0 0 26 8" aria-hidden="true"><path d="M1 4h24" className="ff-l-error"/></svg>${t("on failure")}</span>
    <span><svg viewBox="0 0 26 8" aria-hidden="true"><path d="M1 4h24" className="ff-l-open"/></svg>${t("not connected")}</span>
    <span>${icon("merge", 13)}${t("waits for all")}</span>
    <span>${t("two lines from one port run both at once")}</span>
    <span className="ff-attach-hint">${attachmentHint()}</span></div>`;
// What the second line of a block says. preset: the name of the preset it uses; extra: the workflow adds instructions.
// ran: the output of a Quality gates block in the run shown, when it has one.
export function detailOf(id, definition, ran = null) {
    if (id === START) return {text: t("Entry")};
    if (id === END) return {text: t("Finish")};
    const block = definition.blocks.find(b => b.id === id);
    const line = text => text?.replace(/\s+/g, " ").trim();
    if (block.type === "flow") return {text: block.flow ? "↳ " + block.flow : t("Choose a workflow")};
    if (block.type === "exit") return {text: t("Exit of the subflow")};
    if (block.type === "end") return {gate: t("Outcome"), text: t(outcomes[block.outcome ?? "success"] ?? block.outcome)};
    if (block.use) return block.preset === null ? {text: t("No preset {name}", {name: block.use}), missing: true} : {preset: block.preset?.displayName ?? block.use, extra: !!block.prompt?.trim()};
    if (block.type === "agent") return {text: line(block.prompt) || t("No task yet")};
    if (block.type === "script") return {text: block.file, mono: true};
    if (block.type === "command") return block.command ? {text: block.command, mono: true} : {text: t("Choose a command")};
    if (block.type === "labels") return {labels: {add: block.add ?? [], remove: block.remove ?? []}};
    if (block.type === "comment") return {comment: true, marker: block.marker, text: line(block.body) || t("No text yet")};
    if (block.type === "git" || block.type === "github") return {tool: block.type === "git" ? "git" : "gh", text: block.args || "…"};
    if (block.type === "merge") return {tool: "gh", text: "pr merge " + (block.pullRequest || "…") + (block.method && block.method !== "merge" ? " --" + block.method : "")};
    if (block.type === "checks") {
        const checks = block.checks ?? [];
        if (ran?.checks) return {text: ran.summary, ran: {passed: ran.checks.filter(c => c.status === "pass").length,
            failed: ran.checks.filter(c => c.status === "fail").map(c => c.name), skipped: ran.checks.filter(c => c.status === "skip").length}};
        return checks.length === 1 ? {gate: t("Gate"), text: checks[0].command || "…", mono: true}
            : {gate: t("{count} checks", {count: checks.length}), text: checks.map(c => c.name).join(" · ")};
    }
    if (block.decisionMode === "skip") return {mode: "skip", port: skipPortOf(block)};
    if (block.decisionMode === "agent") return {mode: "agent", text: line(block.prompt)};
    return {text: line(block.prompt) || t("A person decides")};
}
