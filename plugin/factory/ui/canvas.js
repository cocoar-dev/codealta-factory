import {language, said, t, watchLanguage} from "./i18n.js";
import {END, START, addBlock, briefingOf, checksParagraph, commandOf, loopsOf, runValues, connect, copyOf, depthsOf, detach, disconnect, withPresets, edgeKey, emptyWorkflow, extract, incoming, latestBlocks, layoutOf, openPorts, paste, pathOf, placeAfter, pointsOf, portsOf, problemsOf, removeBlock, renameBlock, routesOf, subflowState, tagOf, updateBlock, updateWorkflow, validId, viewOf, arrange} from "./graph.js";
import {Fragment, useEffect, useMemo, useRef, useState, useSyncExternalStore} from "react";
import {Button, Callout, HTMLSelect, InputGroup, NonIdealState, Spinner, Switch, Tag, TextArea} from "@blueprintjs/core";
import {Background, BaseEdge, Controls, EdgeLabelRenderer, Handle, MarkerType, ReactFlow, useUpdateNodeInternals} from "@xyflow/react";
import {Code, Icon, Markdown, html, useAlta, useRpc, useTheme, useVisible} from "codealta";
import {styles, themeVars} from "./styles.js";
import {formOf, ruleOf} from "./triggers.js";
import {sectionsOf} from "./outputs.js";
import {actionOf, at, countsOf, displayOf, flowOf, groupRuns, headline, kindOfSource, runState} from "./runs.js";

const names = {agent:"Agent",script:"Script",command:"Command line",wait:"Wait",start:"Start",end:"End",flow:"Subflow",exit:"Exit",labels:"Labels",comment:"Comment",git:"Git",github:"GitHub CLI",checks:"Quality gates"};
// What a block of a type is, in the palette, and what it does, under the head of the inspector.
const hints = {agent:"With a task of your own",script:"TypeScript or JavaScript",command:"Exit code 0 passes, else fail",wait:"A person chooses the port",flow:"Runs another workflow",exit:"Ends a subflow",
    labels:"Add or remove labels",comment:"Post Markdown",git:"git with arguments of your own",github:"gh with arguments of your own",
    checks:"Checks the work in order; the first that fails stops"};
const does = {agent:"Gives its own task to an agent; the agent chooses one of the ports in its result.",script:"Runs a script of this workflow, TypeScript or JavaScript; its result names the port.",
    command:"Runs a command line in the worktree of the run, or in the project without one.",wait:"Waits until a person chooses one of its ports.",flow:"Runs another workflow of the project; its exits are the ports of this block.",
    exit:"Ends this workflow as a subflow; its id is the port of the subflow block.",start:"Where every run begins: it hands the task to the first block.",end:"A run that reaches it is finished.",
    labels:"Changes the labels of the issue or pull request of the run, on GitHub, with your sign-in.",comment:"Posts a comment on the issue or pull request of the run, on GitHub, with your sign-in.",
    git:"Runs git in the worktree of the run. Exit code 0 passes, else fail.",github:"Runs the GitHub CLI with your sign-in, in the worktree of the run. Exit code 0 passes, else fail.",
    checks:"Runs the checks of the workflow in order, in the worktree of the run. The first that fails stops the others and takes fail."};
// What a run does when it takes a port that leads nowhere, by the type of the block.
const stops = {agent:"A run whose agent chooses it would stop here.",script:"A run whose script chooses it would stop here.",command:"A run whose command passes would stop here.",
    wait:"A run where a person chooses it would stop here.",flow:"A run whose subflow ends there would stop here.",start:"A run could not begin.",
    labels:"A run would stop here once the labels are changed.",comment:"A run would stop here once the comment is posted.",git:"A run whose git passes would stop here.",github:"A run whose gh passes would stop here.",checks:"A run whose checks pass would stop here."};
const states = {running:"running",asking:"asks",waiting:"waiting",failed:"failed",done:"done",blocked:"blocked",finished:"finished",cancelled:"cancelled"};
const tones = {start:"mint",end:"mint",agent:"rose",script:"violet",command:"blue",wait:"amber",flow:"indigo",exit:"mint",labels:"tracker",comment:"tracker",git:"git",github:"hub",checks:"gates"};
const symbols = {start:"play",end:"flag",agent:"bot",script:"file-code",command:"terminal",wait:"hand",flow:"workflow",exit:"log-out",labels:"tags",comment:"message-square-text",git:"git-compare",github:"github",checks:"shield-check"};
const tiers = ["quick", "standard", "complex"];
const efforts = ["minimal", "low", "medium", "high", "xhigh", "max"];
const intents = {running:"primary",asking:"warning",waiting:"warning",failed:"danger",blocked:"danger",done:"success",finished:"success",cancelled:"none"};
const icon = (name, size = 16) => html`<${Icon} name=${name} size=${size}/>`;

// A translated text with parts in its placeholders: {port} becomes the element given for it.
function rich(message, parts) {
    const text = t(message);
    return text.split(/(\{\w+\})/).map((piece, index) => {
        const key = /^\{(\w+)\}$/.exec(piece)?.[1];
        return key && key in parts ? html`<${Fragment} key=${index}>${parts[key]}<//>` : piece;
    });
}

// The state of a run or a block, as a tag of the window; what follows the state goes after it.
const StateTag = ({status, children}) => html`<${Tag} minimal round intent=${intents[status] ?? "none"}
    icon=${status === "running" ? html`<${Spinner} size=${10}/>` : undefined}>${t(states[status])}${children}<//>`;

// A label above its control.
const Field = ({label, children}) => html`<label className="ff-field"><span>${label}</span>${children}</label>`;

// A text field of the window; change gets the text.
const Text = ({value, change, ...rest}) => html`<${InputGroup} value=${value ?? ""} onChange=${e => change(e.target.value)} ...${rest}/>`;

// A choice of the window among options [{value, label, disabled}]; change gets the value.
const Select = ({value, change, options, ...rest}) => html`<${HTMLSelect} fill value=${value ?? ""} onChange=${e => change(e.target.value)} ...${rest}>
    ${options.map(option => html`<option key=${option.value} value=${option.value} disabled=${option.disabled}>${option.label}</option>`)}<//>`;

// A Blueprint button with a Lucide icon of CodeAlta.
const Action = ({symbol, iconSize = 14, ...rest}) => html`<${Button} size="small" icon=${symbol ? icon(symbol, iconSize) : undefined} ...${rest}/>`;
const workflowName = /^(?:shared\/)?[A-Za-z0-9][A-Za-z0-9_-]*$/;
const fitOptions = {maxZoom: 1, padding: .15};
const attempts = 4;
// The statuses in which a block is where its run stands now.
const live = ["running", "asking", "waiting"];

function span(from, to) {
    const seconds = Math.max(0, Math.round((to - from) / 1000));
    return seconds < 60 ? seconds + " s" : seconds < 3600 ? Math.floor(seconds / 60) + " min" : Math.floor(seconds / 3600) + " h " + Math.floor(seconds % 3600 / 60) + " min";
}

// Where a handle sits along its side, as the routes placed it.
const offsetOf = handle => handle.side === "top" || handle.side === "bottom" ? {left: handle.offset} : {top: handle.offset};

// What the second line of a block says: its preset, its task, its command, the labels it changes, its comment.
function Detail({detail}) {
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

function Block({id, data, selected}) {
    // run: where the block stands in the run that is shown: {reached, port, round, since}; absent in the editor.
    // handles: the inputs and ports with their side and place, as the routes have them; open: the ports that lead nowhere.
    // tip: how to connect, beside the first port that leads nowhere; connectFrom: starts a connection by a click.
    // peek: opens a subflow of a run over the board.
    const {type, label, detail, join, status, faulty, run, open = [], tip, connectFrom, pending, peek} = data;
    const updateNode = useUpdateNodeInternals();
    const handles = data.handles.map(handle => ({...handle, open: !handle.target && open.includes(handle.id)}));
    const geometry = JSON.stringify(handles);
    useEffect(() => { updateNode(id); }, [id, geometry, updateNode]);
    return html`<div className=${"ff-node ff-" + tones[type] + (type === "flow" ? " ff-stack" : "") + (selected ? " selected" : "") + (faulty ? " faulty" : "") + (status ? " ff-" + status : "") + (run && !run.reached ? " ff-idle" : "")}
        title=${run && !run.reached ? t("Not reached yet") : undefined}>
        ${faulty && html`<span className="ff-fault" title=${faulty}>!</span>`}
        ${peek && html`<button type="button" className="ff-peek nodrag nopan" title=${t("Show the subflow")} aria-label=${t("Show the subflow")}
            onClick=${e => { e.stopPropagation(); peek(); }}>${icon("search", 13)}</button>`}
        ${status === "asking" && html`<span className="ff-badge ff-ask" title=${t("The agent asks something in its session")}>?</span>`}
        <div className="ff-node-row"><span className="ff-symbol">${icon(symbols[type], 17)}</span>
            <div><strong title=${id}>${type === START || type === END ? t(names[type]) : label || id}</strong><${Detail} detail=${detail}/></div>
            ${join && html`<span className="ff-join" title=${t("Waits for all incoming branches")}>${icon("merge", 13)}</span>`}</div>
        ${(status || run?.round > 0) && html`<div className="ff-node-state">
            ${status && html`<${StateTag} status=${status}>${run?.port ? " → " + run.port : ""}${run?.block ? " · " + run.block : ""}${run?.since ? " · " + run.since : ""}<//>`}
            ${run?.round > 0 && html`<span className="ff-round">${t("Round {round}", {round: run.round + 1})}</span>`}</div>`}
        ${handles.map(handle => html`<${Handle} key=${handle.id} id=${handle.id} type=${handle.target ? "target" : "source"} position=${handle.side}
            className=${handle.open ? "ff-open" : undefined} title=${handle.target ? t("Input") : handle.id} style=${offsetOf(handle)}/>`)}
        ${handles.filter(handle => handle.open).map((handle, index) => html`<span key=${"stub-" + handle.id} className=${"ff-stub ff-stub-" + handle.side}
            style=${offsetOf(handle)}><i></i>
            <button type="button" className="ff-ptag ff-ptag-open nodrag nopan" aria-pressed=${pending === handle.id}
                title=${t("Connect {port}: click a block, or drag from here onto it", {port: handle.id})}
                onClick=${e => { e.stopPropagation(); connectFrom?.(handle.id); }}>${icon("plus", 11)}${handle.id} · ${t("connect")}
                ${tip && index === 0 && html`<span className="ff-tip" role="note">${t("Drag from a port onto a block, or click the port and then the block. The inspector connects it too.")}</span>`}</button></span>`)}
    </div>`;
}
const types = {block: Block};

// A connection on the board, in the lane its route found, with the name of its port next to the handle it leaves.
function Line({id, sourceX, sourceY, targetX, targetY, markerEnd, style, data}) {
    const points = pointsOf({...data.route, start: [sourceX, sourceY], end: [targetX, targetY]});
    const [x, y] = data.tag ? tagOf(points) : [0, 0];
    return html`<${BaseEdge} id=${id} path=${pathOf(points)} markerEnd=${markerEnd} style=${style} interactionWidth=${16}/>
        ${data.tag && html`<${EdgeLabelRenderer}><span className=${"ff-ptag" + (data.route.back ? " ff-ptag-back" : "")}
            style=${{transform: `translate(-50%, -50%) translate(${x}px, ${y}px)`, opacity: style?.opacity}}>${data.route.back && icon("undo-2", 11)}${data.tag}</span><//>`}`;
}
const lines = {line: Line};

// The legend of the board.
const Legend = () => html`<div className="ff-legend" aria-label=${t("Legend")}>
    <span><svg viewBox="0 0 26 8" aria-hidden="true"><path d="M1 4h24" className="ff-l-next"/></svg>${t("next step")}</span>
    <span><svg viewBox="0 0 26 8" aria-hidden="true"><path d="M1 4h24" className="ff-l-back"/></svg>${t("loops back")}</span>
    <span><svg viewBox="0 0 26 8" aria-hidden="true"><path d="M1 4h24" className="ff-l-open"/></svg>${t("not connected")}</span>
    <span>${icon("merge", 13)}${t("waits for all")}</span>
    <span>${t("two lines from one port run both at once")}</span></div>`;

// What the second line of a block says. preset: the name of the preset it uses; extra: the workflow adds instructions.
// ran: the output of a Quality gates block in the run shown, when it has one.
function detailOf(id, definition, ran = null) {
    if (id === START) return {text: t("Entry")};
    if (id === END) return {text: t("Finish")};
    const block = definition.blocks.find(b => b.id === id);
    const line = text => text?.replace(/\s+/g, " ").trim();
    if (block.type === "flow") return {text: block.flow ? "↳ " + block.flow : t("Choose a workflow")};
    if (block.type === "exit") return {text: t("Exit of the subflow")};
    if (block.use) return block.preset === null ? {text: t("No preset {name}", {name: block.use}), missing: true} : {preset: block.preset?.displayName ?? block.use, extra: !!block.prompt?.trim()};
    if (block.type === "agent") return {text: line(block.prompt) || t("No task yet")};
    if (block.type === "script") return {text: block.file, mono: true};
    if (block.type === "command") return block.command ? {text: block.command, mono: true} : {text: t("Choose a command")};
    if (block.type === "labels") return {labels: {add: block.add ?? [], remove: block.remove ?? []}};
    if (block.type === "comment") return {comment: true, marker: block.marker, text: line(block.body) || t("No text yet")};
    if (block.type === "git" || block.type === "github") return {tool: block.type === "git" ? "git" : "gh", text: block.args || "…"};
    if (block.type === "checks") {
        const checks = block.checks ?? [];
        if (ran?.checks) return {text: ran.summary, ran: {passed: ran.checks.filter(c => c.status === "pass").length,
            failed: ran.checks.filter(c => c.status === "fail").map(c => c.name), skipped: ran.checks.filter(c => c.status === "skip").length}};
        return checks.length === 1 ? {gate: t("Gate"), text: checks[0].command || "…", mono: true}
            : {gate: t("{count} checks", {count: checks.length}), text: checks.map(c => c.name).join(" · ")};
    }
    return {text: line(block.prompt) || t("A person decides")};
}

// Where every port of a block leads, with a block to choose for each: connecting without dragging. A port that leads
// nowhere is marked; a connection back to a block nearer the start is a loop. fixed: the ports cannot change.
function Connections({definition, id, edit, fixed, note}) {
    const [name, setName] = useState("");
    const ports = portsOf(id, definition);
    const back = loopsOf(definition);
    const typeName = target => target === END ? t(names.end) : t(names[definition.blocks.find(b => b.id === target)?.type] ?? "");
    const targets = [...definition.blocks.map(b => b.id).filter(target => target !== id), END];
    const options = [{value: "", label: t("Choose a block…")}, ...targets.map(target => ({value: target, label: target + " · " + typeName(target)}))];
    const block = definition.blocks.find(b => b.id === id);
    const setPorts = next => edit(d => updateBlock(d, id, {ports: next}));
    const add = () => {
        const port = name.trim();
        if (port && !ports.includes(port)) setPorts([...ports, port]);
        setName("");
    };
    const rows = ports.flatMap(port => {
        const going = definition.connections.filter(c => c.from === id && c.port === port);
        return (going.length ? going : [null]).map((c, index) => ({port, c, first: index === 0}));
    });
    const loops = definition.connections.filter(c => c.from === id && back(c)).length;
    const open = openPorts(definition, id);
    return html`<section className="ff-sec"><h3 className="ff-sec-title">${t("Ports & connections")}<span className="ff-grow"></span>
            ${loops > 0 && html`<span className="ff-loops">${icon("undo-2", 11)}${loops === 1 ? t("1 loop back") : t("{count} loops back", {count: loops})}</span>`}</h3>
        ${rows.map(({port, c, first}) => html`<div key=${port + "|" + (c?.to ?? "")} className="ff-conn">
            <span className=${"ff-port" + (!c ? (open.includes(port) ? " ff-port-open" : "") : back(c) ? " ff-port-back" : "")} title=${port}>${c && back(c) && icon("undo-2", 11)}${port}</span>
            ${icon("arrow-right", 14)}
            <${Select} value=${c?.to ?? ""} aria-label=${t("Where {port} leads", {port})} className=${!c && open.includes(port) ? "ff-bad" : ""}
                change=${to => edit(d => { const without = c ? disconnect(d, edgeKey(c)) : d; return to ? connect(without, id, port, to) : without; })} options=${options}/>
            ${first ? html`<${Action} variant="minimal" symbol="x" disabled=${fixed} aria-label=${t("Remove {name}", {name: port})}
                    title=${fixed ? t("The ports of this block are fixed") : t("Remove the port")} onClick=${() => setPorts(ports.filter(p => p !== port))}/>`
                : html`<${Action} variant="minimal" symbol="unlink" aria-label=${t("Remove this connection")} title=${t("Remove this connection")} onClick=${() => edit(d => disconnect(d, edgeKey(c)))}/>`}
        </div>`)}
        ${!fixed && html`<div className="ff-add-port"><${Text} value=${name} change=${setName} placeholder=${t("New port")} aria-label=${t("New port")} spellCheck=${false}
                onKeyDown=${e => { if (e.key === "Enter") add(); }}/>
            <${Action} symbol="plus" disabled=${!name.trim()} onClick=${add} text=${t("Add")}/></div>`}
        ${note && html`<p className="ff-hint ff-conn-note">${note}</p>`}</section>`;
}

// The head of the inspector: the kind of block, its id (renamed in place) and what it does.
function InspectorHead({type, eyebrow, title, rename, children}) {
    const [draft, setDraft] = useState(null);
    useEffect(() => { setDraft(null); }, [title]);
    const done = () => { if (draft != null && draft !== title) rename(draft); setDraft(null); };
    return html`<div className=${"ff-ins-top ff-" + tones[type]}>
        <div className="ff-eyebrow">${icon(symbols[type], 13)}${eyebrow}</div>
        <div className="ff-ins-head"><span className="ff-symbol">${icon(symbols[type], 17)}</span>
            ${!rename ? html`<span className="ff-name">${title}</span>`
            : draft == null ? html`<button type="button" className="ff-name ff-renamable" title=${t("Id of the block: click to rename")} onClick=${() => setDraft(title)}>
                <span>${title}</span>${icon("pencil", 13)}</button>`
            : html`<${Text} autoFocus value=${draft} change=${setDraft} spellCheck=${false} aria-label=${t("Id")} className="ff-name-input"
                onBlur=${done} onKeyDown=${e => { if (e.key === "Enter") e.target.blur(); if (e.key === "Escape") setDraft(null); }}/>`}</div>
        <p className="ff-ins-sub">${children}</p></div>`;
}

// What is wrong with a block, and the way to fix it.
function ProblemCallouts({problems, type, removable, removePort}) {
    return problems.map((problem, index) => html`<div key=${index} className="ff-problem" role="alert">
        ${problem.port ? html`<b>${t("Port {port} is not connected.", {port: problem.port})}</b> ${t(stops[type] ?? stops.agent)} ${t("Connect it below or on the board, or remove the port.")}
            ${removable && html`<div className="ff-actions"><${Action} symbol="x" onClick=${() => removePort(problem.port)} text=${t("Remove port {port}", {port: problem.port})}/></div>`}`
        : html`<b>${said(problem.message)}</b>`}</div>`);
}

// Switches a block rarely needs, folded, each with what it does.
function More({rows}) {
    const on = rows.filter(row => row.checked).length;
    return html`<details className="ff-more"><summary>${t("More")} <span className="ff-hint">· ${on === 0 ? t("{count} switches, all off", {count: rows.length}) : t("{count} of {total} on", {count: on, total: rows.length})}</span></summary>
        ${rows.map(row => html`<div key=${row.label} className="ff-switch"><${Switch} checked=${row.checked} label=${row.label} onChange=${e => row.change(e.target.checked)}/>
            <small>${row.hint}</small></div>`)}</details>`;
}

// A choice among names. One that the list does not have, such as a profile of another computer, stays selectable.
function Choice({label, value, options, none, change}) {
    const listed = options.some(option => option.value === value);
    return html`<${Field} label=${label}><${Select} value=${value} change=${next => change(next || null)}
        options=${[{value: "", label: none}, ...(value && !listed ? [{value, label: value}] : []), ...options]}/><//>`;
}

const describeModel = profile => [profile.tier ?? profile.model, profile.reasoning].filter(Boolean).join(" · ");
const modelChoices = models => models.map(profile => ({value: profile.name, label: profile.name + " (" + describeModel(profile) + ")"}));

// What starts a workflow, in words: the triggers of .alta/factory/triggers.json that name it.
function triggersOf(doc, name) {
    let rules = [];
    try { rules = JSON.parse(doc?.definition ?? "{}").triggers ?? []; } catch { rules = []; }
    return rules.filter(rule => rule.workflow === name && rule.enabled !== false);
}

function triggerLine(rule) {
    const code = value => html`<code>${value}</code>`;
    if (rule.kind === "schedule") return rule.cron ? rich("The schedule {cron} starts a run.", {cron: code(rule.cron)}) : rich("A run starts every {interval}.", {interval: code(rule.interval ?? "")});
    return rich(rule.kind === "github.pr" ? "A pull request labelled {tag} starts a run." : "A GitHub issue labelled {tag} starts a run.", {tag: code(rule.tag ?? "")});
}

// What the workflow says besides its blocks, shown while no block is selected.
function WorkflowSettings({name, definition, edit, models, manageModels, manageTriggers, triggers, recent, openRun, allRuns, modules}) {
    const change = patch => edit(d => updateWorkflow(d, patch));
    const active = triggersOf(triggers, name);
    return html`<aside className="ff-panel">
        <${InspectorHead} type="flow" eyebrow=${t("Workflow")} title=${definition.displayName || name}>
            <code>${name}</code> · ${t("{count} blocks", {count: definition.blocks.length + 2})}. ${t("Select a block to edit it.")}<//>
        <section className="ff-sec"><h3 className="ff-sec-title">${t("General")}</h3>
            <${Field} label=${t("Display name")}><${Text} value=${definition.displayName} change=${value => change({displayName: value})}/><//>
            <${Field} label=${t("Context for every agent")}><${TextArea} fill className="ff-prose ff-four" value=${definition.context ?? ""}
                placeholder=${t("What every agent of this workflow is told first")} onChange=${e => change({context: e.target.value})}/><//></section>
        <section className="ff-sec"><h3 className="ff-sec-title">${t("Agents")}</h3>
            <${Choice} label=${t("Default model profile")} value=${definition.defaultModelProfile} options=${modelChoices(models)} none=${t("The model of CodeAlta")}
                change=${value => change({defaultModelProfile: value})}/>
            <div className="ff-actions"><${Action} symbol="sliders-horizontal" onClick=${manageModels} text=${t("Model profiles…")}/></div>
            <${RunsChecks} definition=${definition} change=${change}/></section>
        <section className="ff-sec"><h3 className="ff-sec-title">${t("Runs")}</h3>
            <div className="ff-switch"><${Switch} checked=${definition.worktree === true} label=${t("Each run works in a git worktree of its own")} onChange=${e => change({worktree: e.target.checked})}/>
                <small>${t("Agents, scripts and commands of a run share it.")}</small></div>
            ${definition.worktree === true && html`<div className="ff-switch"><${Switch} checked=${definition.keepWorktree === true} label=${t("Keep the worktree when a run finishes")}
                onChange=${e => change({keepWorktree: e.target.checked})}/>
                <small>${t("Off: it goes as soon as the run finishes, unless it has changes not committed; its branch stays. A run that failed or was cancelled keeps it.")}</small></div>`}
            <div className="ff-switch"><${Switch} checked=${definition.keepSessions === true} label=${t("Keep the sessions in the list when a run finishes")}
                onChange=${e => change({keepSessions: e.target.checked})}/>
                <small>${t("Off: the sessions of its agents are archived, with their history; Open session in the run brings one back to read it. A run that failed or was cancelled keeps them in the list.")}</small></div>
            <${Field} label=${t("Round limit of a block")}><${InputGroup} type="number" min="0" className="ff-narrow" value=${definition.maxRounds ?? ""} placeholder="3"
                onChange=${e => change({maxRounds: e.target.value === "" ? null : Math.max(0, Math.floor(Number(e.target.value)) || 0)})}/>
                <span className="ff-hint">${t("How often one block may run before the run pauses. 0: no limit.")}</span><//>
            <${Field} label=${t("Keep finished runs (days)")}><${InputGroup} type="number" min="0" className="ff-narrow" value=${definition.keepRuns ?? ""} placeholder="30"
                onChange=${e => change({keepRuns: e.target.value === "" ? null : Math.max(0, Math.floor(Number(e.target.value)) || 0)})}/>
                <span className="ff-hint">${t("Then a finished or cancelled run goes, with its worktree; one whose worktree has changes not committed stays. 0: for good.")}</span><//>
            <${Field} label=${t("Concurrency key (optional)")}><${Text} value=${definition.concurrencyKey} spellCheck=${false}
                maxLength=${128} change=${value => change({concurrencyKey: value})}/>
                <span className="ff-hint">${t("Runs of one source with the same key never run at the same time; different keys run in parallel.")}</span><//></section>
        <section className="ff-sec"><h3 className="ff-sec-title">${t("Triggers")}<span className="ff-grow"></span>
                <span className="ff-chip"><b>${active.length}</b> ${t("active")}</span></h3>
            ${active.length === 0 ? html`<p className="ff-hint ff-sec-text">${t("No trigger starts this workflow.")}</p>`
                : active.map((rule, index) => html`<p key=${index} className="ff-hint ff-sec-text">${triggerLine(rule)}</p>`)}
            <div className="ff-actions"><${Action} symbol="zap" onClick=${manageTriggers} text=${t("Edit triggers…")}/></div></section>
        <section className="ff-sec"><h3 className="ff-sec-title">${t("Latest runs")}<span className="ff-grow"></span>
                <${Action} variant="minimal" onClick=${allRuns} text=${t("All →")}/></h3>
            ${recent.length === 0 ? html`<p className="ff-hint ff-sec-text">${t("No runs yet")}</p>`
                : recent.map(run => html`<button type="button" key=${run.id} className="ff-outline-row ff-recent" onClick=${() => openRun(run.id)} title=${run.task}>
                    <span>${headline(run)}</span><${StateTag} status=${runState(run)}/></button>`)}</section>
        ${modules && html`<details className="ff-more"><summary>${t("Script API")} <span className="ff-hint">· ${t("what a script can import")}</span></summary>
            <${Code} code=${modules} language="typescript"/></details>`}
        <p className="ff-hint ff-foot-note">${t("Rename, duplicate and delete are in the ⋯ menu beside the workflow, in the bar.")}</p></aside>`;
}

// Source-agnostic triggers (.alta/factory/triggers.json): tag -> workflow rules and schedules.
function TriggersPanel({doc, workflows, invoke, busy, close, changed}) {
    const parsed = useMemo(() => {
        try { return {version: 1, questionTag: "needs-info", triggers: [], ...JSON.parse(doc?.definition ?? "{}")}; }
        catch { return {version: 1, questionTag: "needs-info", triggers: []}; }
    }, [doc?.definition]);
    const [questionTag, setQuestionTag] = useState(parsed.questionTag ?? "needs-info");
    const [rules, setRules] = useState(parsed.triggers ?? []);
    const [errors, setErrors] = useState(doc?.errors ?? []);
    const [form, setForm] = useState(null);
    useEffect(() => {
        setQuestionTag(parsed.questionTag ?? "needs-info");
        setRules(parsed.triggers ?? []);
        setErrors(doc?.errors ?? []);
    }, [doc?.version]);

    const persist = async (nextTag, nextRules) => {
        const body = JSON.stringify({version: 1, poll: parsed.poll ?? null, questionTag: nextTag.trim() || "needs-info", triggers: nextRules}, null, 2);
        const saved = await invoke("triggers.save", {definition: body, expectedVersion: doc?.version ?? ""}, false);
        if (saved) { setErrors(saved.errors ?? []); changed(); return (saved.errors ?? []).length === 0; }
        return false;
    };

    const open = (rule, index) => setForm(formOf(rule, index, workflows[0]?.name ?? ""));

    const saveRule = async () => {
        const next = ruleOf(form, form.index >= 0 ? rules[form.index] : undefined);
        const updated = form.index >= 0 ? rules.map((r, i) => i === form.index ? next : r) : [...rules, next];
        setRules(updated);
        if (await persist(questionTag, updated)) setForm(null);
    };

    const removeRule = async index => {
        const updated = rules.filter((_, i) => i !== index);
        setRules(updated);
        await persist(questionTag, updated);
        setForm(null);
    };

    const field = (key, label, placeholder) => html`<${Field} label=${label}><${Text} value=${form[key]} placeholder=${placeholder}
        change=${value => setForm({...form, [key]: value})}/><//>`;
    return html`<aside className="ff-panel"><${PanelHead} back=${close} backText=${t("Back to the workflow")} title=${t("Triggers")}/>
        <p className="ff-hint">${t("Map tags or schedules to workflows in .alta/factory/triggers.json.")}</p>
        ${errors.length > 0 && html`<${Callout} compact intent="danger" style=${{marginTop: 10}}><ul style=${{margin: 0, paddingLeft: 18}}>${errors.map((e, i) => html`<li key=${i}>${said(e)}</li>`)}</ul><//>`}
        ${form == null ? html`
            <${Field} label=${t("Question tag")}>
                <div className="ff-list-row"><${Text} value=${questionTag} change=${setQuestionTag}/>
                    <${Action} disabled=${busy} onClick=${() => persist(questionTag, rules)} text=${t("Save")}/></div><//>
            <h3>${t("Rules")}</h3>
            ${rules.length === 0 && html`<p className="ff-hint">${t("No triggers yet")}</p>`}
            ${rules.map((r, i) => html`<button type="button" key=${r.id + i} className="ff-run" onClick=${() => open(r, i)}>
                <b>${r.id} · ${r.workflow}</b><small>${r.kind} · ${r.tag || r.cron || r.interval || ""}${r.enabled === false ? " · off" : ""}</small></button>`)}
            <div className="ff-actions"><${Action} symbol="plus" onClick=${() => open(null, -1)} text=${t("New trigger")}/></div>`
        : html`
            <${Field} label=${t("Id")}><${Text} autoFocus value=${form.id} change=${value => setForm({...form, id: value})}/><//>
            <${Field} label=${t("Trigger kind")}><${Select} value=${form.kind} change=${value => setForm({...form, kind: value})}
                options=${["github.issue", "github.pr", "schedule"].map(kind => ({value: kind, label: kind}))}/><//>
            <${Field} label=${t("Workflow")}><${Select} value=${form.workflow} change=${value => setForm({...form, workflow: value})}
                options=${workflows.map(w => ({value: w.name, label: w.name}))}/><//>
            ${form.kind === "schedule" ? field("cron", t("Cron (UTC)"), rules[form.index]?.interval ? t("every {interval}", {interval: rules[form.index].interval}) : "0 8 * * 1")
                : html`${field("tag", t("Trigger tag"), "create Plan")}
                    ${field("startRemove", t("On start: remove tags"), "create Plan")}
                    ${field("startAdd", t("On start: add tags"), "planning")}
                    ${field("finishRemove", t("On finish: remove tags"), "planning")}
                    ${field("finishAdd", t("On finish: add tags"), "plan-ready")}`}
            <${Switch} className="ff-check" checked=${form.enabled} label=${t("Enabled")} onChange=${e => setForm({...form, enabled: e.target.checked})}/>
            <div className="ff-actions">
                <${Action} intent="primary" disabled=${busy || !form.id.trim() || !form.workflow.trim()} onClick=${saveRule} text=${t("Save")}/>
                <${Action} variant="minimal" onClick=${() => setForm(null)} text=${t("Cancel")}/>
                ${form.index >= 0 && html`<${Action} symbol="trash-2" variant="minimal" intent="danger" disabled=${busy} onClick=${() => removeRule(form.index)} text=${t("Delete")}/>`}
            </div>`}
    </aside>`;
}

// The model profiles of this computer: a name for a tier or a model, with a reasoning effort.
function ModelProfiles({models, catalog, invoke, busy, changed, close}) {
    const [form, setForm] = useState(null);    // {previous, name, kind, tier, model, reasoning}
    const open = profile => setForm(profile
        ? {previous: profile.name, name: profile.name, kind: profile.model ? "model" : "tier", tier: profile.tier ?? "standard", model: profile.model ?? "", reasoning: profile.reasoning ?? ""}
        : {previous: null, name: "", kind: "tier", tier: "standard", model: "", reasoning: ""});
    const known = catalog.find(entry => entry.model === form?.model);
    const levels = form?.kind === "model" && known?.efforts.length > 0 ? known.efforts : efforts;
    const save = async () => {
        const profile = {name: form.name.trim(), model: form.kind === "model" ? form.model.trim() : null, tier: form.kind === "tier" ? form.tier : null, reasoning: form.reasoning || null};
        if (await invoke("models.save", {profile, previous: form.previous}, false)) { setForm(null); changed(); }
    };
    const remove = async () => {
        if (await invoke("models.delete", {name: form.previous}, false)) { setForm(null); changed(); }
    };
    return html`<aside className="ff-panel"><${PanelHead} back=${close} backText=${t("Back to the workflow")} title=${t("Model profiles")}/>
        <p className="ff-hint">${t("A workflow names a profile. This computer says which model that is.")}</p>
        ${form == null ? html`
            <div style=${{marginTop: 10}}>
            ${models.length === 0 && html`<p className="ff-hint">${t("No model profile yet")}</p>`}
            ${models.map(profile => html`<button type="button" key=${profile.name} className="ff-run" onClick=${() => open(profile)}>
                <b>${profile.name}</b><small>${describeModel(profile)}</small></button>`)}</div>
            <div className="ff-actions"><${Action} symbol="plus" onClick=${() => open(null)} text=${t("New model profile")}/></div>`
        : html`
            <${Field} label=${t("Name")}><${Text} autoFocus value=${form.name} change=${value => setForm({...form, name: value})}/><//>
            <${Field} label=${t("Uses")}><${Select} value=${form.kind} change=${value => setForm({...form, kind: value})}
                options=${[{value: "tier", label: t("A tier of CodeAlta")}, {value: "model", label: t("One model")}]}/><//>
            ${form.kind === "tier" ? html`<${Field} label=${t("Tier")}><${Select} value=${form.tier} change=${value => setForm({...form, tier: value})}
                options=${tiers.map(tier => ({value: tier, label: tier}))}/><//>`
            : html`<${Field} label=${t("Model")}>
                ${catalog.length > 0 ? html`<${Select} value=${form.model} change=${value => setForm({...form, model: value, reasoning: ""})}
                    options=${[{value: "", label: t("Choose a model")}, ...(form.model && !known ? [{value: form.model, label: form.model}] : []),
                        ...catalog.map(entry => ({value: entry.model, label: entry.name ? entry.name + " (" + entry.model + ")" : entry.model}))]}/>`
                : html`<${Text} value=${form.model} placeholder="provider:model" change=${value => setForm({...form, model: value})}/>`}<//>`}
            <${Field} label=${t("Reasoning effort")}><${Select} value=${form.reasoning} change=${value => setForm({...form, reasoning: value})}
                options=${[{value: "", label: t("As the model has it")}, ...levels.map(level => ({value: level, label: level}))]}/><//>
            <div className="ff-actions">
                <${Action} intent="primary" disabled=${busy || !form.name.trim() || form.kind === "model" && !form.model.trim()} onClick=${save} text=${t("Save")}/>
                <${Action} variant="minimal" onClick=${() => setForm(null)} text=${t("Cancel")}/>
                ${form.previous && html`<${Action} symbol="trash-2" variant="minimal" intent="danger" disabled=${busy} onClick=${remove} text=${t("Delete")}/>`}
            </div>`}
    </aside>`;
}

// The head of a panel that another one opened: back to it, and the title.
const PanelHead = ({back, backText, title, children}) => html`<${Action} variant="minimal" symbol="arrow-left" onClick=${back} text=${backText} style=${{marginLeft: -6}}/>
    <div className="ff-panel-head"><h2>${title}</h2>${children}</div>`;

function SubflowMaker({count, workflows, make}) {
    const [flow, setFlow] = useState("");
    const [label, setLabel] = useState("");
    const taken = workflows.some(w => w.name === flow.trim());
    const ready = workflowName.test(flow.trim()) && !taken;
    return html`<aside className="ff-panel"><h2>${t("{count} blocks selected", {count})}</h2>
        <p className="ff-hint" style=${{marginTop: 4}}>${t("They move into a new workflow, and a Subflow block takes their place. Its exits are the ports they lead out by.")}</p>
        <${Field} label=${t("Name of the new workflow")}><${Text} value=${flow} change=${setFlow} placeholder=${t("Letters, digits, - and _")} spellCheck=${false}
            intent=${taken ? "danger" : "none"}/><//>
        ${taken && html`<p className="ff-reason">${t("There is a workflow {name} already.", {name: flow.trim()})}</p>`}
        <${Field} label=${t("Display name (optional)")}><${Text} value=${label} change=${setLabel}/><//>
        <div className="ff-actions"><${Action} intent="primary" symbol="workflow" disabled=${!ready} onClick=${() => make(flow.trim(), label.trim())} text=${t("Move into a subflow")}/></div>
        <p className="ff-hint" style=${{marginTop: 10}}>${t("Select several blocks with Shift and a frame, or with Cmd and a click.")}</p></aside>`;
}

// Start and End: what they are, and where Start leads.
function EndsPanel({definition, id, edit, problems}) {
    return html`<aside className="ff-panel">
        <${InspectorHead} type=${id} eyebrow=${t(names[id])} title=${t(names[id])}>${t(does[id])}<//>
        <${ProblemCallouts} problems=${problems} type="start"/>
        ${id === START && html`<${Connections} definition=${definition} id=${START} edit=${edit} fixed=${true}/>`}</aside>`;
}

// A list of labels to add or to remove: a chip for each, and a field that adds one with Enter.
function LabelList({label, items, kind, change}) {
    const [name, setName] = useState("");
    const push = () => {
        const value = name.trim();
        if (value && !items.some(item => item.toLowerCase() === value.toLowerCase())) change([...items, value]);
        setName("");
    };
    return html`<div className="ff-field"><span>${label}</span>
        <div className="ff-chips">${items.map(item => html`<span key=${item} className=${"ff-lbl ff-lbl-big ff-lbl-" + kind}>${kind === "add" ? "+" : "−"}${item}
            <button type="button" aria-label=${t("Remove {name}", {name: item})} onClick=${() => change(items.filter(i => i !== item))}>${icon("x", 11)}</button></span>`)}
            <input className="ff-chip-input" value=${name} placeholder=${kind === "add" ? t("Add a label") : t("Remove a label")} aria-label=${label} spellCheck=${false}
                onChange=${e => setName(e.target.value)} onBlur=${push}
                onKeyDown=${e => { if (e.key === "Enter") push(); else if (e.key === "Backspace" && !name && items.length > 0) change(items.slice(0, -1)); }}/></div></div>`;
}

// The labels of the issue or pull request of the latest run after the block: what stays, what is added, what goes.
function LabelsPreview({block, latest}) {
    const same = (a, b) => a.toLowerCase() === b.toLowerCase();
    const add = block.add ?? [], remove = block.remove ?? [];
    const source = latest?.source && (latest.source.kind === "issue" || latest.source.kind === "pr") ? latest.source : null;
    const has = source?.labels ?? [];
    const kept = has.filter(label => !remove.some(r => same(r, label)) && !add.some(a => same(a, label)));
    const gone = source ? has.filter(label => remove.some(r => same(r, label))) : remove;
    return html`<div className="ff-labels-preview"><div className="ff-preview-head">${icon("github", 14)}<span>${source
            ? rich("On {item} afterwards", {item: html`<b>#${source.id}</b>`}) : t("On the issue or pull request afterwards")}</span></div>
        <div className="ff-gh-labels">${kept.map(label => html`<span key=${"=" + label} className="ff-gh-label">${label}</span>`)}
            ${add.map(label => html`<span key=${"+" + label} className="ff-gh-label ff-gh-new">${label}</span>`)}
            ${gone.map(label => html`<span key=${"-" + label} className="ff-gh-label ff-gh-gone">${label}</span>`)}</div>
        <p className="ff-hint ff-preview-note">${rich("Both lists at once replace a label. A run without an issue or pull request goes on to {next} without a change.", {next: html`<code>next</code>`})}</p></div>`;
}

// The placeholders a field can have, to click: each with its value in the latest run, or what it stands for.
function PlaceholderChips({items, insert}) {
    return html`<div className="ff-holders"><span className="ff-holders-title">${t("Placeholders")}</span>
        ${items.map(([name, text]) => html`<button type="button" key=${name} className="ff-holder" title=${t("Insert {name}", {name: "{" + name + "}"})}
            onClick=${() => insert("{" + name + "}")}><code>{${name}}</code><small>${text}</small></button>`)}</div>`;
}

// What each value of the run stands for, with its value in the latest run where it has one.
function runHolders(latest, names) {
    const values = runValues(latest);
    const item = latest?.source?.kind === "pr" ? t("the pull request of the run") : t("the issue of the run");
    const text = {
        number: values.number ? values.number + " — " + item : t("the number of the issue or pull request"),
        repo: values.repo ?? "owner/name",
        url: values.url ?? t("of the issue or pull request"),
        base: values.base ? values.base.slice(0, 7) + " — " + t("where the run started") : t("the commit the run started from"),
        target: values.target ?? t("the target branch"),
    };
    return names.map(name => [name, text[name]]);
}

// A field of fixed text and what follows it: git or gh and their arguments, factory: and a marker.
const Prefixed = ({prefix, value, change, label}) => html`<div className="ff-prefixed"><span className="ff-prefix ff-mono">${prefix}</span>
    <${InputGroup} className="ff-mono" value=${value ?? ""} spellCheck=${false} aria-label=${label} onChange=${e => change(e.target.value)}/></div>`;

// The checks of a Quality gates block: a name and a command line each, in the order they run, which dragging changes.
function ChecksList({checks, change, takeFromAgents}) {
    const [dragged, setDragged] = useState(null);
    const set = (index, patch) => change(checks.map((c, i) => i === index ? {...c, ...patch} : c));
    const move = (from, to) => {
        if (from === to) return;
        const next = [...checks];
        next.splice(to, 0, next.splice(from, 1)[0]);
        change(next);
    };
    const freeName = () => { let n = checks.length + 1; while (checks.some(c => c.name === "check" + n)) n++; return "check" + n; };
    return html`<section className="ff-sec"><h3 className="ff-sec-title">${t("Checks")}<span className="ff-grow"></span>
            <span className="ff-chip"><b>${checks.length}</b> ${t("in order")}</span></h3>
        ${checks.map((check, index) => html`<div key=${index} className=${"ff-check-row" + (dragged === index ? " ff-dragging" : "")}
            onDragOver=${e => { if (dragged != null) e.preventDefault(); }} onDrop=${e => { e.preventDefault(); move(dragged, index); setDragged(null); }}>
            <span className="ff-drag-h" draggable="true" title=${t("Drag to change the order")} onDragStart=${e => { setDragged(index); e.dataTransfer.effectAllowed = "move"; }}
                onDragEnd=${() => setDragged(null)}>${icon("grip-vertical", 13)}</span>
            <span className="ff-check-n">${index + 1}</span>
            <${InputGroup} className="ff-check-name" value=${check.name} spellCheck=${false} aria-label=${t("Name of check {n}", {n: index + 1})}
                onChange=${e => set(index, {name: e.target.value})}/>
            <${Action} variant="minimal" symbol="x" aria-label=${t("Remove {name}", {name: check.name})} title=${t("Remove {name}", {name: check.name})}
                onClick=${() => change(checks.filter((_, i) => i !== index))}/>
            <${InputGroup} className="ff-check-cmd" value=${check.command} spellCheck=${false} placeholder=${t("Any command line, as in a Command line block")}
                aria-label=${t("Command of {name}", {name: check.name})} onChange=${e => set(index, {command: e.target.value})}/></div>`)}
        <div className="ff-actions ff-actions-small"><${Action} symbol="plus" onClick=${() => change([...checks, {name: freeName(), command: ""}])} text=${t("Add check")}/>
            <${Action} variant="minimal" symbol="copy" onClick=${takeFromAgents} text=${t("Take the gates of AGENTS.md")}/></div></section>`;
}

// The workflow says it runs the checks of the work itself: then every agent is told not to run them, whichever way a run
// takes after it, since which way that is is decided later.
// brief: without the line on what it does, where the text the agents are told follows.
const RunsChecks = ({definition, change, brief}) => html`<div className="ff-switch"><${Switch} checked=${definition.runsChecks === true}
        label=${t("The workflow runs the checks")} onChange=${e => change({runsChecks: e.target.checked})}/>
    ${!brief && html`<small>${t("Every agent is told not to build, lint or run the test suites itself, only the tests it writes or changes. The Quality gates blocks name the commands.")}</small>`}</div>`;

// What the Factory tells an agent, read only: written from the workflow, not by a person.
const Told = ({title, children, note}) => html`<div className="ff-told"><div className="ff-told-head">${icon("factory", 14)}<span>${title}</span>
    <span className="ff-grow"></span>${note && html`<span className="ff-chip">${note}</span>`}</div>${children}</div>`;

function Inspector({definition, id, edit, select, openScript, canOpen, models, profiles, workflows, current, openFlow, openPreset, problems, latest, gatesOfAgents}) {
    const block = definition.blocks.find(b => b.id === id);
    const [whole, setWhole] = useState(false);
    useEffect(() => { setWhole(false); }, [id]);
    const rename = next => { if (validId(next) && !definition.blocks.some(b => b.id === next)) { edit(d => renameBlock(d, id, next)); select(next); } };
    const change = patch => edit(d => updateBlock(d, id, patch));
    const preset = block.use ? block.preset : undefined;
    const fixed = ["command", "flow", "git", "github", "labels", "comment", "checks"].includes(block.type);
    const briefing = block.type === "agent" ? briefingOf(definition, current, id) : null;
    const body = useRef(null);
    // Puts a placeholder where the cursor is in the text of a comment, or at the end.
    const insertInBody = token => {
        const area = body.current, text = block.body ?? "";
        const at = area && globalThis.document.activeElement === area ? area.selectionStart : text.length;
        change({body: text.slice(0, at) + token + text.slice(at)});
    };
    const appendToArgs = token => change({args: (block.args ?? "").replace(/\s*$/, block.args?.trim() ? " " : "") + token});
    const tool = block.type === "git" ? "git" : "gh";
    const ran = (block.type === "git" || block.type === "github") && latest ? commandOf(block, latest) : null;
    // What a comment can name: the fields of the outputs of the other blocks, the report so far and the address.
    const commentHolders = () => [
        ...definition.blocks.filter(b => b.id !== id && b.type === "agent").flatMap(b => [...(b.preset?.outputs ?? []), "summary"].map(field => [b.id + "." + field, t("from the block {block}", {block: b.id})])),
        ...definition.blocks.filter(b => b.id !== id && b.type === "wait").map(b => [b.id + ".note", t("the note of the decision")]),
        ...definition.blocks.filter(b => b.id !== id && ["command", "git", "github"].includes(b.type)).map(b => [b.id + ".stdout", t("what {block} printed", {block: b.id})]),
        ["report", t("the report of the steps so far")], ...runHolders(latest, ["url"])];
    const eyebrow = block.type !== "agent" ? t(names[block.type]) : block.use ? t("Agent · from a preset") : t("Agent · task of its own");
    const modelOf = p => p && (p.modelProfile ?? p.model ?? p.tier);
    const note = block.type === "command" ? rich("Fixed ports: {pass} on exit code 0, else {fail}. An unconnected {fail} stops the run with the reason.", {pass: html`<code>pass</code>`, fail: html`<code>fail</code>`})
        : block.type === "git" || block.type === "github" ? rich("Fixed ports: {pass} on exit code 0, else {fail}. An unconnected {fail} stops the run with the reason. Later blocks read what it printed: {stdout}.",
            {pass: html`<code>pass</code>`, fail: html`<code>fail</code>`, stdout: html`<code>{${id}.stdout}</code>`})
        : block.type === "checks" ? rich("Fixed ports: {pass} when every check passes, else {fail}. The block that {fail} leads to gets the output of the check that failed.",
            {pass: html`<code>pass</code>`, fail: html`<code>fail</code>`})
        : block.type === "labels" || block.type === "comment" ? rich("One port: {next}. When GitHub cannot be reached, the step fails with the reason and can be retried.", {next: html`<code>next</code>`})
        : block.type === "flow" ? t("The exits of the subflow are its ports.")
        : block.use ? t("The ports come from the preset. A port added or removed here applies to this block only.")
        : block.type === "agent" ? t("Name each port in the task: the agent only knows when to choose it from there.")
        : block.type === "wait" ? t("A person chooses one of these ports; say above what each means.")
        : block.type === "script" ? t("The script names the port in its result.") : null;
    return html`<aside className="ff-panel">
        <${InspectorHead} type=${block.type} eyebrow=${eyebrow} title=${id} rename=${rename}>
            ${preset ? (block.prompt?.trim() ? rich("Runs the {preset} preset, with instructions of this workflow added below.", {preset: html`<b>${preset.displayName ?? block.use}</b>`})
                : rich("Runs the {preset} preset.", {preset: html`<b>${preset.displayName ?? block.use}</b>`})) : t(does[block.type])}<//>
        <${ProblemCallouts} problems=${problems} type=${block.type} removable=${!fixed && block.type !== "exit"} removePort=${port => change({ports: portsOf(id, definition).filter(p => p !== port)})}/>
        ${block.use && preset === null && html`<div className="ff-problem" role="alert"><b>${t("There is no preset {name} in the project or shared.", {name: block.use})}</b></div>`}
        ${preset && html`<div className="ff-preset">
            <div className="ff-preset-head"><b>${preset.displayName ?? block.use}</b>
                <span className="ff-chip" title=${preset.path}>${preset.origin === "shared" ? t("shared") : t("project")}</span><span className="ff-grow"></span>
                <span className="ff-mono ff-hint" title=${t("Runs keep the version they started with")}>v ${String(preset.version ?? "").slice(0, 7)}</span></div>
            ${preset.description && html`<p className="ff-hint">${preset.description}</p>`}
            <div className=${"ff-task" + (whole ? " ff-whole" : "")}><div className="ff-md"><${Markdown} source=${preset.prompt ?? ""}/></div></div>
            <div className="ff-meta-row">
                ${preset.ports?.length > 0 && html`<span>${t("Ports")} ${preset.ports.map(port => html`<code key=${port}>${port}</code>`)}</span>`}
                ${preset.outputs?.length > 0 && html`<span>${t("Outputs")} ${preset.outputs.map(output => html`<code key=${output}>${output}</code>`)}</span>`}
                <span>${modelOf(preset) ? t("Model: {model}", {model: modelOf(preset)}) : t("Model: as the workflow")}</span></div>
            <div className="ff-actions"><${Action} symbol="file-text" onClick=${() => openPreset(preset.path)} text=${t("Open preset")}/>
                <${Action} variant="minimal" active=${whole} onClick=${() => setWhole(!whole)} text=${whole ? t("Shorter") : t("Whole task")}/>
                <span className="ff-grow"></span>
                <${Action} variant="minimal" symbol="unlink" title=${t("Make it an agent block of its own, with the task of the preset copied in")}
                    onClick=${() => edit(d => detach(d, id, preset))} text=${t("Detach")}/></div></div>`}
        ${block.type === "agent" && html`<${Field} label=${block.use ? t("Additional instructions for this workflow") : t("Task for the agent")}>
            <${TextArea} fill className=${"ff-prose" + (block.use ? "" : " tall")} value=${block.prompt ?? ""} onChange=${e => change({prompt: e.target.value || (block.use ? null : "")})}
                placeholder=${block.use ? t("Added under the task of the preset, for this workflow") : t("What the agent is to do, and when it chooses which port")}/><//>`}
        ${block.type === "labels" && html`<${LabelList} label=${t("Add")} kind="add" items=${block.add ?? []} change=${add => change({add})}/>
            <${LabelList} label=${t("Remove")} kind="rem" items=${block.remove ?? []} change=${remove => change({remove})}/>
            <${LabelsPreview} block=${block} latest=${latest}/>`}
        ${block.type === "comment" && html`<${Field} label=${t("Comment (Markdown)")}>
                <${TextArea} fill className="ff-mono ff-body" inputRef=${body} value=${block.body ?? ""} onChange=${e => change({body: e.target.value})} spellCheck=${false}/><//>
            <${PlaceholderChips} items=${commentHolders()} insert=${insertInBody}/>
            <${Field} label=${t("Marker (optional)")}><${Prefixed} prefix="factory:" value=${block.marker} label=${t("Marker")} change=${marker => change({marker: marker.trim() || null})}/>
                <span className="ff-hint">${rich("Writes {tag} at its top, so a later run finds this comment: a plan run reads the newest {plan}.",
                    {tag: html`<code>${"<!-- factory:" + (block.marker || "…") + " run=… -->"}</code>`, plan: html`<code>factory:plan</code>`})}</span><//>`}
        ${(block.type === "git" || block.type === "github") && html`<${Field} label=${t("Arguments")}><${Prefixed} prefix=${tool} value=${block.args} label=${t("Arguments of {tool}", {tool})} change=${args => change({args})}/><//>
            ${ran && html`<p className="ff-runs-as"><span className="ff-hint">${t("With the values of the latest run:")}</span> <code>${ran}</code></p>`}
            <${PlaceholderChips} items=${runHolders(latest, block.type === "git" ? ["base", "target", "number", "repo"] : ["number", "repo", "url", "base", "target"])} insert=${appendToArgs}/>
            ${block.type === "github" && html`<p className="ff-hint-line">${icon("info", 14)}<span>${t("Values are quoted for the shell. A placeholder the run has no value for (a run without a pull request) fails the step with the reason.")}</span></p>`}
            ${block.type === "git" && html`<div className="ff-info">${icon("info", 14)}<span>${rich("Commands that change the repository ({commit}, {push}) work with arguments of your own; the palette offers only ones that read. Publishing stays with the {publish} preset and its checks.",
                {commit: html`<code>commit</code>`, push: html`<code>push</code>`, publish: html`<b>Publish</b>`})}</span></div>`}`}
        ${block.type === "checks" && html`<${ChecksList} checks=${block.checks ?? []} change=${checks => change({checks})}
                takeFromAgents=${async () => { const taken = await gatesOfAgents(); if (taken) change({checks: taken}); }}/>
            <div className="ff-switch"><${Switch} checked=${block.runAll !== true} label=${t("Stop at the first failure")} onChange=${e => change({runAll: e.target.checked ? null : true})}/>
                <small>${t("Later checks need the earlier ones, as a build the tests. Off: all run, and every failure is reported.")}</small></div>
            <${Told} title=${t("What the agents are told")}>
                <${RunsChecks} brief definition=${definition} change=${patch => edit(d => updateWorkflow(d, patch))}/>
                ${definition.runsChecks === true ? html`<p className="ff-told-text">${checksParagraph(definition)}</p>
                    <p className="ff-hint ff-told-note">${t("Every agent of the workflow gets this, whichever way a run takes after it. A check added or removed here changes it.")}</p>`
                    : html`<p className="ff-hint ff-told-note">${t("Off: the agents are not told about these checks, and may run them as well.")}</p>`}<//>`}
        ${briefing && html`<${Told} title=${t("From the Factory, before the task")} note=${t("read only")}>
            <p className="ff-told-text">${briefing.text}</p>
            <p className="ff-hint ff-told-note">${briefing.checks ? t("Every agent of a run gets this first, written from the workflow. The second paragraph is there because the workflow runs the checks (its settings).")
                : t("Every agent of a run gets this first, written from the workflow.")}</p><//>`}
        ${block.type === "command" && html`<${Field} label=${t("Command")}>
            <${TextArea} fill className="ff-mono" value=${block.command ?? ""} onChange=${e => change({command: e.target.value})} spellCheck=${false}/><//>`}
        ${block.type === "script" && html`<${Field} label=${t("Script file")}>
            <${Text} value=${block.file} change=${value => change({file: value})} spellCheck=${false}/><//>
            <div className="ff-actions"><${Action} symbol="file-code" disabled=${!canOpen} onClick=${() => openScript(block.file)} text=${t("Open script")}/></div>
            ${!canOpen && html`<p className="ff-hint" style=${{marginTop: 4}}>${t("Save the workflow first: the service creates the file.")}</p>`}`}
        ${block.type === "wait" && html`<${Field} label=${t("What the person decides")}>
            <${TextArea} fill className="ff-prose" value=${block.prompt ?? ""} placeholder=${t("Shown with the decision, as Markdown: what to check, and what each port means")}
                onChange=${e => change({prompt: e.target.value || null})}/><//>
            <div className="ff-switch"><${Switch} checked=${block.summarize === true} label=${t("An agent sums up what the decision is about")}
                onChange=${e => change({summarize: e.target.checked || null})}/>
            <small>${t("From the task, the source and the results so far. The outputs of the blocks that lead here stay at hand.")}</small></div>`}
        ${block.type === "flow" && html`<${Field} label=${t("Workflow")}>
            <${Select} value=${block.flow} change=${value => change({flow: value || null, ports: workflows.find(w => w.name === value)?.exits ?? []})}
                options=${[{value: "", label: t("Choose a workflow")}, ...workflows.filter(w => w.name !== current).map(w => ({value: w.name, disabled: !(w.exits?.length),
                    label: (w.displayName ? w.displayName + " (" + w.name + ")" : w.name) + (w.exits?.length ? "" : " · " + t("no exit"))}))]}/><//>
            <div className="ff-actions"><${Action} symbol="workflow" disabled=${!block.flow} onClick=${() => openFlow(block.flow)} text=${t("Open subflow")}/></div>`}
        ${block.type !== "exit" && html`<${Connections} definition=${definition} id=${id} edit=${edit} fixed=${fixed} note=${note}/>`}
        ${(incoming(definition, id) > 1 || block.join) && html`<div className="ff-switch"><${Switch} checked=${block.join === "all"} label=${t("Wait for all incoming branches")}
            onChange=${e => change({join: e.target.checked ? "all" : null})}/></div>`}
        ${block.type === "agent" && html`<section className="ff-sec"><h3 className="ff-sec-title">${t("Model")}</h3>
            <${Choice} label=${t("Agent profile")} value=${block.profile} change=${value => change({profile: value})}
                none=${block.use ? t("As the preset ({value})", {value: preset?.profile ?? "default"}) : "default"}
                options=${profiles.filter(profile => profile.id !== "default").map(profile => ({value: profile.id, label: profile.name && profile.name !== profile.id ? profile.name + " (" + profile.id + ")" : profile.id}))}/>
            <${Choice} label=${t("Model profile")} value=${block.modelProfile} options=${modelChoices(models)}
                none=${modelOf(preset) ? t("As the preset ({value})", {value: modelOf(preset)}) : t("As the workflow ({value})", {value: definition.defaultModelProfile ?? t("The model of CodeAlta")})}
                change=${value => change(value ? {modelProfile: value, model: null, tier: null, reasoning: null} : {modelProfile: null})}/>
            ${(block.model || block.tier) && html`<p className="ff-hint">${t("workflow.json names the model directly: {model}", {model: [block.model ?? block.tier, block.reasoning].filter(Boolean).join(" · ")})}</p>`}</section>
            <${More} rows=${[
                {label: t("Reports for the completion report"), hint: t("Asks for root cause, changed files, checks… and adds them to the report of the run."),
                    checked: (block.report ?? preset?.report) === true, change: on => change({report: preset ? on : on || null})},
                {label: t("May start sub-sessions"), hint: t("Lets the agent hand parts of its task to sessions of its own."),
                    checked: block.subSessions === true, change: on => change({subSessions: on || null})}]}/>`}
        <div className="ff-actions" style=${{marginTop: 18}}><${Action} symbol="trash-2" variant="minimal" intent="danger" onClick=${() => { edit(d => removeBlock(d, id)); select(null); }} text=${t("Delete block")}/></div>
    </aside>`;
}

// The groups of the palette and the templates under their blocks: a template adds its block with fields filled in.
const paletteGroups = [
    {id: "agents", name: "Agents", symbol: "bot", tone: "rose"},
    {id: "steps", name: "Steps", symbol: "terminal", tone: "blue", types: ["script", "command", "checks", "wait", "flow", "exit"]},
    {id: "git", name: "Git", symbol: "git-compare", tone: "git", note: "The repository in the worktree of the run, whatever hosts it.", types: ["git"]},
    {id: "github", name: "GitHub", symbol: "github", tone: "hub", note: "The issue or pull request the run comes from.", types: ["labels", "comment", "github"]},
];
const templates = {
    labels: [["Set a label", "+ label", {add: ["label"]}], ["Remove a label", "− label", {remove: ["label"]}], ["Replace a label", "− old + new", {add: ["new"], remove: ["old"]}]],
    comment: [["Post the plan", "factory:plan", {body: "## Plan\n\n{plan.summary}", marker: "plan"}], ["Post the pull request", "Ready for review: {publish.pullRequest}", {body: "Ready for review: {publish.pullRequest}", marker: "review-ready"}]],
    git: [["Own arguments", "git …", {}], ["Diff against the base", "diff {base}", {args: "diff {base}"}], ["Log since the base", "log --oneline {base}..HEAD", {args: "log --oneline {base}..HEAD"}],
        ["Status", "status --short", {args: "status --short"}]],
    github: [["Diff of the pull request", "pr diff {number}", {args: "pr diff {number}"}], ["Wait for the checks", "pr checks {number} --watch", {args: "pr checks {number} --watch"}]],
};
// Where the canvas of a project was, kept on this computer.
const viewKey = alta => "factory.view." + (alta.context?.projectId ?? "");
// Which groups of the palette are open, kept for the editor on this computer.
const paletteKey = "factory.palette.open";
const openGroups = () => {
    try { return new Set(JSON.parse(globalThis.localStorage?.getItem(paletteKey) ?? "null") ?? ["agents", "steps", "outline"]); }
    catch { return new Set(["agents", "steps", "outline"]); }
};

// The blocks to add in groups that open and close, and the outline of the workflow. A row is dragged onto the board,
// or a click adds it after the selected block. A search opens the groups with a match and shows only what matches.
function Palette({presets, add, outline, selected, choose, problems}) {
    const [query, setQuery] = useState("");
    const [open, setOpen] = useState(openGroups);
    const toggle = id => setOpen(current => {
        const next = new Set(current);
        if (next.has(id)) next.delete(id); else next.add(id);
        try { globalThis.localStorage?.setItem(paletteKey, JSON.stringify([...next])); } catch { /* A window without storage forgets them. */ }
        return next;
    });
    const q = query.trim().toLowerCase();
    const fits = (...texts) => !q || texts.some(text => text?.toLowerCase().includes(q));
    const drag = (type, preset, fields) => e => {
        e.dataTransfer.setData("application/x-factory-block", JSON.stringify({type, preset: preset ? {origin: preset.origin, name: preset.name} : null, fields}));
        e.dataTransfer.effectAllowed = "copy";
    };
    const template = type => ([label, what, fields]) => html`<button type="button" key=${label} draggable="true"
        className=${"ff-pal-tpl ff-" + tones[type]} title=${t("Adds a {type} block filled in like this", {type: t(names[type])})}
        onClick=${() => add(type, null, fields)} onDragStart=${drag(type, null, fields)}><span>${t(label)}</span><code>${what}</code></button>`;
    const shownOf = (type, matchedBlock) => (templates[type] ?? []).filter(([label, what]) => matchedBlock || fits(t(label), what));
    const row = (key, type, name, hint, preset, matchedBlock) => {
        const shown = shownOf(type, matchedBlock);
        return html`<${Fragment} key=${key}>
            <button type="button" draggable="true" className=${"ff-pal ff-" + tones[type] + (preset ? " ff-pal-preset" : "")}
                title=${t("Drag onto the board, or click to add")} onClick=${() => add(type, preset)} onDragStart=${drag(type, preset)}>
                <span className="ff-symbol">${icon(symbols[type], 15)}</span><span className="ff-pal-name">${name}</span>
                ${preset ? html`<span className="ff-origin" title=${preset.path}>${preset.origin === "shared" ? t("shared") : t("project")}</span>` : html`<span className="ff-drag">${icon("grip-vertical", 14)}</span>`}
                <small>${hint}</small></button>
            ${shown.length > 0 && html`<div className="ff-tpls">${shown.map(template(type))}</div>`}
        <//>`;
    };
    // A group of a single block, such as Git, is that block: its templates are its rows, the first one the block as it comes.
    const rowsOf = group => group.types?.length === 1
        ? shownOf(group.types[0], fits(t(group.name), t(names[group.types[0]]), t(hints[group.types[0]]))).map(template(group.types[0]))
        : group.id === "agents"
        ? [fits(t(names.agent), t(hints.agent)) && row("agent", "agent", t(names.agent), t(hints.agent)),
            ...presets.filter(preset => fits(preset.displayName, preset.name, preset.description))
                .map(preset => row(preset.origin + "/" + preset.name, "agent", preset.displayName ?? preset.name, preset.description ?? "", preset))].filter(Boolean)
        : group.types.map(type => {
            const matched = fits(t(names[type]), t(hints[type]));
            const anyTemplate = (templates[type] ?? []).some(([label, what]) => fits(t(label), what));
            return (matched || anyTemplate) && row(type, type, t(names[type]), t(hints[type]), null, matched);
        }).filter(Boolean);
    const countOf = group => group.id === "agents" ? presets.length + 1 : group.types.length === 1
        ? templates[group.types[0]].length : group.types.reduce((n, type) => n + 1 + (templates[type]?.length ?? 0), 0);
    const count = id => problems.filter(problem => problem.block === id).length;
    const sections = paletteGroups.map(group => {
        const rows = rowsOf(group);
        if (q && rows.length === 0) return null;
        const expanded = q ? true : open.has(group.id);
        return html`<section key=${group.id} className="ff-acc-sec">
            <button type="button" className=${"ff-acc ff-" + group.tone} aria-expanded=${expanded} onClick=${() => toggle(group.id)}>
                ${icon("chevron-right", 13)}<span className="ff-acc-sym">${icon(group.symbol, 13)}</span><span className="ff-acc-name">${t(group.name)}</span>
                <span className="ff-acc-count">${q ? rows.length : countOf(group)}</span></button>
            ${expanded && html`<div className="ff-acc-body">${group.note && html`<p className="ff-acc-note">${t(group.note)}</p>`}${group.types?.length === 1 ? html`<div className="ff-tpls ff-tpls-own">${rows}</div>` : rows}</div>`}</section>`;
    }).filter(Boolean);
    const outlineOpen = open.has("outline");
    return html`<aside className="ff-side">
        <div className="ff-search">${icon("search", 14)}<${InputGroup} type="search" value=${query} placeholder=${t("Find a block, preset or template")} aria-label=${t("Find a block, preset or template")}
            onChange=${e => setQuery(e.target.value)}/></div>
        <p className="ff-side-hint">${t("Drag onto the board, or click to add after the selected block.")}</p>
        ${sections}
        ${sections.length === 0 && html`<p className="ff-hint" style=${{padding: "6px 4px"}}>${t("Nothing matches.")}</p>`}
        <section className="ff-acc-sec">
            <button type="button" className="ff-acc ff-acc-plain" aria-expanded=${outlineOpen} onClick=${() => toggle("outline")}>
                ${icon("chevron-right", 13)}<span className="ff-acc-name">${t("Outline")}</span><span className="ff-acc-count">${outline.length}</span></button>
            ${outlineOpen && html`<div className="ff-acc-body">${outline.map(b => html`<button type="button" key=${b.id} className=${"ff-outline-row ff-" + tones[b.type]} aria-pressed=${b.id === selected} onClick=${() => choose(b.id)}>
                <span className="ff-symbol">${icon(symbols[b.type], 12)}</span><span>${b.label || b.id}</span>
                ${count(b.id) > 0 && html`<span className="ff-bad" title=${count(b.id) === 1 ? t("1 problem") : t("{count} problems", {count: count(b.id)})}>${icon("triangle-alert", 13)}${count(b.id)}</span>`}</button>`)}</div>`}
        </section>
    </aside>`;
}

// What is wrong with the workflow, in a list under the bar: a click shows the block.
function ProblemList({problems, definition, show}) {
    const typeOf = id => id === START ? "start" : definition.blocks.find(b => b.id === id)?.type;
    return html`<div className="ff-popover ff-pop-right" role="dialog" aria-label=${t("Problems")}>
        <h4>${t("Problems of this workflow")}</h4>
        ${problems.map((problem, index) => {
            const text = problem.port ? null : said(problem.message);
            const named = problem.block && text?.startsWith(problem.block + ":");
            return html`<button type="button" key=${index} className="ff-problem-row" onClick=${() => show(problem.block)}>${icon("triangle-alert", 15)}
                <span>${problem.port ? html`<b>${problem.block}</b>: ${rich("port {port} is not connected", {port: html`<code>${problem.port}</code>`})}`
                    : named ? html`<b>${problem.block}</b>${text.slice(problem.block.length)}` : text}</span>
                <small>${problem.port ? t(stops[typeOf(problem.block)] ?? stops.agent) + " " : ""}${problem.block ? t("Click to show the block.") : ""}</small></button>`;
        })}
        <p className="ff-hint ff-pop-note">${t("Save still writes the file; runs refuse to start until the problems are fixed.")}</p></div>`;
}

// What can be done with the workflow chosen in the bar: rename or move it, duplicate it, delete it.
function WorkflowMenu({name, popup, setPopup, ready, busy, rename, duplicate, remove}) {
    const [renaming, setRenaming] = useState(name);
    useEffect(() => { setRenaming(name); }, [name, popup]);
    const why = ready ? undefined : t("Save or discard the changes first.");
    return html`<span className="ff-pop-anchor">
        <${Action} variant="minimal" symbol="ellipsis" className="ff-pop-button" aria-label=${t("Workflow actions")} title=${t("Workflow actions")} aria-expanded=${popup != null}
            onClick=${() => setPopup(popup ? null : "menu")}/>
        ${popup === "menu" && html`<div className="ff-popover ff-menu" role="menu">
            <${Action} variant="minimal" role="menuitem" symbol="pencil" disabled=${!ready || busy} title=${why} onClick=${() => setPopup("rename")} text=${t("Rename or move…")}/>
            <${Action} variant="minimal" role="menuitem" symbol="copy" disabled=${!ready || busy} title=${why} onClick=${() => { setPopup(null); duplicate(); }} text=${t("Duplicate")}/>
            <${Action} variant="minimal" role="menuitem" symbol="trash-2" intent="danger" disabled=${!ready || busy} title=${why} onClick=${() => setPopup("delete")} text=${t("Delete workflow…")}/></div>`}
        ${popup === "rename" && html`<div className="ff-popover ff-menu-form" role="dialog" aria-label=${t("Rename or move…")}>
            <${Field} label=${t("Name of the workflow")}><${Text} autoFocus value=${renaming} change=${setRenaming} spellCheck=${false}
                onKeyDown=${e => { if (e.key === "Enter" && workflowName.test(renaming.trim()) && renaming.trim() !== name) rename(renaming.trim()); if (e.key === "Escape") setPopup(null); }}/><//>
            <p className="ff-hint" style=${{marginTop: 4}}>${rich("A name that starts with {shared} moves it to the shared workflows.", {shared: html`<code>shared/</code>`})}</p>
            <div className="ff-actions"><${Action} intent="primary" disabled=${busy || !workflowName.test(renaming.trim()) || renaming.trim() === name} onClick=${() => rename(renaming.trim())} text=${t("Rename")}/>
                <${Action} variant="minimal" onClick=${() => setPopup(null)} text=${t("Cancel")}/></div></div>`}
        ${popup === "delete" && html`<div className="ff-popover ff-menu-form" role="dialog" aria-label=${t("Delete workflow…")}>
            <p>${rich("Delete the workflow {name}? Its folder goes, with its scripts.", {name: html`<b>${name}</b>`})}</p>
            <div className="ff-actions"><${Action} intent="danger" disabled=${busy} onClick=${remove} text=${t("Confirm delete")}/>
                <${Action} variant="minimal" onClick=${() => setPopup(null)} text=${t("Cancel")}/></div></div>`}
    </span>`;
}

function reportMarkdown(report) {
    return "# " + report.title + "\n" + report.sections.map(section =>
        "\n## " + said(section.heading) + "\n" + section.lines.map(line => (section.lines.length === 1 ? "" : "- ") + line + "\n").join("")).join("");
}

// A choice among a few values as a row of buttons, as CodeAlta shows the views of a tab.
function Segmented({value, change, options, fill, label}) {
    return html`<div className=${"ff-seg" + (fill ? " ff-seg-fill" : "")} role="tablist" aria-label=${label}>
        ${options.map(option => html`<button type="button" key=${option.value} role="tab" aria-selected=${option.value === value}
            onClick=${() => change(option.value)}>${option.icon && icon(option.icon, 14)}${option.label}${option.end}</button>`)}</div>`;
}

// A small rounded label: where a run comes from, its workflow, base, time or key.
const Chip = ({symbol, mono, title, children}) => html`<span className=${"ff-chip" + (mono ? " ff-mono" : "")} title=${title}>${symbol && icon(symbol, 12)}${children}</span>`;

const sourceSymbols = {issue: "circle-dot", pr: "git-pull-request", workItem: "list-todo", text: "text"};
// Where a run comes from: Issue #12, PR #15, a work item, or free text.
function SourceChip({run}) {
    const kind = kindOfSource(run);
    return html`<${Chip} symbol=${sourceSymbols[kind]} title=${run.source?.title}>${kind === "text" ? t("Text")
        : html`${kind === "issue" ? t("Issue") : kind === "pr" ? t("PR") : t("Work item")} <b>${kind === "workItem" ? "" : "#"}${run.source.id}</b>`}<//>`;
}

// How a run was started: in the canvas, by a rule of triggers.json, by an agent in its session, or with alta factory
// start without a session (a terminal, or a script of an automation).
const originSymbols = {canvas: "mouse-pointer-click", trigger: "zap", agent: "bot", alta: "terminal"};
function originOf(run) {
    const origin = run.origin;
    if (!origin) return null;
    if (origin.kind === "canvas") return {symbol: originSymbols.canvas, text: t("Canvas"), title: t("Started in the Factory canvas")};
    if (origin.kind === "trigger") return {symbol: originSymbols.trigger, text: t("Trigger {id}", {id: origin.id ?? ""}), title: t("Started by a rule of triggers.json")};
    if (origin.kind === "agent") return {symbol: originSymbols.agent, text: t("Agent"), title: t("Started by an agent in its session")};
    return {symbol: originSymbols.alta, text: t("alta command"), title: t("Started with alta factory start, from a terminal or a script of an automation")};
}
const OriginChip = ({run}) => {
    const origin = originOf(run);
    return origin && html`<${Chip} symbol=${origin.symbol} title=${origin.title}>${origin.text}<//>`;
};

const when = time => new Date(time).toLocaleString(language(), {dateStyle: "short", timeStyle: "short"});

function ago(time, now) {
    const minutes = Math.round((now - time) / 60000);
    return minutes < 1 ? t("just now") : minutes < 60 ? t("{count} min ago", {count: minutes})
        : minutes < 1440 ? t("{count} h ago", {count: Math.round(minutes / 60)}) : when(time);
}

const lasted = (run, now) => span(at(run.createdAt), run.endedAt ? at(run.endedAt) : now);

// The marks of the bar of a run: every block of its workflow in the order of the flow, or without the workflow the
// blocks it reached. A subflow is one mark, in the most urgent state of its blocks.
function marksOf(run, definition) {
    const latest = latestBlocks(run);
    let ids = [...new Set(run.blocks.map(b => b.block.split(".")[0]))];
    if (definition) {
        const view = viewOf(definition).definition;
        const depth = depthsOf(view);
        ids = view.blocks.filter(b => b.type !== "exit").map(b => b.id).sort((a, b) => depth[a] - depth[b]);
    }
    return ids.map(id => ({id, status: subflowState({blocks: Object.keys(latest).filter(k => k === id || k.startsWith(id + "."))}, latest)?.status}));
}

// Where a run stands in words, and the bar of its blocks.
function Standing({run, marks}) {
    const last = [...run.blocks].reverse().find(b => live.includes(b.status) || b.status === "failed");
    const verbs = {running: t("works"), asking: t("asks you"), waiting: t("waits for your decision"), failed: t("failed")};
    return html`<div className="ff-stands">${run.status === "finished" ? html`${t("Finished")} · <b>${t("{count} steps", {count: run.blocks.length})}</b>`
        : run.status === "cancelled" ? html`${t("Cancelled at")} <b>${run.blocks[run.blocks.length - 1]?.block ?? "—"}</b>`
        : last ? html`<b>${last.block}</b> ${verbs[last.status]}${last.round > 0 ? " · " + t("round {round}", {round: last.round + 1}) : ""}` : ""}</div>
        <div className="ff-marks" aria-hidden="true">${marks.map(mark => html`<i key=${mark.id} className=${mark.status ? "ff-mark-" + mark.status : ""} title=${mark.id}></i>`)}</div>`;
}

// What a person can do with a run from its row: answer, decide, retry, or stop it.
function RowActions({run, definition, invoke, busy, answer, decide}) {
    const [stopping, setStopping] = useState(false);
    const action = actionOf(run, definition);
    if (action?.kind === "answer") return html`<${Action} intent="primary" symbol="message-square" iconSize=${13} onClick=${() => answer(run.id, action.block)} text=${t("Answer")}/>`;
    if (action?.kind === "decide") return html`<${Action} intent="primary" symbol="hand" iconSize=${13} onClick=${() => decide(run.id, action.block)} text=${t("Decide…")}/>`;
    if (action?.kind === "retry") return html`<${Action} symbol="rotate-cw" iconSize=${13} disabled=${busy}
        onClick=${() => invoke("runs.retry", {runId: run.id, block: action.block})} text=${t("Retry")}/>`;
    if (action?.kind === "cancel") return stopping
        ? html`<${Action} intent="danger" disabled=${busy} title=${t("Cancel this run? Its commands are stopped. The sessions of its agents and its worktree stay.")}
            onClick=${async () => { await invoke("runs.cancel", {runId: run.id}); setStopping(false); }} text=${t("Cancel the run")}/>
            <${Action} variant="minimal" symbol="x" title=${t("Let it run")} aria-label=${t("Let it run")} onClick=${() => setStopping(false)}/>`
        : html`<${Action} variant="minimal" symbol="square" iconSize=${12} title=${t("Cancel the run")} aria-label=${t("Cancel the run")} onClick=${() => setStopping(true)}/>`;
    return null;
}

function RunRow({run, definition, workflows, now, open, ...acts}) {
    const flow = flowOf(run, workflows);
    const stop = e => e.stopPropagation();
    return html`<div role="row" tabIndex="0" className="ff-row" onClick=${open} onKeyDown=${e => { if (e.key === "Enter") open(); }}>
        <span role="cell"><${StateTag} status=${runState(run)}/></span>
        <div role="cell" className="ff-row-task"><b title=${run.task}>${headline(run)}</b>
            <div className="ff-sub"><${SourceChip} run=${run}/><${OriginChip} run=${run}/>
                ${run.concurrencyKey && run.concurrencyKey !== "default" && html`<${Chip} symbol="key-round" title=${t("Concurrency key")}>${run.concurrencyKey}<//>`}
                <span className="ff-mono ff-hint">${run.id}</span></div></div>
        <div role="cell" className="ff-cell ff-c-wf"><b>${displayOf(flow, workflows)}</b><div className="ff-mono">${flow}</div></div>
        <div role="cell" className="ff-cell"><${Standing} run=${run} marks=${marksOf(run, definition)}/></div>
        <div role="cell" className="ff-cell">${ago(at(run.createdAt), now)}<div className="ff-inline">${icon("clock", 12)}${lasted(run, now)}</div></div>
        <div role="cell" className="ff-row-actions" onClick=${stop} onKeyDown=${stop}><${RowActions} run=${run} definition=${definition} open=${open} ...${acts}/></div>
    </div>`;
}

// All runs of the project: counts that filter, a search, and groups. A click on a run shows it on its workflow.
function RunsOverview({runs, workflows, plans, listing, change, open, now, ...acts}) {
    const [closed, setClosed] = useState([]);
    const set = patch => change({...listing, ...patch});
    const counts = countsOf(runs, listing.workflow, workflows);
    const groups = groupRuns(runs, listing, workflows);
    const tiles = [["needs", "ff-tile-warn", t("Need you")], ["running", "ff-tile-run", t("Running")], ["failed", "ff-tile-bad", t("Failed")],
        ["finished", "ff-tile-ok", t("Finished")], ["all", "", t("All runs")]];
    const head = html`<div className="ff-row ff-row-head" role="row">${[t("State"), t("Run"), t("Workflow"), t("Where it stands"), t("Started"), ""]
        .map((label, index) => html`<span key=${index} role="columnheader" className=${index === 2 ? "ff-c-wf" : ""}>${label}</span>`)}</div>`;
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
            <span className="ff-grow"></span>
            ${listing.filter !== "all" && html`<${Action} variant="minimal" symbol="x" onClick=${() => set({filter: "all"})} text=${t("Clear filter")}/>`}
        </div>
        ${runs.length === 0 ? html`<div className="ff-runs-empty"><${NonIdealState} icon=${icon("list", 40)} description=${t("No runs yet")}/></div>`
        : groups.length === 0 ? html`<div className="ff-runs-empty"><${NonIdealState} icon=${icon("search", 40)} description=${t("No run matches")}/></div>`
        : groups.map(group => {
            const expanded = !closed.includes(group.key);
            return html`<section key=${listing.group + ":" + group.key} className="ff-group" role="table" aria-label=${group.title}>
                <button type="button" className="ff-group-head" aria-expanded=${expanded}
                    onClick=${() => setClosed(expanded ? [...closed, group.key] : closed.filter(key => key !== group.key))}>
                    ${icon(expanded ? "chevron-down" : "chevron-right", 14)}<b>${group.title}</b><span className="ff-hint">${group.runs.length}${group.hint ? " · " + group.hint : ""}</span></button>
                ${expanded && head}
                ${expanded && group.runs.map(run => html`<${RunRow} key=${run.id} run=${run} definition=${plans[run.id]} workflows=${workflows} now=${now}
                    open=${() => open(run.id)} ...${acts}/>`)}
            </section>`;
        })}
    </div>`;
}

// The head of a run on its board: back to all runs, the run and its state, the way to the runs beside it, and what it comes from.
function RunHead({run, workflows, position, count, step, back, toEditor, openLink, invoke, busy, now}) {
    const [stopping, setStopping] = useState(false);
    useEffect(() => { setStopping(false); }, [run.id]);
    const flow = flowOf(run, workflows);
    const kind = kindOfSource(run);
    return html`<div className="ff-detail-head">
            <${Action} variant="minimal" symbol="arrow-left" onClick=${back} text=${t("All runs")}/>
            <span className="ff-divider"></span>
            <h2 title=${run.task}>${headline(run)}</h2><${StateTag} status=${runState(run)}/>
            <span className="ff-grow"></span>
            ${position >= 0 && html`<span className="ff-hint">${t("{index} of {count}", {index: position + 1, count})}</span>`}
            <${Action} variant="minimal" symbol="chevron-left" disabled=${position <= 0} title=${t("Previous run")} aria-label=${t("Previous run")} onClick=${() => step(-1)}/>
            <${Action} variant="minimal" symbol="chevron-right" disabled=${position < 0 || position >= count - 1} title=${t("Next run")} aria-label=${t("Next run")} onClick=${() => step(1)}/>
            ${run.source?.url && html`<${Action} symbol="external-link" iconSize=${13} title=${run.source.url} onClick=${() => openLink(run.source.url)}
                text=${kind === "pr" ? t("PR #{number}", {number: run.source.id}) : kind === "issue" ? t("Issue #{number}", {number: run.source.id}) : t("Open source")}/>`}
            <${Action} symbol="pencil" disabled=${!workflows.some(w => w.name === flow)} title=${workflows.some(w => w.name === flow) ? "" : t("The workflow of this run no longer exists.")}
                onClick=${() => toEditor(flow)} text=${t("Open in editor")}/>
            ${(run.status === "running" || run.status === "blocked") && (stopping
                ? html`<${Action} intent="danger" disabled=${busy} title=${t("Cancel this run? Its commands are stopped. The sessions of its agents and its worktree stay.")}
                    onClick=${async () => { await invoke("runs.cancel", {runId: run.id}); setStopping(false); }} text=${t("Cancel the run")}/>
                    <${Action} variant="minimal" onClick=${() => setStopping(false)} text=${t("Let it run")}/>`
                : html`<${Action} symbol="square" iconSize=${12} onClick=${() => setStopping(true)} text=${t("Cancel run")}/>`)}
        </div>
        <div className="ff-detail-meta">
            <${SourceChip} run=${run}/>
            <${OriginChip} run=${run}/>
            <${Chip} symbol="workflow"><b>${displayOf(flow, workflows)}</b><//>
            <${Chip} mono>${run.id}<//>
            ${run.targetCommit && html`<${Chip} symbol="git-branch">${run.targetBranch} · ${run.targetCommit.slice(0, 10)}<//>`}
            <${Chip} symbol="clock" title=${when(at(run.createdAt))}>${ago(at(run.createdAt), now)} · ${lasted(run, now)}<//>
            ${run.concurrencyKey && html`<${Chip} symbol="key-round" title=${t("Concurrency key")}>${run.concurrencyKey}<//>`}
        </div>`;
}

// The output of a block to read: its text as Markdown, the output of a command as text, and the JSON on request.
function Output({text, shortened}) {
    const [raw, setRaw] = useState(false);
    const sections = sectionsOf(text);
    return html`<div className="ff-output">
        ${sections.length === 0 ? html`<p className="ff-hint">${t("No output")}</p>` : sections.map((section, index) => html`<div key=${index}>
            ${section.title && html`<h4>${section.title}</h4>`}
            ${section.kind === "markdown" ? html`<div className="ff-md"><${Markdown} source=${section.content}/></div>` : html`<${Code} code=${section.content} language=${section.language}/>`}</div>`)}
        ${shortened && html`<p className="ff-hint">${t("The output is shortened.")}</p>`}
        ${text != null && html`<${Action} variant="minimal" symbol="braces" iconSize=${12} active=${raw} onClick=${() => setRaw(!raw)} text=${t("As JSON")}/>`}
        ${raw && html`<${Code} code=${pretty(text)} language="json"/>`}
    </div>`;
}

const answeredIn = {source: "Answer in the issue", session: "Answer in the session", canvas: "Answer in the canvas"};

// What an agent of a block asked and what the person answered, and while it asks, the field for the answer. An
// answer goes to the agent's session; for a run from an issue or pull request it goes there too.
function Dialog({run, block, source, invoke, busy, sent}) {
    const [answer, setAnswer] = useState("");
    // A run of a service before the dialog was kept has only the open question.
    const entries = block.dialog?.length ? block.dialog : block.question ? [{question: block.question}] : [];
    if (entries.length === 0) return null;
    const send = async () => { if (await invoke("runs.answer", {runId: run.id, block: block.block, answer})) { setAnswer(""); sent?.(); } };
    return html`<div className="ff-qa-list">${entries.map((entry, index) => html`<div key=${index} className="ff-qa">
            <div className="ff-q"><span className="ff-label">${t("Question")}</span><div className="ff-md"><${Markdown} source=${entry.question}/></div></div>
            ${entry.answer != null && html`<div className="ff-a"><span className="ff-label">${t(answeredIn[entry.answeredIn] ?? "Answer in the session")}</span>
                ${entry.answer ? html`<div className="ff-md"><${Markdown} source=${entry.answer}/></div>` : html`<p className="ff-hint">${t("Marked as answered without a comment.")}</p>`}</div>`}
        </div>`)}
        ${block.status === "asking" && html`<div className="ff-answer ff-foot">
            <${TextArea} fill className="ff-prose" value=${answer} placeholder=${t("Your answer")} aria-label=${t("Your answer")} onChange=${e => setAnswer(e.target.value)}/>
            ${block.questionUrl && html`<p className="ff-hint">${t("The answer also goes to {source} as a comment, and the label {tag} is removed.",
                {source: (source?.kind === "pr" ? t("pull request") : t("issue")) + " #" + (source?.id ?? ""), tag: run.questionTag || "needs-info"})}</p>`}
            <div className="ff-actions"><${Action} intent="primary" symbol="send" disabled=${busy || !answer.trim()} onClick=${send} text=${t("Send answer")}/></div>
        </div>`}
    </div>`;
}

// What a person decides at a wait block: its text, the outputs of the blocks that lead to it as the basis, a note for
// the blocks that follow, and its ports.
function Decision({run, block, definition, invoke, busy, decided}) {
    const [note, setNote] = useState("");
    const [basis, setBasis] = useState({});
    const [showBasis, setShowBasis] = useState(false);
    const spec = definition?.blocks.find(b => b.id === block.block);
    const sources = definition ? [...new Set(definition.connections.filter(c => c.to === block.block && c.from !== START).map(c => c.from))] : [];
    const rows = sources.map(id => [...run.blocks].reverse().find(b => b.block === id && b.status === "done")).filter(Boolean);
    const read = rows.map(row => row.block + "#" + row.round).join(",");
    useEffect(() => {
        rows.forEach(async row => {
            const output = await invoke("runs.output", {runId: run.id, block: row.block, round: row.round}, false);
            if (output) setBasis(current => ({...current, [row.block]: output}));
        });
    }, [run.id, read]);
    const ports = definition ? portsOf(block.block, definition) : [];
    const decide = async port => { if (await invoke("runs.decide", {runId: run.id, block: block.block, port, note: note || null})) decided?.(); };
    // With a brief, the outputs it was written from are folded; without one they are what the person decides on.
    const summing = spec?.summarize === true;
    const folded = summing && !showBasis;
    return html`<div className="ff-decision">
        ${spec?.prompt && html`<div className="ff-md ff-ask"><${Markdown} source=${spec.prompt}/></div>`}
        ${block.brief ? html`<div className="ff-brief"><span className="ff-label">${t("What it is about")}</span><div className="ff-md"><${Markdown} source=${block.brief}/></div></div>`
            : summing && !block.reason && html`<p className="ff-hint ff-inline"><${Spinner} size=${12}/>${t("An agent sums up what the decision is about…")}</p>`}
        ${summing && rows.length > 0 && html`<${Action} variant="minimal" symbol=${showBasis ? "chevron-down" : "chevron-right"} iconSize=${12} onClick=${() => setShowBasis(!showBasis)}
            text=${t("The outputs it is based on: {blocks}", {blocks: rows.map(row => row.block).join(", ")})}/>`}
        ${!folded && rows.map(row => html`<div key=${row.block} className="ff-basis"><span className="ff-label">${t("From {block}", {block: row.block})}</span>
            ${basis[row.block] ? html`<${Output} text=${basis[row.block].text} shortened=${basis[row.block].shortened}/>` : html`<${Spinner} size=${16}/>`}</div>`)}
        <div className="ff-foot"><${Field} label=${t("Note for the blocks that follow")}><${Text} value=${note} change=${setNote}/><//>
            <div className="ff-actions">${ports.map((port, index) => html`<${Action} key=${port} intent=${index === 0 ? "primary" : "none"} disabled=${busy}
                onClick=${() => decide(port)} text=${port}/>`)}</div></div>
    </div>`;
}

// One step of a run to read in full, in a large dialog over the canvas like the one that starts a run: what its agent
// asked and was answered, its result or the output of its command, or what a person decides there, with the answer
// field or the decision at its foot. The arrows go to the step before or after it. Not aria-modal: CodeAlta holds every
// tab of the window while a modal dialog is open.
// What the checks of a Quality gates block found in a run: each with ✓, ✗ or not run and how long it took, the end of
// the output of one that failed, and where the run goes on with it.
function ChecksResult({text, run, block, definition}) {
    let result;
    try { result = JSON.parse(text); } catch { return html`<${Output} text=${text}/>`; }
    const checks = result.checks ?? [];
    // Where fail leads to a block, that block runs again with the output; to the end, the run simply ends.
    const to = definition?.connections.find(c => c.from === block.block && c.port === "fail")?.to;
    const next = to && to !== END ? to : null;
    const round = next ? Math.max(-1, ...run.blocks.filter(b => b.block === next).map(b => b.round)) + 2 : 0;
    return html`<div className="ff-checks-run">
        <p className="ff-hint">${result.summary}</p>
        ${checks.map(check => html`<div key=${check.name} className=${"ff-crun ff-crun-" + check.status}>
            <span className="ff-crun-ico">${icon(check.status === "pass" ? "circle-check" : check.status === "fail" ? "circle-x" : "circle-minus", 16)}</span>
            <b className="ff-mono">${check.name}</b><span className="ff-hint">${check.status === "skip" ? t("not run") : check.seconds + " s"}</span>
            ${check.status === "fail" && check.output && html`<div className="ff-crun-out"><${Code} code=${check.output} language="text"/></div>`}</div>`)}
        ${result.failed && next && html`<div className="ff-info">${icon("undo-2", 14)}<span>${rich("{block} runs again, round {round}, with the output of {check}. The run stops when a block reaches the round limit ({limit}).",
            {block: html`<b>${next}</b>`, round: String(round), check: html`<b>${result.failed}</b>`, limit: String(definition?.maxRounds || 3)})}</span></div>`}
    </div>`;
}

function StepView({run, block, definition, invoke, busy, close, go, openSession, openLink}) {
    const [output, setOutput] = useState(null);
    const spec = definition?.blocks.find(b => b.id === block.block);
    // A Quality gates block keeps what its checks found also when its fail leads nowhere and it failed.
    const gates = spec?.type === "checks";
    useEffect(() => {
        setOutput(null);
        if (block.status === "done" || gates && block.status === "failed")
            invoke("runs.output", {runId: run.id, block: block.block, round: block.round}, false).then(result => setOutput(result));
    }, [run.id, block.block, block.round, block.status]);
    const source = run.source && run.source.kind !== "text" ? run.source : null;
    // The steps as the Steps tab lists them, the newest first.
    const order = [...run.blocks].reverse();
    const place = order.findIndex(b => b.block === block.block && b.round === block.round);
    const neighbour = delta => order[place + delta] && go(order[place + delta]);
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section className="ff-dialog ff-stepview" role="dialog" aria-label=${block.block} onKeyDown=${e => { if (e.key === "Escape") close(); }}>
        <header className="ff-stepview-head">
            <div className="ff-stepview-title"><h2>${block.block}</h2><${StateTag} status=${block.status}>${block.port ? " → " + block.port : ""}<//>
                ${spec?.use && html`<${Chip} symbol="bot" title=${t("The version of the preset this run started with")}>${t("Preset {name}", {name: spec.use})}${spec.useVersion ? " · " + spec.useVersion : ""}<//>`}
                <span className="ff-hint">${headline(run)}${block.round > 0 ? " · " + t("Round {round}", {round: block.round + 1}) : ""}</span></div>
            <div className="ff-actions">
                ${block.questionUrl && html`<${Action} variant="minimal" symbol="external-link" iconSize=${13} title=${block.questionUrl} onClick=${() => openLink(block.questionUrl)}
                    text=${t("Question in issue #{number}", {number: source?.id ?? ""})}/>`}
                ${block.session && html`<${Action} variant="minimal" symbol="message-square" iconSize=${13} title=${t("The whole conversation of the agent")}
                    onClick=${() => openSession(block.session)} text=${t("View in session")}/>`}
                <${Action} variant="minimal" symbol="chevron-up" disabled=${place <= 0} title=${t("Newer step")} aria-label=${t("Newer step")} onClick=${() => neighbour(-1)}/>
                <${Action} variant="minimal" symbol="chevron-down" disabled=${place < 0 || place >= order.length - 1} title=${t("Older step")} aria-label=${t("Older step")} onClick=${() => neighbour(1)}/>
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></div>
        </header>
        <div className="ff-stepview-body"><div className="ff-reading">
            ${block.reason && html`<p className="ff-reason">${said(block.reason)}</p>`}
            <${Dialog} run=${run} block=${block} source=${source} invoke=${invoke} busy=${busy} sent=${close}/>
            ${block.status === "waiting" && html`<${Decision} run=${run} block=${block} definition=${definition} invoke=${invoke} busy=${busy} decided=${close}/>`}
            ${gates && (block.status === "done" || block.status === "failed") && output?.text ? html`<${ChecksResult} text=${output.text} run=${run} block=${block} definition=${definition}/>`
                : block.status === "done" && (output ? html`<${Output} text=${output.text} shortened=${output.shortened}/>` : html`<${Spinner} size=${20}/>`)}
            ${block.status === "failed" && html`<div className="ff-foot"><div className="ff-actions"><${Action} symbol="rotate-cw" iconSize=${13} disabled=${busy}
                onClick=${async () => { if (await invoke("runs.retry", {runId: run.id, block: block.block})) close(); }} text=${t("Retry")}/></div></div>`}
        </div></div>
    </section>`;
}

// What the card of a step says in one or two lines, and the button that opens it to read.
function stepLine(block, type) {
    const open = block.dialog?.findLast?.(entry => entry.answer == null)?.question ?? block.question;
    if (block.status === "asking") return {line: open ?? t("asks you something"), action: t("Answer…"), symbol: "message-square", primary: true};
    if (block.status === "waiting") return {line: t("waits for your decision"), action: t("Decide…"), symbol: "hand", primary: true};
    if (block.status === "done") return {line: null, action: type === "agent" || type === "wait" ? t("Read") : t("Show output"), symbol: type === "agent" ? "book-open" : "file-output"};
    if (block.status === "failed") return {line: null, action: t("Details"), symbol: "file-output"};
    return {line: null, action: null};
}

// The run beside its board: its steps as a timeline, its details, and the completion report.
function RunPanel({run, definition, workflows, invoke, busy, back, view, reading, now, highlight, openSession}) {
    const [tab, setTab] = useState("steps");
    const [report, setReport] = useState(null);
    const list = useRef(null);
    useEffect(() => { setReport(null); setTab("steps"); }, [run.id]);
    useEffect(() => { if (highlight) setTab("steps"); }, [highlight]);
    useEffect(() => {
        if (tab === "report" && run.status === "finished" && !report) invoke("runs.report", {runId: run.id}, false).then(result => setReport(result));
    }, [tab, run.id, run.status]);
    useEffect(() => { list.current?.querySelector(".ff-hl")?.scrollIntoView({block: "nearest"}); }, [highlight, tab]);
    const typeOf = id => definition?.blocks.find(b => b.id === id)?.type;
    const source = run.source && run.source.kind !== "text" ? run.source : null;
    const state = runState(run);
    // The step a click on the board points at: the newest of the block, or of the blocks of a subflow.
    const pointed = highlight ? [...run.blocks].reverse().find(b => b.block === highlight || b.block.startsWith(highlight + ".")) : null;
    const flow = flowOf(run, workflows);

    const steps = html`
        ${run.error && html`<p className="ff-reason" style=${{marginBottom: 8}}>${said(run.error)}</p>`}
        <${Callout} compact className="ff-now" intent=${intents[state] ?? "none"} icon=${null} title=${t("Now")}>
            ${run.status === "finished" ? html`<p>${icon("circle-check", 14)}${t("Finished after {time}", {time: lasted(run, now)})}</p>`
            : run.status === "cancelled" ? html`<p>${icon("circle-slash", 14)}${t("Cancelled after {time}", {time: lasted(run, now)})}</p>`
            : run.blocks.filter(block => live.includes(block.status) || block.status === "failed").map(block => html`<p key=${block.block + "#" + block.round}>
                ${block.status === "running" ? html`<${Spinner} size=${12}/>` : icon(block.status === "failed" ? "circle-x" : "circle-help", 14)}
                <b>${block.block}</b> ${block.status === "running" ? t("works for {time}", {time: span(at(block.startedAt), now)})
                    : block.status === "asking" ? t("asks you something") : block.status === "waiting" ? t("waits for your decision") : t("has failed")}
                ${block.round > 0 ? " · " + t("round {round}", {round: block.round + 1}) : ""}</p>`)}
        <//>
        <h3>${t("Steps, the newest first")}</h3>
        <div className="ff-timeline" ref=${list}>${[...run.blocks].reverse().map(block => {
            const key = block.block + "#" + block.round;
            const {line, action, symbol, primary} = stepLine(block, typeOf(block.block));
            const time = block.status === "cancelled" ? "" : block.endedAt ? t("took {time}", {time: span(at(block.startedAt), at(block.endedAt))}) : block.status === "failed" ? "" : t("for {time}", {time: span(at(block.startedAt), now)});
            return html`<div key=${key} className=${"ff-tl ff-" + block.status + (block === pointed ? " ff-hl" : "") + (key === reading ? " ff-reading-now" : "")}>
                <section className="alta-card bp6-card ff-step">
                <header><strong title=${block.block}>${block.block}</strong><${StateTag} status=${block.status}>${block.port ? " → " + block.port : ""}<//></header>
                <p className="ff-hint">${[block.round > 0 ? t("Round {round}", {round: block.round + 1}) : "", time].filter(Boolean).join(" · ")}</p>
                ${line && html`<p className="ff-step-line">${line}</p>`}
                ${block.reason && html`<p className="ff-reason ff-step-line">${said(block.reason)}</p>`}
                ${(action || block.status === "failed" || block.session) && html`<div className="ff-actions" style=${{marginTop: 8}}>
                    ${action && html`<${Action} intent=${primary ? "primary" : "none"} variant=${primary ? undefined : "minimal"} symbol=${symbol} iconSize=${13}
                        onClick=${() => view(block)} text=${action}/>`}
                    ${block.session && html`<${Action} variant="minimal" symbol="message-square" iconSize=${13} title=${t("The whole conversation of the agent")}
                        onClick=${() => openSession(block.session)} text=${t("Open session")}/>`}
                    ${block.status === "failed" && html`<${Action} symbol="rotate-cw" iconSize=${13} disabled=${busy}
                        onClick=${() => invoke("runs.retry", {runId: run.id, block: block.block})} text=${t("Retry")}/>`}
                </div>`}
                </section></div>`;
        })}</div>`;

    const fact = (label, value) => value && html`<div className="ff-fact"><span>${label}</span><div>${value}</div></div>`;
    const details = html`
        ${fact(t("Task"), html`<p className="ff-prose-text">${run.task}</p>`)}
        ${fact(t("Source"), html`<${SourceChip} run=${run}/>${source?.title ? " " + source.title : ""}`)}
        ${fact(t("Started by"), originOf(run) && html`<span title=${originOf(run).title}>${originOf(run).text}</span>
            ${run.origin.kind === "agent" && run.origin.id && html` <${Action} variant="minimal" symbol="message-square" iconSize=${13} onClick=${() => openSession(run.origin.id)} text=${t("Open session")}/>`}`)}
        ${fact(t("Workflow"), html`${displayOf(flow, workflows)} <span className="ff-hint">· ${t("version of the run")}</span>`)}
        ${fact(t("Base"), run.targetCommit && html`<span className="ff-mono">${run.targetBranch} · ${run.targetCommit.slice(0, 10)}</span>`)}
        ${fact(t("Concurrency key"), run.concurrencyKey && html`<span className="ff-mono">${run.concurrencyKey}</span>`)}
        ${fact(t("Worktree"), run.worktree && html`<span className="ff-mono">${run.worktree}</span>`)}
        ${fact(t("Started"), when(at(run.createdAt)))}
        ${fact(t("Run"), html`<span className="ff-mono">${run.id}</span>`)}
        ${(run.status === "finished" || run.status === "cancelled") && html`<div className="ff-actions" style=${{marginTop: 16}}>
            ${run.worktree && html`<${Action} symbol="folder-minus" disabled=${busy} onClick=${() => invoke("runs.cleanup", {runId: run.id})} text=${t("Remove worktree")}/>`}
            <${Action} symbol="trash-2" variant="minimal" intent="danger" disabled=${busy} onClick=${async () => { if (await invoke("runs.delete", {runId: run.id})) back(); }} text=${t("Delete run")}/>
        </div>`}`;

    const reportView = run.status !== "finished" ? html`<p className="ff-hint">${t("The report is written when the run is finished.")}</p>`
        : !report ? html`<${Spinner} size=${20}/>`
        : html`<section className="alta-card bp6-card ff-step ff-report"><strong>${report.title}</strong>
            ${report.sections.map((section, index) => html`<div key=${index}><h3>${said(section.heading)}</h3>
                ${section.lines.length === 1 ? html`<p>${section.lines[0]}</p>` : html`<ul>${section.lines.map((line, at) => html`<li key=${at}>${line}</li>`)}</ul>`}</div>`)}
            <h3>${t("As Markdown, to copy")}</h3><${Code} code=${reportMarkdown(report)} language="markdown"/></section>`;

    return html`<aside className="ff-panel ff-run-panel">
        <div className="ff-tabs" role="tablist">${[["steps", t("Steps")], ["details", t("Details")], ["report", t("Report")]].map(([key, label]) => html`<button type="button"
            role="tab" key=${key} aria-selected=${tab === key} onClick=${() => setTab(key)}>${label}</button>`)}</div>
        ${tab === "steps" ? steps : tab === "details" ? details : reportView}
    </aside>`;
}

// The form that starts a run, over the canvas: of the workflow in the editor, or of one to choose.
function StartDialog({workflows, name, fixed, readyOf, keyOf, invoke, busy, failure, started, close}) {
    const [flow, setFlow] = useState(name ?? workflows[0]?.name ?? "");
    const [source, setSource] = useState("text");
    const [sourceId, setSourceId] = useState("");
    const [task, setTask] = useState("");
    const [branch, setBranch] = useState("");
    const [concurrencyKey, setConcurrencyKey] = useState("");
    const [items, setItems] = useState(null);
    const choose = async kind => {
        setSource(kind);
        setSourceId("");
        if (kind === "workItem" && items == null) setItems(await invoke("workitems", {}, false) ?? []);
    };
    const ready = readyOf(flow);
    const filled = source === "text" ? task.trim().length > 0 : sourceId.trim().length > 0;
    const known = keyOf(flow);
    const start = async () => {
        const run = await invoke("runs.start", {name: flow, task: task.trim(), sourceKind: source, sourceId: source === "text" ? null : sourceId.trim(),
            targetBranch: branch.trim() || null, concurrencyKey: concurrencyKey.trim() || null, language: language()});
        if (run) started(run);
    };
    // Not aria-modal: the dialog covers only this canvas, and CodeAlta holds every tab of the window while a modal dialog is open.
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section className="ff-dialog" role="dialog" aria-label=${t("Start a run")} onKeyDown=${e => { if (e.key === "Escape") close(); }}>
            <header className="ff-dialog-head"><h2>${t("Start a run")}</h2>
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></header>
            <div className="ff-dialog-body">
                ${fixed ? html`<p className="ff-hint">${t("Workflow")} <b>${displayOf(flow, workflows)}</b> · ${t("saved version")}</p>`
                    : html`<${Field} label=${t("Workflow")}><${Select} value=${flow} change=${setFlow}
                        options=${workflows.map(w => ({value: w.name, label: displayOf(w.name, workflows) + (w.displayName ? " (" + w.name + ")" : "")}))}/><//>`}
                <${Field} label=${t("Task source")}><${Segmented} fill label=${t("Task source")} value=${source} change=${choose}
                    options=${[{value: "text", label: t("Free text")}, {value: "issue", label: t("GitHub issue")}, {value: "pr", label: t("Pull request")}, {value: "workItem", label: t("Work item")}]}/><//>
                ${source === "workItem" && html`<${Field} label=${t("Work item")}><${Select} value=${sourceId} change=${setSourceId}
                    options=${[{value: "", label: items == null ? t("Loading…") : items.length === 0 ? t("No open work item") : t("Choose a work item")},
                        ...(items ?? []).map(item => ({value: item.shortId, label: item.shortId + " · " + item.title}))]}/><//>`}
                ${(source === "issue" || source === "pr") && html`<${Field} label=${source === "pr" ? t("Pull request number") : t("Issue number")}>
                    <${Text} inputMode="numeric" value=${sourceId} placeholder="12" change=${setSourceId}/><//>`}
                <${Field} label=${source === "text" ? t("Task") : t("Additional instructions (optional)")}>
                    <${TextArea} fill autoFocus className="ff-prose" value=${task} placeholder=${source === "text" ? t("What should this run do?") : ""} onChange=${e => setTask(e.target.value)}/><//>
                <${Field} label=${t("Target branch (optional)")}>
                    <${Text} value=${branch} placeholder=${t("default branch")} spellCheck=${false} change=${setBranch}/><//>
                <${Field} label=${t("Concurrency key (optional)")}>
                    <${Text} value=${concurrencyKey} placeholder=${known ?? (known === null && source !== "text" ? "default" : "")} spellCheck=${false} maxLength=${128} change=${setConcurrencyKey}/><//>
                <p className="ff-hint" style=${{marginTop: 4}}>${t("Runs of one source with the same key never run at the same time; different keys run in parallel.")}</p>
                ${!ready && html`<p className="ff-reason">${t("Save the workflow without faults to start a run.")}</p>`}
                ${failure && html`<${Callout} compact intent="danger" style=${{marginTop: 10}} role="alert">${failure}<//>`}
            </div>
            <footer className="ff-dialog-foot">
                <${Action} variant="minimal" onClick=${close} text=${t("Cancel")}/>
                <${Action} intent="primary" symbol="play" disabled=${!ready || !filled || busy} onClick=${start} text=${t("Start run")}/></footer>
        </section>`;
}

// Removes the finished and cancelled runs of the project that ended more than so many days ago, with their worktrees.
function CleanupDialog({runs, invoke, busy, failure, done, close}) {
    const [days, setDays] = useState("30");
    const count = Number.isFinite(Number(days)) && days !== "" ? Math.max(0, Math.floor(Number(days))) : null;
    const over = count == null ? [] : runs.filter(run => (run.status === "finished" || run.status === "cancelled")
        && Date.now() - at(run.endedAt ?? run.createdAt) > count * 86400000);
    const clean = async () => { const outcome = await invoke("runs.clean", {days: count}); if (outcome) done(outcome); };
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section className="ff-dialog" role="dialog" aria-label=${t("Clean up runs")} onKeyDown=${e => { if (e.key === "Escape") close(); }}>
            <header className="ff-dialog-head"><h2>${t("Clean up runs")}</h2>
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></header>
            <div className="ff-dialog-body">
                <${Field} label=${t("Finished and cancelled runs that ended more than so many days ago")}>
                    <${InputGroup} type="number" min="0" className="ff-narrow" autoFocus value=${days} onChange=${e => setDays(e.target.value)}/><//>
                <p className="ff-hint">${t("Their worktrees go with them; a run whose worktree has changes not committed stays. Runs that are on their way stay too. 0: all finished and cancelled runs.")}</p>
                <p className="ff-hint">${t("Without this, a run goes after the days its workflow keeps runs (30 when it says nothing).")}</p>
                ${failure && html`<${Callout} compact intent="danger" style=${{marginTop: 10}} role="alert">${failure}<//>`}
            </div>
            <footer className="ff-dialog-foot">
                <${Action} variant="minimal" onClick=${close} text=${t("Cancel")}/>
                <${Action} intent="danger" symbol="trash-2" disabled=${count == null || over.length === 0 || busy} onClick=${clean}
                    text=${over.length === 1 ? t("Remove 1 run") : t("Remove {count} runs", {count: over.length})}/></footer>
        </section>`;
}

function pretty(text) {
    try { return JSON.stringify(JSON.parse(text), null, 2); } catch { return text; }
}

function parse(text) {
    try { return {...emptyWorkflow(), ...JSON.parse(text)}; } catch { return emptyWorkflow(); }
}

export default function FactoryFlow() {
    const alta = useAlta();
    const theme = useTheme();
    const visible = useVisible();
    useSyncExternalStore(watchLanguage, language);

    const state = useRpc("state", {});
    // Where the canvas of this project was: the view, the workflow, the run and the filters of the runs. It comes back
    // when the canvas opens again, in a window of its own as well: the windows share their storage.
    const [saved] = useState(() => { try { return JSON.parse(globalThis.localStorage?.getItem(viewKey(alta)) ?? "null") ?? {}; } catch { return {}; } });
    const [name, setName] = useState(saved.name ?? null);
    const [draft, setDraft] = useState(null);       // {name, version, definition, errors, dirty, fresh}
    // A new workflow has no file to read until it is saved.
    const unsaved = draft?.fresh === true;
    const readInput = useMemo(() => ({name: unsaved ? null : name}), [name, unsaved]);
    const document = useRpc("workflow.read", readInput);
    const runs = useRpc("runs.list", {});
    const [runId, setRunId] = useState(saved.runId ?? null);
    const runInput = useMemo(() => ({runId}), [runId]);
    const run = useRpc("runs.get", runInput);
    const catalog = useRpc("catalog", {});
    const presets = useRpc("presets.list", {});
    const models = useRpc("models.list", {});
    const triggers = useRpc("triggers.read", {});

    const [selected, select] = useState(null);
    // A connection started by a click on a port: {from, port}; a click on a block ends it there.
    const [pending, setPending] = useState(null);
    // The list or menu open under the bar: "problems", "menu", "rename" or "delete".
    const [popup, setPopup] = useState(null);
    useEffect(() => {
        if (!popup) return;
        const away = e => { if (!e.target.closest?.(".ff-popover, .ff-pop-button, .ff-pop-anchor")) setPopup(null); };
        globalThis.document.addEventListener("mousedown", away);
        return () => globalThis.document.removeEventListener("mousedown", away);
    }, [popup]);
    useEffect(() => { setPopup(null); setPending(null); }, [name]);
    // The blocks marked on the board.
    const [marked, setMarked] = useState([]);
    // In a run, the subflows open over the board, each inside the one before; in the editor, the workflows to go back to.
    const [layers, setLayers] = useState([]);
    const [trail, setTrail] = useState([]);
    // The clipboard of the canvas outlives a change of workflow, so blocks move between workflows and subflows.
    const [clipboard, setClipboard] = useState(null);
    const [sizes, setSizes] = useState({});
    const [conflict, setConflict] = useState(false);
    const [failure, setFailure] = useState(null);
    const [busy, setBusy] = useState(false);
    const [creating, setCreating] = useState(null);
    const [managing, setManaging] = useState(false);
    // The editor shows one workflow; the runs are all runs of the project, and one of them on its workflow.
    const [view, setView] = useState(saved.view === "runs" ? "runs" : "editor");
    const [listing, setListing] = useState({filter: "all", query: "", workflow: "", group: "status", ...saved.listing});
    const [starting, setStarting] = useState(false);
    const [cleaning, setCleaning] = useState(false);
    // The step read over the board of its run: {id, block, round}; round null for the newest of the block.
    const [viewing, setViewing] = useState(null);
    // The definitions of the runs the overview shows that are not over, read once each: a run keeps its definition.
    const [plans, setPlans] = useState({});
    const [now, setNow] = useState(Date.now());

    const workflows = state.data?.workflows ?? [];
    useEffect(() => {
        if (name == null && workflows.length > 0) setName(workflows[0].name);
    }, [name, workflows.length]);
    // A workflow or run kept from before that is gone since gives way to the first workflow and the list of the runs.
    useEffect(() => {
        if (state.data && name != null && name === saved.name && !workflows.some(w => w.name === name)) setName(workflows[0]?.name ?? null);
    }, [state.data]);
    useEffect(() => {
        if (runs.data && runId != null && runId === saved.runId && !runs.data.some(r => r.id === runId)) setRunId(null);
    }, [runs.data]);
    useEffect(() => {
        try { globalThis.localStorage?.setItem(viewKey(alta), JSON.stringify({view, name: draft?.fresh ? saved.name : name, runId, listing})); }
        catch { /* A window without storage forgets it. */ }
    }, [view, name, runId, listing, draft?.fresh]);

    // What was read becomes the draft, unless the draft has changes of its own. A draft without changes
    // takes the faults of what was read: they change when a model profile is added or renamed.
    const read = document.data;
    useEffect(() => {
        if (!read || read.name !== name) return;
        setDraft(current => current && current.name === name && current.dirty ? current
            : current && current.name === name && current.version === read.version ? {...current, errors: read.errors}
            : {name, version: read.version, definition: parse(read.definition), errors: read.errors, dirty: false, fresh: false});
    }, [read, name, draft == null]);

    // The service announces a change; a run that is in progress is read again at intervals too.
    const reload = useRef(null);
    reload.current = () => { runs.reload(); run.reload(); };
    const restate = useRef(null);
    restate.current = () => { state.reload(); models.reload(); presets.reload(); };
    useEffect(() => {
        let stop = [], gone = false, turn = 0, retry;
        const listen = async () => {
            const mine = ++turn;
            clearTimeout(retry);
            try {
                const offs = [await alta.rpc.subscribe("run.changed", () => reload.current()),
                    await alta.rpc.subscribe("state.changed", () => { restate.current(); reload.current(); })];
                if (gone || mine !== turn) { offs.forEach(off => off()); return; }
                stop.forEach(off => off());
                stop = offs;
                reload.current();   // what was announced while nobody listened
            } catch {
                if (!gone && mine === turn) retry = setTimeout(listen, 1000);
            }
        };
        listen();
        // The window drops the connection at times, and the subscriptions go with it: listen again.
        const unwatch = alta.rpc.connected.subscribe(() => { if (!alta.rpc.connected.value) listen(); });
        return () => { gone = true; clearTimeout(retry); unwatch(); stop.forEach(off => off()); };
    }, [alta]);
    const active = view === "runs" && (runId ? run.data?.status === "running" : (runs.data ?? []).some(r => r.status === "running"));
    useEffect(() => {
        if (!visible || !active) return;
        // The times that are shown go on, and what an announcement missed is read.
        const clock = setInterval(() => setNow(Date.now()), 5000);
        const timer = setInterval(() => reload.current(), 10000);
        return () => { clearInterval(clock); clearInterval(timer); };
    }, [visible, active]);

    const invoke = async (method, input, refresh = true) => {
        setBusy(true);
        setFailure(null);
        // The window drops the connection at times, as when the plugin is reloaded, and the next call connects again.
        // The call is sent again under the same id, so the plugin answers it once however often it arrives.
        const request = {...input, requestId: Date.now() + "-" + Math.random().toString(36).slice(2)};
        try {
            for (let attempt = 1; ; attempt++) {
                try {
                    const result = await alta.rpc.invoke(method, request, {signal: alta.closed});
                    if (refresh) reload.current();
                    return result;
                } catch (error) {
                    if (error.code !== "connection_closed" || attempt === attempts) throw error;
                    await new Promise(resolve => setTimeout(resolve, 150 * attempt));
                }
            }
        } catch (error) {
            const lost = error.code === "connection_closed";
            setFailure(lost ? t("The connection was interrupted. Repeat the action if it did not happen.") : said(error.message));
            if (lost) reload.current();
            return null;
        } finally { setBusy(false); }
    };

    const edit = change => setDraft(current => {
        if (!current) return current;
        const definition = change(current.definition);
        return definition === current.definition ? current : {...current, definition, dirty: true};
    });

    const save = async force => {
        const sent = draft.definition;
        const result = await invoke("workflow.save", {name: draft.name, definition: JSON.stringify({...sent, layout: layoutOf(sent)}),
            expectedVersion: draft.version, force}, false);
        if (!result) return;
        if (result.conflict) { setConflict(true); return; }
        setConflict(false);
        // What was changed while the save was on its way is still unsaved.
        setDraft(current => current?.name === draft.name ? {...current, version: result.version, errors: result.errors, dirty: current.definition !== sent, fresh: false} : current);
        state.reload();
        document.reload();
    };

    // Back to what the file says. A workflow that was never saved is gone with it.
    const discard = () => {
        setConflict(false);
        select(null);
        if (draft?.fresh) setName(null);
        setDraft(null);
        document.reload();
    };

    const create = () => {
        const fresh = creating.trim();
        if (!workflowName.test(fresh) || workflows.some(w => w.name === fresh)) return;
        setCreating(null);
        select(null);
        setName(fresh);
        setDraft({name: fresh, version: "", definition: emptyWorkflow(), errors: [], dirty: true, fresh: true});
    };

    // A run is shown on the board in place of the editor.
    const openRun = id => { setRunId(id); setView("runs"); select(null); setMarked([]); setManaging(false); };
    // The step of a run closes when another run is shown.
    useEffect(() => { if (viewing && runId && viewing.id !== runId) setViewing(null); }, [runId]);
    const readStep = (id, block) => setViewing({id, block, round: null});
    const showRuns = () => { if (view === "runs") setRunId(null); setView("runs"); select(null); setMarked([]); };
    // Back to the editor, with the workflow of a run when one is given.
    const toEditor = flow => {
        if (flow && flow !== name) {
            if (draft?.dirty) { setFailure(t("Save the workflow first.")); return; }
            setName(flow); setDraft(null); setTrail([]);
        }
        select(null); setMarked([]); setView("editor");
    };

    const shown = view === "runs" && runId && run.data?.id === runId ? run.data : null;
    const ran = useMemo(() => shown ? parse(shown.definition) : null, [shown?.definition]);
    // In the editor, blocks that use a preset show its ports and carry it for the inspector; edits go to the draft itself.
    const definition = ran ?? (view === "editor" && draft?.name === name ? withPresets(draft.definition, presets.data ?? []) : null);
    const editing = !shown && definition != null;
    const errors = editing ? draft.errors ?? [] : [];
    const problems = useMemo(() => editing ? problemsOf(definition, errors) : [], [editing, definition, errors]);
    const latest = shown ? latestBlocks(shown) : {};
    // What the Quality gates blocks of the run shown found, read once for each round: their marks on the board.
    const [gateOutputs, setGateOutputs] = useState({});
    const gateKeys = shown && ran ? Object.values(latest).filter(b => (b.status === "done" || b.status === "failed")
        && ran.blocks.some(d => d.id === b.block && d.type === "checks")).map(b => b.block + "#" + b.round) : [];
    useEffect(() => {
        for (const key of gateKeys) {
            if (gateOutputs[shown.id + "/" + key] !== undefined) continue;
            const [blockId, round] = key.split("#");
            invoke("runs.output", {runId: shown.id, block: blockId, round: Number(round)}, false).then(result => {
                let parsed = null;
                try { parsed = result?.text ? JSON.parse(result.text) : null; } catch { parsed = null; }
                setGateOutputs(current => ({...current, [shown.id + "/" + key]: parsed}));
            });
        }
    }, [shown?.id, gateKeys.join(",")]);
    useEffect(() => { setLayers([]); }, [name, runId]);
    const ranSubflows = ran?.subflows ?? [];
    const latestUnder = prefix => Object.fromEntries(Object.entries(latest).filter(([k]) => k.startsWith(prefix)).map(([k, v]) => [k.slice(prefix.length), v]));
    // What a board shows: the workflow, in a run with every subflow as one block, and over it, one above the other, the
    // subflows that were opened, each with the states of its blocks. The workflow below never moves.
    const contexts = useMemo(() => {
        if (!definition) return [];
        const main = viewOf(definition);
        const list = [{base: definition, drawn: main.definition, merged: main.merged, prefix: "", latestHere: latest, label: definition.displayName ?? name}];
        for (const id of layers) {
            const below = list[list.length - 1];
            const sub = ranSubflows.find(s => s.id === below.prefix + id);
            if (!sub) break;
            const view = viewOf(sub.definition);
            list.push({base: sub.definition, drawn: view.definition, merged: view.merged, prefix: sub.id + ".", latestHere: latestUnder(sub.id + "."), label: sub.label ?? sub.flow});
        }
        return list;
    }, [definition, layers, shown]);
    const overlay = contexts.length > 1 ? contexts[contexts.length - 1] : null;
    const closed = contexts[0] ? contexts[0].drawn.blocks.filter(b => b.members) : [];
    const shownAs = id => closed.find(s => s.members.includes(id))?.id ?? id;

    // The whole workflow stays in view when another one is shown, and when blocks are added or arranged.
    const board = useRef(null);
    const fit = () => setTimeout(() => board.current?.fitView({...fitOptions, duration: 200}), 60);
    useEffect(() => { if (definition) fit(); }, [name, shown?.id, definition == null]);

    // A long workflow is small when all of it is in view: a run is shown where it stands, with the blocks
    // two columns to either side. The button of the board brings the whole back.
    const standing = shown ? shown.blocks.filter(block => live.includes(block.status)).map(block => block.block).join("|") : "";
    useEffect(() => {
        if (!shown || !standing || !contexts[0]) return;
        const places = layoutOf(contexts[0].drawn);
        const centers = standing.split("|").map(id => places[shownAs(id)]).filter(Boolean);
        const near = Object.keys(places).filter(id => centers.some(center => Math.abs(places[id][0] - center[0]) <= 540 && Math.abs(places[id][1] - center[1]) <= 420));
        const timer = setTimeout(() => board.current?.fitView({nodes: near.map(id => ({id})), maxZoom: 1, padding: .15, duration: 300}), 150);
        return () => clearTimeout(timer);
    }, [shown?.id, standing]);

    // The blocks and connections of one board. editable: the blocks move, connect and go away there.
    const drawBoard = (ctx, editable) => {
        const {base, drawn, merged, prefix, latestHere} = ctx;
        const full = id => id === START || id === END ? id : prefix + id;
        const subflowOf = id => ranSubflows.find(s => s.id === full(id));
        const layout = layoutOf(drawn);
        const routes = routesOf(drawn, layout, id => sizes[id] && {w: sizes[id].width, h: sizes[id].height});
        // How to connect is said beside the first port that leads nowhere.
        const firstOpen = editable ? [START, ...drawn.blocks.map(b => b.id)].find(id => openPorts(drawn, id).length > 0) : null;
        // A subflow ends at its exits: its end is shown only when something leads there.
        const ending = !drawn.blocks.some(b => b.type === "exit") || drawn.connections.some(c => c.to === END) ? [END] : [];
        const ids = [START, ...drawn.blocks.map(b => b.id), ...ending];
        const stateOf = (id, block) => {
            if (!shown) return {};
            if (id === START) return {status: "done"};
            if (id === END) return {status: shown.status === "finished" ? "done" : undefined};
            if (block?.type === "flow") {
                // A subflow stands where the most urgent of its blocks stands, and names that block unless all are done.
                const sub = subflowOf(id);
                const inner = sub ? subflowState(sub, latest) : null;
                return {status: inner?.status, inner, named: inner && inner.status !== "done" ? inner.block.slice(sub.id.length + 1) : undefined};
            }
            // An exit is reached when a connection into it was taken.
            if (block?.type === "exit") return {status: base.connections.some(c => c.to === id && latestHere[c.from]?.status === "done" && latestHere[c.from]?.port === c.port) ? "done" : undefined};
            return {status: latestHere[id]?.status};
        };
        const nodes = ids.map(id => {
            const block = drawn.blocks.find(b => b.id === id);
            const {status, inner, named} = stateOf(id, block);
            const stands = !shown ? undefined : block?.type === "flow" ? {reached: inner != null, round: 0, block: named, since: null}
                : {reached: status != null, port: latestHere[id]?.port, round: latestHere[id]?.round ?? 0, since: latestHere[id]?.status === "running" ? span(at(latestHere[id].startedAt), now) : null};
            const open = editable ? openPorts(drawn, id) : [];
            const wrong = editable ? problems.filter(problem => problem.block === id).length : 0;
            // React Flow is told where the handles are: it does not measure a port that is added to a block it has measured.
            const rect = routes.rects[id];
            const handles = routes.handles(id).map(h => ({id: h.id, type: h.target ? "target" : "source", position: h.side, width: 9, height: 9,
                x: h.side === "left" ? -4.5 : h.side === "right" ? rect.w - 4.5 : h.offset - 4.5, y: h.side === "top" ? -4.5 : h.side === "bottom" ? rect.h - 4.5 : h.offset - 4.5}));
            return {id, type: "block", position: {x: layout[id][0], y: layout[id][1]}, measured: sizes[id], handles, selected: id === selected || marked.includes(id),
                draggable: editable, deletable: editable && id !== START && id !== END, connectable: editable, zIndex: open.length > 0 ? 1 : 0,
                data: {type: block?.type ?? id, label: block?.label, handles: routes.handles(id),
                    detail: detailOf(id, drawn, shown && block?.type === "checks" && latestHere[id] ? gateOutputs[shown.id + "/" + full(id) + "#" + latestHere[id].round] : null), join: block?.join === "all", status, run: stands,
                    open, tip: id === firstOpen, pending: pending?.from === id ? pending.port : undefined,
                    connectFrom: editable ? port => setPending({from: id, port}) : undefined,
                    peek: shown && subflowOf(id) ? () => { setLayers(current => [...current, id]); select(null); } : undefined,
                    faulty: wrong === 0 ? undefined : wrong === 1 ? t("1 problem") : t("{count} problems", {count: wrong})}};
        });
        // In a run: every connection it took stands out, and the one into the block where it stands now moves.
        const originals = Object.fromEntries(base.connections.map(c => [edgeKey(c), c]));
        const typeOf = id => base.blocks.find(b => b.id === id)?.type;
        const reached = id => id === END ? shown.status === "finished" : typeOf(id) === "exit" ? true
            : typeOf(id) === "flow" ? subflowOf(id) != null && subflowState(subflowOf(id), latest) != null : latestHere[id] != null;
        const takenOf = c => shown != null && (c.from === START || shown.blocks.some(b => b.block === full(c.from) && b.status === "done" && b.port === c.port)) && reached(c.to);
        const currentOf = c => takenOf(c) && live.includes(latestHere[c.to]?.status) && (c.from === START || latestHere[c.from]?.status === "done" && latestHere[c.from]?.port === c.port);
        // A port is named next to its handle when its block has a choice, on its first connection.
        const named = new Set();
        const edges = drawn.connections.map(c => {
            const key = edgeKey(c);
            const route = routes.connections[key];
            if (!route) return null;
            // A connection of a subflow in a run stands for the connections of its blocks it merges.
            const parts = (merged[key] ?? [key]).map(k => originals[k]).filter(Boolean);
            const taken = parts.some(takenOf), current = parts.some(currentOf);
            const tag = portsOf(c.from, drawn).length > 1 && !named.has(c.from + "|" + c.port) ? c.port : null;
            named.add(c.from + "|" + c.port);
            // A connection back to a block nearer the start is dashed and orange.
            const color = taken ? "var(--accent)" : route.back ? "var(--orange)" : "var(--sub)";
            return {id: key, source: c.from, sourceHandle: c.port, target: c.to, targetHandle: route.target, type: "line", data: {route, tag},
                deletable: editable, reconnectable: editable, markerEnd: {type: MarkerType.ArrowClosed, color, width: 15, height: 15},
                style: {stroke: color, strokeWidth: taken ? 2.4 : 1.6, strokeDasharray: route.back ? "5 4" : undefined, opacity: shown && !taken ? .28 : undefined},
                animated: current};
        }).filter(Boolean);
        return {nodes, edges};
    };
    const below = contexts[0] ? drawBoard(contexts[0], editing) : null;
    const above = overlay ? drawBoard(overlay, false) : null;
    // In a run a subflow opens over the board; in the editor a click selects.
    const clicked = (ctx, node) => {
        if (shown && ranSubflows.some(s => s.id === ctx.prefix + node.id)) { setLayers(current => [...current, node.id]); select(null); return; }
        if (pending && editing && node.id !== pending.from && node.id !== START) { edit(d => connect(d, pending.from, pending.port, node.id)); setPending(null); return; }
        select(node.id); setManaging(false);
    };
    // A connection dropped on a block, not on its input, ends there too.
    const dropped = (event, connection) => {
        if (!editing || connection.isValid || connection.fromHandle?.type !== "source") return;
        const point = event.changedTouches?.[0] ?? event;
        const id = globalThis.document.elementFromPoint(point.clientX, point.clientY)?.closest(".react-flow__node")?.getAttribute("data-id");
        if (id && id !== connection.fromNode.id && id !== START) edit(d => connect(d, connection.fromNode.id, connection.fromHandle.id, id));
    };
    // A block is added where it was dropped, or after the selected block, joined to its first port that leads nowhere.
    // The board does not zoom out for it: it moves only when the new block is out of view.
    const boardElement = useRef(null);
    const addTo = (type, preset, place, after, fields = null) => {
        let id;
        edit(d => {
            const added = addBlock(d, type, preset, place, fields);
            id = added.id;
            const port = after ? openPorts(withPresets(d, presets.data ?? []), after)[0] : null;
            return port ? connect(added.definition, after, port, id) : added.definition;
        });
        if (!id) return;
        select(id); setManaging(false); setMarked([]);
        setTimeout(() => {
            const flow = board.current, node = flow?.getNode(id), box = boardElement.current?.getBoundingClientRect();
            if (!node || !box) return;
            const {x, y, zoom} = flow.getViewport();
            const left = node.position.x * zoom + x, top = node.position.y * zoom + y;
            if (left < 0 || top < 0 || left + 220 * zoom > box.width || top + 70 * zoom > box.height)
                flow.setCenter(node.position.x + 100, node.position.y + 30, {zoom, duration: 200});
        }, 60);
    };
    // A session a finished run archived comes back to the lists first: the window does not open an archived one.
    const openSession = async session => {
        await invoke("session.restore", {session}, false);
        alta.host.openSession(session);
    };
    // The gates the AGENTS.md of the project lists, as checks; without any, nothing.
    const gatesOfAgents = async () => {
        const checks = await invoke("agents.gates", {}, false);
        if (!checks?.length) { setFailure(t("The AGENTS.md of the project lists no gates: a table with a gate and its command.")); return null; }
        return checks.map(c => ({name: c.name, command: c.command}));
    };
    const addAfterSelected = (type, preset, fields) => {
        const after = selected && selected !== END && definition.blocks.concat([{id: START}]).some(b => b.id === selected) ? selected : null;
        addTo(type, preset, after ? placeAfter(draft.definition, after) : null, after, fields);
    };
    const showBlock = id => {
        setPopup(null); setManaging(false); select(id);
        if (id) board.current?.fitView({nodes: [{id}], maxZoom: 1, padding: .4, duration: 200});
    };
    const markedBlocks = definition ? marked.filter(id => definition.blocks.some(b => b.id === id)) : [];
    const copy = () => {
        const copied = editing ? copyOf(draft.definition, markedBlocks) : null;
        if (copied) setClipboard({...copied, from: name});
        return copied != null;
    };
    const cutOut = () => {
        const ids = markedBlocks;
        if (!copy()) return;
        edit(d => ids.reduce(removeBlock, d));
        setMarked([]);
        select(null);
    };
    const pasteIn = () => {
        if (!editing || !clipboard) return;
        // A script lives in a file of the folder of its workflow.
        if (clipboard.from !== name && clipboard.blocks.some(b => b.type === "script")) {
            setFailure(t("Script blocks can only be pasted into the workflow they come from: their file lies in its folder."));
            return;
        }
        let ids = [];
        edit(d => { const done = paste(d, clipboard); ids = done.ids; return done.definition; });
        setMarked(ids);
        select(null);
        fit();
    };
    // Cmd or Ctrl with C, X and V while the canvas has the focus, also when the window gave it to the panel around
    // the canvas; in a field they keep their own meaning.
    const app = useRef(null);
    const keys = useRef(null);
    keys.current = e => {
        if (e.key === "Escape" && pending) { setPending(null); return; }
        if (!editing || !(e.metaKey || e.ctrlKey) || e.altKey || e.target.closest?.("input, textarea, select, [contenteditable=true]")) return;
        if (!app.current || !(app.current.contains(e.target) || e.target.contains?.(app.current))) return;
        const key = e.key.toLowerCase();
        if (key === "c" && copy()) e.preventDefault();
        else if (key === "x" && markedBlocks.length > 0) { e.preventDefault(); cutOut(); }
        else if (key === "v" && clipboard) { e.preventDefault(); pasteIn(); }
    };
    useEffect(() => {
        if (!visible) return;
        const listen = e => keys.current(e);
        globalThis.document.addEventListener("keydown", listen);
        return () => globalThis.document.removeEventListener("keydown", listen);
    }, [visible]);

    // Moves the marked blocks into a new workflow, which is saved at once; the workflow shown gets the Subflow block
    // in their place and is saved by the person.
    const moveOut = async (flow, label) => {
        const result = extract(draft.definition, markedBlocks, flow, label || null);
        if (result.error) { setFailure(t(result.error, result.params)); return; }
        const saved = await invoke("workflow.save", {name: flow, definition: JSON.stringify(result.inner), expectedVersion: "", force: false}, false);
        if (!saved) return;
        if (saved.conflict) { setFailure(t("There is a workflow {name} already.", {name: flow})); return; }
        edit(() => result.outer);
        setMarked([]);
        select(result.id);
        state.reload();
    };

    const moved = changes => {
        // React Flow measures a node once and expects its size back with the node, or it hides the node.
        const measured = changes.filter(c => c.type === "dimensions" && c.dimensions);
        if (measured.length > 0) setSizes(current => ({...current, ...Object.fromEntries(measured.map(c => [c.id, c.dimensions]))}));
        // Shift with a frame, or Cmd with a click, marks several blocks.
        const picks = changes.filter(c => c.type === "select");
        if (picks.length > 0) setMarked(current => {
            const next = new Set(current);
            for (const c of picks) if (c.selected) next.add(c.id); else next.delete(c.id);
            return [...next];
        });
        if (!editing) return;
        const positions = changes.filter(c => c.type === "position" && c.position);
        if (positions.length === 0) return;
        edit(d => ({...d, layout: {...layoutOf(d), ...Object.fromEntries(positions.map(c => [c.id, [Math.round(c.position.x), Math.round(c.position.y)]]))}}));
    };

    const flowRuns = (runs.data ?? []).filter(r => name && flowOf(r, workflows) === name).sort((a, b) => at(b.createdAt) - at(a.createdAt));
    const unread = (runs.data ?? []).filter(r => (r.status === "running" || r.status === "blocked") && !(r.id in plans)).map(r => r.id).join(",");
    useEffect(() => {
        if (!unread || view !== "runs") return;
        let gone = false;
        (async () => {
            for (const id of unread.split(",")) {
                const read = await alta.rpc.invoke("runs.get", {runId: id}).catch(() => null);
                if (gone) return;
                setPlans(current => ({...current, [id]: read?.definition ? parse(read.definition) : null}));
            }
        })();
        return () => { gone = true; };
    }, [unread, view]);
    const files = read && read.name === name ? parse(read.definition).blocks.map(b => b.file) : [];
    const connected = state.data?.connected === true;
    // What was read while the service was away is read again once it is there.
    useEffect(() => { if (connected) { presets.reload(); models.reload(); triggers.reload(); } }, [connected]);
    const needing = countsOf(runs.data ?? [], "", []).needs;
    // The run of the step read: the one on the board when it is that one, else as the list has it.
    const viewed = viewing && (shown?.id === viewing.id ? shown : (runs.data ?? []).find(run => run.id === viewing.id));
    const step = viewed && [...viewed.blocks].reverse().find(b => b.block === viewing.block && (viewing.round == null || b.round === viewing.round));
    // The detail of a run steps through the runs in the order of the overview.
    const ordered = groupRuns(runs.data ?? [], listing, workflows).flatMap(group => group.runs);
    const position = ordered.findIndex(r => r.id === runId);
    // Only the workflow in the editor is known to be saved; another one is ready when its file has no faults.
    const readyOf = flow => connected && (flow === name && draft?.name === name ? !draft.dirty && !draft.fresh && (draft.errors ?? []).length === 0
        : workflows.some(w => w.name === flow && w.errors === 0));
    const keyOf = flow => flow === name && draft?.name === name ? draft.definition?.concurrencyKey ?? null : undefined;
    const startRun = () => { setFailure(null); setStarting(true); };

    const notices = [
        !connected && state.data && html`<${Callout} key="service" compact intent="warning">${t("Start the Factory service: dotnet run --project service/Factory.Service")}<//>`,
        conflict && html`<${Callout} key="conflict" compact intent="warning" role="alert"><div className="ff-notice-row">${t("The file changed since it was read.")}
            <${Action} onClick=${discard} text=${t("Reload")}/><${Action} intent="warning" onClick=${() => save(true)} text=${t("Overwrite")}/></div><//>`,
        failure && html`<${Callout} key="failure" compact intent="danger" role="alert">${failure}<//>`,
    ].filter(Boolean);

    const editorBar = html`<${Select} fill=${false} aria-label=${t("Workflow")} value=${name} disabled=${draft?.dirty || workflows.length === 0 && !draft?.fresh}
            change=${value => { setName(value); select(null); setDraft(null); setTrail([]); }}
            options=${[...(workflows.length === 0 && !draft?.fresh ? [{value: "", label: t("No workflow yet")}] : []),
                ...(draft?.fresh ? [{value: draft.name, label: draft.name}] : []),
                ...workflows.map(w => ({value: w.name, label: w.displayName ? w.displayName + " · " + w.name : w.name}))]}/>
        ${name && !draft?.fresh && html`<${WorkflowMenu} name=${name} popup=${["menu", "rename", "delete"].includes(popup) ? popup : null} setPopup=${setPopup}
            ready=${connected && !draft?.dirty} busy=${busy}
            rename=${async newName => { if (!await invoke("workflow.rename", {name, newName}, false)) return; setPopup(null); setName(newName); setDraft(null); state.reload(); }}
            duplicate=${async () => { const copy = await invoke("workflow.duplicate", {name}, false); if (!copy) return; select(null); setName(copy); setDraft(null); state.reload(); }}
            remove=${async () => { if (!await invoke("workflow.delete", {name}, false)) return; setPopup(null); select(null); setName(null); setDraft(null); state.reload(); }}/>`}
        ${creating == null ? html`<${Action} symbol="plus" variant="minimal" disabled=${!connected || draft?.dirty} onClick=${() => setCreating("")} text=${t("New workflow")}/>`
            : html`<${Text} size="small" autoFocus value=${creating} change=${setCreating} placeholder=${t("Letters, digits, - and _")} aria-label=${t("Name of the new workflow")}
                onKeyDown=${e => { if (e.key === "Enter") create(); if (e.key === "Escape") setCreating(null); }}/>
                <${Action} intent="primary" disabled=${!workflowName.test(creating.trim()) || workflows.some(w => w.name === creating.trim())} onClick=${create} text=${t("Create")}/>
                <${Action} variant="minimal" onClick=${() => setCreating(null)} text=${t("Cancel")}/>`}
        ${trail.length > 0 && !draft?.dirty && html`<${Action} symbol="arrow-left" variant="minimal" onClick=${() => {
            setName(trail[trail.length - 1]); setTrail(trail.slice(0, -1)); setDraft(null); select(null);
        }} text=${t("Back to {name}", {name: trail[trail.length - 1]})}/>`}
        <span className="ff-grow"></span>
        ${editing && problems.length > 0 && html`<span className="ff-pop-anchor"><${Action} className="ff-warn ff-pop-button" symbol="triangle-alert" aria-expanded=${popup === "problems"}
                onClick=${() => setPopup(popup === "problems" ? null : "problems")} text=${problems.length === 1 ? t("1 problem") : t("{count} problems", {count: problems.length})}/>
            ${popup === "problems" && html`<${ProblemList} problems=${problems} definition=${definition} show=${showBlock}/>`}</span>`}
        ${editing && html`${draft.dirty ? html`<span className="ff-unsaved"><span className="ff-dot"></span>${t("Unsaved changes")}</span>` : html`<span className="ff-hint">${t("Saved")}</span>`}
            ${draft.dirty && html`<${Action} symbol="undo-2" variant="minimal" disabled=${busy} onClick=${discard} text=${t("Discard")}/>`}
            <span className="ff-divider"></span>
            <${Action} symbol="copy" variant="minimal" title=${t("Copy (Cmd+C)")} aria-label=${t("Copy (Cmd+C)")} disabled=${markedBlocks.length === 0} onClick=${copy}/>
            <${Action} symbol="scissors" variant="minimal" title=${t("Cut (Cmd+X)")} aria-label=${t("Cut (Cmd+X)")} disabled=${markedBlocks.length === 0} onClick=${cutOut}/>
            <${Action} symbol="clipboard-paste" variant="minimal" title=${clipboard ? t("Paste {count} blocks (Cmd+V)", {count: clipboard.blocks.length}) : t("Paste (Cmd+V)")} aria-label=${t("Paste (Cmd+V)")}
                disabled=${!clipboard} onClick=${pasteIn}/>
            <${Action} symbol="layout-grid" variant="minimal" title=${t("Arrange blocks")} aria-label=${t("Arrange blocks")} onClick=${() => { edit(d => ({...d, layout: arrange(d)})); fit(); }}/>
            <span className="ff-divider"></span>
            <${Action} symbol="play" disabled=${draft.fresh} onClick=${startRun} text=${t("Start run…")}/>
            <${Action} symbol="save" intent=${draft.dirty ? "primary" : "none"} disabled=${!draft.dirty || busy || !connected} onClick=${() => save(false)} text=${t("Save")}/>`}`;

    const runBar = html`${runId ? html`<span className="ff-hint">${t("Runs")} ›</span><span className="ff-mono">${runId}</span>`
            : html`<span className="ff-hint">${t("All runs of the project")}</span>`}
        <span className="ff-grow"></span>
        ${!runId && html`<${Action} variant="minimal" symbol="trash-2" disabled=${!connected || !(runs.data ?? []).some(r => r.status === "finished" || r.status === "cancelled")}
            onClick=${() => setCleaning(true)} text=${t("Clean up…")}/>`}
        <${Action} intent="primary" symbol="play" disabled=${!connected || workflows.length === 0} onClick=${startRun} text=${t("New run…")}/>`;

    const empty = view === "runs"
        ? run.error ? html`<${NonIdealState} icon=${icon("circle-x", 40)} description=${t("The run could not be read.")}/>` : html`<${NonIdealState} icon=${html`<${Spinner} size=${28}/>`} description=${t("Loading…")}/>`
        : !state.data || name && !document.error && !read ? html`<${NonIdealState} icon=${html`<${Spinner} size=${28}/>`} description=${t("Loading…")}/>`
        : html`<${NonIdealState} icon=${icon("workflow", 40)} description=${t("Create the first workflow of this project.")}
            action=${connected && creating == null ? html`<${Action} symbol="plus" intent="primary" onClick=${() => setCreating("")} text=${t("New workflow")}/>` : undefined}/>`;

    return html`<div ref=${app} className="ff-app" style=${themeVars(theme)}><style>${styles}</style>
        <header className="ff-bar"><span className="ff-emblem">${icon("workflow", 16)}</span><strong className="ff-title">${t("Factory")}</strong>
            <${Segmented} label=${t("View")} value=${view} change=${next => next === "editor" ? toEditor(null) : showRuns()}
                options=${[{value: "editor", label: t("Editor")}, {value: "runs", label: t("Runs"),
                    end: needing > 0 ? html`<span className="ff-count" title=${t("{count} runs need you", {count: needing})}>${needing}</span>` : null}]}/>
            <span className="ff-divider"></span>
            ${view === "editor" ? editorBar : runBar}
            <${Tag} minimal round intent=${connected ? "success" : "danger"} title=${state.data?.state ?? ""} icon=${icon(connected ? "plug-zap" : "unplug", 12)}>${connected ? t("connected") : t("not connected")}<//>
        </header>
        ${notices.length > 0 && html`<div className="ff-notices">${notices}</div>`}
        ${view === "runs" && !runId ? html`<main className="ff-work ff-runs-main"><${RunsOverview} runs=${runs.data ?? []} workflows=${workflows} plans=${plans} listing=${listing} change=${setListing}
            open=${openRun} invoke=${invoke} busy=${busy} now=${now} answer=${readStep} decide=${readStep}/></main>`
        : html`${shown && html`<${RunHead} run=${shown} workflows=${workflows} position=${position} count=${ordered.length} step=${delta => openRun(ordered[position + delta].id)}
            back=${() => setRunId(null)} toEditor=${toEditor} openLink=${url => alta.host.openLink(url)} invoke=${invoke} busy=${busy} now=${now}/>`}
        <div className="ff-work">
            ${editing && html`<${Palette} presets=${presets.data ?? []} add=${addAfterSelected} selected=${selected} problems=${problems}
                outline=${[{id: START, type: START}, ...definition.blocks, {id: END, type: END}]}
                choose=${id => { select(id); setManaging(false); board.current?.fitView({nodes: [{id}], maxZoom: 1, padding: .4, duration: 200}); }}/>`}
            <main className="ff-board" ref=${boardElement}
                onDragOver=${e => { if (editing && e.dataTransfer.types.includes("application/x-factory-block")) { e.preventDefault(); e.dataTransfer.dropEffect = "copy"; } }}
                onDrop=${e => {
                    const raw = e.dataTransfer.getData("application/x-factory-block");
                    if (!raw || !editing || !board.current) return;
                    e.preventDefault();
                    const {type, preset, fields} = JSON.parse(raw);
                    const found = preset ? (presets.data ?? []).find(p => p.origin === preset.origin && p.name === preset.name) : null;
                    const at = board.current.screenToFlowPosition({x: e.clientX, y: e.clientY});
                    addTo(type, found, [Math.round(at.x - 100), Math.round(at.y - 30)], null, fields);
                }}>
                ${below ? html`<${ReactFlow} nodes=${below.nodes} edges=${below.edges} nodeTypes=${types} edgeTypes=${lines} fitView fitViewOptions=${fitOptions} onInit=${instance => { board.current = instance; }}
                    nodesDraggable=${editing && !overlay} nodesConnectable=${editing && !overlay} edgesReconnectable=${editing && !overlay} elementsSelectable=${true}
                    onNodesChange=${moved} onPaneClick=${() => { select(null); setPending(null); }}
                    onNodeClick=${(_, node) => clicked(contexts[0], node)}
                    onClickConnectStart=${(_, handle) => { if (handle.handleType === "source") setPending({from: handle.nodeId, port: handle.handleId}); }}
                    onConnectEnd=${dropped}
                    onConnect=${c => { setPending(null); edit(d => connect(d, c.source, c.sourceHandle, c.target)); }}
                    onReconnect=${(old, c) => edit(d => connect(disconnect(d, old.id), c.source, c.sourceHandle, c.target))}
                    onEdgesDelete=${gone => { if (editing) edit(d => gone.reduce((next, edge) => disconnect(next, edge.id), d)); }}
                    onNodesDelete=${gone => { if (editing) { edit(d => gone.reduce((next, node) => removeBlock(next, node.id), d)); select(null); } }}>
                    <${Background}/><${Controls} showInteractive=${false}/><//>`
                    : html`<div className="ff-empty">${empty}</div>`}
                ${editing && !overlay && html`<${Legend}/>`}
                ${editing && pending && html`<div className="ff-pending" role="status">${rich("Click the block that {port} of {block} leads to. Esc cancels.",
                    {port: html`<code>${pending.port}</code>`, block: html`<b>${pending.from}</b>`})}</div>`}
                ${above && html`<div className="ff-backdrop"></div>
                    <section className="ff-overlay" aria-label=${overlay.label}>
                        <header className="ff-overlay-head"><span className="ff-emblem">${icon("workflow", 15)}</span>${contexts.map((ctx, index) => html`<span key=${index} className="ff-crumb">
                            ${index > 0 && html`<span className="ff-hint">›</span>`}
                            <${Action} variant="minimal" disabled=${index === contexts.length - 1} onClick=${() => setLayers(layers.slice(0, index))} text=${ctx.label}/></span>`)}
                            <span className="ff-grow"></span>
                            <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${() => setLayers([])}/></header>
                        <div className="ff-overlay-board">
                            <${ReactFlow} key=${layers.join("/")} nodes=${above.nodes} edges=${above.edges} nodeTypes=${types} edgeTypes=${lines} fitView fitViewOptions=${fitOptions}
                                nodesDraggable=${false} nodesConnectable=${false} elementsSelectable=${true}
                                onNodesChange=${moved} onPaneClick=${() => select(null)} onNodeClick=${(_, node) => clicked(overlay, node)}>
                                <${Background}/><${Controls} showInteractive=${false}/><//></div>
                    </section>`}
            </main>
            ${shown ? html`<${RunPanel} run=${shown} definition=${definition} workflows=${workflows} highlight=${selected} invoke=${invoke} busy=${busy} back=${() => setRunId(null)} view=${block => setViewing({id: shown.id, block: block.block, round: block.round})}
                reading=${step ? step.block + "#" + step.round : null} now=${now} openSession=${openSession}/>`
                : !editing ? null
                : managing === "models" ? html`<${ModelProfiles} models=${models.data ?? []} catalog=${catalog.data?.models ?? []} invoke=${invoke} busy=${busy} close=${() => setManaging(false)}
                    changed=${() => { models.reload(); state.reload(); document.reload(); }}/>`
                : managing === "triggers" ? html`<${TriggersPanel} doc=${triggers.data} workflows=${workflows} invoke=${invoke} busy=${busy} close=${() => setManaging(false)}
                    changed=${() => { triggers.reload(); }}/>`
                : markedBlocks.length > 1 ? html`<${SubflowMaker} count=${markedBlocks.length} workflows=${workflows} make=${moveOut}/>`
                : selected === START || selected === END ? html`<${EndsPanel} definition=${definition} id=${selected} edit=${edit} problems=${problems.filter(problem => problem.block === selected)}/>`
                : definition.blocks.some(b => b.id === selected) ? html`<${Inspector} definition=${definition} id=${selected} edit=${edit} select=${select} latest=${flowRuns.find(r => r.source?.kind === "issue" || r.source?.kind === "pr") ?? flowRuns[0]}
                    gatesOfAgents=${gatesOfAgents}
                    problems=${problems.filter(problem => problem.block === selected)}
                    workflows=${workflows} current=${name} openFlow=${flow => {
                        if (draft?.dirty) { setFailure(t("Save the workflow first.")); return; }
                        setTrail(current => [...current, name]); setName(flow); setDraft(null); select(null);
                    }}
                    models=${models.data ?? []} profiles=${catalog.data?.profiles ?? []} openPreset=${path => alta.host.openFile(path)}
                    canOpen=${files.includes(definition.blocks.find(b => b.id === selected)?.file)}
                    openScript=${file => alta.host.openFile(name.startsWith("shared/") ? read.folder + "/" + file : ".alta/factory/workflows/" + name + "/" + file)}/>`
                : html`<${WorkflowSettings} name=${name} definition=${definition} edit=${edit} models=${models.data ?? []} triggers=${triggers.data}
                    manageModels=${() => setManaging("models")} manageTriggers=${() => setManaging("triggers")}
                    recent=${flowRuns.slice(0, 3)} openRun=${openRun}
                    allRuns=${() => { setListing({...listing, filter: "all", query: "", workflow: name}); setRunId(null); setView("runs"); select(null); }}
                    modules=${read?.modules}/>`}
        </div>`}
        ${step && html`<${StepView} run=${viewed} block=${step} definition=${viewed === shown ? definition : plans[viewed.id]} invoke=${invoke} busy=${busy}
            close=${() => setViewing(null)} go=${b => setViewing({id: viewed.id, block: b.block, round: b.round})}
            openSession=${openSession} openLink=${url => alta.host.openLink(url)}/>`}
        ${starting && (editing || view === "runs") && html`<${StartDialog} workflows=${workflows} name=${view === "editor" ? name : shown ? flowOf(shown, workflows) : listing.workflow || name}
            fixed=${view === "editor"} readyOf=${readyOf} keyOf=${keyOf} invoke=${invoke} busy=${busy}
            failure=${failure} started=${started => { setStarting(false); runs.reload(); openRun(started.id); }} close=${() => setStarting(false)}/>`}
        ${cleaning && view === "runs" && html`<${CleanupDialog} runs=${runs.data ?? []} invoke=${invoke} busy=${busy} failure=${failure} close=${() => setCleaning(false)}
            done=${outcome => { setCleaning(false); runs.reload();
                alta.host.notify(outcome.kept.length > 0 ? t("Removed {count} runs; kept {kept}: their worktree has changes not committed.", {count: outcome.removed.length, kept: outcome.kept.length})
                    : t("Removed {count} runs.", {count: outcome.removed.length}), {tone: "success"}); }}/>`}
    </div>`;
}