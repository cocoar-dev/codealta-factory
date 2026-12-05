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
// leaves below and enters from above; any other leaves on the side where its target lies, so that a row can run
// right to left. A port has one side: that of its first connection.
export function sidesOf(definition, layout) {
    const depth = depthsOf(definition);
    const connections = {}, outputs = {}, inputs = {};
    for (const c of definition.connections) {
        const back = c.to !== END && depth[c.to] <= depth[c.from];
        const [a, b] = [layout[c.from], layout[c.to]];
        // A connection to a block that is not there is an error the editor shows; it is not drawn.
        if (!a || !b) continue;
        const toward = Math.abs(b[0] - a[0]) < 70 && Math.abs(b[1] - a[1]) > 60 ? (b[1] > a[1] ? "bottom" : "top") : b[0] < a[0] ? "left" : "right";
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
    return Object.fromEntries(Object.keys(arranged).map(id => [id, definition.layout?.[id] ?? arranged[id]]));
}

export function addBlock(definition, type) {
    let number = 1;
    while (definition.blocks.some(b => b.id === type + "-" + number)) number++;
    const id = type + "-" + number;
    const block = type === "script" ? {id, type, file: id + ".ts", ports: ["next"]}
        : type === "wait" ? {id, type, ports: ["approve", "revise"]}
        : type === "agent" ? {id, type, prompt: "", ports: ["next"]}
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
