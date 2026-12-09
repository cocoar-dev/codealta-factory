import {language, said, t, watchLanguage} from "./i18n.js";
import {END, START, addBlock, connect, copyOf, disconnect, edgeKey, emptyWorkflow, extract, incoming, latestBlocks, layoutOf, paste, portsOf, removeBlock, renameBlock, sidesOf, subflowState, updateBlock, updateWorkflow, validId, viewOf, arrange} from "./graph.js";
import {useEffect, useMemo, useRef, useState, useSyncExternalStore} from "react";
import {Background, Controls, Handle, MarkerType, ReactFlow, useUpdateNodeInternals} from "@xyflow/react";
import {Code, Icon, html, useAlta, useRpc, useTheme, useVisible} from "codealta";
import {styles} from "./styles.js";

const names = {agent:"Agent",script:"Script",command:"Command line",wait:"Wait",start:"Start",end:"End",flow:"Subflow",exit:"Exit"};
const hints = {agent:"Gives work to an agent of CodeAlta. The agent chooses the port.",script:"Runs TypeScript or JavaScript: the foundation block.",command:"Runs a command line. Exit code 0 passes.",wait:"Waits until a person chooses a port.",
    flow:"Runs another workflow of the project. Its exits are the ports of this block.",exit:"Ends a subflow. Its id is the port of the subflow block."};
const states = {running:"running",asking:"asks",waiting:"waiting",failed:"failed",done:"done",blocked:"blocked",finished:"finished",cancelled:"cancelled"};
const tones = {start:"mint",end:"mint",agent:"rose",script:"violet",command:"blue",wait:"amber",flow:"violet",exit:"mint"};
const symbols = {start:"play",end:"flag",agent:"bot",script:"file-code",command:"terminal",wait:"hand",flow:"workflow",exit:"log-out"};
const tiers = ["quick", "standard", "complex"];
const efforts = ["minimal", "low", "medium", "high", "xhigh", "max"];
const icon = (name, size = 16) => html`<${Icon} name=${name} size=${size}/>`;
const workflowName = /^(?:shared\/)?[A-Za-z0-9][A-Za-z0-9_-]*$/;
const fitOptions = {maxZoom: 1, padding: .15};
const attempts = 4;
// The statuses in which a block is where its run stands now.
const live = ["running", "asking", "waiting"];

// The times of the service are in UTC and say so only by convention.
const at = text => new Date(text.endsWith("Z") ? text : text + "Z").getTime();

function span(from, to) {
    const seconds = Math.max(0, Math.round((to - from) / 1000));
    return seconds < 60 ? seconds + " s" : seconds < 3600 ? Math.floor(seconds / 60) + " min" : Math.floor(seconds / 3600) + " h " + Math.floor(seconds % 3600 / 60) + " min";
}

// Several handles on one side of a block are spread along it.
function spread(handles, handle) {
    const same = handles.filter(h => h.side === handle.side);
    if (same.length < 2) return undefined;
    const share = 100 * (same.indexOf(handle) + 1) / (same.length + 1) + "%";
    return handle.side === "top" || handle.side === "bottom" ? {left: share} : {top: share};
}

function Block({id, data, selected}) {
    // run: where the block stands in the run that is shown: {reached, port, round, since}; absent in the editor.
    // inputs: the sides connections come in; outputs: the side of every port; back: the ports that lead back.
    // peek: opens a subflow of a run over the board.
    const {type, label, ports, counts, detail, join, status, faulty, run, inputs, outputs, back, peek} = data;
    const updateNode = useUpdateNodeInternals();
    const handles = [...inputs.map(side => ({id: "in-" + side, side, target: true})), ...ports.map(port => ({id: port, side: outputs[port]}))];
    const geometry = JSON.stringify(handles);
    // The ports are listed when there is a choice, and when one of them starts several blocks at once.
    const many = ports.length > 1 || ports.some(port => counts[port] > 1);
    useEffect(() => { updateNode(id); }, [id, geometry, updateNode]);
    return html`<div className=${"ff-node ff-" + tones[type] + (type === "flow" ? " ff-stack" : "") + (selected ? " selected" : "") + (faulty ? " faulty" : "") + (status ? " ff-" + status : "") + (run && !run.reached ? " ff-idle" : "")}
        title=${run && !run.reached ? t("Not reached yet") : undefined}>
        ${join && html`<span className="ff-join" title=${t("Waits for all incoming branches")}>${icon("merge", 12)}</span>`}
        ${peek && html`<button type="button" className="ff-peek nodrag nopan" title=${t("Show the subflow")} aria-label=${t("Show the subflow")}
            onClick=${e => { e.stopPropagation(); peek(); }}>${icon("search", 13)}</button>`}
        ${status === "asking" && html`<span className="ff-ask" title=${t("The agent asks something in its session")}>?</span>`}
        <div className="ff-node-row"><span className="ff-symbol">${icon(symbols[type], 18)}</span>
            <div><strong title=${id}>${type === START || type === END ? t(names[type]) : label || id}</strong><small title=${detail}>${detail}</small></div></div>
        ${many && html`<div className="ff-ports">${ports.map(port => html`<span key=${port}
            title=${counts[port] > 1 ? t("{count} connections", {count: counts[port]}) : port}>${icon(back[port] ? "corner-down-left" : "arrow-right", 12)}${port}${counts[port] > 1 ? " ×" + counts[port] : ""}</span>`)}</div>`}
        ${status && html`<span className=${"ff-state ff-" + status}>${status === "running" && html`<i className="ff-pulse"/>`}${t(states[status])}${run?.port ? " → " + run.port : ""}${run?.block ? " · " + run.block : ""}${run?.since ? " · " + run.since : ""}</span>`}
        ${run?.round > 0 && html`<span className="ff-round">${t("Round {round}", {round: run.round + 1})}</span>`}
        ${handles.map(handle => html`<${Handle} key=${handle.id} id=${handle.id} type=${handle.target ? "target" : "source"} position=${handle.side}
            title=${handle.target ? t("Input") : handle.id} style=${spread(handles, handle)}/>`)}
    </div>`;
}
const types = {block: Block};


function detailOf(id, definition) {
    if (id === START) return t("Entry");
    if (id === END) return t("Finish");
    const block = definition.blocks.find(b => b.id === id);
    if (block.type === "flow") return block.flow ? "↳ " + block.flow : t("Choose a workflow");
    if (block.type === "exit") return t("Exit of the subflow");
    if (block.type === "agent") return [block.profile || "default", block.modelProfile || block.tier || block.model].filter(Boolean).join(" · ");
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

// A choice among names. One that the list does not have, such as a profile of another computer, stays selectable.
function Choice({label, value, options, none, change}) {
    const listed = options.some(option => option.value === value);
    return html`<label className="ff-field"><span>${label}</span>
        <select value=${value ?? ""} onChange=${e => change(e.target.value || null)}>
            <option value="">${none}</option>
            ${value && !listed && html`<option value=${value}>${value}</option>`}
            ${options.map(option => html`<option key=${option.value} value=${option.value}>${option.label}</option>`)}
        </select></label>`;
}

const describeModel = profile => [profile.tier ?? profile.model, profile.reasoning].filter(Boolean).join(" · ");
const modelChoices = models => models.map(profile => ({value: profile.name, label: profile.name + " (" + describeModel(profile) + ")"}));

// What the workflow says besides its blocks, shown while no block is selected.
function WorkflowSettings({name, definition, edit, models, manageModels, manageTriggers, onRename, onDelete, busy, dirty, modules}) {
    const [renaming, setRenaming] = useState(null);
    const [confirmDelete, setConfirmDelete] = useState(false);
    useEffect(() => { setRenaming(null); setConfirmDelete(false); }, [name]);
    const change = patch => edit(d => updateWorkflow(d, patch));
    return html`<aside className="ff-panel"><h2>${t("Workflow")}</h2>
        <p className="ff-hint">${t("Select a block to edit it.")} ${t("Connect the output of a block to the next block. Two connections at one output start both at once.")}</p>
        <label className="ff-field"><span>${t("Display name")}</span>
            <input type="text" value=${definition.displayName ?? ""} onChange=${e => change({displayName: e.target.value})}/></label>
        <label className="ff-field"><span>${t("Context for every agent")}</span>
            <textarea className="ff-prose" value=${definition.context ?? ""} placeholder=${t("What every agent of this workflow is told first")} onChange=${e => change({context: e.target.value})}/></label>
        <${Choice} label=${t("Default model profile")} value=${definition.defaultModelProfile} options=${modelChoices(models)} none=${t("The model of CodeAlta")}
            change=${value => change({defaultModelProfile: value})}/>
        <div className="ff-panel-actions">
            <button type="button" className="ff-button" onClick=${manageModels}>${icon("sliders-horizontal")}${t("Model profiles")}</button>
            <button type="button" className="ff-button" onClick=${manageTriggers}>${icon("zap")}${t("Triggers")}</button>
        </div>
        <label className="ff-check"><input type="checkbox" checked=${definition.worktree === true} onChange=${e => change({worktree: e.target.checked})}/>${t("A run works in a git worktree of its own")}</label>
        <label className="ff-field"><span>${t("Round limit of a block (0: none)")}</span>
            <input type="number" min="0" value=${definition.maxRounds ?? ""} placeholder="3"
                onChange=${e => change({maxRounds: e.target.value === "" ? null : Math.max(0, Math.floor(Number(e.target.value)) || 0)})}/></label>
        ${name && !dirty && html`<div className="ff-panel-actions">
            ${renaming == null ? html`<button type="button" className="ff-button small" disabled=${busy} onClick=${() => setRenaming(name)}>${t("Rename workflow")}</button>`
                : html`<input type="text" style=${{flex: 1}} value=${renaming} onChange=${e => setRenaming(e.target.value)} spellCheck=${false}/>
                    <button type="button" className="ff-button small primary" disabled=${busy || !workflowName.test(renaming.trim()) || renaming.trim() === name}
                        onClick=${async () => { if (await onRename(renaming.trim())) setRenaming(null); }}>${t("Rename")}</button>
                    <button type="button" className="ff-button small" onClick=${() => setRenaming(null)}>${t("Cancel")}</button>`}
            ${confirmDelete ? html`<button type="button" className="ff-button small" disabled=${busy} onClick=${() => onDelete()}>${t("Confirm delete")}</button>
                <button type="button" className="ff-button small" onClick=${() => setConfirmDelete(false)}>${t("Cancel")}</button>`
                : html`<button type="button" className="ff-button small" disabled=${busy} onClick=${() => setConfirmDelete(true)}>${icon("trash-2", 13)}${t("Delete workflow")}</button>`}
        </div>`}
        ${modules && html`<h3>${t("Modules")}</h3><p className="ff-hint">${t("What a script can import")}</p><${Code} code=${modules} language="typescript"/>`}</aside>`;
}

const splitTags = text => text.split(",").map(s => s.trim()).filter(Boolean);
const joinTags = list => (list ?? []).join(", ");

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

    const open = (rule, index) => setForm(rule
        ? {index, id: rule.id, kind: rule.kind ?? "github.issue", workflow: rule.workflow ?? "", tag: rule.tag ?? "", cron: rule.cron ?? "",
            startRemove: joinTags(rule.onStart?.removeTags), startAdd: joinTags(rule.onStart?.addTags),
            finishRemove: joinTags(rule.onFinish?.removeTags), finishAdd: joinTags(rule.onFinish?.addTags), enabled: rule.enabled !== false}
        : {index: -1, id: "", kind: "github.issue", workflow: workflows[0]?.name ?? "", tag: "", cron: "",
            startRemove: "", startAdd: "", finishRemove: "", finishAdd: "", enabled: true});

    const saveRule = async () => {
        const onStart = splitTags(form.startAdd).length || splitTags(form.startRemove).length
            ? {addTags: splitTags(form.startAdd), removeTags: splitTags(form.startRemove)} : null;
        const onFinish = splitTags(form.finishAdd).length || splitTags(form.finishRemove).length
            ? {addTags: splitTags(form.finishAdd), removeTags: splitTags(form.finishRemove)} : null;
        const next = {
            id: form.id.trim(), kind: form.kind, workflow: form.workflow.trim(),
            tag: form.kind === "schedule" ? null : form.tag.trim(),
            cron: form.kind === "schedule" ? form.cron.trim() : null,
            onStart, onFinish, enabled: form.enabled
        };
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

    return html`<aside className="ff-panel"><button type="button" className="ff-button small" onClick=${close}>${icon("arrow-left", 13)}${t("Back to the workflow")}</button>
        <h2 style=${{marginTop: 12}}>${t("Triggers")}</h2>
        <p className="ff-hint">${t("Map tags or schedules to workflows in .alta/factory/triggers.json.")}</p>
        ${errors.length > 0 && html`<ul className="ff-errors" style=${{paddingLeft: 18, marginTop: 8}}>${errors.map((e, i) => html`<li key=${i}>${said(e)}</li>`)}</ul>`}
        ${form == null ? html`
            <label className="ff-field"><span>${t("Question tag")}</span>
                <div className="ff-list-row"><input type="text" value=${questionTag} onChange=${e => setQuestionTag(e.target.value)}/>
                    <button type="button" className="ff-button small" disabled=${busy} onClick=${() => persist(questionTag, rules)}>${t("Save")}</button></div></label>
            <h3>${t("Rules")}</h3>
            ${rules.length === 0 && html`<p className="ff-hint">${t("No triggers yet")}</p>`}
            ${rules.map((r, i) => html`<button type="button" key=${r.id + i} className="ff-run" onClick=${() => open(r, i)}>
                <b>${r.id} · ${r.workflow}</b><small>${r.kind} · ${r.tag || r.cron || r.interval || ""}${r.enabled === false ? " · off" : ""}</small></button>`)}
            <div className="ff-field"><button type="button" className="ff-button" onClick=${() => open(null, -1)}>${icon("plus")}${t("New trigger")}</button></div>`
        : html`
            <label className="ff-field"><span>${t("Id")}</span><input type="text" autoFocus value=${form.id} onChange=${e => setForm({...form, id: e.target.value})}/></label>
            <label className="ff-field"><span>${t("Trigger kind")}</span>
                <select value=${form.kind} onChange=${e => setForm({...form, kind: e.target.value})}>
                    <option value="github.issue">github.issue</option>
                    <option value="github.pr">github.pr</option>
                    <option value="schedule">schedule</option></select></label>
            <label className="ff-field"><span>${t("Workflow")}</span>
                <select value=${form.workflow} onChange=${e => setForm({...form, workflow: e.target.value})}>
                    ${workflows.map(w => html`<option key=${w.name} value=${w.name}>${w.name}</option>`)}</select></label>
            ${form.kind === "schedule"
                ? html`<label className="ff-field"><span>${t("Cron (UTC)")}</span><input type="text" value=${form.cron} placeholder="0 8 * * 1" onChange=${e => setForm({...form, cron: e.target.value})}/></label>`
                : html`<label className="ff-field"><span>${t("Trigger tag")}</span><input type="text" value=${form.tag} placeholder="create Plan" onChange=${e => setForm({...form, tag: e.target.value})}/></label>
                    <label className="ff-field"><span>${t("On start: remove tags")}</span><input type="text" value=${form.startRemove} placeholder="create Plan" onChange=${e => setForm({...form, startRemove: e.target.value})}/></label>
                    <label className="ff-field"><span>${t("On start: add tags")}</span><input type="text" value=${form.startAdd} placeholder="planning" onChange=${e => setForm({...form, startAdd: e.target.value})}/></label>
                    <label className="ff-field"><span>${t("On finish: remove tags")}</span><input type="text" value=${form.finishRemove} placeholder="planning" onChange=${e => setForm({...form, finishRemove: e.target.value})}/></label>
                    <label className="ff-field"><span>${t("On finish: add tags")}</span><input type="text" value=${form.finishAdd} placeholder="plan-ready" onChange=${e => setForm({...form, finishAdd: e.target.value})}/></label>`}
            <label className="ff-check"><input type="checkbox" checked=${form.enabled} onChange=${e => setForm({...form, enabled: e.target.checked})}/>${t("Enabled")}</label>
            <div className="ff-panel-actions">
                <button type="button" className="ff-button primary" disabled=${busy || !form.id.trim() || !form.workflow.trim()} onClick=${saveRule}>${t("Save")}</button>
                <button type="button" className="ff-button" onClick=${() => setForm(null)}>${t("Cancel")}</button>
                ${form.index >= 0 && html`<button type="button" className="ff-button" disabled=${busy} onClick=${() => removeRule(form.index)}>${icon("trash-2")}${t("Delete")}</button>`}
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
    return html`<aside className="ff-panel"><button type="button" className="ff-button small" onClick=${close}>${icon("arrow-left", 13)}${t("Back to the workflow")}</button>
        <h2 style=${{marginTop: 12}}>${t("Model profiles")}</h2>
        <p className="ff-hint">${t("A workflow names a profile. This computer says which model that is.")}</p>
        ${form == null ? html`
            ${models.length === 0 && html`<p className="ff-hint" style=${{marginTop: 10}}>${t("No model profile yet")}</p>`}
            ${models.map(profile => html`<button type="button" key=${profile.name} className="ff-run" onClick=${() => open(profile)}>
                <b>${profile.name}</b><small>${describeModel(profile)}</small></button>`)}
            <div className="ff-field"><button type="button" className="ff-button" onClick=${() => open(null)}>${icon("plus")}${t("New model profile")}</button></div>`
        : html`
            <label className="ff-field"><span>${t("Name")}</span><input type="text" autoFocus value=${form.name} onChange=${e => setForm({...form, name: e.target.value})}/></label>
            <label className="ff-field"><span>${t("Uses")}</span>
                <select value=${form.kind} onChange=${e => setForm({...form, kind: e.target.value})}>
                    <option value="tier">${t("A tier of CodeAlta")}</option><option value="model">${t("One model")}</option></select></label>
            ${form.kind === "tier" ? html`<label className="ff-field"><span>${t("Tier")}</span>
                <select value=${form.tier} onChange=${e => setForm({...form, tier: e.target.value})}>${tiers.map(tier => html`<option key=${tier} value=${tier}>${tier}</option>`)}</select></label>`
            : html`<label className="ff-field"><span>${t("Model")}</span>
                ${catalog.length > 0 ? html`<select value=${form.model} onChange=${e => setForm({...form, model: e.target.value, reasoning: ""})}>
                    <option value="">${t("Choose a model")}</option>
                    ${form.model && !known && html`<option value=${form.model}>${form.model}</option>`}
                    ${catalog.map(entry => html`<option key=${entry.model} value=${entry.model}>${entry.name ? entry.name + " (" + entry.model + ")" : entry.model}</option>`)}</select>`
                : html`<input type="text" value=${form.model} placeholder="provider:model" onChange=${e => setForm({...form, model: e.target.value})}/>`}</label>`}
            <label className="ff-field"><span>${t("Reasoning effort")}</span>
                <select value=${form.reasoning} onChange=${e => setForm({...form, reasoning: e.target.value})}>
                    <option value="">${t("As the model has it")}</option>${levels.map(level => html`<option key=${level} value=${level}>${level}</option>`)}</select></label>
            <div className="ff-actions" style=${{marginTop: 12}}>
                <button type="button" className="ff-button primary" disabled=${busy || !form.name.trim() || form.kind === "model" && !form.model.trim()} onClick=${save}>${t("Save")}</button>
                <button type="button" className="ff-button" onClick=${() => setForm(null)}>${t("Cancel")}</button>
                ${form.previous && html`<button type="button" className="ff-button" disabled=${busy} onClick=${remove}>${icon("trash-2")}${t("Delete")}</button>`}
            </div>`}
    </aside>`;
}

function SubflowMaker({count, workflows, make}) {
    const [flow, setFlow] = useState("");
    const [label, setLabel] = useState("");
    const taken = workflows.some(w => w.name === flow.trim());
    const ready = workflowName.test(flow.trim()) && !taken;
    return html`<aside className="ff-panel"><h2>${t("{count} blocks selected", {count})}</h2>
        <p className="ff-hint">${t("They move into a new workflow, and a Subflow block takes their place. Its exits are the ports they lead out by.")}</p>
        <label className="ff-field"><span>${t("Name of the new workflow")}</span><input type="text" value=${flow} placeholder=${t("Letters, digits, - and _")} spellCheck=${false}
            onChange=${e => setFlow(e.target.value)}/></label>
        ${taken && html`<p className="ff-reason" style=${{color: "var(--rose)", marginTop: 6}}>${t("There is a workflow {name} already.", {name: flow.trim()})}</p>`}
        <label className="ff-field"><span>${t("Display name (optional)")}</span><input type="text" value=${label} onChange=${e => setLabel(e.target.value)}/></label>
        <div className="ff-panel-actions"><button type="button" className="ff-button primary" disabled=${!ready} onClick=${() => make(flow.trim(), label.trim())}>${icon("workflow")}${t("Move into a subflow")}</button></div>
        <p className="ff-hint" style=${{marginTop: 10}}>${t("Select several blocks with Shift and a frame, or with Cmd and a click.")}</p></aside>`;
}

function Inspector({definition, id, edit, select, openScript, canOpen, models, profiles, workflows, current, openFlow}) {
    const block = definition.blocks.find(b => b.id === id);
    const [draftId, setDraftId] = useState(id);
    useEffect(() => { setDraftId(id); }, [id]);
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
        ${block.type === "agent" && html`<label className="ff-field"><span>${t("Task for the agent")}</span>
            <textarea className="ff-prose tall" value=${block.prompt ?? ""} placeholder=${t("What the agent is to do, and when it chooses which port")} onChange=${e => change({prompt: e.target.value})}/></label>
            <${Choice} label=${t("Agent profile")} value=${block.profile} none="default" change=${value => change({profile: value})}
                options=${profiles.filter(profile => profile.id !== "default").map(profile => ({value: profile.id, label: profile.name && profile.name !== profile.id ? profile.name + " (" + profile.id + ")" : profile.id}))}/>
            <${Choice} label=${t("Model profile")} value=${block.modelProfile} options=${modelChoices(models)}
                none=${definition.defaultModelProfile ? t("Default of the workflow ({name})", {name: definition.defaultModelProfile}) : t("The model of CodeAlta")}
                change=${value => change(value ? {modelProfile: value, model: null, tier: null, reasoning: null} : {modelProfile: null})}/>
            ${(block.model || block.tier) && html`<p className="ff-hint">${t("workflow.json names the model directly: {model}", {model: [block.model ?? block.tier, block.reasoning].filter(Boolean).join(" · ")})}</p>`}`}
        ${block.type === "flow" && html`<label className="ff-field"><span>${t("Workflow")}</span>
            <select value=${block.flow ?? ""} onChange=${e => change({flow: e.target.value || null, ports: workflows.find(w => w.name === e.target.value)?.exits ?? []})}>
                <option value="">${t("Choose a workflow")}</option>
                ${workflows.filter(w => w.name !== current).map(w => html`<option key=${w.name} value=${w.name} disabled=${!(w.exits?.length)}>${(w.displayName ? w.displayName + " (" + w.name + ")" : w.name) + (w.exits?.length ? "" : " · " + t("no exit"))}</option>`)}</select></label>
            <p className="ff-hint" style=${{marginTop: 6}}>${t("Ports")}: ${portsOf(id, definition).join(", ") || "—"}</p>
            <div className="ff-field"><button type="button" className="ff-button" disabled=${!block.flow} onClick=${() => openFlow(block.flow)}>${icon("workflow")}${t("Open subflow")}</button></div>`}
        ${!["command", "flow", "exit"].includes(block.type) && html`<${PortList} ports=${portsOf(id, definition)} change=${ports => change({ports})}/>`}
        ${block.type === "agent" && html`
            <label className="ff-check"><input type="checkbox" checked=${block.report === true} onChange=${e => change({report: e.target.checked || null})}/>${t("Reports for the completion report")}</label>
            <label className="ff-check"><input type="checkbox" checked=${block.subSessions === true} onChange=${e => change({subSessions: e.target.checked || null})}/>${t("May start further sessions")}</label>`}
        ${(incoming(definition, id) > 1 || block.join) && html`<label className="ff-check"><input type="checkbox" checked=${block.join === "all"}
            onChange=${e => change({join: e.target.checked ? "all" : null})}/>${t("Wait for all incoming branches")}</label>`}
        <div className="ff-field"><button type="button" className="ff-button" onClick=${() => { edit(d => removeBlock(d, id)); select(null); }}>${icon("trash-2")}${t("Delete block")}</button></div>
    </aside>`;
}

function reportMarkdown(report) {
    return "# " + report.title + "\n" + report.sections.map(section =>
        "\n## " + said(section.heading) + "\n" + section.lines.map(line => (section.lines.length === 1 ? "" : "- ") + line + "\n").join("")).join("");
}

function RunPanel({run, definition, invoke, busy, back, openSession, openLink, now}) {
    const [notes, setNotes] = useState({});
    const [output, setOutput] = useState(null);
    const [report, setReport] = useState(null);
    const [stopping, setStopping] = useState(false);
    useEffect(() => { setReport(null); setOutput(null); setStopping(false); }, [run.id]);
    const show = async block => {
        const key = block.block + "#" + block.round;
        if (output?.key === key) { setOutput(null); return; }
        const result = await invoke("runs.output", {runId: run.id, block: block.block, round: block.round}, false);
        if (result) setOutput({key, ...result});
    };
    const toggleReport = async () => {
        if (report) { setReport(null); return; }
        setReport(await invoke("runs.report", {runId: run.id}, false));
    };
    const source = run.source && run.source.kind !== "text" ? run.source : null;
    return html`<aside className="ff-panel"><button type="button" className="ff-button small" onClick=${back}>${icon("arrow-left", 13)}${t("Back to the editor")}</button>
        <h2 style=${{marginTop: 12}}>${t("Run {id}", {id: run.id})} <span className=${"ff-state ff-" + runState(run)}>${t(states[runState(run)])}</span></h2>
        <p className="ff-hint" style=${{marginTop: 6}}>${run.task}</p>
        ${source && html`<p className="ff-hint">${source.kind === "issue" ? t("GitHub issue") : source.kind === "pr" ? t("Pull request") : t("Work item")}: ${source.kind === "workItem" ? "" : "#"}${source.id} · ${source.title}</p>`}
        ${run.targetCommit && html`<p className="ff-hint">${t("Base")}: ${run.targetBranch} · <code>${run.targetCommit.slice(0, 10)}</code></p>`}
        ${run.worktree && html`<p className="ff-hint" style=${{overflowWrap: "anywhere"}}>${t("Worktree")}: <code>${run.worktree}</code></p>`}
        ${run.error && html`<p className="ff-reason" style=${{color: "var(--rose)", marginTop: 6}}>${said(run.error)}</p>`}
        <section className=${"ff-now ff-" + runState(run)}><h3>${t("Now")}</h3>
            ${run.status === "finished" ? html`<p>${icon("circle-check", 14)}${t("Finished after {time}", {time: span(at(run.createdAt), at(run.endedAt ?? run.createdAt))})}</p>`
            : run.status === "cancelled" ? html`<p>${icon("circle-slash", 14)}${t("Cancelled after {time}", {time: span(at(run.createdAt), at(run.endedAt ?? run.createdAt))})}</p>`
            : run.blocks.filter(block => live.includes(block.status) || block.status === "failed").map(block => html`<p key=${block.block + "#" + block.round}>
                ${block.status === "running" ? html`<i className="ff-pulse"/>` : icon(block.status === "failed" ? "circle-x" : "circle-help", 14)}
                <b>${block.block}</b> ${block.status === "running" ? t("works for {time}", {time: span(at(block.startedAt), now)})
                    : block.status === "asking" ? t("asks you something") : block.status === "waiting" ? t("waits for your decision") : t("has failed")}</p>`)}
        </section>
        ${(run.status === "running" || run.status === "blocked") && (stopping
            ? html`<div className="ff-banner" role="alert" style=${{marginTop: 10, borderRadius: 9, border: "1px solid var(--line)"}}>${t("Cancel this run? Its commands are stopped. The sessions of its agents and its worktree stay.")}
                <button type="button" className="ff-button small" disabled=${busy} onClick=${async () => { await invoke("runs.cancel", {runId: run.id}); setStopping(false); }}>${t("Cancel the run")}</button>
                <button type="button" className="ff-button small" onClick=${() => setStopping(false)}>${t("Let it run")}</button></div>`
            : html`<div className="ff-field"><button type="button" className="ff-button small" onClick=${() => setStopping(true)}>${icon("square", 13)}${t("Cancel the run")}</button></div>`)}
        ${run.status === "finished" && html`<div className="ff-field"><button type="button" className="ff-button" disabled=${busy} onClick=${toggleReport}>${icon("clipboard-list")}${report ? t("Hide the completion report") : t("Completion report")}</button></div>`}
        ${(run.status === "finished" || run.status === "cancelled") && html`<div className="ff-panel-actions">
            ${run.worktree && html`<button type="button" className="ff-button small" disabled=${busy} onClick=${() => invoke("runs.cleanup", {runId: run.id})}>${icon("folder-minus", 13)}${t("Remove worktree")}</button>`}
            <button type="button" className="ff-button small" disabled=${busy} onClick=${async () => { if (await invoke("runs.delete", {runId: run.id})) back(); }}>${icon("trash-2", 13)}${t("Delete run")}</button>
        </div>`}
        ${report && html`<section className="ff-step ff-report"><strong>${report.title}</strong>
            ${report.sections.map((section, index) => html`<div key=${index}><h3>${said(section.heading)}</h3>
                ${section.lines.length === 1 ? html`<p>${section.lines[0]}</p>` : html`<ul>${section.lines.map((line, at) => html`<li key=${at}>${line}</li>`)}</ul>`}</div>`)}
            <h3>${t("As Markdown, to copy")}</h3><${Code} code=${reportMarkdown(report)} language="markdown"/></section>`}
        <h3>${t("Steps, the newest first")}</h3>
        ${[...run.blocks].reverse().map(block => {
            const key = block.block + "#" + block.round;
            const ports = block.status === "waiting" ? portsOf(block.block, definition) : [];
            const time = block.status === "cancelled" ? "" : block.endedAt ? t("took {time}", {time: span(at(block.startedAt), at(block.endedAt))}) : block.status === "failed" ? "" : t("for {time}", {time: span(at(block.startedAt), now)});
            return html`<section className=${"ff-step" + (live.includes(block.status) ? " ff-live ff-" + block.status : "")} key=${key}>
                <header><strong>${block.block}</strong><span className=${"ff-state ff-" + block.status}>${t(states[block.status])}${block.port ? " → " + block.port : ""}</span></header>
                <p className="ff-hint">${[block.round > 0 ? t("Round {round}", {round: block.round + 1}) : "", time].filter(Boolean).join(" · ")}</p>
                ${block.question && html`<p className="ff-question">${block.question}</p>`}
                ${block.reason && html`<p className="ff-reason">${said(block.reason)}</p>`}
                ${block.status === "asking" && html`<p className="ff-hint" style=${{marginTop: 6}}>${block.questionUrl
                    ? t("Answer in the issue, then remove the label needs-info, or answer in the session.")
                    : t("Answer in the session. The run goes on when the agent has its result.")}</p>`}
                ${ports.length > 0 && html`<label className="ff-field"><span>${t("Note for the blocks that follow")}</span>
                    <input type="text" value=${notes[key] ?? ""} onChange=${e => setNotes({...notes, [key]: e.target.value})}/></label>`}
                <div className="ff-actions">
                    ${ports.map(port => html`<button type="button" key=${port} className="ff-button small primary" disabled=${busy}
                        onClick=${() => invoke("runs.decide", {runId: run.id, block: block.block, port, note: notes[key] || null})}>${port}</button>`)}
                    ${block.questionUrl && html`<button type="button" className="ff-button small primary" title=${block.questionUrl} onClick=${() => openLink(block.questionUrl)}>${icon("external-link", 13)}${t("Question in issue #{number}", {number: source?.id ?? ""})}</button>`}
                    ${block.session && html`<button type="button" className=${"ff-button small" + (block.status === "asking" && !block.questionUrl ? " primary" : "")} onClick=${() => openSession(block.session)}>${icon("message-square", 13)}${t("Open session")}</button>`}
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
const runState = run => run.status === "running" && !run.blocks.some(b => b.status === "running") && run.blocks.some(b => b.status === "waiting" || b.status === "asking") ? "waiting" : run.status;

// Where a run stands, in a few words: the blocks that work or wait.
const standsAt = run => run.blocks.filter(block => live.includes(block.status)).map(block => block.block).join(", ");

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
    const catalog = useRpc("catalog", {});
    const models = useRpc("models.list", {});
    const triggers = useRpc("triggers.read", {});

    const [selected, select] = useState(null);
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
    const [task, setTask] = useState("");
    const [source, setSource] = useState("text");
    const [sourceId, setSourceId] = useState("");
    const [branch, setBranch] = useState("");
    const [items, setItems] = useState(null);
    const [now, setNow] = useState(Date.now());

    const workflows = state.data?.workflows ?? [];
    useEffect(() => {
        if (name == null && workflows.length > 0) setName(workflows[0].name);
    }, [name, workflows.length]);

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
    restate.current = () => { state.reload(); models.reload(); };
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
        setRunId(null);
        select(null);
        setName(fresh);
        setDraft({name: fresh, version: "", definition: emptyWorkflow(), errors: [], dirty: true, fresh: true});
    };

    const chooseSource = async kind => {
        setSource(kind);
        setSourceId("");
        if (kind === "workItem") setItems(await invoke("workitems", {}, false) ?? []);
    };

    const start = async () => {
        const started = await invoke("runs.start", {name, task: task.trim(), sourceKind: source, sourceId: source === "text" ? null : sourceId.trim(),
            targetBranch: branch.trim() || null, language: language()});
        if (!started) return;
        setRunId(started.id);
        select(null);
        setTask("");
        setSourceId("");
    };

    const shown = runId && run.data?.id === runId ? run.data : null;
    const ran = useMemo(() => shown ? parse(shown.definition) : null, [shown?.definition]);
    const definition = ran ?? (draft?.name === name ? draft.definition : null);
    const editing = !shown && definition != null;
    const errors = editing ? draft.errors ?? [] : [];
    const latest = shown ? latestBlocks(shown) : {};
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
        const sides = sidesOf(drawn, layout);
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
            const ports = portsOf(id, drawn);
            const counts = Object.fromEntries(ports.map(port => [port, drawn.connections.filter(c => c.from === id && c.port === port).length]));
            const block = drawn.blocks.find(b => b.id === id);
            const {status, inner, named} = stateOf(id, block);
            const stands = !shown ? undefined : block?.type === "flow" ? {reached: inner != null, round: 0, block: named, since: null}
                : {reached: status != null, port: latestHere[id]?.port, round: latestHere[id]?.round ?? 0, since: latestHere[id]?.status === "running" ? span(at(latestHere[id].startedAt), now) : null};
            const back = Object.fromEntries(ports.map(port => [port, drawn.connections.some(c => c.from === id && c.port === port && sides.connections[edgeKey(c)]?.back)]));
            const members = block?.members ?? [id];
            return {id, type: "block", position: {x: layout[id][0], y: layout[id][1]}, measured: sizes[id], selected: id === selected || marked.includes(id),
                draggable: editable, deletable: editable && id !== START && id !== END, connectable: editable,
                data: {type: block?.type ?? id, label: block?.label, ports, counts, back, ...sides.handles(id), detail: detailOf(id, drawn), join: block?.join === "all", status, run: stands,
                    peek: shown && subflowOf(id) ? () => { setLayers(current => [...current, id]); select(null); } : undefined,
                    faulty: errors.some(e => members.some(m => e.en.startsWith(m + ":") || e.en.startsWith(m + ".")))}};
        });
        // In a run: every connection it took stands out, and the one into the block where it stands now moves.
        const originals = Object.fromEntries(base.connections.map(c => [edgeKey(c), c]));
        const typeOf = id => base.blocks.find(b => b.id === id)?.type;
        const reached = id => id === END ? shown.status === "finished" : typeOf(id) === "exit" ? true
            : typeOf(id) === "flow" ? subflowOf(id) != null && subflowState(subflowOf(id), latest) != null : latestHere[id] != null;
        const takenOf = c => shown != null && (c.from === START || shown.blocks.some(b => b.block === full(c.from) && b.status === "done" && b.port === c.port)) && reached(c.to);
        const currentOf = c => takenOf(c) && live.includes(latestHere[c.to]?.status) && (c.from === START || latestHere[c.from]?.status === "done" && latestHere[c.from]?.port === c.port);
        const edges = drawn.connections.map(c => {
            const key = edgeKey(c);
            // A connection of a subflow in a run stands for the connections of its blocks it merges.
            const parts = (merged[key] ?? [key]).map(k => originals[k]).filter(Boolean);
            const taken = parts.some(takenOf), current = parts.some(currentOf);
            // A connection back to a block nearer the start is dashed; a port is named on its connection when there is a choice.
            const {back, in: into} = sides.connections[key] ?? {back: false, in: "left"};
            const color = taken ? "var(--accent)" : back ? "var(--amber)" : "var(--sub)";
            return {id: key, source: c.from, sourceHandle: c.port, target: c.to, targetHandle: "in-" + into, type: "smoothstep",
                deletable: editable, reconnectable: editable,
                pathOptions: {borderRadius: 12, offset: back ? 35 : 18}, markerEnd: {type: MarkerType.ArrowClosed, color, width: 15, height: 15},
                label: portsOf(c.from, drawn).length > 1 ? c.port : undefined, labelStyle: {fill: "var(--ink)", fontSize: 11, fontWeight: 600},
                labelBgStyle: {fill: "var(--sheet)"}, labelBgPadding: [5, 3], labelBgBorderRadius: 5,
                style: {stroke: color, strokeWidth: taken ? 2.4 : 1.6, strokeDasharray: back ? "5 4" : undefined, opacity: shown && !taken ? .28 : undefined},
                animated: current};
        });
        return {nodes, edges};
    };
    const below = contexts[0] ? drawBoard(contexts[0], editing) : null;
    const above = overlay ? drawBoard(overlay, false) : null;
    // In a run a subflow opens over the board; in the editor a click selects.
    const clicked = (ctx, node) => {
        if (shown && ranSubflows.some(s => s.id === ctx.prefix + node.id)) { setLayers(current => [...current, node.id]); select(null); return; }
        select(node.id); setManaging(false);
    };
    const markedBlocks = definition ? marked.filter(id => definition.blocks.some(b => b.id === id)) : [];
    const copy = () => {
        const copied = editing ? copyOf(definition, markedBlocks) : null;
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
        const result = extract(definition, markedBlocks, flow, label || null);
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

    const projectRuns = (runs.data ?? []).filter(r => name && r.workflow.endsWith("/" + name));
    const files = read && read.name === name ? parse(read.definition).blocks.map(b => b.file) : [];
    const connected = state.data?.connected === true;
    const startable = connected && draft && draft.name === name && !draft.dirty && (draft.errors ?? []).length === 0 &&
        (source === "text" ? task.trim().length > 0 : sourceId.trim().length > 0);

    return html`<div ref=${app} className=${"ff-app " + (theme.dark ? "ff-dark" : "ff-light")}><style>${styles}</style>
        <header className="ff-header"><strong>${t("Factory")}</strong>
            <select aria-label=${t("Workflow")} value=${name ?? ""} disabled=${draft?.dirty || workflows.length === 0 && !draft?.fresh}
                onChange=${e => { setName(e.target.value); setRunId(null); select(null); setDraft(null); setTrail([]); }}>
                ${workflows.length === 0 && !draft?.fresh && html`<option value="">${t("No workflow yet")}</option>`}
                ${draft?.fresh && html`<option value=${draft.name}>${draft.name}</option>`}
                ${workflows.map(w => html`<option key=${w.name} value=${w.name}>${w.displayName ? w.displayName + " (" + w.name + ")" : w.name}</option>`)}
            </select>
            ${creating == null ? html`<button type="button" className="ff-button" disabled=${!connected || draft?.dirty} onClick=${() => setCreating("")}>${icon("plus")}${t("New workflow")}</button>`
                : html`<input type="text" style=${{width: 200}} autoFocus value=${creating} placeholder=${t("Letters, digits, - and _")} aria-label=${t("Name of the new workflow")}
                    onChange=${e => setCreating(e.target.value)} onKeyDown=${e => { if (e.key === "Enter") create(); if (e.key === "Escape") setCreating(null); }}/>
                    <button type="button" className="ff-button primary" disabled=${!workflowName.test(creating.trim()) || workflows.some(w => w.name === creating.trim())} onClick=${create}>${t("Create")}</button>
                    <button type="button" className="ff-button" onClick=${() => setCreating(null)}>${t("Cancel")}</button>`}
            ${trail.length > 0 && !draft?.dirty && html`<button type="button" className="ff-button" onClick=${() => {
                setName(trail[trail.length - 1]); setTrail(trail.slice(0, -1)); setDraft(null); select(null); setRunId(null);
            }}>${icon("arrow-left")}${t("Back to {name}", {name: trail[trail.length - 1]})}</button>`}
            <span className="ff-grow"></span>
            ${editing && html`<span className="ff-hint">${draft.dirty ? t("Unsaved changes") : t("Saved")}</span>
                ${draft.dirty && html`<button type="button" className="ff-button" disabled=${busy} onClick=${discard}>${icon("undo-2")}${t("Discard")}</button>`}
                <button type="button" className="ff-button" title=${t("Copy (Cmd+C)")} aria-label=${t("Copy (Cmd+C)")} disabled=${markedBlocks.length === 0} onClick=${copy}>${icon("copy")}</button>
                <button type="button" className="ff-button" title=${t("Cut (Cmd+X)")} aria-label=${t("Cut (Cmd+X)")} disabled=${markedBlocks.length === 0} onClick=${cutOut}>${icon("scissors")}</button>
                <button type="button" className="ff-button" title=${clipboard ? t("Paste {count} blocks (Cmd+V)", {count: clipboard.blocks.length}) : t("Paste (Cmd+V)")} aria-label=${t("Paste (Cmd+V)")}
                    disabled=${!clipboard} onClick=${pasteIn}>${icon("clipboard-paste")}</button>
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
                    ${["agent", "script", "command", "wait", "flow", "exit"].map(type => html`<button type="button" key=${type} className=${"ff-palette ff-" + tones[type]} title=${t(hints[type])}
                        onClick=${() => { let id; edit(d => { const added = addBlock(d, type); id = added.id; return added.definition; }); select(id ?? null); setManaging(false); fit(); }}>
                        <span className="ff-symbol">${icon(symbols[type])}</span>${t(names[type])}</button>`)}`}
                <h3>${t("Runs")}</h3>
                ${name && html`<label className="ff-field" style=${{marginTop: 0}}><span>${t("Task source")}</span>
                        <select value=${source} onChange=${e => chooseSource(e.target.value)}>
                            <option value="text">${t("Free text")}</option><option value="workItem">${t("Work item")}</option><option value="issue">${t("GitHub issue")}</option><option value="pr">${t("Pull request")}</option></select></label>
                    ${source === "workItem" && html`<label className="ff-field"><span>${t("Work item")}</span>
                        <select value=${sourceId} onChange=${e => setSourceId(e.target.value)}>
                            <option value="">${items == null ? t("Loading…") : items.length === 0 ? t("No open work item") : t("Choose a work item")}</option>
                            ${(items ?? []).map(item => html`<option key=${item.id} value=${item.shortId}>${item.shortId} · ${item.title}</option>`)}</select></label>`}
                    ${(source === "issue" || source === "pr") && html`<label className="ff-field"><span>${source === "pr" ? t("Pull request number") : t("Issue number")}</span>
                        <input type="text" inputMode="numeric" value=${sourceId} placeholder="12" onChange=${e => setSourceId(e.target.value)}/></label>`}
                    <label className="ff-field"><span>${source === "text" ? t("Task") : t("Additional instructions (optional)")}</span>
                        <textarea className="ff-prose" value=${task} placeholder=${source === "text" ? t("What should this run do?") : ""} onChange=${e => setTask(e.target.value)}/></label>
                    <label className="ff-field"><span>${t("Target branch (optional)")}</span>
                        <input type="text" value=${branch} placeholder=${source === "issue" ? t("default branch") : ""} spellCheck=${false} onChange=${e => setBranch(e.target.value)}/></label>
                    <button type="button" className="ff-button primary" disabled=${!startable || busy} title=${startable ? "" : t("Save the workflow without faults to start a run.")}
                        onClick=${start}>${icon("play")}${t("Start run")}</button>`}
                ${projectRuns.length === 0 && html`<p className="ff-hint">${t("No runs yet")}</p>`}
                ${projectRuns.map(r => html`<button type="button" key=${r.id} className="ff-run" aria-pressed=${r.id === runId} onClick=${() => { setRunId(r.id === runId ? null : r.id); select(null); }}>
                    <b>${r.task}</b><small><span className=${"ff-state ff-" + runState(r)} style=${{marginTop: 0}}>${t(states[runState(r)])}</span> ${standsAt(r) || new Date(at(r.createdAt)).toLocaleString()}</small></button>`)}
            </aside>
            <main className="ff-board">
                ${below ? html`<${ReactFlow} nodes=${below.nodes} edges=${below.edges} nodeTypes=${types} fitView fitViewOptions=${fitOptions} onInit=${instance => { board.current = instance; }}
                    nodesDraggable=${editing && !overlay} nodesConnectable=${editing && !overlay} edgesReconnectable=${editing && !overlay} elementsSelectable=${true}
                    onNodesChange=${moved} onPaneClick=${() => select(null)}
                    onNodeClick=${(_, node) => clicked(contexts[0], node)}
                    onConnect=${c => edit(d => connect(d, c.source, c.sourceHandle, c.target))}
                    onReconnect=${(old, c) => edit(d => connect(disconnect(d, old.id), c.source, c.sourceHandle, c.target))}
                    onEdgesDelete=${gone => { if (editing) edit(d => gone.reduce((next, edge) => disconnect(next, edge.id), d)); }}
                    onNodesDelete=${gone => { if (editing) { edit(d => gone.reduce((next, node) => removeBlock(next, node.id), d)); select(null); } }}>
                    <${Background}/><${Controls} showInteractive=${false}/><//>`
                    : html`<div className="ff-empty">${!state.data || name && !document.error && !read ? t("Loading…") : t("Create the first workflow of this project.")}</div>`}
                ${above && html`<div className="ff-backdrop"></div>
                    <section className="ff-overlay" aria-label=${overlay.label}>
                        <header className="ff-overlay-head">${contexts.map((ctx, index) => html`<span key=${index} className="ff-crumb">
                            ${index > 0 && html`<span className="ff-hint">›</span>`}
                            <button type="button" className="ff-button small" disabled=${index === contexts.length - 1} onClick=${() => setLayers(layers.slice(0, index))}>${ctx.label}</button></span>`)}
                            <span className="ff-grow"></span>
                            <button type="button" className="ff-button small" title=${t("Close")} aria-label=${t("Close")} onClick=${() => setLayers([])}>${icon("x", 14)}</button></header>
                        <div className="ff-overlay-board">
                            <${ReactFlow} key=${layers.join("/")} nodes=${above.nodes} edges=${above.edges} nodeTypes=${types} fitView fitViewOptions=${fitOptions}
                                nodesDraggable=${false} nodesConnectable=${false} elementsSelectable=${true}
                                onNodesChange=${moved} onPaneClick=${() => select(null)} onNodeClick=${(_, node) => clicked(overlay, node)}>
                                <${Background}/><${Controls} showInteractive=${false}/><//></div>
                    </section>`}
            </main>
            ${shown ? html`<${RunPanel} run=${shown} definition=${definition} invoke=${invoke} busy=${busy} back=${() => setRunId(null)} openSession=${session => alta.host.openSession(session)} openLink=${url => alta.host.openLink(url)} now=${now}/>`
                : !editing ? null
                : managing === "models" ? html`<${ModelProfiles} models=${models.data ?? []} catalog=${catalog.data?.models ?? []} invoke=${invoke} busy=${busy} close=${() => setManaging(false)}
                    changed=${() => { models.reload(); state.reload(); document.reload(); }}/>`
                : managing === "triggers" ? html`<${TriggersPanel} doc=${triggers.data} workflows=${workflows} invoke=${invoke} busy=${busy} close=${() => setManaging(false)}
                    changed=${() => { triggers.reload(); }}/>`
                : markedBlocks.length > 1 ? html`<${SubflowMaker} count=${markedBlocks.length} workflows=${workflows} make=${moveOut}/>`
                : definition.blocks.some(b => b.id === selected) ? html`<${Inspector} definition=${definition} id=${selected} edit=${edit} select=${select}
                    workflows=${workflows} current=${name} openFlow=${flow => {
                        if (draft?.dirty) { setFailure(t("Save the workflow first.")); return; }
                        setTrail(current => [...current, name]); setName(flow); setDraft(null); select(null); setRunId(null);
                    }}
                    models=${models.data ?? []} profiles=${catalog.data?.profiles ?? []}
                    canOpen=${files.includes(definition.blocks.find(b => b.id === selected)?.file)}
                    openScript=${file => alta.host.openFile(".alta/factory/workflows/" + name + "/" + file)}/>`
                : html`<${WorkflowSettings} name=${name} definition=${definition} edit=${edit} models=${models.data ?? []} busy=${busy} dirty=${draft?.dirty}
                    manageModels=${() => setManaging("models")} manageTriggers=${() => setManaging("triggers")}
                    onRename=${async newName => {
                        if (!await invoke("workflow.rename", {name, newName}, false)) return false;
                        setName(newName); setDraft(null); state.reload(); return true;
                    }}
                    onDelete=${async () => {
                        if (!await invoke("workflow.delete", {name}, false)) return;
                        setName(null); setDraft(null); state.reload();
                    }}
                    modules=${read?.modules}/>`}
        </div>
    </div>`;
}