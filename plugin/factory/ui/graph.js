// What the editor does to a workflow definition. Every function returns a new definition and leaves the old one alone.

export const START = "start", END = "end";

export const emptyWorkflow = () => ({version: 2, blocks: [], connections: []});

export const edgeKey = c => c.from + "|" + c.port + "|" + c.to;

export function portsOf(id, definition) {
    if (id === START) return ["next"];
    if (id === END) return [];
    const block = definition.blocks.find(b => b.id === id);
    if (!block) return [];
    if (block.type === "command") return ["pass", "fail"];
    if (block.ports) return block.ports;
    if (block.type === "wait") return [];
    if (block.type === "agent") return ["next"];
    if (block.type === "flow") return block.ports ?? [];
    if (block.type === "exit") return [];
    // A script of the first stage names no ports: it has the ones its connections use.
    return [...new Set(definition.connections.filter(c => c.from === id).map(c => c.port))];
}

export const incoming = (definition, id) => definition.connections.filter(c => c.to === id).length;

// How far every block is from the start; a block no connection reaches comes after the others, and the end last.
export function depthsOf(definition) {
    const depth = {[START]: 0};
    const queue = [START];
    while (queue.length) {
        const id = queue.shift();
        for (const c of definition.connections.filter(c => c.from === id && c.to !== END))
            if (!(c.to in depth)) { depth[c.to] = depth[id] + 1; queue.push(c.to); }
    }
    const ids = [START, ...definition.blocks.map(b => b.id)];
    let last = Math.max(0, ...ids.filter(id => id in depth).map(id => depth[id]));
    for (const id of ids) if (!(id in depth)) depth[id] = ++last;
    depth[END] = Math.max(...ids.map(id => depth[id])) + 1;
    return depth;
}

export const ACROSS = 300, DOWN = 150, PER_ROW = 4;

// Columns by the distance from the start, four to a row, and every second row runs right to left like a snake, so
// that a long workflow without positions stays in view. Blocks at the same distance stand below each other.
export function arrange(definition) {
    const depth = depthsOf(definition);
    const stacks = {};
    for (const id of [START, ...definition.blocks.map(b => b.id), END]) (stacks[depth[id]] ??= []).push(id);
    const layout = {};
    let top = 0;
    for (let row = 0; row * PER_ROW <= depth[END]; row++) {
        let tallest = 1;
        for (let column = 0; column < PER_ROW; column++) {
            const stack = stacks[row * PER_ROW + column] ?? [];
            const x = (row % 2 === 0 ? column : PER_ROW - 1 - column) * ACROSS;
            stack.forEach((id, index) => { layout[id] = [x, top + index * DOWN]; });
            tallest = Math.max(tallest, stack.length);
        }
        top += tallest * DOWN + 90;
    }
    return layout;
}

const opposite = {left: "right", right: "left", top: "bottom", bottom: "top"};

// Where every connection leaves its block and enters the next one. A connection back to a block nearer the start
// leaves below and enters from above. Any other into another row leaves below or above and runs between the rows,
// and one in the same row leaves on the side where its target lies, so that a row can run right to left.
// A port has one side: that of its first connection.
export function sidesOf(definition, layout) {
    const depth = depthsOf(definition);
    const connections = {}, outputs = {}, inputs = {};
    for (const c of definition.connections) {
        const back = c.to !== END && depth[c.to] <= depth[c.from];
        const [a, b] = [layout[c.from], layout[c.to]];
        // A connection to a block that is not there is an error the editor shows; it is not drawn.
        if (!a || !b) continue;
        const toward = Math.abs(b[1] - a[1]) > 60 ? (b[1] > a[1] ? "bottom" : "top") : b[0] < a[0] ? "left" : "right";
        const out = (outputs[c.from] ??= {})[c.port] ??= back ? "bottom" : toward;
        const into = back ? "top" : opposite[out];
        (inputs[c.to] ??= new Set()).add(into);
        connections[edgeKey(c)] = {back, out, in: into};
    }
    const handles = id => ({
        inputs: id === START ? [] : [...(inputs[id] ?? new Set(["left"]))],
        outputs: Object.fromEntries(portsOf(id, definition).map(port => [port, outputs[id]?.[port] ?? "right"])),
    });
    return {connections, handles};
}

export function layoutOf(definition) {
    const arranged = arrange(definition);
    const placed = Object.fromEntries(Object.keys(arranged).map(id => [id, definition.layout?.[id] ?? arranged[id]]));
    // In a run, a subflow that was put in stands where its block stood.
    for (const s of definition.subflows ?? []) if (definition.layout?.[s.id]) placed[s.id] = definition.layout[s.id];
    return placed;
}

// A new block of a type, or an agent block that uses a preset (named after it: triage, triage-2, …).
export function addBlock(definition, type, preset = null) {
    let id;
    if (preset) {
        let number = 1;
        id = preset.name;
        while (definition.blocks.some(b => b.id === id) || !validId(id)) id = preset.name + "-" + ++number;
    } else {
        let number = 1;
        while (definition.blocks.some(b => b.id === type + "-" + number)) number++;
        id = type + "-" + number;
    }
    const block = preset ? {id, type: "agent", use: preset.name}
        : type === "script" ? {id, type, file: id + ".ts", ports: ["next"]}
        : type === "wait" ? {id, type, ports: ["approve", "revise"], summarize: true}
        : type === "agent" ? {id, type, prompt: "", ports: ["next"]}
        : type === "flow" ? {id, type, flow: "", ports: []}
        : type === "exit" ? {id, type}
        : {id, type, command: ""};
    const layout = layoutOf(definition);
    const others = Object.entries(layout).filter(([key]) => key !== END).map(([, at]) => at);
    const at = [Math.max(...others.map(p => p[0])) + ACROSS, Math.min(...others.map(p => p[1]))];
    if (layout[END][0] <= at[0]) layout[END] = [at[0] + ACROSS, layout[END][1]];
    return {definition: {...definition, blocks: [...definition.blocks, block], layout: {...layout, [id]: at}}, id};
}

export function removeBlock(definition, id) {
    if (id === START || id === END) return definition;
    const layout = {...definition.layout};
    delete layout[id];
    return {...definition, blocks: definition.blocks.filter(b => b.id !== id),
        connections: definition.connections.filter(c => c.from !== id && c.to !== id), layout};
}

// What is copied: the blocks, the connections among them, and their places from the top left of the first.
export function copyOf(definition, ids) {
    const kept = new Set(ids.filter(id => definition.blocks.some(b => b.id === id)));
    if (kept.size === 0) return null;
    const places = layoutOf(definition);
    const left = Math.min(...[...kept].map(id => places[id][0])), top = Math.min(...[...kept].map(id => places[id][1]));
    return {blocks: definition.blocks.filter(b => kept.has(b.id)),
        connections: definition.connections.filter(c => kept.has(c.from) && kept.has(c.to)),
        layout: Object.fromEntries([...kept].map(id => [id, [places[id][0] - left, places[id][1] - top]]))};
}

// Puts copied blocks right of the blocks there; a block whose id is taken gets the next free one (lint-2).
export function paste(definition, copied) {
    const taken = new Set([START, END, ...definition.blocks.map(b => b.id)]);
    const renamed = {};
    for (const block of copied.blocks) {
        let id = block.id;
        for (let number = 2; taken.has(id); number++) id = block.id + "-" + number;
        taken.add(id);
        renamed[block.id] = id;
    }
    const places = layoutOf(definition);
    const others = Object.entries(places).filter(([id]) => id !== END).map(([, at]) => at);
    const left = Math.max(...others.map(at => at[0])) + ACROSS, top = Math.min(...others.map(at => at[1]));
    const layout = {...places};
    for (const block of copied.blocks) layout[renamed[block.id]] = [left + copied.layout[block.id][0], top + copied.layout[block.id][1]];
    if (layout[END][0] <= Math.max(...copied.blocks.map(b => layout[renamed[b.id]][0]))) layout[END] = [Math.max(...copied.blocks.map(b => layout[renamed[b.id]][0])) + ACROSS, layout[END][1]];
    return {definition: {...definition, layout,
        blocks: [...definition.blocks, ...copied.blocks.map(b => ({...b, id: renamed[b.id]}))],
        connections: [...definition.connections, ...copied.connections.map(c => ({from: renamed[c.from], port: c.port, to: renamed[c.to]}))]},
        ids: copied.blocks.map(b => renamed[b.id])};
}

// What the board of a run shows: every subflow the service put in is one block of type "flow" again, whose ports
// are those its blocks lead out by. Connections inside it are left out, and those that leave or enter it become its
// connections, one for each port and target; it opens over the board.
// merged: for every connection shown, the keys of the connections of the run it stands for.
export function viewOf(definition) {
    const closed = definition.subflows ?? [];
    const into = id => closed.find(s => s.blocks.includes(id))?.id ?? id;
    const connections = [], merged = {};
    for (const c of definition.connections) {
        const shown = {from: into(c.from), port: c.port, to: into(c.to)};
        if (shown.from === shown.to && shown.from !== c.from) continue;
        const key = edgeKey(shown);
        if (!merged[key]) { merged[key] = []; connections.push(shown); }
        merged[key].push(edgeKey(c));
    }
    // A subflow inside another is part of it.
    const outer = closed.filter(s => !closed.some(o => o !== s && s.id.startsWith(o.id + ".")));
    const hidden = new Set(closed.flatMap(s => s.blocks));
    const blocks = [...definition.blocks.filter(b => !hidden.has(b.id)), ...outer.map(s => ({id: s.id, type: "flow", flow: s.flow, label: s.label,
        members: s.blocks, ports: [...new Set(connections.filter(c => c.from === s.id).map(c => c.port))]}))];
    return {definition: {...definition, blocks, connections}, merged};
}

// Moves blocks into a new workflow that runs as a subflow in their place. What leads into them must reach one block,
// where the subflow starts. Every port they lead out by becomes an exit of that name, or one per target, named by
// port and target, where the port leads to several. The answer is {outer, inner, id} or {error, params}.
export function extract(definition, ids, name, displayName) {
    const blockOf = id => definition.blocks.find(b => b.id === id);
    const members = new Set(ids.filter(id => blockOf(id)));
    if (members.size === 0) return {error: "Select the blocks to move."};
    const scripts = [...members].filter(id => blockOf(id).type === "script");
    if (scripts.length > 0) return {error: "Script blocks cannot be moved into a subflow yet: {blocks}.", params: {blocks: scripts.join(", ")}};
    const incoming = definition.connections.filter(c => !members.has(c.from) && members.has(c.to));
    const entries = [...new Set(incoming.map(c => c.to))];
    if (entries.length !== 1) return entries.length === 0 ? {error: "Nothing leads into these blocks."}
        : {error: "What leads into these blocks reaches {count} of them; a subflow starts at one.", params: {count: entries.length}};

    const outgoing = definition.connections.filter(c => members.has(c.from) && !members.has(c.to));
    const targets = port => new Set(outgoing.filter(c => c.port === port).map(c => c.to));
    const exitOf = c => { const exit = targets(c.port).size > 1 ? c.port + "-" + c.to : c.port; return members.has(exit) || exit === START || exit === END ? exit + "-out" : exit; };
    const exits = [...new Set(outgoing.map(exitOf))];
    let id = validId(name) ? name : "subflow";
    for (let number = 2; definition.blocks.some(b => b.id === id && !members.has(b.id)); number++) id = (validId(name) ? name : "subflow") + "-" + number;

    // The subflow keeps the places of its blocks, with its start on the left and its exits on the right.
    const places = layoutOf(definition);
    const kept = [...members].map(m => places[m]);
    const left = Math.min(...kept.map(p => p[0])), top = Math.min(...kept.map(p => p[1])), right = Math.max(...kept.map(p => p[0]));
    const layout = {[START]: [0, places[entries[0]][1] - top]};
    for (const m of members) layout[m] = [places[m][0] - left + ACROSS, places[m][1] - top];
    exits.forEach((exit, index) => { layout[exit] = [right - left + 2 * ACROSS, index * DOWN]; });
    const inner = {version: 2, ...(displayName ? {displayName} : {}),
        blocks: [...definition.blocks.filter(b => members.has(b.id)), ...exits.map(exit => ({id: exit, type: "exit"}))],
        connections: [{from: START, port: "next", to: entries[0]},
            ...definition.connections.filter(c => members.has(c.from) && members.has(c.to)),
            ...outgoing.map(c => ({from: c.from, port: c.port, to: exitOf(c)}))],
        layout};

    const once = list => list.filter((c, index) => list.findIndex(o => edgeKey(o) === edgeKey(c)) === index);
    const outerLayout = Object.fromEntries(Object.entries(places).filter(([key]) => !members.has(key)));
    outerLayout[id] = places[entries[0]];
    const outer = {...definition,
        blocks: [...definition.blocks.filter(b => !members.has(b.id)), {id, type: "flow", flow: name, ports: exits}],
        connections: once([...definition.connections.filter(c => !members.has(c.from) && !members.has(c.to)),
            ...incoming.map(c => ({from: c.from, port: c.port, to: id})),
            ...outgoing.map(c => ({from: id, port: exitOf(c), to: c.to}))]),
        layout: outerLayout};
    return {outer, inner, id};
}

const urgency = ["asking", "running", "waiting", "failed", "blocked", "cancelled", "done"];

// Where a subflow stands in a run: the most urgent state among its blocks, with the block it comes from.
export function subflowState(subflow, latest) {
    const reached = subflow.blocks.map(id => latest[id]).filter(Boolean);
    if (reached.length === 0) return null;
    for (const status of urgency) {
        const block = reached.find(b => b.status === status);
        if (block) return {status, block: block.block};
    }
    return {status: reached[0].status, block: reached[0].block};
}

// A second connection at the same output is added: both targets then start at once.
export function connect(definition, from, port, to) {
    if (!port || from === END || to === START) return definition;
    const connection = {from, port, to};
    if (definition.connections.some(c => edgeKey(c) === edgeKey(connection))) return definition;
    return {...definition, connections: [...definition.connections, connection]};
}

export const disconnect = (definition, key) => ({...definition, connections: definition.connections.filter(c => edgeKey(c) !== key)});

export function updateBlock(definition, id, patch) {
    const blocks = definition.blocks.map(b => {
        if (b.id !== id) return b;
        const next = {...b, ...patch};
        for (const key of Object.keys(next)) if (next[key] == null) delete next[key];
        return next;
    });
    const next = {...definition, blocks};
    // A port that is gone takes its connections with it.
    const ports = portsOf(id, next);
    const named = blocks.find(b => b.id === id)?.ports;
    return named ? {...next, connections: next.connections.filter(c => c.from !== id || ports.includes(c.port))} : next;
}

// What the workflow says besides its blocks. A value that is empty is left out of the file.
export function updateWorkflow(definition, patch) {
    const next = {...definition, ...patch};
    for (const key of Object.keys(patch)) if (next[key] == null || next[key] === "" || next[key] === false) delete next[key];
    return next;
}

// The editor's view of a workflow: a block that uses a preset shows its ports when it names none, and carries the preset
// itself (null when there is none) for the inspector. The file keeps only "use" and what the block sets itself.
export function withPresets(definition, presets) {
    if (!definition.blocks.some(b => b.use)) return definition;
    const find = use => use.startsWith("shared/") ? presets.find(p => p.origin === "shared" && "shared/" + p.name === use) : presets.find(p => p.name === use);
    return {...definition, blocks: definition.blocks.map(block => {
        if (!block.use) return block;
        const preset = find(block.use) ?? null;
        return {...block, type: block.type ?? "agent", ports: block.ports ?? preset?.ports ?? undefined, preset};
    })};
}

// The task an agent of a preset gets, as the service puts it together.
export function presetPrompt(preset, added) {
    let text = preset.prompt;
    if (preset.outputs?.length) text += "\n\nBesides the summary, your result block has the fields: " + preset.outputs.join(", ") + ".";
    if (added?.trim()) text += "\n\nAdditionally for this workflow:\n" + added.trim();
    return text;
}

// A block that uses a preset made an agent block of its own: the task and settings of the preset are copied in, and
// what the block set itself stays.
export function detach(definition, id, preset) {
    const block = definition.blocks.find(b => b.id === id);
    const chooses = block.modelProfile || block.model || block.tier;
    return updateBlock(definition, id, {use: null, prompt: presetPrompt(preset, block.prompt), ports: block.ports ?? preset.ports ?? null,
        profile: block.profile ?? preset.profile ?? null, modelProfile: chooses ? block.modelProfile : preset.modelProfile ?? null,
        model: chooses ? block.model : preset.model ?? null, tier: chooses ? block.tier : preset.tier ?? null,
        reasoning: block.reasoning ?? preset.reasoning ?? null, report: block.report ?? preset.report ?? null});
}

export const validId = id => /^[A-Za-z][A-Za-z0-9_-]*$/.test(id) && id !== START && id !== END;

export function renameBlock(definition, id, name) {
    if (id === name || !validId(name) || definition.blocks.some(b => b.id === name)) return definition;
    const layout = {...definition.layout};
    if (layout[id]) { layout[name] = layout[id]; delete layout[id]; }
    return {...definition,
        blocks: definition.blocks.map(b => b.id === id ? {...b, id: name} : b),
        connections: definition.connections.map(c => ({from: c.from === id ? name : c.from, port: c.port, to: c.to === id ? name : c.to})),
        layout};
}

// The latest round of every block of a run.
export function latestBlocks(run) {
    const latest = {};
    for (const block of run?.blocks ?? []) if (!latest[block.block] || latest[block.block].round <= block.round) latest[block.block] = block;
    return latest;
}