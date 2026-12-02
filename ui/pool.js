import {html,Icon} from "codealta";
import {useState} from "react";

export function PoolEditor({node,profiles,change}) {
    const members=node.members || [];
    const free=profiles.filter(id=>!members.some(m=>m.profile===id));
    const [expanded,setExpanded]=useState(null);
    const review=node.reviewMode || (node.reviewProfile?"all":"off");
    return html`<section className="fx-pool-edit"><h3>Spezialisten</h3>
        <p className="fx-hint">Die Analyse vergibt nur die benötigten Pakete.</p>
        <label>Profil hinzufügen<select value="" onChange=${e=>{
            const profile=e.target.value;
            if(profile && free.includes(profile)) {change({members:[...members,{profile,briefing:""}]});setExpanded(profile);}
        }}><option value="">Projektprofil auswählen</option>${free.map(p=>html`<option key=${p} value=${p}>${p}</option>`)}</select></label>
        ${members.map(m=>html`<div key=${m.profile} className="fx-member">
            <div className="fx-member-head"><button type="button" aria-expanded=${expanded===m.profile} onClick=${()=>setExpanded(expanded===m.profile?null:m.profile)}>
                <${Icon} name="user-round" size=${14}/>${m.profile}</button>
                <button type="button" aria-label=${m.profile+" entfernen"} onClick=${()=>change({members:members.filter(v=>v.profile!==m.profile)})}><${Icon} name="x" size=${14}/></button></div>
            ${expanded===m.profile && html`<label>Briefing in diesem Pool<textarea rows="3" value=${m.briefing || ""}
                onChange=${e=>change({members:members.map(v=>v.profile===m.profile?{...v,briefing:e.target.value}:v)})}/></label>`}
        </div>`)}
        <label className="fx-inline-check"><input type="checkbox" checked=${!!node.allowTemporary}
            onChange=${e=>change({allowTemporary:e.target.checked})}/>Temporäre Spezialisten erlauben</label>
        <label>Paket-Review<select value=${review} onChange=${e=>change({reviewMode:e.target.value,reviewProfile:e.target.value==="off"?null:node.reviewProfile})}>
            <option value="off">Ohne Review</option><option value="adaptive">Adaptiv nach Paket</option><option value="all">Jedes Paket prüfen</option></select></label>
        ${review==="adaptive" && html`<p className="fx-hint">Alle Schreibpakete und von der Analyse markierte Lesepakete werden geprüft.</p>`}
        ${review!=="off" && html`<label>Reviewprofil<select value=${node.reviewProfile || ""} onChange=${e=>change({reviewProfile:e.target.value||null})}>
            <option value="">Reviewprofil auswählen</option>${profiles.map(p=>html`<option key=${p} value=${p}>${p}</option>`)}</select></label>`}
    </section>`;
}
const labels={queued:"Wartet",worker:"In Arbeit",reviewer:"Im Review",done:"Erledigt",limit:"Nacharbeitslimit",failed:"Fehlgeschlagen",invalid:"Ergebnis prüfen",blocked:"Blockiert"};
export function PoolProgress({run,selected,openSession}) {
    const items=[...(run.poolResults||[]),...(run.pool?.items||[])].filter(i=>!selected||selected===i.node);
    if(!items.length) return null;
    return html`<section className="fx-history"><h3>Arbeitspakete · ${items.filter(i=>i.status==="done").length}/${items.length}</h3>
        ${items.map((i,index)=>html`<details className="fx-event" key=${index}><summary>${i.package.id}<small>${labels[i.status]||i.status}</small></summary>
            <strong>${i.package.profile || i.package.specialty}</strong><p>${i.package.task}</p>
            <p>Erwartet: ${i.package.expected}</p>
            ${i.package.dependsOn?.length>0 && html`<p>Nach: ${i.package.dependsOn.join(", ")}</p>`}
            ${i.summary && html`<p>${i.summary}</p>`}${i.reason && html`<p role="alert">${i.reason}</p>`}
            ${i.rework>0 && html`<p>Nacharbeitsrunden: ${i.rework}</p>`}
            ${i.retries>0 && html`<p>Wiederaufnahmen: ${i.retries}</p>`}
            ${i.worker && html`<button onClick=${()=>openSession(i.worker.session)}>Spezialisten-Session</button>`}
            ${i.reviewer && html`<button onClick=${()=>openSession(i.reviewer.session)}>Review-Session</button>`}
        </details>`)}
    </section>`;
}

export function checkBeforePool(graph) {
    const queue=graph.nodes.filter(n=>n.kind==="start").map(n=>n.id), seen=new Set();
    while(queue.length) {
        const id=queue.pop();
        if(seen.has(id)) continue;
        seen.add(id);
        const node=graph.nodes.find(n=>n.id===id);
        if(node?.kind==="check") return true;
        if(node?.kind!=="pool") for(const e of graph.edges) if(e.from===id) queue.push(e.to);
    }
    return false;
}
