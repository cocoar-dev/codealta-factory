// The dialogs over the canvas: start a run, cancel one, clean up runs.
import {language, t} from "./i18n.js";
import {useEffect, useRef, useState} from "react";
import {Callout, InputGroup, TextArea} from "@blueprintjs/core";
import {html} from "codealta";
import {at, displayOf, headline, inputError, inputsOf, lastRepos, repoError, reposOf} from "./runs.js";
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
                    <${TextArea} fill data-autofocus className="ff-prose" value=${task} placeholder=${source === "text" ? t("What should this run do?") : ""} onChange=${e => setTask(e.target.value)}/><//>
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
                    <${InputGroup} data-autofocus value=${note} onChange=${e => setNote(e.target.value)} onKeyDown=${e => { if (e.key === "Enter" && !busy) cancel(); }}/><//>
                ${failure && html`<${Callout} compact intent="danger" style=${{marginTop: 10}} role="alert">${failure}<//>`}
            </div>
            <footer className="ff-dialog-foot">
                <${Action} variant="minimal" onClick=${close} text=${t("Keep the run")}/>
                <${Action} intent="danger" symbol="square" iconSize=${12} disabled=${busy} onClick=${cancel} text=${t("Cancel the run")}/></footer>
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
                    <${InputGroup} type="number" min="0" className="ff-narrow" data-autofocus value=${days} onChange=${e => setDays(e.target.value)}/><//>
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
