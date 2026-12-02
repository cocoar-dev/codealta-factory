import {useEffect, useRef, useState} from "react";
import {html, useAlta} from "codealta";

const tiers = ["quick","standard","complex"];
const efforts = ["minimal","low","medium","high","xhigh","max","none"];
const newPreset = {id:null,revision:0,name:"",model:null,tier:null,reasoning:null};

export function useModelProfiles(alta,workflow) {
    const [items,setItems] = useState([]);
    const [error,setError] = useState("");
    const version = useRef(0), pending = useRef(null);
    function replace(rows) {
        if (!Array.isArray(rows)) throw new Error("Ungültige Antwort für Modellprofile.");
        version.current++;
        pending.current=null;
        setItems(rows);
        setError("");
    }
    function reload() {
        if (pending.current) return pending.current;
        const request=++version.current;
        pending.current=alta.rpc.invoke("factory.model-profiles",{workflow},{signal:alta.closed})
            .then(rows=>{if(request===version.current) replace(rows);})
            .catch(e=>{if(request===version.current && !alta.closed.aborted) setError(e.message);})
            .finally(()=>{if(request===version.current) pending.current=null;});
        return pending.current;
    }
    async function mutate(action,input) {
        try {
            const rows=await alta.rpc.invoke("factory."+action,{workflow,...input},{signal:alta.closed});
            replace(rows);
            return rows;
        } catch(e) {
            version.current++;
            pending.current=null;
            if (!alta.closed.aborted) await reload();
            throw e;
        }
    }
    return {workflow,items,error,version,replace,reload,mutate};
}

function ProfileSelect({store,id,label,emptyLabel,explicit,change,disabled}) {
    useEffect(()=>{void store.reload();},[]);
    const missing=id && !store.items.some(p=>p.id===id);
    const value=explicit ? "explicit" : id ? "id:"+id : "";
    return html`<label>${label}<select value=${value} disabled=${disabled}
        onFocus=${store.reload} onPointerDown=${store.reload}
        onKeyDown=${e=>{if([" ","Enter","ArrowDown","ArrowUp","F4"].includes(e.key)) void store.reload();}}
        onChange=${e=>change(e.target.value)}>
        <option value="">${emptyLabel}</option>
        ${explicit!==undefined && html`<option value="explicit">Modell oder Tier direkt wählen</option>`}
        ${missing && html`<option value=${"id:"+id} disabled>Fehlendes Modellprofil · ${id}</option>`}
        ${store.items.map(p=>html`<option key=${p.id} value=${"id:"+p.id}>${p.name}</option>`)}
        </select></label>
        ${store.error && html`<p role="alert">Modellprofile konnten nicht geladen werden. ${store.error}</p>`}`;
}

function ModelFields({workflow,value,change,withReasoning=false}) {
    const alta=useAlta();
    const [catalog,setCatalog]=useState(null), [error,setError]=useState(""), [refresh,setRefresh]=useState(0);
    useEffect(()=>{
        let open=true;
        setError("");
        setCatalog(null);
        alta.rpc.invoke("factory.model-catalog",{workflow},{signal:alta.closed}).then(rows=>{
            if(open) setCatalog(rows);
        }).catch(e=>{if(open && !alta.closed.aborted) setError(e.message || "Modellkatalog nicht verfügbar.");});
        return ()=>{open=false;};
    },[workflow,refresh]);

    // Old direct selections use the host's provider:model@effort wire format.
    const ref=value.model || "";
    const at=withReasoning ? -1 : ref.lastIndexOf("@");
    const model=at<0 ? ref : ref.slice(0,at);
    const reasoning=withReasoning ? value.reasoning || "" : at<0 ? "" : ref.slice(at+1);
    const byProvider=new Map();
    for(const entry of catalog || []) {
        const provider=entry.model.split(":",1)[0];
        if(!byProvider.has(provider)) byProvider.set(provider,[]);
        byProvider.get(provider).push(entry);
    }
    const selected=catalog?.find(row=>row.model===model);
    const available=value.tier ? efforts : selected?.efforts || [];
    function chooseModel(next) {
        const supported=catalog?.find(row=>row.model===next)?.efforts || [];
        const keep=supported.includes(reasoning) ? reasoning : "";
        change(withReasoning ? {model:next||null,tier:null,reasoning:keep||null}
            : {model:next ? next+(keep?"@"+keep:"") : null,tier:null});
    }
    function chooseEffort(next) {
        change(withReasoning ? {reasoning:next||null} : {model:model+(next?"@"+next:"")});
    }
    return html`<label>Modell<select value=${model} disabled=${!catalog?.length}
            onChange=${e=>chooseModel(e.target.value)}>
            <option value="">${error?"Modellkatalog nicht verfügbar":catalog===null?"Modelle werden geladen …":catalog.length?"Modell auswählen":"Keine Modelle verfügbar"}</option>
            ${model && !selected && html`<option value=${model} disabled>${model}${catalog?" · nicht im Katalog":""}</option>`}
            ${[...byProvider].map(([provider,rows])=>html`<optgroup key=${provider} label=${provider}>
                ${rows.map(row=>html`<option key=${row.model} value=${row.model}>${row.name || row.model.slice(provider.length+1)}</option>`)}
            </optgroup>`)}
        </select></label>
        ${(error || catalog?.length===0 || catalog && model && !selected) && html`
            <p className="fx-hint">${error || (model?"Das gespeicherte Modell fehlt im aktuellen Hostkatalog.":"Der Host meldet keine Modelle.")}</p>
            <button type="button" onClick=${()=>setRefresh(v=>v+1)}>Modellkatalog neu laden</button>`}
        <label>Modell-Tier<select value=${value.tier||""}
            onChange=${e=>change({tier:e.target.value||null,...(e.target.value?{model:null}:{})})}>
            <option value="">Kein Tier</option>
            ${tiers.map(t=>html`<option key=${t} value=${t}>${t}</option>`)}</select></label>
        ${(withReasoning || model) && html`<label>Reasoning<select value=${reasoning} disabled=${!available.length && !reasoning}
            onChange=${e=>chooseEffort(e.target.value)}>
            <option value="">Host-Standard</option>
            ${reasoning && !available.includes(reasoning) && html`<option value=${reasoning} disabled>${reasoning} · gespeichert</option>`}
            ${available.map(e=>html`<option key=${e} value=${e}>${e}</option>`)}</select></label>`}`;

}

export function ModelSelection({store,node,defaultId,change,manage}) {
    const [enterLiteral,setEnterLiteral]=useState(false);
    const inherited=defaultId ? store.items.find(p=>p.id===defaultId)?.name || "Fehlendes Modellprofil · "+defaultId : "Projekteinstellung";
    const explicit=!!node && !node.modelProfileId && (enterLiteral || !!node.model || !!node.tier);
    function select(value) {
        const id=value.startsWith("id:") ? value.slice(3) : null;
        if(!node) return change({defaultModelProfileId:id});
        setEnterLiteral(value==="explicit");
        if(value==="explicit") change({modelProfileId:null});
        else change({modelProfileId:id,model:null,tier:null});
    }
    return html`<${ProfileSelect} store=${store} label=${node?"Modellwahl des Bausteins":"Modellstandard des Workflows"}
        id=${node?node.modelProfileId:defaultId} emptyLabel=${node?"Vom Workflow erben · "+inherited:"Projekteinstellung verwenden"}
        explicit=${node?explicit:undefined} change=${select}/>
        ${explicit && html`<${ModelFields} workflow=${store.workflow} value=${node} change=${change}/>
            ${!node.model && !node.tier && html`<p className="fx-hint">Ohne Angabe gilt der Workflow-Standard · ${inherited}</p>`}`}
        <button type="button" onClick=${manage}>Modellprofile verwalten</button>`;
}

export function ModelProfileManager({store,back}) {
    const [draft,setDraft]=useState(newPreset);
    const [busy,setBusy]=useState(false), [error,setError]=useState(""), [status,setStatus]=useState("");
    const [confirmDelete,setConfirmDelete]=useState(false);
    const current=store.items.find(p=>p.id===draft.id);
    const stale=!!draft.id && draft.revision!==current?.revision;
    const model=draft.model?.trim() || null, name=draft.name.trim();
    const invalidModel=model && !/^[^\s@:]+:[^\s@]+$/.test(model);
    function edit(row) {
        setDraft(row ? {...newPreset,...row} : newPreset);
        setError(""); setStatus(""); setConfirmDelete(false);
    }
    function patch(fields) {
        setDraft(prev=>({...prev,...fields}));
        setStatus(""); setConfirmDelete(false);
    }
    async function submit(deleting) {
        if(busy || stale) return;
        setBusy(true); setError(""); setStatus("");
        try {
            const {id,revision,tier,reasoning}=draft;
            if(deleting) {
                await store.mutate("model-profile-delete",{id,revision});
                edit(null);
                setStatus("Modellprofil gelöscht.");
            } else {
                const rows=await store.mutate("model-profile-save",{preset:{id,revision,name,model,tier,reasoning}});
                edit(rows.find(p=>id ? p.id===id : p.name===name));
                setStatus("Modellprofil gespeichert.");
            }
        } catch(e) {setError(e.message);}
        finally {setBusy(false);setConfirmDelete(false);}
    }
    return html`<p className="fx-hint">Diese Modellprofile gelten für alle deine Projekte.</p>
        <${ProfileSelect} store=${store} id=${draft.id} label="Modellprofil bearbeiten" emptyLabel="Neues Modellprofil"
            change=${v=>edit(store.items.find(p=>"id:"+p.id===v))} disabled=${busy}/>
        <fieldset className="fx-preset-fields" disabled=${busy}>
            <label>Name<input value=${draft.name} onChange=${e=>patch({name:e.target.value})}/></label>
            <${ModelFields} workflow=${store.workflow} value=${draft} change=${patch} withReasoning/>
        </fieldset>
        ${!model && !draft.tier && html`<p className="fx-hint">Wähle ein Modell oder ein Modell-Tier für das Modellprofil.</p>`}
        ${invalidModel && html`<p role="alert">Gib das Modell als provider:model ohne @ an.</p>`}
        ${stale && html`<p role="alert">${current?"Dieses Modellprofil wurde inzwischen geändert.":"Dieses Modellprofil wurde inzwischen gelöscht."}</p>
            <button type="button" onClick=${()=>current?edit(current):edit({...draft,id:null,revision:0})}>
                ${current?"Aktuellen Stand übernehmen":"Als neues Modellprofil bearbeiten"}</button>`}
        ${error && html`<p role="alert">${error}</p>`}${status && html`<p role="status">${status}</p>`}
        <button type="button" className="primary" disabled=${busy||stale||!name||(!model&&!draft.tier)||!!invalidModel} onClick=${()=>submit(false)}>Modellprofil speichern</button>
        ${draft.id && !stale && (confirmDelete ? html`<p>„${current.name}“ für alle Projekte löschen?</p>
            <button type="button" disabled=${busy} onClick=${()=>submit(true)}>Löschen bestätigen</button>
            <button type="button" disabled=${busy} onClick=${()=>setConfirmDelete(false)}>Abbrechen</button>` :
            html`<button type="button" disabled=${busy} onClick=${()=>setConfirmDelete(true)}>Modellprofil löschen</button>`)}
        <button type="button" disabled=${busy} onClick=${back}>Zurück zum Workflow</button>`;
}
