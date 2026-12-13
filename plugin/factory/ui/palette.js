// The palette: the blocks, presets and templates to add, in groups that open and close.
import {t} from "./i18n.js";
import {Fragment, useState} from "react";
import {InputGroup} from "@blueprintjs/core";
import {html} from "codealta";
import {icon} from "./controls.js";
import {cardIcon, cardTone, names, hints, tones, symbols, span} from "./catalog.js";
import {types} from "./board.js";

// The groups of the palette and the templates under their blocks: a template adds its block with fields filled in.
export const paletteGroups = [
    {id: "agents", name: "Agents", symbol: "bot", tone: "rose"},
    {id: "steps", name: "Steps", symbol: "terminal", tone: "blue", types: ["script", "command", "checks", "wait", "flow", "exit", "end"]},
    {id: "git", name: "Git", symbol: "git-compare", tone: "git", note: "The repository of the run, or another one of the workflow, in its worktree, whatever hosts it.", types: ["git"]},
    {id: "github", name: "GitHub", symbol: "github", tone: "hub", note: "The issue or pull request the run comes from.", types: ["labels", "comment", "github", "merge"]},
];
export const templates = {
    labels: [["Set a label", "+ label", {add: ["label"]}], ["Remove a label", "− label", {remove: ["label"]}], ["Replace a label", "− old + new", {add: ["new"], remove: ["old"]}]],
    comment: [["Post the plan", "factory:plan", {body: "## Plan\n\n{plan.summary}", marker: "plan"}], ["Post the pull request", "Ready for review: {publish.pullRequest}", {body: "Ready for review: {publish.pullRequest}", marker: "review-ready"}]],
    git: [["Own arguments", "git …", {}], ["Diff against the base", "diff {base}", {args: "diff {base}"}], ["Log since the base", "log --oneline {base}..HEAD", {args: "log --oneline {base}..HEAD"}],
        ["Status", "status --short", {args: "status --short"}]],
    github: [["Diff of the pull request", "pr diff {number}", {args: "pr diff {number}"}], ["Wait for the checks", "pr checks {number} --watch", {args: "pr checks {number} --watch", timeout: "1800"}]],
};
// Which groups of the palette are open, kept for the editor on this computer.
export const paletteKey = "factory.palette.open";
export const openGroups = () => {
    try { return new Set(JSON.parse(globalThis.localStorage?.getItem(paletteKey) ?? "null") ?? ["agents", "steps", "outline"]); }
    catch { return new Set(["agents", "steps", "outline"]); }
};
// The blocks to add in groups that open and close, and the outline of the workflow. A row is dragged onto the board,
// or a click adds it after the selected block. A search opens the groups with a match and shows only what matches.
export function Palette({presets, add, outline, selected, choose, problems}) {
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
        <div className="ff-search">${icon("search", 14)}<${InputGroup} type="search" value=${query} placeholder=${t("Find blocks")} aria-label=${t("Find a block, preset or template")}
            onChange=${e => setQuery(e.target.value)}/></div>
        <p className="ff-side-hint">${t("Drag onto the board, or click to add after the selected block.")}</p>
        ${sections}
        ${sections.length === 0 && html`<p className="ff-hint" style=${{padding: "6px 4px"}}>${t("Nothing matches.")}</p>`}
        <section className="ff-acc-sec">
            <button type="button" className="ff-acc ff-acc-plain" aria-expanded=${outlineOpen} onClick=${() => toggle("outline")}>
                ${icon("chevron-right", 13)}<span className="ff-acc-name">${t("Outline")}</span><span className="ff-acc-count">${outline.length}</span></button>
            ${outlineOpen && html`<div className="ff-acc-body">${outline.map(b => html`<button type="button" key=${b.id} className=${"ff-outline-row ff-" + cardTone(b)} aria-pressed=${b.id === selected} onClick=${() => choose(b.id)}>
                <span className="ff-symbol">${icon(cardIcon(b), 12)}</span><span>${b.label || b.id}</span>
                ${count(b.id) > 0 && html`<span className="ff-bad" title=${count(b.id) === 1 ? t("1 problem") : t("{count} problems", {count: count(b.id)})}>${icon("triangle-alert", 13)}${count(b.id)}</span>`}</button>`)}</div>`}
        </section>
    </aside>`;
}
