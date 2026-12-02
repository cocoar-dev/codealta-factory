import {t, language} from "./i18n.js";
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
        if (!Array.isArray(rows)) throw new Error(t("Invalid model profile response."));
        version.current++;
        pending.current=null;
        setItems(rows);
        setError("");
    }
    function reload() {
        if (pending.current) return pending.current;
        const request=++version.current;
        pending.current=alta.rpc.invoke("factory.model-profiles",{workflow,locale:language()},{signal:alta.closed})
            .then(rows=>{if(request===version.current) replace(rows);})
            .catch(e=>{if(request===version.current && !alta.closed.aborted) setError(e.message);})
            .finally(()=>{if(request===version.current) pending.current=null;});
        return pending.current;
    }
    async function mutate(action,input) {
        try {
            const rows=await alta.rpc.invoke("factory."+action,{workflow,...input,locale:language()},{signal:alta.closed});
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
        ${explicit!==undefined && html`<option value="explicit">${t("Choose a model or tier directly")}</option>`}
        ${missing && html`<option value=${"id:"+id} disabled>${t("Missing model profile · {id}", {id: id})}</option>`}
        ${store.items.map(p=>html`<option key=${p.id} value=${"id:"+p.id}>${p.name}</option>`)}
        </select></label>
        ${store.error && html`<p role="alert">${t("Could not load model profiles. {error}", {error: store.error})}</p>`}`;
}

function ModelFields({workflow,value,change,withReasoning=false}) {
    const alta=useAlta();
    const [catalog,setCatalog]=useState(null), [error,setError]=useState(""), [refresh,setRefresh]=useState(0);
    useEffect(()=>{
        let open=true;
        setError("");
        setCatalog(null);
        alta.rpc.invoke("factory.model-catalog",{workflow,locale:language()},{signal:alta.closed}).then(rows=>{
            if(open) setCatalog(rows);
        }).catch(e=>{if(open && !alta.closed.aborted) setError(e.message || t("The model catalog is unavailable."));});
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
    return html`<label>${t("Model")}<select value=${model} disabled=${!catalog?.length}
            onChange=${e=>chooseModel(e.target.value)}>
            <option value="">${error?t("Model catalog unavailable"):catalog===null?t("Loading models…"):catalog.length?t("Choose a model"):t("No models available")}</option>
            ${model && !selected && html`<option value=${model} disabled>${catalog?t("{model} · not in catalog",{model}):model}</option>`}
            ${[...byProvider].map(([provider,rows])=>html`<optgroup key=${provider} label=${provider}>
                ${rows.map(row=>html`<option key=${row.model} value=${row.model}>${row.name || row.model.slice(provider.length+1)}</option>`)}
            </optgroup>`)}
        </select></label>
        ${(error || catalog?.length===0 || catalog && model && !selected) && html`
            <p className="fx-hint">${error || (model?t("The saved model is missing from the current host catalog."):t("The host reports no available models."))}</p>
            <button type="button" onClick=${()=>setRefresh(v=>v+1)}>${t("Reload model catalog")}</button>`}
        <label>${t("Model tier")}<select value=${value.tier||""}
            onChange=${e=>change({tier:e.target.value||null,...(e.target.value?{model:null}:{})})}>
            <option value="">${t("No tier")}</option>
            ${tiers.map(t=>html`<option key=${t} value=${t}>${t}</option>`)}</select></label>
        ${(withReasoning || model) && html`<label>Reasoning<select value=${reasoning} disabled=${!available.length && !reasoning}
            onChange=${e=>chooseEffort(e.target.value)}>
            <option value="">${t("Host default")}</option>
            ${reasoning && !available.includes(reasoning) && html`<option value=${reasoning} disabled>${t("{reasoning} · saved", {reasoning: reasoning})}</option>`}
            ${available.map(e=>html`<option key=${e} value=${e}>${e}</option>`)}</select></label>`}`;

}

export function ModelSelection({store,node,defaultId,change,manage}) {
    const [enterLiteral,setEnterLiteral]=useState(false);
    const inherited=defaultId ? store.items.find(p=>p.id===defaultId)?.name || t("Missing model profile · {id}",{id:defaultId}) : t("Project setting");
    const explicit=!!node && !node.modelProfileId && (enterLiteral || !!node.model || !!node.tier);
    function select(value) {
        const id=value.startsWith("id:") ? value.slice(3) : null;
        if(!node) return change({defaultModelProfileId:id});
        setEnterLiteral(value==="explicit");
        if(value==="explicit") change({modelProfileId:null});
        else change({modelProfileId:id,model:null,tier:null});
    }
    return html`<${ProfileSelect} store=${store} label=${node?t("Model for this block"):t("Default model for this workflow")}
        id=${node?node.modelProfileId:defaultId} emptyLabel=${node?t("Inherit from workflow · {profile}",{profile:inherited}):t("Use project setting")}
        explicit=${node?explicit:undefined} change=${select}/>
        ${explicit && html`<${ModelFields} workflow=${store.workflow} value=${node} change=${change}/>
            ${!node.model && !node.tier && html`<p className="fx-hint">${t("If left blank, the workflow default applies · {inherited}", {inherited: inherited})}</p>`}`}
        <button type="button" onClick=${manage}>${t("Manage model profiles")}</button>`;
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
                setStatus("Model profile deleted.");
            } else {
                const rows=await store.mutate("model-profile-save",{preset:{id,revision,name,model,tier,reasoning}});
                edit(rows.find(p=>id ? p.id===id : p.name===name));
                setStatus("Model profile saved.");
            }
        } catch(e) {setError(e.message);}
        finally {setBusy(false);setConfirmDelete(false);}
    }
    return html`<p className="fx-hint">${t("These model profiles are available across all your projects.")}</p>
        <${ProfileSelect} store=${store} id=${draft.id} label=${t("Edit model profile")} emptyLabel=${t("New model profile")}
            change=${v=>edit(store.items.find(p=>"id:"+p.id===v))} disabled=${busy}/>
        <fieldset className="fx-preset-fields" disabled=${busy}>
            <label>Name<input value=${draft.name} onChange=${e=>patch({name:e.target.value})}/></label>
            <${ModelFields} workflow=${store.workflow} value=${draft} change=${patch} withReasoning/>
        </fieldset>
        ${!model && !draft.tier && html`<p className="fx-hint">${t("Choose a model or a model tier for this profile.")}</p>`}
        ${invalidModel && html`<p role="alert">${t("Enter the model as provider:model without @.")}</p>`}
        ${stale && html`<p role="alert">${current?t("This model profile has changed since you opened it."):t("This model profile has been deleted since you opened it.")}</p>
            <button type="button" onClick=${()=>current?edit(current):edit({...draft,id:null,revision:0})}>
                ${current?t("Load current version"):t("Edit as a new model profile")}</button>`}
        ${error && html`<p role="alert">${error}</p>`}${status && html`<p role="status">${t(status)}</p>`}
        <button type="button" className="primary" disabled=${busy||stale||!name||(!model&&!draft.tier)||!!invalidModel} onClick=${()=>submit(false)}>${t("Save model profile")}</button>
        ${draft.id && !stale && (confirmDelete ? html`<p>${t("Delete “{name}” for all projects?", {name: current.name})}</p>
            <button type="button" disabled=${busy} onClick=${()=>submit(true)}>${t("Confirm deletion")}</button>
            <button type="button" disabled=${busy} onClick=${()=>setConfirmDelete(false)}>${t("Cancel")}</button>` :
            html`<button type="button" disabled=${busy} onClick=${()=>setConfirmDelete(true)}>${t("Delete model profile")}</button>`)}
        <button type="button" disabled=${busy} onClick=${back}>${t("Back to workflow")}</button>`;
}
