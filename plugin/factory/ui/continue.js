// Continuing a run, as a preview in its view: the band over the board, the panel beside it with what continuing would
// do, and the state of the preview, which the canvas holds and the board draws (previewRun). Nothing of it is saved.
import {language, said, t} from "./i18n.js";
import {Fragment, useEffect, useRef, useState} from "react";
import {Callout, Spinner, Tag, TextArea} from "@blueprintjs/core";
import {html} from "codealta";
import {addAt, changedFiles, checkpointStates, continueAsked, continueRequest, displayOf, dropCounts, effectsAgreed, exitsOf, freshChoice, gatesAgreed, givenTo, manipulation, mapRows, mappedTo,
    placeChoices, placeOf, placesEditable, placesNamed, previewAsked, previewCurrent, previewIdle, previewRead, putAt, resetAsked, resetEach, resetsOffered, resetsShown, runStanding, takeAway} from "./runs.js";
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
// A block as a choice or a place names it, so that two of the same label read apart: its label and its id, or its id.
const blockNamed = (id, blocks) => {
    const label = blocks?.find(b => b.id === id)?.label?.trim();
    return label && label !== id ? label + " (" + id + ")" : id;
};
// A place to go on at as the list, the graph and a screen reader name it: before a block, or the block and the port it
// is left by; a name that fits no block of the workflow, as it was asked.
export const placeName = (name, blocks) => {
    const place = placeOf(name, blocks);
    return !place ? name : place.port == null ? t("before {block}", {block: blockNamed(place.block, blocks)}) : blockNamed(place.block, blocks) + " → " + place.port;
};
// The same in a sentence, as a screen reader is told where a token was put.
export const placeSaid = (name, blocks) => {
    const place = placeOf(name, blocks);
    return !place ? name : place.port == null ? t("before {block}", {block: blockNamed(place.block, blocks)})
        : t("behind {block} by {port}", {block: blockNamed(place.block, blocks), port: place.port});
};
// What the counter of a connection says: how often it sent work back, of its limit, or without one how often.
export const counterText = counter => counter.limit > 0 ? t("{count} of {limit}", {count: counter.count, limit: counter.limit}) : String(counter.count);
// The connection of a counter, as a person reads it.
export const counterLine = (counter, blocks) => blockNamed(counter.from, blocks) + " → " + counter.port + " → " + blockNamed(counter.to, blocks);
// The workflow a preview read, for the connections of its blocks; none before one, or when it cannot be read.
const definitionOf = read => { try { return read?.definition ? JSON.parse(read.definition) : null; } catch { return null; } };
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
// it goes on is there before any preview, with the choices that ask for another one: the places to go on at, before or
// behind a block, none for where the run stood, the counters to count anew, and from the start, carrying nothing. What the run goes on with is what the preview says, never a
// rule of the canvas. where: what the preview is asked with, {fresh, entries, map, reset}; blocks: the blocks of the workflow
// as the latest preview read it, null before one; they are the choices, so that a person chooses in the state of the
// workflow the preview shows. faults: what keeps it from going on there, as the service says it. current: the preview of
// exactly what is asked, null while it is read or could not be read: "From the start" shows what is asked but where it
// says otherwise (freshChoice).
// A choice keeps the focus while the next preview is read: a row keeps its place when its token is moved (by its place in
// the list, not by where the token is), and the field that adds a token stays, and takes the focus when a token is taken
// away. act: what moves, takes away and adds tokens and asks counters to count anew, as the graph does.
// The places of the list are those named, or where the run stood until one is changed (placesNamed).
function WhereItGoesOn({read, current, name, where, setWhere, act, blocks, faults}) {
    const adder = useRef(null);
    const entries = where.entries;
    // A run that had finished stood nowhere: the service begins it at the start unless a block is named.
    const {checked: fresh, locked: nowhere} = freshChoice(where, current);
    const label = id => blockName(id, blocks);
    // The places of the list: those named, or where the run stood, which the first change names, as on the graph; while
    // where the run stood is read, none, and nothing can be changed (act.editable, the rule of the graph too).
    const places = act.places ?? [];
    const choices = placeChoices(blocks, definitionOf(read)).filter(choice => !places.includes(choice.name));
    const focusAdder = () => adder.current?.querySelector("select")?.focus();
    const named = id => placeName(id, blocks);
    const gone = id => blocks && !placeOf(id, blocks);
    // What keeps it from going on at a place, said with it, as the graph says it at its point.
    const faultsAt = id => (read?.faultsAt ?? []).filter(fault => fault.at === id);
    const crossed = read?.crossed ?? [];
    // The counters as the service lists them, where the preview offers to count anew, and every port asked to count anew
    // that none of them stands for (one the workflow no longer has, or one asked before it began from the start), with
    // what is said of it: each can be taken back here.
    const resets = where.reset ?? [];
    const {lines: counters, loose: unfit} = resetsShown(where, read?.returns, resetsOffered(where, current));
    const off = !act.editable;
    // A fault about one place is said with it in the list, the others above it.
    const placed = fault => (read?.faultsAt ?? []).some(at => said(at.why, "en") === said(fault, "en"));
    return html`<${Happens} mark=${faults.length > 0 ? "blocking" : read || !name ? "fine" : "note"} name=${t("Where it goes on")} line=${whereLine(read, name, where, blocks, faults)}>
        ${faults.filter(fault => !placed(fault)).map((fault, index) => html`<p key=${index} className="ff-reason">${said(fault)}</p>`)}
        <div className="ff-field" role="group" aria-label=${t("Go on at")}><span aria-hidden="true">${t("Go on at")}</span>
            ${entries.length === 0 && html`<p className="ff-entries-none">${t("Where the run stood")}${places.length === 0 ? "" : ":"}</p>`}
            ${places.length > 0 && html`<ul className="ff-entries">${places.map((id, index) => html`<li key=${index}>
                <span className="ff-entry-name">${named(id)}${gone(id) && html` <span className="ff-hint">· ${t("no longer in the workflow")}</span>`}</span>
                <${Select} value="" disabled=${off} aria-label=${t("Move the token {place} to", {place: named(id)})} change=${to => { if (to) act.put(id, to); }}
                    options=${[{value: "", label: t("Move to…")}, ...choices.map(choice => ({value: choice.name, label: placeName(choice.name, blocks)}))]}/>
                <${Action} variant="minimal" symbol="x" iconSize=${12} disabled=${!name} title=${t("Take {block} away", {block: named(id)})} aria-label=${t("Take {block} away", {block: named(id)})}
                    onClick=${() => { act.take(id); focusAdder(); }}/>
                ${faultsAt(id).map((fault, index) => html`<span key=${index} className="ff-reason ff-entry-fault">${said(fault.why)}</span>`)}</li>`)}</ul>`}
            <div ref=${adder}><${Select} value="" disabled=${off} aria-label=${t("Add a token to go on at")} change=${to => { if (to) act.add(to); }}
                options=${[{value: "", label: places.length === 0 ? t("Go on at another place…") : t("Add a token at…")}, ...choices.map(choice => ({value: choice.name, label: placeName(choice.name, blocks)}))]}/></div>
            <p className="ff-hint">${entries.length > 0 ? t("The places named replace where the run stood: a token at each, several where branches go on side by side. Before a block, at the end of its connections, nothing counts; behind a block, the token goes on every connection of its port.")
                : t("A change names the places where the run stood, to move one of them.")}</p>
        </div>
        ${crossed.length > 0 && html`<div className="ff-fact"><span>${t("Connections crossed")}</span><div>${crossed.map(line => html`<div key=${line.from + "." + line.port + ">" + line.to}>
                <span className="ff-mono">${label(line.from)} → ${line.port} → ${label(line.to)}</span> <span className="ff-hint">· ${countLine(line)}</span></div>`)}
            <p className="ff-hint">${t("Behind a block named with a port, the token goes on every connection of that port. One that sends work back counts for its limit, across continued runs; before a block, at the end of a connection, nothing counts.")}</p></div></div>`}
        ${(counters.length > 0 || unfit.length > 0) && html`<div className="ff-fact"><span>${t("Counters of the ways back")}</span><div>${counters.map(line => {
                const port = line.from + "." + line.port, asked = resets.includes(port), connection = counterLine(line, blocks);
                return html`<div key=${port + ">" + line.to} className="ff-counter-row"><span className="ff-mono">${connection}</span> <span className="ff-hint">· ${counterText(line)}</span>
                    <label className="ff-check"><input type="checkbox" checked=${asked} disabled=${!name} aria-label=${t("Count {line} anew", {line: connection})}
                        onChange=${e => act.reset(port, e.target.checked)}/>${t("Count anew")}</label>
                    ${faultsAt(port).map((fault, index) => html`<div key=${index} className="ff-reason">${said(fault.why)}</div>`)}</div>`;
            })}
            ${unfit.map(port => html`<div key=${port} className="ff-counter-row"><span className="ff-mono">${port}</span> <span className="ff-hint">· ${t("asked to count anew; no counter of this preview offers it")}</span>
                <label className="ff-check"><input type="checkbox" checked=${true} aria-label=${t("Count {line} anew", {line: port})}
                    onChange=${e => act.reset(port, e.target.checked)}/>${t("Count anew")}</label>
                ${faultsAt(port).map((fault, index) => html`<div key=${index} className="ff-reason">${said(fault.why)}</div>`)}</div>`)}
            <p className="ff-hint">${t("A counter counts across continued runs. Counting anew is done once you confirm: Cancel leaves it as it is.")}</p></div></div>`}
        <label className="ff-check"><input type="checkbox" checked=${fresh} disabled=${!name || nowhere}
            onChange=${e => setWhere({fresh: e.target.checked, entries: [], map: [], reset: []})}/>${t("From the start, carry nothing")}</label>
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
// own: the workflow of the run; name: the workflow it goes on with, own unless it migrates; chosen, setName: the workflow
// chosen to migrate to; migrate, setMigrate: whether it migrates; newer: a preview that did not migrate named changes of
// the workflow of the run, so that the choice to migrate is to that newer version, and else to another workflow.
function WhatHappens({read, current, failed, own, name, chosen, setName, migrate, setMigrate, newer, where, setWhere, act, rows, entryFaults, mapFaults, faults, workflows,
    allowed, canAllow, setAllowed, allowedGates, setAllowedGates}) {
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
    const cannot = read && (!read.definition || faults.length > 0);
    const flowMark = !name || failed != null || cannot ? "blocking" : read ? "fine" : "note";
    // Without migrating, the run goes on with its own version, and the row offers to migrate, to the newer version or to
    // another workflow, always, as the service and --migrate --workflow do; what keeps the workflow of the run as it is
    // now from continuing it is said beside the box. Migrating, it names the workflow chosen and how it differs from the
    // version of the run, and its faults are those of the preview.
    const gone = !workflows.some(w => w.name === own);
    const migrateFaults = migrate ? [] : read?.migrateFaults ?? [];
    const second = !migrate && read && (gone ? t("{workflow} no longer exists: migrating goes on with another workflow", {workflow: own})
        : counted.length > 0 ? t("A newer version exists: {changes}", {changes: counted.join(", ")}) : null);
    const flowLine = !name ? t("{workflow} no longer exists: choose the workflow to continue with", {workflow: own})
        : !migrate ? html`${failed != null ? t("The preview could not be read.") : cannot ? t("This workflow cannot continue the run") : t("stays on the version this run started with")}${second
            && html`<span className="ff-happens-newer">${second}</span>`}`
        : [labelOf(name, workflows), failed != null ? t("The preview could not be read.") : cannot ? t("This workflow cannot continue the run")
            : read ? (counted.length === 0 ? t("Unchanged since this run started") : counted.join(", ")) : null].filter(Boolean).join(" · ");
    const changeLists = changes && html`<${Listed} title=${t("New blocks")} items=${changes.added}/>
        <${Listed} title=${t("Changed blocks")} items=${changes.changed.map(change => change.block + " · " + change.what.join(", "))}/>
        <${Listed} title=${t("Removed blocks")} items=${changes.removed}/>
        <${Listed} title=${t("Connections added")} items=${changes.connectionsAdded}/>
        <${Listed} title=${t("Connections removed")} items=${changes.connectionsRemoved}/>
        <${Listed} title=${t("Settings of the workflow")} items=${changes.settings}/>`;
    const drift = read?.drift;
    const compared = drift?.base != null;
    const moved = drift ? new Set([...drift.project, ...drift.uncommitted]).size : 0;
    const both = drift?.overlap.length ?? 0;
    const names = effects => effects.map(effect => effect.block).join(", ");
    const recognised = read && read.done.length + read.possible.length > 0;
    const unclear = read && read.unclear.length + read.unclearRan.length > 0;
    return html`<div className="ff-happens-list">
        <${WhereItGoesOn} read=${read} current=${current} name=${name} where=${where} setWhere=${setWhere} act=${act} blocks=${blocks} faults=${entryFaults}/>
        <${WhatItCarries} read=${read} blocks=${blocks}/>
        ${read && read.skippedGates.length > 0 && html`<${Happens} mark="warning" name=${t("Gates it skips")}
            line=${t("{blocks}: passed without a result of their own that took the port", {blocks: read.skippedGates.map(id => blockName(id, blocks)).join(", ")})}
            after=${html`<label className="ff-check"><input type="checkbox" checked=${allowedGates} disabled=${!canAllow} onChange=${e => setAllowedGates(e.target.checked)}/>
                ${t("A merge of the new run does not check these gates. Continue all the same.")}</label>`}>
            <p className="ff-hint">${t("The token passes these Quality gates without a result of their own that took the port it takes. A merge would not see that they did not pass, so it leaves them out unless the new run runs them itself. The report of the run names them.")}</p>
        <//>`}
        <${ResultsItLeaves} rows=${rows} shown=${read} where=${where} setWhere=${setWhere} blocks=${blocks} faults=${mapFaults}/>
        <${Happens} mark=${flowMark} name=${t("Workflow")} line=${flowLine}
            after=${html`<label className="ff-check"><input type="checkbox" checked=${migrate} onChange=${e => setMigrate(e.target.checked)}/>
                <span>${newer ? t("Migrate to it") : t("Migrate to another workflow")}${migrateFaults.length > 0 && html`<span className="ff-hint"> · ${t("With the workflow of this run as it is now, it could not go on:")}
                    ${migrateFaults.map(fault => said(fault)).join(" ")} ${t("Another workflow can be chosen once it is ticked.")}</span>`}</span></label>`}>
            ${!migrate ? html`<p className="ff-hint">${t("The new run goes on with the workflow as this run had it when it started, whatever its file says now. Migrating takes the workflow as it is now; the results the new run brings then name the blocks that changed since.")}</p>
                    ${changeLists}`
                : html`<${Field} label=${t("Workflow")}><${Select} value=${chosen} change=${setName} aria-required=${true}
                        options=${[...(chosen ? [] : [{value: "", label: t("Choose…")}]), ...workflows.map(w => ({value: w.name, label: labelOf(w.name, workflows)}))]}/><//>
                    ${read && html`<div className="ff-fact"><span>${t("Workflow from")}</span><div className="ff-mono">${read.workflowFolder}
                        <div className="ff-hint">${t("As it is on the disk now, committed or not.")}</div></div></div>`}
                    ${changeLists}`}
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
        ${read && html`<${Happens} mark=${read.needsEffects ? "warning" : recognised || unclear || !read.definition ? "note" : "fine"} name=${t("Outside the repository")}
            line=${read.needsEffects ? t("The run acted outward already, and the workflow can do so again") : read.done.length > 0 ? t("Done already: {blocks}", {blocks: names(read.done)})
                : read.possible.length > 0 ? t("Can act outward: {blocks}", {blocks: names(read.possible)})
                : !read.definition ? t("Nothing recognised; the workflow cannot be loaded, so it was not looked at")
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

// What applying the view "Manipulate" does, in one line: nothing, counters that count anew in this run, or a new run.
const effectLine = (effect, ports) => effect === "none" ? t("Nothing changed.")
    : effect === "run" ? t("Acts in this run: {ports} count anew.", {ports: ports.join(", ")})
    : t("A new run takes over in this worktree. This run ends as continued.");

// The preview of continuing a run, as the canvas holds it while it is open: whether it migrates and to which workflow,
// where it goes on, the task and the word for what acts outward, and the preview the service read for them. When the
// preview opens, nothing is chosen but where the run stood, or the block it was opened at: the run goes on with the
// version of its workflow it has, and migrating to the workflow as it is now is the person's choice (migrate); when the
// workflow of the run is gone, none is chosen to migrate to for the person. Every change of what is asked asks for a
// new preview, and so does Refresh, as after files were brought over: the preview shown stays while it is read. An answer to a request asked before another is dropped, a
// failure as any; a failure of the latest is the preview's own, said in its panel with its reason. The word for what
// acts outward belongs to the preview it was given at (effectsAgreed). Continuing sends what the preview shown was asked
// with; while it is sent (sending), nothing of the preview changes.
// Moving the token on the graph is switched on for it (moving), so that nothing moves by accident; a token to add waits for
// the point it is put at (adding). The graph and the list move, take away and add tokens and ask for counters to count
// anew by the same functions (put, take, add, reset), and each says where it was put (moved), which the band tells with
// the preview read for it.
// For a run on its way the preview is the view "Manipulate", and what applying it does (effect) is what is asked: nothing,
// counters that count anew in this run, or a new run that takes over (manipulation), as migrating does. A run that ended
// is only ever continued by a new run.
// open: {key, entries, moving} while the preview is open, a new key for each opening, and whether it opens with moving
// switched on, as "Manipulate…" of a run that stands asks for it; null while it is not. run: the run.
// read: asks the service for a preview, without the busy state and the alert of the canvas: resolves to the preview, or
// rejects with what went wrong. invoke: what continuing goes through.
export function useContinuePreview(open, run, workflows, read, invoke) {
    // The workflow of the run by its exact address: another of the same name, shared or of the project, is not it.
    const own = run ? nameOf(run.workflow) : "";
    const begin = () => ({key: open?.key, migrate: false, name: workflows.some(w => w.name === own) ? own : "", where: {fresh: false, entries: open?.entries ?? [], map: [], reset: []},
        task: "", agreedFor: null, gatesFor: null, sending: false, moving: open?.moving === true, adding: false, moved: null, told: 0, newer: false});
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
    const {migrate, name: chosen, where, task, agreedFor, gatesFor, sending, adding, moved, told, newer} = form;
    // The workflow it goes on with: the version of the run, or the one chosen to migrate to.
    const name = migrate ? chosen : own;
    // The places named, the results mapped and the counters reset are those of one workflow: another, as migrating or not
    // gives one, begins where the run stood again, and nothing of the preview of the one before is shown. The switch to
    // move the token stays as it was: its points come with the next preview; a token to add waits for none.
    const another = patch => {
        if (sending) return;
        set({...patch, where: {...where, entries: [], map: [], reset: []}, moved: null, adding: false});
        setHeld(previewIdle);
    };
    const setName = next => another({name: next});
    const setMigrate = next => another({migrate: next});
    // Without migrating, the service takes the workflow of the run by its address: no name is sent.
    const asking = open && run && name ? {name: migrate ? chosen : null, migrate, ...continueAsked(where)} : null;
    const key = JSON.stringify(asking);
    // The preview holds for the state of the run it was read in: a decision, a block that begins or ends, or a cancel
    // reads it again, and until then no preview is the one of what is asked.
    const standing = runStanding(run);
    useEffect(() => {
        if (!asking) return;
        const number = ++asked.current;
        setHeld(current => previewAsked(current, number, asking, standing));
        read({runId: run.id, ...asking}).then(result => setHeld(current => previewRead(current, number, result)),
            error => setHeld(current => previewRead(current, number, null, said(error?.message ?? ""))));
    }, [open?.key, run?.id, key, refreshed, standing]);
    const shown = held.shown;
    const current = previewCurrent(held, asking, standing);
    // Whether the workflow of the run has a newer version, as the latest preview that did not migrate names it: the choice
    // to migrate keeps its name while migrating, and while the next preview is read.
    const names = !!shown && !shown.migrate && !!shown.changes
        && [shown.changes.added, shown.changes.changed, shown.changes.removed, shown.changes.connectionsAdded, shown.changes.connectionsRemoved, shown.changes.settings].some(list => list.length > 0);
    useEffect(() => { if (shown && !shown.migrate && names !== newer) set({newer: names}); }, [shown, names, newer]);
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
    const onWay = run?.status === "running" || run?.status === "blocked";
    const effect = !onWay ? "new" : manipulation(where, task, migrate);
    const sendingText = effect === "run" ? t("Applying…") : t("Continuing…");
    // Why it cannot be applied or continued yet, said beside the button. Counters that count anew in this run need the run
    // to stand, as the preview says it (refused), but nothing else of what continuing needs: neither a workflow that can
    // continue the run, nor a word for what acts outward or for the gates, nor a task.
    const why = sending ? sendingText : !name ? t("Choose the workflow first") : held.reading ? t("The preview is being updated…")
        : held.failed != null ? t("The preview could not be read.") : !current ? t("The preview is being updated…")
        : effect === "none" ? t("Nothing to apply yet.") : current.refused ? said(current.refused) : effect === "run" ? null
        : current.faults.length > 0 ? t("This workflow cannot continue the run") : current.fresh && !task.trim() ? t("Say what the new run is to do.")
        : !agreed ? t("Confirm first that it may act outward again.") : !gatesOk ? t("Confirm first that the token may skip the gates.") : null;
    // The places of the list, where the run stood until one is changed, as the preview of exactly this request says it,
    // and whether they can be changed: the list and the graph change them by the same functions, under the same rule
    // (placesEditable), and what a screen reader is told of a change (moved) is said once more for each (told).
    const blocks = shown?.blocks;
    const places = placesNamed(where, current);
    const editable = !current?.scopedFresh && placesEditable({where, current, name, blocks, sending});
    // The graph shows its points while the switch is on and a workflow is read that does not begin from the start.
    const moving = form.moving && !!name && !!blocks && !where.fresh && !current?.scopedFresh && !sending;
    const tell = text => ({moved: text, told: told + 1});
    const moveTo = (next, text) => set(next && editable ? {where: next, adding: false, ...tell(text)}
        : tell(t("Nothing was changed: the preview is read again first.")));
    // begun: for a drop on the graph, the preview its drag began on (held.reads then).
    const put = (from, to, begun = null) => begun != null && !dropCounts(begun, held) ? set(tell(t("The preview changed while the token was dragged: nothing was moved.")))
        : moveTo(putAt(where, current, from, to), t("Token put {place}.", {place: placeSaid(to, blocks)}));
    const take = (place, begun = null) => {
        if (begun != null && !dropCounts(begun, held)) { set(tell(t("The preview changed while the token was dragged: nothing was moved."))); return; }
        const next = takeAway(where, current, place);
        moveTo(next, t("Token {place} taken away.", {place: placeSaid(place, blocks)}) + (next?.entries.length === 0 ? " " + t("It goes on where the run stood.") : ""));
    };
    const add = to => places?.includes(to) ? set(tell(t("A token goes on there already.")))
        : moveTo(addAt(where, current, to), t("Token added {place}.", {place: placeSaid(to, blocks)}));
    const reset = (port, on) => { if (!sending) set({where: resetAsked(where, port, on), ...tell(on ? t("{port} is to count anew.", {port}) : t("{port} counts on.", {port}))}); };
    // From the start nothing is moved on the graph: it disarms the switch and a token to add.
    return {own, name, chosen, setName, migrate, setMigrate, newer, where, setWhere: next => set({where: next, moved: null, ...(next.fresh ? {moving: false, adding: false} : {})}), task, setTask: next => set({task: next}), sending,
        places, editable, moving, setMoving: on => set({moving: on && !where.fresh, adding: false}), adding: moving && adding, setAdding: on => set({adding: on && moving}), moved, told,
        resetsOffered: current?.scopedFresh ? [] : resetsOffered(where, current),
        put, take, add, reset,
        // The box shows the word as given for the preview shown; it is given for the preview of what is asked, and only then.
        allowed: !!shown && shown.confirmation === agreedFor, canAllow: !!current && !sending,
        setAllowed: next => { if (current) set({agreedFor: next ? current.confirmation : null}); },
        allowedGates: !!shown && shown.confirmation === gatesFor, setAllowedGates: next => { if (current) set({gatesFor: next ? current.confirmation : null}); },
        held, shown, current, rows, faults, entryFaults, mapFaults, fresh, why, onWay, effect, sendingText,
        refresh: () => { if (!held.reading && !sending) setRefreshed(count => count + 1); },
        // Resolves to the new run, to {applied} when counters count anew in this run (what resetEach says: at least one
        // port was reset), or null when nothing was done; the canvas says why, as of any action.
        go: async () => {
            if (why != null) return null;
            const sent = form.key;
            // What was armed on the graph is for this preview, which ends with continuing, also when continuing fails.
            setForm(state => ({...state, sending: true, moving: false, adding: false}));
            try {
                if (effect !== "run") return await invoke("runs.continue", continueRequest(run, current, task, agreed && current.needsEffects, language(), gatesOk && current.skippedGates.length > 0));
                // Once a port was reset the run changed: the view ends, and the canvas says what was done and what not.
                // When the first fails nothing changed, and the view stays open with what is asked.
                const applied = await resetEach([...where.reset], port => invoke("runs.returns.reset", {runId: run.id, port}));
                return applied.done.length > 0 ? {applied} : null;
            }
            finally { setForm(state => state.key === sent ? {...state, sending: false} : state); }
        }};
}

// What a screen reader is told of the preview: that it is read, shown or updated, where it goes on, and what keeps it.
function previewSaid(preview) {
    const {held, shown, name, where, entryFaults, mapFaults, faults, moved} = preview;
    if (!name) return "";
    if (held.reading) return shown ? [moved, t("The preview is being updated…")].filter(Boolean).join(" ") : t("Looking at the worktree…");
    if (held.failed != null) return [t("The preview could not be read."), held.failed].filter(Boolean).join(" ");
    if (!shown) return "";
    const crossed = (shown.crossed ?? []).map(line => counterLine(line, shown.blocks) + " · " + countLine(line));
    return [moved, held.reads === 1 ? t("The preview is shown.") : t("The preview is updated."), preview.onWay ? effectLine(preview.effect, where.reset) : null,
        whereLine(shown, name, where, shown.blocks, entryFaults),
        crossed.length > 0 ? t("Crosses {lines}.", {lines: crossed.join("; ")}) : null, ...entryFaults.map(fault => said(fault)),
        shown.refused ? said(shown.refused) : null, faults.length > 0 ? t("This workflow cannot continue the run") + ": " + faults.map(fault => said(fault)).join(" ") : null,
        mapFaults.length > 0 ? t("A result cannot be given to the block chosen.") : null, shown.fresh ? t("The new run needs a task of its own.") : null].filter(Boolean).join(" ");
}

// The band over the board while a run is previewed: nothing changes yet. For a run on its way it is the view
// "Manipulate", and says what Apply does (effectLine); for a run that ended, that a new run goes on, with Continue.
// Either sends the preview shown with its confirmation (go: the canvas sends it, and opens what it answers); Cancel and
// Escape end the preview, but not while it is sent, which cannot be taken back. The focus comes here when the preview
// opens. What keeps it from going on is said beside the button, which a keyboard does not reach while it is disabled. A
// polite live region says that the preview is shown, each time it was read again, what Apply does when that changes, and
// that it is being sent.
export function PreviewBand({run, preview, busy, close, go}) {
    const head = useRef(null);
    useEffect(() => { head.current?.focus(); }, []);
    const {sending, onWay, effect} = preview;
    return html`<section className="ff-preview-band" aria-label=${onWay ? t("Manipulating the run") : t("Preview of continuing")} aria-busy=${sending}>
        <span className="ff-preview-mark" aria-hidden="true">${icon("eye", 15)}</span>
        <h2 ref=${head} tabIndex="-1">${onWay ? t("Manipulate – nothing changes yet") : t("Preview – nothing runs yet")}</h2>
        ${onWay ? html`<span className="ff-hint ff-preview-says" data-effect=${effect}>${effectLine(effect, preview.where.reset)}</span>`
            : html`<span className="ff-hint ff-preview-says">${t("A new run goes on in the worktree of this run.")} ${t("This run stays as it ended and hands its worktree over.")}</span>`}
        ${(sending || preview.held.reading) && html`<span className="ff-hint ff-inline"><${Spinner} size=${12}/>${sending ? preview.sendingText : preview.shown ? t("Updating…") : t("Looking at the worktree…")}</span>`}
        <span className="ff-grow"></span>
        ${preview.why && !preview.held.reading && !sending && html`<span className="ff-reason ff-preview-why">${preview.why}</span>`}
        <span className="ff-preview-actions">
            <${Action} variant="minimal" symbol="move" active=${preview.moving} aria-pressed=${preview.moving} disabled=${!preview.name || sending || !preview.shown?.definition || preview.where.fresh}
                onClick=${() => preview.setMoving(!preview.moving)} text=${t("Move token")}
                title=${t("Shows the points of the connections, to drag a token onto: its end goes on before the block, its beginning behind the block it leaves.")}/>
            ${preview.moving && html`<${Action} variant="minimal" symbol="plus" active=${preview.adding} aria-pressed=${preview.adding} disabled=${sending}
                onClick=${() => preview.setAdding(!preview.adding)} text=${t("Add token")} title=${t("Puts another token at the point clicked next, for a branch that goes on beside the others.")}/>`}
            <${Action} variant="minimal" symbol="refresh-cw" disabled=${!preview.name || sending} onClick=${preview.refresh} text=${t("Refresh the preview")}/>
            <${Action} variant="minimal" disabled=${sending} onClick=${close} text=${t("Cancel")}/>
            <${Action} intent="primary" symbol=${onWay ? "check" : "play"} iconSize=${12} disabled=${busy || preview.why != null} onClick=${go} text=${onWay ? t("Apply") : t("Continue")}/></span>
        <span className="ff-sr-only" aria-live="polite"><span key=${preview.held.number + "/" + preview.held.reading + "/" + sending + "/" + preview.told + "/" + effect}>${sending ? preview.sendingText : previewSaid(preview)}</span></span>
    </section>`;
}

// The panel beside the board while a run is previewed, in the place of its steps: what the new run is to do, then what
// continuing would do, a row for each, one line first and the details on demand. What keeps the workflow or the run from
// continuing stands above, as an alert. For a run on its way it says first what Apply does, as the band does, and the
// rows stand under what a new run does or would do, as Apply makes one take over or not.
// While continuing is sent, nothing in it can be changed (inert).
export function ContinuePanel({preview, workflows}) {
    const {shown, held, faults, onWay, effect} = preview;
    const panel = useRef(null);
    useEffect(() => { panel.current?.toggleAttribute("inert", preview.sending); }, [preview.sending]);
    const title = onWay ? t("What Apply does") : t("What continuing does");
    return html`<aside ref=${panel} className="ff-panel ff-run-panel ff-continue-panel" aria-label=${title} aria-busy=${held.reading}>
        <h3>${title}</h3>
        ${onWay && html`<p className="ff-continue-effect" data-effect=${effect}>${effectLine(effect, preview.where.reset)}</p>`}
        ${held.failed != null && html`<${Callout} compact intent="danger" role="alert" title=${t("The preview could not be read.")}>${held.failed || t("Refresh the preview to read it again.")}<//>`}
        ${shown?.refused && html`<${Callout} compact intent="danger" role="alert">${said(shown.refused)}<//>`}
        ${faults.length > 0 && html`<${Callout} compact intent="danger" role="alert" title=${t("This workflow cannot continue the run")}>${faults.map((fault, index) => html`<div key=${index}>${said(fault)}</div>`)}<//>`}
        <${Field} label=${preview.fresh ? t("What should the new run do?") : onWay ? t("What should a new run do? (optional)") : t("What should the new run do? (optional)")}>
            <${TextArea} fill className="ff-prose" rows=${3} value=${preview.task} onChange=${e => preview.setTask(e.target.value)} aria-required=${preview.fresh}
                placeholder=${preview.fresh ? t("The next step, or what to improve, in your words")
                    : onWay ? t("A task makes a new run take over") : t("Empty: the new run keeps the task of this run")}/><//>
        ${onWay && html`<h3 className="ff-continue-rows">${effect === "new" ? t("What the new run does") : t("What a new run would do")}</h3>`}
        <${WhatHappens} read=${shown} current=${preview.current} failed=${held.failed} own=${preview.own} name=${preview.name} chosen=${preview.chosen} setName=${preview.setName}
            migrate=${preview.migrate} setMigrate=${preview.setMigrate} newer=${preview.newer} where=${preview.where} setWhere=${preview.setWhere} act=${preview}
            rows=${preview.rows} entryFaults=${preview.entryFaults} mapFaults=${preview.mapFaults} faults=${faults} workflows=${workflows} allowed=${preview.allowed} canAllow=${preview.canAllow} setAllowed=${preview.setAllowed}
            allowedGates=${preview.allowedGates} setAllowedGates=${preview.setAllowedGates}/>
    </aside>`;
}
