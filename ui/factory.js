import {useEffect, useRef, useState} from "react";
import {Background, Controls, Handle, MarkerType, Position, ReactFlow, useNodesState, useNodesInitialized, useReactFlow, useUpdateNodeInternals} from "@xyflow/react";
import {Icon, html, useAlta, useTheme} from "codealta";

import {ModelProfileManager, ModelSelection, useModelProfiles} from "./modelProfiles.js";
import {receiveDraft, resolveDraft} from "./draft.js";
import {PoolEditor,PoolProgress,checkBeforePool} from "./pool.js";
import {ProposalList} from "./learning.js";
import {styles} from "./styles.js";

const ports = {start:["next"],prompt:["next"],analysis:["next"],pool:["next"],plan:["next"],gate:["approve","revise"],implement:["next"],review:["pass","rework"],decision:["true","false"],check:["next"],quality:["pass","fail"],end:[]};
const names = {start:"Start",prompt:"Modell-Prompt",analysis:"Analyse",pool:"Agentenpool",plan:"Plan-Agent",gate:"Planfreigabe",implement:"Implementierung",review:"Review-Agent",decision:"Ja/Nein-Gateway",check:"Prüfagent",quality:"Quality Gate",end:"Fertig"};
const labels = {true:"Ja",false:"Nein",next:"weiter",approve:"freigeben",revise:"ändern",pass:"bestanden",fail:"fehlgeschlagen",rework:"Nacharbeit"};
const states = {active:"In Arbeit",blocked:"Blockiert",approval:"Plan zur Freigabe",limit:"Rundenlimit erreicht",done:"Abgeschlossen",failed:"Schritt fehlgeschlagen",uncertain:"Zuordnung prüfen",invalid:"Ergebnis prüfen"};
const agent = k => ["plan","implement","review","check","analysis","prompt"].includes(k);
const symbols = {start:"play",prompt:"message-square",analysis:"search",pool:"users-round",plan:"list-tree",gate:"user-round-check",implement:"code-xml",review:"scan-eye",decision:"git-fork",check:"list-checks",quality:"terminal",end:"flag"};
const tones = {start:"mint",prompt:"violet",analysis:"violet",pool:"blue",plan:"violet",gate:"amber",implement:"blue",review:"rose",decision:"amber",check:"blue",quality:"mint",end:"mint"};
const descriptions = {start:"Einstieg in den Ablauf",prompt:"Elsa führt diesen Prompt mit dem gewählten CodeAlta-Modell aus. Eine Promptfolge verbindet Start, Modell-Prompts und Ende.",analysis:"Ermittelt Arbeitspakete und ihre Abhängigkeiten.",pool:"Verteilt die Pakete und wartet auf ihre Ergebnisse und Reviews.",plan:"Arbeitspaket entwerfen",gate:"Plan zur Freigabe vorlegen",implement:"Paket im Worktree umsetzen",review:"Änderungen prüfen",decision:"Eine Regel oder ein Agent wählt den Ja- oder Nein-Pfad.",quality:"Führt ein Programm direkt aus. Exit-Code 0 gibt den nächsten Schritt frei.",check:"Ein Agent führt den angegebenen Testauftrag aus.",end:"Lauf abschließen"};
const edgeId = e => JSON.stringify([e.from,e.port]);
const icon = (name,size=16) => html`<${Icon} name=${name} size=${size}/>`;

function direction(a,b) {
    if (!b) return Position.Right;
    if (Math.abs(b.x-a.x) < 70 && Math.abs(b.y-a.y)>60) return b.y>a.y ? Position.Bottom : Position.Top;
    return b.x<a.x ? Position.Left : Position.Right;
}
const opposite = {left:"right",right:"left",top:"bottom",bottom:"top"};
function pins(n,graph) {
    const outputs = {};
    for(const port of ports[n.kind] || []) {
        const target = graph.nodes.find(v=>v.id===graph.edges.find(e=>e.from===n.id && e.port===port)?.to);
        outputs[port] = port==="false" || port==="fail" ? Position.Bottom : port==="revise" ? Position.Top : port==="rework" ? Position.Bottom : direction(n,target);
    }
    return outputs;
}
function targetSide(port,side) {
    return port==="revise" || port==="rework" ? side : opposite[side];
}
function pinOffset(side,id,inputs,outputs) {
    const handles=[...inputs.filter(s=>s===side).map(s=>"in-"+s),...Object.keys(outputs).filter(k=>outputs[k]===side)];
    if(handles.length<2) return {};
    return {[side==="top"||side==="bottom"?"left":"top"]:100*(handles.indexOf(id)+1)/(handles.length+1)+"%"};
}
function Block({id,data,selected}) {
    const {kind,profile,outputs,inputs,active} = data;
    const updateNode = useUpdateNodeInternals();
    const geometry = JSON.stringify([inputs,outputs]);
    useEffect(()=>{updateNode(id);},[id,geometry,updateNode]);
    return html`<div className=${"fx-node fx-"+tones[kind]+(selected?" selected":"")+(active?" current":"")}>
        <div className="fx-node-row"><span className="fx-symbol">${icon(symbols[kind],18)}</span><div><strong title=${data.label || names[kind]}>${data.label || names[kind]}</strong>
        <small>${kind==="decision" && data.mode==="paths"?"Pfadregel":kind==="quality"?(data.program || "Programm wählen"):kind==="pool"?(data.members?.length||0)+" Spezialisten":profile || (kind==="gate"?"Manuelle Freigabe":kind==="start"?"Einstieg":"Abschluss")}</small></div></div>
        ${Object.keys(outputs).length>1 && html`<div className="fx-ports">${Object.keys(outputs).map(p=>html`<span key=${p}>${icon(p==="revise"||p==="rework"?"corner-up-left":"arrow-right",12)}${labels[p]}</span>`)}</div>`}
        ${inputs.map(side=>html`<${Handle} key=${"in"+side} type="target" id=${"in-"+side} position=${side} style=${pinOffset(side,"in-"+side,inputs,outputs)}/>`)}
        ${Object.entries(outputs).map(([port,side])=>html`<${Handle} key=${port} id=${port} type="source" position=${side} title=${labels[port]} style=${pinOffset(side,port,inputs,outputs)}/>`)}
    </div>`;
}
const types = {factory:Block};
function InitialViewport() {
    const ready = useNodesInitialized();
    const flow = useReactFlow();
    const fitted = useRef(false);
    useEffect(()=>{
        if (!ready || fitted.current) return;
        const frame=requestAnimationFrame(()=>{
            flow.fitView({padding:0.22,maxZoom:1.2});
            fitted.current=true;
        });
        return ()=>cancelAnimationFrame(frame);
    },[ready,flow]);
    return null;
}
function Diagram({graph,setGraph,run,selected,select,flow}) {
    const theme = useTheme();

    const [nodes,setNodes,onNodesChange] = useNodesState([]);
    useEffect(() => {
        setNodes(graph.nodes.map(n => ({id:n.id,type:"factory",position:{x:n.x,y:n.y},selected:selected === n.id,
            data:{...n,outputs:pins(n,graph),inputs:n.kind==="start" ? [] : [...new Set([Position.Left,...graph.edges.filter(e=>e.to===n.id).map(e=>{
                const source=graph.nodes.find(v=>v.id===e.from);
                return source ? targetSide(e.port,pins(source,graph)[e.port]) : Position.Left;
            })])],active:n.id===run?.node}})));
    },[graph,selected,run?.node]);
    const edges = graph.edges.map(e => {
        const used = run?.history.some(h => h.node === e.from && h.port === e.port);
        const source = graph.nodes.find(n=>n.id===e.from);
        const back = e.port==="fail" || e.port==="revise" || e.port==="rework";
        const stroke = used ? theme.series[1] : back ? (theme.dark?"#bc9769":"#996328") : (theme.dark?"#71929c":"#667f88");
        return {id:edgeId(e),source:e.from,sourceHandle:e.port,target:e.to,targetHandle:"in-"+targetSide(e.port,source && pins(source,graph)[e.port]),type:"smoothstep",
            label:source?.kind==="decision" || source?.kind==="quality"?labels[e.port]:undefined,labelStyle:{fill:theme.text,fontSize:11,fontWeight:600},
            labelBgStyle:{fill:theme.surface},labelBgBorderRadius:5,labelBgPadding:[5,3],
            pathOptions:{borderRadius:12,offset:back?35:18},markerEnd:{type:MarkerType.ArrowClosed,color:stroke,width:15,height:15},
            style:{stroke,strokeWidth:used?2.6:1.7,strokeDasharray:back?"5 4":undefined}};

    });
    function connect(c,old) {
        if (run || !c.sourceHandle) return;
        const edge = {from:c.source,port:c.sourceHandle,to:c.target};
        setGraph({...graph,edges:[...graph.edges.filter(e => edgeId(e)!==old && edgeId(e)!==edgeId(edge)),edge]});
    }
    function drop(e) {
        e.preventDefault();
        if (run) return;
        const profile=e.dataTransfer.getData("application/x-codealta-profile");
        if(profile) {
            const id=e.target.closest?.(".react-flow__node")?.dataset.id;
            const pool=graph.nodes.find(n=>n.id===id && n.kind==="pool");
            if(pool) {
                const members=pool.members || [];
                if(!members.some(m=>m.profile===profile))
                    setGraph({...graph,nodes:graph.nodes.map(n=>n.id===id?{...n,members:[...members,{profile,briefing:""}]}:n)});
                select(id);
            }
            return;
        }
        const kind = e.dataTransfer.getData("text/plain");
        if (run || !Object.hasOwn(ports,kind) || !flow.current) return;

        const point = flow.current.screenToFlowPosition({x:e.clientX,y:e.clientY});
        addBlock(kind,point,graph,setGraph,select);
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
            <${InitialViewport}/><${Background} gap=${20} size=${1} color=${theme.dark?"#364954":"#beced3"}/><${Controls} showInteractive=${false}/><//></div>`;
}
function addBlock(kind,point,graph,setGraph,select) {
    const id=kind+"-"+crypto.randomUUID().slice(0,8);
    while(graph.nodes.some(n=>Math.abs(n.x-point.x)<180 && Math.abs(n.y-point.y)<80))
        point={x:point.x+32,y:point.y+96};
    setGraph({...graph,nodes:[...graph.nodes,{id,kind,...point,profile:kind==="prompt"||kind==="analysis"?"default":kind==="decision"||agent(kind)?"factory-"+kind:null,...(kind==="quality"?{program:"",arguments:[],timeoutSeconds:600}:{}),...(kind==="pool"?{members:[],reviewMode:"off"}:{}),...(kind==="decision"?{mode:"agent"}:{})}]});
    select(id);
}
function arranged(graph) {
    const order=["start","prompt","analysis","pool","plan","gate","implement","decision","check","quality","review","end"];
    const sorted=[...graph.nodes].sort((a,b)=>order.indexOf(a.kind)-order.indexOf(b.kind));
    return {...graph,nodes:sorted.map((n,i)=>{
        const row=Math.floor(i/3),col=i%3;
        return {...n,x:270*(row%2?2-col:col),y:190*row};
    })};
}
function CastSelect({label,value,options,change}) {
    return html`<label className="fx-form">${label}<select value=${value || ""} onChange=${e=>change(e.target.value)}>
        <option value="">Profil wählen</option>
        ${options.map(x=>html`<option key=${x} value=${x}>${x}</option>`)}</select></label>`;
}
function Approval({run,profiles,invoke,busy}) {
    const [reason,setReason] = useState("");
    const [impl,setImpl] = useState(run.plan.implementProfile);
    const [rev,setRev] = useState(run.plan.reviewProfile);
    const decide = approve=>invoke("decide",{id:run.id,revision:run.revision,approve,reason,implementProfile:impl,reviewProfile:rev});
    return html`<div className="fx-form"><${CastSelect} label="Implementierer" options=${profiles} value=${impl} change=${setImpl}/>
        <${CastSelect} label="Reviewer" options=${profiles} value=${rev} change=${setRev}/>
        <button disabled=${busy} onClick=${()=>decide(true)}>Revision ${run.revision} freigeben</button>
        <label>Änderungswunsch<textarea rows="3" value=${reason} onChange=${e=>setReason(e.target.value)}/></label>
        <button disabled=${busy || !reason.trim()} onClick=${()=>decide(false)}>Zur Planung zurückgeben</button></div>`;
}
function History({run,selected,openSession}) {
    const entries=run.history.filter(h=>(h.port || h.session) && (!selected || h.node===selected));
    function describe(entry) {
        try {
            const result=JSON.parse(entry.detail);
            if(result.goal) return result.goal;
            if(result.summary) return result.summary;
            if(result.verdict==="pass") return "Prüfung bestanden";
            if(result.findings?.length) return result.findings.map(f=>f.detail).join("\n");
        } catch { /* Session events also contain plain text. */ }
        return entry.detail;
    }
    return html`<section className="fx-history"><h3>Verlauf</h3>
        ${!entries.length && html`<p className="fx-hint">Für diesen Block liegt noch kein Ergebnis vor.</p>`}
        ${entries.map((h,i)=>{
            const node=run.graph.nodes.find(n=>n.id===h.node);
            const kind=node?.kind;
            return html`<details key=${i} className=${"fx-event fx-"+tones[kind]}>
                <summary><span className="fx-dot"></span>${node?.label || names[kind] || h.node}<small>${labels[h.port] || "Session"}</small></summary>
                <div>${describe(h)}</div>
                ${h.session && html`<button onClick=${()=>openSession(h.session)}>${icon("external-link",13)}Session öffnen</button>`}</details>`;
        })}
    </section>`;
}
export default function Factory() {
    const alta = useAlta(), theme = useTheme();
    const initialRunId=useRef(alta.context.input?.runId);
    const [workflow,setWorkflow] = useState(alta.context.input?.workflow ?? null), [workflows,setWorkflows] = useState([]);
    const [catalog,setCatalog] = useState([]);
    const [loaded,setLoaded] = useState(false);
    const [form,setForm] = useState(""), [title,setTitle] = useState("");
    const [editors,setEditors] = useState(()=>new Map()), [proposals,setProposals] = useState([]);
    const editor = editors.get(workflow), draft = editor?.graph;
    function updateEditor(name,change) {
        setEditors(previous=>new Map(previous).set(name,change(previous.get(name))));
    }
    function setDraft(change) {
        updateEditor(workflow,prev=>({...prev,graph:typeof change==="function"?change(prev.graph):change}));
    }
    const [profiles,setProfiles] = useState([]), [runs,setRuns] = useState([]);
    const [selected,select] = useState(null), [current,choose] = useState(""), [task,setTask] = useState("");
    const [error,setError] = useState(""), [busy,setBusy] = useState(false);
    const [baseRef,setBaseRef]=useState(""), [headRef,setHeadRef]=useState("HEAD");
    const [issue,setIssue]=useState(""), [targetBranch,setTargetBranch]=useState("");
    const issueNumber=issue ? Number(issue) : null;
    const validIssue=/^[1-9][0-9]*$/.test(issue) && issueNumber<=2147483647;
    const needsChanges=draft?.nodes.some(n=>n.kind==="decision" || n.kind==="check");
    const lock = useRef(false), flow = useRef(null), surface = useRef(null);
    const [mode,setMode]=useState("edit"), [drawer,setDrawer]=useState(""), [palette,setPalette]=useState(false);
    const modelProfiles=useModelProfiles(alta,workflow);
    const [returnDrawer,setReturnDrawer]=useState("settings");
    function manageModels() {
        setReturnDrawer(drawer==="node"?"node":"settings");
        setDrawer("modelProfiles");
    }
    const modified=e=>e.conflicts || JSON.stringify(e.graph)!==JSON.stringify(e.base);
    const dirty=draft && modified(editor);
    const orphaned=draft && !workflows.includes(workflow);
    const workflowOptions=new Set(workflows);
    const workflowTitle=id=>catalog.find(item=>item.id===id)?.title || id;
    function openManager(next="") {
        setDrawer("workflows");setPalette(false);setForm(next);
        setTitle(next==="rename"?workflowTitle(workflow):next==="copy"?workflowTitle(workflow)+" Kopie":"");
        setError("");
    }
    for (const [name,e] of editors) if (!workflowOptions.has(name) && modified(e)) workflowOptions.add(name);
    const refreshInFlight=useRef(false), sequence=useRef(0);
    function inspect(id) {select(id);setDrawer(id?"node":"");}
    function switchMode(next) {
        setMode(next); select(null); setPalette(false);
        if(next==="edit") {choose("");setDrawer("");}
        else {choose(current || runs[0]?.id || "");setDrawer("details");}
    }
    function fit() {requestAnimationFrame(()=>requestAnimationFrame(()=>flow.current?.fitView({padding:0.22,duration:200})));}

    const [migrationErrors,setMigrationErrors] = useState([]);
    const [workerError,setWorkerError] = useState(null);
    const [validation,setValidation] = useState(null);
    const modelIds=JSON.stringify(modelProfiles.items.map(p=>p.id));
    const run = runs.find(r=>r.id===current);
    const runNode = run?.graph.nodes.find(n=>n.id===(selected || run.node));
    async function invoke(action,input={}) {
        const refresh=action==="refresh";
        if (lock.current || refresh && refreshInFlight.current) return;
        const request=++sequence.current;
        if (refresh) refreshInFlight.current=true;
        else {lock.current=true; setBusy(true);}
        input={workflow,...input};
        if (action==="save" || action==="start") input={...input,draftVersion:editor.version};
        try {
            const modelVersion=modelProfiles.version.current;
            const result = await alta.rpc.invoke("factory."+action,input,{signal:alta.closed});
            if (request!==sequence.current) return;
            setWorkerError(result.workerError);
            setMigrationErrors(result.migrationErrors || []);
            const name=result.workflow;
            if (name && result.graph) updateEditor(name,prev=>receiveDraft(prev,result,action==="save"?input.graph:null));
            setCatalog(result.catalog || []);
            setLoaded(true);
            setWorkflows(result.workflows || []);
            const local=editors.get(input.workflow);
            const preserveLocal=(refresh || action==="state") && input.workflow && local && modified(local) &&
                !result.workflows.includes(input.workflow);
            const selectedWorkflow=preserveLocal?input.workflow:name;
            setWorkflow(selectedWorkflow);
            if (selectedWorkflow!==workflow || ["create","archive","restore","rename"].includes(action)) {
                inspect(null);setPalette(false);setForm("");
            }
            setRuns(result.runs); setProposals(result.proposals);
            if (Array.isArray(result.modelProfiles) && modelProfiles.version.current===modelVersion) modelProfiles.replace(result.modelProfiles);
            if (result.profiles) setProfiles(result.profiles);
            if (!refresh && action!=="tick") setError(action==="save" ? (result.errors||[]).join("\n") : "");
            const requestedRun=action==="start" ? result.startedRunId : action==="state" ? initialRunId.current : null;
            if (action==="state") initialRunId.current=null;
            if (requestedRun) {
                if (result.runs.some(r=>r.id===requestedRun)) {
                    pickRun(requestedRun);
                    setMode("runs");
                } else setError("Der angeforderte Lauf wurde im Projekt nicht gefunden.");
            }
        } catch(e) { if(request===sequence.current && !alta.closed.aborted) setError(e.message); }
        finally {if(refresh) refreshInFlight.current=false; else {lock.current=false;setBusy(false);}}
    }
    useEffect(()=>{void invoke("state");},[]);
    useEffect(()=>{
        if (!draft || run) return;
        let cancel=false;
        setValidation(null);
        const t=setTimeout(async ()=>{
            try {
                const errors=await alta.rpc.invoke("factory.validate",{workflow,graph:draft},{signal:alta.closed});
                if(!cancel) setValidation(errors);
            } catch(e) { if(!cancel && !alta.closed.aborted) setValidation([e.message]); }
        },250);
        return ()=>{cancel=true;clearTimeout(t);};
    },[workflow,draft,!!run,modelIds]);
    useEffect(()=>{
        if (!loaded) return;
        const waiting=runs.some(r=>["active","blocked","invalid","failed","approval","uncertain","limit"].includes(r.status));
        const t=setInterval(()=>void invoke("refresh"),waiting?2000:5000);
        return ()=>clearInterval(t);
    },[workflow,loaded,runs]);
    function startRun() {
        return invoke("start",{graph:draft,task,baseRef,headRef,issueNumber,targetBranch:targetBranch.trim()||null});
    }
    const needsComparison=needsChanges && (draft.nodes.some(n=>n.kind==="decision") || !(validIssue || targetBranch.trim()) && checkBeforePool(draft) || baseRef.trim());
    const toolsOnly=draft?.nodes.some(n=>n.kind==="quality") && draft.nodes.every(n=>["start","quality","end"].includes(n.kind));
    const canStart=(issue ? validIssue : task.trim() || toolsOnly) && (!needsComparison || baseRef.trim() && headRef.trim()) &&
        validation?.length===0 && !editor?.conflicts && !busy;
    const n = draft?.nodes.find(n=>n.id===selected);
    function patchNode(fields) {
        setDraft(prev=>({...prev,nodes:prev.nodes.map(node=>node.id===selected ? {...node,...fields} : node)}));
    }
    function changeNode(prop,value) {patchNode({[prop]:value||null});}
    const actions = (title,glyph,action,disabled=false,primary=false)=>html`<button type="button" className=${primary?"fx-button primary":"fx-button"} onClick=${action} disabled=${disabled}>${icon(glyph)}${title}</button>`;
    function tool(title,glyph,action) {return html`<button type="button" className="fx-tool" title=${title} aria-label=${title} onClick=${action}>${icon(glyph)}</button>`;}
    const pickRun = id=>{select(null);choose(id);setDrawer("details");setPalette(false);};
    return html`<section className=${"fx-app "+(theme.dark?"fx-dark":"fx-light")} style=${{fontFamily:theme.fontFamily}}>
        <style>${styles}</style>
        <header className="fx-header"><div className="fx-brand"><span>${icon("workflow",20)}</span>Factory</div>
            <nav aria-label="Factory-Ansicht">${[["edit","Workflow","workflow"],["runs","Läufe","history"]].map(([key,title,glyph])=>html`<button key=${key} aria-pressed=${mode===key} onClick=${()=>switchMode(key)}>${icon(glyph)}${title}</button>`)}</nav>
            <div className="fx-actions">${proposals.length>0 && actions("Vorschläge ("+proposals.length+")","inbox",()=>setDrawer("proposals"))}${mode==="edit" && draft && html`${actions(dirty?"Änderungen speichern":"Speichern","save",()=>invoke("save",{graph:draft}),busy||orphaned||!dirty||!!editor.conflicts)}
                ${actions("Lauf starten","play",()=>{setDrawer("start");setPalette(false);},busy || orphaned,true)}`}</div>
        </header>
        <div className=${"fx-work "+(palette?"show-palette":"")}>
          <div className="fx-mobiletools">${tool(mode==="edit"?"Bausteine anzeigen":"Läufe anzeigen","panel-left",()=>setPalette(!palette))}</div>
          <div className="fx-sidebar">${mode==="edit" ? html`${workflowOptions.size>0 && html`<label className="fx-form">Workflow<select value=${workflow} disabled=${busy}
                onChange=${e=>invoke("state",{workflow:e.target.value})}>
                ${[...workflowOptions].map(id=>html`<option value=${id} key=${id}>${workflowTitle(id)}</option>`)}</select></label>`}
            ${actions("Workflows verwalten","folders",()=>openManager(),busy || !loaded)}
            ${orphaned && html`<p className="fx-hint">Dieser Entwurf hat lokale Änderungen. Über „Duplizieren“ kannst du sie in einem neuen Workflow sichern.</p>`}
            ${draft && html`
            <h2>Bausteine</h2><p className="fx-hint">Auf die Fläche ziehen oder anklicken.</p>
            ${[["Ablauf",["start","gate","decision","quality","end"]],["Agenten",["prompt","analysis","pool","plan","implement","review","check"]]].map(([group,kinds])=>html`<section key=${group}><h3>${group}</h3>
            ${kinds.map(k=>html`<button key=${k} className=${"fx-palette fx-"+tones[k]} draggable disabled=${!draft} onDragStart=${e=>{e.dataTransfer.setData("text/plain",k);e.dataTransfer.effectAllowed="copy";}}
                onClick=${()=>{const rect=surface.current.getBoundingClientRect();const point=flow.current?.screenToFlowPosition({x:rect.left+rect.width*.38,y:rect.top+rect.height*.42}) || {x:0,y:0};
                addBlock(k,point,draft,setDraft,inspect);setPalette(false);}}><span className="fx-symbol">${icon(symbols[k])}</span><span>${names[k]}</span>${icon("grip-vertical",13)}</button>`)}</section>`)}
            ${draft?.nodes.some(n=>n.kind==="pool") && html`<details className="fx-profiles"><summary>Profile für den Pool</summary>
                <p className="fx-hint">Profil auf einen Agentenpool ziehen.</p>
                ${profiles.map(p=>html`<div key=${p} className="fx-profile-chip" draggable onDragStart=${e=>{
                    e.dataTransfer.setData("application/x-codealta-profile",p);e.dataTransfer.effectAllowed="copy";
                }}>${icon("user-round",13)}${p}</div>`)}</details>`}
            <div className="fx-bottom">${actions("Einstellungen","settings-2",()=>{setDrawer("settings");setPalette(false);})}</div>`}`
            : html`<h2>Projektläufe</h2>${runs.length===0 && html`<p className="fx-hint">Hier erscheinen gestartete Läufe.</p>`}
                ${runs.map(r=>html`<button className="fx-run-item" aria-pressed=${current===r.id} key=${r.id} onClick=${()=>pickRun(r.id)}><b>${r.task}</b><small>${workflowTitle(r.workflow || "import")}${r.issue && " · #"+r.issue.number}</small>
                    ${r.targetBranch && html`<small title=${r.targetBranch}>${r.targetBranch}</small>`}
                    ${r.targetCommit && html`<small title=${r.targetCommit}>${r.targetCommit.slice(0,12)}</small>`}
                    <small>${states[r.status]}</small></button>`)}
                <div className="fx-bottom">${actions("Aktualisieren","refresh-cw",()=>invoke("refresh"),busy)}</div>`}</div>
          <main className="fx-board" ref=${surface}>
            ${(mode==="edit" ? draft : run) && html`<${Diagram} key=${current || workflow} graph=${run?.graph || draft} setGraph=${setDraft} flow=${flow} run=${run} selected=${selected} select=${run?id=>{select(id);setDrawer(id?"details":"");}:inspect}/>`}
            ${(draft || run) && html`<div className="fx-board-tools">${tool("Gesamten Ablauf anzeigen","scan",fit)}
            ${mode==="edit" && draft?.nodes.length>0 && tool("Blöcke anordnen","layout-grid",()=>{setDraft(arranged(draft));fit();})}
            ${run && tool("Laufdetails","panel-right-open",()=>setDrawer("details"))}</div>`}
            ${mode==="edit" && loaded && !draft && !drawer && html`<div className="fx-empty fx-welcome">${icon("workflow",30)}
                <strong>${catalog.length?"Alle Workflows sind archiviert":"Noch kein Workflow in diesem Projekt"}</strong>
                ${actions("Workflow anlegen","plus",()=>openManager("new"),busy,true)}</div>`}
            ${draft && mode==="edit" && !draft.nodes.length && html`<div className="fx-empty">${icon("mouse-pointer-2",24)}<strong>Ersten Baustein hinzufügen</strong><span>Wähle „Start“ in der Palette.</span></div>`}
            ${(drawer && (mode==="edit" || run || drawer==="proposals") || error || editor?.conflicts || workerError || migrationErrors.length>0) && html`<aside className="fx-inspector">
              <div className="fx-inspect-head"><h2>${drawer==="workflows"?"Workflows verwalten":drawer==="proposals"?"Änderungsvorschläge · "+workflow:drawer==="node"?names[n?.kind]||"Baustein":drawer==="start"?"Neuer Lauf":drawer==="settings"?"Workflow-Einstellungen":drawer==="modelProfiles"?"Modellprofile":run?(selected?names[run.graph.nodes.find(v=>v.id===selected)?.kind]:"Laufdetails"):"Status"}</h2>
                ${tool("Schließen","x",()=>{setDrawer("");select(null);setError("");})}</div>
            ${editor?.conflicts && html`<div role="alert">Diese Felder wurden im Editor und im gespeicherten Entwurf geändert: ${editor.conflicts.join(", ")}.</div>
                <button onClick=${()=>updateEditor(workflow,prev=>resolveDraft(prev,true))}>Gespeicherte Konfliktwerte übernehmen</button>
                <button onClick=${()=>updateEditor(workflow,prev=>resolveDraft(prev,false))}>Eigene Konfliktwerte behalten</button>`}
            ${drawer==="proposals" && editor && html`<${ProposalList} items=${proposals} editor=${editor} busy=${busy} invoke=${invoke}/>`}
            ${migrationErrors.map(msg=>html`<p key=${msg} role="alert">${msg}</p>`)}
            ${workerError && html`<p role="alert">${workerError}</p><button disabled=${busy} onClick=${()=>invoke("restart")}>Worker neu starten</button>`}
            ${error && html`<p role="alert" style=${{whiteSpace:"pre-wrap"}}>${error}</p>`}
            ${error && !draft && html`<button onClick=${()=>invoke("state")}>Erneut laden</button>`}
            ${drawer==="workflows" && html`
                ${form==="archive" ? html`<p>„${workflowTitle(workflow)}“ archivieren? Bisherige Läufe bleiben abrufbar.</p>
                    ${actions("Archivieren bestätigen","archive",()=>invoke("archive",{draftVersion:editor.version}),busy)}
                    ${actions("Abbrechen","x",()=>openManager())}` :
                form ? html`<form className="fx-form" onSubmit=${e=>{
                    e.preventDefault();
                    if (!title.trim() || busy) return;
                    void invoke(form==="rename"?"rename":"create",{name:title.trim(),
                        graph:form==="copy"?draft:null,draftVersion:form==="rename"?editor.version:null});
                }}>
                    <label>${form==="copy"?"Name der Kopie":form==="rename"?"Neuer Anzeigename":"Workflow-Name"}
                        <input autoFocus maxLength="100" placeholder="z. B. PR-Review" value=${title} onChange=${e=>setTitle(e.target.value)}/></label>
                    <button className="fx-button primary" type="submit" disabled=${busy || !title.trim()}>${form==="rename"?"Namen speichern":form==="copy"?"Kopie anlegen":"Anlegen"}</button>
                    <button type="button" onClick=${()=>openManager()}>Abbrechen</button>
                </form>` : html`
                    ${actions("Workflow anlegen","plus",()=>openManager("new"),busy,true)}
                    ${workflow && draft && html`<h3>${workflowTitle(workflow)}</h3><small>Workflow-ID · ${workflow}</small>
                        ${actions("Umbenennen","pencil",()=>openManager("rename"),busy || orphaned)}
                        ${actions("Duplizieren","copy",()=>openManager("copy"),busy)}
                        ${actions("Archivieren","archive",()=>openManager("archive"),busy || dirty || orphaned)}
                        ${dirty && html`<small>Vor dem Archivieren die Änderungen speichern.</small>`}`}
                    ${catalog.some(item=>item.archived) && html`<h3>Archiv</h3>
                        ${catalog.filter(item=>item.archived).map(item=>html`<div className="fx-archive-item" key=${item.id}>
                            <strong>${item.title}</strong>${actions("Wiederherstellen","archive-restore",()=>invoke("restore",{workflow:item.id}),busy)}</div>`)}`}
                `}`}
            ${draft && mode==="edit" && drawer==="node" && n && html`<p className="fx-hint">${descriptions[n.kind]}</p>
                ${["decision","check","analysis","pool","quality","prompt"].includes(n.kind) && html`<label>Bezeichnung<input placeholder=${names[n.kind]} value=${n.label||""} onChange=${e=>changeNode("label",e.target.value)}/></label>`}
                ${n.kind==="decision" && html`<label>Entscheidungsart<select value=${n.mode} onChange=${e=>changeNode("mode",e.target.value)}>
                    <option value="agent">Agent mit Prompt</option><option value="paths">Dateipfadregel</option></select></label>`}
                ${n.kind==="decision" && n.mode==="paths" && html`<label>Pfadmuster · eines pro Zeile<textarea rows="3" placeholder=${"frontend/**\n**/*.css"} value=${n.patterns||""} onChange=${e=>changeNode("patterns",e.target.value)}/></label>`}
                ${(n.kind==="prompt" || n.kind==="analysis" || n.kind==="check" || n.kind==="decision" && n.mode==="agent") && html`<label>${n.kind==="prompt"?"Prompt":n.kind==="analysis"?"Analyseauftrag":n.kind==="check"?"Prüfauftrag":"Entscheidungsfrage"}<textarea rows="4" placeholder=${n.kind==="prompt"?"Was soll das Modell bearbeiten?":n.kind==="analysis"?"Welche Arbeitspakete sind nötig und was hängt wovon ab?":n.kind==="check"?"Führe die Playwright-Suite aus.":"Beeinflusst der PR einen im Browser sichtbaren Ablauf?"} value=${n.prompt||""} onChange=${e=>changeNode("prompt",e.target.value)}/></label>`}
                ${n.kind==="decision" && n.mode==="agent" && html`<label>Bei unklarer Antwort<select value=${n.fallbackDecision==null?"stop":String(n.fallbackDecision)}
                    onChange=${e=>patchNode({fallbackDecision:e.target.value==="stop"?null:e.target.value==="true"})}>
                    <option value="stop">Lauf anhalten</option><option value="true">Ja-Pfad nehmen</option><option value="false">Nein-Pfad nehmen</option></select></label>`}
                ${(agent(n.kind) || n.kind==="decision" && n.mode==="agent") && html`<label>Schrittanweisungen<textarea rows="4" value=${n.instructions||""} onChange=${e=>changeNode("instructions",e.target.value)}/></label>
                    <${CastSelect} label="Agentenprofil (Prompt)" options=${profiles} value=${n.profile} change=${v=>changeNode("profile",v)}/>
                    <${ModelSelection} key=${n.id} store=${modelProfiles} node=${n} defaultId=${draft.defaultModelProfileId}
                        change=${patchNode} manage=${manageModels}/>`}
                ${n.kind==="quality" && html`<label>Programm<input placeholder="dotnet" value=${n.program||""} onChange=${e=>changeNode("program",e.target.value)}/></label>
                    <label>Argumente · eins pro Zeile<textarea rows="4" placeholder=${"format\n--verify-no-changes"} value=${(n.arguments||[]).join("\n")}
                        onChange=${e=>patchNode({arguments:e.target.value?e.target.value.split("\n"):[]})}/></label>
                    <label>Zeitlimit in Sekunden<input type="number" min="1" value=${n.timeoutSeconds??600} onChange=${e=>patchNode({timeoutSeconds:Number(e.target.value)})}/></label>
                    <p className="fx-hint">Ohne Fehlerkante hält ein fehlgeschlagenes Gate den Lauf an.</p>`}
                ${n.kind==="pool" && html`<${PoolEditor} key=${n.id} node=${n} profiles=${profiles} change=${patchNode}/>
                    <label>Gemeinsame Pool-Anweisungen<textarea rows="3" value=${n.instructions||""} onChange=${e=>changeNode("instructions",e.target.value)}/></label>
                    <${ModelSelection} key=${n.id} store=${modelProfiles} node=${n} defaultId=${draft.defaultModelProfileId}
                        change=${patchNode} manage=${manageModels}/>`}
                ${n.kind==="check" && actions("In Quality Gate umwandeln","terminal",()=>setDraft(g=>({...g,
                    nodes:g.nodes.map(v=>v.id===n.id?{id:v.id,kind:"quality",label:v.label,x:v.x,y:v.y,program:"",arguments:[],timeoutSeconds:600}:v),
                    edges:g.edges.map(e=>e.from===n.id && e.port==="next"?{...e,port:"pass"}:e)
                })))}
                ${actions("Baustein entfernen","trash-2",()=>{setDraft({...draft,nodes:draft.nodes.filter(v=>v.id!==n.id),edges:draft.edges.filter(e=>e.from!==n.id&&e.to!==n.id)});inspect(null);})}`}
            ${draft && mode==="edit" && drawer==="settings" && html`<label>Workflow-Kontext<textarea rows="5" value=${draft.context||""} onChange=${e=>setDraft({...draft,context:e.target.value||null})}/></label>
                <label>Maximale Nacharbeitsrunden<input type="number" min="0" value=${draft.maxRework} onChange=${e=>setDraft({...draft,maxRework:Number(e.target.value)})}/></label>
                <${ModelSelection} store=${modelProfiles} defaultId=${draft.defaultModelProfileId}
                    change=${fields=>setDraft(prev=>({...prev,...fields}))} manage=${manageModels}/>`}
            ${mode==="edit" && drawer==="modelProfiles" && html`<${ModelProfileManager} store=${modelProfiles} back=${()=>setDrawer(returnDrawer)}/>`}
            ${draft && mode==="edit" && drawer==="start" && html`<label>GitHub-Issue (optional)<input inputMode="numeric" placeholder="42" value=${issue} onChange=${e=>setIssue(e.target.value.trim())}/></label>
                ${issue && !validIssue && html`<p role="alert">Eine positive Issue-Nummer eingeben.</p>`}
                <label>${issue || toolsOnly?"Zusätzlicher Arbeitsauftrag (optional)":needsChanges?"Arbeitsauftrag / PR-Beschreibung":"Arbeitsauftrag"}<textarea rows="4" placeholder="Was soll das Team umsetzen?" value=${task} onChange=${e=>setTask(e.target.value)}/></label>
                <label>Zielbranch (optional)<input placeholder="main" value=${targetBranch} onChange=${e=>setTargetBranch(e.target.value)}/></label>
                ${needsChanges && html`<label>PR-Basis (lokale Git-Referenz)<input placeholder="origin/main" value=${baseRef} onChange=${e=>setBaseRef(e.target.value)}/></label>
                    <label>PR-Head (lokale Git-Referenz)<input value=${headRef} onChange=${e=>setHeadRef(e.target.value)}/></label>`}
                ${validation?.map((e,i)=>html`<div key=${i} role="alert">${e}</div>`)}
                ${actions("Auftrag starten","play",startRun,!canStart,true)}`}
            ${run && drawer!=="proposals" && html`<div className="fx-state"><span></span>${states[run.status]}</div><p>${run.task}</p>
                <div className="fx-meta">${run.runtime && html`<span>${run.runtime}</span>`}<span>${names[run.graph.nodes.find(v=>v.id===run.node)?.kind] || run.node}</span><span>Nacharbeit · ${run.round}</span></div>
                ${(run.graph.context || runNode?.instructions || runNode?.prompt) && html`<details className="fx-briefing"><summary>Anweisungen dieses Laufs</summary>
                    ${run.graph.context && html`<h3>Workflow-Kontext</h3><p>${run.graph.context}</p>`}
                    ${runNode?.instructions && html`<h3>Schrittanweisungen · ${runNode.id}</h3><p>${runNode.instructions}</p>`}
                    ${runNode?.prompt && html`<h3>Prompt · ${runNode.id}</h3><p>${runNode.prompt}</p>`}</details>`}
                ${run.runtime==="Elsa" && run.elsaOutput && html`<details className="fx-briefing" open><summary>Modellergebnis</summary><p>${run.elsaOutput}</p></details>`}
                ${run.plan && html`<details className="fx-plan" open=${run.status==="approval"}><summary>${run.approvedRevision?"Freigegebener Plan":"Plan prüfen"}</summary><p>${run.plan.goal}</p><ul>${run.plan.criteria.map((c,i)=>html`<li key=${i}>${c}</li>`)}</ul></details>`}
                ${run.reason && html`<p style=${{whiteSpace:"pre-wrap"}}>${run.reason}</p>`}
                ${run.status==="approval" && html`<${Approval} key=${run.revision} run=${run} profiles=${profiles} busy=${busy} invoke=${invoke}/>`}
                ${["blocked","invalid","failed"].includes(run.status) && run.actorSession &&
                    html`<button onClick=${()=>alta.host.openSession(run.actorSession)}>${icon("messages-square",15)}In Session besprechen</button>
                    <p className="fx-hint">Kläre die offene Frage in der zugewiesenen Session. Der Agent kann das Ergebnis für diesen Versuch senden.</p>
                    <details><summary>Befehl für diesen Versuch</summary>
                    ${run.graph.nodes.some(n=>n.id===run.node && n.kind==="decision") ?
                        html`<code>alta factory decide --attempt ${run.attempt} --value true</code><p>Für den Nein-Pfad false einsetzen.</p>` :
                        html`<code>alta factory complete --attempt ${run.attempt} --stdin</code><p>Das Ergebnis als JSON für diesen Schritt übergeben.</p>`}</details>`}
                ${["limit","blocked","failed","invalid"].includes(run.status) && html`<button disabled=${busy} onClick=${()=>invoke("resume",{id:current,revision:run.revision})}>
                    ${run.status==="limit"?"Weitere Nacharbeit freigeben":"Neuen Versuch starten"}</button>`}
                ${run.status==="uncertain" && html`<button disabled=${busy} onClick=${()=>invoke("tick",{id:current})}>Belege erneut abgleichen</button>
                    ${run.candidates.map(c=>html`<button key=${c.session} disabled=${busy} onClick=${()=>invoke("bind",{id:current,revision:run.revision,session:c.session})}>Session ${c.session} zuordnen</button>`)}`}
                ${(run.gateExecutions||[]).filter(g=>!selected || selected===g.node).map(g=>html`<details className="fx-briefing" key=${g.attempt} open=${!!g.error || g.result?.exitCode!==0}>
                    <summary>${g.program} · ${g.result ? "Exit-Code "+g.result.exitCode : "Fehler"}</summary>
                    <p>${g.directory}</p><pre>${JSON.stringify([g.program,...g.arguments])}</pre>
                    ${g.error && html`<p>${g.error}</p>`}${g.result?.stdout && html`<strong>stdout</strong><pre>${g.result.stdout}</pre>`}
                    ${g.result?.stderr && html`<strong>stderr</strong><pre>${g.result.stderr}</pre>`}
                    ${g.result?.truncated && html`<small>Ausgabe gekürzt</small>`}</details>`)}
                <${PoolProgress} run=${run} selected=${selected} openSession=${id=>alta.host.openSession(id)}/>
                <${History} run=${run} selected=${selected} openSession=${id=>alta.host.openSession(id)}/>`}
        </aside>`}</main></div></section>`;
}
