// What the editor does to a workflow definition. Every function returns a new definition and leaves the old one alone.

import {sideAxis, simplify, translate, validPoint, withoutPath} from "./line-edit.js";

export const START = "start", END = "end";

export const FORMAT_VERSION = 4;
export const emptyWorkflow = () => ({version: FORMAT_VERSION, blocks: [], connections: []});

// From format 3 a run counts how often each connection sends work back (maxReturns); format 2 counts how often a
// block ran (maxRounds). A file keeps its format until it is migrated.
export const limitsReturns = definition => (definition?.version ?? 0) >= 3;
export const DEFAULT_MAX_RETURNS = 2;
// How often a connection may send work back in a run: its own number, else that of the workflow. 0 is no limit.
export const returnLimit = (definition, connection) => connection?.maxReturns ?? definition?.maxReturns ?? DEFAULT_MAX_RETURNS;
// Gives a connection its own limit, or (null) that of the workflow again.
export const limitReturns = (definition, key, most) => ({...definition, connections: definition.connections.map(c => {
    if (edgeKey(c) !== key) return c;
    const {maxReturns: _, ...rest} = c;
    return most == null ? rest : {...rest, maxReturns: most};
})});

export const edgeKey = c => c.from + "|" + c.port + "|" + c.to;

// The port a failure of a block follows when it has a connection, instead of stopping the run. It is no port of the
// block: it never leads nowhere, and the board shows it only while a connection leaves by it.
export const ERROR = "error";
// Whether a block can fail and so have an error port: every block but those that only wait or end.
export const canFail = block => block != null && !["wait", "end", "exit"].includes(block.type);

export function portsOf(id, definition) {
    if (id === START) return ["next"];
    if (id === END) return [];
    const block = definition.blocks.find(b => b.id === id);
    if (!block) return [];
    if (fixedPorts(block.type)) return ["pass", "fail"];
    if (block.type === "merge") return MERGE_PORTS;
    if (block.type === "labels" || block.type === "comment") return ["next"];
    if (block.type === "end") return [];
    if (block.ports) return block.ports;
    if (block.type === "wait") return [];
    if (block.type === "agent") return ["next"];
    if (block.type === "flow") return block.ports ?? [];
    if (block.type === "exit") return [];
    // A script of the first stage names no ports: it has the ones its connections use, but its error port.
    return [...new Set(definition.connections.filter(c => c.from === id && c.port !== ERROR).map(c => c.port))];
}

// A skip never picks a default, not even when there is only one port.
export const skipPortOf = block => block.ports?.includes(block.skipPort) ? block.skipPort : null;

// The ports of a block on the board: its ports, and its error port while a connection leaves by it.
export function handlesOf(id, definition) {
    const ports = portsOf(id, definition);
    const block = definition.blocks.find(b => b.id === id);
    return canFail(block) && !ports.includes(ERROR) && definition.connections.some(c => c.from === id && c.port === ERROR) ? [...ports, ERROR] : ports;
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

// Whether a connection leads back (a loop): walking the workflow from the start, it goes to a block on the way that
// led to it. Connections that meet at a block, as at an exit, are not loops.
export function loopsOf(definition) {
    const next = {};
    for (const c of definition.connections) (next[c.from] ??= []).push(c);
    const back = new Set(), done = new Set(), onWay = new Set();
    const walk = id => {
        onWay.add(id);
        for (const c of next[id] ?? []) {
            if (onWay.has(c.to)) back.add(edgeKey(c));
            else if (!done.has(c.to)) walk(c.to);
        }
        onWay.delete(id);
        done.add(id);
    };
    for (const id of [START, ...definition.blocks.map(b => b.id)]) if (!done.has(id)) walk(id);
    return c => back.has(edgeKey(c));
}

export const ACROSS = 300, DOWN = 150, PER_ROW = 4;

// Balance compact rows so a final block never needs a row to itself. Each turn starts
// directly below the previous column. Parallel branches share a column (a row vertically).
export function arrange(definition, mode = "compact", size) {
    const depth = depthsOf(definition);
    const stacks = Array.from({length: depth[END] + 1}, () => []);
    for (const id of [START, ...definition.blocks.map(b => b.id), END]) stacks[depth[id]].push(id);
    const layout = {};
    const rows = mode === "compact" ? Math.ceil(stacks.length / PER_ROW) : 1;
    let top = 0, column = 0, next = 0;
    for (let row = 0; row < rows; row++) {
        const count = Math.ceil((stacks.length - next) / (rows - row));
        let tallest = 1;
        for (let i = 0; i < count; i++) {
            if (i) column += row % 2 ? -1 : 1;
            const stack = stacks[next++];
            stack.forEach((id, index) => {
                layout[id] = mode === "vertical" ? [index * ACROSS, column * DOWN] : [column * ACROSS, top + index * DOWN];
            });
            tallest = Math.max(tallest, stack.length);
        }
        top += tallest * DOWN + 90;
    }
    // Expand only the tracks whose largest card needs extra space. The folded
    // columns keep their common x even when their rows have different heights.
    const dimensions = dimensionsOf(definition, size);
    for (const axis of [0, 1]) {
        const extra = new Map();
        for (const [id, point] of Object.entries(layout)) {
            const rect = dimensions(id);
            const growth = axis ? rect.h - BLOCK.h : rect.w - BLOCK.w;
            extra.set(point[axis], Math.max(extra.get(point[axis]) ?? 0, growth));
        }
        let shift = 0;
        for (const pos of [...extra.keys()].sort((a, b) => a - b)) {
            const growth = extra.get(pos);
            extra.set(pos, shift);
            shift += growth;
        }
        for (const p of Object.values(layout)) p[axis] += extra.get(p[axis]);
    }
    return layout;
}

// The size of a block on the board when it has not been measured yet.
export const BLOCK = {w: 230, h: 108};
export const MIN_CARD = {width: 144, height: 60};
export function cardSize(appearance) {
    const {width, height} = appearance ?? {};
    if (width > 0 && height > 0) return {width: Math.max(MIN_CARD.width, Math.round(width)), height: Math.max(MIN_CARD.height, Math.round(height))};
}

// Explicit dimensions win even before the first measurement or just after a resize.
function dimensionsOf(definition, measured) {
    const fixed = new Map();
    for (const block of definition.blocks) {
        const dim = cardSize(block.appearance);
        if (dim) fixed.set(block.id, {w: dim.width, h: dim.height});
    }
    return id => fixed.get(id) ?? measured?.(id) ?? BLOCK;
}

export function presentation(block, patch) {
    const appearance = {...block.appearance, ...patch};
    for (const key of Object.keys(appearance)) if (appearance[key] == null) delete appearance[key];
    return {appearance: Object.keys(appearance).length ? appearance : null};
}
const GAP = 26, STEP = 12, NEAR = 4;

// Where a handle on a side of a block sits: the middle of that side.
export function anchorOf(rect, side) {
    return side === "left" ? [rect.x, rect.y + rect.h / 2] : side === "right" ? [rect.x + rect.w, rect.y + rect.h / 2]
        : side === "top" ? [rect.x + rect.w / 2, rect.y] : [rect.x + rect.w / 2, rect.y + rect.h];
}

// The points a connection runs through, from the handle it leaves to the handle it enters. A connection without a
// lane takes the default step path: across or down to the middle, then over and on.
export function pointsOf(route, from, to) {
    const [s, t] = [route.start ?? anchorOf(from, route.out), route.end ?? anchorOf(to, route.in)];
    if (route.via) return [s, ...route.via, t];
    const lane = route.lane;
    if (lane?.kind === "side") return [s, [lane.x, s[1]], [lane.x, t[1]], t];
    if (lane?.kind === "outer") return [s, [lane.x, s[1]], [lane.x, lane.y], [t[0], lane.y], t];
    if (lane) return [s, [s[0], lane.y], [t[0], lane.y], t];
    if (route.out === "left" || route.out === "right") {
        const middle = route.mid ?? (s[0] + t[0]) / 2;
        return s[1] === t[1] ? [s, t] : [s, [middle, s[1]], [middle, t[1]], t];
    }
    const middle = route.mid ?? (s[1] + t[1]) / 2;
    return s[0] === t[0] ? [s, t] : [s, [s[0], middle], [t[0], middle], t];
}

// The SVG path through these points, with rounded corners.
export function pathOf(points, radius = 10) {
    const toward = (from, to, length) => {
        const distance = Math.hypot(to[0] - from[0], to[1] - from[1]) || 1;
        return [from[0] + (to[0] - from[0]) * length / distance, from[1] + (to[1] - from[1]) * length / distance];
    };
    const length = (a, b) => Math.hypot(b[0] - a[0], b[1] - a[1]);
    let path = "M" + points[0].join(" ");
    for (let i = 1; i < points.length - 1; i++) {
        const [before, corner, after] = [points[i - 1], points[i], points[i + 1]];
        const r = Math.min(radius, length(before, corner) / 2, length(corner, after) / 2);
        path += " L" + toward(corner, before, r).join(" ") + " Q" + corner.join(" ") + " " + toward(corner, after, r).join(" ");
    }
    return path + " L" + points[points.length - 1].join(" ");
}

// The frame round the card of a block, on its border, its corners round as those of the card (13px): its path, from the
// middle of its left side up and round, its length, and how far along it a point on a side of the card lies (at), from 0
// up to its length.
export function frameOf({x, y, w, h}) {
    const x0 = x, y0 = y, x1 = x + w, y1 = y + h, r = 13, middle = y + h / 2;
    const d = `M${x0} ${middle} L${x0} ${y0 + r} A${r} ${r} 0 0 1 ${x0 + r} ${y0} L${x1 - r} ${y0} A${r} ${r} 0 0 1 ${x1} ${y0 + r}`
        + ` L${x1} ${y1 - r} A${r} ${r} 0 0 1 ${x1 - r} ${y1} L${x0 + r} ${y1} A${r} ${r} 0 0 1 ${x0} ${y1 - r} Z`;
    const width = x1 - x0, height = y1 - y0;
    const length = 2 * (width - 2 * r) + 2 * (height - 2 * r) + 2 * Math.PI * r;
    // How far along the frame the left end of its top side would lie, were the top straight to its corner.
    const top = height / 2 - r + Math.PI * r / 2 - r - x0;
    const at = ([px, py]) => {
        const side = [[Math.abs(px - x), "left"], [Math.abs(px - x - w), "right"], [Math.abs(py - y), "top"], [Math.abs(py - y - h), "bottom"]].sort((a, b) => a[0] - b[0])[0][1];
        const along = side === "left" ? middle - py : side === "top" ? top + px : side === "right" ? length / 2 + py - middle : length / 2 + top + x0 + x1 - px;
        return (along % length + length) % length;
    };
    return {d, length, at};
}

// The first stretch of a line of this length, as points, or with fromEnd its last: where a mass lies on it.
export function stretch(points, length, fromEnd = false) {
    const way = fromEnd ? [...points].reverse() : points, kept = [way[0]];
    let left = length;
    for (let i = 1; i < way.length && left > 0; i++) {
        const [a, b] = [way[i - 1], way[i]], piece = Math.hypot(b[0] - a[0], b[1] - a[1]);
        kept.push(piece <= left ? b : [a[0] + (b[0] - a[0]) * left / piece, a[1] + (b[1] - a[1]) * left / piece]);
        left -= piece;
    }
    return fromEnd ? kept.reverse() : kept;
}

// The length of a line through these points.
export const lengthOf = points => points.slice(1).reduce((sum, p, i) => sum + Math.hypot(p[0] - points[i][0], p[1] - points[i][1]), 0);

// How long a mass takes to flow along a line of this length, in milliseconds: from half a second to 1.2 seconds.
export const flowTime = length => Math.round(Math.min(1200, Math.max(500, 350 + 1.7 * length)));

// How far a flow that began at start and takes time is at now, all in milliseconds: the time passed, from 0 to all of
// it, and the time left.
export function flowSince(start, time, now) {
    const passed = Math.min(time, Math.max(0, now - start));
    return {passed, left: time - passed};
}

// Where a flow stands at the share u of its time (0 to 1): the share of the frame left that is still there (leaving, 1 to
// 0 in the first 0.4), how far along its line the head of the mass is (0.75 to get there) and its tail (starting at
// 0.25), and the share of the frame reached that has grown (0 to 1 from begin on, 0.6 where a mass crosses a line first).
// The mass lies on the line from tail to head, from [tail, head] of from to those of to, each a distance along the line.
// Each part eases in and out.
export function flowAt(u, {from = [0, 0], to = [0, 0], begin = 0.6} = {}) {
    const clamp = v => Math.min(1, Math.max(0, v)), ease = v => v < 0.5 ? 4 * v * v * v : 1 - Math.pow(-2 * v + 2, 3) / 2;
    const lerp = (a, b, v) => a + (b - a) * v;
    return {leaving: 1 - ease(clamp(u / 0.4)), head: lerp(from[1], to[1], ease(clamp(u / 0.75))), tail: lerp(from[0], to[0], ease(clamp((u - 0.25) / 0.75))),
        grown: begin >= 1 ? 1 : ease(clamp((u - begin) / (1 - begin)))};
}

// The dash of a frame of this length that holds as much of it on either side of the point at a distance along it
// (half), as stroke-dasharray and stroke-dashoffset: all of it from half the length on.
export function dashAround(length, at, half) {
    const h = Math.max(0, Math.min(half, length / 2));
    return {dasharray: `${2 * h} ${length - 2 * h}`, dashoffset: -(at - h)};
}

// The box that holds the cards of a board and the points of all its lines, with a margin round it: where its masses can
// lie, also on a line drawn far outside the cards. routes: as routesOf gives them.
export function extentOf(routes, margin = 80) {
    const xs = [], ys = [];
    for (const r of Object.values(routes.rects)) xs.push(r.x, r.x + r.w), ys.push(r.y, r.y + r.h);
    for (const c of Object.values(routes.connections)) for (const [x, y] of c.points ?? []) xs.push(x), ys.push(y);
    if (xs.length === 0) return null;
    const left = Math.min(...xs) - margin, top = Math.min(...ys) - margin;
    return {left, top, width: Math.max(...xs) + margin - left, height: Math.max(...ys) + margin - top};
}

// Where these blocks and lines of a board lie, as text that changes when one of them moves, gets another size or takes
// another way: what a flow drawn along them depends on.
export const placesOf = (routes, nodes, edges) => JSON.stringify([nodes.map(node => routes.rects[node] ?? null).map(r => r && [r.x, r.y, r.w, r.h]),
    edges.map(edge => routes.connections[edge]?.points ?? null)]);

// Where the name of a port sits on its line: a little way from the handle it leaves, or past the first corner when
// the line turns at once.
export function tagOf(points) {
    const lengths = points.slice(1).map((p, i) => Math.hypot(p[0] - points[i][0], p[1] - points[i][1]));
    const total = lengths.reduce((a, b) => a + b, 0);
    let distance = Math.min(lengths[0] >= 50 ? 22 : lengths[0] + 40, total / 2);
    for (let i = 0; i < lengths.length; i++) {
        if (distance <= lengths[i]) {
            const share = distance / (lengths[i] || 1);
            return [points[i][0] + (points[i + 1][0] - points[i][0]) * share, points[i][1] + (points[i + 1][1] - points[i][1]) * share];
        }
        distance -= lengths[i];
    }
    return points[points.length - 1];
}

// Whether a line through these points runs through a block other than the ones it joins (the ends excepted).
export function crosses(points, rects) {
    for (let i = 0; i < points.length - 1; i++) {
        const [[x1, y1], [x2, y2]] = [points[i], points[i + 1]];
        const [left, right, top, bottom] = [Math.min(x1, x2), Math.max(x1, x2), Math.min(y1, y2), Math.max(y1, y2)];
        for (const r of rects) {
            if (right > r.x + NEAR && left < r.x + r.w - NEAR && bottom > r.y + NEAR && top < r.y + r.h - NEAR) return true;
        }
    }
    return false;
}

const sidesOfBlock = ["top", "right", "bottom", "left"];

// An output is shared by all branches of its port; an input belongs to one connection.
export function setSide(definition, edge, field, side) {
    return {...definition, connections: definition.connections.map(c => {
        if (c.from !== edge.from || c.port !== edge.port || (field === "toSide" && c.to !== edge.to)) return c;
        const changed = {...c};
        delete changed[field === "fromSide" ? "fromOffset" : "toOffset"];
        if (side) changed[field] = side;
        else delete changed[field];
        return changed;
    })};
}

// A pinned handle can face away from its destination. Leave both cards normally,
// then search the horizontal and vertical corridors along the edges of the cards.
// Only used when the ordinary step or lane would cut through a card.
function detour(start, end, route, rects) {
    const outside = ([x, y], side) => {
        if (!side) return [x, y];
        const [dx, dy] = {top: [0, -1], right: [1, 0], bottom: [0, 1], left: [-1, 0]}[side];
        for (const gap of [18, 8, 2]) {
            const point = [x + dx * gap, y + dy * gap];
            if (!crosses([[x, y], point], rects)) return point;
        }
        return [x, y];
    };
    const a = outside(start, route.out), b = outside(end, route.in);
    const xs = new Set([b[0], a[0]]), ys = new Set([b[1], a[1]]);
    for (const r of rects) {
        xs.add(r.x - STEP).add(r.x + r.w + STEP);
        ys.add(r.y - STEP).add(r.y + r.h + STEP);
    }
    // Breadth first by number of bends. Prefer the shortest path in the first
    // layer that reaches b. Never expand a point reached in an earlier layer.
    const key = p => p.join(",");
    const seen = new Set();
    let layer = new Map([[key(a), {point: a, path: [a], length: 0}]]);
    while (layer.size && seen.size < 4096) {
        const found = layer.get(key(b));
        if (found) return found.path;
        let best;
        for (const {point, path, length} of layer.values()) {
            if (point[0] !== b[0] && point[1] !== b[1]) continue;
            const cost = length + Math.abs(point[0] - b[0]) + Math.abs(point[1] - b[1]);
            if ((!best || cost < best.cost) && !crosses([point, b], rects)) best = {cost, path};
        }
        if (best) return [...best.path, b];
        const next = new Map();
        for (const id of layer.keys()) seen.add(id);
        for (const {point, path, length} of layer.values()) {
            const [x, y] = point;
            const visit = p => {
                const id = key(p);
                const cost = length + Math.abs(x - p[0]) + Math.abs(y - p[1]);
                if (seen.has(id) || next.get(id)?.length <= cost || crosses([point, p], rects)) return;
                next.set(id, {point: p, path: [...path, p], length: cost});
            };
            for (const u of xs) visit([u, y]);
            for (const v of ys) visit([x, v]);
        }
        layer = next;
    }
}

// Preserve the unaffected parts of a hand-drawn line. Align its outside legs
// to the actual ports after measurement. Only reroute obstructed spans.
function repair(c, route, start, end, rects) {
    if (!Array.isArray(c.waypoints) || !c.waypoints.length || !c.waypoints.every(validPoint)) return;
    const inner = c.waypoints.map(p => [...p]);
    const out = sideAxis(route.out), into = sideAxis(route.in);
    if (inner.length > 1 || out !== into) {
        inner[0][1 - out] = start[1 - out];
        inner.at(-1)[1 - into] = end[1 - into];
    }
    const points = [start, ...inner.filter(p => !crosses([p, p], rects)), end];
    const path = [start];
    for (let i = 1; i < points.length; i++) {
        const a = points[i - 1], b = points[i];
        const first = i === 1, last = i === points.length - 1;
        const aligned = a[0] === b[0] || a[1] === b[1];
        if (!aligned || (first && a[out] === b[out]) || (last && a[into] === b[into]) || crosses([a, b], rects)) {
            const via = detour(a, b, {out: first && route.out, in: last && route.in}, rects);
            if (!via) return;
            path.push(...via);
        }
        path.push(b);
    }
    const clean = simplify(path);
    if (clean.length >= 2 && !crosses(clean, rects)) return clean.slice(1, -1);
}

// Where every connection leaves its block and enters the next one, and the lane it runs in when the direct way would
// pass behind a block. A connection that leads back (a loop) in the same row leaves and enters from
// above and runs in a lane over the row; from another row it runs straight up or down when its blocks stand in one
// column and nothing is in the way. Detours run between rows, beside a column or around the board.
// Lanes that run side by side keep a step apart. A port has one side: that of its first connection.
// size(id): the measured size of a block, {w, h}.
export function routesOf(definition, layout, size) {
    const dimensions = dimensionsOf(definition, size);
    const loops = loopsOf(definition);
    const rectOf = id => layout[id] && {x: layout[id][0], y: layout[id][1], ...dimensions(id)};
    const ids = Object.keys(layout).filter(id => layout[id]);
    const rects = Object.fromEntries(ids.map(id => [id, rectOf(id)]));
    const all = Object.values(rects);
    const bounds = all.length === 0 ? {left: 0, right: 0, top: 0}
        : {left: Math.min(...all.map(r => r.x)), right: Math.max(...all.map(r => r.x + r.w)), top: Math.min(...all.map(r => r.y))};
    const others = (...skip) => ids.filter(id => !skip.includes(id)).map(id => rects[id]);
    // Choose tracks after placing the handles: only then are the actual spans known.
    const laneOf = (kind, base) => base + (kind === "bottom" ? GAP : -GAP);
    const connections = {}, outputs = {}, entering = {};
    const offsets = new Map(), outgoing = new Map(), incomingCount = new Map();
    for (const c of definition.connections) {
        outgoing.set(c.from, (outgoing.get(c.from) ?? 0) + 1);
        incomingCount.set(c.to, (incomingCount.get(c.to) ?? 0) + 1);
        if (Number.isFinite(c.fromOffset) && c.fromSide) offsets.set(c.from + "|" + c.port, c.fromOffset);
        if (sidesOfBlock.includes(c.fromSide)) (outputs[c.from] ??= {})[c.port] ??= c.fromSide;
    }
    let outers = 0;
    // The blocks beside a connection's row band and span: what a lane under or over that row must clear.
    const bandOf = (from, to) => all.filter(r => r.x + r.w > Math.min(from.x, to.x) && r.x < Math.max(from.x + from.w, to.x + to.w)
        && r.y + r.h > Math.min(from.y, to.y) - 30 && r.y < Math.max(from.y + from.h, to.y + to.h) + 30);
    // The side a handle enters from, for a connection leaving on side out.
    const entry = (out, from, to) => out === "left" || out === "right"
        ? (to.x + to.w / 2 >= from.x + from.w / 2 ? "left" : "right")
        : (to.y + to.h / 2 >= from.y + from.h / 2 ? "top" : "bottom");
    for (const c of definition.connections) {
        const [from, to] = [rects[c.from], rects[c.to]];
        // A connection to a block that is not there is an error the editor shows; it is not drawn.
        if (!from || !to) continue;
        const back = loops(c);
        // A step between facing handles needs actual space between the cards.
        // Comparing just their top edges breaks as soon as the cards overlap vertically.
        const dx = Math.max(to.x - from.x - from.w, from.x - to.x - to.w);
        const dy = Math.max(to.y - from.y - from.h, from.y - to.y - to.h);
        const sameRow = dx >= 0 && dy < 0;
        // A port keeps the side of its first connection: its other connections leave there too.
        const fixed = outputs[c.from]?.[c.port];
        const horizontal = to.x + to.w / 2 < from.x + from.w / 2 ? "left" : "right";
        const vertical = to.y < from.y ? "top" : "bottom";
        const clear = route => !crosses(pointsOf(route, from, to), others(c.from, c.to));
        let route;
        if (back && sameRow && (!fixed || fixed === "top")) {
            route = {out: "top", in: "top", lane: {kind: "top", y: laneOf("top", Math.min(...bandOf(from, to).map(r => r.y)))}};
        } else {
            // Use the same geometry during drag, on release and on reload. When
            // both directions are open, prefer the dominant centre-to-centre axis
            // instead of switching to vertical as soon as a gap opens up.
            const across = Math.abs(from.x + from.w / 2 - to.x - to.w / 2);
            const down = Math.abs(from.y + from.h / 2 - to.y - to.h / 2);
            // At forks and joins keep the separate vertical approaches for branches.
            const chain = !back && outgoing.get(c.from) === 1 && incomingCount.get(c.to) === 1;
            const order = chain && across >= down && dx >= 2 * STEP ? [horizontal, vertical] : [vertical, horizontal];
            const sides = fixed ? [fixed] : order.filter(side => side === vertical ? dy >= 0 : dx >= 0);
            // A loop between rows runs straight up or down only when its blocks stand in one column; else around.
            // Start and end are narrower cards, aligned by their left edge.
            const aligned = from.x === to.x || across < 40;
            route = sides.map(out => ({out, in: entry(out, from, to)})).find(r => clear(r) && (!back || aligned));
            // In a vertical chain a detour above the whole graph would re-enter through
            // every preceding block. Keep it alongside the column instead.
            if (!route && aligned && !sameRow && !fixed) {
                const side = back ? "left" : "right";
                const x = back ? bounds.left - GAP : bounds.right + GAP;
                const beside = {out: side, in: side, lane: {kind: "side", x}};
                if (clear(beside)) route = beside;
            }
            if (!route && back) {
                // Through the space between the two rows: out of the side that faces the other row, along that space, and
                // into the side of the block that faces it, when no block stands in the way.
                const up = to.y < from.y;
                const kind = up ? "bottom" : "top", base = up ? to.y + to.h : to.y;
                const between = {out: up ? "top" : "bottom", in: up ? "bottom" : "top"};
                if ((!fixed || fixed === between.out) && clear({...between, lane: {kind, y: up ? base + GAP : base - GAP}}))
                    route = {...between, lane: {kind, y: laneOf(kind, base)}};
            }
            if (!route && back) {
                // Around all blocks: out on the outer side, up beside them, over them, and down into its block.
                const right = fixed ? fixed !== "left" : from.x + from.w / 2 >= (bounds.left + bounds.right) / 2;
                const x = right ? bounds.right + GAP + outers * STEP : bounds.left - GAP - outers * STEP;
                outers++;
                route = {out: fixed ?? (right ? "right" : "left"), in: "top", lane: {kind: "outer", x, y: laneOf("top", bounds.top)}};
            } else if (!route) {
                // Under the row of both blocks, in a lane just below the blocks beside the way.
                const y = laneOf("bottom", Math.max(...bandOf(from, to).map(r => r.y + r.h)));
                route = {out: fixed ?? "bottom", in: to.y > y ? "top" : "bottom", lane: {kind: "bottom", y}};
            }
        }
        if (sidesOfBlock.includes(c.toSide) && (c.toSide !== route.in || c.waypoints?.length || c.toOffset != null))
            route = {out: fixed ?? route.out, in: c.toSide};
        (outputs[c.from] ??= {})[c.port] ??= route.out;
        (entering[c.to] ??= []).push({c, route});
        connections[edgeKey(c)] = {back, ...route, target: "in-" + edgeKey(c)};
    }
    // The handles of every block: a port each, and an input for every line that comes in, spread along their side.
    // A port that leads nowhere sits beside the first port of its block that leads somewhere. Lines that come into one
    // side keep out of each other's way: the one from further off enters further in. A single line into a side that comes
    // straight from a port facing it enters in line with that port. offset: from the left or top of the side.
    const along = (side, rect) => side === "top" || side === "bottom" ? rect.w : rect.h;
    const flat = side => side === "top" || side === "bottom";
    const placed = {};
    for (const id of ids) {
        const rect = rects[id];
        const outs = handlesOf(id, definition).map(port => ({id: port, side: outputs[id]?.[port] ?? Object.values(outputs[id] ?? {})[0] ?? "right"}));
        const ins = (entering[id] ?? []).map(({c, route}) => {
            const points = pointsOf(route, rects[c.from], rect);
            const from = points[Math.max(0, points.length - 3)];
            const middle = flat(route.in) ? rect.x + rect.w / 2 : rect.y + rect.h / 2;
            const distance = (flat(route.in) ? from[0] : from[1]) - middle;
            return {id: "in-" + edgeKey(c), side: route.in, target: true, c, route, order: distance < -5 ? -1e6 - distance : distance > 5 ? 1e6 - distance : 0};
        });
        if (ins.length === 0 && id !== START) ins.push({id: "in-left", side: "left", target: true, order: 0});
        placed[id] = sidesOfBlock.flatMap(side => {
            const group = [...outs.filter(h => h.side === side), ...ins.filter(h => h.side === side).sort((a, b) => a.order - b.order)];
            const span = along(side, rect);
            const occupied = [];
            const gap = Math.min(12, span / (group.length + 1));
            const position = value => Math.max(gap, Math.min(span - gap, value));
            // Place pinned handles first. Do not let two explicit offsets hide
            // each other when a card shrinks or a handle snaps to its neighbour.
            const preferredOffset = h => h.target ? h.c?.toOffset : offsets.get(id + "|" + h.id);
            const pinned = h => Number.isFinite(preferredOffset(h));
            const order = [...group].sort((a, b) => Number(pinned(b)) - Number(pinned(a)));
            for (const h of order) {
                const preferred = pinned(h) ? position(Math.round(preferredOffset(h) * span * 100) / 100)
                    : span * (group.indexOf(h) + 1) / (group.length + 1);
                const choices = [preferred, ...occupied.flatMap(p => [p - gap, p + gap])];
                h.offset = choices.filter(p => p >= gap && p <= span - gap && occupied.every(q => Math.abs(p - q) >= gap - .01))
                    .sort((a, b) => Math.abs(a - preferred) - Math.abs(b - preferred))[0] ?? preferred;
                occupied.push(h.offset);
            }
            return group;
        });
    }
    for (const id of ids) for (const h of placed[id]) {
        if (!h.c || h.c.toOffset != null || h.route.lane || placed[id].filter(o => o.side === h.side).length > 1) continue;
        const source = placed[h.c.from]?.find(o => !o.target && o.id === h.c.port);
        if (!source || flat(source.side) !== flat(h.side)) continue;
        const at = (flat(h.side) ? rects[h.c.from].x - rects[id].x : rects[h.c.from].y - rects[id].y) + source.offset;
        if (at > 12 && at < along(h.side, rects[id]) - 12) h.offset = at;
    }
    const handles = id => (placed[id] ?? []).map(({id: handle, side, target, offset}) => ({id: handle, side, target: target === true, offset}));
    // Reserve the middle segments of both direct steps and detours. Counting overlapping
    // spans is not enough: two partially overlapping spans may already use different tracks.
    const tracks = [];
    const at = (id, name, target) => {
        const h = placed[id].find(h => h.id === name && !!h.target === target);
        if (!h) return;
        const rect = rects[id], point = anchorOf(rect, h.side);
        if (flat(h.side)) point[0] = rect.x + h.offset;
        else point[1] = rect.y + h.offset;
        return point;
    };
    const ordered = [...definition.connections].sort((a, b) => Number(!!b.waypoints?.length) - Number(!!a.waypoints?.length));
    for (const c of ordered) {
        const route = connections[edgeKey(c)];
        if (!route) continue;
        // A preset may not have supplied its ports yet. Reserve its path even before
        // the source handle is available, just as pointsOf does for unmeasured nodes.
        const start = at(c.from, c.port, false) ?? anchorOf(rects[c.from], route.out);
        const end = at(c.to, route.target, true);
        const manual = repair(c, route, start, end, all);
        if (manual) {
            Object.assign(route, {start, end, via: manual});
            const path = [start, ...manual, end];
            for (let i = 1; i < path.length; i++) {
                const a = path[i - 1], b = path[i], axis = a[0] === b[0] ? 0 : 1;
                tracks.push({axis, low: Math.min(a[1 - axis], b[1 - axis]), high: Math.max(a[1 - axis], b[1 - axis]), pos: a[axis]});
            }
            continue;
        }
        const points = pointsOf({...route, start, end});
        const mixed = flat(route.out) !== flat(route.in);
        if ((mixed && !route.lane) || crosses(points, all)) {
            const via = detour(start, end, route, all);
            if (via) {
                Object.assign(route, {start, end, via});
                continue;
            }
        }
        const axis = route.lane ? (route.lane.kind === "side" ? 0 : 1) : sideAxis(route.out);
        const coordinate = axis ? "y" : "x";
        const a = route.lane?.kind === "outer" ? route.lane.x : start[1 - axis], b = end[1 - axis];
        if (a === b) continue;
        const low = Math.min(a, b), high = Math.max(a, b);
        const busy = tracks.filter(t => t.axis === axis && t.high > low && t.low < high);
        const middle = route.lane?.[coordinate] ?? (start[axis] + end[axis]) / 2;
        const dir = route.lane?.kind === "bottom" || (axis === 0 && route.out === "right") ? 1 : -1;
        let pos = middle;
        for (let i = 1; busy.some(t => Math.abs(t.pos - pos) < STEP) && i <= 2 * busy.length + 2; i++) {
            const next = middle + STEP * (route.lane ? dir * i : (i % 2 ? 1 : -1) * Math.ceil(i / 2));
            if (!route.lane && (next < Math.min(start[axis], end[axis]) + STEP || next > Math.max(start[axis], end[axis]) - STEP)) break;
            const candidate = route.lane ? {...route, lane: {...route.lane, [coordinate]: next}} : {...route, mid: next};
            if (crosses(pointsOf({...candidate, start, end}), all)) continue;
            pos = next;
        }
        if (route.lane) route.lane[coordinate] = pos;
        else if (pos !== middle) route.mid = pos;
        tracks.push({axis, low, high, pos});
    }
    for (const c of definition.connections) {
        const r = connections[edgeKey(c)];
        if (!r) continue;
        const start = at(c.from, c.port, false) ?? anchorOf(rects[c.from], r.out);
        const end = at(c.to, r.target, true);
        r.points = simplify(pointsOf({...r, start, end}));
    }
    return {connections, handles, rects};
}

export function layoutOf(definition, size) {
    const arranged = arrange(definition, "compact", size);
    const placed = Object.fromEntries(Object.keys(arranged).map(id => [id, definition.layout?.[id] ?? arranged[id]]));
    // In a run, a subflow that was put in stands where its block stood.
    for (const s of definition.subflows ?? []) if (definition.layout?.[s.id]) placed[s.id] = definition.layout[s.id];
    return placed;
}

// A new block of a type, or an agent block that uses a preset (named after it: triage, triage-2, …).
// place: where the block goes, [x, y]; without one it goes right of all blocks. fields: what a template fills in.
export function addBlock(definition, type, preset = null, place = null, fields = null) {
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
        : type === "end" ? {id, type, outcome: "stopped"}
        : type === "labels" ? {id, type, add: [], remove: [], ...fields}
        : type === "comment" ? {id, type, body: "", ...fields}
        : type === "git" || type === "github" ? {id, type, args: "", ...fields}
        : type === "merge" ? {id, type, pullRequest: "{publish.pullRequest}", head: "{publish.head}", ...fields}
        : type === "checks" ? {id, type, checks: [{name: "check", command: ""}], ...fields}
        : {id, type, command: ""};
    const layout = layoutOf(definition);
    const at = place ?? afterLast(definition, layout);
    if (!place && layout[END][0] <= at[0]) layout[END] = [at[0] + ACROSS, layout[END][1]];
    return {definition: {...definition, blocks: [...definition.blocks, block], layout: {...layout, [id]: at}}, id};
}

const stepRight = rect => ACROSS + Math.max(0, rect.w - BLOCK.w);
function afterLast(definition, layout) {
    const size = dimensionsOf(definition);
    const others = Object.entries(layout).filter(([key]) => key !== END);
    return [Math.max(...others.map(([id, [x]]) => x + stepRight(size(id)))), Math.min(...others.map(([, at]) => at[1]))];
}

// Where a block added after another one goes: right of it, or the first free place below that.
export function placeAfter(definition, id) {
    const layout = layoutOf(definition);
    if (!layout[id] || id === END) return null;
    const size = dimensionsOf(definition);
    const at = [layout[id][0] + stepRight(size(id)), layout[id][1]];
    const taken = ([x, y]) => Object.entries(layout).some(([key, [a, b]]) =>
        a < x + BLOCK.w + 10 && a + size(key).w + 10 > x && b < y + BLOCK.h + 2 && b + size(key).h + 2 > y);
    while (taken(at)) at[1] += DOWN;
    return at;
}

// The ports of a block that lead nowhere. A command, git or gh only needs pass: a fail that leads nowhere stops the run.
export const fixedPorts = type => type === "command" || type === "git" || type === "github" || type === "checks";
// A merge block: merged must lead somewhere; checks that fail and a refused merge stop the run with the reason.
export const MERGE_PORTS = ["merged", "checks-failed", "refused"];
const requiredPorts = (definition, id) => {
    const type = definition.blocks.find(b => b.id === id)?.type;
    return fixedPorts(type) ? ["pass"] : type === "merge" ? ["merged"] : portsOf(id, definition);
};
export const openPorts = (definition, id) => (id === END ? [] : requiredPorts(definition, id))
    .filter(port => !definition.connections.some(c => c.from === id && c.port === port));

// What is wrong with a workflow, by block: the ports that lead nowhere, seen in the draft at once, and the other faults
// the service found when it read or saved the file. Such a fault names its block first ("merge: …"); its own note on
// a port that leads nowhere is left out, as the draft says that itself.
export function problemsOf(definition, errors = []) {
    const problems = [START, ...definition.blocks.map(b => b.id)].flatMap(id => openPorts(definition, id).map(port => ({block: id, port})));
    const ids = new Set([START, ...definition.blocks.map(b => b.id)]);
    // The repository a block names is seen in the draft at once, as the service words it; its own note is left out then.
    const drafted = repoProblems(definition);
    problems.push(...drafted);
    for (const message of errors) {
        const en = typeof message === "string" ? message : message.en ?? "";
        if (/^\S+\.\S+: connect the port\.$/.test(en) || en === "Connect 'start' to a block." || drafted.some(p => p.message.en === en)) continue;
        const head = /^([A-Za-z][\w-]*)[.:]/.exec(en)?.[1];
        problems.push({block: ids.has(head) ? head : null, message});
    }
    return problems;
}

// The blocks that may work in a further repository of the run, and the faults of the repository a block names, in both
// languages as the service says them.
export const canHaveRepo = type => ["command", "checks", "git", "github", "merge"].includes(type);
export function repoProblems(definition) {
    const names = new Set((definition.repos ?? []).map(r => r.name));
    return definition.blocks.filter(b => b.repo != null).flatMap(b => !canHaveRepo(b.type)
        ? [{block: b.id, message: {en: `${b.id}: 'repo' is for commands, checks, git, gh and merge.`, de: `${b.id}: 'repo' gibt es für Befehle, Prüfungen, git, gh und Merge.`}}]
        : names.has(b.repo) ? []
        : [{block: b.id, message: {en: `${b.id}: the workflow has no repository '${b.repo}'.`, de: `${b.id}: Der Workflow hat kein Repository '${b.repo}'.`}}]);
}

export function removeBlock(definition, id) {
    if (id === START || id === END) return definition;
    const layout = {...definition.layout};
    delete layout[id];
    return {...definition, blocks: definition.blocks.filter(b => b.id !== id),
        connections: definition.connections.filter(c => c.from !== id && c.to !== id), layout};
}

// What is copied: the blocks, the connections among them, and their places from the top left of the first.
export function copyOf(definition, ids, size) {
    const kept = new Set(ids.filter(id => definition.blocks.some(b => b.id === id)));
    if (kept.size === 0) return null;
    const places = layoutOf(definition, size);
    const left = Math.min(...[...kept].map(id => places[id][0])), top = Math.min(...[...kept].map(id => places[id][1]));
    return {blocks: definition.blocks.filter(b => kept.has(b.id)),
        connections: definition.connections.filter(c => kept.has(c.from) && kept.has(c.to)).map(c => translate(c, -left, -top)),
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
    const [left, top] = afterLast(definition, places);
    const layout = {...places};
    for (const block of copied.blocks) layout[renamed[block.id]] = [left + copied.layout[block.id][0], top + copied.layout[block.id][1]];
    const size = dimensionsOf(copied);
    const end = Math.max(...copied.blocks.map(b => layout[renamed[b.id]][0] + stepRight(size(b.id))));
    if (layout[END][0] < end) layout[END] = [end, layout[END][1]];
    return {definition: {...definition, layout,
        blocks: [...definition.blocks, ...copied.blocks.map(b => ({...b, id: renamed[b.id]}))],
        connections: [...definition.connections, ...copied.connections.map(c => ({...translate(c, left, top), from: renamed[c.from], to: renamed[c.to]}))]},
        ids: copied.blocks.map(b => renamed[b.id])};
}

// What the board of a run shows: every subflow the service put in is one block of type "flow" again, whose ports
// are those its blocks lead out by. Connections inside it are left out, and those that leave or enter it become its
// connections, one for each port and target; it opens over the board.
// merged: for every connection shown, the keys of the connections of the run it stands for.
export function viewOf(definition) {
    const closed = definition.subflows ?? [];
    // A subflow inside another is part of it: a block of it is drawn as the outermost.
    const outer = closed.filter(s => !closed.some(o => o !== s && s.id.startsWith(o.id + ".")));
    const into = id => outer.find(s => s.blocks.includes(id))?.id ?? id;
    const connections = [], merged = {};
    for (const c of definition.connections) {
        const shown = {...c, from: into(c.from), to: into(c.to)};
        if (shown.from === shown.to && shown.from !== c.from) continue;
        const key = edgeKey(shown);
        if (!merged[key]) { merged[key] = []; connections.push(shown); }
        merged[key].push(edgeKey(c));
    }
    const hidden = new Set(closed.flatMap(s => s.blocks));
    const blocks = [...definition.blocks.filter(b => !hidden.has(b.id)), ...outer.map(s => ({id: s.id, type: "flow", flow: s.flow, label: s.displayLabel || s.label,
        description: s.description, appearance: s.appearance,
        members: s.blocks, ports: [...new Set(connections.filter(c => c.from === s.id).map(c => c.port))]}))];
    return {definition: {...definition, blocks, connections}, merged};
}

const sourceEnd = c => c.fromSide ? {fromSide: c.fromSide, fromOffset: c.fromOffset} : {};
const targetEnd = c => c.toSide ? {toSide: c.toSide, toOffset: c.toOffset} : {};

// Moves blocks into a new workflow that runs as a subflow in their place. What leads into them must reach one block,
// where the subflow starts. Every port they lead out by becomes an exit of that name, or one per target, named by
// port and target, where the port leads to several. The answer is {outer, inner, id} or {error, params}.
export function extract(definition, ids, name, displayName, size) {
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
    const unsafe = extractionBoundary(definition, members, incoming, outgoing);
    if (unsafe) return {error: "Moving these blocks would change a dependency at {where}. Leave them in the workflow or make the dependency explicit first.", params: {where: unsafe}};
    const targets = port => new Set(outgoing.filter(c => c.port === port).map(c => c.to));
    const exitOf = c => { const exit = targets(c.port).size > 1 ? c.port + "-" + c.to : c.port; return members.has(exit) || exit === START || exit === END ? exit + "-out" : exit; };
    const exits = [...new Set(outgoing.map(exitOf))];
    let id = validId(name) ? name : "subflow";
    for (let number = 2; definition.blocks.some(b => b.id === id && !members.has(b.id)); number++) id = (validId(name) ? name : "subflow") + "-" + number;

    // The subflow keeps the places of its blocks, with its start on the left and its exits on the right.
    const places = layoutOf(definition, size);
    const kept = [...members].map(m => places[m]);
    const left = Math.min(...kept.map(p => p[0])), top = Math.min(...kept.map(p => p[1])), right = Math.max(...kept.map(p => p[0]));
    const layout = {[START]: [0, places[entries[0]][1] - top]};
    for (const m of members) layout[m] = [places[m][0] - left + ACROSS, places[m][1] - top];
    exits.forEach((exit, index) => { layout[exit] = [right - left + 2 * ACROSS, index * DOWN]; });
    const inherited = Object.fromEntries(["context", "defaultModelProfile", "questionsOnSource", "repos"].filter(k => definition[k] != null).map(k => [k, definition[k]]));
    const inner = {version: FORMAT_VERSION, ...inherited, ...(displayName ? {displayName} : {}),
        blocks: [...definition.blocks.filter(b => members.has(b.id)), ...exits.map(exit => ({id: exit, type: "exit"}))],
        connections: [{from: START, port: "next", to: entries[0]},
            ...definition.connections.filter(c => members.has(c.from) && members.has(c.to)).map(c => translate(c, ACROSS - left, -top)),
            ...outgoing.map(c => ({...sourceEnd(c), from: c.from, port: c.port, to: exitOf(c)}))],
        layout};

    const once = list => list.filter((c, index) => list.findIndex(o => edgeKey(o) === edgeKey(c)) === index);
    const outerLayout = Object.fromEntries(Object.entries(places).filter(([key]) => !members.has(key)));
    outerLayout[id] = places[entries[0]];
    const outer = {...definition,
        blocks: [...definition.blocks.filter(b => !members.has(b.id)), {id, type: "flow", flow: name, ports: exits}],
        connections: once([...definition.connections.filter(c => !members.has(c.from) && !members.has(c.to)),
            ...incoming.map(c => ({...sourceEnd(c), from: c.from, port: c.port, to: id})),
            ...outgoing.map(c => ({...targetEnd(c), from: id, port: exitOf(c), to: c.to}))]),
        layout: outerLayout};
    return {outer, inner, id};
}

// Do not guess at arguments/returns, scripts or an agent's implicit reads. A connection
// across the new boundary also loses its trigger and cannot keep an edge-local round limit.
function extractionBoundary(definition, members, incoming, outgoing) {
    if (outgoing.length === 0) return [...members][0];
    if (placeholdersOf(definition.context).some(name => {
        const owner = name.split(".")[0];
        return owner === "input" || owner === "report" || definition.blocks.some(block => block.id === owner);
    })) return [...members][0];
    for (const edge of [...incoming, ...outgoing])
        if (edge.maxReturns != null || edge.port === ERROR) return `${edge.from} → ${edge.to}`;
    const consumesContext = b => b.use || b.type === "agent" || b.type === "wait" && (b.summarize || b.decisionMode === "agent");
    const from = id => definition.connections.filter(c => c.from === id);
    const seen = new Set(definition.blocks.map(b => b.id));
    const strings = value => typeof value === "string" ? [value] : value && typeof value === "object" ? Object.values(value).flatMap(strings) : [];
    for (const block of definition.blocks) {
        const inside = members.has(block.id);
        const boundary = (inside ? incoming : outgoing).some(c => c.to === block.id && c.from !== START);
        if (block.type === "script" || inside && ["flow", "end", "exit"].includes(block.type)) return block.id;
        if (boundary && (block.join || consumesContext(block))) return block.id;
        if (consumesContext(block) && (!block.reads?.length && definition.blocks.some(b => members.has(b.id) !== inside)
            || block.reads?.some(id => seen.has(id.split(".")[0]) && members.has(id.split(".")[0]) !== inside))) return block.id;
        if (block.shows?.some(name => seen.has(name.split(".")[0]) && members.has(name.split(".")[0]) !== inside)) return block.id;
        if (inside && from(block.id).some((edge, index, list) => list.findIndex(c => c.port === edge.port) !== index)) return block.id;
        for (const text of strings(block)) {
            if (inside && /\bINPUT_[A-Z0-9_]+\b/i.test(text)) return block.id;
            for (const name of placeholdersOf(text)) {
                const owner = name.split(".")[0];
                if (inside && (owner === "input" || owner === "report") || seen.has(owner) && members.has(owner) !== inside) return block.id;
            }
        }
    }
    return null;
}

// paused: a round a pause holds, which has not begun.
const urgency = ["asking", "running", "waiting", "failed", "blocked", "paused", "cancelled", "done"];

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

// A frozen run records its caller round and separately names every attempt. Dotted ids
// describe only the old flattened renderer; they are not invocation identities.
export function invocationOf(run, id, round, parent = null) {
    return (run.invocations ?? []).filter(i => i.block === id && i.round === round && (i.parent ?? null) === parent)
        .reduce((latest, candidate) => latest == null || candidate.attempt > latest.attempt ? candidate : latest, null);
}

export function invocationNode(run, id, row) {
    if (!row) return null;
    const attempt = invocationOf(run, id, row.round);
    const status = row.status === "running" && attempt?.needsInput ? attempt.inputStatus ?? "asking"
        : row.status === "running" && attempt?.status === "queued" ? "queued" : row.status;
    return {invocation: attempt?.id, reached: !row.notRun, status, round: row.round, port: row.port,
        seconds: row.invocation?.seconds ?? attempt?.measure?.seconds};
}

export function recordedEdge(run, edge, latest, ended) {
    const {from, port, to} = edge;
    const stepped = row => !row.notRun && (from === START ? row.round === 0 && !row.cause
        : row.cause?.block === from && row.cause.port === port);
    if (to === END) return {taken: ended && (from === START || run.blocks.some(row => row.block === from && row.status === "done" && row.port === port)), active: false};
    const destination = latest[to];
    return {taken: run.blocks.some(row => row.block === to && stepped(row)),
        active: !!destination && stepped(destination) && ["running", "waiting", "asking"].includes(destination.status)};
}

// Only an explicit layout command resets manual routing, never a measurement or drag.
export function autoArrange(definition, mode, size) {
    return {...definition, layout: arrange(definition, mode, size), connections: definition.connections.map(withoutPath)};
}

// Move interior points with a group, but keep the middle of a line stationary
// when only one card moves. Repair then only changes the affected legs.
export function reposition(definition, layout, size, previous = layoutOf(definition, size)) {
    const delta = id => layout[id].map((v, i) => v - previous[id][i]);
    const connections = definition.connections.map(c => {
        if (!Array.isArray(c.waypoints) || !c.waypoints.length || ![c.from, c.to].every(id => previous[id] && layout[id])) return c;
        const [x, y] = delta(c.from), [u, v] = delta(c.to);
        return x === u && y === v ? translate(c, x, y) : c;
    });
    return {...definition, layout, connections};
}

// A second connection at the same output is added: both targets then start at once.
export function connect(definition, from, port, to) {
    if (!port || from === END || to === START) return definition;
    const connection = {from, port, to};
    const shared = definition.connections.find(c => c.from === from && c.port === port && c.fromSide);
    if (shared) {
        connection.fromSide = shared.fromSide;
        if (shared.fromOffset != null) connection.fromOffset = shared.fromOffset;
    }
    if (definition.connections.some(c => edgeKey(c) === edgeKey(connection))) return definition;
    return {...definition, connections: [...definition.connections, connection]};
}

// Moving an input affects only that line; all branches share one output.
export function moveHandle(definition, edge, target, position) {
    return {...definition, connections: definition.connections.map(c =>
        c.from === edge.from && c.port === edge.port && (!target || c.to === edge.to)
            ? {...c, ...position} : c)};
}

export function reconnect(definition, key, from, port, to) {
    const old = definition.connections.find(c => edgeKey(c) === key);
    if (!old || !port || from === END || to === START || (old.from === from && old.port === port && old.to === to)) return definition;
    const rest = disconnect(definition, key);
    const next = connect(rest, from, port, to);
    if (next === rest) return definition;
    const edge = next.connections.at(-1);
    if (old.from === from && old.port === port) Object.assign(edge, sourceEnd(old));
    if (old.to === to) Object.assign(edge, targetEnd(old));
    return next;
}

export const disconnect = (definition, key) => ({...definition, connections: definition.connections.filter(c => edgeKey(c) !== key)});

export function updateBlock(definition, id, patch) {
    const blocks = definition.blocks.map(b => {
        if (b.id !== id) return b;
        const next = {...b, ...patch};
        // Removing the chosen port restores human control. Never redirect a skip to a different port.
        if (b.type === "wait" && patch.ports && b.skipPort && !skipPortOf(next)) {
            delete next.skipPort;
            if (next.decisionMode === "skip") delete next.decisionMode;
        }
        // What follows from a port goes with the port.
        if (b.type === "wait" && patch.ports && b.portDescriptions) {
            const kept = Object.entries(b.portDescriptions).filter(([port]) => patch.ports.includes(port));
            next.portDescriptions = kept.length > 0 ? Object.fromEntries(kept) : null;
        }
        for (const key of Object.keys(next)) if (next[key] == null) delete next[key];
        return next;
    });
    const next = {...definition, blocks};
    // A port that is gone takes its connections with it; the error port is none of its ports and stays.
    if (!patch.ports) return next;
    const ports = portsOf(id, next);
    const block = blocks.find(b => b.id === id);
    return block?.ports ? {...next, connections: next.connections.filter(c => c.from !== id || ports.includes(c.port) || c.port === ERROR && canFail(block))} : next;
}

// The settings of a workflow that are on unless it says false: for them false is kept, and null leaves them out.
const ON_BY_DEFAULT = new Set(["questionsOnSource"]);

// What the workflow says besides its blocks. A value that is empty, or false for a setting that is off by default, is left out of the file.
export function updateWorkflow(definition, patch) {
    const next = {...definition, ...patch};
    for (const key of Object.keys(patch)) if (next[key] == null || next[key] === "" || next[key] === false && !ON_BY_DEFAULT.has(key)) delete next[key];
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
        connections: definition.connections.map(c => ({...c, from: c.from === id ? name : c.from, to: c.to === id ? name : c.to})),
        layout};
}

// The round of every block of a run that the block shows: its latest, but where that is one a pause holds (paused) and
// an older round of the block still works, asks or waits, as branches of different lengths leave it, that older one:
// what is most urgent at a block comes first.
export function latestBlocks(run) {
    const latest = {}, live = round => ["running", "asking", "waiting"].includes(round.status);
    for (const block of run?.blocks ?? []) {
        const shown = latest[block.block];
        if (!shown || (shown.round <= block.round ? !(block.status === "paused" && live(shown)) : shown.status === "paused" && live(block))) latest[block.block] = block;
    }
    return latest;
}
// What a git or gh block, or a comment, names in braces: the values of the run, its inputs ({input.version}), the
// fields of the output of a block ({review.findings}), and in a comment also the report so far. The service fills them in.
export const runPlaceholders = ["number", "repo", "url", "base", "target"];
export const INPUT = "input";
// What {repos.<name>.<field>} names: the worktree, the target branch and the pinned commit of a further repository.
export const REPOS = "repos";
export const repoFields = ["worktree", "target", "base"];
// The placeholders of the repositories of a workflow; comment: for a comment, which names no folder of this computer.
export const repoPlaceholders = (definition, comment = false) => (definition.repos ?? [])
    .flatMap(repo => repoFields.filter(field => !comment || field !== "worktree").map(field => `${REPOS}.${repo.name}.${field}`));
export const placeholdersOf = text => [...String(text ?? "").matchAll(/\{([A-Za-z][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*)\}/g)].map(m => m[1]);

// The values of the run for its placeholders, as the service has them; none where the run has no such thing.
export function runValues(run) {
    const source = run?.source;
    const item = source && (source.kind === "issue" || source.kind === "pr") ? source : null;
    return {number: item?.id ?? null, repo: /github\.com\/([^/]+\/[^/]+)\/(?:issues|pull)\//.exec(source?.url ?? "")?.[1] ?? null,
        url: source && source.kind !== "text" ? source.url : null, base: run?.targetCommit ?? null, target: run?.targetBranch ?? null};
}

// A field of the latest output of a block in a run, as the service reads it: a text without the line break that ends
// it, anything else as JSON; null when the run has no such output here (a list of runs leaves the outputs out). The block
// is the longest start of the name that is one, so that a block inside a subflow (gates.plan) is found too.
export function outputOf(name, run) {
    const latest = latestBlocks(run);
    const parts = name.split(".");
    for (let length = parts.length - 1; length >= 1; length--) {
        const block = latest[parts.slice(0, length).join(".")];
        if (!block) continue;
        let value;
        try { value = JSON.parse(block.output); } catch { return null; }
        for (const part of parts.slice(length)) {
            if (value == null || typeof value !== "object" || Array.isArray(value) || !Object.hasOwn(value, part)) return null;
            value = value[part];
        }
        return typeof value === "string" ? value.replace(/[\r\n]+$/, "") : value === null ? "" : JSON.stringify(value);
    }
    return null;
}

// The value of a placeholder in a run: an input, a value of a further repository, a field of an output, or a value of the
// run; null where it has none.
export function placeholderValue(name, run) {
    if (name.startsWith(INPUT + ".")) return run?.inputs?.[name.slice(INPUT.length + 1)] ?? null;
    const [prefix, repoName, field, ...more] = name.split(".");
    const repo = prefix === REPOS && more.length === 0 ? (run?.repos ?? []).find(r => r.name === repoName) : null;
    if (repo) return {worktree: repo.worktree, target: repo.targetBranch, base: repo.targetCommit}[field] ?? null;
    if (name.includes(".")) return outputOf(name, run);
    return runValues(run)[name] ?? null;
}

// A value for the shell as the service quotes it: plain characters as they are, anything else in quotes.
export const quoted = value => /^[A-Za-z0-9._/:@%+=,-]+$/.test(value) ? value : "'" + value.replace(/'/g, "'\\''") + "'";

// The command line a git or gh block runs in a run, or null when the run has no value for one of its placeholders.
export function commandOf(block, run) {
    let missing = false;
    const args = String(block.args ?? "").replace(/\{([A-Za-z][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*)\}/g, (_, name) => {
        const value = placeholderValue(name, run);
        if (value == null) { missing = true; return ""; }
        return quoted(String(value));
    });
    return missing ? null : (block.type === "git" ? "git " : "gh ") + args;
}

// The checks of the Quality gates blocks of a workflow, each name with its command and the repository it runs in once,
// as the service lists them.
export function checksOf(definition) {
    const seen = new Set();
    return definition.blocks.filter(b => b.type === "checks").flatMap(b => (b.checks ?? []).map(c => b.repo ? {...c, repo: b.repo} : c))
        .filter(c => { const key = c.name + "\n" + c.command + "\n" + (c.repo ?? ""); if (seen.has(key)) return false; seen.add(key); return true; });
}

// What the Factory tells an agent before its task, as the service writes it in English; run: its id, when known.
// checks: whether it says that the workflow runs the checks, which the workflow says itself (runsChecks).
export function briefingOf(definition, name, id, run = "…", round = 0) {
    const title = definition.displayName ?? name;
    let text = `You work in a workflow of the CodeAlta Factory: “${title}” (${name}), run ${run}, block ${id}, round ${round + 1}. `
        + "The workflow decides what happens before and after you: do your part, no more.";
    if (definition.runsChecks !== true) return {text, checks: false};
    text += "\n\n" + checksParagraph(definition);
    const back = definition.blocks.some(b => b.type === "checks" && definition.connections.some(c => c.from === b.id && c.port === "fail" && c.to === id));
    if (back) text += " If a check fails, you come back with its output.";
    return {text, checks: true};
}

// The paragraph on the checks every agent of a workflow that runs them gets.
export function checksParagraph(definition) {
    const checks = checksOf(definition);
    return (checks.length === 0 ? "This workflow runs the checks of the work itself, such as its build, lint and test suites."
        : `This workflow runs the checks of the work itself: ${checks.map(c => c.repo ? `${c.name} (\`${c.command}\`, in the repository ${c.repo})` : `${c.name} (\`${c.command}\`)`).join(", ")}.`)
        + " Do not run them yourself, not even at the end to confirm; while you work, run only the tests you write or change.";
}

// The workflows an automation of the Factory starts, from its name, since CodeAlta does not show the arguments of its
// script: "Factory: <workflow> on …", or with routes from labels to workflows "Factory: <workflow>, <workflow> on …".
export function automationWorkflows(name) {
    if (!name.startsWith("Factory: ")) return [];
    return name.slice("Factory: ".length).split(" on ")[0].split(", ").map(w => w.trim()).filter(Boolean);
}

// What the settings of a workflow say of one of its automations: its name without the workflow, and the other
// workflows it chooses among when it has routes.
export function automationText(name, workflow) {
    const workflows = automationWorkflows(name);
    const rest = name.slice(name.indexOf(" on ") + 1);
    return workflows.length > 1 ? workflows.filter(w => w !== workflow).join(", ") + " · " + rest : rest;
}
