// The controls the canvas and the settings page of the Factory share, in the manner of the window.
import {t} from "./i18n.js";
import {Fragment, useEffect, useState} from "react";
import {Button, HTMLSelect, InputGroup} from "@blueprintjs/core";
import {Icon, html} from "codealta";

export const tiers = ["quick", "standard", "complex"];
export const efforts = ["minimal", "low", "medium", "high", "xhigh", "max"];
export const icon = (name, size = 16) => html`<${Icon} name=${name} size=${size}/>`;

// A translated text with parts in its placeholders: {port} becomes the element given for it.
export function rich(message, parts) {
    const text = t(message);
    return text.split(/(\{\w+\})/).map((piece, index) => {
        const key = /^\{(\w+)\}$/.exec(piece)?.[1];
        return key && key in parts ? html`<${Fragment} key=${index}>${parts[key]}<//>` : piece;
    });
}

// A label above its control.
// A dialog over the canvas: it takes the focus when it opens (its data-autofocus field, else its first control), keeps Tab
// inside it, makes the rest of the canvas inert, and gives the focus back when it closes. The canvas's own shortcuts
// see a dialog open by the attribute data-dialog on the canvas.
export function useDialog(box) {
    useEffect(() => {
        const section = box.current;
        if (!section) return;
        const before = globalThis.document.activeElement;
        const app = section.closest(".ff-app");
        const others = app ? [...app.children].filter(child => child !== section && !child.contains(section) && !child.classList.contains("ff-backdrop") && child.tagName !== "STYLE") : [];
        others.forEach(child => child.setAttribute("inert", ""));
        app?.setAttribute("data-dialog", "");
        // What a closed <details> holds is out of reach but for its summary.
        const reached = element => {
            for (let details = element.parentElement?.closest("details"); details; details = details.parentElement?.closest("details"))
                if (!details.open && !(element.tagName === "SUMMARY" && element.parentElement === details)) return false;
            return true;
        };
        const focusable = () => [...section.querySelectorAll("button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), summary, [tabindex]:not([tabindex='-1'])")].filter(reached);
        // The field to begin with says so with data-autofocus, not autoFocus: React would focus it before this remembers what had the focus.
        if (!section.contains(globalThis.document.activeElement)) (section.querySelector("[data-autofocus]") ?? focusable()[0] ?? section).focus?.();
        const trap = e => {
            if (e.key !== "Tab") return;
            const items = focusable();
            if (items.length === 0) return;
            const [first, last] = [items[0], items[items.length - 1]];
            if (e.shiftKey && globalThis.document.activeElement === first) { e.preventDefault(); last.focus(); }
            else if (!e.shiftKey && globalThis.document.activeElement === last) { e.preventDefault(); first.focus(); }
        };
        section.addEventListener("keydown", trap);
        return () => {
            section.removeEventListener("keydown", trap);
            others.forEach(child => child.removeAttribute("inert"));
            app?.removeAttribute("data-dialog");
            before?.focus?.();
        };
    }, []);
}

// A labelled field. A control that names itself, such as Segmented, gets a field that is no <label> (group): a <label>
// around its buttons would give each of them the label as a second name.
export const Field = ({label, group, children}) => group
    ? html`<div className="ff-field"><span aria-hidden="true">${label}</span>${children}</div>`
    : html`<label className="ff-field"><span>${label}</span>${children}</label>`;

// A text field of the window; change gets the text.
export const Text = ({value, change, ...rest}) => html`<${InputGroup} value=${value ?? ""} onChange=${e => change(e.target.value)} ...${rest}/>`;

// A choice of the window among options [{value, label, disabled}]; change gets the value.
export const Select = ({value, change, options, ...rest}) => html`<${HTMLSelect} fill value=${value ?? ""} onChange=${e => change(e.target.value)} ...${rest}>
    ${options.map(option => html`<option key=${option.value} value=${option.value} disabled=${option.disabled}>${option.label}</option>`)}<//>`;

// A Blueprint button with a Lucide icon of CodeAlta.
export const Action = ({symbol, iconSize = 14, ...rest}) => html`<${Button} size="small" icon=${symbol ? icon(symbol, iconSize) : undefined} ...${rest}/>`;

// Include the provider and model id even when the catalog has a display name.
export const modelLabel = entry => entry.name ? entry.name + " (" + entry.model + ")" : entry.model;

// What a model profile is, in a few words.
export const describeModel = profile => [profile.tier ?? profile.model, profile.reasoning].filter(Boolean).join(" · ");

// Buttons of which one is chosen, in the manner of the window.
// The arrow keys move along a row of choices, as in a group of radio buttons: the chosen one is the stop of Tab.
export function arrowTo(e, values, current, choose) {
    const step = e.key === "ArrowRight" || e.key === "ArrowDown" ? 1 : e.key === "ArrowLeft" || e.key === "ArrowUp" ? -1 : 0;
    if (step === 0) return;
    e.preventDefault();
    const next = values[(values.indexOf(current) + step + values.length) % values.length];
    choose(next);
    const row = e.currentTarget.parentElement;
    requestAnimationFrame(() => row?.querySelector(`[data-value="${next}"]`)?.focus());
}

// A choice of one among a few, such as the view or the source of a run: a group of radio buttons to assistive technology.
export function Segmented({value, change, options, fill, label}) {
    const values = options.map(o => o.value);
    return html`<div className=${"ff-seg" + (fill ? " ff-seg-fill" : "")} role="radiogroup" aria-label=${label}>
        ${options.map(option => html`<button type="button" key=${option.value} role="radio" data-value=${option.value} aria-checked=${option.value === value}
            tabIndex=${option.value === value ? 0 : -1} onKeyDown=${e => arrowTo(e, values, value, change)}
            onClick=${() => change(option.value)}>${option.icon && icon(option.icon, 14)}${option.label}${option.end}</button>`)}</div>`;
}

// A small rounded label: where a run comes from, its workflow, base, time or key.
export const Chip = ({symbol, mono, title, children}) => html`<span className=${"ff-chip" + (mono ? " ff-mono" : "")} title=${title}>${symbol && icon(symbol, 12)}${children}</span>`;

// The model profiles of this computer: the list, and the form of a new or chosen one.
export function ModelProfilesEditor({models, catalog, invoke, busy, changed}) {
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
    return html`<p className="ff-hint">${t("A workflow names a profile. This computer says which model that is.")}</p>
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
                        ...catalog.map(entry => ({value: entry.model, label: modelLabel(entry)}))]}/>`
                : html`<${Text} value=${form.model} placeholder="provider:model" change=${value => setForm({...form, model: value})}/>`}<//>`}
            <${Field} label=${t("Reasoning effort")}><${Select} value=${form.reasoning} change=${value => setForm({...form, reasoning: value})}
                options=${[{value: "", label: t("As the model has it")}, ...levels.map(level => ({value: level, label: level}))]}/><//>
            <div className="ff-actions">
                <${Action} intent="primary" disabled=${busy || !form.name.trim() || form.kind === "model" && !form.model.trim()} onClick=${save} text=${t("Save")}/>
                <${Action} variant="minimal" onClick=${() => setForm(null)} text=${t("Cancel")}/>
                ${form.previous && html`<${Action} symbol="trash-2" variant="minimal" intent="danger" disabled=${busy} onClick=${remove} text=${t("Delete")}/>`}
            </div>`}`;
}
