import {useEffect,useRef,useState} from "react";
import {html,useAlta} from "codealta";
import {t} from "./i18n.js";

function markdown(report) {
    const parts=["## "+t("Completion report")+" · "+report.title];
    for(const section of report.sections) {
        const lines=section.lines.length===1 ? section.lines[0] :
            section.lines.map(line=>"- "+line.replace(/\n/g,"\n  ")).join("\n");
        parts.push("### "+section.heading+"\n\n"+lines);
    }
    parts.push(t("_Prepared by [CodeAlta](https://codealta.io)._"));
    return parts.join("\n\n");
}

export function Report({id,locale}) {
    const alta=useAlta(), fallback=useRef(null);
    const [report,setReport]=useState(null), [error,setError]=useState("");
    const [copy,setCopy]=useState(""), [retry,setRetry]=useState(0);
    useEffect(()=>{
        let open=true;
        setError("");
        alta.rpc.invoke("factory.report",{id,locale},{signal:alta.closed})
            .then(value=>{if(open)setReport(value);})
            .catch(e=>{if(open&&!alta.closed.aborted)setError(e.message);});
        return ()=>{open=false;};
    },[id,locale,retry]);
    useEffect(()=>{if(copy==="manual") fallback.current?.select();},[copy]);
    if(error) return html`<p role="alert">${error}</p><button onClick=${()=>setRetry(n=>n+1)}>${t("Reload")}</button>`;
    if(!report) return html`<p role="status">${t("Loading report…")}</p>`;
    async function copyMarkdown() {
        try { await navigator.clipboard.writeText(markdown(report)); setCopy("ok"); }
        catch { setCopy("manual"); }
    }
    return html`<strong>${report.title}</strong>
        <button type="button" onClick=${copyMarkdown}>${t("Copy as Markdown")}</button>
        ${copy==="ok" && html`<small role="status">${t("Copied")}</small>`}
        ${copy==="manual" && html`<label>${t("Select and copy the report")}<textarea readOnly ref=${fallback} rows="5" value=${markdown(report)}/></label>`}
        ${report.sections.map((s,i)=>html`<section className="fx-report-section" key=${i}><h3>${s.heading}</h3>
            ${s.lines.length===1?html`<p>${s.lines[0]}</p>`:html`<ul>${s.lines.map((line,j)=>html`<li key=${j}>${line}</li>`)}</ul>`}
        </section>`)}`;
}
