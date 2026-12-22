// The settings page of the Factory, in the Settings of CodeAlta: what is for the whole plugin and not for one project.
// The service and its restart, the samples to install, the runs of every project, the model profiles and the skill.
import {said, t, watchLanguage, language} from "./i18n.js";
import {useEffect, useRef, useState, useSyncExternalStore} from "react";
import {Callout, InputGroup, SegmentedControl, Tag} from "@blueprintjs/core";
import {html, useAlta, useRpc} from "codealta";
import {styles} from "./styles.js";
import {Action, Field, ModelProfilesEditor, Select, icon, rich} from "./controls.js";
import {cleanupText} from "./runs.js";

const attempts = 4;

function since(iso, now) {
    const minutes = Math.max(0, Math.floor((now - Date.parse(iso)) / 60000));
    return minutes < 60 ? t("{n} min", {n: minutes}) : t("{h} h {m} min", {h: Math.floor(minutes / 60), m: minutes % 60});
}

const size = bytes => bytes < 1024 * 1024 ? Math.max(1, Math.round(bytes / 1024)) + " KB" : (bytes / 1024 / 1024).toFixed(1) + " MB";
const day = iso => iso ? new Date(iso).toLocaleDateString(language(), {month: "short", day: "numeric"}) : "—";

const Card = ({symbol, title, end, children}) => html`<section className="ff-card">
    <div className="ff-card-head">${icon(symbol, 15)}<h3>${title}</h3><span className="ff-grow"></span>${end}</div>${children}</section>`;

const Fact = ({label, children}) => html`<div className="ff-sfact"><span>${label}</span><b>${children}</b></div>`;

function Updates({info, invoke, busy}) {
    const alta = useAlta();
    const updates = useRpc("updates.status", {});
    const [preview, setPreview] = useState(null);
    const [checkedManually, setCheckedManually] = useState(false);
    const [installing, setInstalling] = useState(false);
    const [installed, setInstalled] = useState(false);
    const data = updates.data;
    // An open settings canvas can still be bound to the old plugin after CodeAlta reports a successful reload.
    const needsRestart = data?.available && info.service?.version === data.latest;
    const active = info.service?.agentRequests > 0 || info.service?.projects.some(p => p.running + p.needsYou > 0);
    const check = async () => {
        setPreview(null);
        if (await invoke("updates.check", {}, false)) {
            setCheckedManually(true);
            updates.reload();
        }
    };
    const confirm = preview && preview.version === data?.latest && !needsRestart;
    const blocked = confirm && preview.issues.length > 0;
    const inspect = async () => setPreview(await invoke("updates.preview", {name: data.latest}, false));
    const install = async () => {
        setInstalling(true);
        const result = await invoke("updates.install", {name: data.latest, update: !!active});
        setInstalling(false);
        setPreview(null);
        if (result != null) setInstalled(true);
    };
    return html`<div className="ff-updates">
        <div className="ff-sfacts">
            <${Fact} label=${t("Installed plugin")}>${info.pluginVersion}<//>
            <${Fact} label=${t("Latest stable version")}>${data?.latest ?? "—"}<//>
            <${Fact} label=${t("Last checked")}>${data?.checked ? new Date(data.checked).toLocaleString(language(), {dateStyle:"short", timeStyle:"short"}) : "—"}<//>
        </div>
        <div className="ff-actions">
            ${data?.available && !installed && !needsRestart && (confirm ? html`
                ${!blocked && html`<${Action} intent="primary" disabled=${busy || !info.service || info.service.connections > 1} onClick=${install}
                    text=${installing ? t("Updating…") : t("Install and reload")}/>`}
                <${Action} variant="minimal" disabled=${busy} onClick=${() => setPreview(null)} text=${blocked ? t("Postpone update") : t("Cancel")}/>`
                : html`<${Action} symbol="download" intent="primary" disabled=${busy} onClick=${inspect} text=${t("Update now")}/>`)}
            ${data?.latest && html`<${Action} symbol="external-link" variant="minimal" onClick=${() => alta.host.openLink("https://github.com/cocoar-dev/codealta-factory/releases/tag/v" + data.latest)}
                text=${t("Release notes")}/>`}
            <${Action} symbol="refresh-cw" variant="minimal" disabled=${busy || updates.loading} onClick=${check} text=${t("Check for updates")}/>
            ${data?.development && html`<span className="ff-hint">${t("Development build · Automatic checks are off.")}</span>`}
            ${checkedManually && data?.offline && html`<span className="ff-hint">${t("Could not verify the release. Try checking again later.")}</span>`}
        </div>
        ${blocked && html`<div className="ff-banner" role="alert"><div>
            <b>${t("Update paused: {n} of {total} workflows need review.", {n: preview.issues.length, total: preview.count})}</b>
            <ul>${preview.issues.map(issue => html`<li><strong>${issue.name}</strong> · ${issue.reason === "unknown" ? t("Unknown or unreadable format")
                : t("Format {version}", {version: issue.version}) + " · " + (issue.needsCurrentMigration
                    ? t("Migrate now in the Factory canvas or use the codealta-factory-migrate skill.")
                    : issue.reason === "migration"
                    ? t("Migration to format {target} available in the new release", {target: preview.target})
                    : t("Not fully supported; manual review required"))}</li>`)}</ul>
            ${t("Review the release notes before upgrading. No workflows were changed. Migration requires separate approval.")}
        </div></div>`}
        ${confirm && preview.subflowFormat === 4 && html`<ul className="ff-hint">
            <li>${t("New subflow calls need format 4. Migrate old callers and their children explicitly; saved flat runs still resume.")}</li>
            <li>${t("A reported cost without a currency is USD. Costs in different currencies are shown separately.")}</li>
            <li>${t("A queued or automatic merge is not a completed merge, even in a flat workflow. If the PR is not confirmed merged, inspect it before any retry.")}</li>
        </ul>`}
        ${confirm && !blocked && html`<div className="ff-banner" role="status">${icon("info", 14)}
            <span>${!info.service ? t("Start the service first.") : info.service.connections > 1 ? t("Close other CodeAlta instances first.")
                : t("Save your drafts first. This replaces the plugin and restarts the Factory service.")}
                ${active && t("Workflows are active. Interrupted commands may need a retry.")}</span></div>`}
        ${(needsRestart || installed) && html`<div className="ff-hint" role="status">${t("If the plugin still shows the old version, restart CodeAlta to finish the update.")}</div>`}
    </div>`;
}

function Service({info, invoke, busy, now}) {
    const status = info.service;
    const off = !info.connected;
    const same = status?.version === info.pluginVersion;
    return html`<${Card} symbol="factory" title=${t("Service")}
        end=${html`<span className=${"ff-live" + (off ? " ff-off" : "")}></span><b>${off ? (info.stoppedByHand ? t("Stopped") : t("Not connected")) : t("Running")}</b>`}>
        <p className="ff-hint">${t("Runs the workflows of every project on this computer. CodeAlta starts it when a canvas or a run needs it; it goes on when CodeAlta closes, and commands and checks go on with it, while agents and GitHub wait for CodeAlta.")}</p>
        <div className="ff-sfacts">
            <${Fact} label=${t("Version")}>${status?.version ?? "—"} ${status && html`<${Tag} minimal round intent=${same ? "success" : "warning"}>${same ? t("same as the plugin") : t("plugin {version}: restart", {version: info.pluginVersion})}<//>`}<//>
            <${Fact} label=${t("Address")}><span className="ff-mono">${off ? "—" : info.address}</span><//>
            <${Fact} label=${t("Running since")}>${status ? since(status.startedAt, now) : "—"}<//>
            <${Fact} label=${t("Now")}>${status ? t("{runs} runs at work · {agents} agents", {runs: status.projects.reduce((n, p) => n + p.running, 0), agents: status.agentRequests}) : "—"}<//>
            <${Fact} label=${t("Data")}><span className="ff-mono">${info.home.replace(/^\/(Users|home)\/[^/]+/, "~")}</span><//>
            <${Fact} label=${t("Database")}>${status ? t("{runs} runs · {size}", {runs: status.projects.reduce((n, p) => n + p.running + p.needsYou + p.finished + p.cancelled, 0), size: size(status.databaseBytes)}) : "—"}<//>
            <${Fact} label=${t("Connected")}>${status ? t("{n} CodeAlta", {n: status.connections}) : "—"}<//>
            <${Fact} label=${t("Log")}><span className="ff-mono">service.log</span><//>
        </div>
        <${Updates} info=${info} invoke=${invoke} busy=${busy}/>
        ${off && info.stoppedByHand && html`<div className="ff-banner">${icon("info", 14)}<span>${t("Stopped by hand. Runs wait until it runs again: Start here.")}</span></div>`}
        <div className="ff-actions">
            ${off ? html`<${Action} intent="primary" symbol="play" disabled=${busy} onClick=${() => invoke("service.start")} text=${t("Start")}/>`
                : html`<${Action} symbol="rotate-ccw" disabled=${busy} onClick=${() => invoke("service.restart")} text=${t("Restart")}/>
                    <${Action} variant="minimal" symbol="square" disabled=${busy} onClick=${() => invoke("service.stop")} text=${t("Stop")}/>`}
            <${Action} variant="minimal" symbol="file-text" onClick=${() => invoke("reveal", {folder: "log"}, false)} text=${t("Open log")}/>
            <${Action} variant="minimal" symbol="folder-open" onClick=${() => invoke("reveal", {folder: "home"}, false)} text=${t("Open folder")}/>
            <span className="ff-grow"></span>${!off && html`<span className="ff-hint">${t("Restart: runs at work go on where they were; a command that was running stops until Retry.")}</span>`}
        </div><//>`;
}

function Samples({info, invoke, busy}) {
    const [target, setTarget] = useState("shared");
    const projects = info.projects;
    const [project, setProject] = useState("");
    const [automationProject, setAutomationProject] = useState("");
    const [label, setLabel] = useState("factory");
    const [chosen, setChosen] = useState(null);
    const [list, setList] = useState(null);
    const [outcome, setOutcome] = useState(null);
    const into = target === "shared" ? "shared" : project;
    const runsIn = target === "shared" ? automationProject : project;
    useEffect(() => { if (!project && projects[0]) setProject(projects[0].id); if (!automationProject && projects[0]) setAutomationProject(projects[0].id); }, [projects.length]);
    const read = async () => {
        if (!into) return;
        const result = await invoke("samples.list", {target: into, automationProject: runsIn || null, label}, false);
        if (result) { setList(result); setChosen(new Set(result.items.filter(i => i.state === "new").map(i => i.kind + "/" + i.name))); }
    };
    useEffect(() => { setOutcome(null); read(); }, [into, runsIn, label]);
    const items = list?.items ?? [];
    // A new sample is installed; an outdated copy, one that differs from its sample, is replaced after a backup.
    const choosable = item => item.state === "new" || item.state === "outdated";
    const picked = items.filter(i => chosen?.has(i.kind + "/" + i.name) && choosable(i));
    const install = async () => {
        const kinds = [...new Set(picked.map(i => i.kind))];
        const result = await invoke("samples.install", {target: into, automationProject: runsIn || null, label, kinds, items: picked.map(i => i.kind + "/" + i.name),
            update: picked.some(i => i.state === "outdated")}, false);
        if (result) { setOutcome(result); read(); }
    };
    const toggle = item => setChosen(current => { const next = new Set(current); const key = item.kind + "/" + item.name; next.has(key) ? next.delete(key) : next.add(key); return next; });
    const row = item => html`<label key=${item.name} className="ff-srow">
        <input type="checkbox" checked=${choosable(item) && chosen?.has(item.kind + "/" + item.name)} disabled=${!choosable(item)} onChange=${() => toggle(item)}/>
        <span className="ff-mono" title=${item.name}>${item.name}</span>${item.note && html`<span className="ff-chip">${t(item.note)}</span>`}
        <span className=${"ff-state ff-" + item.state} title=${item.state === "outdated" ? t("Differs from the sample of this version. Choose it to replace it; your copy is backed up first.") : undefined}>
            ${item.state === "new" ? t("new") : item.state === "current" ? t("current") : item.state === "outdated" ? t("outdated") : t("exists")}</span></label>`;
    const group = (kind, symbol, title, text, extra) => {
        const own = items.filter(i => i.kind === kind);
        return html`<div className="ff-sgroup"><div className="ff-sgroup-head">${icon(symbol, 14)}<b>${title}</b><span className="ff-chip ff-n">${own.length}</span></div>
            <p>${text}</p>${own.map(row)}${extra}</div>`;
    };
    return html`<${Card} symbol="package" title=${t("Samples")} end=${html`<span className="ff-chip">${t("for a first start")}</span>`}>
        <p className="ff-hint">${t("Copies to start from: they are yours afterwards, to change. A copy that differs from the sample of this version says outdated: it is replaced only when you choose it, after a backup.")}</p>
        <div className="ff-samples">
            ${group("preset", "bot", t("Agent presets"), t("Triage, plan, implement, review, publish and summarize, as the workflows use them."))}
            ${group("workflow", "workflow", t("Workflows"), t("Triage an issue, plan it, carry it out up to a merged pull request, review a pull request; the checks as a subflow."))}
            ${group("automation", "zap", t("Automation"), rich("Starts {flow} when an issue gets the label. Made off; you switch it on.", {flow: html`<span className="ff-mono">issue-triage</span>`}), html`
                ${target === "shared" && html`<${Field} label=${t("Project")}><${Select} value=${automationProject} change=${setAutomationProject}
                    options=${projects.map(p => ({value: p.id, label: p.name}))}/><//>`}
                <${Field} label=${t("Label")}><${InputGroup} className="ff-mono" value=${label} onChange=${e => setLabel(e.target.value.trim() || "factory")}/><//>`)}
        </div>
        <div className="ff-target"><span className="ff-hint">${t("Install to")}</span>
            <${SegmentedControl} small aria-label=${t("Install to")} value=${target} onValueChange=${setTarget}
                options=${[{value: "shared", label: t("Shared · every project")}, {value: "project", label: t("A project")}]}/>
            ${target === "project" && html`<div style=${{minWidth: 200}}><${Select} aria-label=${t("Install in project")} value=${project} change=${setProject} options=${projects.map(p => ({value: p.id, label: p.name}))}/></div>`}
            <span className="ff-grow"></span>
            <${Action} intent="primary" symbol="package" disabled=${busy || picked.length === 0} onClick=${install}
                text=${picked.length === 1 ? t("Install 1 sample") : picked.length > 0 ? t("Install {count} samples", {count: picked.length})
                    : items.some(choosable) ? t("Choose samples") : t("All samples are there")}/></div>
        <p className="ff-cli">${icon("terminal", 13)}${rich("Also with {command}, or {project}", {command: html`<code>alta factory samples install</code>`, project: html`<code>${"--project <project>"}</code>`})}</p>
        ${outcome && html`<div className="ff-result">
            <b>${t("Installed {count} samples", {count: outcome.installed.length})}</b> · <span className="ff-mono">${outcome.target.replace(/^\/(Users|home)\/[^/]+/, "~")}</span>
            ${outcome.kept.length > 0 && html`<p>${t("Kept as they are, since they exist: {names}.", {names: outcome.kept.map(i => i.name).join(", ")})}</p>`}
            ${outcome.backup && html`<p>${t("The copies it replaced are backed up in {folder}.", {folder: outcome.backup.replace(/^\/(Users|home)\/[^/]+/, "~")})}</p>`}
            ${outcome.automation && html`<p className="ff-warnline">${icon("info", 14)}${t("The automation is off: only you can switch it on, in the Automations tab of CodeAlta.")}</p>`}
        </div>`}<//>`;
}

function Runs({info, invoke, busy, openCanvas}) {
    const projects = info.service?.projects ?? [];
    const [days, setDays] = useState(null);
    const [cleaned, setCleaned] = useState(null);
    // Days are a whole number of 0 or more; anything else removes nothing.
    const count = days != null && /^\d+$/.test(days.trim()) ? Number(days.trim()) : null;
    const named = id => info.projects.find(p => p.id === id)?.name;
    return html`<${Card} symbol="list" title=${t("Runs of every project")}
        end=${html`<${Action} symbol="trash-2" disabled=${!info.connected} onClick=${() => { setCleaned(null); setDays("30"); }} text=${t("Clean up…")}/>`}>
        <p className="ff-hint">${t("A finished run goes after the days its workflow keeps runs, 30 when it says nothing; its worktree and the sessions of its agents go when it finishes.")}</p>
        ${days != null && html`<div className="ff-cleanup">${t("Remove the finished and cancelled runs of every project that ended more than")}
            <${InputGroup} type="number" min="0" className="ff-narrow" value=${days} onChange=${e => setDays(e.target.value)}/> ${t("days ago (0: all of them).")}
            <${Action} intent="danger" symbol="trash-2" disabled=${busy || count == null} onClick=${async () => {
                const result = await invoke("runs.clean", {days: count});
                if (result) { setDays(null); setCleaned(result); }
            }} text=${t("Remove")}/><${Action} variant="minimal" onClick=${() => setDays(null)} text=${t("Cancel")}/></div>`}
        ${cleaned && html`<p className="ff-hint-line" role="status">${icon("info", 14)}<span>${cleanupText(cleaned)}</span></p>`}
        ${projects.length === 0 ? html`<p className="ff-hint" style=${{marginTop: 8}}>${info.connected ? t("No runs yet") : t("The service is not running.")}</p>`
        : html`<table className="ff-table"><thead><tr><th>${t("Project")}</th><th className="ff-num">${t("At work")}</th><th className="ff-num">${t("Need you")}</th>
            <th className="ff-num">${t("Finished")}</th><th className="ff-num">${t("Cancelled")}</th><th>${t("Oldest")}</th><th></th></tr></thead><tbody>
            ${projects.map(p => html`<tr key=${p.project}><td className="ff-mono">${named(p.project) ?? p.directory.split(/[\\/]/).pop()}</td>
                <td className="ff-num">${p.running}</td><td className="ff-num">${p.needsYou}</td><td className="ff-num">${p.finished}</td><td className="ff-num">${p.cancelled}</td>
                <td>${day(p.oldest)}</td><td className="ff-end">${named(p.project) && html`<${Action} variant="minimal" symbol="arrow-right" onClick=${() => openCanvas(p.project)} text=${t("Open canvas")}/>`}</td></tr>`)}
            </tbody></table>`}<//>`;
}

function Profiles({info, invoke, busy}) {
    const models = useRpc("models.list", {});
    const catalog = useRpc("catalog", {});
    return html`<${Card} symbol="sliders-horizontal" title=${t("Model profiles")}>
        ${info.connected ? html`<${ModelProfilesEditor} models=${models.data ?? []} catalog=${catalog.data ?? []} invoke=${invoke} busy=${busy} changed=${() => models.reload()}/>`
            : html`<p className="ff-hint">${t("The service is not running.")}</p>`}<//>`;
}

function Skill({info}) {
    // The example is in the language of the window, shown and copied the same.
    const example = t("Build a Factory workflow for this project: triage an issue, implement it in a worktree, run our build and tests as quality gates, and open a pull request.");
    const [copied, setCopied] = useState(false);
    const copy = async () => { try { await navigator.clipboard.writeText(example); setCopied(true); setTimeout(() => setCopied(false), 1500); } catch { /* no clipboard here */ } };
    return html`<${Card} symbol="book-open" title=${t("Skill for agents")}
        end=${html`<${Tag} minimal round intent=${info.skill ? "success" : "warning"}>${info.skill ? t("available") : t("not found")}<//>`}>
        <div className="ff-skill"><div>
            <p className="ff-hint">${rich("The skill {skill} comes with the plugin. With it an agent builds and checks workflows, writes presets, adds automations, and starts and follows runs. Ask an agent in a session of a project, for example:", {skill: html`<span className="ff-mono">codealta-factory</span>`})}</p>
            <div className="ff-prompt">“${example}”</div></div>
            <${Action} symbol=${copied ? "check" : "copy"} onClick=${copy} text=${copied ? t("Copied") : t("Copy the example")}/></div><//>`;
}

export default function FactorySettings() {
    const alta = useAlta();
    useSyncExternalStore(watchLanguage, language);
    const info = useRpc("state", {});
    const [busy, setBusy] = useState(false);
    const [failure, setFailure] = useState(null);
    const [now, setNow] = useState(Date.now());
    const reload = useRef(null);
    reload.current = () => info.reload();
    useEffect(() => {
        const tick = setInterval(() => { setNow(Date.now()); reload.current(); }, 10000);
        let off = null;
        alta.rpc.subscribe("state.changed", () => reload.current()).then(stop => { off = stop; }, () => {});
        return () => { clearInterval(tick); off?.(); };
    }, []);
    const invoke = async (method, input = {}, refresh = true) => {
        setBusy(true);
        setFailure(null);
        const request = {...input, requestId: Date.now() + "-" + Math.random().toString(36).slice(2)};
        try {
            for (let attempt = 1; ; attempt++) {
                try {
                    const result = await alta.rpc.invoke(method, request, {signal: alta.closed});
                    if (refresh) reload.current();
                    return result;
                } catch (error) {
                    // Reloading the plugin can close this call. Never repeat an installation.
                    if (method === "updates.install" || error.code !== "connection_closed" || attempt === attempts) throw error;
                    await new Promise(resolve => setTimeout(resolve, 150 * attempt));
                }
            }
        } catch (error) {
            setFailure(method === "updates.install" && error.code === "connection_closed" ? t("The plugin disconnected. Check the installed version before retrying.")
                : error.code === "connection_closed" ? t("The connection was interrupted. Repeat the action if it did not happen.") : said(error.message));
            return null;
        } finally { setBusy(false); }
    };
    const data = info.data;
    return html`<div className="ff-app ff-settings"><style>${styles}</style>
        <div className="ff-settings-page">
            ${failure && html`<${Callout} compact intent="danger" role="alert" style=${{marginBottom: 12}}>${failure}<//>`}
            ${!data ? html`<p className="ff-hint">${t("Loading…")}</p>` : html`
                <${Service} info=${data} invoke=${invoke} busy=${busy} now=${now}/>
                <${Samples} info=${data} invoke=${invoke} busy=${busy}/>
                <${Runs} info=${data} invoke=${invoke} busy=${busy} openCanvas=${project => alta.host.openCanvas("factory", {projectId: project})}/>
                <${Profiles} info=${data} invoke=${invoke} busy=${busy}/>
                <${Skill} info=${data}/>`}
        </div></div>`;
}
