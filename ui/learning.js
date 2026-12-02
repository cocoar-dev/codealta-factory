import {html} from "codealta";

function matches(graph,p) {
    if (p.scope === "workflow") return (graph.context ?? null) === p.before;
    const node = graph.nodes.find(n=>n.id===p.stepId);
    return node?.kind===p.kind && (node.kind!=="decision" || node.mode==="agent") && (node[p.field] ?? null)===p.before;
}

export function ProposalList({items,editor,busy,invoke}) {
    return html`<section className="fx-proposals">
        ${items.length===0 && html`<p>Keine offenen Vorschläge.</p>`}
        ${items.map(p=>{
            const savedMatches = editor.version!=="missing" && matches(editor.remote || editor.base,p);
            const editorMatches = matches(editor.graph,p);
            return html`<article key=${p.id}>
                <h3>${p.scope==="workflow"?"Workflow-Kontext":p.field==="prompt"?"Schritt-Prompt":"Schrittanweisungen"}</h3>
                <small>Lauf „${p.task}“ · Quellschritt ${p.stepId}</small>
                <p>${p.reason}</p>
                <div><b>Bisher</b><pre>${p.before || "—"}</pre></div>
                <div><b>Vorschlag</b><pre>${p.after || "—"}</pre></div>
                ${!savedMatches ? html`<p className="fx-hint">Das Zielfeld im gespeicherten Entwurf stimmt nicht mehr mit dem Lauf überein.</p>` :
                    !editorMatches && html`<p className="fx-hint">Im Editor liegen Änderungen am Zielfeld vor. Gleiche sie vor der Übernahme ab.</p>`}
                <div className="fx-proposal-actions"><button disabled=${busy || !savedMatches || !editorMatches || !!editor.conflicts} onClick=${()=>invoke("accept-proposal",{proposalId:p.id})}>Für künftige Läufe übernehmen</button>
                <button disabled=${busy} onClick=${()=>invoke("reject-proposal",{proposalId:p.id})}>Ablehnen</button></div>
            </article>`;
        })}
    </section>`;
}
