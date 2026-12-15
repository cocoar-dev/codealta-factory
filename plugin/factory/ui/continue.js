// Continuing a run, as a preview in its view: the band over the board, the panel beside it with what continuing would
// do, and the state of the preview, which the canvas holds and the board draws (previewRun). Nothing of it is saved.
import {language, said, t} from "./i18n.js";
import {Fragment, useEffect, useRef, useState} from "react";
import {Callout, Spinner, Tag, TextArea} from "@blueprintjs/core";
import {html} from "codealta";
import {changedFiles, checkpointStates, continueAsked, continueRequest, displayOf, effectsAgreed, entryChoices, exitsOf, freshChoice, gatesAgreed, givenTo, mapRows, mappedTo, previewAsked,
    previewCurrent, previewIdle, previewRead} from "./runs.js";
import {Action, Field, Select, icon} from "./controls.js";
import {nameOf} from "./stats.js";

// A list of paths that is short enough to read: the rest opens on request.
function Paths({paths, most = 12}) {
    const [all, setAll] = useState(false);
    return html`<div className="ff-mono ff-paths">${(all ? paths : paths.slice(0, most)).map(path => html`<div key=${path}>${path}</div>`)}
        ${paths.length > most && html`<button type="button" className="ff-link" aria-expanded=${all} onClick=${() => setAll(!all)}>
            ${all ? t("Show fewer") : t("and {count} more", {count: paths.length - most})}</button>`}</div>`;
}

const inputFrom = {given: "given now", run: "from this run", default: "default of the workflow"};
const gapName = {large: "too large", confidential: "may hold a secret", nested: "a repository of its own", submodule: "submodule with changes", lfs: "Git LFS: only the pointer"};
const marks = {fine: ["circle-check", "Fine"], note: ["info", "Note"], warning: ["triangle-alert", "Warning"], blocking: ["circle-x", "Blocking"]};
const opens = mark => mark === "warning" || mark === "blocking";

// One thing continuing does: its mark, its name and one line, with its details to open. A warning and what blocks are
// open to begin with, and a row that comes to have one opens; nothing closes a row but the person, so that a control in
// it keeps the focus. The summary of a <details> is a button to the keyboard, and a screen reader says whether it is open.
// after: what stays in view however the details are, such as a box to tick. The marker says whether the row is open as
// its details say it, however it was opened.
function Happens({mark, name, line, children, after}) {
    const details = useRef(null);
    const [initial] = useState(opens(mark));
    const [open, setOpen] = useState(initial);
    useEffect(() => { if (opens(mark) && details.current) details.current.open = true; }, [mark]);
    const [symbol, label] = marks[mark];
    return html`<div className=${"ff-happens ff-happens-" + mark}>
        <details ref=${details} open=${initial} onToggle=${e => setOpen(e.currentTarget.open)}><summary><span className="ff-happens-mark" role="img" aria-label=${t(label)}>${icon(symbol, 15)}</span>
            <b>${name}</b><span className="ff-happens-line">${line}</span><span className=${"ff-happens-chevron" + (open ? " ff-open" : "")} aria-hidden="true">▸</span></summary>
            <div className="ff-happens-details">${children}</div></details>${after}</div>`;
}
// A workflow of the list by its name, said as shared or of the project when another of the list is called the same.
function labelOf(name, workflows) {
    const short = flow => flow.replace(/^shared\//, "");
    const label = displayOf(name, workflows);
    const twin = workflows.some(w => w.name !== name && (short(w.name) === short(name) || displayOf(w.name, workflows) === label));
    return twin ? label + " (" + (name.startsWith("shared/") ? t("shared") : t("of the project")) + ")" : label;
}
const Listed = ({title, items}) => items.length > 0 && html`<div className="ff-fact"><span>${title}</span><div className="ff-mono">${items.map(item => html`<div key=${item}>${item}</div>`)}</div></div>`;

// The name a person knows a block of the workflow by: its label, else its id.
const blockName = (id, blocks) => blocks?.find(b => b.id === id)?.label?.trim() || id;
const count = (n, one, more) => n === 1 ? one : more;
// A block left by one of its ports, as a person reads it: its name, then the port.
const exitName = (exit, blocks) => blockName(exit.from, blocks) + " → " + exit.port;
// What a connection crossed counts, as the preview says it.
const countLine = line => !line.back ? t("leads on, counts nothing") : line.count == null ? t("a way back")
    : line.limit > 0 ? t("counts: {count} of {limit}", {count: line.count, limit: line.limit}) : t("counts: {count}, no limit", {count: line.count});

// Where continuing goes on, in one line, as the preview says it.
// faults: what keeps it from going on there, as the row of where it goes on says it.
function whereLine(read, name, where, blocks, faults) {
    const label = id => blockName(id, blocks);
    const carried = read?.carried ?? [];
    return !name ? t("Choose the workflow first")
        : !read ? (where.fresh ? t("At the start: every check and review anew") : where.entries.length > 0 ? where.entries.map(label).join(", ") : t("Where the run stood"))
        : faults.length > 0 ? t("It cannot go on there")
        : read.fresh ? t("At the start: every check and review anew, nothing carried over")
        : t("At {blocks}", {blocks: [...read.entries.map(label), ...exitsOf(read.crossed).map(exit => exitName(exit, blocks))].join(", ")}) + " · "
            + (carried.length === 0 ? t("nothing carried over") : count(carried.length, t("1 result carried over"), t("{count} results carried over", {count: carried.length})));
}
// A block of the workflow as a choice names its label and its id.
const choiceOf = (id, blocks) => {
    const label = blocks?.find(b => b.id === id)?.label?.trim();
    return label ? label + " · " + id : id;
};

// Where continuing goes on, what it brings and what it passes, a row for each, as the service says it. The row of where
// it goes on is there before any preview, with the choices that ask for another one: the blocks to go on at, none for
// where the run stood, and from the start, carrying nothing. What the run goes on with is what the preview says, never a
// rule of the canvas. where: what the preview is asked with, {fresh, entries, map}; blocks: the blocks of the workflow
// as the latest preview read it, null before one; they are the choices, so that a person chooses in the state of the
// workflow the preview shows. faults: what keeps it from going on there, as the service says it. current: the preview of
// exactly what is asked, null while it is read or could not be read: "From the start" shows what is asked but where it
// says otherwise (freshChoice).
// A choice keeps the focus while the next preview is read: the field that adds a block stays, and takes the focus when
// a block is taken away or the blocks where the run stood are named.
function WhereItGoesOn({read, current, name, where, setWhere, blocks, faults}) {
    const adder = useRef(null);
    const entries = where.entries;
    // A run that had finished stood nowhere: the service begins it at the start unless a block is named.
    const {checked: fresh, locked: nowhere} = freshChoice(where, current);
    const label = id => blockName(id, blocks);
    const stood = read && !read.fresh && entries.length === 0 ? read.entries : [];
    const choices = entryChoices(blocks, entries);
    const focusAdder = () => adder.current?.querySelector("select")?.focus();
    // An entry named with a port is the exit the preview crossed, or at least a port of a block of the workflow.
    const exit = id => exitsOf(read?.crossed).find(e => e.from + "." + e.port === id);
    const named = id => exit(id) ? exitName(exit(id), blocks) : label(id) === id ? id : label(id) + " · " + id;
    const gone = id => blocks && !blocks.some(b => b.id === id || id.startsWith(b.id + "."));
    const crossed = read?.crossed ?? [];
    const set = next => { setWhere({...where, fresh: false, entries: next}); };
    return html`<${Happens} mark=${faults.length > 0 ? "blocking" : read || !name ? "fine" : "note"} name=${t("Where it goes on")} line=${whereLine(read, name, where, blocks, faults)}>
        ${faults.map((fault, index) => html`<p key=${index} className="ff-reason">${said(fault)}</p>`)}
        <div className="ff-field" role="group" aria-label=${t("Go on at")}><span aria-hidden="true">${t("Go on at")}</span>
            ${entries.length === 0 ? html`<p className="ff-entries-none">${t("Where the run stood")}${stood.length > 0 ? ": " + stood.map(label).join(", ") : ""}
                    ${stood.length > 0 && html` <button type="button" className="ff-link" onClick=${() => { set([...stood]); focusAdder(); }}>${t("Name these, to change them")}</button>`}</p>`
                : html`<ul className="ff-entries">${entries.map(id => html`<li key=${id}><span className="ff-entry-name">${named(id)}${gone(id)
                        && html` <span className="ff-hint">· ${t("no longer in the workflow")}</span>`}</span>
                    <${Action} variant="minimal" symbol="x" iconSize=${12} disabled=${!name} title=${t("Take {block} away", {block: named(id)})} aria-label=${t("Take {block} away", {block: named(id)})}
                        onClick=${() => { set(entries.filter(entry => entry !== id)); focusAdder(); }}/></li>`)}</ul>`}
            <div ref=${adder}><${Select} value="" disabled=${where.fresh || !name || !blocks} aria-label=${t("Add a block to go on at")} change=${id => { if (id) set([...entries, id]); }}
                options=${[{value: "", label: entries.length === 0 ? t("Go on at another block…") : t("Add a block…")}, ...choices.map(b => ({value: b.id, label: choiceOf(b.id, blocks)}))]}/></div>
            ${entries.length > 0 && html`<p className="ff-hint">${t("The blocks named replace where the run stood: name each block a token is to go on at, several where branches go on side by side.")}</p>`}
        </div>
        ${crossed.length > 0 && html`<div className="ff-fact"><span>${t("Connections crossed")}</span><div>${crossed.map(line => html`<div key=${line.from + "." + line.port + ">" + line.to}>
                <span className="ff-mono">${label(line.from)} → ${line.port} → ${label(line.to)}</span> <span className="ff-hint">· ${countLine(line)}</span></div>`)}
            <p className="ff-hint">${t("Behind a block named with a port, the token goes on every connection of that port. One that sends work back counts for its limit, across continued runs; before a block, at the end of a connection, nothing counts.")}</p></div></div>`}
        <label className="ff-check"><input type="checkbox" checked=${fresh} disabled=${!name || nowhere}
            onChange=${e => setWhere({fresh: e.target.checked, entries: [], map: []})}/>${t("From the start, carry nothing")}</label>
        ${nowhere && html`<p className="ff-hint">${t("The run had finished and stood nowhere: it begins at the start. Choose a block to go on at, to carry its results.")}</p>`}
        ${read && !fresh ? html`<p className="ff-hint">${t("The new run begins at the start and walks its token to these blocks, and no block works on the way. There it goes on as any run: the results it carries are its own, and when the work goes back, the blocks before run again.")}</p>
            <${Listed} title=${t("On the way")} items=${read.passed.map(p => label(p.block) + " → " + p.port + (p.rerouted ? " · " + t("another port than its result") : ""))}/>`
            : read && html`<p className="ff-hint">${t("A new run starts at the beginning of the workflow, in the worktree of this run, with every check and review anew. Nothing is approved by that.")}</p>
                <p className="ff-hint">${t("Its agents work in new sessions. What this run found reaches them only as history, and each block only what it reads of it.")}</p>`}
    <//>`;
}

// What the run that continues carries and passes on its way, when it goes on where it stood or at a block named.
function WhatItCarries({read, blocks}) {
    if (!read || read.fresh) return null;
    const label = id => blockName(id, blocks);
    const changed = read.carried.filter(c => c.changed);
    const unconfirmed = read.carried.filter(c => c.unconfirmed);
    const mapped = read.carried.filter(c => c.was);
    const rerouted = read.passed.filter(p => p.rerouted);
    const readers = read.skipped.filter(s => s.readBy.length > 0);
    return html`<${Fragment}>
        ${read.carried.length > 0 && html`<${Happens} mark=${changed.length + unconfirmed.length > 0 ? "warning" : "fine"} name=${t("Results it brings")}
            line=${[count(read.carried.length, t("1 result of this run"), t("{count} results of this run", {count: read.carried.length})),
                mapped.length === 0 ? null : count(mapped.length, t("1 from a block whose id changed"), t("{count} from blocks whose id changed", {count: mapped.length})),
                changed.length === 0 ? null : count(changed.length, t("1 of a block changed since"), t("{count} of blocks changed since", {count: changed.length})),
                unconfirmed.length === 0 ? null : count(unconfirmed.length, t("1 not confirmed since"), t("{count} not confirmed since", {count: unconfirmed.length}))].filter(Boolean).join("; ")}>
            <p className="ff-hint">${t("The new run takes these results as its own: placeholders, reads, the summary at a wait block, the report and the check of a merge find them.")}</p>
            ${read.carried.map(c => html`<div key=${c.block} className="ff-carried-result"><span className="ff-mono">${label(c.block)}</span>
                <span className="ff-hint"> · ${t("round {round}", {round: c.round + 1})}${c.port ? " → " + c.port : ""}${c.was ? " · " + t("was {block}", {block: c.was}) : ""}${c.from !== read.run ? " · " + t("from run {id}", {id: c.from.slice(0, 6)}) : ""}</span>
                ${c.changed && html`<div className="ff-hint">${t("The block was changed since, or is given other values: the result is what it did then.")}</div>`}
                ${c.unconfirmed && html`<div className="ff-hint">${t("A later round of the block did not end as done, so nothing confirmed this result again; a merge does not take it as a passed check.")}</div>`}</div>`)}
        <//>`}
        ${rerouted.length > 0 && html`<${Happens} mark="warning" name=${t("Another way")}
            line=${t("{blocks}: the way goes on by another port than the result took", {blocks: rerouted.map(p => label(p.block)).join(", ")})}>
            <p className="ff-hint">${t("To reach where the run goes on, the token leaves these blocks by another port than their result took. The result stays as it was.")}</p>
            <${Listed} title=${t("On the way")} items=${rerouted.map(p => label(p.block) + " → " + p.port)}/>
        <//>`}
        ${read.skipped.length > 0 && html`<${Happens} mark=${readers.length > 0 ? "warning" : "note"} name=${t("Passed without a result")}
            line=${read.skipped.map(s => label(s.block)).join(", ") + " · " + (readers.length === 0 ? t("no block names them")
                : t("read by {blocks}", {blocks: [...new Set(readers.flatMap(s => s.readBy))].map(label).join(", ")}))}>
            <p className="ff-hint">${t("The token passes these blocks, and they do not run: the blocks that name them find nothing of them, and an agent without reads, which reads every result there is, finds none of these. Go on at a block before them to run them.")}</p>
            ${read.skipped.map(s => html`<div key=${s.block}><span className="ff-mono">${label(s.block)}</span> <span className="ff-hint">· ${s.readBy.length === 0
                ? t("no block names it") : t("read by {blocks}", {blocks: s.readBy.map(label).join(", ")})}</span></div>`)}
        <//>`}
        ${read.beside.length > 0 && html`<${Happens} mark="note" name=${t("Beside the way")} line=${t("Start too: {blocks}", {blocks: read.beside.map(label).join(", ")})}>
            <p className="ff-hint">${t("The way to where the run goes on cannot pass these blocks: they have no result, or one whose port no longer leads on. Each gets a token of its own and runs.")}</p>
        <//>`}<//>`;
}

// The results the run that continues leaves, and for one whose block got another id, the block it is now, to choose.
// rows: as mapRows makes them of the preview shown, the latest that was read, which stays while the next is read, so
// that a choice keeps the focus; faults: those of the mapping in the preview read, as the service says them.
// A result is given to a block only as the preview carries it (givenTo): a mapping asked is no mapping done. Where the
// run goes on is what the preview says of its entries: blocks named win over where a block stood.
function ResultsItLeaves({rows, shown, where, setWhere, blocks, faults}) {
    if (rows.length === 0) return null;
    const label = id => blockName(id, blocks);
    const given = id => givenTo(shown, id);
    // A result left is one the preview leaves; a row whose mapping is chosen but not carried is neither left nor given.
    const left = rows.filter(r => (shown?.left ?? []).some(l => l.block === r.block) && !given(r.block));
    const done = rows.filter(r => given(r.block));
    // A block the run stood at that is gone keeps it from going on where it stood, until it is given to the block it is
    // now or other blocks are named.
    const stuck = where.entries.length === 0 && left.some(r => r.stood != null && r.targets?.length > 0 && !r.to);
    const stoodLine = r => [t("The run stood here, in round {round}.", {round: r.stood + 1}),
        where.entries.length > 0 ? t("It goes on at the blocks named.")
            : given(r.block) ? t("It goes on at {block}.", {block: label(given(r.block))})
            : r.to ? null : t("Given to the block it is now, it also moves where the run goes on.")].filter(Boolean).join(" ");
    // What a row says of its result: given, chosen and not carried by the preview, or why it is left.
    const what = r => given(r.block) ? t("given to {block}", {block: label(given(r.block))})
        : r.to ? t("{block} chosen; the preview does not carry it", {block: label(r.to)}) : said(r.why);
    return html`<${Happens} mark=${faults.length > 0 ? "blocking" : stuck ? "warning" : "note"} name=${t("Results it leaves")}
        line=${[left.length === 0 ? null : count(left.length, t("1 result is not carried over"), t("{count} results are not carried over", {count: left.length})),
            done.length === 0 ? null : count(done.length, t("1 given to the block it is now"), t("{count} given to the blocks they are now", {count: done.length}))].filter(Boolean).join("; ")}>
        ${faults.map((fault, index) => html`<p key=${index} className="ff-reason">${said(fault)}</p>`)}
        ${left.length > 0 && html`<p className="ff-hint">${t("The agents of the new run are told of them as history of this run.")}</p>`}
        ${left.some(r => r.targets) && html`<p className="ff-hint">${t("The Factory knows a block by its id, not by its label: a block whose id changed is another block, and its result stays behind. Choose the block it is now, and the new run carries its result as one of that block.")}</p>`}
        ${rows.map(r => html`<div key=${r.block} className="ff-left-result">
            <div><span className="ff-mono">${r.block}</span><span className="ff-hint">${r.round != null ? " · " + t("round {round}", {round: r.round + 1}) : ""} · ${what(r)}</span></div>
            ${r.targets && (r.targets.length > 0 ? html`<${Field} label=${t("The block it is now")}><${Select} value=${r.to} disabled=${where.fresh}
                    aria-label=${t("The block {block} is now", {block: r.block})}
                    change=${to => setWhere({...where, map: mappedTo(where.map, r.block, to)})}
                    options=${[{value: "", label: t("None: leave it")}, ...r.targets.map(id => ({value: id, label: choiceOf(id, blocks)}))]}/><//>`
                : html`<p className="ff-hint">${t("No block can take it: every other block has rounds of its own in this run, is an end block, or takes another result.")}</p>`)}
            ${r.stood != null && html`<p className="ff-hint">${stoodLine(r)}</p>`}
        </div>`)}
    <//>`;
}

// What continuing a run would do, as the service says it, a row for each: where it goes on and what it brings, the
// workflow and how it changed, the work that is kept, its inputs, what lies between the project and the worktree, and
// what acts outward. The rows of where it goes on and of the workflow are there before any preview, with their choices;
// the others come with the first preview and stay while the next is read, so that a choice in them keeps its focus.
// read: the preview shown, the latest that was read, null before one; current: the preview of exactly what is asked, null
// while it is read; failed: why the latest could not be read, null when it was. canAllow: the word for what acts outward
// can be given now, for the preview of what is asked; allowedGates, setAllowedGates: the same for the gates the token
// skips. rows: the
// results left, as mapRows makes them; entryFaults, mapFaults: what keeps it from going on there, and from mapping as
// asked; faults: what keeps the workflow from continuing the run, the others.
function WhatHappens({read, current, failed, own, name, setName, where, setWhere, rows, entryFaults, mapFaults, faults, workflows, allowed, canAllow, setAllowed, allowedGates,
    setAllowedGates}) {
    const blocks = read?.blocks ?? null;
    const repos = read?.checkpoint ?? [];
    const files = repos.reduce((sum, repo) => sum + repo.files, 0);
    const gaps = repos.reduce((sum, repo) => sum + repo.gaps.length, 0);
    const changes = read?.changes;
    const counted = changes ? [
        [changes.added.length, t("1 block new"), t("{count} blocks new", {count: changes.added.length})],
        [changes.changed.length, t("1 block changed"), t("{count} blocks changed", {count: changes.changed.length})],
        [changes.removed.length, t("1 block removed"), t("{count} blocks removed", {count: changes.removed.length})],
        [changes.connectionsAdded.length + changes.connectionsRemoved.length, t("1 connection changed"), t("{count} connections changed", {count: changes.connectionsAdded.length + changes.connectionsRemoved.length})],
        [changes.settings.length, t("1 setting changed"), t("{count} settings changed", {count: changes.settings.length})]
    ].filter(([count]) => count > 0).map(([count, one, more]) => count === 1 ? one : more) : [];
    const cannot = read && (!changes || faults.length > 0);
    const flowMark = !name || failed != null || cannot ? "blocking" : read ? "fine" : "note";
    const flowLine = !name ? t("{workflow} no longer exists: choose the workflow to continue with", {workflow: own})
        : [labelOf(name, workflows), failed != null ? t("The preview could not be read.") : cannot ? t("This workflow cannot continue the run")
            : read ? (counted.length === 0 ? t("Unchanged since this run started") : counted.join(", ")) : null].filter(Boolean).join(" · ");
    const drift = read?.drift;
    const compared = drift?.base != null;
    const moved = drift ? new Set([...drift.project, ...drift.uncommitted]).size : 0;
    const both = drift?.overlap.length ?? 0;
    const names = effects => effects.map(effect => effect.block).join(", ");
    const recognised = read && read.done.length + read.possible.length > 0;
    const unclear = read && read.unclear.length + read.unclearRan.length > 0;
    return html`<div className="ff-happens-list">
        <${WhereItGoesOn} read=${read} current=${current} name=${name} where=${where} setWhere=${setWhere} blocks=${blocks} faults=${entryFaults}/>
        <${WhatItCarries} read=${read} blocks=${blocks}/>
        ${read && read.skippedGates.length > 0 && html`<${Happens} mark="warning" name=${t("Gates it skips")}
            line=${t("{blocks}: passed without a result of their own that took the port", {blocks: read.skippedGates.map(id => blockName(id, blocks)).join(", ")})}
            after=${html`<label className="ff-check"><input type="checkbox" checked=${allowedGates} disabled=${!canAllow} onChange=${e => setAllowedGates(e.target.checked)}/>
                ${t("A merge of the new run does not check these gates. Continue all the same.")}</label>`}>
            <p className="ff-hint">${t("The token passes these Quality gates without a result of their own that took the port it takes. A merge would not see that they did not pass, so it leaves them out unless the new run runs them itself. The report of the run names them.")}</p>
        <//>`}
        <${ResultsItLeaves} rows=${rows} shown=${read} where=${where} setWhere=${setWhere} blocks=${blocks} faults=${mapFaults}/>
        <${Happens} mark=${flowMark} name=${t("Workflow")} line=${flowLine}>
            <${Field} label=${t("Workflow")}><${Select} value=${name} change=${setName} aria-required=${true}
                options=${[...(name ? [] : [{value: "", label: t("Choose…")}]), ...workflows.map(w => ({value: w.name, label: labelOf(w.name, workflows)}))]}/><//>
            ${read && html`<div className="ff-fact"><span>${t("Workflow from")}</span><div className="ff-mono">${read.workflowFolder}
                <div className="ff-hint">${t("As it is on the disk now, committed or not.")}</div></div></div>`}
            ${changes && html`<${Listed} title=${t("New blocks")} items=${changes.added}/>
                <${Listed} title=${t("Changed blocks")} items=${changes.changed.map(change => change.block + " · " + change.what.join(", "))}/>
                <${Listed} title=${t("Removed blocks")} items=${changes.removed}/>
                <${Listed} title=${t("Connections added")} items=${changes.connectionsAdded}/>
                <${Listed} title=${t("Connections removed")} items=${changes.connectionsRemoved}/>
                <${Listed} title=${t("Settings of the workflow")} items=${changes.settings}/>`}
        <//>
        ${read && html`<${Happens} mark=${repos.length === 0 ? "blocking" : gaps > 0 ? "warning" : "fine"} name=${t("Your work stays")}
            line=${repos.length === 0 ? t("The files cannot be kept as a checkpoint")
                : [files === 1 ? t("1 changed or new file, kept as a checkpoint first") : t("{count} changed or new files, kept as a checkpoint first", {count: files}),
                    gaps === 0 ? null : gaps === 1 ? t("incomplete in 1 place") : t("incomplete in {count} places", {count: gaps})].filter(Boolean).join("; ")}>
            <div className="ff-fact"><span>${t("Worktree")}</span><div className="ff-mono">${read.worktree ?? "—"}${read.branch && html` <span className="ff-hint">· ${read.branch}${read.base ? " · " + read.base.slice(0, 10) : ""}</span>`}
                <div className="ff-hint">${t("The new run works here, and so do its commands. Nothing is moved or copied.")}</div></div></div>
            ${repos.map(repo => html`<div key=${repo.name} className="ff-fact"><span>${repo.name ? t("Checkpoint of {name}", {name: repo.name}) : t("Checkpoint")}</span><div>
                <${Tag} minimal round intent=${repo.gaps.length > 0 ? "warning" : "success"}>${t(checkpointStates[repo.gaps.length > 0 ? "incomplete" : "complete"])}<//>
                ${" "}${changedFiles(repo.files)}
                ${(repo.changed ?? []).length > 0 && html`<${Paths} paths=${repo.changed}/>`}
                ${repo.gaps.length > 0 && html`<div className="ff-continue-gaps"><b>${t("Not kept:")}</b>${repo.gaps.map(gap => html`<div key=${gap.kind + gap.path} className="ff-mono">${gap.path} <span className="ff-hint">· ${t(gapName[gap.kind] ?? gap.kind)}</span></div>`)}</div>`}
                ${repo.ignoredCount > 0 && html`<div className="ff-hint">${t("Ignored by git and never in a checkpoint, but still in the worktree: {paths}", {paths: repo.ignored.join(", ") + (repo.ignoredCount > repo.ignored.length ? " …" : "")})}</div>`}
            </div></div>`)}
        <//>`}
        ${read && (read.inputs.length > 0 || read.droppedInputs.length > 0) && html`<${Happens} mark=${read.droppedInputs.length > 0 ? "warning" : "fine"} name=${t("Inputs")}
            line=${read.droppedInputs.length > 0 ? t("Left out: {names}", {names: read.droppedInputs.join(", ")})
                : read.inputs.map(input => input.name + " = " + (input.value === "" ? "∅" : input.value)).join(" · ")}>
            ${read.inputs.map(input => html`<div key=${input.name}><span className="ff-mono">${input.name} = ${input.value === "" ? "∅" : input.value}</span>
                <span className="ff-hint"> · ${t(inputFrom[input.from] ?? input.from)}</span></div>`)}
            ${read.droppedInputs.length > 0 && html`<div className="ff-hint">${t("Inputs the workflow no longer has are left out: {names}", {names: read.droppedInputs.join(", ")})}</div>`}
        <//>`}
        ${read?.worktree && html`<${Happens} mark=${compared && moved === 0 ? "fine" : "warning"} name=${t("Project and worktree")}
            line=${!compared ? t("They cannot be compared") : moved === 0 ? t("The project has not changed since the commit both come from")
                : [moved === 1 ? t("The project changed 1 path since the commit both come from") : t("The project changed {count} paths since the commit both come from", {count: moved}),
                    both === 0 ? null : moved === 1 ? t("the worktree changed it too") : both === 1 ? t("the worktree changed 1 of them too") : t("the worktree changed {count} of them too", {count: both})].filter(Boolean).join("; ")}>
            ${!compared ? html`<p className="ff-hint">${drift ? t("They have no commit in common: what the project changed since cannot be told.") : t("Git could not read one of them. What lies between them is not shown.")}</p>`
                : moved === 0 ? html`<p className="ff-hint">${t("The project has no commit since then, and nothing changed that is not committed.")}</p>`
                : html`<p><b>${t("The project has moved on, and the worktree has its own copies")}</b></p>
                    <p className="ff-hint">${t("Agents and commands read what is in the worktree. The Factory copies nothing there: bring over what the new run needs yourself first, then refresh this preview.")}</p>
                    ${drift.project.length > 0 && html`<div><b>${t("Committed in the project since the commit both come from")}</b><${Paths} paths=${drift.project}/></div>`}
                    ${drift.uncommitted.length > 0 && html`<div><b>${t("Changed in the project, not committed")}</b><${Paths} paths=${drift.uncommitted}/></div>`}
                    ${drift.overlap.length > 0 && html`<div><b>${t("Changed on both sides")}</b><${Paths} paths=${drift.overlap}/></div>`}`}
        <//>`}
        ${read && html`<${Happens} mark=${read.needsEffects ? "warning" : recognised || unclear || !changes ? "note" : "fine"} name=${t("Outside the repository")}
            line=${read.needsEffects ? t("The run acted outward already, and the workflow can do so again") : read.done.length > 0 ? t("Done already: {blocks}", {blocks: names(read.done)})
                : read.possible.length > 0 ? t("Can act outward: {blocks}", {blocks: names(read.possible)})
                : !changes ? t("Nothing recognised; the workflow cannot be loaded, so it was not looked at")
                : unclear ? t("Nothing recognised; agents, commands, checks and scripts can act outward too") : t("Nothing recognised that acts outward")}
            after=${read.needsEffects && html`<label className="ff-check"><input type="checkbox" checked=${allowed} disabled=${!canAllow} onChange=${e => setAllowed(e.target.checked)}/>
                ${t("The run acted outward already, and this workflow can do so again. Continue all the same.")}</label>`}>
            ${read.done.length > 0 && html`<div><b>${t("The run did already")}</b>${read.done.map(effect => html`<div key=${effect.block} className="ff-mono">${effect.block} <span className="ff-hint">· ${effect.type}${effect.summary ? " · " + effect.summary : ""}</span></div>`)}</div>`}
            ${read.possible.length > 0 && html`<div><b>${t("Blocks of the workflow that act outward")}</b>${read.possible.map(effect => html`<div key=${effect.block} className="ff-mono">${effect.block} <span className="ff-hint">· ${effect.type}</span></div>`)}</div>`}
            <p className="ff-hint">${t("Only blocks made for it are recognised: pushes, pull requests, merges, comments and labels. Agents, commands, checks and scripts can act outward too, and may have done so in this run. Nothing named here is no all-clear.")}</p>
            <p className="ff-hint">${t("Of the run, only blocks that finished are named: one that failed on its way, such as a push, may have acted outward all the same.")}</p>
            ${read.unclearRan.length > 0 && html`<div className="ff-hint">${t("Began in this run, finished or not: {blocks}", {blocks: read.unclearRan.join(", ")})}</div>`}
            ${read.unclear.length > 0 && html`<div className="ff-hint">${t("In the workflow: {blocks}", {blocks: read.unclear.join(", ")})}</div>`}
        <//>`}
    </div>`;
}

// The preview of continuing a run, as the canvas holds it while it is open: the workflow, where it goes on, the task
// and the word for what acts outward, and the preview the service read for them. When the preview opens, nothing is
// chosen but where the run stood, or the block it was opened at; when the workflow of the run is gone, none is chosen
// for the person. Every change of what is asked asks for a new preview, and so does Refresh, as after files were
// brought over: the preview shown stays while it is read. An answer to a request asked before another is dropped, a
// failure as any; a failure of the latest is the preview's own, said in its panel with its reason. The word for what
// acts outward belongs to the preview it was given at (effectsAgreed). Continuing sends what the preview shown was asked
// with; while it is sent (sending), nothing of the preview changes.
// open: {key, entries} while the preview is open, a new key for each opening; null while it is not. run: the run.
// read: asks the service for a preview, without the busy state and the alert of the canvas: resolves to the preview, or
// rejects with what went wrong. invoke: what continuing goes through.
export function useContinuePreview(open, run, workflows, read, invoke) {
    // The workflow of the run by its exact address: another of the same name, shared or of the project, is not it.
    const own = run ? nameOf(run.workflow) : "";
    const begin = () => ({key: open?.key, name: workflows.some(w => w.name === own) ? own : "", where: {fresh: false, entries: open?.entries ?? [], map: []}, task: "",
        agreedFor: null, gatesFor: null, sending: false});
    const [form, setForm] = useState(begin);
    const [held, setHeld] = useState(previewIdle);
    const [refreshed, setRefreshed] = useState(0);
    const asked = useRef(0);
    // Each opening begins anew: nothing of a preview before stays.
    if (open && form.key !== open.key) {
        setForm(begin());
        setHeld(previewIdle);
    }
    const set = patch => setForm(current => current.sending ? current : {...current, ...patch});
    const {name, where, task, agreedFor, gatesFor, sending} = form;
    // The blocks named and the results mapped are those of one workflow: another begins where the run stood again, and
    // nothing of the preview of the one before is shown.
    const setName = next => { if (sending) return; set({name: next, where: {...where, entries: [], map: []}}); setHeld(previewIdle); };
    const asking = open && run && name ? {name, ...continueAsked(where)} : null;
    const key = JSON.stringify(asking);
    useEffect(() => {
        if (!asking) return;
        const number = ++asked.current;
        setHeld(current => previewAsked(current, number, asking));
        read({runId: run.id, ...asking}).then(result => setHeld(current => previewRead(current, number, result)),
            error => setHeld(current => previewRead(current, number, null, said(error?.message ?? ""))));
    }, [open?.key, run?.id, key, refreshed]);
    const shown = held.shown;
    const current = previewCurrent(held, asking);
    const rows = where.fresh ? [] : mapRows(shown, where.map);
    // A fault of the request stands in the row it is about: one of the mapping where the results left are listed, else
    // with where the run goes on; a fault of the workflow or the run above. Faults come as {de, en}, a new object with
    // each preview: one is among others by what it says.
    const among = (fault, list) => list.some(other => said(other, "en") === said(fault, "en"));
    const mapFaults = rows.length > 0 ? shown?.mapFaults ?? [] : [];
    const entryFaults = (shown?.entryFaults ?? []).filter(fault => !among(fault, mapFaults));
    const faults = (shown?.faults ?? []).filter(fault => !among(fault, shown.entryFaults ?? []));
    // Afresh the new run needs a task of its own; where results are carried, it keeps the task of this run.
    const fresh = freshChoice(where, current).checked;
    const agreed = effectsAgreed(current, agreedFor);
    const gatesOk = gatesAgreed(current, gatesFor);
    // Why it cannot be continued yet, said beside the button.
    const why = sending ? t("Continuing…") : !name ? t("Choose the workflow first") : held.reading ? t("The preview is being updated…")
        : held.failed != null ? t("The preview could not be read.") : !current ? t("The preview is being updated…") : current.refused ? said(current.refused)
        : current.faults.length > 0 ? t("This workflow cannot continue the run") : current.fresh && !task.trim() ? t("Say what the new run is to do.")
        : !agreed ? t("Confirm first that it may act outward again.") : !gatesOk ? t("Confirm first that the token may skip the gates.") : null;
    return {own, name, setName, where, setWhere: next => set({where: next}), task, setTask: next => set({task: next}), sending,
        // The box shows the word as given for the preview shown; it is given for the preview of what is asked, and only then.
        allowed: !!shown && shown.confirmation === agreedFor, canAllow: !!current && !sending,
        setAllowed: next => { if (current) set({agreedFor: next ? current.confirmation : null}); },
        allowedGates: !!shown && shown.confirmation === gatesFor, setAllowedGates: next => { if (current) set({gatesFor: next ? current.confirmation : null}); },
        held, shown, current, rows, faults, entryFaults, mapFaults, fresh, why,
        refresh: () => { if (!held.reading && !sending) setRefreshed(count => count + 1); },
        // Resolves to the new run, or null when continuing failed; the canvas says why, as of any action.
        go: async () => {
            if (why != null) return null;
            const sent = form.key;
            setForm(state => ({...state, sending: true}));
            try { return await invoke("runs.continue", continueRequest(run, current, task, agreed && current.needsEffects, language(), gatesOk && current.skippedGates.length > 0)); }
            finally { setForm(state => state.key === sent ? {...state, sending: false} : state); }
        }};
}

// What a screen reader is told of the preview: that it is read, shown or updated, where it goes on, and what keeps it.
function previewSaid(preview) {
    const {held, shown, name, where, entryFaults, mapFaults, faults} = preview;
    if (!name) return "";
    if (held.reading) return shown ? t("The preview is being updated…") : t("Looking at the worktree…");
    if (held.failed != null) return [t("The preview could not be read."), held.failed].filter(Boolean).join(" ");
    if (!shown) return "";
    return [held.reads === 1 ? t("The preview is shown.") : t("The preview is updated."), whereLine(shown, name, where, shown.blocks, entryFaults),
        shown.refused ? said(shown.refused) : null, faults.length > 0 ? t("This workflow cannot continue the run") + ": " + faults.map(fault => said(fault)).join(" ") : null,
        mapFaults.length > 0 ? t("A result cannot be given to the block chosen.") : null, shown.fresh ? t("The new run needs a task of its own.") : null].filter(Boolean).join(" ");
}

// The band over the board while a run is previewed: nothing runs yet. Continue is today's continue of the preview shown,
// with its confirmation (go: the canvas sends it, and opens what it answers); Cancel and Escape end the preview, but not
// while continuing is sent, which cannot be taken back. The focus comes here when the preview opens. What keeps it from
// continuing is said beside the button, which a keyboard does not reach while it is disabled. A polite live region says
// that the preview is shown, each time it was read again, and that the run is being continued.
export function PreviewBand({run, preview, busy, close, go}) {
    const head = useRef(null);
    useEffect(() => { head.current?.focus(); }, []);
    const ends = run.status === "running" || run.status === "blocked";
    const sending = preview.sending;
    return html`<section className="ff-preview-band" aria-label=${t("Preview of continuing")} aria-busy=${sending}>
        <span className="ff-preview-mark" aria-hidden="true">${icon("eye", 15)}</span>
        <h2 ref=${head} tabIndex="-1">${t("Preview – nothing runs yet")}</h2>
        <span className="ff-hint ff-preview-says">${t("A new run goes on in the worktree of this run.")} ${ends ? t("This run ends as continued and keeps its history.") : t("This run stays as it ended and hands its worktree over.")}</span>
        ${(sending || preview.held.reading) && html`<span className="ff-hint ff-inline"><${Spinner} size=${12}/>${sending ? t("Continuing…") : preview.shown ? t("Updating…") : t("Looking at the worktree…")}</span>`}
        <span className="ff-grow"></span>
        ${preview.why && !preview.held.reading && !sending && html`<span className="ff-reason ff-preview-why">${preview.why}</span>`}
        <span className="ff-preview-actions">
            <${Action} variant="minimal" symbol="refresh-cw" disabled=${!preview.name || sending} onClick=${preview.refresh} text=${t("Refresh the preview")}/>
            <${Action} variant="minimal" disabled=${sending} onClick=${close} text=${t("Cancel")}/>
            <${Action} intent="primary" symbol="play" iconSize=${12} disabled=${busy || preview.why != null} onClick=${go} text=${t("Continue")}/></span>
        <span className="ff-sr-only" aria-live="polite"><span key=${preview.held.number + "/" + preview.held.reading + "/" + sending}>${sending ? t("Continuing…") : previewSaid(preview)}</span></span>
    </section>`;
}

// The panel beside the board while a run is previewed, in the place of its steps: what the new run is to do, then what
// continuing would do, a row for each, one line first and the details on demand. What keeps the workflow or the run from
// continuing stands above, as an alert.
// While continuing is sent, nothing in it can be changed (inert).
export function ContinuePanel({preview, workflows}) {
    const {shown, held, faults} = preview;
    const panel = useRef(null);
    useEffect(() => { panel.current?.toggleAttribute("inert", preview.sending); }, [preview.sending]);
    return html`<aside ref=${panel} className="ff-panel ff-run-panel ff-continue-panel" aria-label=${t("What continuing does")} aria-busy=${held.reading}>
        <h3>${t("What continuing does")}</h3>
        ${held.failed != null && html`<${Callout} compact intent="danger" role="alert" title=${t("The preview could not be read.")}>${held.failed || t("Refresh the preview to read it again.")}<//>`}
        ${shown?.refused && html`<${Callout} compact intent="danger" role="alert">${said(shown.refused)}<//>`}
        ${faults.length > 0 && html`<${Callout} compact intent="danger" role="alert" title=${t("This workflow cannot continue the run")}>${faults.map((fault, index) => html`<div key=${index}>${said(fault)}</div>`)}<//>`}
        <${Field} label=${preview.fresh ? t("What should the new run do?") : t("What should the new run do? (optional)")}>
            <${TextArea} fill className="ff-prose" rows=${3} value=${preview.task} onChange=${e => preview.setTask(e.target.value)} aria-required=${preview.fresh}
                placeholder=${preview.fresh ? t("The next step, or what to improve, in your words") : t("Empty: the new run keeps the task of this run")}/><//>
        <${WhatHappens} read=${shown} current=${preview.current} failed=${held.failed} own=${preview.own} name=${preview.name} setName=${preview.setName} where=${preview.where} setWhere=${preview.setWhere}
            rows=${preview.rows} entryFaults=${preview.entryFaults} mapFaults=${preview.mapFaults} faults=${faults} workflows=${workflows} allowed=${preview.allowed} canAllow=${preview.canAllow} setAllowed=${preview.setAllowed}
            allowedGates=${preview.allowedGates} setAllowedGates=${preview.setAllowedGates}/>
    </aside>`;
}
