// The inspector beside the board: a block, the ends, the settings of the workflow and its automations, model profiles.
import {language, said, t} from "./i18n.js";
import {presentation, END, ERROR, INPUT, START, canHaveRepo, placeholderValue, repoPlaceholders, briefingOf, canFail, checksParagraph, commandOf, loopsOf, limitsReturns, limitReturns, returnLimit, DEFAULT_MAX_RETURNS, runValues, connect, reconnect, detach, disconnect, edgeKey, incoming, openPorts, portsOf, skipPortOf, removeBlock, renameBlock, updateBlock, updateWorkflow, validId, automationText, automationWorkflows} from "./graph.js";
import {Fragment, useEffect, useRef, useState} from "react";
import {InputGroup, Switch, Tag, TextArea} from "@blueprintjs/core";
import {Code, Markdown, html} from "codealta";
import {at, headline, outcomeOf, runState} from "./runs.js";
import {Action, Field, ModelProfilesEditor, Segmented, Select, Text, describeModel, efforts, icon, modelLabel, rich, tiers} from "./controls.js";
import {colors, cardIcons, names, does, endBlockDoes, outcomes, stops, tones, symbols, StateTag, workflowName, span} from "./catalog.js";
import {when} from "./runview.js";

function ContractFields({label, values, change}) {
    const [name, setName] = useState("");
    const entries = Object.entries(values ?? {});
    const apply = entries => change(entries.length ? Object.fromEntries(entries) : null);
    return html`<${Field} label=${label}>
        ${entries.map(([key, value]) => html`<div key=${key} className="ff-actions">
            <code>${key}</code>
            <${Text} value=${value} spellCheck=${false} change=${next => apply(entries.map(entry => entry[0] === key ? [key, next] : entry))}/>
            <${Action} variant="minimal" symbol="trash-2" title=${t("Remove")} onClick=${() => apply(entries.filter(entry => entry[0] !== key))}/>
        </div>`)}
        <div className="ff-actions">
            <${Text} value=${name} spellCheck=${false} change=${setName} placeholder=${t("Name")}/>
            <${Action} text=${t("Add")} disabled=${!validId(name) || Object.hasOwn(values ?? {}, name)}
                onClick=${() => { apply([...entries, [name, ""]]); setName(""); }}/>
        </div>
    <//>`;
}

// Where every port of a block leads, with a block to choose for each: connecting without dragging. A port that leads
// nowhere is marked; a connection back to a block nearer the start is a loop. fixed: the ports cannot change.
export function Connections({definition, id, edit, fixed, note}) {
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
    const chooseTarget = (c, port, to) => edit(d => {
        if (!c) return to ? connect(d, id, port, to) : d;
        return to ? reconnect(d, edgeKey(c), id, port, to) : disconnect(d, edgeKey(c));
    });
    const rows = ports.flatMap(port => {
        const going = definition.connections.filter(c => c.from === id && c.port === port);
        return (going.length ? going : [null]).map((c, index) => ({port, c, first: index === 0}));
    });
    const loops = definition.connections.filter(c => c.from === id && back(c)).length;
    const open = openPorts(definition, id);
    // Where a failure of the block goes: none of its ports, so nothing to remove; without a connection the run stops there.
    const failing = canFail(block) && !ports.includes(ERROR);
    const failures = failing ? definition.connections.filter(c => c.from === id && c.port === ERROR) : [];
    const stopOptions = [{value: "", label: t("Stops the run")}, ...options.slice(1)];
    return html`<section className="ff-sec"><h3 className="ff-sec-title">${t("Ports & connections")}<span className="ff-grow"></span>
            ${loops > 0 && html`<span className="ff-loops">${icon("undo-2", 11)}${loops === 1 ? t("1 loop back") : t("{count} loops back", {count: loops})}</span>`}</h3>
        ${rows.map(({port, c, first}) => html`<div key=${port + "|" + (c?.to ?? "")} className="ff-conn">
            <span className=${"ff-port" + (!c ? (open.includes(port) ? " ff-port-open" : "") : back(c) ? " ff-port-back" : "")} title=${port}>${c && back(c) && icon("undo-2", 11)}${port}</span>
            ${icon("arrow-right", 14)}
            <${Select} value=${c?.to ?? ""} aria-label=${t("Where {port} leads", {port})} className=${!c && open.includes(port) ? "ff-bad" : ""}
                change=${to => chooseTarget(c, port, to)} options=${options}/>
            ${first ? html`<${Action} variant="minimal" symbol="x" disabled=${fixed} aria-label=${t("Remove {name}", {name: port})}
                    title=${fixed ? t("The ports of this block are fixed") : t("Remove the port")} onClick=${() => setPorts(ports.filter(p => p !== port))}/>`
                : html`<${Action} variant="minimal" symbol="unlink" aria-label=${t("Remove this connection")} title=${t("Remove this connection")} onClick=${() => edit(d => disconnect(d, edgeKey(c)))}/>`}
            ${c && back(c) && limitsReturns(definition) && html`<label className="ff-conn-limit" title=${t("How often this connection may send the work back in a run before the run stops. Empty: the limit of the workflow. 0: no limit.")}>
                <span>${t("Sends back at most")}</span>
                <${InputGroup} type="number" min="0" className="ff-narrow" value=${c.maxReturns ?? ""} placeholder=${String(returnLimit(definition, null))}
                    aria-label=${t("How often {port} may send the work back to {block}", {port, block: c.to})}
                    onChange=${e => edit(d => limitReturns(d, edgeKey(c), e.target.value === "" ? null : Math.max(0, Math.floor(Number(e.target.value)) || 0)))}/>
                <span>${t("times")}</span></label>`}
        </div>`)}
        ${failing && (failures.length > 0 ? failures : [null]).map(c => html`<div key=${"error|" + (c?.to ?? "")} className="ff-conn">
            <span className="ff-port ff-port-error" title=${t("On failure")}>${icon("triangle-alert", 11)}${ERROR}</span>
            ${icon("arrow-right", 14)}
            <${Select} value=${c?.to ?? ""} aria-label=${t("Where a failure leads")} options=${stopOptions}
                change=${to => chooseTarget(c, ERROR, to)}/>
            ${c ? html`<${Action} variant="minimal" symbol="unlink" aria-label=${t("Remove this connection")} title=${t("Remove this connection")} onClick=${() => edit(d => disconnect(d, edgeKey(c)))}/>`
                : html`<span></span>`}
        </div>`)}
        ${failing && html`<p className="ff-hint ff-conn-note">${rich("On failure, {error}: where the run goes when the block fails, or takes a port without a connection, with the reason as its output. Empty: the run stops at the block.",
            {error: html`<code>${ERROR}</code>`})}</p>`}
        ${!fixed && html`<div className="ff-add-port"><${Text} value=${name} change=${setName} placeholder=${t("New port")} aria-label=${t("New port")} spellCheck=${false}
                onKeyDown=${e => { if (e.key === "Enter") add(); }}/>
            <${Action} symbol="plus" disabled=${!name.trim()} onClick=${add} text=${t("Add")}/></div>`}
        ${note && html`<p className="ff-hint ff-conn-note">${note}</p>`}</section>`;
}
// The head of the inspector: the kind of block, its id (renamed in place) and what it does.
export function InspectorHead({type, eyebrow, title, rename, children}) {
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
export function ProblemCallouts({problems, type, removable, removePort}) {
    return problems.map((problem, index) => html`<div key=${index} className="ff-problem" role="alert">
        ${problem.port ? html`<b>${t("Port {port} is not connected.", {port: problem.port})}</b> ${t(stops[type] ?? stops.agent)} ${t("Connect it below or on the board, or remove the port.")}
            ${removable && html`<div className="ff-actions"><${Action} symbol="x" onClick=${() => removePort(problem.port)} text=${t("Remove port {port}", {port: problem.port})}/></div>`}`
        : html`<b>${said(problem.message)}</b>`}</div>`);
}
// Switches a block rarely needs, folded, each with what it does.
// What an agent, including one at a decision, reads of the run: the source whole or as a summary (what it is and
// where), and the results of the blocks it names, all of them when it names none.
export function Reads({definition, id, block, preset, change}) {
    const others = definition.blocks.filter(b => b.id !== id && b.type !== "exit" && b.type !== "end").map(b => b.id);
    const reads = block.reads ?? [];
    const toggle = other => {
        const next = reads.includes(other) ? reads.filter(r => r !== other) : [...reads, other];
        change({reads: next.length > 0 ? next : null});
    };
    const inherited = preset?.source;
    const acceptance = block.decisionMode === "agent";
    return html`<section className="ff-sec"><h3 className="ff-sec-title">${t("What it reads")}</h3>
        <${Field} group label=${t("Source in the prompt")}><${Segmented} fill label=${t("Source in the prompt")} value=${block.source ?? inherited ?? "full"}
            change=${value => change({source: value === (inherited ?? "full") ? null : value})}
            options=${[{value: "full", label: t("Whole")}, {value: "summary", label: t("Summary")}]}/><//>
        <p className="ff-hint">${acceptance ? t("Use Whole if the requirement is in the issue description or comments. Incoming outputs are always included.")
            : t("Summary: what the source is and where (number, title, address, labels), without its text and comments. Enough to publish, merge or decide.")}</p>
        ${others.length > 0 && html`<div className="ff-field"><span>${t("Results it reads")}</span>
            <div className="ff-chips" role="group" aria-label=${t("Results it reads")}>${others.map(other => html`<button type="button" key=${other}
                className=${"ff-lbl ff-lbl-big ff-read" + (reads.includes(other) ? " ff-read-on" : "")} aria-pressed=${reads.includes(other)} onClick=${() => toggle(other)}>${other}</button>`)}</div></div>
            <p className="ff-hint">${reads.length === 0 ? t("None chosen: the latest result of every block that is done.") : acceptance ? t("These results and the incoming outputs.") : t("Only these; a subflow with all of its blocks.")}</p>`}</section>`;
}
export function More({rows}) {
    const on = rows.filter(row => row.checked).length;
    return html`<details className="ff-more"><summary>${t("More")} <span className="ff-hint">· ${on === 0 ? t("{count} switches, all off", {count: rows.length}) : t("{count} of {total} on", {count: on, total: rows.length})}</span></summary>
        ${rows.map(row => html`<div key=${row.label} className="ff-switch"><${Switch} checked=${row.checked} label=${row.label} onChange=${e => row.change(e.target.checked)}/>
            <small>${row.hint}</small></div>`)}</details>`;
}
// A choice among names. One that the list does not have, such as a profile of another computer, stays selectable.
export function Choice({label, value, options, none, change}) {
    const listed = options.some(option => option.value === value);
    return html`<${Field} label=${label}><${Select} value=${value} change=${next => change(next || null)}
        options=${[{value: "", label: none}, ...(value && !listed ? [{value, label: value}] : []), ...options]}/><//>`;
}
export const modelChoices = models => models.map(profile => ({value: profile.name, label: profile.name + " (" + describeModel(profile) + ")"}));
// What starts an automation, in words: a label on an issue or a pull request, or a schedule.
export function automationTrigger(trigger) {
    const code = value => html`<code>${value}</code>`;
    const label = /^(issue|pull_request)@labeled:(.+)$/.exec(trigger);
    if (label) return rich(label[1] === "issue" ? "an issue gets the label {label}" : "a pull request gets the label {label}", {label: code(label[2])});
    const ready = /^issue@ready:(.+)$/.exec(trigger);
    if (ready) return rich("a worker takes an issue with {label}", {label: code(ready[1])});
    const cron = /^cron[:@](.+)$/.exec(trigger);
    return cron ? rich("the schedule {cron}", {cron: code(cron[1])}) : code(trigger);
}
// The automations of CodeAlta that start this workflow, and a new one: on a label of an issue or pull request, or on a
// schedule with a task. CodeAlta makes it off; the person switches it on in its Automations tab.
export function Automations({name, list, invoke, busy, changed}) {
    const [form, setForm] = useState(null);     // {when, label, cron, task, shared}
    const [made, setMade] = useState(false);
    useEffect(() => { setForm(null); setMade(false); }, [name]);
    const mine = (list ?? []).filter(a => automationWorkflows(a.name).includes(name));
    const create = async () => {
        const when = form.when === "issue" && form.worker ? "worker" : form.when;
        if (await invoke("automations.create", {name, when, label: form.label, cron: form.cron, task: form.task, shared: form.shared}, false)) {
            setForm(null); setMade(true); changed();
        }
    };
    const ready = form && (form.when === "schedule" ? form.cron.trim() && form.task.trim() : form.label.trim());
    return html`<section className="ff-sec"><h3 className="ff-sec-title">${t("Automations")}<span className="ff-grow"></span>
            <span className="ff-chip"><b>${mine.filter(a => a.enabled).length}</b> ${t("on")}</span></h3>
        ${mine.length === 0 && !form ? html`<p className="ff-hint ff-sec-text">${t("No automation starts this workflow.")}</p>`
            : mine.map(a => html`<div key=${a.id} className="ff-auto"><b>${automationText(a.name, name)}</b>
                <${Tag} minimal round intent=${a.enabled ? "success" : "none"}>${a.enabled ? t("on") : t("off")}<//>
                <span className="ff-hint">${a.triggers.map((trigger, i) => html`<span key=${i}>${i > 0 && ", "}${t("When")} ${automationTrigger(trigger)}</span>`)}</span></div>`)}
        ${made && html`<p className="ff-hint-line">${icon("info", 14)}<span>${t("Made off: switch it on in the Automations tab of CodeAlta.")}</span></p>`}
        ${form ? html`<div className="ff-auto-form">
                <${Segmented} fill label=${t("When")} value=${form.when} change=${when => setForm({...form, when})}
                    options=${[{value: "issue", label: t("Issue label")}, {value: "pr", label: t("PR label")}, {value: "schedule", label: t("Schedule")}]}/>
                ${form.when === "schedule" ? html`
                    <${Field} label=${t("Cron expression")}><${Text} className="ff-mono" value=${form.cron} placeholder="0 9 * * 1-5" change=${cron => setForm({...form, cron})}/><//>
                    <${Field} label=${t("Task of the run")}><${TextArea} fill className="ff-prose" value=${form.task} onChange=${e => setForm({...form, task: e.target.value})}/><//>`
                : html`<${Field} label=${t("Label")}><${Text} className="ff-mono" value=${form.label} placeholder="factory" change=${label => setForm({...form, label})}/><//>`}
                ${form.when === "issue" && html`<div className="ff-switch"><${Switch} checked=${!!form.worker} label=${t("Take ready issues as a worker")} onChange=${e => setForm({...form, worker: e.target.checked})}/>
                    ${form.worker && html`<small>${t("Local GitHub worker. Configure factory-worker:worker in Providers and set the limit in Automations.")}</small>`}</div>`}
                ${!(form.when === "issue" && form.worker) && html`<div className="ff-switch"><${Switch} checked=${form.shared} label=${t("Keep it in the repository")} onChange=${e => setForm({...form, shared: e.target.checked})}/>
                    <small>${t("In .alta/config.toml of the project, for everyone who works in it; otherwise only on this computer.")}</small></div>`}
                <div className="ff-actions"><${Action} intent="primary" disabled=${busy || !ready} onClick=${create} text=${t("Create")}/>
                    <${Action} variant="minimal" onClick=${() => setForm(null)} text=${t("Cancel")}/></div></div>`
            : html`<div className="ff-actions"><${Action} symbol="zap" onClick=${() => { setMade(false); setForm({when: "issue", label: "", cron: "", task: "", shared: false}); }} text=${t("New automation…")}/></div>`}
    </section>`;
}
// What the workflow says besides its blocks, shown while no block is selected.
export function WorkflowSettings({name, definition, edit, models, manageModels, automations, project, invoke, busy, recent, openRun, allRuns, modules}) {
    const change = patch => edit(d => updateWorkflow(d, patch));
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
            <${RunsChecks} definition=${definition} change=${change}/>
            <div className="ff-switch"><${Switch} checked=${definition.questionsOnSource !== false} label=${t("Questions go to the issue or pull request too")}
                onChange=${e => change({questionsOnSource: e.target.checked ? null : false})}/>
                <small>${t("As a comment, which an answer on GitHub continues. Off: a question stays in CodeAlta, in the canvas, the session and a notification.")}</small></div>
            ${definition.questionsOnSource !== false && html`<${Field} label=${t("Label for questions")}><${Text} className="ff-mono ff-narrow-wide" value=${definition.questionTag} placeholder="needs-info" spellCheck=${false}
                maxLength=${50} change=${value => change({questionTag: value.trim() ? value : null})}/>
                <span className="ff-hint">${t("A question of an agent goes to the issue or pull request of the run with this label, until it is answered.")}</span><//>`}</section>
        <section className="ff-sec"><h3 className="ff-sec-title">${t("Runs")}</h3>
            <div className="ff-switch"><${Switch} checked=${project?.data?.oneRunAtATime === true} disabled=${!project?.data || busy} label=${t("One run at a time in this project")}
                onChange=${async e => { if (await invoke("project.settings.save", {oneRunAtATime: e.target.checked}, false)) project.reload(); }}/>
                <small>${rich("For every workflow of the project: a run that starts while another one is on its way, also one that waits for a decision, waits in line. Kept in {file}, with the project. For only some steps, such as tests on a fixed port, give those blocks a lock instead.",
                    {file: html`<code>.alta/factory/settings.json</code>`})}</small></div>
            <div className="ff-switch"><${Switch} checked=${definition.worktree === true} label=${t("Each run works in a git worktree of its own")} onChange=${e => change({worktree: e.target.checked})}/>
                <small>${t("Agents, scripts and commands of a run share it.")}</small></div>
            ${definition.worktree === true && html`<div className="ff-switch"><${Switch} checked=${definition.keepWorktree === true} label=${t("Keep the worktree when a run finishes")}
                onChange=${e => change({keepWorktree: e.target.checked})}/>
                <small>${t("Off: it goes as soon as the run finishes, unless it has changes not committed; its branch goes with it once the target branch on origin has its work. A run that failed or was cancelled keeps it.")}</small></div>`}
            <div className="ff-switch"><${Switch} checked=${definition.keepSessions === true} label=${t("Keep the sessions in the list when a run finishes")}
                onChange=${e => change({keepSessions: e.target.checked})}/>
                <small>${t("Off: the sessions of its agents are archived, with their history; Open session in the run brings one back to read it. A run that failed or was cancelled keeps them in the list.")}</small></div>
            ${limitsReturns(definition) ? html`<${Field} label=${t("Limit of a way back")}><${InputGroup} type="number" min="0" className="ff-narrow" value=${definition.maxReturns ?? ""} placeholder=${String(DEFAULT_MAX_RETURNS)}
                onChange=${e => change({maxReturns: e.target.value === "" ? null : Math.max(0, Math.floor(Number(e.target.value)) || 0)})}/>
                <span className="ff-hint">${t("How often one connection may send the work back before the run stops. A connection that leads back can have its own number, under Ports & connections of its block. 0: no limit.")}</span><//>`
            : html`<${Field} label=${t("Round limit of a block")}><${InputGroup} type="number" min="0" className="ff-narrow" value=${definition.maxRounds ?? ""} placeholder="3"
                onChange=${e => change({maxRounds: e.target.value === "" ? null : Math.max(0, Math.floor(Number(e.target.value)) || 0)})}/>
                <span className="ff-hint">${rich("How often one block may run before the run stops. 0: no limit. Format 3 limits each way back for itself: {command} converts the workflow.",
                    {command: html`<code>alta factory migrate</code>`})}</span><//>`}
            <${Field} label=${t("Keep finished runs (days)")}><${InputGroup} type="number" min="0" className="ff-narrow" value=${definition.keepRuns ?? ""} placeholder="30"
                onChange=${e => change({keepRuns: e.target.value === "" ? null : Math.max(0, Math.floor(Number(e.target.value)) || 0)})}/>
                <span className="ff-hint">${t("Then a finished or cancelled run goes, with its worktree; one whose worktree has changes not committed stays. 0: for good.")}</span><//>
            <${Field} label=${t("Starts from")}>
                <div className="ff-sources">${[["text", t("Free text")], ["issue", t("GitHub issue")], ["pr", t("Pull request")], ["workItem", t("Work item")]].map(([kind, label]) => html`
                    <${Switch} key=${kind} inline checked=${!definition.sources || definition.sources.includes(kind)} label=${label}
                        onChange=${e => { const now = (definition.sources ?? ["text", "issue", "pr", "workItem"]).filter(k => k !== kind).concat(e.target.checked ? [kind] : []);
                            change({sources: now.length === 4 || now.length === 0 ? null : ["text", "issue", "pr", "workItem"].filter(k => now.includes(k))}); }}/>`)}</div>
                <span className="ff-hint">${t("A run of another source is refused, in the canvas, the CLI and automations.")}</span><//>
            <${Field} label=${t("Concurrency key (optional)")}><${Text} value=${definition.concurrencyKey} spellCheck=${false}
                maxLength=${128} change=${value => change({concurrencyKey: value})}/>
                <span className="ff-hint">${t("Runs of one source with the same key never run at the same time; different keys run in parallel.")}</span><//></section>
        <${InputsEditor} inputs=${definition.inputs ?? []} change=${list => change({inputs: list.length > 0 ? list : null})}/>
        <${ReposEditor} repos=${definition.repos ?? []} change=${list => change({repos: list.length > 0 ? list : null})}/>
        <${Automations} name=${name} list=${automations.data} invoke=${invoke} busy=${busy} changed=${() => automations.reload()}/>
        <section className="ff-sec"><h3 className="ff-sec-title">${t("Latest runs")}<span className="ff-grow"></span>
                <${Action} variant="minimal" onClick=${allRuns} text=${t("All →")}/></h3>
            ${recent.length === 0 ? html`<p className="ff-hint ff-sec-text">${t("No runs yet")}</p>`
                : recent.map(run => html`<button type="button" key=${run.id} className="ff-outline-row ff-recent" onClick=${() => openRun(run.id)} title=${run.task}>
                    <span>${headline(run)}</span><${StateTag} status=${runState(run)} outcome=${outcomeOf(run)}/></button>`)}</section>
        ${modules && html`<details className="ff-more"><summary>${t("Script API")} <span className="ff-hint">· ${t("what a script can import")}</span></summary>
            <${Code} code=${modules} language="typescript"/></details>`}
        <p className="ff-hint ff-foot-note">${t("Rename, duplicate and delete are in the ⋯ menu beside the workflow, in the bar.")}</p></aside>`;
}
// The model profiles of this computer: a name for a tier or a model, with a reasoning effort.
export function ModelProfiles({models, catalog, invoke, busy, changed, close}) {
    return html`<aside className="ff-panel"><${PanelHead} back=${close} backText=${t("Back to the workflow")} title=${t("Model profiles")}/>
        <${ModelProfilesEditor} models=${models} catalog=${catalog} invoke=${invoke} busy=${busy} changed=${changed}/></aside>`;
}
// The head of a panel that another one opened: back to it, and the title.
export const PanelHead = ({back, backText, title, children}) => html`<${Action} variant="minimal" symbol="arrow-left" onClick=${back} text=${backText} style=${{marginLeft: -6}}/>
    <div className="ff-panel-head"><h2>${title}</h2>${children}</div>`;
export function SubflowMaker({count, workflows, make}) {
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
export function EndsPanel({definition, id, edit, problems}) {
    return html`<aside className="ff-panel">
        <${InspectorHead} type=${id} eyebrow=${t(names[id])} title=${t(names[id])}>${t(does[id])}<//>
        <${ProblemCallouts} problems=${problems} type="start"/>
        ${id === START && html`<${Connections} definition=${definition} id=${START} edit=${edit} fixed=${true}/>`}</aside>`;
}
// A list of labels to add or to remove: a chip for each, and a field that adds one with Enter.
export function LabelList({label, items, kind, change}) {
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
export function LabelsPreview({block, latest}) {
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
export function PlaceholderChips({items, insert}) {
    return html`<div className="ff-holders"><span className="ff-holders-title">${t("Placeholders")}</span>
        ${items.map(([name, text]) => html`<button type="button" key=${name} className="ff-holder" title=${t("Insert {name}", {name: "{" + name + "}"})}
            onClick=${() => insert("{" + name + "}")}><code>{${name}}</code><small>${text}</small></button>`)}</div>`;
}
// What each value of the run stands for, with its value in the latest run where it has one.
export function runHolders(latest, names) {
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
// The inputs of the workflow as placeholders, each with its value in the latest run, else what it is.
export const inputHolders = (definition, latest) => (definition.inputs ?? []).filter(input => input.name).map(input =>
    [INPUT + "." + input.name, latest?.inputs?.[input.name] || input.label || t("an input of the run")]);
// The further repositories of the workflow as placeholders, each with its value in the latest run, else what it is.
// comment: for a comment, which names no folder of this computer.
export const repoHolders = (definition, latest, comment = false) => repoPlaceholders(definition, comment).map(name => {
    const [, repo, field] = name.split(".");
    const text = {worktree: t("the worktree of {repo}", {repo}), target: t("the target branch of {repo}", {repo}), base: t("the commit {repo} started from", {repo})}[field];
    return [name, (latest && placeholderValue(name, latest)) || text];
});
// The name of the variable an input is in the environment of commands, as the service names it.
export const variableOf = name => "INPUT_" + String(name).toUpperCase().replace(/-/g, "_");
// The start of the names of the variables of a further repository, as the service names them.
export const repoVariableOf = name => "REPO_" + String(name).toUpperCase().replace(/-/g, "_") + "_";
const variableName = /^[A-Za-z_][A-Za-z0-9_]*$/;
const badReference = /\$\{(?!(?:secret|var|env):[A-Za-z0-9_.-]+\})/;
// The environment of the commands of a block: a name and a value each. CodeAlta puts the references in a value in when
// the block runs; a secret is named there, never written down. A row without a name is kept here until it has one.
export function EnvList({env, inputs, repos = [], change}) {
    const rowsOf = () => Object.entries(env ?? {}).map(([name, value]) => ({name, value}));
    const [rows, setRows] = useState(rowsOf);
    const asEnv = list => {
        const entries = list.filter(row => row.name.trim()).map(row => [row.name.trim(), row.value]);
        return entries.length > 0 ? Object.fromEntries(entries) : null;
    };
    const kept = JSON.stringify(env ?? null);
    useEffect(() => { if (JSON.stringify(asEnv(rows)) !== kept) setRows(rowsOf()); }, [kept]);
    const set = list => { setRows(list); change(asEnv(list)); };
    const setRow = (index, patch) => set(rows.map((row, i) => i === index ? {...row, ...patch} : row));
    const nameProblem = row => {
        const name = row.name.trim();
        const owner = repos.find(repo => name.toUpperCase().startsWith(repoVariableOf(repo.name)));
        return !name ? null : !variableName.test(name) ? t("Letters, digits and _, not starting with a digit.")
            : /^INPUT_/i.test(name) ? t("INPUT_ is for the inputs of the run.")
            : owner ? t("{prefix} is for the repository {repo}.", {prefix: repoVariableOf(owner.name), repo: owner.name})
            : rows.filter(other => other.name.trim() === name).length > 1 ? t("The name is used more than once.") : null;
    };
    const valueProblem = row => badReference.test(row.value)
        ? t("Write a reference as {secret}, {var} or {env}.", {secret: "${secret:NAME}", var: "${var:NAME}", env: "${env:NAME}"}) : null;
    return html`<section className="ff-sec"><h3 className="ff-sec-title">${t("Environment")}<span className="ff-grow"></span>
            <span className="ff-chip"><b>${rows.filter(row => row.name.trim()).length}</b> ${t("variables")}</span></h3>
        <div className="ff-info">${icon("key-round", 14)}<span>${rich("Refer to a secret as {secret}, never enter its value; CodeAlta keeps the secrets under Settings > Secrets and environment.",
            {secret: html`<code>${"${secret:NAME}"}</code>`})}</span></div>
        ${rows.map((row, index) => {
            const problem = nameProblem(row) ?? valueProblem(row);
            return html`<${Fragment} key=${index}><div className="ff-env-row">
                <${InputGroup} className="ff-mono" value=${row.name} spellCheck=${false} placeholder="NAME" intent=${nameProblem(row) ? "danger" : "none"}
                    aria-label=${t("Name of variable {n}", {n: index + 1})} onChange=${e => setRow(index, {name: e.target.value})}/>
                <span>=</span>
                <${InputGroup} className="ff-mono" value=${row.value} spellCheck=${false} placeholder=${"${secret:NAME}"} intent=${valueProblem(row) ? "danger" : "none"}
                    aria-label=${t("Value of {name}", {name: row.name.trim() || String(index + 1)})} onChange=${e => setRow(index, {value: e.target.value})}/>
                <${Action} variant="minimal" symbol="x" aria-label=${t("Remove {name}", {name: row.name.trim() || String(index + 1)})} title=${t("Remove the variable")}
                    onClick=${() => set(rows.filter((_, i) => i !== index))}/></div>
                ${problem && html`<p className="ff-reason">${problem}</p>`}<//>`;
        })}
        <div className="ff-actions ff-actions-small"><${Action} symbol="plus" onClick=${() => setRows([...rows, {name: "", value: ""}])} text=${t("Add variable")}/></div>
        <p className="ff-hint-line">${icon("info", 14)}<span>${rich("A value is text, with {var} for a variable of CodeAlta or {env} for one of this computer. Every input of the run is there too, as {input}.",
            {var: html`<code>${"${var:NAME}"}</code>`, env: html`<code>${"${env:NAME}"}</code>`,
                input: html`<code>${inputs.length > 0 ? variableOf(inputs[0].name) : "INPUT_NAME"}</code>`})}</span></p>
        ${repos.length > 0 && html`<p className="ff-hint-line">${icon("info", 14)}<span>${rich("Every further repository is there too: {variables}.",
            {variables: html`<code>${repoVariableOf(repos[0].name)}WORKTREE</code>, <code>…TARGET</code>, <code>…BASE</code>`})}</span></p>`}
    </section>`;
}
// A list of values as text, separated by commas: the text stays as it is typed until it means another list.
export function ListText({items, change, ...rest}) {
    const listOf = text => text.split(",").map(item => item.trim()).filter(Boolean);
    const [text, setText] = useState((items ?? []).join(", "));
    const kept = JSON.stringify(items ?? []);
    useEffect(() => { if (JSON.stringify(listOf(text)) !== kept) setText((items ?? []).join(", ")); }, [kept]);
    return html`<${Text} value=${text} change=${value => { setText(value); const list = listOf(value); change(list.length > 0 ? list : null); }} ...${rest}/>`;
}
const inputName = /^[A-Za-z][A-Za-z0-9_-]*$/;
// The inputs of the workflow: what a start asks for, each with its name in the run and in the environment of commands.
export function InputsEditor({inputs, change}) {
    // A value that is empty is left out of the file; the name stays, as the service names what is wrong with it.
    const set = (index, patch) => change(inputs.map((input, i) => {
        if (i !== index) return input;
        const next = {...input, ...patch};
        for (const key of Object.keys(next)) if (key !== "name" && (next[key] == null || next[key] === "" || next[key] === false)) delete next[key];
        return next;
    }));
    const free = () => { let n = inputs.length + 1; while (inputs.some(input => input.name === "input" + n)) n++; return "input" + n; };
    return html`<section className="ff-sec"><h3 className="ff-sec-title">${t("Inputs")}<span className="ff-grow"></span>
            <span className="ff-chip"><b>${inputs.length}</b> ${t("asked at the start")}</span></h3>
        ${inputs.length === 0 && html`<p className="ff-hint ff-sec-text">${t("A start asks for nothing besides the task.")}</p>`}
        ${inputs.map((input, index) => {
            const name = input.name ?? "";
            const wrong = !inputName.test(name) ? t("Letters, digits, - and _, starting with a letter.")
                : inputs.filter(other => other.name === name).length > 1 ? t("The name is used more than once.") : null;
            return html`<div key=${index} className="ff-input-card">
                <${Field} label=${t("Name")}><${Text} className="ff-mono" value=${name} spellCheck=${false} intent=${wrong ? "danger" : "none"} change=${value => set(index, {name: value.trim()})}/><//>
                ${wrong && html`<p className="ff-reason">${wrong}</p>`}
                <${Field} label=${t("Label (optional)")}><${Text} value=${input.label} change=${label => set(index, {label})}/><//>
                <div className="ff-switch"><${Switch} checked=${input.required === true} label=${t("Required")} onChange=${e => set(index, {required: e.target.checked})}/>
                    <small>${t("A start without a value is refused, unless the input has a default.")}</small></div>
                <${Field} label=${t("Choices (optional, separated by commas)")}><${ListText} items=${input.choices} spellCheck=${false} change=${choices => set(index, {choices})}/><//>
                <${Field} label=${t("Pattern (optional)")}><${Text} className="ff-mono" value=${input.pattern} spellCheck=${false} placeholder="[0-9]+" change=${pattern => set(index, {pattern})}/>
                    <span className="ff-hint">${t("A regular expression the whole value matches.")}</span><//>
                <${Field} label=${t("Default (optional)")}><${Text} value=${input.default} change=${value => set(index, {default: value})}/><//>
                <${Field} label=${t("Description (optional)")}><${Text} value=${input.description} change=${description => set(index, {description})}/><//>
                ${!wrong && html`<p className="ff-hint-line">${icon("info", 14)}<span>${rich("In git, gh and comments {placeholder}; in commands {variable}.",
                    {placeholder: html`<code>${"{" + INPUT + "." + name + "}"}</code>`, variable: html`<code>${"$" + variableOf(name)}</code>`})}</span></p>`}
                <div className="ff-actions ff-actions-small"><${Action} symbol="trash-2" variant="minimal" intent="danger" onClick=${() => change(inputs.filter((_, i) => i !== index))} text=${t("Remove input")}/></div>
            </div>`;
        })}
        <div className="ff-actions"><${Action} symbol="plus" onClick=${() => change([...inputs, {name: free()}])} text=${t("Add input")}/></div>
    </section>`;
}
// The further repositories of the workflow: each a name, what the start dialog says of it, and its target branch. Where
// each lies on the computer is asked when a run starts.
export function ReposEditor({repos, change}) {
    const set = (index, patch) => change(repos.map((repo, i) => {
        if (i !== index) return repo;
        const next = {...repo, ...patch};
        for (const key of Object.keys(next)) if (key !== "name" && (next[key] == null || next[key] === "")) delete next[key];
        return next;
    }));
    const free = () => { let n = repos.length + 1; while (repos.some(repo => repo.name === "repo" + n)) n++; return "repo" + n; };
    return html`<section className="ff-sec"><h3 className="ff-sec-title">${t("Repositories")}<span className="ff-grow"></span>
            <span className="ff-chip"><b>${repos.length}</b> ${t("besides the one of the run")}</span></h3>
        ${repos.length === 0 && html`<p className="ff-hint ff-sec-text">${t("A run works in the repository of its project only.")}</p>`}
        ${repos.map((repo, index) => {
            const name = repo.name ?? "";
            const wrong = !inputName.test(name) ? t("Letters, digits, - and _, starting with a letter.")
                : repos.filter(other => other.name === name).length > 1 ? t("The name is used more than once.") : null;
            return html`<div key=${index} className="ff-input-card">
                <${Field} label=${t("Name")}><${Text} className="ff-mono" value=${name} spellCheck=${false} intent=${wrong ? "danger" : "none"} change=${value => set(index, {name: value.trim()})}/><//>
                ${wrong && html`<p className="ff-reason">${wrong}</p>`}
                <${Field} label=${t("Label (optional)")}><${Text} value=${repo.label} change=${label => set(index, {label})}/><//>
                <${Field} label=${t("Description (optional)")}><${Text} value=${repo.description} change=${description => set(index, {description})}/><//>
                <${Field} label=${t("Target branch (optional)")}><${Text} className="ff-mono" value=${repo.branch} spellCheck=${false} placeholder=${t("default branch")}
                    change=${branch => set(index, {branch: branch.trim()})}/>
                    <span className="ff-hint">${t("The branch of origin its worktree starts from; empty: the default branch origin names when the run starts.")}</span><//>
                ${!wrong && html`<p className="ff-hint-line">${icon("info", 14)}<span>${rich("The start asks where it lies. Blocks name it with {repo}; in git, gh and merge {placeholder}; in commands {variable}.",
                    {repo: html`<code>"repo": "${name}"</code>`, placeholder: html`<code>${"{repos." + name + ".worktree}"}</code>`, variable: html`<code>${"$" + repoVariableOf(name) + "WORKTREE"}</code>`})}</span></p>`}
                <div className="ff-actions ff-actions-small"><${Action} symbol="trash-2" variant="minimal" intent="danger" onClick=${() => change(repos.filter((_, i) => i !== index))} text=${t("Remove repository")}/></div>
            </div>`;
        })}
        <div className="ff-actions"><${Action} symbol="plus" onClick=${() => change([...repos, {name: free()}])} text=${t("Add repository")}/></div>
    </section>`;
}
// A field of fixed text and what follows it: git or gh and their arguments, factory: and a marker.
export const Prefixed = ({prefix, value, change, label}) => html`<div className="ff-prefixed"><span className="ff-prefix ff-mono">${prefix}</span>
    <${InputGroup} className="ff-mono" value=${value ?? ""} spellCheck=${false} aria-label=${label} onChange=${e => change(e.target.value)}/></div>`;
// The checks of a Quality gates block: a name and a command line each, in the order they run, which dragging changes.
export function ChecksList({checks, change, takeFromAgents}) {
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
            <span className="ff-drag-h" draggable="true" role="button" tabIndex="0" data-handle=${index} title=${t("Drag to change the order")}
                aria-label=${t("Move {name}: arrow up or down", {name: check.name})}
                onKeyDown=${e => {
                    // The order also by keyboard: the check moves, and the focus goes with it.
                    const to = e.key === "ArrowUp" ? index - 1 : e.key === "ArrowDown" ? index + 1 : null;
                    if (to == null || to < 0 || to >= checks.length) return;
                    e.preventDefault();
                    move(index, to);
                    const list = e.currentTarget.closest(".ff-sec");
                    requestAnimationFrame(() => list?.querySelector(`[data-handle="${to}"]`)?.focus());
                }}
                onDragStart=${e => { setDragged(index); e.dataTransfer.effectAllowed = "move"; }}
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
export const RunsChecks = ({definition, change, brief}) => html`<div className="ff-switch"><${Switch} checked=${definition.runsChecks === true}
        label=${t("The workflow runs the checks")} onChange=${e => change({runsChecks: e.target.checked})}/>
    ${!brief && html`<small>${t("Every agent is told not to build, lint or run the test suites itself, only the tests it writes or changes. The Quality gates blocks name the commands.")}</small>`}</div>`;
// What the Factory tells an agent, read only: written from the workflow, not by a person.
export const Told = ({title, children, note}) => html`<div className="ff-told"><div className="ff-told-head">${icon("factory", 14)}<span>${title}</span>
    <span className="ff-grow"></span>${note && html`<span className="ff-chip">${note}</span>`}</div>${children}</div>`;
function Appearance({block, change}) {
    const appearance = block.appearance ?? {};
    const choices = (key, label, options) => html`<${Field} group label=${label}>
        <div className="ff-swatches" role="group" aria-label=${label}>
            ${["", ...options].map(value => html`<button type="button" key=${value}
                className=${value && key === "color" ? "ff-" + value : ""}
                title=${!value ? t("Automatic") : key === "color" ? t(colors[value]) : value}
                aria-pressed=${(appearance[key] ?? "") === value}
                onClick=${() => change(presentation(block, {[key]: value || null}))}>
                ${!value ? t("Automatic") : key === "color" ? html`<i/>` : icon(value, 16)}</button>`)}
        </div><//>`;
    return html`<details className="ff-more ff-appearance"><summary>${t("Appearance")}</summary>
        <${Field} label=${t("Block title")}><${Text} value=${block.label} placeholder=${block.id}
            change=${label => change({label: label || null})}/><//>
        <${Field} label=${t("Description")}><${TextArea} fill rows=${2} value=${block.description ?? ""}
            onChange=${e => change({description: e.target.value || null})}/><//>
        ${choices("color", t("Color"), Object.keys(colors))}
        ${choices("icon", t("Icon"), cardIcons)}
        <p className="ff-hint">${t("Drag a corner or edge of the selected block to resize it.")}</p>
        <div className="ff-actions">
            <${Action} disabled=${!appearance.width && !appearance.height} onClick=${() => change(presentation(block, {width: null, height: null}))}>${t("Automatic size")}<//>
            <${Action} disabled=${!block.label && !block.description && !block.appearance}
                onClick=${() => change({label: null, description: null, appearance: null})}>${t("Reset appearance")}<//>
        </div></details>`;
}

// The results a person sees in full at a decision, one name in a line. What is typed stays as it is while the block
// keeps the names in it.
function Shows({block, change}) {
    const names = text => text.split(/[\n,]/).map(name => name.trim()).filter(Boolean);
    const saved = block.shows ?? [];
    const [draft, setDraft] = useState(saved.join("\n"));
    const text = names(draft).join("\n") === saved.join("\n") ? draft : saved.join("\n");
    return html`<${Field} label=${t("Results shown in full (optional)")}>
            <${TextArea} fill rows=${2} className="ff-mono" value=${text} placeholder=${"review.findings"}
                onChange=${e => { setDraft(e.target.value); const next = names(e.target.value); change({shows: next.length > 0 ? next : null}); }}/><//>
        <p className="ff-hint">${t("One in a line: a block, or a field of its result. The results the block reads then fold into one line each.")}</p>`;
}
// What follows from each port, beside its button.
const PortDescriptions = ({block, change}) => (block.ports ?? []).length > 0 && html`<${Field} group label=${t("What each port does (optional)")}>
    ${block.ports.map(port => html`<${Text} key=${port} value=${block.portDescriptions?.[port]} aria-label=${port} placeholder=${port}
        change=${value => { const {[port]: _, ...rest} = block.portDescriptions ?? {}; const next = value ? {...rest, [port]: value} : rest;
            change({portDescriptions: Object.keys(next).length > 0 ? next : null}); }}/>`)}<//>`;

// The summary and the deciding agent share a model and what they read. Changing mode leaves those
// settings, the manual summary switch and the agent's instructions intact.
function DecisionSettings({definition, block, models, catalog, change}) {
    const mode = block.decisionMode ?? "manual";
    const port = skipPortOf(block);
    const agent = mode === "agent";
    const model = block.model ? "model:" + block.model : block.tier ? "tier:" + block.tier : block.modelProfile ? "profile:" + block.modelProfile : null;
    const profile = block.modelProfile ?? (!block.model && !block.tier ? definition.defaultModelProfile : null);
    const levels = catalog.find(entry => entry.model === block.model)?.efforts;
    return html`<${Field} label=${t("Decision mode")}><${Select} value=${mode} aria-label=${t("Decision mode")}
            change=${value => change({decisionMode: value === "manual" ? null : value, skipPort: null})}
            options=${[{value: "manual", label: t("Manual")}, {value: "agent", label: t("Agent")}, {value: "skip", label: t("Skip")}]}/><//>
        ${mode === "skip" ? html`<${Field} label=${t("Skip to port")}><${Select} value=${port} aria-label=${t("Skip to port")} required aria-invalid=${!port}
                change=${skipPort => change({skipPort})} options=${[{value: "", label: t("Choose a port…"), disabled: true},
                    ...(block.ports ?? []).map(value => ({value, label: value}))]}/><//>
            ${!port && html`<p className="ff-problem" role="alert">${t("Choose a port to skip the decision. There is no default.")}</p>`}
            <p className="ff-hint">${t("The run takes this port without asking anyone. Removing the port switches back to Manual.")}</p>`
        : html`<${Field} label=${agent ? t("What to decide") : t("What the person decides")}>
                <${TextArea} fill className="ff-prose" value=${block.prompt ?? ""} placeholder=${t("Shown with the decision, as Markdown: what to check, and what each port means")}
                    onChange=${e => change({prompt: e.target.value || null})}/><//>
            ${agent ? html`<p className="ff-hint">${t("The agent checks the result against the task and the incoming outputs. If the evidence is unclear, you decide this round.")}</p>
                <${Field} label=${t("Acceptance instructions (optional)")}>
                    <${TextArea} fill className="ff-prose" value=${block.decisionInstructions ?? ""} placeholder=${t("What should the agent verify?")}
                        onChange=${e => change({decisionInstructions: e.target.value || null})}/><//>`
            : html`<${Shows} key=${block.id} block=${block} change=${change}/>
                <div className="ff-switch"><${Switch} checked=${block.summarize === true} label=${t("An agent sums up what the decision is about")}
                onChange=${e => change({summarize: e.target.checked || null})}/>
                <small>${t("From the task, the source and the results so far. The outputs of the blocks that lead here stay at hand.")}</small></div>`}
            <${PortDescriptions} block=${block} change=${change}/>
            ${(agent || block.summarize === true) && html`<${Choice} label=${agent ? t("Model") : t("Model of the summary")} value=${model}
                none=${t("As the workflow ({value})", {value: definition.defaultModelProfile ?? t("The model of CodeAlta")})}
                options=${[...tiers.map(tier => ({value: "tier:" + tier, label: t("Tier {tier}", {tier})})),
                    ...modelChoices(models).map(o => ({value: "profile:" + o.value, label: t("Model profile") + " · " + o.label})),
                    ...catalog.map(entry => ({value: "model:" + entry.model, label: modelLabel(entry)}))]}
                change=${value => change({tier: value?.startsWith("tier:") ? value.slice(5) : null, modelProfile: value?.startsWith("profile:") ? value.slice(8) : null,
                    model: value?.startsWith("model:") ? value.slice(6) : null, reasoning: null})}/>
                ${catalog.length === 0 && !block.tier && !block.modelProfile && html`<${Field} label=${t("One model")}><${Text} value=${block.model}
                    placeholder="provider:model" change=${value => change({model: value.trim() || null})}/><//>`}
                ${!profile && html`<${Choice} label=${t("Reasoning effort")} value=${block.reasoning} none=${t("As the model has it")}
                    options=${(levels?.length ? levels : efforts).map(value => ({value, label: value}))} change=${reasoning => change({reasoning})}/>`}
                <${Reads} definition=${definition} id=${block.id} block=${block} change=${change}/>`}`}`;
}

export function Inspector({definition, id, edit, select, openScript, canOpen, models, catalog, profiles, workflows, current, openFlow, openPreset, problems, latest, gatesOfAgents}) {
    const block = definition.blocks.find(b => b.id === id);
    const [whole, setWhole] = useState(false);
    useEffect(() => { setWhole(false); }, [id]);
    const rename = next => { if (validId(next) && !definition.blocks.some(b => b.id === next)) { edit(d => renameBlock(d, id, next)); select(next); } };
    const change = patch => edit(d => updateBlock(d, id, patch));
    const preset = block.use ? block.preset : undefined;
    const fixed = ["command", "flow", "git", "github", "merge", "labels", "comment", "checks"].includes(block.type);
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
        ...inputHolders(definition, latest), ...repoHolders(definition, latest, true), ["report", t("the report of the steps so far")], ...runHolders(latest, ["url"])];
    const eyebrow = block.type !== "agent" ? t(names[block.type]) : block.use ? t("Agent · from a preset") : t("Agent · task of its own");
    const modelOf = p => p && (p.modelProfile ?? p.model ?? p.tier);
    const note = block.type === "command" ? rich("Fixed ports: {pass} on exit code 0, else {fail}. An unconnected {fail} stops the run with the reason.", {pass: html`<code>pass</code>`, fail: html`<code>fail</code>`})
        : block.type === "git" || block.type === "github" ? rich("Fixed ports: {pass} on exit code 0, else {fail}. An unconnected {fail} stops the run with the reason. Later blocks read what it printed: {stdout}.",
            {pass: html`<code>pass</code>`, fail: html`<code>fail</code>`, stdout: html`<code>{${id}.stdout}</code>`})
        : block.type === "merge" ? rich("Fixed ports: {merged}; {failed} with the checks that failed and their links, for the block that fixes them; {refused} with the reason GitHub gave, such as a branch that moved past the approved commit. Unconnected, the last two stop the run with the reason.",
            {merged: html`<code>merged</code>`, failed: html`<code>checks-failed</code>`, refused: html`<code>refused</code>`})
        : block.type === "checks" ? rich("Fixed ports: {pass} when every check passes, else {fail}. The block that {fail} leads to gets the output of the check that failed.",
            {pass: html`<code>pass</code>`, fail: html`<code>fail</code>`})
        : block.type === "labels" || block.type === "comment" ? rich("One port: {next}. When GitHub cannot be reached, the step fails with the reason and can be retried.", {next: html`<code>next</code>`})
        : block.type === "flow" ? t("The exits of the subflow are its ports.")
        : block.use ? t("The ports come from the preset. A port added or removed here applies to this block only.")
        : block.type === "agent" ? t("Name each port in the task: the agent only knows when to choose it from there.")
        : block.type === "wait" && block.decisionMode !== "skip" ? t("Say above what each port means.")
        : block.type === "script" ? t("The script names the port in its result.") : null;
    return html`<aside className="ff-panel">
        <${InspectorHead} type=${block.type} eyebrow=${eyebrow} title=${id} rename=${rename}>
            ${preset ? (block.prompt?.trim() ? rich("Runs the {preset} preset, with instructions of this workflow added below.", {preset: html`<b>${preset.displayName ?? block.use}</b>`})
                : rich("Runs the {preset} preset.", {preset: html`<b>${preset.displayName ?? block.use}</b>`})) : t(block.type === "end" ? endBlockDoes : does[block.type])}<//>
        <${Appearance} key=${id} block=${block} change=${change}/>
        <${ProblemCallouts} problems=${problems} type=${block.type} removable=${!fixed && block.type !== "exit" && block.type !== "end"} removePort=${port => change({ports: portsOf(id, definition).filter(p => p !== port)})}/>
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
            <${PlaceholderChips} items=${[...runHolders(latest, block.type === "git" ? ["base", "target", "number", "repo"] : ["number", "repo", "url", "base", "target"]), ...inputHolders(definition, latest),
                ...repoHolders(definition, latest)]} insert=${appendToArgs}/>
            ${block.type === "github" && html`<p className="ff-hint-line">${icon("info", 14)}<span>${t("Values are quoted for the shell. A placeholder the run has no value for (a run without a pull request) fails the step with the reason.")}</span></p>`}
            ${block.type === "git" && html`<div className="ff-info">${icon("info", 14)}<span>${rich("Commands that change the repository ({commit}, {push}) work with arguments of your own; the palette offers only ones that read. Publishing stays with the {publish} preset and its checks.",
                {commit: html`<code>commit</code>`, push: html`<code>push</code>`, publish: html`<b>Publish</b>`})}</span></div>`}`}
        ${block.type === "merge" && html`<${Field} label=${t("Pull request")}><${Text} className="ff-mono" value=${block.pullRequest} spellCheck=${false}
                placeholder="{publish.pullRequest}" change=${pullRequest => change({pullRequest: pullRequest.trim() || null})}/>
                <span className="ff-hint">${rich("Its number or address: {publish} from an agent that opened it, {number} in a run from a pull request.",
                    {publish: html`<code>{publish.pullRequest}</code>`, number: html`<code>{number}</code>`})}</span><//>
            <${Field} label=${t("Approved commit (optional)")}><${Text} className="ff-mono" value=${block.head} spellCheck=${false}
                placeholder="{publish.head}" change=${head => change({head: head.trim() || null})}/>
                <span className="ff-hint">${t("Only this commit is merged: GitHub refuses when the branch has moved past it. Empty: whatever the branch holds.")}</span><//>
            <${Field} group label=${t("How it merges")}><${Segmented} fill label=${t("How it merges")} value=${block.method ?? "merge"} change=${method => change({method: method === "merge" ? null : method})}
                options=${[{value: "merge", label: t("Merge commit")}, {value: "squash", label: t("Squash")}, {value: "rebase", label: t("Rebase")}]}/><//>
            <div className="ff-switch"><${Switch} checked=${block.deleteBranch !== false} label=${t("Delete the branch on GitHub")} onChange=${e => change({deleteBranch: e.target.checked ? null : false})}/>
                <small>${t("After the merge. The local branch goes with the worktree of the run when it is cleaned up.")}</small></div>`}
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
        ${block.type === "end" && html`<${Field} group label=${t("Outcome")}><${Segmented} fill label=${t("Outcome")} value=${block.outcome ?? "success"} change=${outcome => change({outcome})}
                options=${Object.keys(outcomes).map(value => ({value, label: t(outcomes[value])}))}/><//>
            <p className="ff-hint">${t("Success: the run did what it is for. Stopped: it ended on purpose before that, as when there is nothing to do. Failed: it did not get there; you are told as of a run that stopped.")}</p>`}
        ${block.type === "command" && html`<${Field} label=${t("Command")}>
            <${TextArea} fill className="ff-mono" value=${block.command ?? ""} onChange=${e => change({command: e.target.value})} spellCheck=${false}/><//>`}
        ${canHaveRepo(block.type) && ((definition.repos ?? []).length > 0 || block.repo) && html`<${Field} label=${t("Repository")}>
            <${Select} value=${block.repo ?? ""} change=${value => change({repo: value || null})}
                options=${[{value: "", label: t("The repository of the run")}, ...(definition.repos ?? []).map(repo => ({value: repo.name, label: repo.label ? repo.label + " (" + repo.name + ")" : repo.name})),
                    ...(block.repo && !(definition.repos ?? []).some(repo => repo.name === block.repo) ? [{value: block.repo, label: block.repo}] : [])]}/>
            <span className="ff-hint">${t("Where it works: in the worktree of that repository, made at the commit the run pinned for it, or in the one of the run.")}</span><//>`}
        ${["agent", "command", "checks", "script", "git", "github", "merge", "flow"].includes(block.type) && html`<${Field} label=${t("Lock (optional)")}>
            <${Text} className="ff-mono ff-narrow-wide" value=${block.lock} placeholder="tests" spellCheck=${false} change=${value => change({lock: value.trim() || null})}/>
            <span className="ff-hint">${t("Blocks of this project with the same lock run one after the other, also in different runs, such as tests on a fixed port. A block waits for it with a note.")}</span><//>`}
        ${["agent", "command", "checks", "git", "github", "merge", "flow"].includes(block.type) && html`<${Field} label=${t("Time limit (optional)")}>
            <${Text} className="ff-mono ff-narrow-wide" value=${block.timeout} placeholder=${block.type === "merge" ? "01:00:00" : "600"} spellCheck=${false} change=${value => change({timeout: value.trim() ? value.trim() : null})}/>
            <span className="ff-hint">${t(block.type === "agent" ? "Seconds, or hh:mm:ss. When a turn of the agent takes longer, the block fails; the time a person takes to answer does not count."
                : block.type === "merge" ? "Seconds, or hh:mm:ss: how long it waits for the checks, an hour when empty. Past it the checks count as failed."
                : block.type === "flow" ? "The total time after acquiring the lock, including time waiting for people."
                : "Seconds, or hh:mm:ss. Past it the command is ended and the block fails; a check of a Quality gates block gets it each.")}</span><//>`}
        ${block.type === "script" && html`<${Field} label=${t("Script file")}>
            <${Text} value=${block.file} change=${value => change({file: value})} spellCheck=${false}/><//>
            <div className="ff-actions"><${Action} symbol="file-code" disabled=${!canOpen} onClick=${() => openScript(block.file)} text=${t("Open script")}/></div>
            ${!canOpen && html`<p className="ff-hint" style=${{marginTop: 4}}>${t("Save the workflow first: the service creates the file.")}</p>`}`}
        ${block.type === "wait" && html`<${DecisionSettings} definition=${definition} block=${block} models=${models} catalog=${catalog} change=${change}/>`}
        ${block.type === "flow" && html`<${Field} label=${t("Workflow")}>
            <${Select} value=${block.flow} change=${value => change({flow: value || null, ports: workflows.find(w => w.name === value)?.exits ?? []})}
                options=${[{value: "", label: t("Choose a workflow")}, ...workflows.filter(w => w.name !== current).map(w => ({value: w.name, disabled: !(w.exits?.length),
                    label: (w.displayName ? w.displayName + " (" + w.name + ")" : w.name) + (w.exits?.length ? "" : " · " + t("no exit"))}))]}/><//>
            <div className="ff-actions"><${Action} symbol="workflow" disabled=${!block.flow} onClick=${() => openFlow(block.flow)} text=${t("Open subflow")}/></div>
            <${ContractFields} key=${id} label=${t("Arguments passed to the subflow")} values=${block.arguments} change=${value => change({arguments: value})}/>`}
        ${block.type === "exit" && html`<${ContractFields} key=${id} label=${t("Public return values")} values=${block.returns} change=${value => change({returns: value})}/>`}
        ${["command", "checks", "git", "github", "script"].includes(block.type) && html`<${EnvList} key=${id} env=${block.env} inputs=${definition.inputs ?? []} repos=${definition.repos ?? []} change=${env => change({env})}/>`}
        ${block.type !== "exit" && block.type !== "end" && html`<${Connections} definition=${definition} id=${id} edit=${edit} fixed=${fixed} note=${note}/>`}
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
            <${Reads} definition=${definition} id=${id} block=${block} preset=${preset} change=${change}/>
            <${More} rows=${[
                {label: t("Reports for the completion report"), hint: t("Asks for root cause, changed files, checks… and adds them to the report of the run."),
                    checked: (block.report ?? preset?.report) === true, change: on => change({report: preset ? on : on || null})},
                {label: t("May start sub-sessions"), hint: t("Lets the agent hand parts of its task to sessions of its own."),
                    checked: block.subSessions === true, change: on => change({subSessions: on || null})}]}/>`}
        <div className="ff-actions" style=${{marginTop: 18}}><${Action} symbol="trash-2" variant="minimal" intent="danger" onClick=${() => { edit(d => removeBlock(d, id)); select(null); }} text=${t("Delete block")}/></div>
    </aside>`;
}
