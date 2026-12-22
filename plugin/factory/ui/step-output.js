import {useState} from "react";
import {Code, Markdown, html} from "codealta";
import {Action, icon} from "./controls.js";
import {t} from "./i18n.js";
import {pretty, sectionsOf} from "./outputs.js";

// Its text as Markdown, the output of a command as text, and the JSON on request.
export function Output({text, shortened, type}) {
    const [raw, setRaw] = useState(false);
    const sections = sectionsOf(text, type);
    return html`<div className="ff-output">
        ${sections.length === 0 ? html`<p className="ff-hint">${t("No output")}</p>` : sections.map((section, index) => html`<div key=${index}>
            ${section.title && html`<h4>${section.title}</h4>`}
            ${section.kind === "markdown" ? html`<div className="ff-md"><${Markdown} source=${section.content}/></div>` : html`<${Code} code=${section.content} language=${section.language}/>`}</div>`)}
        ${shortened && html`<p className="ff-hint">${t("The output is shortened.")}</p>`}
        ${text != null && html`<${Action} variant="minimal" symbol="braces" iconSize=${12} active=${raw} onClick=${() => setRaw(!raw)} text=${t("As JSON")}/>`}
        ${raw && html`<${Code} code=${pretty(text)} language="json"/>`}
    </div>`;
}

export function PlainOutput({text}) {
    return html`<pre className="ff-result-text">${pretty(text)}</pre>`;
}

// Shared by the root step dialog and the invocation panel. The caller, not the result, knows any follow-up.
export function ChecksResult({result, shortened, children}) {
    return html`<div className="ff-checks-run">
        <p className="ff-hint">${result.summary}</p>
        ${result.revision && html`<div className="ff-info">${icon("git-commit-horizontal", 14)}<span>
            ${result.revision.changed ? t("Git changed during checks") : t("Checked tree")} · <code>${result.revision.tree}</code>
            ${result.revision.head && html`<br/>HEAD · <code>${result.revision.head}</code>`}
        </span></div>`}
        ${result.checks.map(check => html`<div key=${check.name} className=${"ff-crun ff-crun-" + check.status}>
            <span className="ff-crun-ico">${icon(check.status === "pass" ? "circle-check" : check.status === "fail" ? "circle-x" : "circle-minus", 16)}</span>
            <b className="ff-mono">${check.name}</b><span className="ff-hint">${check.status === "skip" ? t("not run") : check.seconds != null ? check.seconds + " s" : ""}</span>
            ${check.status === "fail" && check.output && html`<div className="ff-crun-out"><pre className="ff-result-text">${check.output}</pre></div>`}
            ${check.status === "pass" && check.output && html`<details className="ff-crun-out"><summary className="ff-hint">${t("What it printed last")}</summary>
                <pre className="ff-result-text">${check.output}</pre></details>`}</div>`)}
        ${shortened && html`<p className="ff-hint">${t("The output is shortened.")}</p>`}
        ${children}
    </div>`;
}
