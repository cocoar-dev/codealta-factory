// Coordinates here are in diagram units. Only hit testing and snapping use screen pixels.
export const sideAxis = side => side === "left" || side === "right" ? 0 : 1;
const sign = side => side === "left" || side === "top" ? -1 : 1;
const clamp = (v, min, max) => Math.max(min, Math.min(v, max));
const length = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1]);
const axisOf = (a, b) => a[0] === b[0] ? 0 : 1; // axis along which the segment can move
const withAt = (p, axis, v) => axis ? [p[0], v] : [v, p[1]];
const round = value => Math.round(value * 1000000) / 1000000;
export const validPoint = p => Array.isArray(p) && p.length === 2 && p.every(Number.isFinite);

export function simplify(points) {
    const result = [];
    for (const point of points) {
        if (result.length && length(result.at(-1), point) < .001) continue;
        while (result.length > 1 && [0, 1].some(k => result.at(-2)[k] === result.at(-1)[k] && point[k] === result.at(-1)[k])) result.pop();
        if (!result.length || length(result.at(-1), point) >= .001) result.push(point);
    }
    return result;
}

// The ends are reserved for connecting. Short segments cannot fit all three zones.
export function hitLine(points, mouse, zoom) {
    if (points.length < 2) return null;
    // Keep the middle of even a short end segment draggable when zoomed out.
    // The port and reconnect controls themselves are handled by React Flow.
    const span = i => length(points[i], points[i + 1]) * zoom;
    const last = points.length - 1;
    if (length(mouse, points[0]) * zoom < Math.min(12, span(0) / 3) ||
        length(mouse, points[last]) * zoom < Math.min(12, span(last - 1) / 3)) return null;
    let best = 12;
    let hit = null;
    for (let i = 1; i < last; i++) {
        const radius = Math.min(9, span(i - 1) / 3, span(i) / 3);
        if (length(mouse, points[i]) * zoom <= radius) return {kind: "corner", i, point: points[i]};
    }
    for (let i = 0; i < points.length - 1; i++) {
        const a = points[i], b = points[i + 1], axis = axisOf(a, b);
        const point = a.map((v, k) => clamp(mouse[k], Math.min(v, b[k]), Math.max(v, b[k])));
        const distance = length(point, mouse) * zoom;
        if (distance >= best) continue;
        best = distance;
        const size = length(a, b) * zoom;
        const near = Math.min(length(point, a), length(point, b)) * zoom;
        hit = {kind: size > 90 && near < size / 6 ? "insert" : "segment", point, i, axis};
    }
    return hit;
}

export function snapPoint(hit, points, rects, delta, zoom, previous = []) {
    const guides = [];
    const point = hit.point.map((v, axis) => {
        if (hit.axis != null && hit.axis !== axis) return v;
        const value = v + delta[axis];
        const targets = [v, ...points.slice(Math.max(0, hit.i - 1), hit.i + 3).map(p => p[axis]),
            points[0][axis], points.at(-1)[axis], ...rects.map(r => axis ? r.y + r.h / 2 : r.x + r.w / 2)];
        const nearest = targets.reduce((a, b) => Math.abs(a - value) <= Math.abs(b - value) ? a : b);
        // Do not latch to the starting position: at half zoom a 12 px release
        // threshold can consume the whole distance from the port to the corner.
        if (previous[axis] !== v && Math.abs(previous[axis] - value) * zoom <= 12) guides[axis] = previous[axis];
        else if (Math.abs(nearest - value) * zoom <= 8) guides[axis] = nearest;
        return guides[axis] ?? round(value);
    });
    return {point, guides};
}

// Return only the geometry to persist. Always start from the pointer-down snapshot,
// including when a bend disappears and reappears during the same gesture.
export function reshape(points, hit, point, from, to, route) {
    const path = points.map(p => [...p]);
    const {kind, i, axis} = hit;
    const result = {fromSide: route.out, toSide: route.in};
    if (kind === "corner") {
        const before = axisOf(path[i - 1], path[i]), after = 1 - before;
        path[i - 1][before] = point[before];
        path[i + 1][after] = point[after];
        path[i] = point;
    } else if (kind === "insert") {
        // Split the stretch on the nearer side of the cursor, retaining the far part.
        const a = path[i], b = path[i + 1];
        const nearStart = length(a, hit.point) < length(b, hit.point);
        const end = nearStart ? i : i + 1;
        path[end][axis] = point[axis];
        const pair = [withAt(hit.point, axis, point[axis]), hit.point];
        path.splice(i + 1, 0, ...(nearStart ? pair : pair.reverse()));
    } else {
        path[i][axis] = path[i + 1][axis] = point[axis];
    }
    function attach(rect, side, first) {
        const normal = sideAxis(side), along = 1 - normal;
        const origin = along ? rect.y : rect.x, size = along ? rect.h : rect.w;
        const old = first ? points[0] : points.at(-1), end = first ? path[0] : path.at(-1);
        const offset = end[along] - origin;
        if (offset < 12 || offset > size - 12) {
            // Beyond a corner the end stays on the card; extend a short outward leg.
            const anchor = withAt(old, along, origin + clamp(offset, 12, size - 12));
            const stub = withAt(anchor, normal, anchor[normal] + sign(side) * 18);
            end[normal] = stub[normal];
            if (first) path.unshift(anchor, stub);
            else path.push(stub, anchor);
        }
        const anchor = first ? path[0] : path.at(-1);
        result[first ? "fromOffset" : "toOffset"] = round((anchor[along] - origin) / size);
    }
    attach(from, route.out, true);
    attach(to, route.in, false);
    const via = simplify(path).slice(1, -1).map(p => p.map(round));
    if (via.length) result.waypoints = via;
    return result;
}

// Project a pointer in diagram coordinates onto the nearest card edge.
export function attachment(rect, [x, y], target) {
    const u = x - rect.x, v = y - rect.y;
    const dx = u - clamp(u, 0, rect.w), dy = v - clamp(v, 0, rect.h);
    const distances = [Math.hypot(u, dy), Math.hypot(u - rect.w, dy),
        Math.hypot(dx, v), Math.hypot(dx, v - rect.h)];
    const side = ["left", "right", "top", "bottom"][distances.indexOf(Math.min(...distances))];
    const span = sideAxis(side) ? rect.w : rect.h;
    const pos = clamp(sideAxis(side) ? u : v, 12, span - 12);
    const offset = Math.abs(pos - span / 2) <= 4 ? .5 : round(pos / span);
    return target ? {toSide: side, toOffset: offset} : {fromSide: side, fromOffset: offset};
}

export function translate(c, dx, dy) {
    if (!Array.isArray(c.waypoints) || !c.waypoints.every(validPoint) || (!dx && !dy)) return c;
    return {...c, waypoints: c.waypoints.map(([x, y]) => [x + dx, y + dy])};
}

export function withoutPath(c) {
    const {fromSide, fromOffset, toSide, toOffset, waypoints, ...edge} = c;
    return edge;
}

export function setPath(definition, edge, geometry) {
    const same = c => c.from === edge.from && c.port === edge.port;
    const shared = definition.connections.some(c => same(c) && c.to !== edge.to);
    const connections = definition.connections.map(c => {
        if (!same(c)) return c;
        if (!geometry) {
            if (c.to !== edge.to) return c;
            const clean = withoutPath(c);
            if (shared && c.fromSide) clean.fromSide = c.fromSide;
            if (shared && c.fromOffset != null) clean.fromOffset = c.fromOffset;
            return clean;
        }
        if (c.to === edge.to) return {...withoutPath(c), ...geometry};
        return {...c, fromSide: geometry.fromSide, fromOffset: geometry.fromOffset};
    });
    const changed = connections.some((c, i) => {
        const old = definition.connections[i];
        return c !== old && (c.fromSide !== old.fromSide || c.fromOffset !== old.fromOffset ||
            c.toSide !== old.toSide || c.toOffset !== old.toOffset || JSON.stringify(c.waypoints) !== JSON.stringify(old.waypoints));
    });
    return changed ? {...definition, connections} : definition;
}
