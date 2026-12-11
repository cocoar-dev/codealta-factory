// Insights: the counts of the runs of a workflow, as alta factory stats gives them, without a model. Where work goes
// back and what the agents said was wrong, how each block and check does, what people decide, and the same counts per
// version of the workflow.
import {t} from "./i18n.js";
import {useMemo, useState} from "react";
import {NonIdealState, Spinner} from "@blueprintjs/core";
import {html, useRpc} from "codealta";
import {Action, Select, icon, rich} from "./controls.js";
import {names} from "./catalog.js";
import {displayOf} from "./runs.js";
import {duration, endings, enough, groupName, money, nameOf, parts, percent, periods, pick, shareOf, spent, tokens, unplannedOf, usedTokens} from "./stats.js";

const Meter = ({share, cost}) => html`<span className=${"ff-meter" + (cost ? " ff-cost" : "")} aria-hidden="true"><i style=${{width: Math.round((share ?? 0) * 100) + "%"}}></i></span>`;

const faultNames = {work: "work", check: "check", environment: "environment"};
const Faults = ({faults}) => parts(faults).map(([fault, count]) => html`<span key=${fault} className=${"ff-chip ff-fault-" + fault}>${t(faultNames[fault] ?? fault)} <b>${count}</b></span>`);

const Box = ({title, hint, children}) => html`<section className="ff-ins-box"><h2>${title}${hint && html`<small>${hint}</small>`}</h2>${children}</section>`;

// What the agents said the problem was: their words, each with the block that said it, its run and its round. A click
// opens the run.
function Said({problems, open}) {
    if (!problems?.length) return null;
    return html`<details className="ff-ins-said"><summary>${problems.length === 1 ? t("1 sentence of the agents") : t("{count} sentences of the agents", {count: problems.length})}</summary>
        ${problems.map((said, index) => html`<button type="button" key=${index} title=${t("Open the run")} onClick=${() => open(said.run)}>${said.problem}
            <small> · ${said.saidBy} · ${t("run {id}", {id: said.run.slice(0, 6)})} · ${t("round {round}", {round: said.round})}</small></button>`)}</details>`;
}

// ask: opens a session in which an agent looks at the counts shown and at the runs behind them.
export function Insights({workflows, preferred, open, ask, busy}) {
    const [days, setDays] = useState(30);
    const [group, setGroup] = useState("");
    const [wanted, setWanted] = useState(preferred ?? null);
    const input = useMemo(() => ({days, group: group || null}), [days, group]);
    const stats = useRpc("stats", input);
    const counted = stats.data?.workflows ?? [];
    const shown = pick(counted, wanted);
    const label = address => displayOf(nameOf(address), workflows);

    const tools = html`<div className="ff-ins-tools">
        <label className="ff-tool">${t("Workflow")}<${Select} fill=${false} value=${shown?.workflow ?? ""} disabled=${counted.length === 0} change=${value => setWanted(nameOf(value))}
            options=${counted.length === 0 ? [{value: "", label: t("No runs")}] : counted.map(w => ({value: w.workflow, label: label(w.workflow) + " · " + w.counts.runs}))}/></label>
        <label className="ff-tool">${t("Period")}<${Select} fill=${false} value=${String(days)} change=${value => setDays(Number(value))}
            options=${periods.map(period => ({value: String(period), label: period === 0 ? t("All runs kept") : t("Last {count} days", {count: period})}))}/></label>
        <label className="ff-tool">${t("Runs")}<${Select} fill=${false} value=${group} change=${setGroup}
            options=${[{value: "", label: t("All")}, ...[...new Set([...(shown?.groups ?? []).map(g => g.group), ...(group ? [group] : [])])].map(key => ({value: key, label: groupName(key)}))]}/></label>
        <span className="ff-grow"></span>
        <${Action} variant="minimal" symbol="rotate-cw" onClick=${() => stats.reload()} text=${t("Count again")}/>
        <${Action} symbol="bot" disabled=${!shown || busy} onClick=${() => ask({name: nameOf(shown.workflow), days, group: group || null})} text=${t("Ask an agent…")}
            title=${t("Opens a session in which an agent reads these counts and the runs behind them, and says what it would change. Only then does it cost tokens.")}/></div>`;

    if (stats.data === undefined)
        return html`<div className="ff-ins">${tools}<div className="ff-runs-empty">${stats.error
            ? html`<${NonIdealState} icon=${icon("circle-x", 40)} description=${t("The runs could not be counted.")} action=${html`<${Action} symbol="rotate-cw" onClick=${() => stats.reload()} text=${t("Retry")}/>`}/>`
            : html`<${NonIdealState} icon=${html`<${Spinner} size=${28}/>`} description=${t("Loading…")}/>`}</div></div>`;
    if (!shown)
        return html`<div className="ff-ins">${tools}<div className="ff-runs-empty"><${NonIdealState} icon=${icon("chart-column", 40)}
            description=${group ? t("No run of this group in this period.") : t("No run in this period.")}
            action=${group ? html`<${Action} onClick=${() => setGroup("")} text=${t("Show all runs")}/>` : undefined}/></div></div>`;

    const counts = shown.counts;
    const waiting = Object.fromEntries((shown.decisions ?? []).map(d => [d.block, d]));
    const unplanned = unplannedOf(counts);
    const verdicts = counts.verdicts;
    return html`<div className="ff-ins">${tools}
        <div className="ff-tiles">
            <div className="ff-tile"><b>${counts.runs}</b><span>${t("Runs")}</span><small>${endings(counts.outcomes)}</small></div>
            <div className=${"ff-tile" + (counts.sentBack > 0 ? " ff-tile-warn" : "")}><b>${counts.sentBack}</b><span>${t("Sent back")}</span>
                <small>${t("in {some} of {all} runs", {some: counts.runsWithRework, all: counts.runs})}</small></div>
            <div className=${"ff-tile" + (unplanned > 0 ? " ff-tile-bad" : "")}><b>${unplanned}</b><span>${t("Unplanned")}</span>
                <small>${[["questions", "questions"], ["retries", "retries"], ["cancels", "cancels"], ["restarts", "restarts"], ["roundLimits", "round limits"]]
                    .filter(([key]) => counts.unplanned?.[key] > 0).map(([key, name]) => counts.unplanned[key] + " " + t(name)).join(" · ") || t("nothing a person had to do")}</small></div>
            <div className="ff-tile"><b>${counts.medianMinutes == null ? "–" : duration(counts.medianMinutes * 60)}</b><span>${t("Median run")}</span>
                <small>${counts.medianWaitedMinutes > 0 ? t("{time} waiting for a person", {time: duration(counts.medianWaitedMinutes * 60)}) : t("no waiting for a person")}</small></div>
            <div className="ff-tile"><b>${spent(counts.usage) ?? "–"}</b><span>${t("Cost")}</span>
                <small>${!counts.usage ? t("not recorded for these runs")
                    : counts.usage.cost != null ? t("{each} a run · {tokens} tokens", {each: money(counts.usage.cost / counts.runs, counts.usage.costUnit), tokens: tokens(usedTokens(counts.usage))})
                    : t("the provider reports no cost")}</small></div>
            ${verdicts && html`<div className="ff-tile ff-tile-ok"><b>${verdicts.good ?? 0} / ${verdicts.bad ?? 0}</b><span>${t("Good / bad")}</span>
                <small>${t("verdicts on {some} of {all} runs", {some: Object.values(verdicts).reduce((sum, n) => sum + n, 0), all: counts.runs})}</small></div>`}
        </div>

        <${Box} title=${t("Where work goes back")} hint=${shown.rework.length === 0 ? null : t("the block that sent it, and where it went")}>
            ${shown.rework.length === 0 ? html`<p className="ff-ins-none">${t("No block sent work back in these runs.")}</p>` : html`<table className="ff-table">
                <thead><tr><th>${t("Way back")}</th><th className="ff-num">${t("Times")}</th><th>${t("In runs")}</th><th>${t("Where the fault lay")}</th><th>${t("What was wrong")}</th></tr></thead>
                <tbody>${shown.rework.map(back => html`<tr key=${back.from + "|" + back.port + "|" + back.to}>
                    <td className="ff-ins-way">${back.from} <i>· ${back.port}</i> → ${back.to}</td>
                    <td className="ff-num">${back.rounds}</td>
                    <td className="ff-nowrap"><${Meter} share=${back.runs / counts.runs}/>${t("{some} of {all}", {some: back.runs, all: counts.runs})}</td>
                    <td>${back.faults ? html`<${Faults} faults=${back.faults}/>` : html`<span className="ff-hint">${t("not said")}</span>`}</td>
                    <td>${parts(back.failedChecks).map(([check, count]) => html`<span key=${check} className="ff-chip">${check} <b>${count}</b></span>`)}
                        <${Said} problems=${back.problems} open=${open}/>
                        ${!back.failedChecks && !back.problems?.length && html`<span className="ff-hint">${t("The runs say; open one of them.")}</span>`}</td></tr>`)}</tbody></table>`}
        <//>

        <${Box} title=${t("Blocks")} hint=${t("how each step does")}>
            <table className="ff-table">
                <thead><tr><th>${t("Block")}</th><th className="ff-num">${t("Runs")}</th><th>${t("First pass")}</th><th className="ff-num">${t("Median")}</th>
                    <th className="ff-num">${t("Questions")}</th><th>${t("Share of cost")}</th><th>${t("Model")}</th></tr></thead>
                <tbody>${shown.blocks.map(block => {
                    const share = shareOf(block.usage, counts.usage);
                    const waited = waiting[block.block]?.medianWaitedMinutes;
                    return html`<tr key=${block.block}>
                        <td><b>${block.block}</b> <span className="ff-hint">${t(names[block.type] ?? "Block")}</span></td>
                        <td className="ff-num">${block.runs}</td>
                        <td className="ff-nowrap"><${Meter} share=${block.firstPass}/>${percent(block.firstPass)}</td>
                        <td className="ff-num">${block.type === "wait" ? waited == null ? "–" : html`${duration(waited * 60)} <span className="ff-hint">${t("waiting")}</span>` : duration(block.medianSeconds)}</td>
                        <td className="ff-num">${block.usage || block.questions > 0 ? block.questions : "–"}</td>
                        <td className="ff-nowrap">${block.usage ? html`<${Meter} cost share=${share}/>${spent(block.usage)}` : html`<span className="ff-hint">${t("no model")}</span>`}</td>
                        <td className="ff-mono">${Object.keys(block.usage?.models ?? {}).join(" · ") || "–"}</td></tr>`;
                })}</tbody></table>
        <//>

        <div className="ff-ins-two">
            <${Box} title=${t("Checks")} hint=${t("of the Quality gates")}>
                ${shown.checks.length === 0 ? html`<p className="ff-ins-none">${t("These runs ran no Quality gates.")}</p>` : html`<table className="ff-table">
                    <thead><tr><th>${t("Check")}</th><th className="ff-num">${t("Ran")}</th><th className="ff-num">${t("Failed")}</th><th className="ff-num">${t("In round 1")}</th><th className="ff-num">${t("Median")}</th></tr></thead>
                    <tbody>${shown.checks.map(check => html`<tr key=${check.block + "|" + check.check}>
                        <td><b>${check.check}</b>${shown.checks.some(other => other.check === check.check && other.block !== check.block) && html` <span className="ff-hint">${check.block}</span>`}</td>
                        <td className="ff-num">${check.ran}</td><td className=${"ff-num" + (check.failed > 0 ? " ff-bad" : "")}>${check.failed}</td>
                        <td className="ff-num">${check.failedInFirstRound}</td><td className="ff-num">${duration(check.medianSeconds)}</td></tr>`)}</tbody></table>`}
            <//>
            <${Box} title=${t("Decisions")} hint=${t("at the wait blocks")}>
                ${shown.decisions.length === 0 ? html`<p className="ff-ins-none">${t("Nobody decided at a wait block in these runs.")}</p>` : html`<table className="ff-table">
                    <thead><tr><th>${t("Block")}</th><th>${t("Chosen")}</th><th>${t("By")}</th><th className="ff-num">${t("Waited")}</th></tr></thead>
                    <tbody>${shown.decisions.map(decision => html`<tr key=${decision.block}>
                        <td><b>${decision.block}</b></td>
                        <td>${parts(decision.ports).map(([port, count]) => html`<span key=${port} className="ff-chip">${port} <b>${count}</b></span>`)}
                            <div className="ff-ins-row">${decision.latestInARow >= 3 && html`<span className="ff-chip ff-chip-warn">${t("{port} {count} times in a row", {port: decision.latest, count: decision.latestInARow})}</span>`}
                                ${decision.withNote > 0 && html`<span className="ff-hint">${t("{count} with a note", {count: decision.withNote})}</span>`}</div></td>
                        <td>${parts(decision.by).map(([who, count]) => html`<div key=${who} className="ff-nowrap">${t({canvas: "in the canvas", alta: "alta command", agent: "an agent", unknown: "not recorded"}[who] ?? "someone else")} <b>${count}</b></div>`)}</td>
                        <td className="ff-num">${decision.medianWaitedMinutes == null ? "–" : duration(decision.medianWaitedMinutes * 60)}</td></tr>`)}</tbody></table>`}
            <//>
        </div>

        <${Box} title=${t("Versions of the workflow")} hint=${t("the same counts before and after a change")}>
            <table className="ff-table">
                <thead><tr><th>${t("Version")}</th><th>${t("First run")}</th><th className="ff-num">${t("Runs")}</th><th className="ff-num">${t("Sent back / run")}</th>
                    <th className="ff-num">${t("Unplanned / run")}</th><th className="ff-num">${t("Cost / run")}</th><th></th></tr></thead>
                <tbody>${shown.versions.map(version => {
                    const of = version.counts;
                    return html`<tr key=${version.fingerprint} className=${of.runs < enough ? "ff-ins-few" : ""}>
                        <td className="ff-mono">${version.fingerprint.slice(0, 8)}</td><td>${of.first}</td><td className="ff-num">${of.runs}</td>
                        <td className="ff-num">${of.sentBackPerRun.toFixed(2)}</td><td className="ff-num">${(unplannedOf(of) / of.runs).toFixed(2)}</td>
                        <td className="ff-num">${of.usage?.cost != null ? money(of.usage.cost / of.runs, of.usage.costUnit) : of.usage ? tokens(Math.round(usedTokens(of.usage) / of.runs)) : "–"}</td>
                        <td>${of.runs < enough && html`<span className="ff-chip">${t("too few runs to compare")}</span>`}</td></tr>`;
                })}</tbody></table>
        <//>
        <p className="ff-ins-foot">${rich("Counted from {count} runs, without a model. The sentences are the words of the agents, from the runs that are still kept; with few runs, or runs on different kinds of task, a count is a place to look and not a proof.",
            {count: html`<b>${counts.runs}</b>`})}</p>
    </div>`;
}
