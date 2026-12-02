import {t} from "./i18n.js";
import {html} from "codealta";

function matches(graph,p) {
    if (p.scope === "workflow") return (graph.context ?? null) === p.before;
    const node = graph.nodes.find(n=>n.id===p.stepId);
    return node?.kind===p.kind && (node.kind!=="decision" || node.mode==="agent") && (node[p.field] ?? null)===p.before;
}

export function ProposalList({items,editor,busy,invoke}) {
    return html`<section className="fx-proposals">
        ${items.length===0 && html`<p>${t("No pending proposals.")}</p>`}
        ${items.map(p=>{
            const savedMatches = editor.version!=="missing" && matches(editor.remote || editor.base,p);
            const editorMatches = matches(editor.graph,p);
            return html`<article key=${p.id}>
                <h3>${p.scope==="workflow"?t("Workflow context"):p.field==="prompt"?t("Step prompt"):t("Step instructions")}</h3>
                <small>${t("Run “{task}” · Source step {stepId}", {task: p.task, stepId: p.stepId})}</small>
                <p>${p.reason}</p>
                <div><b>${t("Current text")}</b><pre>${p.before || "—"}</pre></div>
                <div><b>${t("Proposed text")}</b><pre>${p.after || "—"}</pre></div>
                ${!savedMatches ? html`<p className="fx-hint">${t("The target field in the saved draft has changed since the run.")}</p>` :
                    !editorMatches && html`<p className="fx-hint">${t("The target field has local edits. Reconcile them before accepting the proposal.")}</p>`}
                <div className="fx-proposal-actions"><button disabled=${busy || !savedMatches || !editorMatches || !!editor.conflicts} onClick=${()=>invoke("accept-proposal",{proposalId:p.id})}>${t("Accept for future runs")}</button>
                <button disabled=${busy} onClick=${()=>invoke("reject-proposal",{proposalId:p.id})}>${t("Reject")}</button></div>
            </article>`;
        })}
    </section>`;
}
