import {useEffect, useRef, useState} from "react";
import {Background, Controls, Handle, Position, ReactFlow, useNodesState} from "@xyflow/react";
import {html, useAlta, useTheme} from "codealta";

const ports = {start:["next"],plan:["next"],gate:["approve","revise"],implement:["next"],review:["pass","rework"],end:[]};
const names = {start:"Start",plan:"Plan-Agent",gate:"Planfreigabe",implement:"Implementierung",review:"Review-Agent",end:"Fertig"};
const labels = {next:"weiter",approve:"freigeben",revise:"ändern",pass:"bestanden",rework:"Nacharbeit"};
const states = {active:"In Arbeit",approval:"Plan zur Freigabe",limit:"Rundenlimit erreicht",done:"Abgeschlossen",failed:"Turn fehlgeschlagen",uncertain:"Zuordnung prüfen",invalid:"Ergebnis prüfen"};
const agent = k => ["plan","implement","review"].includes(k);
const panel = {display:"flex",flexDirection:"column",gap:9,padding:14,minHeight:0,overflow:"auto"};
const field = {display:"grid",gap:3};
const edgeId = e => JSON.stringify([e.from,e.port]);
function Block({data,selected}) {
    const theme = useTheme();
    return html`<div style=${{position:"relative",background:theme.surface,color:theme.text,border:"2px solid "+(selected || data.active ? theme.series[0] : theme.grid),borderRadius:7,padding:"9px 16px",minWidth:140}}>
        ${data.kind !== "start" && html`<${Handle} type="target" position=${Position.Left}/>`}
        <strong>${names[data.kind]}</strong>
        ${data.profile && html`<div>${data.profile}</div>`}
        ${ports[data.kind]?.map(p => html`<div key=${p} style=${{position:"relative",textAlign:"right",fontSize:12}}>${labels[p]}
            <${Handle} id=${p} type="source" position=${Position.Right} style=${{right:-16}}/></div>`)}
    </div>`;
}
const types = {factory:Block};
function Diagram({graph,setGraph,run,selected,select}) {
    const theme = useTheme();
    const flow = useRef(null);
    const [nodes,setNodes,onNodesChange] = useNodesState([]);
    useEffect(() => {
        setNodes(graph.nodes.map(n => ({id:n.id,type:"factory",position:{x:n.x,y:n.y},selected:selected === n.id,
            data:{...n,active:n.id === run?.node}})));
    },[graph,selected,run?.node]);
    const edges = graph.edges.map(e => {
        const used = run?.history.some(h => h.node === e.from && h.port === e.port);
        return {id:edgeId(e),source:e.from,sourceHandle:e.port,target:e.to,label:labels[e.port],type:"smoothstep",
            style:{stroke:used ? theme.series[1] : theme.muted,strokeWidth:used ? 3 : 1}};
    });
    function connect(c,old) {
        if (run || !c.sourceHandle) return;
        const edge = {from:c.source,port:c.sourceHandle,to:c.target};
        setGraph({...graph,edges:[...graph.edges.filter(e => edgeId(e)!==old && edgeId(e)!==edgeId(edge)),edge]});
    }
    function drop(e) {
        e.preventDefault();
        const kind = e.dataTransfer.getData("text/plain");
        if (run || !Object.hasOwn(ports,kind) || !flow.current) return;
        const id = kind+"-"+crypto.randomUUID().slice(0,8);
        const point = flow.current.screenToFlowPosition({x:e.clientX,y:e.clientY});
        setGraph({...graph,nodes:[...graph.nodes,{id,kind,...point,profile:agent(kind) ? "factory-"+kind : null}]});
        select(id);
    }
    return html`<div style=${{height:"100%",minWidth:0}} onDrop=${drop} onDragOver=${e=>e.preventDefault()}>
        <${ReactFlow} nodes=${nodes} edges=${edges} nodeTypes=${types} fitView minZoom=${0.15} onInit=${instance=>flow.current=instance}
            onNodesChange=${onNodesChange} onNodeClick=${(_,n)=>select(n.id)} onPaneClick=${()=>select(null)}
            nodesDraggable=${!run} nodesConnectable=${!run} edgesReconnectable=${!run} deleteKeyCode=${run ? null : ["Backspace","Delete"]}
            onConnect=${c=>connect(c,null)} onReconnect=${(old,c)=>connect(c,old.id)}
            onDelete=${({nodes:ns,edges:es})=>{
                if (run) return;
                const ids = new Set(ns.map(n=>n.id));
                const links = new Set(es.map(e=>e.id));
                setGraph({...graph,nodes:graph.nodes.filter(n=>!ids.has(n.id)),edges:graph.edges.filter(e=>!ids.has(e.from)&&!ids.has(e.to)&&!links.has(edgeId(e)))});
            }}
            onNodeDragStop=${(_,n)=>setGraph({...graph,nodes:graph.nodes.map(v=>v.id===n.id ? {...v,...n.position} : v)})}>
            <${Background}/><${Controls}/><//></div>`;
}
function CastSelect({label,value,options,change}) {
    return html`<label style=${field}>${label}<select value=${value || ""} onChange=${e=>change(e.target.value)}>
        <option value="">Profil wählen</option>
        ${options.map(x=>html`<option key=${x} value=${x}>${x}</option>`)}</select></label>`;
}
function Approval({run,profiles,invoke,busy}) {
    const [reason,setReason] = useState("");
    const [impl,setImpl] = useState(run.plan.implementProfile);
    const [rev,setRev] = useState(run.plan.reviewProfile);
    const decide = approve=>invoke("decide",{id:run.id,revision:run.revision,approve,reason,implementProfile:impl,reviewProfile:rev});
    return html`<div style=${field}><${CastSelect} label="Implementierer" options=${profiles} value=${impl} change=${setImpl}/>
        <${CastSelect} label="Reviewer" options=${profiles} value=${rev} change=${setRev}/>
        <button disabled=${busy} onClick=${()=>decide(true)}>Revision ${run.revision} freigeben</button>
        <textarea placeholder="Änderungswunsch" value=${reason} onChange=${e=>setReason(e.target.value)}/>
        <button disabled=${busy || !reason.trim()} onClick=${()=>decide(false)}>Zur Planung zurückgeben</button></div>`;
}
export default function Factory() {
    const alta = useAlta(), theme = useTheme();
    const [draft,setDraft] = useState(null), [profiles,setProfiles] = useState([]), [runs,setRuns] = useState([]);
    const [selected,select] = useState(null), [current,choose] = useState(""), [task,setTask] = useState("");
    const [error,setError] = useState(""), [busy,setBusy] = useState(false);
    const lock = useRef(false);
    const [migrationErrors,setMigrationErrors] = useState([]);
    const [workerError,setWorkerError] = useState(null);
    const [validation,setValidation] = useState(null);
    const run = runs.find(r=>r.id===current);
    async function invoke(action,input={}) {
        if (lock.current) return;
        lock.current=true; setBusy(true);
        try {
            const result = await alta.rpc.invoke("factory."+action,input,{signal:alta.closed});
            setWorkerError(result.workerError);
            setMigrationErrors(result.migrationErrors || []);
            setDraft(prev=>prev ?? result.graph); setRuns(result.runs);
            if (result.profiles) setProfiles(result.profiles);
            if (action==="start" || (action==="state" && result.runs.length)) choose(result.runs[0].id);
            if (action!=="tick") setError(action==="save" ? (result.errors||[]).join("\n") : "");
        } catch(e) { if(!alta.closed.aborted) setError(e.message); }
        finally {lock.current=false;setBusy(false);}
    }
    useEffect(()=>{void invoke("state");},[]);
    useEffect(()=>{
        if (!draft || run) return;
        let cancel=false;
        setValidation(null);
        const t=setTimeout(async ()=>{
            try {
                const errors=await alta.rpc.invoke("factory.validate",{graph:draft},{signal:alta.closed});
                if(!cancel) setValidation(errors);
            } catch(e) { if(!cancel && !alta.closed.aborted) setValidation([e.message]); }
        },250);
        return ()=>{cancel=true;clearTimeout(t);};
    },[draft,!!run]);
    useEffect(()=>{
        if (!runs.some(r=>r.status==="active")) return;
        const t=setInterval(()=>{if(!lock.current) void invoke("refresh");},2000);
        return ()=>clearInterval(t);
    },[runs]);
    const n = draft?.nodes.find(n=>n.id===selected);
    function changeNode(prop,value) {
        setDraft({...draft,nodes:draft.nodes.map(node=>node.id===selected ? {...node,[prop]:value||null} : node)});
    }
    return html`<div style=${{position:"absolute",inset:0,display:"grid",gridTemplateColumns:"minmax(0, 1fr) minmax(260px, 30%)",color:theme.text}}>
        ${draft && html`<${Diagram} key=${current} graph=${run?.graph || draft} setGraph=${setDraft} run=${run} selected=${selected} select=${select}/>`}
        <aside style=${{...panel,borderLeft:"1px solid "+theme.grid}}>
            <label style=${field}>Ansicht<select value=${current} onChange=${e=>{choose(e.target.value);select(null);}}>
                <option value="">Workflow bearbeiten</option>
                ${runs.map(r=>html`<option key=${r.id} value=${r.id}>${r.task.slice(0,40)} · ${states[r.status]}</option>`)}</select></label>
            <button disabled=${busy} onClick=${()=>invoke("refresh")}>Ansicht aktualisieren</button>
            ${migrationErrors.map(msg=>html`<p key=${msg} role="alert">${msg}</p>`)}
            ${workerError && html`<p role="alert">${workerError}</p><button disabled=${busy} onClick=${()=>invoke("restart")}>Worker neu starten</button>`}
            ${error && html`<p role="alert" style=${{whiteSpace:"pre-wrap"}}>${error}</p>`}
            ${!draft && html`<button onClick=${()=>invoke("state")}>Erneut laden</button>`}
            ${draft && !run && html`<strong>Blöcke auf die Fläche ziehen</strong>
                <div style=${{display:"flex",gap:5,flexWrap:"wrap"}}>${Object.keys(ports).map(k=>html`<button key=${k} draggable onDragStart=${e=>e.dataTransfer.setData("text/plain",k)}>${names[k]}</button>`)}</div>
                ${n && agent(n.kind) && html`<strong>${names[n.kind]}</strong>
                    <${CastSelect} label="Profil" options=${profiles} value=${n.profile} change=${v=>changeNode("profile",v)}/>
                    <label style=${field}>Modell (provider:model)<input value=${n.model||""} onChange=${e=>changeNode("model",e.target.value)}/></label>
                    <label style=${field}>Tier<select value=${n.tier||""} onChange=${e=>changeNode("tier",e.target.value)}>
                        ${["","quick","standard","complex"].map(v=>html`<option key=${v} value=${v}>${v||"Standardauswahl"}</option>`)}</select></label>`}
                <label style=${field}>Max. Nacharbeitsrunden<input type="number" min="0" value=${draft.maxRework} onChange=${e=>setDraft({...draft,maxRework:Number(e.target.value)})}/></label>
                <button disabled=${busy} onClick=${()=>invoke("save",{graph:draft})}>Entwurf speichern und prüfen</button>
                <label style=${field}>Testauftrag<textarea rows="4" value=${task} onChange=${e=>setTask(e.target.value)}/></label>
                ${validation?.map((e,i)=>html`<div key=${i} role="alert">${e}</div>`)}
                <button disabled=${busy||!task.trim()||!validation||validation.length>0} onClick=${()=>invoke("start",{graph:draft,task})}>Lauf starten</button>`}
            ${run && html`<strong>${states[run.status]}</strong><div>${run.task}</div>
                <div>Block ${run.node} · Nacharbeitsrunde ${run.round}</div>
                ${run.plan && html`<h3>${run.plan.goal}</h3><ul>${run.plan.criteria.map((c,i)=>html`<li key=${i}>${c}</li>`)}</ul>`}
                ${run.approvedRevision>0 && html`<div>Freigegebene Revision ${run.approvedRevision}</div>`}
                ${run.reason && html`<p style=${{whiteSpace:"pre-wrap"}}>${run.reason}</p>`}
                ${run.status==="approval" && html`<${Approval} key=${run.revision} run=${run} profiles=${profiles} busy=${busy} invoke=${invoke}/>`}
                ${["limit","failed","invalid"].includes(run.status) && html`<button disabled=${busy} onClick=${()=>invoke("resume",{id:current,revision:run.revision})}>
                    ${run.status==="limit"?"Weitere Nacharbeit freigeben":"Neuen Versuch starten"}</button>`}
                ${run.status==="uncertain" && html`<button disabled=${busy} onClick=${()=>invoke("tick",{id:current})}>Belege erneut abgleichen</button>
                    ${run.candidates.map(c=>html`<button key=${c.session} disabled=${busy} onClick=${()=>invoke("bind",{id:current,revision:run.revision,session:c.session})}>Session ${c.session} zuordnen</button>`)}`}
                <details open><summary>Verlauf</summary>
                    ${run.history.map((h,i)=>html`<details key=${i}><summary>${h.node} ${h.port ? "→ "+labels[h.port] : ""}</summary>
                        ${h.session && html`<button onClick=${()=>alta.host.openSession(h.session)}>Session öffnen</button>`}
                        <small>${h.attempt}</small><pre style=${{whiteSpace:"pre-wrap",overflowWrap:"anywhere"}}>${h.detail}</pre></details>`)}</details>`}
        </aside></div>`;
}
