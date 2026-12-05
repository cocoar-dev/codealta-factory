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
    if (block.type === "group" || block.type === "flow") return block.ports ?? [];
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
    // A closed group has a place of its own beside those of its blocks.
    for (const g of definition.groups ?? []) if (definition.layout?.[g.id]) placed[g.id] = definition.layout[g.id];
    return placed;
}

export function addBlock(definition, type) {
    let number = 1;
    while (definition.blocks.some(b => b.id === type + "-" + number)) number++;
    const id = type + "-" + number;
    const block = type === "script" ? {id, type, file: id + ".ts", ports: ["next"]}
        : type === "wait" ? {id, type, ports: ["approve", "revise"]}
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
    return withGroups({...definition, blocks: definition.blocks.filter(b => b.id !== id),
        connections: definition.connections.filter(c => c.from !== id && c.to !== id), layout},
        (definition.groups ?? []).map(g => ({...g, blocks: g.blocks.filter(b => b !== id)})));
}

// Groups without blocks are dropped, and a workflow without groups has no list of them.
function withGroups(definition, groups) {
    const kept = groups.filter(g => g.blocks.length > 0);
    const next = {...definition, groups: kept};
    if (kept.length === 0) delete next.groups;
    for (const gone of (definition.groups ?? []).filter(g => !kept.some(k => k.id === g.id))) if (next.layout?.[gone.id]) {
        next.layout = {...next.layout};
        delete next.layout[gone.id];
    }
    return next;
}

export const groupOf = (definition, id) => (definition.groups ?? []).find(g => g.blocks.includes(id));

// Puts blocks into a new group; a block leaves the group it was in. The start and the end stay outside.
export function group(definition, ids, label) {
    const blocks = ids.filter(id => definition.blocks.some(b => b.id === id));
    if (blocks.length === 0) return {definition, id: null};
    let number = 1;
    const taken = id => definition.blocks.some(b => b.id === id) || (definition.groups ?? []).some(g => g.id === id);
    while (taken("group-" + number)) number++;
    const id = "group-" + number;
    const others = (definition.groups ?? []).map(g => ({...g, blocks: g.blocks.filter(b => !blocks.includes(b))}));
    return {definition: withGroups(definition, [...others, {id, label: label || undefined, blocks}]), id};
}

export const ungroup = (definition, id) => withGroups(definition, (definition.groups ?? []).filter(g => g.id !== id));

export function updateGroup(definition, id, patch) {
    return withGroups(definition, (definition.groups ?? []).map(g => {
        if (g.id !== id) return g;
        const next = {...g, ...patch};
        for (const key of Object.keys(next)) if (next[key] == null || next[key] === "" || next[key] === false) delete next[key];
        return next;
    }));
}

// What the board shows: a group is one block of type "group" whose ports are the ports its blocks lead out by.
// Connections inside a group are left out, and those that leave or enter it become connections of the group, one
// for each port and target. Its inside is shown over the board (insideOf), so the board never moves.
// merged: for every connection shown, the keys of the connections of the workflow it stands for.
export function viewOf(definition) {
    const closed = definition.groups ?? [];
    const into = id => closed.find(g => g.blocks.includes(id))?.id ?? id;
    const connections = [], merged = {};
    for (const c of definition.connections) {
        const shown = {from: into(c.from), port: c.port, to: into(c.to)};
        if (shown.from === shown.to && shown.from !== c.from) continue;
        const key = edgeKey(shown);
        if (!merged[key]) { merged[key] = []; connections.push(shown); }
        merged[key].push(edgeKey(c));
    }
    const hidden = new Set(closed.flatMap(g => g.blocks));
    const layout = definition.layout ? {...definition.layout} : undefined;
    const blocks = [...definition.blocks.filter(b => !hidden.has(b.id)), ...closed.map(g => {
        if (layout && !layout[g.id]) {
            const first = g.blocks.find(b => definition.layout[b]);
            if (first) layout[g.id] = definition.layout[first];
        }
        return {id: g.id, type: "group", label: g.label, members: g.blocks, flow: g.flow,
            ports: [...new Set(connections.filter(c => c.from === g.id).map(c => c.port))]};
    })];
    return {definition: {...definition, blocks, connections, layout}, merged};
}

export const OUTSIDE = "outside";

// The inside of a group, shown over the board: its blocks where the layout puts them, and a block of type "outside"
// for every block a connection comes from (from:<id>, on the left) or leads to (to:<id>, on the right).
// merged: for every connection shown, the key of the connection of the workflow it is.
export function insideOf(definition, id, arranged = false) {
    const found = (definition.groups ?? []).find(g => g.id === id);
    if (!found) return null;
    const members = new Set(found.blocks);
    const connections = [], merged = {};
    const add = (shown, c) => { const key = edgeKey(shown); if (!merged[key]) { merged[key] = []; connections.push(shown); } merged[key].push(edgeKey(c)); };
    for (const c of definition.connections) {
        if (members.has(c.from) && members.has(c.to)) add(c, c);
        else if (members.has(c.to)) add({from: "from:" + c.from, port: c.port, to: c.to}, c);
        else if (members.has(c.from)) add({from: c.from, port: c.port, to: "to:" + c.to}, c);
    }
    const sources = [...new Set(connections.filter(c => c.from.startsWith("from:")).map(c => c.from))];
    const targets = [...new Set(connections.filter(c => c.to.startsWith("to:")).map(c => c.to))];
    const blocks = [...sources.map(s => ({id: s, type: OUTSIDE, label: s.slice(5)})), ...definition.blocks.filter(b => members.has(b.id)),
        ...targets.map(t => ({id: t, type: OUTSIDE, label: t.slice(3)}))];
    // The blocks keep their places; without places they are arranged from where the connections come in.
    const saved = !arranged && found.blocks.every(b => definition.layout?.[b]);
    const places = saved ? Object.fromEntries(found.blocks.map(b => [b, definition.layout[b]]))
        : arrange({blocks: definition.blocks.filter(b => members.has(b.id)),
            connections: [...connections.filter(c => members.has(c.from) && members.has(c.to)),
                ...connections.filter(c => c.from.startsWith("from:")).map(c => ({from: START, port: "next", to: c.to}))]});
    const xs = found.blocks.map(b => places[b][0]), ys = found.blocks.map(b => places[b][1]);
    const left = Math.min(...xs) - ACROSS, right = Math.max(...xs) + ACROSS, top = Math.min(...ys);
    const layout = Object.fromEntries(found.blocks.map(b => [b, places[b]]));
    sources.forEach((s, index) => { layout[s] = [left, top + index * DOWN]; });
    targets.forEach((t, index) => { layout[t] = [right, top + index * DOWN]; });
    return {definition: {version: 2, blocks, connections, layout}, merged, label: found.label || found.id};
}

// Arranges the blocks of a group anew, inside it; the board outside keeps its places.
export function arrangeGroup(definition, id) {
    const inside = insideOf(definition, id, true);
    if (!inside) return definition;
    const members = (definition.groups ?? []).find(g => g.id === id).blocks;
    return {...definition, layout: {...layoutOf(definition), ...Object.fromEntries(members.map(b => [b, inside.definition.layout[b]]))}};
}

// A new block in a group goes into the group, right of its blocks.
export function addToGroup(definition, type, id) {
    const found = (definition.groups ?? []).find(g => g.id === id);
    const added = addBlock(definition, type);
    if (!found) return added;
    const places = layoutOf(added.definition);
    const at = [Math.max(...found.blocks.map(b => places[b][0])) + ACROSS, Math.min(...found.blocks.map(b => places[b][1]))];
    const next = updateGroup(added.definition, id, {blocks: [...found.blocks, added.id]});
    return {definition: {...next, layout: {...places, [added.id]: at}}, id: added.id};
}

const urgency = ["asking", "running", "waiting", "failed", "blocked", "cancelled", "done"];

// Where a closed group stands in a run: the most urgent state among its blocks, with the block it comes from.
export function groupState(group, latest) {
    const reached = group.blocks.map(id => latest[id]).filter(Boolean);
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

export const validId = id => /^[A-Za-z][A-Za-z0-9_-]*$/.test(id) && id !== START && id !== END;

export function renameBlock(definition, id, name) {
    if (id === name || !validId(name) || definition.blocks.some(b => b.id === name) || (definition.groups ?? []).some(g => g.id === name)) return definition;
    const layout = {...definition.layout};
    if (layout[id]) { layout[name] = layout[id]; delete layout[id]; }
    return {...definition,
        blocks: definition.blocks.map(b => b.id === id ? {...b, id: name} : b),
        connections: definition.connections.map(c => ({from: c.from === id ? name : c.from, port: c.port, to: c.to === id ? name : c.to})),
        ...(definition.groups ? {groups: definition.groups.map(g => ({...g, blocks: g.blocks.map(b => b === id ? name : b)}))} : {}),
        layout};
}

// The latest round of every block of a run.
export function latestBlocks(run) {
    const latest = {};
    for (const block of run?.blocks ?? []) if (!latest[block.block] || latest[block.block].round <= block.round) latest[block.block] = block;
    return latest;
}
