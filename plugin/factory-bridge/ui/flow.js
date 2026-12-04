import {language, said, t, watchLanguage} from "./i18n.js";
import {END, START, addBlock, connect, disconnect, edgeKey, emptyWorkflow, incoming, latestBlocks, layoutOf, portsOf, removeBlock, renameBlock, updateBlock, validId, arrange} from "./graph.js";
import {useEffect, useMemo, useRef, useState, useSyncExternalStore} from "react";
import {Background, BaseEdge, Controls, Handle, MarkerType, Position, ReactFlow, useUpdateNodeInternals} from "@xyflow/react";
import {Code, Icon, html, useAlta, useRpc, useTheme, useVisible} from "codealta";
import {styles} from "./styles.js";

const names = {script:"Script",command:"Command line",wait:"Wait",start:"Start",end:"End"};
const hints = {script:"Runs TypeScript or JavaScript: the foundation block.",command:"Runs a command line. Exit code 0 passes.",wait:"Waits until a person chooses a port."};
const states = {running:"running",waiting:"waiting",failed:"failed",done:"done",blocked:"blocked",finished:"finished"};
const tones = {start:"mint",end:"mint",script:"violet",command:"blue",wait:"amber"};
const symbols = {start:"play",end:"flag",script:"file-code",command:"terminal",wait:"hand"};
const icon = (name, size = 16) => html`<${Icon} name=${name} size=${size}/>`;
const workflowName = /^[A-Za-z0-9][A-Za-z0-9_-]*$/;
const fitOptions = {maxZoom: 1, padding: .15};
const attempts = 4;

function Block({id, data, selected}) {
    const {type, ports, counts, detail, join, status, faulty} = data;
    const updateNode = useUpdateNodeInternals();
    const geometry = ports.join("|");
    // The ports are listed when there is a choice, and when one of them starts several blocks at once.
    const many = ports.length > 1 || ports.some(port => counts[port] > 1);
    useEffect(() => { updateNode(id); }, [id, geometry, many, updateNode]);
    return html`<div className=${"ff-node ff-" + tones[type] + (selected ? " selected" : "") + (faulty ? " faulty" : "") + (status ? " ff-" + status : "")}>
        ${join && html`<span className="ff-join" title=${t("Waits for all incoming branches")}>${icon("merge", 12)}</span>`}
        <div className="ff-node-row"><span className="ff-symbol">${icon(symbols[type], 18)}</span>
            <div><strong title=${id}>${type === START || type === END ? t(names[type]) : id}</strong><small title=${detail}>${detail}</small></div></div>
        ${many && html`<div className="ff-ports">${ports.map(port => html`<div className="ff-port" key=${port}
            title=${counts[port] > 1 ? t("{count} connections", {count: counts[port]}) : port}>${port}${counts[port] > 1 ? " ×" + counts[port] : ""}
            <${Handle} id=${port} type="source" position=${Position.Right} title=${port}/></div>`)}</div>`}
        ${status && html`<span className=${"ff-state ff-" + status}>${t(states[status])}</span>`}
        ${type !== START && html`<${Handle} type="target" id="in" position=${Position.Left} title=${t("Input")}/>`}
        ${!many && ports.map(port => html`<${Handle} key=${port} id=${port} type="source" position=${Position.Right} title=${port}/>`)}
    </div>`;
}
const types = {block: Block};

// A connection back to an earlier block runs below the blocks, where it crosses none of them.
function BackEdge({sourceX, sourceY, targetX, targetY, markerEnd, data}) {
    const out = 18 + data.lane * 10;
    return html`<${BaseEdge} markerEnd=${markerEnd}
        path=${`M ${sourceX} ${sourceY} H ${sourceX + out} V ${data.below} H ${targetX - out} V ${targetY} H ${targetX}`}/>`;
}
const edgeTypes = {back: BackEdge};

function detailOf(id, definition) {
    if (id === START) return t("Entry");
    if (id === END) return t("Finish");
    const block = definition.blocks.find(b => b.id === id);
    return block.type === "script" ? block.file : block.type === "command" ? (block.command || t("Choose a command")) : t("A person decides");
}

function PortList({ports, change}) {
    const [name, setName] = useState("");
    const add = () => {
        const port = name.trim();
        if (port && !ports.includes(port)) change([...ports, port]);
        setName("");
    };
    return html`<div className="ff-field"><span>${t("Ports")}</span>
        <div className="ff-list">${ports.map(port => html`<div className="ff-list-row" key=${port}><code style=${{flex: 1}}>${port}</code>
            <button type="button" className="ff-button small" aria-label=${t("Remove {name}", {name: port})} onClick=${() => change(ports.filter(p => p !== port))}>${icon("x", 13)}</button></div>`)}
            <div className="ff-list-row"><input type="text" value=${name} placeholder=${t("New port")} aria-label=${t("New port")}
                onChange=${e => setName(e.target.value)} onKeyDown=${e => { if (e.key === "Enter") add(); }}/>
                <button type="button" className="ff-button small" disabled=${!name.trim()} onClick=${add}>${t("Add")}</button></div>
        </div></div>`;
}

function Inspector({definition, id, edit, select, openScript, canOpen, modules}) {
    const block = definition.blocks.find(b => b.id === id);
    const [draftId, setDraftId] = useState(id);
    useEffect(() => { setDraftId(id); }, [id]);
    if (!block) return html`<aside className="ff-panel"><h2>${t("Block")}</h2><p className="ff-hint">${t("Select a block to edit it.")}</p>
        <p className="ff-hint" style=${{marginTop: 10}}>${t("Connect the output of a block to the next block. Two connections at one output start both at once.")}</p>
        ${modules && html`<h3>${t("Modules")}</h3><p className="ff-hint">${t("What a script can import")}</p><${Code} code=${modules} language="typescript"/>`}</aside>`;
    const rename = () => {
        if (draftId !== id && validId(draftId) && !definition.blocks.some(b => b.id === draftId)) { edit(d => renameBlock(d, id, draftId)); select(draftId); }
        else setDraftId(id);
    };
    const change = patch => edit(d => updateBlock(d, id, patch));
    return html`<aside className="ff-panel"><h2>${t(names[block.type])}</h2><p className="ff-hint">${t(hints[block.type])}</p>
        <label className="ff-field"><span>${t("Id")}</span><input type="text" value=${draftId} onChange=${e => setDraftId(e.target.value)}
            onBlur=${rename} onKeyDown=${e => { if (e.key === "Enter") e.target.blur(); }}/></label>
        ${block.type === "command" && html`<label className="ff-field"><span>${t("Command")}</span>
            <textarea value=${block.command ?? ""} onChange=${e => change({command: e.target.value})} spellCheck=${false}/></label>`}
        ${block.type === "script" && html`<label className="ff-field"><span>${t("Script file")}</span>
            <input type="text" value=${block.file ?? ""} onChange=${e => change({file: e.target.value})} spellCheck=${false}/></label>
            <div className="ff-field"><button type="button" className="ff-button" disabled=${!canOpen} onClick=${() => openScript(block.file)}>${icon("file-code")}${t("Open script")}</button>
            ${!canOpen && html`<span>${t("Save the workflow first: the service creates the file.")}</span>`}</div>`}
        ${block.type !== "command" && html`<${PortList} ports=${portsOf(id, definition)} change=${ports => change({ports})}/>`}
        ${(incoming(definition, id) > 1 || block.join) && html`<label className="ff-check"><input type="checkbox" checked=${block.join === "all"}
            onChange=${e => change({join: e.target.checked ? "all" : null})}/>${t("Wait for all incoming branches")}</label>`}
        <div className="ff-field"><button type="button" className="ff-button" onClick=${() => { edit(d => removeBlock(d, id)); select(null); }}>${icon("trash-2")}${t("Delete block")}</button></div>
    </aside>`;
}

function RunPanel({run, definition, invoke, busy, back}) {
    const [notes, setNotes] = useState({});
    const [output, setOutput] = useState(null);
    const show = async block => {
        const key = block.block + "#" + block.round;
        if (output?.key === key) { setOutput(null); return; }
        const result = await invoke("runs.output", {runId: run.id, block: block.block, round: block.round}, false);
        if (result) setOutput({key, ...result});
    };
    return html`<aside className="ff-panel"><button type="button" className="ff-button small" onClick=${back}>${icon("arrow-left", 13)}${t("Back to the editor")}</button>
        <h2 style=${{marginTop: 12}}>${t("Run {id}", {id: run.id})} <span className=${"ff-state ff-" + runState(run)}>${t(states[runState(run)])}</span></h2>
        <p className="ff-hint" style=${{marginTop: 6}}>${run.task}</p>
        ${run.error && html`<p className="ff-reason" style=${{color: "var(--rose)", marginTop: 6}}>${said(run.error)}</p>`}
        ${run.blocks.map(block => {
            const key = block.block + "#" + block.round;
            const ports = block.status === "waiting" ? portsOf(block.block, definition) : [];
            return html`<section className="ff-step" key=${key}>
                <header><strong>${block.block}</strong><span className=${"ff-state ff-" + block.status}>${t(states[block.status])}${block.port ? " → " + block.port : ""}</span></header>
                ${block.round > 0 && html`<p className="ff-hint">${t("Round {round}", {round: block.round + 1})}</p>`}
                ${block.reason && html`<p className="ff-reason">${said(block.reason)}</p>`}
                ${ports.length > 0 && html`<label className="ff-field"><span>${t("Note for the blocks that follow")}</span>
                    <input type="text" value=${notes[key] ?? ""} onChange=${e => setNotes({...notes, [key]: e.target.value})}/></label>`}
                <div className="ff-actions">
                    ${ports.map(port => html`<button type="button" key=${port} className="ff-button small primary" disabled=${busy}
                        onClick=${() => invoke("runs.decide", {runId: run.id, block: block.block, port, note: notes[key] || null})}>${port}</button>`)}
                    ${block.status === "failed" && html`<button type="button" className="ff-button small" disabled=${busy}
                        onClick=${() => invoke("runs.retry", {runId: run.id, block: block.block})}>${icon("rotate-cw", 13)}${t("Retry")}</button>`}
                    ${block.status === "done" && html`<button type="button" className="ff-button small" onClick=${() => show(block)}>${t("Show output")}</button>`}
                </div>
                ${output?.key === key && html`<div style=${{marginTop: 8}}>
                    ${output.text == null ? html`<p className="ff-hint">${t("No output")}</p>` : html`<${Code} code=${pretty(output.text)} language="json"/>`}
                    ${output.shortened && html`<p className="ff-hint">${t("The output is shortened.")}</p>`}</div>`}
            </section>`;
        })}
    </aside>`;
}

// A run where nothing works and a block waits for a person is waiting, not running.
const runState = run => run.status === "running" && !run.blocks.some(b => b.status === "running") && run.blocks.some(b => b.status === "waiting") ? "waiting" : run.status;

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
    const [name, setName] = useState(null);
    const [draft, setDraft] = useState(null);       // {name, version, definition, errors, dirty, fresh}
    // A new workflow has no file to read until it is saved.
    const unsaved = draft?.fresh === true;
    const readInput = useMemo(() => ({name: unsaved ? null : name}), [name, unsaved]);
    const document = useRpc("workflow.read", readInput);
    const runs = useRpc("runs.list", {});
    const [runId, setRunId] = useState(null);
    const runInput = useMemo(() => ({runId}), [runId]);
    const run = useRpc("runs.get", runInput);

    const [selected, select] = useState(null);
    const [sizes, setSizes] = useState({});
    const [conflict, setConflict] = useState(false);
    const [failure, setFailure] = useState(null);
    const [busy, setBusy] = useState(false);
    const [creating, setCreating] = useState(null);
    const [task, setTask] = useState("");

    const workflows = state.data?.workflows ?? [];
    useEffect(() => {
        if (name == null && workflows.length > 0) setName(workflows[0].name);
    }, [name, workflows.length]);

    // What was read becomes the draft, unless the draft has changes of its own.
    const read = document.data;
    useEffect(() => {
        if (!read || read.name !== name) return;
        setDraft(current => current && current.name === name && (current.dirty || current.version === read.version) ? current
            : {name, version: read.version, definition: parse(read.definition), errors: read.errors, dirty: false, fresh: false});
    }, [read?.name, read?.version, name, draft == null]);

    // The service announces a change; a run that is in progress is read again at intervals too.
    const reload = useRef(null);
    reload.current = () => { runs.reload(); run.reload(); };
    const restate = useRef(null);
    restate.current = () => state.reload();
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
    const active = run.data?.status === "running";
    useEffect(() => {
        if (!visible || !active) return;
        const timer = setInterval(() => reload.current(), 10000);
        return () => clearInterval(timer);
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
        setRunId(null);
        select(null);
        setName(fresh);
        setDraft({name: fresh, version: "", definition: emptyWorkflow(), errors: [], dirty: true, fresh: true});
    };

    const shown = runId && run.data?.id === runId ? run.data : null;
    const ran = useMemo(() => shown ? parse(shown.definition) : null, [shown?.definition]);
    const definition = ran ?? (draft?.name === name ? draft.definition : null);
    const editing = !shown && definition != null;
    const errors = editing ? draft.errors ?? [] : [];
    const latest = shown ? latestBlocks(shown) : {};

    // The whole workflow stays in view when another one is shown, and when blocks are added or arranged.
    const board = useRef(null);
    const fit = () => setTimeout(() => board.current?.fitView({...fitOptions, duration: 200}), 60);
    useEffect(() => { if (definition) fit(); }, [name, shown?.id, definition == null]);

    const layout = definition ? layoutOf(definition) : {};
    const nodes = definition ? [START, ...definition.blocks.map(b => b.id), END].map(id => {
        const ports = portsOf(id, definition);
        const counts = Object.fromEntries(ports.map(port => [port, definition.connections.filter(c => c.from === id && c.port === port).length]));
        const block = definition.blocks.find(b => b.id === id);
        return {id, type: "block", position: {x: layout[id][0], y: layout[id][1]}, measured: sizes[id], selected: id === selected, deletable: editing && id !== START && id !== END,
            data: {type: block?.type ?? id, ports, counts, detail: detailOf(id, definition), join: block?.join === "all", status: latest[id]?.status,
                faulty: errors.some(e => e.en.startsWith(id + ":") || e.en.startsWith(id + "."))}};
    }) : [];
    const floor = definition ? Math.max(...Object.entries(layout).map(([id, at]) => at[1] + (sizes[id]?.height ?? 60))) + 36 : 0;
    let lane = 0;
    const edges = definition ? definition.connections.map(c => {
        const back = layout[c.to][0] <= layout[c.from][0];
        return {id: edgeKey(c), source: c.from, sourceHandle: c.port, target: c.to, targetHandle: "in", markerEnd: {type: MarkerType.ArrowClosed},
            ...(back ? {type: "back", data: {lane, below: floor + 14 * lane++}} : {}),
            animated: latest[c.from]?.status === "done" && latest[c.from]?.port === c.port && latest[c.to]?.status === "running"};
    }) : [];

    const moved = changes => {
        // React Flow measures a node once and expects its size back with the node, or it hides the node.
        const measured = changes.filter(c => c.type === "dimensions" && c.dimensions);
        if (measured.length > 0) setSizes(current => ({...current, ...Object.fromEntries(measured.map(c => [c.id, c.dimensions]))}));
        if (!editing) return;
        const positions = changes.filter(c => c.type === "position" && c.position);
        if (positions.length === 0) return;
        edit(d => ({...d, layout: {...layoutOf(d), ...Object.fromEntries(positions.map(c => [c.id, [Math.round(c.position.x), Math.round(c.position.y)]]))}}));
    };

    const projectRuns = (runs.data ?? []).filter(r => name && r.workflow.endsWith("/" + name));
    const files = read && read.name === name ? parse(read.definition).blocks.map(b => b.file) : [];
    const connected = state.data?.connected === true;
    const startable = connected && draft && draft.name === name && !draft.dirty && (draft.errors ?? []).length === 0 && task.trim().length > 0;

    return html`<div className=${"ff-app " + (theme.dark ? "ff-dark" : "ff-light")}><style>${styles}</style>
        <header className="ff-header"><strong>${t("Factory Flow")}</strong>
            <select aria-label=${t("Workflow")} value=${name ?? ""} disabled=${draft?.dirty || workflows.length === 0 && !draft?.fresh}
                onChange=${e => { setName(e.target.value); setRunId(null); select(null); setDraft(null); }}>
                ${workflows.length === 0 && !draft?.fresh && html`<option value="">${t("No workflow yet")}</option>`}
                ${draft?.fresh && html`<option value=${draft.name}>${draft.name}</option>`}
                ${workflows.map(w => html`<option key=${w.name} value=${w.name}>${w.displayName ? w.displayName + " (" + w.name + ")" : w.name}</option>`)}
            </select>
            ${creating == null ? html`<button type="button" className="ff-button" disabled=${!connected || draft?.dirty} onClick=${() => setCreating("")}>${icon("plus")}${t("New workflow")}</button>`
                : html`<input type="text" style=${{width: 200}} autoFocus value=${creating} placeholder=${t("Letters, digits, - and _")} aria-label=${t("Name of the new workflow")}
                    onChange=${e => setCreating(e.target.value)} onKeyDown=${e => { if (e.key === "Enter") create(); if (e.key === "Escape") setCreating(null); }}/>
                    <button type="button" className="ff-button primary" disabled=${!workflowName.test(creating.trim()) || workflows.some(w => w.name === creating.trim())} onClick=${create}>${t("Create")}</button>
                    <button type="button" className="ff-button" onClick=${() => setCreating(null)}>${t("Cancel")}</button>`}
            <span className="ff-grow"></span>
            ${editing && html`<span className="ff-hint">${draft.dirty ? t("Unsaved changes") : t("Saved")}</span>
                ${draft.dirty && html`<button type="button" className="ff-button" disabled=${busy} onClick=${discard}>${icon("undo-2")}${t("Discard")}</button>`}
                <button type="button" className="ff-button" title=${t("Arrange blocks")} aria-label=${t("Arrange blocks")} onClick=${() => { edit(d => ({...d, layout: arrange(d)})); fit(); }}>${icon("layout-grid")}</button>
                <button type="button" className="ff-button primary" disabled=${!draft.dirty || busy || !connected} onClick=${() => save(false)}>${icon("save")}${t("Save")}</button>`}
            <span className=${"ff-pill " + (connected ? "ok" : "bad")} title=${state.data?.state ?? ""}>${icon(connected ? "plug-zap" : "unplug", 13)}${connected ? t("connected") : t("not connected")}</span>
        </header>
        ${!connected && state.data && html`<div className="ff-banner">${t("Start the Factory service: dotnet run --project service/Factory.Service")}</div>`}
        ${conflict && html`<div className="ff-banner" role="alert">${t("The file changed since it was read.")}
            <button type="button" className="ff-button small" onClick=${discard}>${t("Reload")}</button>
            <button type="button" className="ff-button small" onClick=${() => save(true)}>${t("Overwrite")}</button></div>`}
        ${failure && html`<div className="ff-banner" role="alert">${failure}</div>`}
        ${errors.length > 0 && html`<ul className="ff-errors">${errors.map((error, index) => html`<li key=${index}>${said(error)}</li>`)}</ul>`}
        <div className="ff-work">
            <aside className="ff-side">
                ${editing && html`<h2>${t("Blocks")}</h2>
                    ${["script", "command", "wait"].map(type => html`<button type="button" key=${type} className=${"ff-palette ff-" + tones[type]} title=${t(hints[type])}
                        onClick=${() => { let id; edit(d => { const added = addBlock(d, type); id = added.id; return added.definition; }); select(id ?? null); fit(); }}>
                        <span className="ff-symbol">${icon(symbols[type])}</span>${t(names[type])}</button>`)}`}
                <h3>${t("Runs")}</h3>
                ${name && html`<label className="ff-field" style=${{marginTop: 0}}><span>${t("Task")}</span>
                    <textarea value=${task} placeholder=${t("What should this run do?")} onChange=${e => setTask(e.target.value)}/></label>
                    <button type="button" className="ff-button primary" disabled=${!startable || busy} title=${startable ? "" : t("Save the workflow without faults to start a run.")}
                        onClick=${async () => { const started = await invoke("runs.start", {name, task: task.trim()}); if (started) { setRunId(started.id); select(null); setTask(""); } }}>${icon("play")}${t("Start run")}</button>`}
                ${projectRuns.length === 0 && html`<p className="ff-hint">${t("No runs yet")}</p>`}
                ${projectRuns.map(r => html`<button type="button" key=${r.id} className="ff-run" aria-pressed=${r.id === runId} onClick=${() => { setRunId(r.id === runId ? null : r.id); select(null); }}>
                    <b>${r.task}</b><small><span className=${"ff-state ff-" + runState(r)} style=${{marginTop: 0}}>${t(states[runState(r)])}</span> ${new Date(r.createdAt + "Z").toLocaleString()}</small></button>`)}
            </aside>
            <main className="ff-board">
                ${definition ? html`<${ReactFlow} nodes=${nodes} edges=${edges} nodeTypes=${types} edgeTypes=${edgeTypes} fitView fitViewOptions=${fitOptions} onInit=${instance => { board.current = instance; }}
                    nodesDraggable=${editing} nodesConnectable=${editing} edgesReconnectable=${editing} elementsSelectable=${true}
                    onNodesChange=${moved} onNodeClick=${(_, node) => select(node.id)} onPaneClick=${() => select(null)}
                    onConnect=${c => edit(d => connect(d, c.source, c.sourceHandle, c.target))}
                    onReconnect=${(old, c) => edit(d => connect(disconnect(d, old.id), c.source, c.sourceHandle, c.target))}
                    onEdgesDelete=${gone => { if (editing) edit(d => gone.reduce((next, edge) => disconnect(next, edge.id), d)); }}
                    onNodesDelete=${gone => { if (editing) { edit(d => gone.reduce((next, node) => removeBlock(next, node.id), d)); select(null); } }}>
                    <${Background}/><${Controls} showInteractive=${false}/><//>`
                    : html`<div className="ff-empty">${!state.data || name && !document.error && !read ? t("Loading…") : t("Create the first workflow of this project.")}</div>`}
            </main>
            ${shown ? html`<${RunPanel} run=${shown} definition=${definition} invoke=${invoke} busy=${busy} back=${() => setRunId(null)}/>`
                : editing ? html`<${Inspector} definition=${definition} id=${selected} edit=${edit} select=${select} modules=${read?.modules}
                    canOpen=${!!selected && files.includes(definition.blocks.find(b => b.id === selected)?.file)}
                    openScript=${file => alta.host.openFile(".alta/factory/workflows/" + name + "/" + file)}/>` : null}
        </div>
    </div>`;
}
