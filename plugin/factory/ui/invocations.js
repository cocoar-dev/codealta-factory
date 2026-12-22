import {useEffect, useMemo, useRef, useState} from "react";
import {Callout, TextArea} from "@blueprintjs/core";
import {Markdown, html, useRpc} from "codealta";
import {Action} from "./controls.js";
import {said, t} from "./i18n.js";
import {duration, spent} from "./stats.js";
import {StateTag} from "./catalog.js";
import {ChecksResult, Output, PlainOutput} from "./step-output.js";
import {checksOf, commandOf} from "./outputs.js";
import {asksOnCard} from "./runs.js";

export function attemptName(invocation) {
    return t("{block} · round {round} · attempt {attempt}", {
        block: invocation.block, round: invocation.round + 1, attempt: invocation.attempt + 1
    });
}

export function measureLine(measure, usage = measure?.usage) {
    if (!measure) return "";
    return [t("{time} elapsed", {time: duration(measure.seconds)}),
        measure.humanWaitSeconds > 0 ? t("{time} waiting for a person", {time: duration(measure.humanWaitSeconds)}) : "",
        measure.lockWaitSeconds > 0 ? t("{time} waiting for a lock", {time: duration(measure.lockWaitSeconds)}) : "",
        spent(usage)].filter(Boolean).join(" · ");
}

// New-format runs have real invocation identities. Never infer one from a dotted block id.
export function Attempts({attempts, open}) {
    return (attempts ?? []).map(attempt => html`<${Action} key=${attempt.id} variant="minimal" symbol=${attempt.needsInput ? "circle-help" : "workflow"}
        onClick=${() => open(attempt.id)} text=${attemptName(attempt)} title=${attempt.needsInput ? t("Needs input") : t("Open invocation")}/>`);
}

export function MergeReviews({items, review, busy}) {
    if (!items?.length) return null;
    return html`<${Callout} compact title=${t("Uncertain merges")}>
        ${items.map(item => html`<div key=${item.call}>
            <code>${item.command.join(" ")}</code>
            <div className="ff-actions">
                <${Action} disabled=${busy} text=${t("Verify merged")} onClick=${() => review(item.call, true)}/>
                <${Action} disabled=${busy} text=${t("Verify not applied")} onClick=${() => review(item.call, false)}/>
            </div>
        </div>`)}
    <//>`;
}

export function InvocationPanel({run, invocation, open, back, invoke, busy, openSession}) {
    const runId = run.id;
    const target = useMemo(() => ({runId, invocation}), [runId, invocation]);
    const detail = useRpc("runs.invocation", target);
    const last = useRef(run);
    useEffect(() => {
        if (last.current !== run) { last.current = run; detail.reload(); }
    }, [run]);
    const [review, setReview] = useState(null);
    const [replies, setReplies] = useState({});
    const data = detail.data;
    const scope = data?.invocation;
    const keyOf = ({block, generation}) => block.block + "/" + block.round + "/" + generation;
    const stepOf = ({block, generation}) => ({invocation, block: block.block, round: block.round, attempt: scope.attempt, generation});
    const act = async (method, input) => {
        const result = await invoke(method, {...target, ...input});
        detail.reload();
        return result;
    };
    const preview = async step => {
        const result = await invoke("runs.invocation.retry.preview", {...target, step}, false);
        if (result) setReview({step, ...result});
    };
    const stopping = review?.endedAt != null;
    const definition = scope && data.definition ? JSON.parse(data.definition) : null;
    return html`<aside className="ff-panel ff-run-panel" data-invocation=${invocation}>
        <div className="ff-actions">
            <${Action} symbol="arrow-left" variant="minimal" onClick=${back} text=${t("Back")}/>
            <${Action} symbol="rotate-cw" variant="minimal" onClick=${() => detail.reload()} text=${t("Reload")}/>
        </div>
        ${!scope ? html`<p className="ff-hint">${t(detail.error ? "Could not read the invocation." : "Loading…")}</p>` : html`
            <h3>${attemptName(scope)}</h3>
            <p><${StateTag} status=${scope.needsInput ? "asking" : scope.status}/> ${scope.needsInput && t("Needs input")}</p>
            <p className="ff-hint">${measureLine(scope.measure)}</p>
            <${MergeReviews} items=${data.uncertainMerges} busy=${busy}
                review=${(mergeCall, mergeApplied) => act("runs.merge.review", {mergeCall, mergeApplied})}/>
            <div className="ff-actions">
                ${scope.status === "blocked" && scope.stopState === "confirmed" && html`<${Action} disabled=${busy} onClick=${() => preview(null)} text=${t("Preview invocation retry")}/>`}
                ${scope.stopState === "uncertain" && html`<${Action} disabled=${busy} text=${t("Preview stop review")}
                    onClick=${async () => { const result = await invoke("runs.stop.preview", target, false); if (result) setReview(result); }}/>`}
            </div>
            ${review && html`<${Callout} compact title=${t(stopping ? "Stop review" : "Retry preview")}>
                ${stopping && review.unsettledChildren.length > 0 ? html`<p>${t("Review unfinished child stops first.")}</p>` : null}
                <ul>${(stopping ? review.openCalls : review.effects).map(effect => html`<li key=${effect}><code>${effect}</code></li>`)}</ul>
                <div className="ff-actions">
                    <${Action} disabled=${busy || stopping && review.unsettledChildren.length > 0}
                        text=${t(stopping ? "Review in CodeAlta" : "Confirm retry")}
                        onClick=${async () => { if (await act(stopping ? "runs.stop.review" : "runs.invocation.retry",
                            stopping ? {} : {step: review.step, confirmation: review.confirmation})) setReview(null); }}/>
                    <${Action} variant="minimal" onClick=${() => setReview(null)} text=${t("Close")}/>
                </div>
            <//>`}
            ${data.steps.map(entry => {
                const {block, outputShortened} = entry;
                const key = keyOf(entry);
                const childAttempts = data.children.filter(child => child.block === block.block && child.round === block.round);
                const step = stepOf(entry);
                const spec = definition?.blocks?.find(b => b.id === block.block);
                const ports = spec?.ports ?? [];
                const checks = checksOf(block.output, spec?.type);
                return html`<section className="alta-card bp6-card ff-step" key=${key}>
                    <header><b>${block.block}</b> <${StateTag} status=${childAttempts.some(i => i.needsInput) ? "asking" : block.status}>
                        ${block.port ? " → " + block.port : ""}<//></header>
                    <p className="ff-hint">${t("Round {round}", {round: block.round + 1})} ${measureLine(block.invocation, block.usage)}</p>
                    ${block.reason && html`<p className="ff-reason">${said(block.reason)}</p>`}
                    ${block.question && html`<div className="ff-md"><${Markdown} source=${block.question}/></div>`}
                    ${checks ? html`<${ChecksResult} result=${checks} shortened=${outputShortened}/>`
                        : block.output && html`<details><summary>${t("Output")}</summary>
                            ${spec?.type === "command" && commandOf(block.output)
                                ? html`<${Output} text=${block.output} shortened=${outputShortened} type=${spec.type}/>`
                                : html`<${PlainOutput} text=${block.output}/>
                                    ${outputShortened && html`<p className="ff-hint">${t("The output is shortened.")}</p>`}`}</details>`}
                    <div className="ff-actions">
                        <${Attempts} attempts=${childAttempts} open=${open}/>
                        ${block.session && html`<${Action} variant="minimal" symbol="message-square" onClick=${() => openSession(block.session)} text=${t("Open session")}/>`}
                        ${scope.status === "running" && block.status === "waiting" && ports.map(port =>
                            html`<${Action} key=${port} disabled=${busy} onClick=${() => act("runs.invocation.decide", {step, port})} text=${port}/>`)}
                        ${scope.status === "blocked" && scope.stopState === "confirmed" && block.status === "failed" && childAttempts.length === 0 &&
                            (spec?.type !== "flow" || block.notRun) &&
                            html`<${Action} disabled=${busy} onClick=${() => preview(step)} text=${t("Preview block retry")}/>`}
                    </div>
                    ${scope.status === "running" && block.status === "asking" && block.session && !asksOnCard(block) && html`
                        <${TextArea} fill value=${replies[key] ?? ""} placeholder=${t("Answer")}
                            onChange=${event => setReplies({...replies, [key]: event.target.value})}/>
                        <div className="ff-actions">
                            <${Action} disabled=${busy || !replies[key]?.trim()} text=${t("Answer")} onClick=${async () => {
                                if (await act("runs.invocation.answer", {step, answer: replies[key]})) setReplies({...replies, [key]: ""});
                            }}/>
                            <${Action} disabled=${busy} variant="minimal" text=${t("Review uncertain answer")}
                                onClick=${() => act("runs.invocation.answer.review", {step})}/>
                        </div>`}
                </section>`;
            })}
        `}
    </aside>`;
}
