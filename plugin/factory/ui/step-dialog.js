// One step read over the board, and what a person decides there: the same for a step of the run and for one inside an
// attempt of a subflow.
import {useEffect, useRef, useState} from "react";
import {Callout, Spinner, Tag} from "@blueprintjs/core";
import {Code, Markdown, html} from "codealta";
import {said, t} from "./i18n.js";
import {portsOf} from "./graph.js";
import {checksOf, shownSections} from "./outputs.js";
import {ChecksResult, Output} from "./step-output.js";
import {basisOf, drawn, escalationOf, manualSummary, partsOf, withInputs} from "./runs.js";
import {Action, Chip, Field, Text, rich, useDialog} from "./controls.js";
import {StateTag} from "./catalog.js";

// The dialog over the canvas in which one step is read, like the one that starts a run: its name, its state and the
// buttons of its head, and under them what there is to read. Not aria-modal: CodeAlta holds every tab of the window
// while a modal dialog is open.
export function StepFrame({block, port, marks, hint, actions, close, children}) {
    const box = useRef(null);
    useDialog(box);
    return html`<div className="ff-backdrop" onClick=${close}></div>
        <section ref=${box} className="ff-dialog ff-stepview" role="dialog" aria-label=${block.block} onKeyDown=${e => { if (e.key === "Escape") close(); }}>
        <header className="ff-stepview-head">
            <div className="ff-stepview-title"><h2>${block.block}</h2><${StateTag} status=${block.status} round>${port ? " → " + port : ""}<//>
                ${marks}
                <span className="ff-hint">${hint}</span></div>
            <div className="ff-actions">
                ${actions}
                <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${close}/></div>
        </header>
        <div className="ff-stepview-body"><div className="ff-reading">${children}</div></div>
    </section>`;
}
// Why a step stands where it does: its reason, or that an agent handed its decision to a person.
export function StepReason({run, block, compact}) {
    const escalation = escalationOf(run, block);
    const reason = said(block.reason ?? escalation?.detail);
    if (!escalation && !reason) return null;
    return html`<p className=${"ff-reason" + (compact ? " ff-step-line" : "")} title=${reason}>
        ${escalation && html`<b>${block.status === "waiting" ? t("Escalated: only a person can decide now.") : t("Escalated to a person.")}</b> `}${reason}</p>`;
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
function ResultMarkdown({run, source, picture}) {
    const [found, setFound] = useState({});
    const parts = partsOf(source);
    const addresses = [...new Set(parts.map(part => part.address).filter(Boolean))].join("\n");
    useEffect(() => {
        let current = true;
        setFound({});
        for (const name of addresses ? addresses.split("\n") : [])
            picture(name).then(data => { if (current && data) setFound(known => ({...known, [name]: data})); }, () => {});
        return () => { current = false; };
    }, [run.id, addresses]);
    return html`<div className="ff-md">${drawn(parts, found).map((part, index) => part.src
        ? html`<img key=${index} src=${part.src} alt=${part.alt}/>` : html`<${Markdown} key=${index} source=${part.text}/>`)}</div>`;
}
// One result the workflow shows for the decision, in full. What is not there is said, never left out.
function Shown({run, entry, output, picture}) {
    const {name, block, field, row} = entry;
    const {missing, sections} = output ? shownSections(output.text, field) : {missing: false, sections: null};
    return html`<div className="ff-basis ff-shown" data-shown=${name}><span className="ff-label">${field ? block + " · " + field : block}</span>
        ${row && html`<${CarriedMarks} run=${run} block=${row}/>`}
        ${row?.status !== "done" || missing ? html`<${Callout} compact intent="warning">${t("There is no current result here. Check why before you decide.")}<//>`
            : !sections ? html`<${Spinner} size=${16}/>`
            : sections.length === 0 ? html`<p className="ff-hint">${t("Empty: the block noted nothing here.")}</p>`
            : sections.map((part, index) => html`<div key=${index}>${part.title && html`<h4>${part.title}</h4>`}
                ${part.kind === "markdown" ? html`<${ResultMarkdown} run=${run} source=${part.content} picture=${picture}/>` : html`<${Code} code=${part.content} language=${part.language}/>`}</div>`)}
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
// run: the id, blocks, events and inputs of what the block belongs to, the run itself or one attempt of a subflow.
// read: the output of a round, as {text, shortened}; picture: one of the run, by its name; decide: with a port and a note.
export function Decision({run, block, definition, read, picture, decide, busy}) {
    const [note, setNote] = useState("");
    const [outputs, setOutputs] = useState({});
    const [showBasis, setShowBasis] = useState(false);
    const spec = definition?.blocks.find(b => b.id === block.block);
    const {shown, results} = basisOf(run, definition, block.block);
    const keyOf = row => row.block + "#" + row.round;
    const rows = [...new Map([...shown, ...results].filter(({row}) => row?.status === "done").map(({row}) => [keyOf(row), row])).values()];
    useEffect(() => {
        rows.forEach(async row => {
            const output = await read(row);
            if (output) setOutputs(current => ({...current, [keyOf(row)]: output}));
        });
    }, [run.id, rows.map(keyOf).join(",")]);
    const outputOf = row => row ? outputs[keyOf(row)] : null;
    const ports = definition ? portsOf(block.block, definition) : [];
    // With a brief, the outputs it was written from are folded; without one they are what the person decides on.
    const summing = manualSummary(spec, escalationOf(run, block));
    const folded = summing && !showBasis;
    const button = (port, index) => html`<${Action} key=${port} intent=${index === 0 ? "primary" : "none"} disabled=${busy} onClick=${() => decide(port, note || null)} text=${port}/>`;
    return html`<div className="ff-decision">
        ${spec?.prompt && html`<div className="ff-md ff-ask"><${Markdown} source=${withInputs(spec.prompt, run)}/></div>`}
        ${summing && block.brief ? html`<div className="ff-brief"><span className="ff-label">${t("What it is about")}</span><div className="ff-md"><${Markdown} source=${block.brief}/></div></div>`
            : summing && !block.reason && html`<p className="ff-hint ff-inline"><${Spinner} size=${12}/>${t("An agent sums up what the decision is about…")}</p>`}
        ${shown.length > 0 ? html`
            <div className="ff-basis ff-results"><span className="ff-label">${t("Results so far")}</span>
                ${results.map(({block: id, row}) => html`<${ResultRow} key=${id} run=${run} block=${id} row=${row} output=${outputOf(row)}
                    type=${definition.blocks.find(b => b.id === id)?.type}/>`)}</div>
            ${shown.map(entry => html`<${Shown} key=${entry.name} run=${run} entry=${entry} output=${outputOf(entry.row)} picture=${picture}/>`)}`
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
