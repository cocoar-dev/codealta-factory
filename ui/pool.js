import {t} from "./i18n.js";
import {html,Icon} from "codealta";
import {useState} from "react";

export function PoolEditor({node,profiles,change}) {
    const members=node.members || [];
    const free=profiles.filter(id=>!members.some(m=>m.profile===id));
    const [expanded,setExpanded]=useState(null);
    const review=node.reviewMode || (node.reviewProfile?"all":"off");
    return html`<section className="fx-pool-edit"><h3>${t("Specialists")}</h3>
        <p className="fx-hint">${t("The analysis step assigns only the packages needed for this task.")}</p>
        <label>${t("Add a profile")}<select value="" onChange=${e=>{
            const profile=e.target.value;
            if(profile && free.includes(profile)) {change({members:[...members,{profile,briefing:""}]});setExpanded(profile);}
        }}><option value="">${t("Choose a project profile")}</option>${free.map(p=>html`<option key=${p} value=${p}>${p}</option>`)}</select></label>
        ${members.map(m=>html`<div key=${m.profile} className="fx-member">
            <div className="fx-member-head"><button type="button" aria-expanded=${expanded===m.profile} onClick=${()=>setExpanded(expanded===m.profile?null:m.profile)}>
                <${Icon} name="user-round" size=${14}/>${m.profile}</button>
                <button type="button" aria-label=${t("Remove {profile}",{profile:m.profile})} onClick=${()=>change({members:members.filter(v=>v.profile!==m.profile)})}><${Icon} name="x" size=${14}/></button></div>
            ${expanded===m.profile && html`<label>${t("Briefing for this pool")}<textarea rows="3" value=${m.briefing || ""}
                onChange=${e=>change({members:members.map(v=>v.profile===m.profile?{...v,briefing:e.target.value}:v)})}/></label>`}
        </div>`)}
        <label className="fx-inline-check"><input type="checkbox" checked=${!!node.allowTemporary}
            onChange=${e=>change({allowTemporary:e.target.checked})}/>${t("Allow temporary specialists")}</label>
        <label>${t("Package review")}<select value=${review} onChange=${e=>change({reviewMode:e.target.value,reviewProfile:e.target.value==="off"?null:node.reviewProfile})}>
            <option value="off">${t("No review")}</option><option value="adaptive">${t("Adaptive per package")}</option><option value="all">${t("Review every package")}</option></select></label>
        ${review==="adaptive" && html`<p className="fx-hint">${t("Review all packages that write files, plus read-only packages flagged by the analysis.")}</p>`}
        ${review!=="off" && html`<label>${t("Reviewer profile")}<select value=${node.reviewProfile || ""} onChange=${e=>change({reviewProfile:e.target.value||null})}>
            <option value="">${t("Choose a reviewer profile")}</option>${profiles.map(p=>html`<option key=${p} value=${p}>${p}</option>`)}</select></label>`}
    </section>`;
}
const labels={queued:"Queued",worker:"In progress",reviewer:"In review",done:"Done",limit:"Rework limit",failed:"Failed",invalid:"Check result",blocked:"Blocked"};
export function PoolProgress({run,selected,openSession}) {
    const items=[...(run.poolResults||[]),...(run.pool?.items||[])].filter(i=>!selected||selected===i.node);
    if(!items.length) return null;
    return html`<section className="fx-history"><h3>${t("Work packages · {done}/{length}", {done: items.filter(i=>i.status==="done").length, length: items.length})}</h3>
        ${items.map((i,index)=>html`<details className="fx-event" key=${index}><summary>${i.package.id}<small>${t(labels[i.status])||i.status}</small></summary>
            <strong>${i.package.profile || i.package.specialty}</strong><p>${i.package.task}</p>
            <p>${t("Expected: {expected}", {expected: i.package.expected})}</p>
            ${i.package.dependsOn?.length>0 && html`<p>${t("Depends on: {dependencies}", {dependencies: i.package.dependsOn.join(", ")})}</p>`}
            ${i.summary && html`<p>${i.summary}</p>`}${i.reason && html`<p role="alert">${i.reason}</p>`}
            ${i.rework>0 && html`<p>${t("Rework rounds: {rework}", {rework: i.rework})}</p>`}
            ${i.retries>0 && html`<p>${t("Resumptions: {retries}", {retries: i.retries})}</p>`}
            ${i.worker && html`<button onClick=${()=>openSession(i.worker.session)}>${t("Specialist session")}</button>`}
            ${i.reviewer && html`<button onClick=${()=>openSession(i.reviewer.session)}>${t("Reviewer session")}</button>`}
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
