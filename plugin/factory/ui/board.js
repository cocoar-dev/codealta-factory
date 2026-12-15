// The board: a block and a line of the graph, their details, and the legend.
import {t} from "./i18n.js";
import {MIN_CARD, END, ERROR, START, pathOf, tagOf} from "./graph.js";
import {useEffect, useRef} from "react";
import {NodeResizer, BaseEdge, EdgeLabelRenderer, Handle, useUpdateNodeInternals} from "@xyflow/react";
import {html} from "codealta";
import {icon} from "./controls.js";
import {cardIcon, cardTone, colors, names, outcomes, StateTag} from "./catalog.js";
import {pointAlong, pointBefore, rideOf} from "./tokens.js";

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
    // peek: opens a subflow of a run over the board. tokens: those of the run at its input side, which came by none of
    // the connections of the board: {key, state, text}; a screen reader hears them from the block (told).
    // told: what the tokens at the block say, those on its lines too, for a screen reader, which reads the block.
    // change: in a preview of continuing a run, new or changed in the workflow it continues with, as the preview says it.
    const {type, label, detail, outputs, tier, join, status, faulty, run, open = [], tip, connectFrom, pending, peek, tokens = [], told, change} = data;
    const {fixed, appearance, description, resume} = data;
    const compact = fixed && fixed.height < 84;
    const lines = fixed ? Math.max(1, Math.floor((fixed.height - (run || outputs.length ? 92 : 66)) / 16)) : 1;
    const terminal = id === START || id === END;
    const updateNode = useUpdateNodeInternals();
    const handles = data.handles.map(handle => ({...handle, open: !handle.target && open.includes(handle.id)}));
    const handleTitle = handle => {
        if (!handle.target && data.portHints?.[handle.id]) return data.portHints[handle.id];
        const label = handle.target ? t("Input") : handle.id;
        return data.menu && !handle.open && handle.id !== "in-left" ? label + "\n" + t("Drag this handle to another side or block.") : label;
    };
    const geometry = JSON.stringify(handles);
    const entry = handles.find(handle => handle.target) ?? {side: "left", offset: null};
    useEffect(() => { updateNode(id); }, [id, geometry, updateNode]);
    const classes = ["ff-node", "ff-" + cardTone(data), fixed && "ff-sized", fixed && run && fixed.height < 116 && "ff-short-run",
        Object.hasOwn(colors, appearance?.color) && "ff-tinted", terminal && "ff-terminal", type === "flow" && "ff-stack",
        selected && "selected", faulty && "faulty", status && "ff-" + status, run && !run.reached && "ff-idle", run?.carried && "ff-carried", change && "ff-change-" + change];
    return html`<div className=${classes.filter(Boolean).join(" ")}
        title=${[changes[change] && t(changes[change]), run && !run.reached && t("Not reached yet"), run?.carried && t("Carried over from the run this one continues"),
            run?.was && t("Made by the block {block}, whose id changed since: the result was given to this block when the run was continued.", {block: run.was}), description, compact && t(names[type])].filter(Boolean).join("\n") || undefined}>
        ${!terminal && selected && data.menu && html`<${NodeResizer} minWidth=${MIN_CARD.width} minHeight=${MIN_CARD.height} color="var(--tone)"/>`}
        ${faulty && html`<span className="ff-fault" title=${faulty}>!</span>`}
        ${peek && html`<button type="button" className="ff-peek nodrag nopan" title=${t("Show the subflow")} aria-label=${t("Show the subflow")}
            onClick=${e => { e.stopPropagation(); peek(); }}>${icon("search", 13)}</button>`}
        ${resume && html`<button type="button" className="ff-resume nodrag nopan" data-continue="block" title=${t("Go on in the worktree of this run from this block, as a new run. Shows first what that would do.")}
            onClick=${e => { e.stopPropagation(); resume(); }}>${icon("redo-2", 12)}${t("Continue from here…")}</button>`}
        ${tokens.map((token, index) => html`<span key=${token.key} className=${"ff-token-node ff-token-" + token.state + (token.place != null ? " ff-token-movable nodrag nopan" : "")
            + (token.dragged ? " ff-token-dragged" : "")} aria-hidden="true" title=${token.text} data-place=${token.place ?? undefined} style=${tokenBeside(entry, index)}></span>`)}
        ${told && html`<span className="ff-sr-only">${told}</span>`}
        ${status === "asking" && html`<span className="ff-badge ff-ask" title=${t("The agent asks something in its session")}>?</span>`}
        <div className="ff-node-row"><span className="ff-symbol">${icon(cardIcon(data), 17)}</span>
            <div><strong title=${id}>${terminal ? t(names[type]) : label?.trim() || id}</strong>
                ${!terminal && !compact && html`<small>${t(names[type])}${tier && " · " + tier}</small>`}</div>
            ${join && html`<span className="ff-join" title=${t("Waits for all incoming branches")}>${icon("merge", 13)}</span>`}</div>
        ${!compact && (description?.trim() ? html`<small className="ff-description" style=${{WebkitLineClamp: lines}}>${description}</small>` : html`<${Detail} detail=${detail}/>`)}
        ${!terminal && !run && (!fixed || fixed.height >= 108) && outputs.length > 0 && html`<div className="ff-outputs">
            ${outputs.map(([port, kind]) => html`<span key=${port} className=${"ff-output-" + kind} title=${port}>${port}</span>`)}</div>`}
        ${(status || run?.round > 0 || run?.passed || change) && html`<div className="ff-node-state">
            ${change && html`<span className=${"ff-change-tag ff-change-tag-" + change}>${t(change === "new" ? "new" : "changed")}</span>`}
            ${status && html`<${StateTag} status=${status}>${run?.port ? " → " + run.port : ""}${run?.block ? " · " + run.block : ""}${run?.since ? " · " + run.since : ""}<//>`}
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
// Where a token sits beside the input of a block, one after the other along its side.
const tokenBeside = (entry, index) => {
    const along = entry.offset == null ? `calc(50% + ${index * 18}px)` : entry.offset + index * 18;
    return entry.side === "top" ? {top: -17, left: along} : entry.side === "bottom" ? {top: "calc(100% + 17px)", left: along}
        : entry.side === "right" ? {left: "calc(100% + 17px)", top: along} : {left: -17, top: along};
};
export const types = {block: Block};
// How far back from the end of its line a token sits, clear of the arrow, and how far the next one on the same line.
const TOKEN_BACK = 27, TOKEN_GAP = 18;
// A token a preview put behind a block, at the port of that block, where its connection begins, over every line and
// counter; the block tells of it. Grabbed as the token it is.
const PortToken = ({token, at: [x, y]}) => html`<span className=${"ff-token-node ff-token-port ff-token-" + token.state + (token.place != null ? " ff-token-movable" : "")
    + (token.dragged ? " ff-token-dragged" : "") + (token.faulty ? " ff-token-faulty" : "")} aria-hidden="true" title=${token.text} data-place=${token.place ?? undefined}
    style=${{transform: `translate(-50%, -50%) translate(${x}px, ${y}px)`}}></span>`;
// A token on a line: when it is new there it rides once along the line to its place, unless motion is reduced. Where a
// token put behind a block arrives after crossing is a faint mark, a dashed ring that is no token (faint).
function LineToken({token, points, back}) {
    const dot = useRef(null);
    const [x, y] = pointBefore(points, back);
    useEffect(() => {
        if (!token.ride || !dot.current?.animate || globalThis.matchMedia?.("(prefers-reduced-motion: reduce)").matches) return;
        dot.current.animate(rideOf(points, back), {duration: 700, easing: "ease-in-out"});
    }, []);
    return html`<g ref=${dot} className=${"ff-token ff-token-" + token.state + (token.place != null ? " ff-token-movable" : "") + (token.dragged ? " ff-token-dragged" : "") + (token.faint ? " ff-token-faint" : "") + (token.faulty ? " ff-token-faulty" : "")}
        aria-hidden="true" data-place=${token.place ?? undefined}><title>${token.text}</title>
        <circle className="ff-token-halo" cx=${x} cy=${y} r="7.5"/><circle cx=${x} cy=${y} r="7.5"/></g>`;
}
// A point a token can be put at, while it is moved: {name, title, asked, faulty, over, armed}. The end of a line is a ring
// before its arrowhead; its beginning a diamond on the port of the block it leaves, where the line begins, once for the
// port. Both lie over every line and counter. A point a token is asked at stands for that place of the list as its token does, also where
// the service draws no token, as at a place it refuses: it is dragged and taken away as the token. The keyboard and a
// screen reader put tokens by the list "Go on at", which does the same: the point is for the pointer.
function Point({point, start = false, at: [x, y]}) {
    const classes = ["ff-point", start ? "ff-point-start" : "ff-point-end", "nodrag", "nopan", point.asked && "ff-point-asked", point.faulty && "ff-point-faulty",
        point.over && "ff-point-over", point.armed && "ff-point-armed"];
    return html`<span className=${classes.filter(Boolean).join(" ")} data-point=${point.name} data-place=${point.asked ? point.name : undefined} aria-hidden="true" title=${point.title}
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
// tokens: those of the run that came by this line: {key, state, text, ride, place, dragged, faint, faulty}; points: its end
// and its beginning while a token is moved, each null where it has none; atPort: the token a preview put behind the block
// this line leaves, on the line that has the point of that port; counters: its counters, as the service counts them.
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
        ${data.tokens?.map((token, index) => html`<${LineToken} key=${token.key} token=${token} points=${points} back=${TOKEN_BACK + index * TOKEN_GAP}/>`)}
        ${(data.points?.end || data.points?.start || data.atPort || data.counters?.length > 0) && html`<${EdgeLabelRenderer}>
            ${data.counters?.map((counter, index) => html`<${Counter} key=${counter.key} counter=${counter} at=${pointAlong(points, .4, index * 22)}/>`)}
            ${data.points?.end && html`<${Point} point=${data.points.end} at=${pointBefore(points, TOKEN_BACK)}/>`}
            ${data.points?.start && html`<${Point} point=${data.points.start} start=${true} at=${points[0]}/>`}
            ${data.atPort && html`<${PortToken} token=${data.atPort} at=${points[0]}/>`}<//>`}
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
    return {text: line(block.prompt) || t("A person decides")};
}
