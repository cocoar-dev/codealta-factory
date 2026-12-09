import {language, said, t, watchLanguage} from "./i18n.js";
import {END, START, addBlock, connect, copyOf, disconnect, edgeKey, emptyWorkflow, extract, incoming, latestBlocks, layoutOf, paste, portsOf, removeBlock, renameBlock, sidesOf, subflowState, updateBlock, updateWorkflow, validId, viewOf, arrange} from "./graph.js";
import {useEffect, useMemo, useRef, useState, useSyncExternalStore} from "react";
import {Button, ButtonGroup, Callout, HTMLSelect, InputGroup, NonIdealState, Spinner, Switch, Tag, TextArea} from "@blueprintjs/core";
import {Background, Controls, Handle, MarkerType, ReactFlow, useUpdateNodeInternals} from "@xyflow/react";
import {Code, Icon, html, useAlta, useRpc, useTheme, useVisible} from "codealta";
import {styles, themeVars} from "./styles.js";

const names = {agent:"Agent",script:"Script",command:"Command line",wait:"Wait",start:"Start",end:"End",flow:"Subflow",exit:"Exit"};
const hints = {agent:"Gives work to an agent of CodeAlta. The agent chooses the port.",script:"Runs TypeScript or JavaScript: the foundation block.",command:"Runs a command line. Exit code 0 passes.",wait:"Waits until a person chooses a port.",
    flow:"Runs another workflow of the project. Its exits are the ports of this block.",exit:"Ends a subflow. Its id is the port of the subflow block."};
const states = {running:"running",asking:"asks",waiting:"waiting",failed:"failed",done:"done",blocked:"blocked",finished:"finished",cancelled:"cancelled"};
const tones = {start:"mint",end:"mint",agent:"rose",script:"violet",command:"blue",wait:"amber",flow:"violet",exit:"mint"};
const symbols = {start:"play",end:"flag",agent:"bot",script:"file-code",command:"terminal",wait:"hand",flow:"workflow",exit:"log-out"};
const tiers = ["quick", "standard", "complex"];
const efforts = ["minimal", "low", "medium", "high", "xhigh", "max"];
const intents = {running:"primary",asking:"warning",waiting:"warning",failed:"danger",blocked:"danger",done:"success",finished:"success",cancelled:"none"};
const icon = (name, size = 16) => html`<${Icon} name=${name} size=${size}/>`;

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
        ${join && html`<span className="ff-badge ff-join" title=${t("Waits for all incoming branches")}>${icon("merge", 12)}</span>`}
        ${peek && html`<button type="button" className="ff-peek nodrag nopan" title=${t("Show the subflow")} aria-label=${t("Show the subflow")}
            onClick=${e => { e.stopPropagation(); peek(); }}>${icon("search", 13)}</button>`}
        ${status === "asking" && html`<span className="ff-badge ff-ask" title=${t("The agent asks something in its session")}>?</span>`}
        <div className="ff-node-row"><span className="ff-symbol">${icon(symbols[type], 17)}</span>
            <div><strong title=${id}>${type === START || type === END ? t(names[type]) : label || id}</strong><small title=${detail}>${detail}</small></div></div>
        ${many && html`<div className="ff-ports">${ports.map(port => html`<span key=${port}
            title=${counts[port] > 1 ? t("{count} connections", {count: counts[port]}) : port}>${icon(back[port] ? "corner-down-left" : "arrow-right", 12)}${port}${counts[port] > 1 ? " ×" + counts[port] : ""}</span>`)}</div>`}
        ${(status || run?.round > 0) && html`<div className="ff-node-state">
            ${status && html`<${StateTag} status=${status}>${run?.port ? " → " + run.port : ""}${run?.block ? " · " + run.block : ""}${run?.since ? " · " + run.since : ""}<//>`}
            ${run?.round > 0 && html`<span className="ff-round">${t("Round {round}", {round: run.round + 1})}</span>`}</div>`}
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
        <div className="ff-list">${ports.map(port => html`<div className="ff-list-row" key=${port}><code>${port}</code>
            <${Action} variant="minimal" symbol="x" aria-label=${t("Remove {name}", {name: port})} title=${t("Remove {name}", {name: port})} onClick=${() => change(ports.filter(p => p !== port))}/></div>`)}
            <div className="ff-list-row"><${Text} value=${name} change=${setName} placeholder=${t("New port")} aria-label=${t("New port")}
                onKeyDown=${e => { if (e.key === "Enter") add(); }}/>
                <${Action} disabled=${!name.trim()} onClick=${add} text=${t("Add")}/></div>
        </div></div>`;
}

// A choice among names. One that the list does not have, such as a profile of another computer, stays selectable.
function Choice({label, value, options, none, change}) {
    const listed = options.some(option => option.value === value);
    return html`<${Field} label=${label}><${Select} value=${value} change=${next => change(next || null)}
        options=${[{value: "", label: none}, ...(value && !listed ? [{value, label: value}] : []), ...options]}/><//>`;
}

const describeModel = profile => [profile.tier ?? profile.model, profile.reasoning].filter(Boolean).join(" · ");
const modelChoices = models => models.map(profile => ({value: profile.name, label: profile.name + " (" + describeModel(profile) + ")"}));

// What the workflow says besides its blocks, shown while no block is selected.
function WorkflowSettings({name, definition, edit, models, manageModels, manageTriggers, onRename, onDelete, busy, dirty, modules, recent, openRun, allRuns}) {
    const [renaming, setRenaming] = useState(null);
    const [confirmDelete, setConfirmDelete] = useState(false);
    useEffect(() => { setRenaming(null); setConfirmDelete(false); }, [name]);
    const change = patch => edit(d => updateWorkflow(d, patch));
    return html`<aside className="ff-panel"><h2>${t("Workflow")}</h2>
        <p className="ff-hint" style=${{marginTop: 4}}>${t("Select a block to edit it.")} ${t("Connect the output of a block to the next block. Two connections at one output start both at once.")}</p>
        <${Field} label=${t("Display name")}><${Text} value=${definition.displayName} change=${value => change({displayName: value})}/><//>
        <${Field} label=${t("Context for every agent")}><${TextArea} fill className="ff-prose" value=${definition.context ?? ""}
            placeholder=${t("What every agent of this workflow is told first")} onChange=${e => change({context: e.target.value})}/><//>
        <${Choice} label=${t("Default model profile")} value=${definition.defaultModelProfile} options=${modelChoices(models)} none=${t("The model of CodeAlta")}
            change=${value => change({defaultModelProfile: value})}/>
        <${Field} label=${t("Concurrency key (optional)")}><${Text} value=${definition.concurrencyKey} spellCheck=${false}
            maxLength=${128} change=${value => change({concurrencyKey: value})}/><//>
        <p className="ff-hint" style=${{marginTop: 4}}>${t("Runs of one source with the same key never run at the same time; different keys run in parallel.")}</p>
        <div className="ff-actions">
            <${Action} symbol="sliders-horizontal" onClick=${manageModels} text=${t("Model profiles")}/>
            <${Action} symbol="zap" onClick=${manageTriggers} text=${t("Triggers")}/>
        </div>
        <${Switch} className="ff-check" checked=${definition.worktree === true} label=${t("A run works in a git worktree of its own")} onChange=${e => change({worktree: e.target.checked})}/>
        <${Field} label=${t("Round limit of a block (0: none)")}><${InputGroup} type="number" min="0" value=${definition.maxRounds ?? ""} placeholder="3"
            onChange=${e => change({maxRounds: e.target.value === "" ? null : Math.max(0, Math.floor(Number(e.target.value)) || 0)})}/><//>
        ${name && !dirty && html`<div className="ff-actions">
            ${renaming == null ? html`<${Action} symbol="pencil" disabled=${busy} onClick=${() => setRenaming(name)} text=${t("Rename workflow")}/>`
                : html`<div className="ff-list-row" style=${{width: "100%"}}><${Text} value=${renaming} change=${setRenaming} spellCheck=${false} autoFocus/>
                    <${Action} intent="primary" disabled=${busy || !workflowName.test(renaming.trim()) || renaming.trim() === name}
                        onClick=${async () => { if (await onRename(renaming.trim())) setRenaming(null); }} text=${t("Rename")}/>
                    <${Action} variant="minimal" onClick=${() => setRenaming(null)} text=${t("Cancel")}/></div>`}
            ${confirmDelete ? html`<${Action} intent="danger" disabled=${busy} onClick=${() => onDelete()} text=${t("Confirm delete")}/>
                <${Action} variant="minimal" onClick=${() => setConfirmDelete(false)} text=${t("Cancel")}/>`
                : html`<${Action} symbol="trash-2" variant="minimal" intent="danger" disabled=${busy} onClick=${() => setConfirmDelete(true)} text=${t("Delete workflow")}/>`}
        </div>`}
        ${recent.length > 0 && html`<h3>${t("Recent runs")}</h3>
            ${recent.map(run => html`<button type="button" key=${run.id} className="ff-run" onClick=${() => openRun(run.id)}>
                <b>${headline(run)}</b><small><${StateTag} status=${runState(run)}/>${when(at(run.createdAt))}</small></button>`)}
            <div className="ff-actions" style=${{marginTop: 4}}><${Action} variant="minimal" symbol="arrow-right" onClick=${allRuns} text=${t("All runs of this workflow")}/></div>`}
        ${modules && html`<h3>${t("Modules")}</h3><p className="ff-hint" style=${{marginBottom: 6}}>${t("What a script can import")}</p><${Code} code=${modules} language="typescript"/>`}</aside>`;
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
            ${form.kind === "schedule" ? field("cron", t("Cron (UTC)"), "0 8 * * 1")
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

function Inspector({definition, id, edit, select, openScript, canOpen, models, profiles, workflows, current, openFlow}) {
    const block = definition.blocks.find(b => b.id === id);
    const [draftId, setDraftId] = useState(id);
    useEffect(() => { setDraftId(id); }, [id]);
    const rename = () => {
        if (draftId !== id && validId(draftId) && !definition.blocks.some(b => b.id === draftId)) { edit(d => renameBlock(d, id, draftId)); select(draftId); }
        else setDraftId(id);
    };
    const change = patch => edit(d => updateBlock(d, id, patch));
    return html`<aside className="ff-panel"><div className=${"ff-panel-head ff-" + tones[block.type]} style=${{marginTop: 0}}>
            <span className="ff-symbol">${icon(symbols[block.type])}</span><h2>${t(names[block.type])}</h2></div>
        <p className="ff-hint">${t(hints[block.type])}</p>
        <${Field} label=${t("Id")}><${Text} value=${draftId} change=${setDraftId} spellCheck=${false}
            onBlur=${rename} onKeyDown=${e => { if (e.key === "Enter") e.target.blur(); }}/><//>
        ${block.type === "command" && html`<${Field} label=${t("Command")}>
            <${TextArea} fill value=${block.command ?? ""} onChange=${e => change({command: e.target.value})} spellCheck=${false}/><//>`}
        ${block.type === "script" && html`<${Field} label=${t("Script file")}>
            <${Text} value=${block.file} change=${value => change({file: value})} spellCheck=${false}/><//>
            <div className="ff-actions"><${Action} symbol="file-code" disabled=${!canOpen} onClick=${() => openScript(block.file)} text=${t("Open script")}/></div>
            ${!canOpen && html`<p className="ff-hint" style=${{marginTop: 4}}>${t("Save the workflow first: the service creates the file.")}</p>`}`}
        ${block.type === "agent" && html`<${Field} label=${t("Task for the agent")}>
            <${TextArea} fill className="ff-prose tall" value=${block.prompt ?? ""} placeholder=${t("What the agent is to do, and when it chooses which port")} onChange=${e => change({prompt: e.target.value})}/><//>
            <${Choice} label=${t("Agent profile")} value=${block.profile} none="default" change=${value => change({profile: value})}
                options=${profiles.filter(profile => profile.id !== "default").map(profile => ({value: profile.id, label: profile.name && profile.name !== profile.id ? profile.name + " (" + profile.id + ")" : profile.id}))}/>
            <${Choice} label=${t("Model profile")} value=${block.modelProfile} options=${modelChoices(models)}
                none=${definition.defaultModelProfile ? t("Default of the workflow ({name})", {name: definition.defaultModelProfile}) : t("The model of CodeAlta")}
                change=${value => change(value ? {modelProfile: value, model: null, tier: null, reasoning: null} : {modelProfile: null})}/>
            ${(block.model || block.tier) && html`<p className="ff-hint">${t("workflow.json names the model directly: {model}", {model: [block.model ?? block.tier, block.reasoning].filter(Boolean).join(" · ")})}</p>`}`}
        ${block.type === "flow" && html`<${Field} label=${t("Workflow")}>
            <${Select} value=${block.flow} change=${value => change({flow: value || null, ports: workflows.find(w => w.name === value)?.exits ?? []})}
                options=${[{value: "", label: t("Choose a workflow")}, ...workflows.filter(w => w.name !== current).map(w => ({value: w.name, disabled: !(w.exits?.length),
                    label: (w.displayName ? w.displayName + " (" + w.name + ")" : w.name) + (w.exits?.length ? "" : " · " + t("no exit"))}))]}/><//>
            <p className="ff-hint" style=${{marginTop: 6}}>${t("Ports")}: ${portsOf(id, definition).join(", ") || "—"}</p>
            <div className="ff-actions"><${Action} symbol="workflow" disabled=${!block.flow} onClick=${() => openFlow(block.flow)} text=${t("Open subflow")}/></div>`}
        ${!["command", "flow", "exit"].includes(block.type) && html`<${PortList} ports=${portsOf(id, definition)} change=${ports => change({ports})}/>`}
        ${block.type === "agent" && html`
            <${Switch} className="ff-check" checked=${block.report === true} label=${t("Reports for the completion report")} onChange=${e => change({report: e.target.checked || null})}/>
            <${Switch} className="ff-check" checked=${block.subSessions === true} label=${t("May start further sessions")} onChange=${e => change({subSessions: e.target.checked || null})}/>`}
        ${(incoming(definition, id) > 1 || block.join) && html`<${Switch} className="ff-check" checked=${block.join === "all"} label=${t("Wait for all incoming branches")}
            onChange=${e => change({join: e.target.checked ? "all" : null})}/>`}
        <div className="ff-actions" style=${{marginTop: 18}}><${Action} symbol="trash-2" variant="minimal" intent="danger" onClick=${() => { edit(d => removeBlock(d, id)); select(null); }} text=${t("Delete block")}/></div>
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
    const state = runState(run);
    return html`<aside className="ff-panel"><div className="ff-panel-head" style=${{marginTop: 0}}><h2>${t("Run {id}", {id: run.id})}</h2><${StateTag} status=${state}/></div>
        <p style=${{marginTop: 4, overflowWrap: "anywhere"}}>${run.task}</p>
        <div className="ff-meta">
            ${source && html`<span>${sourceOf(run)} · ${source.title}</span>`}
            <span>${t("Started")}: ${when(at(run.createdAt))}</span>
            ${run.targetCommit && html`<span>${t("Base")}: ${run.targetBranch} · <code>${run.targetCommit.slice(0, 10)}</code></span>`}
            ${run.concurrencyKey && html`<span>${t("Concurrency key")}: <code>${run.concurrencyKey}</code></span>`}
            ${run.worktree && html`<span>${t("Worktree")}: <code>${run.worktree}</code></span>`}
        </div>
        ${run.error && html`<p className="ff-reason">${said(run.error)}</p>`}
        <${Callout} compact className="ff-now" intent=${intents[state] ?? "none"} icon=${null} title=${t("Now")}>
            ${run.status === "finished" ? html`<p>${icon("circle-check", 14)}${t("Finished after {time}", {time: span(at(run.createdAt), at(run.endedAt ?? run.createdAt))})}</p>`
            : run.status === "cancelled" ? html`<p>${icon("circle-slash", 14)}${t("Cancelled after {time}", {time: span(at(run.createdAt), at(run.endedAt ?? run.createdAt))})}</p>`
            : run.blocks.filter(block => live.includes(block.status) || block.status === "failed").map(block => html`<p key=${block.block + "#" + block.round}>
                ${block.status === "running" ? html`<${Spinner} size=${12}/>` : icon(block.status === "failed" ? "circle-x" : "circle-help", 14)}
                <b>${block.block}</b> ${block.status === "running" ? t("works for {time}", {time: span(at(block.startedAt), now)})
                    : block.status === "asking" ? t("asks you something") : block.status === "waiting" ? t("waits for your decision") : t("has failed")}</p>`)}
        <//>
        ${(run.status === "running" || run.status === "blocked") && (stopping
            ? html`<${Callout} compact intent="warning" icon=${null} style=${{marginTop: 10}} role="alert">${t("Cancel this run? Its commands are stopped. The sessions of its agents and its worktree stay.")}
                <div className="ff-actions" style=${{marginTop: 8}}>
                    <${Action} intent="danger" disabled=${busy} onClick=${async () => { await invoke("runs.cancel", {runId: run.id}); setStopping(false); }} text=${t("Cancel the run")}/>
                    <${Action} variant="minimal" onClick=${() => setStopping(false)} text=${t("Let it run")}/></div><//>`
            : html`<div className="ff-actions"><${Action} symbol="square" iconSize=${13} onClick=${() => setStopping(true)} text=${t("Cancel the run")}/></div>`)}
        ${(run.status === "finished" || run.status === "cancelled") && html`<div className="ff-actions">
            ${run.status === "finished" && html`<${Action} symbol="clipboard-list" active=${report != null} disabled=${busy} onClick=${toggleReport} text=${report ? t("Hide the completion report") : t("Completion report")}/>`}
            ${run.worktree && html`<${Action} symbol="folder-minus" disabled=${busy} onClick=${() => invoke("runs.cleanup", {runId: run.id})} text=${t("Remove worktree")}/>`}
            <${Action} symbol="trash-2" variant="minimal" intent="danger" disabled=${busy} onClick=${async () => { if (await invoke("runs.delete", {runId: run.id})) back(); }} text=${t("Delete run")}/>
        </div>`}
        ${report && html`<section className="alta-card bp6-card ff-step ff-report"><strong>${report.title}</strong>
            ${report.sections.map((section, index) => html`<div key=${index}><h3>${said(section.heading)}</h3>
                ${section.lines.length === 1 ? html`<p>${section.lines[0]}</p>` : html`<ul>${section.lines.map((line, at) => html`<li key=${at}>${line}</li>`)}</ul>`}</div>`)}
            <h3>${t("As Markdown, to copy")}</h3><${Code} code=${reportMarkdown(report)} language="markdown"/></section>`}
        <h3>${t("Steps, the newest first")}</h3>
        ${[...run.blocks].reverse().map(block => {
            const key = block.block + "#" + block.round;
            const ports = block.status === "waiting" ? portsOf(block.block, definition) : [];
            const time = block.status === "cancelled" ? "" : block.endedAt ? t("took {time}", {time: span(at(block.startedAt), at(block.endedAt))}) : block.status === "failed" ? "" : t("for {time}", {time: span(at(block.startedAt), now)});
            return html`<section className=${"alta-card bp6-card ff-step" + (live.includes(block.status) ? " ff-live ff-" + block.status : "")} key=${key}>
                <header><strong title=${block.block}>${block.block}</strong><${StateTag} status=${block.status}>${block.port ? " → " + block.port : ""}<//></header>
                <p className="ff-hint">${[block.round > 0 ? t("Round {round}", {round: block.round + 1}) : "", time].filter(Boolean).join(" · ")}</p>
                ${block.question && html`<p className="ff-question">${block.question}</p>`}
                ${block.reason && html`<p className="ff-reason">${said(block.reason)}</p>`}
                ${block.status === "asking" && html`<p className="ff-hint" style=${{marginTop: 6}}>${block.questionUrl
                    ? t("Answer in the issue, then remove the label needs-info, or answer in the session.")
                    : t("Answer in the session. The run goes on when the agent has its result.")}</p>`}
                ${ports.length > 0 && html`<${Field} label=${t("Note for the blocks that follow")}>
                    <${Text} value=${notes[key]} change=${value => setNotes({...notes, [key]: value})}/><//>`}
                <div className="ff-actions" style=${{marginTop: 8}}>
                    ${ports.map(port => html`<${Action} key=${port} intent="primary" disabled=${busy}
                        onClick=${() => invoke("runs.decide", {runId: run.id, block: block.block, port, note: notes[key] || null})} text=${port}/>`)}
                    ${block.questionUrl && html`<${Action} intent="primary" symbol="external-link" iconSize=${13} title=${block.questionUrl} onClick=${() => openLink(block.questionUrl)}
                        text=${t("Question in issue #{number}", {number: source?.id ?? ""})}/>`}
                    ${block.session && html`<${Action} symbol="message-square" iconSize=${13} intent=${block.status === "asking" && !block.questionUrl ? "primary" : "none"}
                        onClick=${() => openSession(block.session)} text=${t("Open session")}/>`}
                    ${block.status === "failed" && html`<${Action} symbol="rotate-cw" iconSize=${13} disabled=${busy}
                        onClick=${() => invoke("runs.retry", {runId: run.id, block: block.block})} text=${t("Retry")}/>`}
                    ${block.status === "done" && html`<${Action} variant="minimal" symbol="file-output" iconSize=${13} active=${output?.key === key} onClick=${() => show(block)} text=${t("Show output")}/>`}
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

// Under which heading of the overview a run counts: it needs a person, failed, runs, finished or was cancelled.
const kinds = ["needs", "failed", "running", "finished", "cancelled"];
const kindOf = run => run.status === "finished" ? "finished" : run.status === "cancelled" ? "cancelled"
    : run.status === "blocked" || run.blocks.some(b => b.status === "failed") ? "failed"
    : run.blocks.some(b => b.status === "asking" || b.status === "waiting") ? "needs" : "running";
const kindLabel = kind => ({needs: t("Needs you"), failed: t("Failed"), running: t("Running"), finished: t("Finished"), cancelled: t("Cancelled"), all: t("All")})[kind];

// The workflow of a run: the longest name of the project its address ends with.
const flowOf = (run, workflows) => workflows.map(w => w.name).filter(name => run.workflow === name || run.workflow.endsWith("/" + name))
    .sort((a, b) => b.length - a.length)[0] ?? run.workflow.split("/").pop();

const when = time => new Date(time).toLocaleString(language(), {dateStyle: "short", timeStyle: "short"});

function dayOf(time) {
    const day = new Date(time).toDateString();
    if (day === new Date().toDateString()) return t("Today");
    if (day === new Date(Date.now() - 864e5).toDateString()) return t("Yesterday");
    return new Date(time).toLocaleDateString(language(), {weekday: "long", day: "numeric", month: "long"});
}

// Where the task of a run comes from, as "GitHub issue #12"; null for a task in free text.
function sourceOf(run) {
    const source = run.source;
    if (!source || source.kind === "text") return null;
    return (source.kind === "issue" ? t("GitHub issue") : source.kind === "pr" ? t("Pull request") : t("Work item")) + " " + (source.kind === "workItem" ? "" : "#") + source.id;
}

// What a run is about in one line: the title of its source, else its task.
const headline = run => run.source?.title || run.task;

// The runs the overview shows, newest first, in groups {key, runs}; a group of the status grouping is a kind.
function groupRuns(runs, listing, workflows) {
    const query = listing.query.trim().toLowerCase();
    const found = runs.filter(run => (listing.filter === "all" || kindOf(run) === listing.filter)
        && (!listing.workflow || flowOf(run, workflows) === listing.workflow)
        && (!query || [run.task, run.id, run.source?.title, run.source?.id, run.concurrencyKey].some(value => value != null && String(value).toLowerCase().includes(query))))
        .sort((a, b) => at(b.createdAt) - at(a.createdAt));
    const keyOf = {status: kindOf, day: run => dayOf(at(run.createdAt)), workflow: run => flowOf(run, workflows), key: run => run.concurrencyKey ?? "",
        source: run => run.source && run.source.kind !== "text" ? run.source.kind + "#" + run.source.id : ""}[listing.group] ?? (() => "");
    const groups = [];
    for (const run of found) {
        const key = keyOf(run);
        let group = groups.find(g => g.key === key);
        if (!group) groups.push(group = {key, runs: []});
        group.runs.push(run);
    }
    if (listing.group === "status") groups.sort((a, b) => kinds.indexOf(a.key) - kinds.indexOf(b.key));
    return groups;
}

function RunRow({run, flow, now, open, invoke, busy, openSession}) {
    const kind = kindOf(run);
    const failed = kind === "failed" ? run.blocks.find(b => b.status === "failed") : null;
    const asking = run.blocks.find(b => b.status === "asking" && b.session);
    const source = sourceOf(run);
    const rounds = Math.max(0, ...run.blocks.map(b => b.round));
    const stands = kind === "finished" || kind === "cancelled" ? t("{count} steps", {count: run.blocks.length})
        : [standsAt(run), failed?.block].filter(Boolean).join(", ");
    return html`<div role="row" tabIndex="0" className="ff-row" onClick=${open} onKeyDown=${e => { if (e.key === "Enter") open(); }}>
        <span role="cell"><${StateTag} status=${runState(run)}/></span>
        <span role="cell" className="ff-row-task"><b title=${run.task}>${headline(run)}</b><small>${source ?? t("Free text")}${run.concurrencyKey && run.concurrencyKey !== "default"
            && html` · <span title=${t("Concurrency key")}>${icon("key-round", 11)} ${run.concurrencyKey}</span>`} · <code>${run.id}</code></small></span>
        <span role="cell" className="ff-cell">${flow}</span>
        <span role="cell" className="ff-cell">${stands}${rounds > 0 && html` <span className="ff-round">· ${t("Round {round}", {round: rounds + 1})}</span>`}</span>
        <span role="cell" className="ff-cell">${when(at(run.createdAt))}</span>
        <span role="cell" className="ff-cell">${span(at(run.createdAt), run.endedAt ? at(run.endedAt) : now)}</span>
        <span role="cell" className="ff-row-actions" onClick=${e => e.stopPropagation()} onKeyDown=${e => e.stopPropagation()}>
            ${failed && html`<${Action} symbol="rotate-cw" iconSize=${13} disabled=${busy} onClick=${() => invoke("runs.retry", {runId: run.id, block: failed.block})} text=${t("Retry")}/>`}
            ${asking && html`<${Action} symbol="message-square" iconSize=${13} onClick=${() => openSession(asking.session)} text=${t("Open session")}/>`}
        </span></div>`;
}

// All runs of the project: counts that filter, a search, and groups. A click on a run shows it on its workflow.
function RunsOverview({runs, workflows, listing, change, open, invoke, busy, now, openSession}) {
    const set = patch => change({...listing, ...patch});
    const counts = Object.fromEntries(kinds.map(kind => [kind, runs.filter(run => kindOf(run) === kind).length]));
    const groups = groupRuns(runs, listing, workflows);
    const display = name => workflows.find(w => w.name === name)?.displayName || name;
    const heading = group => listing.group === "status" ? kindLabel(group.key) : listing.group === "workflow" ? display(group.key)
        : listing.group === "key" ? group.key || t("No key")
        : listing.group === "source" ? (group.key ? sourceOf(group.runs[0]) + (group.runs[0].source.title ? " · " + group.runs[0].source.title : "") : t("Free text"))
        : group.key;
    return html`<div className="ff-runs">
        <div className="ff-tiles">${["needs", "running", "failed", "finished", "all"].map(kind => html`<button type="button" key=${kind}
            className=${"ff-tile ff-" + kind} aria-pressed=${listing.filter === kind} onClick=${() => set({filter: listing.filter === kind ? "all" : kind})}>
            <b>${kind === "all" ? runs.length : counts[kind]}</b><span>${kindLabel(kind)}</span></button>`)}</div>
        <div className="ff-runs-tools">
            <${InputGroup} type="search" value=${listing.query} placeholder=${t("Search runs")} aria-label=${t("Search runs")}
                leftElement=${html`<span className="ff-input-icon">${icon("search", 14)}</span>`} onChange=${e => set({query: e.target.value})}/>
            <${Select} fill=${false} aria-label=${t("Workflow")} value=${listing.workflow} change=${value => set({workflow: value})}
                options=${[{value: "", label: t("All workflows")}, ...workflows.map(w => ({value: w.name, label: display(w.name)}))]}/>
            <span className="ff-grow"></span>
            <span className="ff-hint">${t("Group by")}</span>
            <${Select} fill=${false} aria-label=${t("Group by")} value=${listing.group} change=${value => set({group: value})}
                options=${[{value: "status", label: t("Status")}, {value: "day", label: t("Day")}, {value: "source", label: t("Source")},
                    {value: "workflow", label: t("Workflow")}, {value: "key", label: t("Concurrency key")}, {value: "none", label: t("No grouping")}]}/>
        </div>
        ${runs.length === 0 ? html`<div className="ff-runs-empty"><${NonIdealState} icon=${icon("list", 40)} description=${t("No runs yet")}/></div>`
        : groups.length === 0 ? html`<div className="ff-runs-empty"><${NonIdealState} icon=${icon("search", 40)} description=${t("No run matches")}/></div>`
        : html`<div className="ff-table" role="table" aria-label=${t("Runs")}>
            <div className="ff-row ff-row-head" role="row">${[t("Status"), t("Task"), t("Workflow"), t("Where it stands"), t("Started"), t("Duration"), ""]
                .map((label, index) => html`<span key=${index} role="columnheader">${label}</span>`)}</div>
            ${groups.flatMap(group => [
                listing.group !== "none" && html`<div key=${"group:" + group.key} className="ff-group" role="row"><span role="cell">${heading(group)}</span><span className="ff-hint">${group.runs.length}</span></div>`,
                ...group.runs.map(run => html`<${RunRow} key=${run.id} run=${run} flow=${display(flowOf(run, workflows))} now=${now} open=${() => open(run.id)}
                    invoke=${invoke} busy=${busy} openSession=${openSession}/>`)])}
        </div>`}
    </div>`;
}

// The form that starts a run of the workflow in the editor, over the canvas.
function StartDialog({name, label, ready, defaultKey, invoke, busy, failure, started, close}) {
    const [source, setSource] = useState("text");
    const [sourceId, setSourceId] = useState("");
    const [task, setTask] = useState("");
    const [branch, setBranch] = useState("");
    const [concurrencyKey, setConcurrencyKey] = useState("");
    const [items, setItems] = useState(null);
    const choose = async kind => {
        setSource(kind);
        setSourceId("");
        if (kind === "workItem") setItems(await invoke("workitems", {}, false) ?? []);
    };
    const filled = source === "text" ? task.trim().length > 0 : sourceId.trim().length > 0;
    const start = async () => {
        const run = await invoke("runs.start", {name, task: task.trim(), sourceKind: source, sourceId: source === "text" ? null : sourceId.trim(),
            targetBranch: branch.trim() || null, concurrencyKey: concurrencyKey.trim() || null, language: language()});
        if (run) started(run);
    };
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section className="ff-dialog alta-card bp6-card" role="dialog" aria-modal="true" aria-label=${t("Start a run of {name}", {name: label})}
            onKeyDown=${e => { if (e.key === "Escape") close(); }}>
            <div className="ff-panel-head ff-mint" style=${{marginTop: 0}}><span className="ff-symbol">${icon("play", 15)}</span>
                <h2 className="ff-grow">${t("Start a run of {name}", {name: label})}</h2>
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></div>
            <${Field} label=${t("Task source")}><${Select} value=${source} change=${choose}
                options=${[{value: "text", label: t("Free text")}, {value: "workItem", label: t("Work item")}, {value: "issue", label: t("GitHub issue")}, {value: "pr", label: t("Pull request")}]}/><//>
            ${source === "workItem" && html`<${Field} label=${t("Work item")}><${Select} value=${sourceId} change=${setSourceId}
                options=${[{value: "", label: items == null ? t("Loading…") : items.length === 0 ? t("No open work item") : t("Choose a work item")},
                    ...(items ?? []).map(item => ({value: item.shortId, label: item.shortId + " · " + item.title}))]}/><//>`}
            ${(source === "issue" || source === "pr") && html`<${Field} label=${source === "pr" ? t("Pull request number") : t("Issue number")}>
                <${Text} inputMode="numeric" value=${sourceId} placeholder="12" change=${setSourceId}/><//>`}
            <${Field} label=${source === "text" ? t("Task") : t("Additional instructions (optional)")}>
                <${TextArea} fill autoFocus className="ff-prose" value=${task} placeholder=${source === "text" ? t("What should this run do?") : ""} onChange=${e => setTask(e.target.value)}/><//>
            <${Field} label=${t("Target branch (optional)")}>
                <${Text} value=${branch} placeholder=${source === "issue" ? t("default branch") : ""} spellCheck=${false} change=${setBranch}/><//>
            <${Field} label=${t("Concurrency key (optional)")}>
                <${Text} value=${concurrencyKey} placeholder=${defaultKey ?? (source === "text" ? "" : "default")} spellCheck=${false} maxLength=${128} change=${setConcurrencyKey}/><//>
            <p className="ff-hint" style=${{marginTop: 4}}>${t("Runs of one source with the same key never run at the same time; different keys run in parallel.")}</p>
            ${!ready && html`<p className="ff-reason">${t("Save the workflow without faults to start a run.")}</p>`}
            ${failure && html`<${Callout} compact intent="danger" style=${{marginTop: 10}} role="alert">${failure}<//>`}
            <div className="ff-actions" style=${{justifyContent: "flex-end", marginTop: 16}}>
                <${Action} variant="minimal" onClick=${close} text=${t("Cancel")}/>
                <${Action} intent="primary" symbol="play" disabled=${!ready || !filled || busy} onClick=${start} text=${t("Start run")}/></div>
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
    // The editor shows one workflow; the runs are all runs of the project, and one of them on its workflow.
    const [view, setView] = useState("editor");
    const [listing, setListing] = useState({filter: "all", query: "", workflow: "", group: "status"});
    const [starting, setStarting] = useState(false);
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
    const definition = ran ?? (view === "editor" && draft?.name === name ? draft.definition : null);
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

    const flowRuns = (runs.data ?? []).filter(r => name && flowOf(r, workflows) === name).sort((a, b) => at(b.createdAt) - at(a.createdAt));
    const files = read && read.name === name ? parse(read.definition).blocks.map(b => b.file) : [];
    const connected = state.data?.connected === true;
    // A run starts from what is saved, and only from a workflow without faults.
    const ready = connected && draft != null && draft.name === name && !draft.dirty && !draft.fresh && (draft.errors ?? []).length === 0;
    const needing = (runs.data ?? []).filter(r => kindOf(r) === "needs" || kindOf(r) === "failed").length;
    // The detail of a run steps through the runs in the order of the overview.
    const ordered = groupRuns(runs.data ?? [], listing, workflows).flatMap(group => group.runs);
    const position = ordered.findIndex(r => r.id === runId);
    const shownFlow = shown ? flowOf(shown, workflows) : null;
    const display = flow => workflows.find(w => w.name === flow)?.displayName || flow;

    const notices = [
        !connected && state.data && html`<${Callout} key="service" compact intent="warning">${t("Start the Factory service: dotnet run --project service/Factory.Service")}<//>`,
        conflict && html`<${Callout} key="conflict" compact intent="warning" role="alert"><div className="ff-notice-row">${t("The file changed since it was read.")}
            <${Action} onClick=${discard} text=${t("Reload")}/><${Action} intent="warning" onClick=${() => save(true)} text=${t("Overwrite")}/></div><//>`,
        failure && html`<${Callout} key="failure" compact intent="danger" role="alert">${failure}<//>`,
        errors.length > 0 && html`<${Callout} key="errors" compact intent="danger"><ul>${errors.map((error, index) => html`<li key=${index}>${said(error)}</li>`)}</ul><//>`,
    ].filter(Boolean);

    const editorBar = html`<${Select} fill=${false} aria-label=${t("Workflow")} value=${name} disabled=${draft?.dirty || workflows.length === 0 && !draft?.fresh}
            change=${value => { setName(value); select(null); setDraft(null); setTrail([]); }}
            options=${[...(workflows.length === 0 && !draft?.fresh ? [{value: "", label: t("No workflow yet")}] : []),
                ...(draft?.fresh ? [{value: draft.name, label: draft.name}] : []),
                ...workflows.map(w => ({value: w.name, label: w.displayName ? w.displayName + " (" + w.name + ")" : w.name}))]}/>
        ${creating == null ? html`<${Action} symbol="plus" variant="minimal" disabled=${!connected || draft?.dirty} onClick=${() => setCreating("")} text=${t("New workflow")}/>`
            : html`<${Text} size="small" autoFocus value=${creating} change=${setCreating} placeholder=${t("Letters, digits, - and _")} aria-label=${t("Name of the new workflow")}
                onKeyDown=${e => { if (e.key === "Enter") create(); if (e.key === "Escape") setCreating(null); }}/>
                <${Action} intent="primary" disabled=${!workflowName.test(creating.trim()) || workflows.some(w => w.name === creating.trim())} onClick=${create} text=${t("Create")}/>
                <${Action} variant="minimal" onClick=${() => setCreating(null)} text=${t("Cancel")}/>`}
        ${trail.length > 0 && !draft?.dirty && html`<${Action} symbol="arrow-left" variant="minimal" onClick=${() => {
            setName(trail[trail.length - 1]); setTrail(trail.slice(0, -1)); setDraft(null); select(null);
        }} text=${t("Back to {name}", {name: trail[trail.length - 1]})}/>`}
        <span className="ff-grow"></span>
        ${editing && html`<span className="ff-hint">${draft.dirty ? t("Unsaved changes") : t("Saved")}</span>
            ${draft.dirty && html`<${Action} symbol="undo-2" variant="minimal" disabled=${busy} onClick=${discard} text=${t("Discard")}/>`}
            <span className="ff-divider"></span>
            <${Action} symbol="copy" variant="minimal" title=${t("Copy (Cmd+C)")} aria-label=${t("Copy (Cmd+C)")} disabled=${markedBlocks.length === 0} onClick=${copy}/>
            <${Action} symbol="scissors" variant="minimal" title=${t("Cut (Cmd+X)")} aria-label=${t("Cut (Cmd+X)")} disabled=${markedBlocks.length === 0} onClick=${cutOut}/>
            <${Action} symbol="clipboard-paste" variant="minimal" title=${clipboard ? t("Paste {count} blocks (Cmd+V)", {count: clipboard.blocks.length}) : t("Paste (Cmd+V)")} aria-label=${t("Paste (Cmd+V)")}
                disabled=${!clipboard} onClick=${pasteIn}/>
            <${Action} symbol="layout-grid" variant="minimal" title=${t("Arrange blocks")} aria-label=${t("Arrange blocks")} onClick=${() => { edit(d => ({...d, layout: arrange(d)})); fit(); }}/>
            <span className="ff-divider"></span>
            <${Action} symbol="save" intent="primary" disabled=${!draft.dirty || busy || !connected} onClick=${() => save(false)} text=${t("Save")}/>
            <${Action} symbol="play" disabled=${draft.fresh} onClick=${() => { setFailure(null); setStarting(true); }} text=${t("Start run…")}/>`}`;

    const runBar = html`<${Action} symbol="arrow-left" variant="minimal" onClick=${() => setRunId(null)} text=${t("All runs")}/>
        ${shown && html`<strong className="ff-bar-task" title=${shown.task}>${headline(shown)}</strong><${StateTag} status=${runState(shown)}/>`}
        <span className="ff-grow"></span>
        ${position >= 0 && html`<span className="ff-hint">${t("{index} of {count}", {index: position + 1, count: ordered.length})}</span>`}
        <${Action} variant="minimal" symbol="chevron-left" disabled=${position <= 0} title=${t("Previous run")} aria-label=${t("Previous run")} onClick=${() => openRun(ordered[position - 1].id)}/>
        <${Action} variant="minimal" symbol="chevron-right" disabled=${position < 0 || position >= ordered.length - 1} title=${t("Next run")} aria-label=${t("Next run")}
            onClick=${() => openRun(ordered[position + 1].id)}/>
        <span className="ff-divider"></span>
        <${Action} symbol="pencil" disabled=${!shown || !workflows.some(w => w.name === shownFlow)}
            title=${shown && !workflows.some(w => w.name === shownFlow) ? t("The workflow of this run no longer exists.") : ""} onClick=${() => toEditor(shownFlow)} text=${t("Open in editor")}/>`;

    const empty = view === "runs"
        ? run.error ? html`<${NonIdealState} icon=${icon("circle-x", 40)} description=${t("The run could not be read.")}/>` : html`<${NonIdealState} icon=${html`<${Spinner} size=${28}/>`} description=${t("Loading…")}/>`
        : !state.data || name && !document.error && !read ? html`<${NonIdealState} icon=${html`<${Spinner} size=${28}/>`} description=${t("Loading…")}/>`
        : html`<${NonIdealState} icon=${icon("workflow", 40)} description=${t("Create the first workflow of this project.")}
            action=${connected && creating == null ? html`<${Action} symbol="plus" intent="primary" onClick=${() => setCreating("")} text=${t("New workflow")}/>` : undefined}/>`;

    return html`<div ref=${app} className="ff-app" style=${themeVars(theme)}><style>${styles}</style>
        <header className="ff-bar"><span className="ff-emblem">${icon("workflow", 16)}</span><strong className="ff-title">${t("Factory")}</strong>
            <${ButtonGroup} className="ff-views">
                <${Action} symbol="pencil" active=${view === "editor"} aria-pressed=${view === "editor"} onClick=${() => toEditor(null)} text=${t("Editor")}/>
                <${Action} symbol="list" active=${view === "runs"} aria-pressed=${view === "runs"} onClick=${showRuns} text=${t("Runs")}
                    endIcon=${needing > 0 ? html`<span className="ff-count" title=${t("{count} runs need you", {count: needing})}>${needing}</span>` : undefined}/><//>
            <span className="ff-divider"></span>
            ${view === "editor" ? editorBar : runId ? runBar : html`<span className="ff-grow"></span>`}
            <${Tag} minimal round intent=${connected ? "success" : "danger"} title=${state.data?.state ?? ""} icon=${icon(connected ? "plug-zap" : "unplug", 12)}>${connected ? t("connected") : t("not connected")}<//>
        </header>
        ${notices.length > 0 && html`<div className="ff-notices">${notices}</div>`}
        ${view === "runs" && !runId ? html`<main className="ff-work ff-runs-main"><${RunsOverview} runs=${runs.data ?? []} workflows=${workflows} listing=${listing} change=${setListing}
            open=${openRun} invoke=${invoke} busy=${busy} now=${now} openSession=${session => alta.host.openSession(session)}/></main>`
        : html`<div className="ff-work">
            ${editing && html`<aside className="ff-side"><h3>${t("Blocks")}</h3>
                ${["agent", "script", "command", "wait", "flow", "exit"].map(type => html`<button type="button" key=${type} className=${"ff-palette ff-" + tones[type]} title=${t(hints[type])}
                    onClick=${() => { let id; edit(d => { const added = addBlock(d, type); id = added.id; return added.definition; }); select(id ?? null); setManaging(false); fit(); }}>
                    <span className="ff-symbol">${icon(symbols[type], 15)}</span>${t(names[type])}</button>`)}
                ${definition.blocks.length > 0 && html`<h3>${t("Outline")}</h3>
                    ${definition.blocks.map(b => html`<button type="button" key=${b.id} className=${"ff-palette ff-outline ff-" + tones[b.type]} aria-pressed=${b.id === selected}
                        onClick=${() => { select(b.id); setManaging(false); board.current?.fitView({nodes: [{id: shownAs(b.id)}], maxZoom: 1, padding: .4, duration: 200}); }}>
                        <span className="ff-symbol">${icon(symbols[b.type], 13)}</span><span>${b.label || b.id}</span></button>`)}`}
            </aside>`}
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
                    : html`<div className="ff-empty">${empty}</div>`}
                ${above && html`<div className="ff-backdrop"></div>
                    <section className="ff-overlay" aria-label=${overlay.label}>
                        <header className="ff-overlay-head"><span className="ff-emblem">${icon("workflow", 15)}</span>${contexts.map((ctx, index) => html`<span key=${index} className="ff-crumb">
                            ${index > 0 && html`<span className="ff-hint">›</span>`}
                            <${Action} variant="minimal" disabled=${index === contexts.length - 1} onClick=${() => setLayers(layers.slice(0, index))} text=${ctx.label}/></span>`)}
                            <span className="ff-grow"></span>
                            <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${() => setLayers([])}/></header>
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
                        setTrail(current => [...current, name]); setName(flow); setDraft(null); select(null);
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
                    recent=${flowRuns.slice(0, 3)} openRun=${openRun}
                    allRuns=${() => { setListing({...listing, filter: "all", query: "", workflow: name}); setRunId(null); setView("runs"); select(null); }}
                    modules=${read?.modules}/>`}
        </div>`}
        ${starting && editing && html`<${StartDialog} name=${name} label=${display(name)} ready=${ready} defaultKey=${draft.definition?.concurrencyKey} invoke=${invoke} busy=${busy}
            failure=${failure} started=${started => { setStarting(false); runs.reload(); openRun(started.id); }} close=${() => setStarting(false)}/>`}
    </div>`;
}
