import {language, said, t, watchLanguage} from "./i18n.js";
import {onPath, useLineGesture, useTokenGesture} from "./line-gesture.js";
import {changeDraft, travel} from "./history.js";
import {setPath} from "./line-edit.js";
import {cardSize, presentation, updateBlock, BLOCK, END, ERROR, START, addBlock, connect, copyOf, disconnect, withPresets, edgeKey, emptyWorkflow, extract, latestBlocks, layoutOf, openPorts, paste, placeAfter, problemsOf, removeBlock, routesOf, subflowState, viewOf, autoArrange, setSide, reposition, reconnect} from "./graph.js";
import {useEffect, useMemo, useRef, useState, useSyncExternalStore} from "react";
import {Callout, NonIdealState, Spinner, Tag} from "@blueprintjs/core";
import {Background, ControlButton, Controls, MarkerType, ReactFlow} from "@xyflow/react";
import {html, useAlta, useRpc, useVisible} from "codealta";
import {styles} from "./styles.js";
import {at, cleanupText, continuable, continuedTo, countersOf, countsOf, escalationOf, flowOf, groupRuns, pointsOf, previewChange, previewRun, resetAnswered, resetSaid, roundType, subflowChoices, stands as runStands, versionsApart} from "./runs.js";
import {gateResult} from "./outputs.js";
import {Action, Field, Segmented, Select, Text, icon, rich} from "./controls.js";
import {stops, workflowName, fitOptions, attempts, span} from "./catalog.js";
import {types, lines, Legend, detailOf} from "./board.js";
import {announcement, massesOf, standsAt, tokenLine} from "./tokens.js";
import {Masses} from "./mass.js";
import {WorkflowSettings, ModelProfiles, SubflowMaker, EndsPanel, Inspector} from "./inspector.js";
import {Palette} from "./palette.js";
import {RunsOverview, RunHead, StepView, RunPanel} from "./runview.js";
import {AttemptDecision} from "./invocations.js";
import {invocationNode, recordedEdge} from "./graph.js";
import {StartDialog, CancelDialog, CleanupDialog} from "./dialogs.js";
import {ContinuePanel, PreviewBand, counterLine, counterText, placeName, useContinuePreview} from "./continue.js";
import {Insights} from "./insights.js";

// What the canvas lets the host open: a script of the workflow is a plain file name, a preset a Markdown file in a
// folder of agents. Nothing else, such as a name with ../ in it, goes to the host.
const scriptName = /^[A-Za-z0-9_-][A-Za-z0-9._-]*\.(ts|js)$/;
const presetPath = /[\\/]agents[\\/][^\\/]+\.md$/;

// React Flow hears its keys in the whole window, also while the tab is hidden, and its guard for fields does not know an
// editor that is a textbox, such as the prompt of CodeAlta. So it gets neither Space (dragging pans the board) nor
// Backspace, which the keys of the canvas take. It keeps Shift and Cmd/Ctrl: a textbox types the same with them heard here,
// and they mark blocks while the prompt has the focus. A key code must not come and go with the focus or the tab: when it
// goes while its key is down, React Flow takes the key for pressed from then on.
const boardKeys = {panActivationKeyCode: null, deleteKeyCode: null};

// Where the canvas of a project was, kept on this computer.
const viewKey = alta => "factory.view." + (alta.context?.projectId ?? "");
// What is wrong with the workflow, in a list under the bar: a click shows the block.
function ProblemList({problems, definition, show}) {
    const typeOf = id => id === START ? "start" : definition.blocks.find(b => b.id === id)?.type;
    return html`<div className="ff-popover ff-pop-right" role="dialog" aria-label=${t("Problems")}>
        <h4>${t("Problems of this workflow")}</h4>
        ${problems.map((problem, index) => {
            const text = problem.port ? null : said(problem.message);
            const named = problem.block && text?.startsWith(problem.block + ":");
            return html`<button type="button" key=${index} className="ff-problem-row" onClick=${() => show(problem.block)}>${icon("triangle-alert", 15)}
                <span>${problem.port ? html`<b>${problem.block}</b>: ${rich("port {port} is not connected", {port: html`<code>${problem.port}</code>`})}`
                    : named ? html`<b>${problem.block}</b>${text.slice(problem.block.length)}` : text}</span>
                <small>${problem.port ? t(stops[typeOf(problem.block)] ?? stops.agent) + " " : ""}${problem.block ? t("Click to show the block.") : ""}</small></button>`;
        })}
        <p className="ff-hint ff-pop-note">${t("Save still writes the file; runs refuse to start until the problems are fixed.")}</p></div>`;
}
// What can be done with the workflow chosen in the bar: rename or move it, duplicate it, delete it.
function WorkflowMenu({name, popup, setPopup, ready, busy, create, rename, duplicate, remove, settings}) {
    const [renaming, setRenaming] = useState(name);
    useEffect(() => { setRenaming(name); }, [name, popup]);
    const why = ready ? undefined : t("Save or discard the changes first.");
    return html`<span className="ff-pop-anchor">
        <${Action} variant="minimal" symbol="ellipsis" className="ff-pop-button" aria-label=${t("Workflow actions")} title=${t("Workflow actions")} aria-expanded=${popup != null}
            onClick=${() => setPopup(popup ? null : "menu")}/>
        ${popup === "menu" && html`<div className="ff-popover ff-menu" role="menu" onKeyDown=${e => {
                // Up and down move along the items, Escape closes the menu.
                if (e.key === "Escape") { setPopup(null); return; }
                if (e.key !== "ArrowDown" && e.key !== "ArrowUp") return;
                e.preventDefault();
                const items = [...e.currentTarget.querySelectorAll("[role=menuitem]:not([disabled])")];
                const at = items.indexOf(globalThis.document.activeElement);
                items[(at + (e.key === "ArrowDown" ? 1 : -1) + items.length) % items.length]?.focus();
            }}>
            <${Action} variant="minimal" role="menuitem" symbol="plus" disabled=${!ready || busy} title=${why} onClick=${() => { setPopup(null); create(); }} text=${t("New workflow")}/>
            <div className="ff-menu-sep"></div>
            <${Action} variant="minimal" role="menuitem" symbol="pencil" autoFocus=${ready && !busy} disabled=${!ready || busy} title=${why} onClick=${() => setPopup("rename")} text=${t("Rename or move…")}/>
            <${Action} variant="minimal" role="menuitem" symbol="copy" disabled=${!ready || busy} title=${why} onClick=${() => { setPopup(null); duplicate(); }} text=${t("Duplicate")}/>
            <${Action} variant="minimal" role="menuitem" symbol="trash-2" intent="danger" disabled=${!ready || busy} title=${why} onClick=${() => setPopup("delete")} text=${t("Delete workflow…")}/>
            <div className="ff-menu-sep"></div>
            <${Action} variant="minimal" role="menuitem" symbol="settings" autoFocus=${!ready || busy} onClick=${() => { setPopup(null); settings(); }} text=${t("Factory settings…")}/></div>`}
        ${popup === "rename" && html`<div className="ff-popover ff-menu-form" role="dialog" aria-label=${t("Rename or move…")}>
            <${Field} label=${t("Name of the workflow")}><${Text} autoFocus value=${renaming} change=${setRenaming} spellCheck=${false}
                onKeyDown=${e => { if (e.key === "Enter" && workflowName.test(renaming.trim()) && renaming.trim() !== name) rename(renaming.trim()); if (e.key === "Escape") setPopup(null); }}/><//>
            <p className="ff-hint" style=${{marginTop: 4}}>${rich("A name that starts with {shared} moves it to the shared workflows.", {shared: html`<code>shared/</code>`})}</p>
            <div className="ff-actions"><${Action} intent="primary" disabled=${busy || !workflowName.test(renaming.trim()) || renaming.trim() === name} onClick=${() => rename(renaming.trim())} text=${t("Rename")}/>
                <${Action} variant="minimal" onClick=${() => setPopup(null)} text=${t("Cancel")}/></div></div>`}
        ${popup === "delete" && html`<div className="ff-popover ff-menu-form" role="dialog" aria-label=${t("Delete workflow…")}>
            <p>${rich("Delete the workflow {name}? Its folder goes, with its scripts.", {name: html`<b>${name}</b>`})}</p>
            <div className="ff-actions"><${Action} intent="danger" disabled=${busy} onClick=${remove} text=${t("Confirm delete")}/>
                <${Action} variant="minimal" onClick=${() => setPopup(null)} text=${t("Cancel")}/></div></div>`}
    </span>`;
}
function parse(text) {
    try { return {...emptyWorkflow(), ...JSON.parse(text)}; } catch { return emptyWorkflow(); }
}
export default function FactoryFlow() {
    const alta = useAlta();
    const visible = useVisible();
    useSyncExternalStore(watchLanguage, language);

    const state = useRpc("state", {});
    const migration = useRpc("migration.needed", {});
    const updates = useRpc("updates.status", {});
    const updateTitle = updates.data?.available ? t("Factory {version} available · Open settings", {version: updates.data.latest}) : null;
    // Where the canvas of this project was: the view, the workflow, the run and how the runs are grouped. It comes back
    // when the canvas opens again, in a window of its own as well: the windows share their storage. The filters of the
    // runs do not: a filter from long ago would hide runs without anybody noticing.
    const [saved] = useState(() => { try { return JSON.parse(globalThis.localStorage?.getItem(viewKey(alta)) ?? "null") ?? {}; } catch { return {}; } });
    const [name, setName] = useState(saved.name ?? null);
    const [draft, setDraft] = useState(null);       // {name, version, definition, errors, dirty, fresh}; raw source instead of definition for read-only files
    // A new workflow has no file to read until it is saved.
    const unsaved = draft?.fresh === true;
    const readInput = useMemo(() => ({name: unsaved ? null : name}), [name, unsaved]);
    const document = useRpc("workflow.read", readInput);
    const runs = useRpc("runs.list", {});
    const [runId, setRunId] = useState(saved.runId ?? null);
    const runInput = useMemo(() => ({runId}), [runId]);
    const run = useRpc("runs.get", runInput);
    const catalog = useRpc("catalog", {});
    const presets = useRpc("presets.list", {});
    const models = useRpc("models.list", {});
    const automations = useRpc("automations.list", {});
    const projectSettings = useRpc("project.settings", {});

    const [selected, select] = useState(null);
    // A connection started by a click on a port: {from, port}; a click on a block ends it there.
    const [pending, setPending] = useState(null);
    // A menu under the bar or the attachment chooser on the board.
    const [popup, setPopup] = useState(null);
    useEffect(() => {
        if (!popup) return;
        const away = e => { if (!e.target.closest?.(".ff-popover, .ff-pop-button, .ff-pop-anchor")) setPopup(null); };
        globalThis.document.addEventListener("mousedown", away);
        return () => globalThis.document.removeEventListener("mousedown", away);
    }, [popup]);
    useEffect(() => { setPopup(null); setPending(null); }, [name]);
    // The blocks marked on the board.
    const [marked, setMarked] = useState([]);
    // In a run, the subflows open over the board, each inside the one before; in the editor, the workflows to go back to.
    const [layers, setLayers] = useState([]);
    const [attemptView, setAttemptView] = useState(null);
    const [trail, setTrail] = useState([]);
    // The clipboard of the canvas outlives a change of workflow, so blocks move between workflows and subflows.
    const [clipboard, setClipboard] = useState(null);
    const [hover, setHover] = useState(null);
    const [measurements, setMeasurements] = useState({});
    const [conflict, setConflict] = useState(false);
    const [failure, setFailure] = useState(null);
    const [busy, setBusy] = useState(false);
    const [creating, setCreating] = useState(null);
    const [managing, setManaging] = useState(false);
    // The editor shows one workflow; the runs are all runs of the project, and one of them on its workflow.
    // Insights counts the runs of the project, per workflow.
    const [view, setView] = useState(["runs", "insights"].includes(saved.view) ? saved.view : "editor");
    const [listing, setListing] = useState({filter: "all", query: "", workflow: "", group: saved.group ?? "status",
        subflows: subflowChoices.includes(saved.subflows) ? saved.subflows : "all"});
    const [starting, setStarting] = useState(false);
    const [cleaning, setCleaning] = useState(false);
    const [cancelling, setCancelling] = useState(null);    // the run a person is about to cancel
    // The preview of continuing the run shown, while it is open: {runId, entries, moving, key, back, way}, the blocks named
    // to go on at (a block of the run, for "Continue from here…"), whether it opens with its token to move (a run that
    // stands, the view "Manipulate"), a new key for each opening, what had the focus before, and the way it was opened by
    // (data-continue of its button: head, notice or block).
    const [continuing, setContinuing] = useState(null);
    // The step read over the board of its run: {id, block, round}; round null for the newest of the block.
    const [viewing, setViewing] = useState(null);
    // The decision inside a subflow of the run shown that is read: {run, invocation, block, round}, without block and round
    // the first that waits in that attempt.
    const [deciding, setDeciding] = useState(null);
    // The definitions of the runs the overview shows that are not over, read once each: a run keeps its definition.
    const [plans, setPlans] = useState({});
    // The palette and the inspector of the editor can make room for the graph, as the panes of an artifact.
    const [sides, setSides] = useState({palette: true, panel: true});
    const [now, setNow] = useState(Date.now());

    const workflows = state.data?.workflows ?? [];
    useEffect(() => {
        if (name == null && workflows.length > 0) setName(workflows[0].name);
    }, [name, workflows.length]);
    // A workflow or run kept from before that is gone since gives way to the first workflow and the list of the runs.
    useEffect(() => {
        if (state.data && name != null && name === saved.name && !workflows.some(w => w.name === name)) setName(workflows[0]?.name ?? null);
    }, [state.data]);
    useEffect(() => {
        if (runs.data && runId != null && runId === saved.runId && !runs.data.some(r => r.id === runId)) setRunId(null);
    }, [runs.data]);
    useEffect(() => {
        try { globalThis.localStorage?.setItem(viewKey(alta), JSON.stringify({view, name: draft?.fresh ? saved.name : name, runId, group: listing.group, subflows: listing.subflows})); }
        catch { /* A window without storage forgets it. */ }
    }, [view, name, runId, listing.group, listing.subflows, draft?.fresh]);

    // What was read becomes the draft, unless the draft has changes of its own. A draft without changes
    // takes the faults of what was read: they change when a model profile is added or renamed.
    const read = document.data;
    useEffect(() => {
        if (!read || read.name !== name) return;
        setDraft(current => current && current.name === name && current.dirty ? current
            : current && current.name === name && current.version === read.version ? {...current, errors: read.errors}
            : {name, version: read.version, definition: read.readOnly ? null : parse(read.definition), source: read.readOnly ? read.definition : null, errors: read.errors, dirty: false, fresh: false});
    }, [read, name, draft == null]);

    // The service announces a change; a run that is in progress is read again at intervals too.
    const reload = useRef(null);
    reload.current = () => { runs.reload(); run.reload(); };
    const reworkflows = useRef(null);
    reworkflows.current = () => { state.reload(); document.reload(); migration.reload(); };
    const restate = useRef(null);
    restate.current = () => { reworkflows.current(); models.reload(); presets.reload(); };
    useEffect(() => { if (visible) reworkflows.current(); }, [visible, view]);
    useEffect(() => {
        let stop = [], gone = false, turn = 0, retry;
        const listen = async () => {
            const mine = ++turn;
            clearTimeout(retry);
            try {
                const offs = [await alta.rpc.subscribe("run.changed", () => reload.current()),
                    await alta.rpc.subscribe("updates.changed", () => updates.reload()),
                    await alta.rpc.subscribe("workflows.changed", () => reworkflows.current()),
                    await alta.rpc.subscribe("state.changed", () => { restate.current(); reload.current(); })];
                if (gone || mine !== turn) { offs.forEach(off => off()); return; }
                stop.forEach(off => off());
                stop = offs;
                reload.current();   // what was announced while nobody listened
                reworkflows.current();
            } catch {
                if (!gone && mine === turn) retry = setTimeout(listen, 1000);
            }
        };
        listen();
        // The window drops the connection at times, and the subscriptions go with it: listen again.
        const unwatch = alta.rpc.connected.subscribe(() => { if (!alta.rpc.connected.value) listen(); });
        return () => { gone = true; clearTimeout(retry); unwatch(); stop.forEach(off => off()); };
    }, [alta]);
    const active = view === "runs" && (runId ? ["running", "queued"].includes(run.data?.status) : (runs.data ?? []).some(r => r.status === "running" || r.status === "queued"));
    useEffect(() => {
        if (!visible || !active) return;
        // The times that are shown go on, and what an announcement missed is read.
        const clock = setInterval(() => setNow(Date.now()), 5000);
        const timer = setInterval(() => reload.current(), 10000);
        return () => { clearInterval(clock); clearInterval(timer); };
    }, [visible, active]);

    // A call of the plugin. The window drops the connection at times, as when the plugin is reloaded, and the next call
    // connects again: the call is sent again under the same id, so the plugin answers it once however often it arrives.
    const call = async (method, input) => {
        const request = {...input, requestId: Date.now() + "-" + Math.random().toString(36).slice(2)};
        for (let attempt = 1; ; attempt++) {
            try { return await alta.rpc.invoke(method, request, {signal: alta.closed}); }
            catch (error) {
                if (error.code !== "connection_closed" || attempt === attempts) throw error;
                await new Promise(resolve => setTimeout(resolve, 150 * attempt));
            }
        }
    };
    // An action of the canvas: busy while it is sent, and what went wrong said over the canvas.
    const invoke = async (method, input, refresh = true) => {
        setBusy(true);
        setFailure(null);
        try {
            const result = await call(method, input);
            if (refresh) reload.current();
            return result;
        } catch (error) {
            const lost = error.code === "connection_closed";
            setFailure(lost ? t("The connection was interrupted. Repeat the action if it did not happen.") : said(error.message));
            if (lost) reload.current();
            return null;
        } finally { setBusy(false); }
    };

    const app = useRef(null);
    const typing = useRef(null);
    const extracting = useRef(false);
    const openingMigration = useRef(false);
    const [migrationDetails, setMigrationDetails] = useState(false);
    const needsMigration = migration.data?.needed ?? [];
    const uncheckedMigration = migration.data?.unchecked ?? [];
    const openMigration = async () => {
        if (openingMigration.current || draft?.dirty || conflict || migration.error || uncheckedMigration.length > 0) return;
        openingMigration.current = true;
        try {
            const session = await invoke("migration.open", {language: language(), dirty: !!draft?.dirty}, false);
            if (session) alta.host.openSession(session);
        } finally { openingMigration.current = false; }
    };
    const edit = (change, group = null) => {
        if (extracting.current) return;
        const field = globalThis.document.activeElement;
        if (!group && field?.matches("textarea, input:not([type=checkbox]):not([type=radio])") && app.current?.contains(field)) {
            const now = Date.now();
            if (typing.current?.field !== field || now - typing.current.time > 750) typing.current = {field, group: {}};
            typing.current.time = now;
            group = typing.current.group;
        }
        setDraft(current => changeDraft(current, change, group));
    };

    const save = async force => {
        if (gesture.active.current || !draft?.definition) return;
        const sent = draft.definition;
        const result = await invoke("workflow.save", {name: draft.name, definition: JSON.stringify({...sent, layout: layoutOf(sent, sizeFor(""))}),
            expectedVersion: draft.version, force}, false);
        if (!result) return;
        if (result.conflict) { setConflict(true); return; }
        setConflict(false);
        // What was changed while the save was on its way is still unsaved.
        setDraft(current => current?.name === draft.name ? {...current, version: result.version, errors: result.errors, saved: sent, group: null, dirty: current.definition !== sent, fresh: false} : current);
        reworkflows.current();
    };

    // Back to what the file says. A workflow that was never saved is gone with it.
    const discard = () => {
        setConflict(false);
        select(null);
        if (draft?.fresh) setName(null);
        setDraft(null);
        document.reload();
    };

    const create = () => {
        const fresh = creating.trim();
        if (!workflowName.test(fresh) || workflows.some(w => w.name === fresh)) return;
        setCreating(null);
        select(null);
        setName(fresh);
        setDraft({name: fresh, version: "", definition: emptyWorkflow(), errors: [], dirty: true, fresh: true});
    };

    // A run is shown on the board in place of the editor.
    // path: the attempt of a subflow to open in it, after those around it; deciding: with the decision that waits there.
    const openRun = (id, path = null, deciding = false) => {
        setRunId(id); setAttemptView(path ? {run: id, path} : null); setDeciding(deciding ? {run: id, invocation: path.at(-1)} : null);
        setView("runs"); select(null); setMarked([]); setManaging(false);
    };
    // The step of a run closes when another run is shown.
    useEffect(() => {
        if (viewing && runId && viewing.id !== runId) setViewing(null);
        if (deciding && deciding.run !== runId) setDeciding(null);
    }, [runId]);
    const readStep = (id, block) => setViewing({id, block, round: null});
    const showRuns = () => { if (view === "runs") setRunId(null); setView("runs"); select(null); setMarked([]); };
    const showInsights = () => { setView("insights"); select(null); setMarked([]); setManaging(false); };
    // Back to the editor, with the workflow of a run when one is given.
    const toEditor = flow => {
        if (flow && flow !== name) {
            if (draft?.dirty) { setFailure(t("Save the workflow first.")); return; }
            setName(flow); setDraft(null); setTrail([]);
        }
        select(null); setMarked([]); setView("editor");
    };

    const shown = view === "runs" && runId && run.data?.id === runId ? run.data : null;
    // While the run shown is previewed, its board shows the preview (boardRun): the workflow it read, the results it
    // carries and where its tokens would stand. Its head, its steps and a step read are the run's, with its own workflow.
    const previewing = shown && continuing?.runId === shown.id ? continuing : null;
    // A preview is read beside the actions of the canvas: what goes wrong with it is the preview's (useContinuePreview).
    const continuation = useContinuePreview(previewing, shown, workflows, input => call("runs.continue.preview", input), invoke);
    const boardRun = useMemo(() => previewing ? previewRun(shown, continuation.shown) : shown, [previewing, shown, continuation.shown]);
    const own = useMemo(() => shown ? parse(shown.definition) : null, [shown?.definition]);
    const ran = useMemo(() => !boardRun ? null : boardRun === shown ? own : parse(boardRun.definition), [boardRun?.definition, own]);
    const readOnly = view === "editor" && draft?.name === name && draft?.source != null;
    // In the editor, blocks that use a preset show its ports and carry it for the inspector; edits go to the draft itself.
    const definition = useMemo(() => ran ?? (view === "editor" && draft?.name === name && draft?.definition ? withPresets(draft.definition, presets.data ?? []) : null),
        [ran, view, draft, name, presets.data]);
    const editing = !shown && definition != null;
    const errors = editing ? draft.errors ?? [] : [];
    const problems = useMemo(() => editing ? problemsOf(definition, errors) : [], [editing, definition, errors]);
    const latest = boardRun ? latestBlocks(boardRun) : {};
    // What the Quality gates blocks of the run shown found, read once for each round: their marks on the board. A round
    // a preview carries is read in the run before, under the id its block has there (outputOf).
    const [gateOutputs, setGateOutputs] = useState({});
    const gateOf = round => ({runId: round.outputOf?.run ?? boardRun.id, block: round.outputOf?.block ?? round.block, round: round.round});
    const gateKey = round => { const {runId, block, round: number} = gateOf(round); return runId + "/" + block + "#" + number; };
    const gateRounds = boardRun && ran ? Object.values(latest).filter(b => (b.status === "done" || b.status === "failed") && roundType(b, ran) === "checks") : [];
    useEffect(() => {
        for (const round of gateRounds) {
            const key = gateKey(round);
            if (gateOutputs[key] !== undefined) continue;
            // A mark of the board: read quietly, as no action of the person; one that cannot be read shows no mark.
            call("runs.output", gateOf(round)).then(result => gateResult(result?.text), () => null)
                .then(mark => setGateOutputs(current => ({...current, [key]: mark})));
        }
    }, [boardRun?.id, gateRounds.map(gateKey).join(",")]);
    // A subflow opened over the board closes with another workflow or run, and in a preview when it shows another
    // workflow, chosen or changed; opening and ending a preview close and give back the layers themselves.
    useEffect(() => { setLayers([]); }, [name, runId]);
    useEffect(() => { if (previewing) setLayers([]); }, [previewing ? continuation.name : null, previewing ? boardRun?.definition : null]);
    const frozen = boardRun != null && ran?.version >= 4 && ran.blocks.some(block => block.type === "flow");
    const invocationPath = shown && attemptView?.run === shown.id ? attemptView.path : [];
    const openAttempt = (id, append = true) => setAttemptView({run: shown.id, path: [...(append ? invocationPath : []), id]});
    const ranSubflows = frozen ? [] : ran?.subflows ?? [];
    const latestUnder = prefix => Object.fromEntries(Object.entries(latest).filter(([k]) => k.startsWith(prefix)).map(([k, v]) => [k.slice(prefix.length), v]));
    // What a board shows: the workflow, in a run with every subflow as one block, and over it, one above the other, the
    // subflows that were opened, each with the states of its blocks. The workflow below never moves.
    const contexts = useMemo(() => {
        if (!definition) return [];
        const main = viewOf(definition);
        const list = [{base: definition, drawn: main.definition, merged: main.merged, prefix: "", latestHere: latest, label: definition.displayName ?? name}];
        for (const id of layers) {
            const below = list[list.length - 1];
            const sub = ranSubflows.find(s => s.id === below.prefix + id);
            if (!sub) break;
            const view = viewOf(sub.definition);
            list.push({base: sub.definition, drawn: view.definition, merged: view.merged, prefix: sub.id + ".", latestHere: latestUnder(sub.id + "."), label: sub.displayLabel || sub.label || sub.flow});
        }
        return list;
    }, [definition, layers, boardRun]);
    const overlay = contexts.length > 1 ? contexts[contexts.length - 1] : null;
    const closed = contexts[0] ? contexts[0].drawn.blocks.filter(b => b.members) : [];
    const shownAs = id => closed.find(s => s.members.includes(id))?.id ?? id;

    // The whole workflow stays in view when another one is shown, and when blocks are added or arranged.
    const board = useRef(null);
    const boardElement = useRef(null);
    const scope = JSON.stringify([name, shown?.id]);
    const measured = prefix => measurements[scope + prefix] ?? {};
    const sizeFor = prefix => id => {
        const dim = measured(prefix)[id];
        return dim && {w: dim.width, h: dim.height};
    };
    const gesture = useLineGesture(board, visible && editing && !overlay ? scope : null, edit, setPending);
    // Moving the token of a preview, once its switch is on: the places of the list, where the run stood until one is named,
    // and the points of the connections to put a token at, as the preview read the workflow. A token stands for the place
    // of the request the service says it belongs to (RunToken.place); one the service put of its own, beside the way,
    // moves with them. A drop counts for the preview its drag began on (reads).
    const moving = previewing != null && continuation.moving;
    const placesNow = previewing ? continuation.places ?? [] : [];
    const tokenGesture = useTokenGesture(visible && moving ? scope + "/" + previewing.key : null, continuation.adding,
        {put: continuation.put, take: continuation.take, add: continuation.add, reads: continuation.held.reads});
    // While a token is pressed, neither the wheel, a pinch nor a double click zooms or pans a board.
    const heldStill = tokenGesture.pressed ? {zoomOnScroll: false, zoomOnPinch: false, zoomOnDoubleClick: false, panOnScroll: false, panOnDrag: false} : {};
    // The counter of a connection opened on the board: {key, runId}, the board and the connection and the run (or preview)
    // it is of, with the answer of a reset done at the run (done); a run or a preview shown since closes it.
    const [counting, setCounting] = useState(null);
    useEffect(() => { setCounting(null); }, [runId, previewing?.key]);
    const motion = useRef(null);
    const autoFit = useRef(true);
    // The view of the run when a preview of it opened, given back when it ends: {viewport, auto}, auto whether the board
    // still followed the run (autoFit) or the person had moved it.
    const viewBefore = useRef(null);
    // Every fit of the board. React Flow carries out a fit at the next change of its nodes, with the options of the
    // latest fit asked for, and animates it with frames: a page that is hidden draws none, so an animated fit asked
    // for then never ends and the board stays where an earlier fit put it, as after a preview of a run in a window
    // behind others. While the page is hidden, the board fits at once. While a token is pressed, the board stays where it
    // is, so that the drop and the point meant stay under the pointer: the last fit asked for then comes when the press
    // ends, whether it was a drag, a click or given up.
    const fitHeld = useRef(null);
    const fitBoard = options => {
        if (tokenGesture.active.current) { fitHeld.current = options; return; }
        board.current?.fitView(globalThis.document.visibilityState === "visible" ? options : {...options, duration: undefined});
    };
    useEffect(() => {
        if (tokenGesture.pressed || !fitHeld.current) return;
        const options = fitHeld.current;
        fitHeld.current = null;
        fitBoard(options);
    }, [tokenGesture.pressed]);
    const fit = () => {
        autoFit.current = true;
        // React Flow queues this until nodes are measured. A delayed animation can
        // otherwise outlive Discard and move the board underneath the next drag.
        fitBoard(fitOptions);
    };
    // A run that stands somewhere is shown there instead (standingFit); a preview fits as it opens (previewFit).
    useEffect(() => {
        if (definition && !boardRun?.preview && !boardRun?.tokens?.length && !viewBefore.current) fit();
    }, [name, boardRun?.id, definition == null]);
    // The board fits again when it gets another size, as when a notice comes above a run, until it is moved by hand:
    // the workflow, or a run where it stands (standingFit, which this reads as it is then).
    const refit = useRef(null);
    useEffect(() => {
        if ((!editing && !shown) || !boardElement.current) return;
        const observer = new ResizeObserver(() => {
            if (autoFit.current && !gesture.active.current && !motion.current) fitBoard(refit.current ?? fitOptions);
        });
        observer.observe(boardElement.current);
        return () => observer.disconnect();
    }, [editing, shown?.id]);

    // A long workflow is small when all of it is in view: a run is shown where it stands, where its tokens are (standsAt),
    // with the blocks two columns to either side. The button of the board brings the whole back.
    // It is also the fit the board makes when it mounts, as a run opens: two fits would end wherever the later one stops.
    const standing = boardRun ? standsAt(boardRun.tokens).join("|") : "";
    const standingFit = useMemo(() => {
        if (!boardRun || boardRun.preview || !standing || !contexts[0]) return null;
        const places = layoutOf(contexts[0].drawn);
        const centers = standing.split("|").map(id => places[shownAs(id)]).filter(Boolean);
        const near = Object.keys(places).filter(id => centers.some(center => Math.abs(places[id][0] - center[0]) <= 540 && Math.abs(places[id][1] - center[1]) <= 420));
        return {nodes: near.map(id => ({id})), minZoom: fitOptions.minZoom, maxZoom: 1, padding: .15};
    }, [boardRun?.id, standing, contexts[0]?.drawn]);
    // Each run that opens is fitted anew; once a person moved or zoomed the board, it stays as they left it (autoFit)
    // until they fit it with the button of the board or open another run, also when the run goes on meanwhile.
    // A run shown again after its preview is as the person had it.
    useEffect(() => {
        const back = !boardRun?.preview ? viewBefore.current : null;
        viewBefore.current = null;
        autoFit.current = back ? back.auto : true;
        if (back && !back.auto) board.current?.setViewport(back.viewport);
    }, [boardRun?.id]);
    refit.current = standingFit;
    const stoodFor = useRef(null);
    useEffect(() => {
        // A run that no longer stands anywhere, as one that ended, shows its whole workflow.
        if (!standingFit) {
            if (boardRun && stoodFor.current === boardRun.id && autoFit.current) fitBoard({...fitOptions, duration: 300});
            stoodFor.current = null;
            return;
        }
        stoodFor.current = boardRun.id;
        if (!autoFit.current) return;
        const timer = setTimeout(() => { if (autoFit.current) fitBoard({...standingFit, duration: 300}); }, 150);
        return () => clearTimeout(timer);
    }, [boardRun?.id, standing]);
    // A preview shows the whole workflow, where a person looks for what is new and changed and chooses where it goes on:
    // as it opens, and when it shows another workflow; not again when it is only read again, and not once the board was
    // moved by hand.
    useEffect(() => {
        if (!boardRun?.preview) return;
        const timer = setTimeout(() => { if (autoFit.current) fitBoard({...fitOptions, duration: 300}); }, 150);
        return () => clearTimeout(timer);
    }, [previewing?.key, boardRun?.preview ? boardRun.definition : null]);

    const chooseSides = (event, edge, field) => {
        if (!editing || !edge) return;
        event.preventDefault();
        event.stopPropagation();
        setPending(null);
        const r = boardElement.current.getBoundingClientRect();
        setPopup({edge, field, x: Math.max(0, Math.min(event.clientX - r.left, r.width - 270)),
            y: Math.max(0, Math.min(event.clientY - r.top, r.height - 255))});
    };
    // The tokens of the run shown, where it says they are; how their masses flow there is up to their layer (Masses).
    // Where one is new where a person is needed, or where the run stands still, a screen reader is told (before: the
    // tokens the board showed of this run last, none when it shows the run first); of a preview, its band tells.
    const tokens = boardRun?.tokens ?? [];
    const tokensSeen = useRef({run: null, tokens: null});
    const before = boardRun && tokensSeen.current.run === boardRun.id ? tokensSeen.current.tokens : null;
    const [told, setTold] = useState("");
    // What was to be said of a run is not said once another is shown, nor once a preview of it opens or ends.
    const toldTimer = useRef(null);
    useEffect(() => {
        setTold("");
        return () => clearTimeout(toldTimer.current);
    }, [shown?.id, previewing?.key]);
    useEffect(() => {
        const said = boardRun && !boardRun.preview ? announcement(before, tokens, definition) : "";
        // A live region set to the text it has says nothing: it is emptied first, so that the same words are heard again.
        if (said) {
            clearTimeout(toldTimer.current);
            setTold("");
            toldTimer.current = setTimeout(() => setTold(said), 120);
        }
        tokensSeen.current = boardRun ? {run: boardRun.id, tokens} : {run: null, tokens: null};
    });
    const changeSide = (edge, field, side) => {
        setPopup(null);
        setHover(null);
        edit(d => setSide(d, edge, field, side));
    };
    // What the counter of a connection opens: in a preview, whether the new run counts it anew, which is part of what is
    // asked; at a run that runs or stands, a reset of the port at once, after the click that says what it does, and then
    // the blocks its limit had stopped, which go on once retried. A run that ended shows no counter (counterAt).
    const counterPanel = (counter, line) => {
        const port = counter.from + "." + counter.port;
        const counts = html`<p>${counter.limit > 0 ? t("{line} sent the work back {count} of {limit} times, across continued runs.", {line, count: counter.count, limit: counter.limit})
            : t("{line} sent the work back {count} times, across continued runs; it has no limit.", {line, count: counter.count})}</p>`;
        // From the start every connection counts from nothing, and nothing is offered that the panel does not offer.
        if (boardRun?.preview && !continuation.resetsOffered) return html`${counts}<p className="ff-hint">${t("From the start every connection counts from nothing.")}</p>`;
        if (boardRun?.preview) return html`${counts}
            <p className="ff-hint">${counter.reset ? t("It is to count anew, from nothing: Cancel leaves it as it is.") : t("It goes on with this count.")}</p>
            <div className="ff-actions"><${Action} autoFocus intent=${counter.reset ? "none" : "warning"} symbol=${counter.reset ? "undo-2" : "rotate-ccw"} iconSize=${12}
                onClick=${() => continuation.reset(port, !counter.reset)} text=${counter.reset ? t("Count on") : t("Count anew")}/></div>`;
        const done = counting?.done;
        if (done) return html`${counts}<p role="status">${t("The connections of {port} count anew from now on.", {port})}</p>
            ${done.retry.length > 0 && html`<p>${t("Its limit had stopped {blocks}: it goes on once retried.", {blocks: done.retry.join(", ")})}</p>
                <div className="ff-actions">${done.retry.map(block => html`<${Action} key=${block} autoFocus symbol="rotate-cw" iconSize=${12} disabled=${busy}
                    onClick=${async () => { if (await invoke("runs.retry", {runId: done.run.id, block})) setCounting(null); }} text=${t("Retry {block}", {block})}/>`)}</div>`}`;
        return html`${counts}<p className="ff-hint">${t("Reset counts the connections of {port} anew from now on, so that the limit allows them again. The events of the run keep who did it.", {port})}</p>
            <div className="ff-actions"><${Action} autoFocus intent="warning" symbol="rotate-ccw" iconSize=${12} disabled=${busy} text=${t("Reset the counter")}
                onClick=${async () => { const asked = counting; const answer = await invoke("runs.returns.reset", {runId: asked.runId, port}); if (answer) setCounting(open => resetAnswered(open, asked, answer)); }}/>
                <${Action} variant="minimal" onClick=${() => setCounting(null)} text=${t("Keep it")}/></div>`;
    };
    // The blocks and connections of one board. editable: the blocks move, connect and go away there. marks: the tokens
    // drawn on it, as a run says them.
    const drawBoard = (ctx, editable, marks = []) => {
        const {base, merged, prefix, latestHere} = ctx;
        const preview = editable && gesture.preview;
        const drawn = preview ? preview.apply(ctx.drawn) : ctx.drawn;
        const sizes = measured(prefix);
        const full = id => id === START || id === END ? id : prefix + id;
        const subflowOf = id => ranSubflows.find(s => s.id === full(id));
        // The ports the run's token took: those its walk passed blocks by, when it continued another run, and those of the
        // rounds it ran. A carried round's port is what the run before took, which the walk may not have taken.
        const walked = boardRun?.walk?.passed ?? [];
        const took = (id, port) => walked.some(p => p.block === id && p.port === port)
            || boardRun.blocks.some(b => b.block === id && !b.carriedFrom && b.status === "done" && b.port === port);
        const passed = id => walked.some(p => p.block === id);
        // The port a block was left by last: that of its latest round here, none while that round has not ended as done;
        // without one, that of the walk. A carried result's port is none of the run's.
        const lastPort = id => {
            const here = [...boardRun.blocks].reverse().find(b => b.block === id && !b.carriedFrom);
            return here ? (here.status === "done" ? here.port : null) : walked.find(p => p.block === id)?.port ?? null;
        };
        const layout = layoutOf(ctx.drawn, sizeFor(prefix));
        const routes = routesOf(drawn, layout, sizeFor(prefix));
        // How to connect is said beside the first port that leads nowhere.
        const firstOpen = editable ? [START, ...drawn.blocks.map(b => b.id)].find(id => openPorts(drawn, id).length > 0) : null;
        // A subflow ends at its exits: its end is shown only when something leads there.
        const ending = !drawn.blocks.some(b => b.type === "exit") || drawn.connections.some(c => c.to === END) ? [END] : [];
        const ids = [START, ...drawn.blocks.map(b => b.id), ...ending];
        // The end of the workflow is reached when a run finished there, not at an end block of its own.
        const ended = boardRun?.status === "finished" && base.connections.some(c => c.to === END && (c.from === START || lastPort(full(c.from)) === c.port));
        const stateOf = (id, block) => {
            if (!boardRun) return {};
            if (id === START) return {status: "done"};
            if (id === END) return {status: ended ? "done" : undefined};
            if (block?.type === "flow" && frozen) {
                const invocation = invocationNode(shown, id, latestHere[id]);
                return {status: invocation?.status, invocation};
            }
            if (block?.type === "flow") {
                // A subflow stands where the most urgent of its blocks stands, and names that block unless all are done.
                const sub = subflowOf(id);
                const inner = sub ? subflowState(sub, latest) : null;
                return {status: inner?.status, inner, named: inner && inner.status !== "done" ? inner.block.slice(sub.id.length + 1) : undefined};
            }
            // An exit is reached when a connection into it was taken.
            if (block?.type === "exit") return {status: base.connections.some(c => c.to === id && took(full(c.from), c.port)) ? "done" : undefined};
            return {status: latestHere[id]?.status};
        };
        const focus = hover?.prefix === prefix && hover.name === name ? hover : null;
        // The connections of the workflow a connection drawn stands for, by their whole ids.
        const originals = Object.fromEntries(base.connections.map(c => [edgeKey(c), c]));
        const partsOf = key => (merged[key] ?? [key]).map(k => originals[k]).filter(Boolean).map(c => ({from: full(c.from), port: c.port, to: full(c.to)}));
        // The blocks things are named by: of the workflow the preview read, or of the run's own.
        const blocksRead = boardRun?.preview ? continuation.shown?.blocks : definition?.blocks;
        // The token dragged, on the board it was taken on: a subflow opened over the board covers the board below.
        const dragging = tokenGesture.drag && (ctx === overlay) === (tokenGesture.drag.flow.closest(".ff-overlay") != null) ? tokenGesture.drag : null;
        // The points of each connection: its end, before the block it leads to, and its beginning, at the port it leaves.
        const points = boardRun?.preview ? pointsOf(drawn.connections.map(c => ({key: edgeKey(c), parts: partsOf(edgeKey(c))})), blocksRead) : {};
        // While the token is moved: the points of each connection, each with the place it stands for, whether a token goes
        // on there as asked, is over it, or is to be added, and what keeps it from going on there, as the preview says it.
        const pointOf = name => {
            if (!name) return null;
            const faults = (continuation.shown?.faultsAt ?? []).filter(fault => fault.at === name).map(fault => said(fault.why));
            const asked = placesNow.includes(name);
            return {name, asked, faulty: faults.length > 0, over: dragging?.over === name, armed: continuation.adding,
                title: [placeName(name, blocksRead), ...faults, asked && faults.length === 0 ? t("A token goes on here.") : null,
                    asked ? t("Drag it to a point to move it, or click it to take it away.") : null].filter(Boolean).join("\n")};
        };
        // The masses of the tokens on this board, and what the blocks tokens put behind a block arrive at say of them: in a
        // preview a token lies where the request put it, before a block or at the port of one behind it, where the board
        // has the point of that port (also in an open subflow when its connection leads outside). The token dragged is
        // held as a drop at the pointer, and the point it would be put at reaches out for it.
        const {masses, arrivals, held: holding} = massesOf(marks, drawn, merged, prefix, {preview: boardRun?.preview ?? false, definition, blocks: blocksRead, points,
            refused: (continuation.shown?.faultsAt ?? []).map(fault => fault.at), moving, dragged: tokenGesture.drag?.place ?? null,
            holding: dragging && {from: dragging.place, to: dragging.over, edge: dragging.edge}});
        const toldAt = id => [...masses.filter(mass => mass.node === id).flatMap(mass => mass.texts), ...arrivals.filter(a => a.node === id).map(a => a.text)];
        // While the token is moved, a port of a subflow shown as one block that stands for ports of several blocks in it
        // has no point: the request could not say which block is left. The port says so, to the pointer and a screen reader.
        const portHints = id => !moving ? {} : Object.fromEntries(drawn.connections.filter(c => c.from === id && !points[edgeKey(c)]?.start
                && new Set(partsOf(edgeKey(c)).map(part => part.from + "." + part.port)).size > 1)
            .map(c => [c.port, t("{port} of {block} stands for the ports of several of its blocks: open the subflow to put a token behind one of them.", {port: c.port, block: drawn.blocks.find(b => b.id === id)?.label?.trim() || id})]));
        const outputs = {};
        for (const c of drawn.connections) {
            const route = routes.connections[edgeKey(c)];
            if (!route) continue;
            const ports = outputs[c.from] ??= new Map();
            ports.set(c.port, c.port === ERROR ? "error" : route.back ? "back" : "next");
        }
        const nodes = ids.map(id => {
            const block = drawn.blocks.find(b => b.id === id);
            const {status, inner, named, invocation} = stateOf(id, block);
            const edgeAt = h => drawn.connections.find(c => h.target ? "in-" + edgeKey(c) === h.id : c.from === id && c.port === h.id);
            // A subflow whose rounds were all carried over shows as carried, as a block of its own would; a block the walk
            // passed without a result was reached, and did not run.
            const rounds = subflowOf(id)?.blocks.map(b => latest[b]).filter(Boolean) ?? [];
            const stands = !boardRun ? undefined : block?.type === "flow" ? frozen
                ? {...invocation, reached: invocation?.reached ?? false, block: invocation?.status === "queued" ? t("Waiting for a lock") : undefined,
                    since: invocation?.seconds != null ? span(0, invocation.seconds * 1000)
                    : latestHere[id]?.startedAt ? span(at(latestHere[id].startedAt), latestHere[id].endedAt ? at(latestHere[id].endedAt) : now) : null}
                : {reached: inner != null || subflowOf(id)?.blocks.some(passed), round: 0, block: named, since: null,
                    carried: rounds.length > 0 && rounds.every(b => b.carriedFrom)}
                : {reached: status != null || passed(full(id)), passed: status == null && passed(full(id)),
                    port: block?.type === "end" ? undefined : latestHere[id]?.port, round: latestHere[id]?.round ?? 0,
                    since: latestHere[id]?.status === "running" ? span(at(latestHere[id].startedAt), now) : null, carried: latestHere[id]?.carriedFrom != null,
                    escalated: block?.decisionMode === "agent" && !!latestHere[id] && !!escalationOf(boardRun, latestHere[id]),
                    was: latestHere[id]?.carriedWas ?? null};
            const open = editable ? openPorts(drawn, id) : [];
            const wrong = editable ? problems.filter(problem => problem.block === id).length : 0;
            // React Flow is told where the handles are: it does not measure a port that is added to a block it has measured.
            const rect = routes.rects[id];
            const handles = routes.handles(id).map(h => ({id: h.id, type: h.target ? "target" : "source", position: h.side, width: 9, height: 9,
                x: h.side === "left" ? -4.5 : h.side === "right" ? rect.w - 4.5 : h.offset - 4.5, y: h.side === "top" ? -4.5 : h.side === "bottom" ? rect.h - 4.5 : h.offset - 4.5}));
            const fixed = cardSize(block?.appearance);
            return {id, type: "block", ...fixed, position: {x: layout[id][0], y: layout[id][1]}, measured: fixed ?? sizes[id], handles, selected: prefix + id === selected || marked.includes(prefix + id),
                draggable: editable, deletable: editable && id !== START && id !== END, connectable: editable, zIndex: open.length > 0 ? 1 : 0,
                data: {type: block?.type ?? id, label: block?.label, description: block?.description, appearance: block?.appearance, fixed, handles: routes.handles(id),
                    menu: editable ? (e, h) => chooseSides(e, edgeAt(h), h.target ? "toSide" : "fromSide") : null,
                    outputs: [...(outputs[id] ?? [])], tier: block?.tier ?? (block?.model || block?.modelProfile ? null : block?.preset?.tier),
                    detail: detailOf(id, drawn, boardRun && block?.type === "checks" && latestHere[id] ? gateOutputs[gateKey(latestHere[id])] : null), join: block?.join === "all", status, run: stands,
                    told: [...toldAt(id), ...Object.values(portHints(id))].join(". "),
                    enclosed: masses.some(mass => mass.kind === "round" && mass.node === id),
                    portHints: portHints(id),
                    open, tip: id === firstOpen, pending: pending?.from === id ? pending.port : undefined,
                    connectFrom: editable ? port => setPending({from: id, port}) : undefined,
                    invocation: invocation?.invocation,
                    peek: !previewing && invocation?.invocation ? () => { openAttempt(invocation.invocation, false); select(id); }
                        : boardRun && subflowOf(id) ? () => { setLayers(current => [...current, id]); select(null); } : undefined,
                    // The block selected in a run that can be continued goes on from there; a subflow from a block of its own.
                    resume: shown && !frozen && !previewing && prefix + id === selected && block && !["flow", "exit"].includes(block.type) && continuable(shown)
                        ? () => openPreview(shown, [full(id)], runStands(shown)) : undefined,
                    faulty: wrong === 0 ? undefined : wrong === 1 ? t("1 problem") : t("{count} problems", {count: wrong}),
                    change: boardRun?.preview ? previewChange(full(id), boardRun.changes, subflowOf(id)?.blocks) : null}};
        });
        // In a run: every connection it took stands out, also one a token went along and lies on, before a block that has
        // not started for it; its tokens say where it stands now.
        const typeOf = id => base.blocks.find(b => b.id === id)?.type;
        const reached = id => id === END ? ended : typeOf(id) === "exit" ? true
            : typeOf(id) === "flow" ? subflowOf(id) != null && (subflowState(subflowOf(id), latest) != null || subflowOf(id).blocks.some(passed))
            : latestHere[id] != null || passed(full(id));
        const lies = c => marks.some(token => tokenLine(token, prefix) === edgeKey(c));
        const takenOf = c => boardRun != null && ((c.from === START || took(full(c.from), c.port)) && reached(c.to) || lies(c));
        // The counters of the connections with a limit: of the preview, what the new run would begin with, with the ports
        // asked to count anew; of a run that runs or stands, how often each sent work back. A run that ended has none: its
        // counters are reset when it is continued, in its preview.
        const counted = boardRun?.preview ? continuation.shown?.returns
            : boardRun && !boardRun.continuedBy && ["running", "blocked"].includes(boardRun.status) ? boardRun.returns : null;
        // A port reset at the run is said to count anew while the answer of the reset is open at it.
        const resetHere = counting?.done && counting.runId === boardRun?.id ? [counting.done.block + "." + counting.done.port] : [];
        // Every counter of a connection drawn, each its own button: one drawn for several, as out of a subflow shown as one
        // block, has the counters of all of them.
        const countersAt = key => countersOf(counted, partsOf(key), boardRun?.preview ? continuation.where.reset ?? [] : resetHere).map(counter => {
            const id = prefix + key + "|" + counter.from + "." + counter.port + ">" + counter.to;
            const open = counting?.key === id && counting.runId === boardRun.id;
            const line = counterLine(counter, blocksRead);
            return {key: id, text: counterText(counter), reset: counter.reset, full: counter.limit > 0 && counter.count >= counter.limit, over: counter.limit > 0 && counter.count > counter.limit, open,
                label: t("Counter of {line}: {count}", {line, count: counterText(counter)}) + (counter.reset ? " · " + t("counts anew") : ""),
                toggle: () => setCounting(open ? null : {key: id, runId: boardRun.id}), panel: open ? counterPanel(counter, line) : null};
        });
        const edges = drawn.connections.map(c => {
            const key = edgeKey(c);
            const route = routes.connections[key];
            if (!route) return null;
            // A connection of a subflow in a run stands for the connections of its blocks it merges.
            const parts = (merged[key] ?? [key]).map(k => originals[k]).filter(Boolean);
            const recorded = frozen ? recordedEdge(boardRun, c, latestHere, ended) : null;
            const taken = recorded?.taken || parts.some(p => frozen ? lies(p) : takenOf(p));
            const error = c.port === ERROR;
            const highlight = focus && (focus.edge === key || focus.node === c.from || focus.node === c.to);
            // A connection back to a block nearer the start is dashed and orange; the way of a failure dashed and red.
            const color = taken ? "var(--accent)" : error ? "var(--red)" : route.back ? "var(--orange)" : "var(--sub)";
            let grip = editable && gesture.grip?.key === key ? gesture.grip : null;
            if (grip?.index != null && route.points.length > 1)
                grip = {...grip, ...onPath(route.points, Math.min(grip.index, 2 * route.points.length - 4))};
            const cursor = !grip ? undefined : grip.kind !== "segment" ? "move" : grip.axis ? "ns-resize" : "ew-resize";
            return {id: key, source: c.from, sourceHandle: c.port, target: c.to, targetHandle: route.target, type: "line", className: cursor ? "ff-drag-" + cursor : "",
                data: {route, grip, tag: focus?.edge === key && !preview ? c.port : null,
                    points: moving ? {end: pointOf(points[key]?.end), start: pointOf(points[key]?.start)} : null, counters: countersAt(key)},
                deletable: editable, reconnectable: editable, markerEnd: {type: MarkerType.ArrowClosed, color, width: 15, height: 15},
                style: {stroke: color, strokeWidth: highlight ? 3 : taken ? 2.4 : 1.9, strokeDasharray: error ? "8 3 2 3" : route.back ? "5 4" : undefined, opacity: boardRun && !taken ? .45 : undefined}};
        }).filter(Boolean);
        // What the board shows the masses of: a mass flows only from what the same board showed of the same run before,
        // and never in a preview, where nothing runs. The board below a subflow opened over it shows itself otherwise
        // too (see Masses below): opening or closing the subflow makes nothing flow there, and stops what flows.
        const board = boardRun ? [boardRun.id, boardRun.preview ? "preview" : "run", prefix].join("|") : null;
        return {nodes, edges, routes, drawn, masses, board, still: boardRun?.preview ?? false, stacked: id => drawn.blocks.find(b => b.id === id)?.type === "flow",
            holding: holding && {...holding, at: dragging.at, near: dragging.near}};
    };
    const hoverEvents = prefix => ({
        onNodeMouseEnter: (_, node) => setHover({name, prefix, node: node.id}),
        onNodeMouseLeave: () => setHover(null),
        onEdgeMouseEnter: (_, edge) => setHover({name, prefix, edge: edge.id}),
        onEdgeMouseLeave: () => setHover(null)
    });
    const below = contexts[0] ? drawBoard(contexts[0], editing, tokens) : null;
    const above = overlay ? drawBoard(overlay, false, tokens) : null;
    // In a run a subflow opens over the board; in the editor a click selects.
    const clicked = (ctx, node) => {
        if (shown && node.data.invocation) { openAttempt(node.data.invocation, false); select(node.id); return; }
        if (shown && ranSubflows.some(s => s.id === ctx.prefix + node.id)) { setLayers(current => [...current, node.id]); select(null); return; }
        if (pending && editing && node.id !== pending.from && node.id !== START) { edit(d => connect(d, pending.from, pending.port, node.id)); setPending(null); return; }
        // A block of a subflow is selected by its whole id, apart from a block of the same id outside it.
        select(ctx.prefix + node.id); setManaging(false);
    };
    // A connection dropped on a block, not on its input, ends there too.
    const dropped = (event, connection) => {
        if (!editing || connection.isValid || connection.fromHandle?.type !== "source") return;
        const point = event.changedTouches?.[0] ?? event;
        const id = globalThis.document.elementFromPoint(point.clientX, point.clientY)?.closest(".react-flow__node")?.getAttribute("data-id");
        if (id && id !== connection.fromNode.id && id !== START) edit(d => connect(d, connection.fromNode.id, connection.fromHandle.id, id));
    };
    // A block is added where it was dropped, or after the selected block, joined to its first port that leads nowhere.
    // The board does not zoom out for it: it moves only when the new block is out of view.
    const addTo = (type, preset, place, after, fields = null) => {
        let id;
        edit(d => {
            const added = addBlock(d, type, preset, place, fields);
            id = added.id;
            const port = after ? openPorts(withPresets(d, presets.data ?? []), after)[0] : null;
            return port ? connect(added.definition, after, port, id) : added.definition;
        });
        if (!id) return;
        select(id); setManaging(false); setMarked([]);
        setTimeout(() => {
            const flow = board.current, node = flow?.getNode(id), box = boardElement.current?.getBoundingClientRect();
            if (!node || !box) return;
            const {x, y, zoom} = flow.getViewport();
            const left = node.position.x * zoom + x, top = node.position.y * zoom + y;
            if (left < 0 || top < 0 || left + 220 * zoom > box.width || top + 70 * zoom > box.height)
                flow.setCenter(node.position.x + 100, node.position.y + 30, {zoom, duration: 200});
        }, 60);
    };
    // The settings page of the Factory, for what is for the whole plugin: the service, the samples, the runs of every project.
    const openSettings = () => alta.host.openCanvas("settings");
    // A session a finished run archived comes back to the lists first: the window does not open an archived one.
    const openSession = async session => {
        await invoke("session.restore", {session}, false);
        alta.host.openSession(session);
    };
    // The gates the AGENTS.md of the project lists, as checks; without any, nothing.
    const gatesOfAgents = async () => {
        const checks = await invoke("agents.gates", {}, false);
        if (!checks?.length) { setFailure(t("The AGENTS.md of the project lists no gates: a table with a gate and its command.")); return null; }
        return checks.map(c => ({name: c.name, command: c.command}));
    };
    const addAfterSelected = (type, preset, fields) => {
        const after = selected && selected !== END && definition.blocks.concat([{id: START}]).some(b => b.id === selected) ? selected : null;
        addTo(type, preset, after ? placeAfter(draft.definition, after) : null, after, fields);
    };
    const showBlock = id => {
        setPopup(null); setManaging(false); select(id);
        if (id) fitBoard({nodes: [{id}], maxZoom: 1, padding: .4, duration: 200});
    };
    const markedBlocks = definition ? marked.filter(id => definition.blocks.some(b => b.id === id)) : [];
    const copy = () => {
        const copied = editing ? copyOf(draft.definition, markedBlocks, sizeFor("")) : null;
        if (copied) setClipboard({...copied, from: name});
        return copied != null;
    };
    const cutOut = () => {
        const ids = markedBlocks;
        if (!copy()) return;
        edit(d => ids.reduce(removeBlock, d));
        setMarked([]);
        select(null);
    };
    const pasteIn = () => {
        if (!editing || !clipboard) return;
        // A script lives in a file of the folder of its workflow.
        if (clipboard.from !== name && clipboard.blocks.some(b => b.type === "script")) {
            setFailure(t("Script blocks can only be pasted into the workflow they come from: their file lies in its folder."));
            return;
        }
        let ids = [];
        edit(d => { const done = paste(d, clipboard); ids = done.ids; return done.definition; });
        setMarked(ids);
        select(null);
        fit();
    };
    const restore = redo => {
        if (!editing || gesture.active.current || motion.current) return;
        const target = (redo ? draft.future : draft.past)?.at(-1);
        if (!target) return;
        setDraft(current => travel(current, redo));
        if (selected !== START && selected !== END && !target.blocks.some(b => b.id === selected)) select(null);
        setMarked([]); setPending(null); setPopup(null); setManaging(false);
        if (autoFit.current) fit();
    };
    // The blocks and connections selected on the board; its onDelete takes them out of the workflow.
    const removeSelected = () => board.current?.deleteElements({
        nodes: board.current.getNodes().filter(node => node.selected), edges: board.current.getEdges().filter(edge => edge.selected)});
    // Leave Backspace and the clipboard and history shortcuts to the browser in editable fields.
    const keys = useRef(null);
    keys.current = e => {
        if (gesture.active.current || tokenGesture.active.current) {
            if (e.key === "Escape") { gesture.cancel(); tokenGesture.cancel(); }
            return;
        }
        if (e.key === "Escape" && counting) { setCounting(null); return; }
        if (e.key === "Escape" && previewing && continuation.adding) { continuation.setAdding(false); return; }
        if (e.key === "Escape" && popup?.edge) { setPopup(null); return; }
        if (e.key === "Escape" && pending) { setPending(null); return; }
        // A dialog over the canvas, such as a step read, takes Escape for itself first.
        if (e.key === "Escape" && previewing && !app.current?.hasAttribute("data-dialog")) {
            if (layers.length) setLayers(current => current.slice(0, -1));
            else if (!continuation.sending) endPreview();
            return;
        }
        if (!editing || e.altKey || e.target.editContext || e.target.closest?.("input, textarea, select, [contenteditable=true], [role=textbox]")) return;
        if (!app.current || !(app.current.contains(e.target) || e.target.contains?.(app.current))) return;
        // A dialog over the canvas keeps the keys of the graph to itself.
        if (app.current.hasAttribute("data-dialog")) return;
        if (!e.metaKey && !e.ctrlKey) {
            if (e.key === "Backspace" && !e.shiftKey && !overlay) { e.preventDefault(); removeSelected(); }
            return;
        }
        const key = e.key.toLowerCase();
        if (key === "z" || (key === "y" && e.ctrlKey)) {
            e.preventDefault();
            restore(key === "y" || e.shiftKey);
        }
        else if (key === "c" && copy()) e.preventDefault();
        else if (key === "x" && markedBlocks.length > 0) { e.preventDefault(); cutOut(); }
        else if (key === "v" && clipboard) { e.preventDefault(); pasteIn(); }
    };
    useEffect(() => {
        if (!visible) return;
        const listen = e => keys.current(e);
        globalThis.document.addEventListener("keydown", listen);
        return () => globalThis.document.removeEventListener("keydown", listen);
    }, [visible]);

    // Both definitions are one save, against the saved parent's version. Local history
    // must not undo just one file of that change.
    const moveOut = async (flow, label) => {
        if (extracting.current) return;
        if (draft.dirty || !draft.version) { setFailure(t("Save the workflow first.")); return; }
        if (draft.definition.version !== 4) { setFailure(t("Migrate this workflow to format 4 before extracting a subflow.")); return; }
        const result = extract(draft.definition, markedBlocks, flow, label || null, sizeFor(""));
        if (result.error) { setFailure(t(result.error, result.params)); return; }
        extracting.current = true;
        let saved;
        try {
            saved = await invoke("workflow.extract", {name: draft.name, newName: flow, definition: JSON.stringify(result.outer),
                childDefinition: JSON.stringify(result.inner), expectedVersion: draft.version}, false);
        } finally { extracting.current = false; }
        if (!saved) return;
        if (saved.conflict) { setConflict(true); return; }
        setDraft(current => current?.name === draft.name ? {name: draft.name, version: saved.version, definition: result.outer,
            errors: saved.errors, saved: result.outer, dirty: false, fresh: false} : current);
        setMarked([]);
        select(result.id);
        reworkflows.current();
    };

    // React Flow emits many position/dimension changes for one drag or resize.
    const moved = prefix => changes => {
        // React Flow measures a node once and expects its size back with the node, or it hides the node.
        const measured = changes.filter(c => c.type === "dimensions" && c.dimensions);
        if (measured.length > 0) setMeasurements(current => {
            const key = scope + prefix;
            return {...current, [key]: {...current[key], ...Object.fromEntries(measured.map(c => [c.id, c.dimensions]))}};
        });
        // Shift with a frame, or Cmd with a click, marks several blocks; a block of a subflow by its whole id, as it is selected.
        const picks = changes.filter(c => c.type === "select");
        if (picks.length > 0) setMarked(current => {
            const next = new Set(current);
            for (const c of picks) if (c.selected) next.add(prefix + c.id); else next.delete(prefix + c.id);
            return [...next];
        });
        if (!editing) return;
        const positions = changes.filter(c => c.type === "position" && c.position);
        const resize = measured.find(c => c.resizing === true);
        if (resize || positions.some(c => c.dragging)) motion.current ??= {};
        const group = motion.current;
        if (measured.some(c => c.resizing === false) || positions.some(c => c.dragging === false)) motion.current = null;
        if (!positions.length && !resize) return;
        edit(d => {
            const size = sizeFor(prefix), previous = layoutOf(d, size);
            const layout = {...previous, ...Object.fromEntries(positions.map(c => [c.id, [Math.round(c.position.x), Math.round(c.position.y)]]))};
            const moved = reposition(d, layout, size, previous);
            if (!resize) return moved;
            const block = d.blocks.find(b => b.id === resize.id);
            return updateBlock(moved, resize.id, presentation(block, cardSize(resize.dimensions)));
        }, group);
    };

    const flowRuns = (runs.data ?? []).filter(r => name && flowOf(r, workflows) === name).sort((a, b) => at(b.createdAt) - at(a.createdAt));
    const unread = (runs.data ?? []).filter(r => (r.status === "running" || r.status === "blocked") && !(r.id in plans)).map(r => r.id).join(",");
    useEffect(() => {
        if (!unread || view !== "runs") return;
        let gone = false;
        (async () => {
            for (const id of unread.split(",")) {
                const read = await alta.rpc.invoke("runs.get", {runId: id}).catch(() => null);
                if (gone) return;
                // A read that failed is not kept: the definition is read again when it is needed.
                if (read?.definition) setPlans(current => ({...current, [id]: parse(read.definition)}));
            }
        })();
        return () => { gone = true; };
    }, [unread, view]);
    // A step opened from the list of runs whose run's definition is not read yet: it is read now, for the decision.
    const missing = viewing && viewing.id !== shown?.id && !plans[viewing.id] ? viewing.id : null;
    useEffect(() => {
        if (!missing) return;
        let gone = false;
        alta.rpc.invoke("runs.get", {runId: missing}).then(read => {
            if (!gone && read?.definition) setPlans(current => ({...current, [missing]: parse(read.definition)}));
        }).catch(() => {});
        return () => { gone = true; };
    }, [missing]);
    const files = read && !read.readOnly && read.name === name ? parse(read.definition).blocks.map(b => b.file) : [];
    const connected = state.data?.connected === true;
    // What was read while the service was away is read again once it is there.
    useEffect(() => { if (connected) { presets.reload(); models.reload(); } }, [connected]);
    const needing = countsOf(runs.data ?? [], "", []).needs;
    // The run of the step read: the one on the board when it is that one, else as the list has it.
    const viewed = viewing && (shown?.id === viewing.id ? shown : (runs.data ?? []).find(run => run.id === viewing.id));
    const step = viewed && [...viewed.blocks].reverse().find(b => b.block === viewing.block && (viewing.round == null || b.round === viewing.round));
    // The detail of a run steps through the runs in the order of the overview.
    const ordered = groupRuns(runs.data ?? [], listing, workflows).flatMap(group => group.runs);
    const position = ordered.findIndex(r => r.id === runId);
    // Only the workflow in the editor is known to be saved; another one is ready when its file has no faults.
    const readyOf = flow => connected && (flow === name && draft?.name === name ? !draft.dirty && !draft.fresh && (draft.errors ?? []).length === 0
        : workflows.some(w => w.name === flow && w.errors === 0));
    const keyOf = flow => flow === name && draft?.name === name ? draft.definition?.concurrencyKey ?? null : undefined;
    const startRun = () => { setFailure(null); setStarting(true); };
    const cancelRun = run => { setFailure(null); setCancelling(run); };
    // The preview of continuing a run opens in its view, at the blocks named or where the run stood. It ends without a
    // trace when it is cancelled, by Escape, or when another run or view is shown; the focus goes back to where it was,
    // or, as the ways that open it are not shown while it is open, to the button of the way it was opened by.
    const openings = useRef(0);
    // The preview shown now, as the board of the last render shows it: a run or view the person went to since is shown.
    const openNow = useRef(null);
    openNow.current = previewing;
    const openPreview = (run, entries, moving = false) => {
        setFailure(null);
        const back = globalThis.document.activeElement;
        // What the run showed, given back when the preview ends; the preview begins with no subflow open.
        const was = {selected, marked, layers};
        viewBefore.current = null;
        const viewport = board.current?.getViewport();
        const scoped = own?.version >= 4 && own.blocks.some(block => block.type === "flow");
        setContinuing({runId: run.id, entries: scoped ? [] : entries, moving: !scoped && moving, key: ++openings.current, back, way: back?.closest?.("[data-continue]")?.dataset.continue, was,
            view: viewport ? {viewport, auto: autoFit.current} : null});
        setLayers([]);
    };
    // The run is shown as it was when the preview opened: the block selected and those marked, the subflows open, and the
    // board where the person had it; then the focus goes back, to a button that may be in a subflow over the board.
    const endPreview = () => {
        if (continuation.sending || !continuing) return;
        const {back, way, was, view: viewport} = continuing;
        viewBefore.current = viewport;
        setContinuing(null);
        select(was.selected);
        setMarked(was.marked);
        setLayers(was.layers);
        let tries = 0;
        const focus = () => {
            const target = back?.isConnected ? back : app.current?.querySelector(`[data-continue="${way}"]`);
            if (target) target.focus();
            else if (++tries < 20) setTimeout(focus, 50);
        };
        setTimeout(focus, 0);
    };
    // Continuing cannot be taken back once it is sent. Its answer opens the new run while this preview is still the one
    // open; when the person went elsewhere meanwhile, they are told, and nothing shown is taken away (continuedTo).
    // Counters that counted anew in the run itself end the view, which shows the run as it is read again, and a
    // notification says which ports count anew, which could not be reset, and the blocks their limits had stopped; the
    // failure of a reset stays said over the canvas too.
    const continuePreview = async () => {
        const sent = continuing.key, from = continuing.runId;
        const next = await continuation.go();
        if (!next) return;
        if (next.applied) {
            if (continuedTo(openNow.current, sent) === "open") endPreview();
            alta.host.notify(resetSaid(next.applied), {tone: next.applied.left.length > 0 ? "warning" : "success"});
            return;
        }
        if (continuedTo(openNow.current, sent) === "open") { setContinuing(null); openRun(next.id); }
        else alta.host.notify(t("Run {id} was continued as run {next}.", {id: from, next: next.id}), {tone: "success"});
    };
    useEffect(() => { if (continuing && !previewing) setContinuing(null); }, [view, runId]);

    const notices = [
        !connected && state.data && html`<${Callout} key="service" compact intent="warning"><div className="ff-notice-row">${t("The Factory service is not running.")}
            <${Action} symbol="settings" onClick=${openSettings} text=${t("Factory settings…")}/></div><//>`,
        // An incomplete inventory can still have verified results in the other root.
        (migration.error || uncheckedMigration.length > 0) && html`<${Callout} key="migration-error" className="ff-migration-error" compact intent="warning" role="alert">
            <div className="ff-notice-row">${migration.error ? t("Could not check which workflows need migration.")
                : t("The migration check is incomplete. Check the unreadable entries before starting.")}
                <${Action} variant="minimal" symbol="rotate-cw" disabled=${migration.loading} onClick=${() => migration.reload()} text=${t("Retry")}/></div>
            ${uncheckedMigration.length > 0 && html`<ul>${uncheckedMigration.map(item => html`<li key=${item}>${item === "." ? t("Project workflows")
                : item === "shared/" ? t("Shared workflows") : html`<code>${item}</code>`}</li>`)}</ul>`}<//>`,
        needsMigration.length > 0 && html`<div key="migration" className="ff-migration"><${Callout} compact intent="warning" role="status">
            <div className="ff-notice-row"><b>${needsMigration.length === 1 ? t("1 workflow needs migration to format 4")
                : t("{count} workflows need migration to format 4", {count: needsMigration.length})}</b>
                <${Action} symbol="bot" disabled=${!connected || busy || draft?.dirty || !!conflict || !!migration.error || uncheckedMigration.length > 0}
                    onClick=${openMigration} text=${t("Start migration with an agent")}/>
                <${Action} variant="minimal" aria-expanded=${migrationDetails} onClick=${() => setMigrationDetails(!migrationDetails)}
                    text=${t(migrationDetails ? "Hide migration details" : "Show migration details")}/></div>
            <p className="ff-hint">${draft?.dirty || conflict ? t("Save or discard the draft before starting migration.")
                : t("The agent first inspects only and may use tokens. Approve all proposed diffs together before any workflow changes.")}</p>
            ${migrationDetails && html`<ul>${needsMigration.map(item => html`<li key=${item.name}><code>${item.name}</code>
                ${" · " + t("Format {version}", {version: item.version})}
                ${item.legacyCaller && html`<span> · ${t("Calls a subflow in the old format")}</span>`}
                ${item.requiredBy.length > 0 && html`<span> · ${t("Called by {workflows}", {workflows: item.requiredBy.join(", ")})}</span>`}</li>`)}</ul>`}
        <//></div>`,
        connected && versionsApart(state.data) && html`<${Callout} key="versions" compact intent="warning" role="alert"><div className="ff-notice-row">${t("The Factory service is version {service}, the plugin {plugin}: what only one of them knows fails. Restart the service; if that does not help, install the Factory again.",
            {service: state.data.serviceVersion, plugin: state.data.pluginVersion})}
            <${Action} symbol="settings" onClick=${openSettings} text=${t("Factory settings…")}/></div><//>`,
        conflict && html`<${Callout} key="conflict" compact intent="warning" role="alert"><div className="ff-notice-row">${t("The file changed since it was read.")}
            <${Action} onClick=${discard} text=${t("Reload")}/><${Action} intent="warning" onClick=${() => save(true)} text=${t("Overwrite")}/></div><//>`,
        failure && html`<${Callout} key="failure" compact intent="danger" role="alert">${failure}<//>`,
    ].filter(Boolean);

    const editorBar = html`<${Select} fill=${false} aria-label=${t("Workflow")} value=${name} disabled=${draft?.dirty || workflows.length === 0 && !draft?.fresh}
            change=${value => { setName(value); select(null); setDraft(null); setTrail([]); }}
            options=${[...(workflows.length === 0 && !draft?.fresh ? [{value: "", label: t("No workflow yet")}] : []),
                ...(draft?.fresh ? [{value: draft.name, label: draft.name}] : []),
                ...workflows.map(w => ({value: w.name, label: w.displayName ? w.displayName + " · " + w.name : w.name}))]}/>
        ${name && !readOnly && !draft?.fresh && html`<${WorkflowMenu} name=${name} popup=${["menu", "rename", "delete"].includes(popup) ? popup : null} setPopup=${setPopup}
            settings=${openSettings} create=${() => setCreating("")}
            ready=${connected && !draft?.dirty} busy=${busy}
            rename=${async newName => { if (!await invoke("workflow.rename", {name, newName}, false)) return; setPopup(null); setName(newName); setDraft(null); reworkflows.current(); }}
            duplicate=${async () => { const copy = await invoke("workflow.duplicate", {name}, false); if (!copy) return; select(null); setName(copy); setDraft(null); reworkflows.current(); }}
            remove=${async () => { if (!await invoke("workflow.delete", {name}, false)) return; setPopup(null); select(null); setName(null); setDraft(null); reworkflows.current(); }}/>`}
        ${creating == null ? (!name || draft?.fresh || readOnly) && html`<${Action} symbol="plus" variant="minimal" disabled=${!connected || draft?.dirty} onClick=${() => setCreating("")} text=${t("New workflow")}/>`
            : html`<${Text} size="small" autoFocus value=${creating} change=${setCreating} placeholder=${t("Letters, digits, - and _")} aria-label=${t("Name of the new workflow")}
                onKeyDown=${e => { if (e.key === "Enter") create(); if (e.key === "Escape") setCreating(null); }}/>
                <${Action} intent="primary" disabled=${!workflowName.test(creating.trim()) || workflows.some(w => w.name === creating.trim())} onClick=${create} text=${t("Create")}/>
                <${Action} variant="minimal" onClick=${() => setCreating(null)} text=${t("Cancel")}/>`}
        ${trail.length > 0 && !draft?.dirty && html`<${Action} symbol="arrow-left" variant="minimal" onClick=${() => {
            setName(trail[trail.length - 1]); setTrail(trail.slice(0, -1)); setDraft(null); select(null);
        }} text=${t("Back to {name}", {name: trail[trail.length - 1]})}/>`}
        <span className="ff-grow"></span>
        ${editing && problems.length > 0 && html`<span className="ff-pop-anchor"><${Action} className="ff-warn ff-pop-button" symbol="triangle-alert" aria-expanded=${popup === "problems"}
                onClick=${() => setPopup(popup === "problems" ? null : "problems")} text=${problems.length === 1 ? t("1 problem") : t("{count} problems", {count: problems.length})}/>
            ${popup === "problems" && html`<${ProblemList} problems=${problems} definition=${definition} show=${showBlock}/>`}</span>`}
        ${editing && html`<span className="ff-draft" style=${{visibility: draft.dirty ? "visible" : "hidden"}}>
                <span className=${draft.dirty ? "ff-unsaved" : undefined} title=${t("Unsaved changes")}>
                    <span className="ff-dot"></span><span className="ff-draft-label">${t("Unsaved changes")}</span></span>
                <${Action} symbol="undo-2" variant="minimal" disabled=${busy || !draft.dirty} onClick=${discard} text=${t("Discard")}/>
            </span>
            <span className="ff-divider"></span>
            <${Action} symbol="panel-left" variant="minimal" active=${sides.palette} aria-pressed=${sides.palette} title=${sides.palette ? t("Hide the palette") : t("Show the palette")}
                aria-label=${t("Palette")} onClick=${() => setSides({...sides, palette: !sides.palette})}/>
            <${Action} symbol="panel-right" variant="minimal" active=${sides.panel} aria-pressed=${sides.panel} title=${sides.panel ? t("Hide the inspector") : t("Show the inspector")}
                aria-label=${t("Inspector")} onClick=${() => setSides({...sides, panel: !sides.panel})}/>
            <span className="ff-divider"></span>
            <${Action} symbol="play" disabled=${draft.fresh} onClick=${startRun} text=${t("Start run…")}
                title=${!connected ? t("The Factory service is not running.") : draft.fresh || draft.dirty ? t("Save the workflow first: a run starts the saved version.")
                    : (draft.errors ?? []).length > 0 ? t("Fix the problems of the workflow first.") : undefined}/>
            <${Action} symbol="save" intent=${draft.dirty ? "primary" : "none"} disabled=${!draft.dirty || busy || !connected} onClick=${() => save(false)} text=${t("Save")}/>`}`;

    // The clipboard and the arrangement act on the board: their buttons are with its zoom, not in the header.
    const layouts = [["compact", t("Compact")], ["horizontal", t("Horizontal")], ["vertical", t("Vertical")]];
    const modifier = /Mac/.test(globalThis.navigator?.platform) ? "Cmd" : "Ctrl";
    const boardTools = html`<${ControlButton} title=${t("Undo") + " (" + modifier + "+Z)"} aria-label=${t("Undo")}
            disabled=${!draft?.past?.length} onClick=${() => restore(false)}>${icon("undo-2", 13)}<//>
        <${ControlButton} title=${t("Redo") + " (" + modifier + "+Shift+Z)"} aria-label=${t("Redo")}
            disabled=${!draft?.future?.length} onClick=${() => restore(true)}>${icon("redo-2", 13)}<//>
        <${ControlButton} title=${t("Copy (Cmd+C)")} aria-label=${t("Copy (Cmd+C)")} disabled=${markedBlocks.length === 0} onClick=${copy}>${icon("copy", 12)}<//>
        <${ControlButton} title=${t("Cut (Cmd+X)")} aria-label=${t("Cut (Cmd+X)")} disabled=${markedBlocks.length === 0} onClick=${cutOut}>${icon("scissors", 12)}<//>
        <${ControlButton} title=${clipboard ? t("Paste {count} blocks (Cmd+V)", {count: clipboard.blocks.length}) : t("Paste (Cmd+V)")} aria-label=${t("Paste (Cmd+V)")}
            disabled=${!clipboard} onClick=${pasteIn}>${icon("clipboard-paste", 12)}<//>`;

    const runBar = html`${runId ? html`<span className="ff-hint">${t("Runs")} ›</span><span className="ff-mono">${runId}</span>`
            : html`<span className="ff-hint">${t("All runs of the project")}</span>`}
        <span className="ff-grow"></span>
        ${!runId && html`<${Action} variant="minimal" symbol="trash-2" disabled=${!connected || !(runs.data ?? []).some(r => r.status === "finished" || r.status === "cancelled")}
            onClick=${() => setCleaning(true)} text=${t("Clean up…")}/>`}
        <${Action} intent="primary" symbol="play" disabled=${!connected || workflows.length === 0} onClick=${startRun} text=${t("New run…")}/>`;

    // The state did not come and no read is on its way: the window lost the plugin, as CodeAlta does now and then when
    // a tab moves between windows. Nothing reads again by itself then, in any view.
    const lost = !state.data && state.error && !state.loading && html`<${NonIdealState} icon=${icon("unplug", 40)} title=${t("The canvas cannot reach the plugin")}
        description=${html`${said(state.error.message)} ${t("If Retry does not help, close this tab and open the Factory again.")}`}
        action=${html`<${Action} symbol="rotate-cw" onClick=${() => { restate.current(); reload.current(); document.reload(); catalog.reload(); automations.reload(); projectSettings.reload(); }} text=${t("Retry")}/>`}/>`;
    const empty = view === "runs"
        ? run.error ? html`<${NonIdealState} icon=${icon("circle-x", 40)} description=${t("The run could not be read.")}/>` : html`<${NonIdealState} icon=${html`<${Spinner} size=${28}/>`} description=${t("Loading…")}/>`
        : !state.data || name && !document.error && !read ? html`<${NonIdealState} icon=${html`<${Spinner} size=${28}/>`} description=${t("Loading…")}/>`
        : name && document.error ? html`<${NonIdealState} icon=${icon("circle-x", 40)} description=${t("The workflow could not be read: {reason}", {reason: said(document.error.message)})}
            action=${html`<${Action} symbol="rotate-cw" onClick=${() => document.reload()} text=${t("Retry")}/>`}/>`
        : html`<${NonIdealState} icon=${icon("workflow", 40)} description=${t("Create the first workflow of this project.")}
            action=${connected && creating == null ? html`<div className="ff-actions" style=${{justifyContent: "center"}}><${Action} symbol="plus" intent="primary" onClick=${() => setCreating("")} text=${t("New workflow")}/>
                <${Action} variant="minimal" symbol="package" onClick=${openSettings} text=${t("Install samples…")}/></div>` : undefined}/>`;

    return html`<div ref=${app} className="ff-app"><style>${styles}</style>
        <header className="ff-bar">
            ${updateTitle ? html`<button type="button" className="ff-emblem ff-update" title=${updateTitle} aria-label=${updateTitle}
                onClick=${openSettings}>${icon("download", 15)}</button>` : html`<span className="ff-emblem">${icon("workflow", 16)}</span>`}
            <strong className="ff-title">${t("Factory")}</strong>
            <${Segmented} label=${t("View")} value=${view} change=${next => next === "editor" ? toEditor(null) : next === "insights" ? showInsights() : showRuns()}
                options=${[{value: "editor", label: t("Editor")}, {value: "runs", label: t("Runs"),
                    end: needing > 0 ? html`<span className="ff-count" title=${t("{count} runs need you", {count: needing})}>${needing}</span>` : null},
                    {value: "insights", label: t("Insights")}]}/>
            <span className="ff-divider"></span>
            ${view === "editor" ? editorBar : view === "insights" ? html`<span className="ff-hint">${t("How the runs of the project do")}</span><span className="ff-grow"></span>` : runBar}
            <${Tag} minimal round intent=${connected ? "success" : "danger"} title=${state.data?.state ?? ""} icon=${icon(connected ? "plug-zap" : "unplug", 12)}>${connected ? t("connected") : t("not connected")}<//>
        </header>
        ${notices.length > 0 && html`<div className="ff-notices">${notices}</div>`}
        ${lost ? html`<main className="ff-work ff-runs-main">${lost}</main>`
        : view === "insights" ? html`<main className="ff-work ff-runs-main"><${Insights} workflows=${workflows} runs=${runs.data} preferred=${name} open=${openRun} busy=${busy}
            ask=${async input => { const session = await invoke("insights.ask", {...input, language: language()}, false); if (session) alta.host.openSession(session); }}/></main>`
        : view === "runs" && !runId ? html`<main className="ff-work ff-runs-main">${runs.data === undefined
            ? runs.error ? html`<${NonIdealState} icon=${icon("circle-x", 40)} description=${t("The runs could not be read.")} action=${html`<${Action} symbol="rotate-cw" onClick=${() => runs.reload()} text=${t("Retry")}/>`}/>`
                : html`<${NonIdealState} icon=${html`<${Spinner} size=${28}/>`} description=${t("Loading…")}/>`
            : html`<${RunsOverview} runs=${runs.data} workflows=${workflows} plans=${plans} listing=${listing} change=${setListing}
            open=${openRun} invoke=${invoke} busy=${busy} now=${now} answer=${readStep} decide=${readStep} cancel=${cancelRun}/>`}</main>`
        : readOnly ? html`<main className="ff-work ff-read-only">
            <${Callout} intent="warning" role="alert" title=${t("Read-only workflow")}>${draft.errors.map(error => said(error)).join("\n")}<//>
            <pre>${draft.source}</pre></main>`
        : html`${shown && html`<${RunHead} run=${shown} definition=${own} previewing=${previewing != null} workflows=${workflows} position=${position} count=${ordered.length} step=${delta => openRun(ordered[position + delta].id)}
            back=${() => setRunId(null)} toEditor=${toEditor} openLink=${url => alta.host.openLink(url)} invoke=${invoke} busy=${busy} now=${now} cancel=${cancelRun}
            open=${openRun} resume=${(run, moving) => openPreview(run, [], moving)}
            restart=${async () => { const next = await invoke("runs.restart", {runId: shown.id, language: language()}); if (next) openRun(next.id); }}/>`}
        ${previewing && html`<${PreviewBand} key=${previewing.key} run=${shown} preview=${continuation} busy=${busy} close=${endPreview} go=${continuePreview}/>`}
        <div className="ff-work">
            ${editing && sides.palette && html`<${Palette} presets=${presets.data ?? []} add=${addAfterSelected} selected=${selected} problems=${problems}
                outline=${[{id: START, type: START}, ...definition.blocks, {id: END, type: END}]}
                choose=${id => { select(id); setManaging(false); fitBoard({nodes: [{id}], maxZoom: 1, padding: .4, duration: 200}); }}/>`}
            <main className=${"ff-board" + (boardRun?.preview ? " ff-board-preview" : "") + (moving ? " ff-board-moving" : "") + (continuation.adding && moving ? " ff-board-adding" : "")
                    + (tokenGesture.drag ? " ff-board-dragging" : "")
                    + (boardRun?.preview && continuation.held.reading ? " ff-board-reading" : "")} ref=${boardElement} ...${gesture.events(below)} ...${tokenGesture.events}
                onDragOver=${e => { if (editing && e.dataTransfer.types.includes("application/x-factory-block")) { e.preventDefault(); e.dataTransfer.dropEffect = "copy"; } }}
                onDrop=${e => {
                    const raw = e.dataTransfer.getData("application/x-factory-block");
                    if (!raw || !editing || !board.current) return;
                    e.preventDefault();
                    const {type, preset, fields} = JSON.parse(raw);
                    const found = preset ? (presets.data ?? []).find(p => p.origin === preset.origin && p.name === preset.name) : null;
                    const at = board.current.screenToFlowPosition({x: e.clientX, y: e.clientY});
                    addTo(type, found, [Math.round(at.x - BLOCK.w / 2), Math.round(at.y - BLOCK.h / 2)], null, fields);
                }}>
                ${below ? html`<${ReactFlow} nodes=${below.nodes} edges=${below.edges} nodeTypes=${types} edgeTypes=${lines} minZoom=${fitOptions.minZoom} fitView fitViewOptions=${standingFit ?? fitOptions} onInit=${instance => { board.current = instance; }} ...${heldStill} ...${boardKeys}
                    onMoveStart=${event => { if (event) autoFit.current = false; }}
                    nodesDraggable=${editing && !overlay} nodesConnectable=${editing && !overlay} edgesReconnectable=${editing && !overlay} reconnectRadius=${5} elementsSelectable=${true}
                    ...${hoverEvents("")}
                    onEdgeContextMenu=${(e, edge) => chooseSides(e, definition.connections.find(c => edgeKey(c) === edge.id))}
                    onNodesChange=${moved("")} onPaneClick=${() => { select(null); setPending(null); }}
                    onNodeClick=${(_, node) => clicked(contexts[0], node)}
                    onClickConnectStart=${(_, handle) => { if (handle.handleType === "source") setPending({from: handle.nodeId, port: handle.handleId}); }}
                    onConnectEnd=${dropped}
                    onConnect=${c => { setPending(null); edit(d => connect(d, c.source, c.sourceHandle, c.target)); }}
                    onReconnect=${(old, c) => edit(d => reconnect(d, old.id, c.source, c.sourceHandle, c.target))}
                    onDelete=${({nodes, edges}) => {
                        if (!editing) return;
                        edit(d => nodes.reduce((next, node) => removeBlock(next, node.id),
                            edges.reduce((next, edge) => disconnect(next, edge.id), d)));
                        if (nodes.length) select(null);
                    }}>
                    <${Masses} masses=${below.masses} routes=${below.routes} stacked=${below.stacked} board=${below.board && overlay ? below.board + "|under " + layers.join("/") : below.board} still=${below.still} holding=${below.holding} id="ff-merge-below"/>
                    <${Background}/><${Controls} showInteractive=${false} fitViewOptions=${fitOptions}
                        onZoomIn=${() => { autoFit.current = false; }} onZoomOut=${() => { autoFit.current = false; }}
                        onFitView=${() => { autoFit.current = true; }}>${editing && !overlay && boardTools}<//><//>`
                    : html`<div className="ff-empty">${empty}</div>`}
                ${editing && !overlay && html`<div className="ff-layouts ff-seg" role="group" aria-label=${t("Arrange blocks")}>
                    ${layouts.map(([mode, label]) => html`<button type="button" key=${mode} title=${t("Arrange blocks and reset all routes") + ": " + label}
                        onClick=${() => { edit(d => autoArrange(d, mode, sizeFor(""))); fit(); }}>${label}</button>`)}</div><${Legend}/>`}
                ${editing && popup?.edge && html`<section className="ff-popover ff-sides" role="dialog" aria-label=${t("Connection sides")}
                    style=${{left: popup.x, top: popup.y}}>
                    ${["fromSide", "toSide"].filter(field => !popup.field || popup.field === field).map(field => html`<${Field} key=${field}
                        label=${field === "fromSide" ? t("Output of {block}", {block: popup.edge.from + "." + popup.edge.port}) : t("Input of {block}", {block: popup.edge.to})}>
                        <${Select} autoFocus=${field === (popup.field ?? "fromSide")} value=${popup.edge[field] ?? ""}
                            options=${[{value: "", label: t("Automatic")}, {value: "left", label: t("Left")}, {value: "right", label: t("Right")},
                                {value: "top", label: t("Top")}, {value: "bottom", label: t("Bottom")}]}
                            change=${side => changeSide(popup.edge, field, side)}/><//>`)}
                    ${definition.connections.filter(c => c.from === popup.edge.from && c.port === popup.edge.port).length > 1 &&
                        html`<small>${t("Shared output")}</small>`}
                    <div className="ff-actions"><${Action} text=${t("Reset route")} onClick=${() => {
                        edit(d => setPath(d, popup.edge, null)); setPopup(null);
                    }}/></div>
                    <small>${t("Arrow keys move a segment. Use [ and ] to switch segments and bends. R resets the route.")}</small>
                </section>`}
                ${shown && html`<div className="ff-sr-only" aria-live="polite">${told}</div>`}
                ${moving && html`<div className="ff-pending ff-pending-low" role="status">${continuation.adding ? t("Click a point to put another token there. Esc cancels.")
                    : t("Drag a token to a point: at the end of a connection it goes on before the block, at its beginning behind the block it leaves. A click on a token takes it away.")}</div>`}
                ${editing && pending && html`<div className="ff-pending" role="status">${rich("Click the block that {port} of {block} leads to. Esc cancels.",
                    {port: html`<code>${pending.port}</code>`, block: html`<b>${pending.from}</b>`})}</div>`}
                ${above && html`<div className="ff-backdrop"></div>
                    <section className="ff-overlay" aria-label=${overlay.label}>
                        <header className="ff-overlay-head"><span className="ff-emblem">${icon("workflow", 15)}</span>${contexts.map((ctx, index) => html`<span key=${index} className="ff-crumb">
                            ${index > 0 && html`<span className="ff-hint">›</span>`}
                            <${Action} variant="minimal" disabled=${index === contexts.length - 1} onClick=${() => setLayers(layers.slice(0, index))} text=${ctx.label}/></span>`)}
                            <span className="ff-grow"></span>
                            <${Action} variant="minimal" symbol="x" title=${t("Close")} aria-label=${t("Close")} onClick=${() => setLayers([])}/></header>
                        <div className="ff-overlay-board">
                            <${ReactFlow} key=${layers.join("/")} nodes=${above.nodes} edges=${above.edges} ...${hoverEvents(overlay.prefix)} nodeTypes=${types} edgeTypes=${lines} minZoom=${fitOptions.minZoom} fitView fitViewOptions=${fitOptions} ...${heldStill} ...${boardKeys}
                                nodesDraggable=${false} nodesConnectable=${false} elementsSelectable=${true}
                                onNodesChange=${moved(overlay.prefix)} onPaneClick=${() => select(null)} onNodeClick=${(_, node) => clicked(overlay, node)}>
                                <${Masses} masses=${above.masses} routes=${above.routes} stacked=${above.stacked} board=${above.board} still=${above.still} holding=${above.holding} id="ff-merge-above"/>
                                <${Background}/><${Controls} showInteractive=${false} fitViewOptions=${fitOptions}/><//></div>
                    </section>`}
            </main>
            ${previewing ? html`<${ContinuePanel} preview=${continuation} workflows=${workflows}/>`
                : shown ? html`<${RunPanel} run=${shown} definition=${own} workflows=${workflows} highlight=${selected} invoke=${invoke} busy=${busy} back=${() => setRunId(null)} view=${block => setViewing({id: shown.id, block: block.block, round: block.round})}
                invocations=${invocationPath} openInvocation=${openAttempt} closeInvocation=${() => setAttemptView({run: shown.id, path: invocationPath.slice(0, -1)})}
                decide=${({block, round}) => setDeciding({run: shown.id, invocation: invocationPath.at(-1), block, round})}
                reading=${step ? step.block + "#" + step.round : null} now=${now} openSession=${openSession} open=${openRun}/>`
                : !editing || !sides.panel ? null
                : managing === "models" ? html`<${ModelProfiles} models=${models.data ?? []} catalog=${catalog.data?.models ?? []} invoke=${invoke} busy=${busy} close=${() => setManaging(false)}
                    changed=${() => { models.reload(); state.reload(); document.reload(); }}/>`
                : markedBlocks.length > 1 ? html`<${SubflowMaker} count=${markedBlocks.length} workflows=${workflows} make=${moveOut}/>`
                : selected === START || selected === END ? html`<${EndsPanel} definition=${definition} id=${selected} edit=${edit} problems=${problems.filter(problem => problem.block === selected)}/>`
                : definition.blocks.some(b => b.id === selected) ? html`<${Inspector} definition=${definition} id=${selected} edit=${edit} select=${select} latest=${flowRuns.find(r => r.source?.kind === "issue" || r.source?.kind === "pr") ?? flowRuns[0]}
                    gatesOfAgents=${gatesOfAgents}
                    problems=${problems.filter(problem => problem.block === selected)}
                    workflows=${workflows} current=${name} openFlow=${flow => {
                        if (draft?.dirty) { setFailure(t("Save the workflow first.")); return; }
                        setTrail(current => [...current, name]); setName(flow); setDraft(null); select(null);
                    }}
                    models=${models.data ?? []} catalog=${catalog.data?.models ?? []} profiles=${catalog.data?.profiles ?? []} openPreset=${path => { if (presetPath.test(path ?? "")) alta.host.openFile(path); }}
                    canOpen=${scriptName.test(definition.blocks.find(b => b.id === selected)?.file ?? "") && files.includes(definition.blocks.find(b => b.id === selected)?.file)}
                    openScript=${file => { if (scriptName.test(file ?? "")) alta.host.openFile(name.startsWith("shared/") ? read.folder + "/" + file : ".alta/factory/workflows/" + name + "/" + file); }}/>`
                : html`<${WorkflowSettings} name=${name} definition=${definition} edit=${edit} models=${models.data ?? []} automations=${automations} project=${projectSettings} invoke=${invoke} busy=${busy}
                    manageModels=${() => setManaging("models")}
                    recent=${flowRuns.slice(0, 3)} openRun=${openRun}
                    allRuns=${() => { setListing({...listing, filter: "all", query: "", workflow: name}); setRunId(null); setView("runs"); select(null); }}
                    modules=${read?.modules}/>`}
        </div>`}
        ${step && html`<${StepView} run=${viewed} block=${step} definition=${viewed === shown ? own : plans[viewed.id]} invoke=${invoke} busy=${busy} failure=${failure}
            close=${() => setViewing(null)} go=${b => setViewing({id: viewed.id, block: b.block, round: b.round})}
            openSession=${openSession} openLink=${url => alta.host.openLink(url)} open=${id => { setViewing(null); openRun(id); }}/>`}
        ${deciding && deciding.run === shown?.id && html`<${AttemptDecision} key=${deciding.invocation} run=${shown} invocation=${deciding.invocation} block=${deciding.block} round=${deciding.round}
            invoke=${invoke} busy=${busy} failure=${failure} close=${() => setDeciding(null)}/>`}
        ${starting && (editing || view === "runs") && html`<${StartDialog} workflows=${workflows} runs=${runs.data ?? []} name=${view === "editor" ? name : shown ? flowOf(shown, workflows) : listing.workflow || name}
            fixed=${view === "editor"} readyOf=${readyOf} keyOf=${keyOf} invoke=${invoke} busy=${busy}
            failure=${failure} started=${started => { setStarting(false); runs.reload(); openRun(started.id); }} close=${() => setStarting(false)}/>`}
        ${cancelling && view === "runs" && html`<${CancelDialog} run=${cancelling} invoke=${invoke} busy=${busy} failure=${failure} close=${() => setCancelling(null)}/>`}
        ${cleaning && view === "runs" && html`<${CleanupDialog} runs=${runs.data ?? []} invoke=${invoke} busy=${busy} failure=${failure} close=${() => setCleaning(false)}
            done=${outcome => { setCleaning(false); runs.reload();
                alta.host.notify(cleanupText(outcome), {tone: "success"}); }}/>`}
    </div>`;
}
