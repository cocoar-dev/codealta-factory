// The dialogs over the canvas: start a run, cancel one, clean up runs.
import {language, said, t} from "./i18n.js";
import {useEffect, useRef, useState} from "react";
import {Callout, InputGroup, Tag, TextArea} from "@blueprintjs/core";
import {html} from "codealta";
import {at, checkpointStates, displayOf, flowOf, headline, inputError, inputsOf, lastRepos, repoError, reposOf} from "./runs.js";
import {Action, Field, Segmented, Select, Text, useDialog} from "./controls.js";

// The form that starts a run, over the canvas: of the workflow in the editor, or of one to choose.
export function StartDialog({workflows, runs = [], name, fixed, readyOf, keyOf, invoke, busy, failure, started, close}) {
    const box = useRef(null);
    useDialog(box);
    const [flow, setFlow] = useState(name ?? workflows[0]?.name ?? "");
    const [source, setSource] = useState("text");
    const [sourceId, setSourceId] = useState("");
    const [task, setTask] = useState("");
    const [branch, setBranch] = useState("");
    const [concurrencyKey, setConcurrencyKey] = useState("");
    const [items, setItems] = useState(null);
    // The inputs the saved workflow names, each with its default to begin with.
    const inputs = workflows.find(w => w.name === flow)?.inputs ?? [];
    const defaults = () => Object.fromEntries(inputs.map(input => [input.name, input.default ?? ""]));
    const [values, setValues] = useState(defaults);
    useEffect(() => { setValues(defaults()); }, [flow, JSON.stringify(inputs)]);
    // The further repositories the workflow names: where each lies, as the latest run of the workflow had it to begin with.
    const repos = workflows.find(w => w.name === flow)?.repos ?? [];
    const [folders, setFolders] = useState(() => lastRepos(runs, flow, workflows));
    useEffect(() => { setFolders(lastRepos(runs, flow, workflows)); }, [flow, JSON.stringify(repos)]);
    const wrong = inputs.map(input => inputError(input, values[input.name])).find(Boolean) ?? repos.map(repo => repoError(repo, folders[repo.name])).find(Boolean);
    const choose = async kind => {
        setSource(kind);
        setSourceId("");
        if (kind === "workItem" && items == null) setItems(await invoke("workitems", {}, false) ?? []);
    };
    // What the workflow starts from; any source when it says nothing.
    const allowed = workflows.find(w => w.name === flow)?.sources;
    useEffect(() => { if (allowed?.length && !allowed.includes(source)) choose(allowed[0]); }, [flow]);
    const ready = readyOf(flow);
    const filled = source === "text" ? task.trim().length > 0 : sourceId.trim().length > 0;
    const known = keyOf(flow);
    // Why the run cannot start yet, said beside the button.
    const why = !ready ? t("Save the workflow without faults to start a run.") : wrong ? t(wrong.message, wrong.params)
        : !filled ? (source === "text" ? t("Enter the task.") : t("Choose the source of the task.")) : null;
    const start = async () => {
        const run = await invoke("runs.start", {name: flow, task: task.trim(), sourceKind: source, sourceId: source === "text" ? null : sourceId.trim(),
            targetBranch: branch.trim() || null, concurrencyKey: concurrencyKey.trim() || null, language: language(), inputs: inputsOf(inputs, values),
            repos: reposOf(repos, folders)});
        if (run) started(run);
    };
    // Not aria-modal: the dialog covers only this canvas, and CodeAlta holds every tab of the window while a modal dialog is open.
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section ref=${box} className="ff-dialog" role="dialog" aria-label=${t("Start a run")} onKeyDown=${e => { if (e.key === "Escape") close(); }}>
            <header className="ff-dialog-head"><h2>${t("Start a run")}</h2>
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></header>
            <div className="ff-dialog-body">
                ${fixed ? html`<p className="ff-hint">${t("Workflow")} <b>${displayOf(flow, workflows)}</b> · ${t("saved version")}</p>`
                    : html`<${Field} label=${t("Workflow")}><${Select} value=${flow} change=${setFlow}
                        options=${workflows.map(w => ({value: w.name, label: displayOf(w.name, workflows) + (w.displayName ? " (" + w.name + ")" : "")}))}/><//>`}
                <${Field} group label=${t("Task source")}><${Segmented} fill label=${t("Task source")} value=${source} change=${choose}
                    options=${[{value: "text", label: t("Free text")}, {value: "issue", label: t("GitHub issue")}, {value: "pr", label: t("Pull request")}, {value: "workItem", label: t("Work item")}]
                        .filter(o => !allowed?.length || allowed.includes(o.value))}/><//>
                ${source === "workItem" && html`<${Field} label=${t("Work item")}><${Select} value=${sourceId} change=${setSourceId}
                    options=${[{value: "", label: items == null ? t("Loading…") : items.length === 0 ? t("No open work item") : t("Choose a work item")},
                        ...(items ?? []).map(item => ({value: item.shortId, label: item.shortId + " · " + item.title}))]}/><//>`}
                ${(source === "issue" || source === "pr") && html`<${Field} label=${source === "pr" ? t("Pull request number") : t("Issue number")}>
                    <${Text} inputMode="numeric" value=${sourceId} placeholder="12" change=${setSourceId}/><//>`}
                <${Field} label=${source === "text" ? t("Task") : t("Additional instructions (optional)")}>
                    <${TextArea} fill autoFocus className="ff-prose" value=${task} placeholder=${source === "text" ? t("What should this run do?") : ""} onChange=${e => setTask(e.target.value)}/><//>
                ${inputs.map(input => {
                    const label = (input.label || input.name) + (input.required === true ? " *" : "");
                    const value = values[input.name] ?? "";
                    const set = next => setValues(current => ({...current, [input.name]: next}));
                    const bad = value.trim() !== "" && inputError(input, value) != null;
                    return html`<${Field} key=${input.name} label=${label}>
                        ${input.choices?.length > 0 ? html`<${Select} value=${value} change=${set} aria-required=${input.required === true}
                            options=${[{value: "", label: input.required === true && !input.default ? t("Choose…") : t("None")}, ...input.choices.map(choice => ({value: choice, label: choice}))]}/>`
                        : html`<${Text} value=${value} change=${set} spellCheck=${false} intent=${bad ? "danger" : "none"} aria-required=${input.required === true}
                            placeholder=${input.pattern ? t("Form {pattern}", {pattern: input.pattern}) : ""}/>`}
                        ${input.description && html`<span className="ff-hint">${input.description}</span>`}<//>`;
                })}
                ${repos.map(repo => {
                    const value = folders[repo.name] ?? "";
                    return html`<${Field} key=${"repo/" + repo.name} label=${t("Repository {label}", {label: repo.label || repo.name}) + " *"}>
                        <${Text} value=${value} change=${next => setFolders(current => ({...current, [repo.name]: next}))} spellCheck=${false} aria-required=${true}
                            placeholder=${t("Full path of its folder, or a project")}/>
                        <span className="ff-hint">${repo.description ? repo.description + " · " : ""}${repo.branch
                            ? t("Target branch {branch}", {branch: repo.branch}) : t("Target branch: the default branch of origin")}</span><//>`;
                })}
                <${Field} label=${t("Target branch (optional)")}>
                    <${Text} value=${branch} placeholder=${t("default branch")} spellCheck=${false} change=${setBranch}/><//>
                <${Field} label=${t("Concurrency key (optional)")}>
                    <${Text} value=${concurrencyKey} placeholder=${known ?? (known === null && source !== "text" ? "default" : "")} spellCheck=${false} maxLength=${128} change=${setConcurrencyKey}/><//>
                <p className="ff-hint" style=${{marginTop: 4}}>${t("Runs of one source with the same key never run at the same time; different keys run in parallel.")}</p>
                ${why && (!ready || wrong) && html`<p className="ff-reason">${why}</p>`}
                ${failure && html`<${Callout} compact intent="danger" style=${{marginTop: 10}} role="alert">${failure}<//>`}
            </div>
            <footer className="ff-dialog-foot">
                <${Action} variant="minimal" onClick=${close} text=${t("Cancel")}/>
                <${Action} intent="primary" symbol="play" disabled=${why != null || busy} title=${why ?? undefined} onClick=${start} text=${t("Start run")}/></footer>
        </section>`;
}
// Removes the finished and cancelled runs of the project that ended more than so many days ago, with their worktrees.
// A run on its way is cancelled: why, in a few words, stays with the run for whoever looks at the runs later.
export function CancelDialog({run, invoke, busy, failure, close}) {
    const box = useRef(null);
    useDialog(box);
    const [note, setNote] = useState("");
    const cancel = async () => { if (await invoke("runs.cancel", {runId: run.id, note: note.trim() || null})) close(); };
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section ref=${box} className="ff-dialog" role="dialog" aria-label=${t("Cancel this run?")} onKeyDown=${e => { if (e.key === "Escape") close(); }}>
            <header className="ff-dialog-head"><h2>${t("Cancel this run?")}</h2>
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></header>
            <div className="ff-dialog-body">
                <p><b>${headline(run)}</b> <span className="ff-mono ff-hint">${run.id}</span></p>
                <p className="ff-hint">${t("Its commands are stopped and nothing more starts. The sessions of its agents and its worktree stay.")}</p>
                <${Field} label=${t("Why? It is kept with the run (optional)")}>
                    <${InputGroup} autoFocus value=${note} onChange=${e => setNote(e.target.value)} onKeyDown=${e => { if (e.key === "Enter" && !busy) cancel(); }}/><//>
                ${failure && html`<${Callout} compact intent="danger" style=${{marginTop: 10}} role="alert">${failure}<//>`}
            </div>
            <footer className="ff-dialog-foot">
                <${Action} variant="minimal" onClick=${close} text=${t("Let it run")}/>
                <${Action} intent="danger" symbol="square" iconSize=${12} disabled=${busy} onClick=${cancel} text=${t("Cancel the run")}/></footer>
        </section>`;
}
// A list of paths that is short enough to read: the rest opens on request.
function Paths({paths, most = 12}) {
    const [all, setAll] = useState(false);
    return html`<div className="ff-mono ff-paths">${(all ? paths : paths.slice(0, most)).map(path => html`<div key=${path}>${path}</div>`)}
        ${paths.length > most && html`<button type="button" className="ff-link" aria-expanded=${all} onClick=${() => setAll(!all)}>
            ${all ? t("Show fewer") : t("and {count} more", {count: paths.length - most})}</button>`}</div>`;
}

const inputFrom = {given: "given now", run: "from this run", default: "default of the workflow"};
const gapName = {large: "too large", confidential: "may hold a secret", nested: "a repository of its own", submodule: "submodule with changes", lfs: "Git LFS: only the pointer"};

// What continuing a run would do, as the service says it: the files that would be kept, where the workflow comes from,
// what lies between the project and the worktree, and what acts outward.
function ContinuePreview({preview}) {
    const drift = preview.drift;
    return html`<div className="ff-continue-preview">
        ${preview.refused && html`<${Callout} compact intent="danger" role="alert">${said(preview.refused)}<//>`}
        ${preview.faults.length > 0 && html`<${Callout} compact intent="danger" role="alert" title=${t("The workflow cannot start")}>${preview.faults.map((fault, index) => html`<div key=${index}>${said(fault)}</div>`)}<//>`}
        <div className="ff-fact"><span>${t("Worktree")}</span><div className="ff-mono">${preview.worktree}${preview.branch && html` <span className="ff-hint">· ${preview.branch}${preview.base ? " · " + preview.base.slice(0, 10) : ""}</span>`}
            <div className="ff-hint">${t("The new run works here, and so do its commands. Nothing is moved or copied.")}</div></div></div>
        <div className="ff-fact"><span>${t("Workflow from")}</span><div className="ff-mono">${preview.workflowFolder}
            <div className="ff-hint">${t("As it is on the disk now, committed or not.")}</div></div></div>
        ${preview.checkpoint.map(repo => html`<div key=${repo.name} className="ff-fact"><span>${repo.name ? t("Checkpoint of {name}", {name: repo.name}) : t("Checkpoint")}</span><div>
            <${Tag} minimal round intent=${repo.gaps.length > 0 ? "warning" : "success"}>${t(checkpointStates[repo.gaps.length > 0 ? "incomplete" : "complete"])}<//>
            ${" "}${t("{count} files changed or new", {count: repo.files})}
            ${(repo.changed ?? []).length > 0 && html`<${Paths} paths=${repo.changed}/>`}
            ${repo.gaps.length > 0 && html`<div className="ff-continue-gaps"><b>${t("Not kept:")}</b>${repo.gaps.map(gap => html`<div key=${gap.kind + gap.path} className="ff-mono">${gap.path} <span className="ff-hint">· ${t(gapName[gap.kind] ?? gap.kind)}</span></div>`)}</div>`}
            ${repo.ignoredCount > 0 && html`<div className="ff-hint">${t("Ignored by git and never in a checkpoint, but still in the worktree: {paths}", {paths: repo.ignored.join(", ") + (repo.ignoredCount > repo.ignored.length ? " …" : "")})}</div>`}
        </div></div>`)}
        ${(preview.inputs.length > 0 || preview.droppedInputs.length > 0) && html`<div className="ff-fact"><span>${t("Inputs")}</span><div>
            ${preview.inputs.map(input => html`<div key=${input.name}><span className="ff-mono">${input.name} = ${input.value === "" ? "∅" : input.value}</span>
                <span className="ff-hint"> · ${t(inputFrom[input.from] ?? input.from)}</span></div>`)}
            ${preview.droppedInputs.length > 0 && html`<div className="ff-hint">${t("Inputs the workflow no longer has are left out: {names}", {names: preview.droppedInputs.join(", ")})}</div>`}
        </div></div>`}
        ${!preview.refused && (!drift || !drift.base) && html`<${Callout} compact intent="warning" title=${t("The project and the worktree cannot be compared")}>
            ${drift ? t("They have no commit in common: what the project changed since cannot be told.") : t("Git could not read one of them. What lies between them is not shown.")}<//>`}
        ${drift && (drift.project.length > 0 || drift.uncommitted.length > 0) && html`<${Callout} compact intent=${drift.overlap.length > 0 ? "warning" : "primary"} title=${t("The project has moved on, and the worktree has its own copies")}>
            <p className="ff-hint">${t("Agents and commands read what is in the worktree. The Factory copies nothing there: bring over what the new run needs yourself first, then refresh this preview.")}</p>
            ${drift.project.length > 0 && html`<div><b>${t("Committed in the project since the commit both come from")}</b><${Paths} paths=${drift.project}/></div>`}
            ${drift.uncommitted.length > 0 && html`<div><b>${t("Changed in the project, not committed")}</b><${Paths} paths=${drift.uncommitted}/></div>`}
            ${drift.overlap.length > 0 && html`<div><b>${t("Changed on both sides")}</b><${Paths} paths=${drift.overlap}/></div>`}<//>`}
        <${Callout} compact intent=${preview.needsEffects ? "warning" : "primary"} title=${t("Outside the repository")}>
            ${preview.done.length > 0 && html`<div><b>${t("The run did already")}</b>${preview.done.map(effect => html`<div key=${effect.block} className="ff-mono">${effect.block} <span className="ff-hint">· ${effect.type}${effect.summary ? " · " + effect.summary : ""}</span></div>`)}</div>`}
            ${preview.possible.length > 0 && html`<div><b>${t("Blocks of the workflow that act outward")}</b>${preview.possible.map(effect => html`<div key=${effect.block} className="ff-mono">${effect.block} <span className="ff-hint">· ${effect.type}</span></div>`)}</div>`}
            <p className="ff-hint">${t("Only blocks made for it are recognised: pushes, pull requests, merges, comments and labels. Agents, commands, checks and scripts can act outward too, and may have done so in this run. Nothing named here is no all-clear.")}</p>
            ${preview.unclearRan.length > 0 && html`<div className="ff-hint">${t("Began in this run, finished or not: {blocks}", {blocks: preview.unclearRan.join(", ")})}</div>`}
            ${preview.unclear.length > 0 && html`<div className="ff-hint">${t("In the workflow: {blocks}", {blocks: preview.unclear.join(", ")})}</div>`}<//>
    </div>`;
}

// Continues a run with a workflow of the project as it is now, in its worktree, as a new run: first what that would
// do, then, with what the new run is to do, the run itself.
export function ContinueDialog({run, workflows, invoke, busy, failure, started, close}) {
    const box = useRef(null);
    useDialog(box);
    const own = flowOf(run, workflows);
    const [name, setName] = useState(workflows.some(w => w.name === own) ? own : workflows[0]?.name ?? "");
    const [task, setTask] = useState("");
    const [allowed, setAllowed] = useState(false);
    const [preview, setPreview] = useState(null);
    const [asked, setAsked] = useState(0);
    // The preview is read again for another workflow and on request, as after files were brought over; what was agreed
    // to before is asked again, and what the new run is to do stays. Nothing waits for a preview that was asked for before.
    useEffect(() => {
        let current = true;
        setPreview(null);
        setAllowed(false);
        invoke("runs.continue.preview", {runId: run.id, name}, false).then(result => { if (current) setPreview(result ?? false); });
        return () => { current = false; };
    }, [run.id, name, asked]);
    const ends = run.status === "running" || run.status === "blocked";
    const ready = preview && !preview.refused && preview.faults.length === 0 && task.trim() && (!preview.needsEffects || allowed);
    const go = async () => {
        const next = await invoke("runs.continue", {runId: run.id, name, task, confirmation: preview.confirmation, allowEffects: allowed, language: language()});
        if (next) started(next);
    };
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section ref=${box} className="ff-dialog ff-dialog-wide" role="dialog" aria-label=${t("Continue with the current workflow")} onKeyDown=${e => { if (e.key === "Escape") close(); }}>
            <header className="ff-dialog-head"><h2>${t("Continue with the current workflow")}</h2>
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></header>
            <div className="ff-dialog-body">
                <p><b>${headline(run)}</b> <span className="ff-mono ff-hint">${run.id}</span></p>
                <p className="ff-hint">${t("A new run starts at the beginning of the workflow, in the worktree of this run, with every check and review anew. Nothing is approved by that.")}
                    ${" "}${ends ? t("This run ends as continued and keeps its history.") : t("This run stays as it ended and hands its worktree over.")}</p>
                <p className="ff-hint">${t("Its agents work in new sessions. What this run found reaches them only as history, and each block only what it reads of it.")}</p>
                <div className="ff-continue-pick"><${Field} label=${t("Workflow")}><${Select} value=${name} change=${setName} options=${workflows.map(w => ({value: w.name, label: displayOf(w.name, workflows)}))}/><//>
                    <${Action} variant="minimal" symbol="refresh-cw" disabled=${preview === null} onClick=${() => setAsked(asked + 1)} text=${t("Refresh the preview")}/></div>
                ${preview === null ? html`<p className="ff-hint">${t("Looking at the worktree…")}</p>`
                    : preview === false ? html`<p className="ff-hint">${t("The preview could not be read.")}</p>`
                    : html`<${ContinuePreview} preview=${preview}/>`}
                <${Field} label=${t("What should the new run do?")}>
                    <${TextArea} fill rows=${4} value=${task} onChange=${e => setTask(e.target.value)} placeholder=${t("The next step, or what to improve, in your words")}/><//>
                ${preview?.needsEffects && html`<label className="ff-check"><input type="checkbox" checked=${allowed} onChange=${e => setAllowed(e.target.checked)}/>
                    ${t("The run acted outward already, and this workflow can do so again. Continue all the same.")}</label>`}
                ${failure && html`<${Callout} compact intent="danger" style=${{marginTop: 10}} role="alert">${failure}<//>`}
            </div>
            <footer className="ff-dialog-foot">
                <${Action} variant="minimal" onClick=${close} text=${t("Not now")}/>
                <${Action} intent="primary" symbol="play" iconSize=${12} disabled=${busy || !ready} onClick=${go} text=${t("Continue as a new run")}/></footer>
        </section>`;
}
export function CleanupDialog({runs, invoke, busy, failure, done, close}) {
    const box = useRef(null);
    useDialog(box);
    const [days, setDays] = useState("30");
    // Days are a whole number of 0 or more; anything else removes nothing.
    const count = /^\d+$/.test(days.trim()) ? Number(days.trim()) : null;
    const over = count == null ? [] : runs.filter(run => (run.status === "finished" || run.status === "cancelled")
        && Date.now() - at(run.endedAt ?? run.createdAt) > count * 86400000);
    const clean = async () => { const outcome = await invoke("runs.clean", {days: count}); if (outcome) done(outcome); };
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section ref=${box} className="ff-dialog" role="dialog" aria-label=${t("Clean up runs")} onKeyDown=${e => { if (e.key === "Escape") close(); }}>
            <header className="ff-dialog-head"><h2>${t("Clean up runs")}</h2>
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></header>
            <div className="ff-dialog-body">
                <${Field} label=${t("Finished and cancelled runs that ended more than so many days ago")}>
                    <${InputGroup} type="number" min="0" className="ff-narrow" autoFocus value=${days} onChange=${e => setDays(e.target.value)}/><//>
                <p className="ff-hint">${t("Their worktrees go with them, those of their further repositories too; a run with a worktree that has changes not committed stays. Runs that are on their way stay too. 0: all finished and cancelled runs.")}</p>
                <p className="ff-hint">${t("Without this, a run goes after the days its workflow keeps runs (30 when it says nothing).")}</p>
                ${failure && html`<${Callout} compact intent="danger" style=${{marginTop: 10}} role="alert">${failure}<//>`}
            </div>
            <footer className="ff-dialog-foot">
                <${Action} variant="minimal" onClick=${close} text=${t("Cancel")}/>
                <${Action} intent="danger" symbol="trash-2" disabled=${count == null || over.length === 0 || busy} onClick=${clean}
                    text=${over.length === 1 ? t("Remove 1 run") : t("Remove {count} runs", {count: over.length})}/></footer>
        </section>`;
}
