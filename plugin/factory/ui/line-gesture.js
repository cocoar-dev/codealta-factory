// One gesture on the stable board, not on a path that React Flow may replace.
import {useEffect, useRef, useState} from "react";
import {START, edgeKey, crosses, handlesOf, moveHandle, reconnect} from "./graph.js";
import {attachment, hitLine, reshape, setPath, snapPoint} from "./line-edit.js";
import {pointMeant} from "./tokens.js";

const pointer = (flow, event) => {
    const {x, y} = flow.screenToFlowPosition({x: event.clientX, y: event.clientY}, {snapToGrid: false});
    return [x, y];
};

function edgeOf(target) {
    if (target.closest?.(".react-flow__edgeupdater")) return;
    return target.closest?.(".react-flow__edge")?.dataset.id;
}

export function onPath(points, index) {
    const i = Math.floor(index / 2), a = points[i], b = points[i + 1];
    if (index % 2) return {kind: "corner", i: i + 1, point: b};
    return {kind: "segment", i, axis: a[0] === b[0] ? 0 : 1, point: [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2]};
}

// Only take over connected ports. Free handles keep React Flow's connect gesture.
function handleAt(element, drawn) {
    const handle = element.closest?.(".react-flow__handle");
    if (!handle) return null;
    const id = handle.closest(".react-flow__node")?.dataset.id;
    const target = handle.classList.contains("target");
    const port = handle.dataset.handleid;
    const edge = drawn.connections.find(c => target ? "in-" + edgeKey(c) === port : c.from === id && c.port === port);
    return edge && {kind: "handle", key: edgeKey(edge), id, target};
}

function handleDrop(drag, event, point) {
    const {edge, hit, rects, drawn} = drag;
    const over = document.elementFromPoint(event.clientX, event.clientY);
    const node = over?.closest(".react-flow__node");
    const id = node?.dataset.id;
    const card = rects[hit.id], margin = 14 / hit.zoom;
    const [x, y] = point;
    if (id === hit.id || (!id && x >= card.x - margin && x <= card.x + card.w + margin &&
        y >= card.y - margin && y <= card.y + card.h + margin)) {
        const position = attachment(card, point, hit.target);
        return d => moveHandle(d, edge, hit.target, position);
    }
    if (!id || !rects[id] || !drag.element.contains(node)) return null;
    if (hit.target) {
        if (id === START || id === edge.from) return null;
        return d => reconnect(d, hit.key, edge.from, edge.port, id);
    }
    // Never pick an arbitrary branch or guess among several possible ports.
    if (id === edge.to || drawn.connections.some(c => c.from === edge.from && c.port === edge.port && c.to !== edge.to)) return null;
    const ports = handlesOf(id, drawn);
    const port = over.closest(".react-flow__handle.source")?.dataset.handleid ?? (ports.length === 1 ? ports[0] : null);
    return port && ports.includes(port) ? d => reconnect(d, hit.key, id, port, edge.to) : null;
}

// The grab of a board, which the gestures of the editor and of a preview share: one pointer, held from its press to its
// release on the element that took it, so that the board neither pans nor selects meanwhile; given up when the scope of
// the board changes, the window loses the focus or the pointer is lost. dropped: what a gesture shows of the drag on
// its way, cleared when it is given up.
export function useGrab(scope, dropped) {
    const active = useRef(null);
    const clear = useRef(dropped);
    clear.current = dropped;
    function release() {
        const drag = active.current;
        active.current = null;
        if (drag?.element.hasPointerCapture(drag.id)) drag.element.releasePointerCapture(drag.id);
    }
    function cancel() {
        release();
        clear.current?.();
    }
    useEffect(() => {
        cancel();
        window.addEventListener("blur", cancel);
        return () => {
            window.removeEventListener("blur", cancel);
            release();
        };
    }, [scope]);
    // Takes the pointer of a press for a drag: what is dragged, where the press was on the screen.
    function hold(event, drag) {
        event.stopPropagation();
        event.preventDefault();
        const element = event.currentTarget;
        element.setPointerCapture(event.pointerId);
        active.current = {...drag, element, id: event.pointerId, x: event.clientX, y: event.clientY};
        return active.current;
    }
    // Whether a move is one of the drag and has gone far enough to be a drag, 3 pixels on the screen: a press released
    // before is a click.
    function moves(drag, event) {
        if (!drag || event.pointerId !== drag.id) return false;
        if (!drag.moved && Math.hypot(event.clientX - drag.x, event.clientY - drag.y) < 3) return false;
        drag.moved = true;
        return true;
    }
    const lost = {onLostPointerCapture: e => { if (active.current?.id === e.pointerId) cancel(); }, onPointerCancel: cancel};
    return {active, hold, moves, release, cancel, lost};
}

export function useLineGesture(board, scope, edit, setPending) {
    const [grip, setGrip] = useState(null);
    const [preview, setPreview] = useState(null);
    const {active, hold, moves, cancel, lost} = useGrab(scope, () => { setPreview(null); setGrip(null); });

    function events(model) {
        if (!scope || !model) return {};
        const {routes, drawn} = model;
        function pick(event) {
            const key = edgeOf(event.target), route = routes.connections[key];
            if (!route?.points.length || !board.current) return null;
            const zoom = board.current.getZoom();
            const hit = hitLine(route.points, pointer(board.current, event), zoom);
            return hit && {...hit, key, zoom};
        }
        function begin(event) {
            if (event.button !== 0 || active.current || !event.isPrimary) return;
            const handle = handleAt(event.target, drawn);
            const hit = handle ? {...handle, zoom: board.current.getZoom()} : pick(event);
            if (!hit) return;
            if (handle) setPending(null);
            const edge = drawn.connections.find(c => edgeKey(c) === hit.key);
            hold(event, {hit, drawn, edge, route: routes.connections[hit.key], start: pointer(board.current, event), rects: routes.rects});
            setGrip(handle ? null : hit);
        }
        function move(event) {
            const drag = active.current;
            if (!drag) {
                if (!event.buttons) {
                    const next = pick(event);
                    if (next || grip) setGrip(next);
                }
                return;
            }
            if (event.pointerId !== drag.id) return;
            event.stopPropagation();
            if (!moves(drag, event)) return;
            const {start, hit, edge, route, rects} = drag;
            const mouse = pointer(board.current, event);
            const delta = mouse.map((v, k) => v - start[k]);
            if (hit.kind === "handle") {
                const apply = handleDrop(drag, event, mouse);
                setPreview(apply ? {apply} : null);
                return;
            }
            const a = rects[edge.from], b = rects[edge.to];
            const {point, guides} = snapPoint(hit, route.points, [a, b], delta, hit.zoom, drag.guides);
            drag.guides = guides;
            const unchanged = point.every((v, k) => v === hit.point[k]);
            const geometry = unchanged ? null : reshape(route.points, hit, point, a, b, route);
            // Reject a bend inside a card. Keep the last valid preview, but never commit
            // that stale position if the pointer is released over an obstacle.
            const cards = Object.values(rects);
            drag.invalid = geometry?.waypoints?.some(p => crosses([p, p], cards));
            if (drag.invalid) return;
            drag.geometry = geometry;
            setPreview(geometry ? {apply: d => setPath(d, edge, geometry)} : null);
            setGrip({...hit, point, guides});
        }
        function finish(event) {
            const drag = active.current;
            if (!drag || drag.id !== event.pointerId) return;
            event.stopPropagation();
            const current = routes.connections[drag.hit.key];
            if (drag.hit.kind === "handle") {
                if (drag.moved) {
                    const apply = handleDrop(drag, event, pointer(board.current, event));
                    if (apply) edit(apply);
                } else if (!drag.hit.target) {
                    setPending({from: drag.edge.from, port: drag.edge.port});
                }
            } else if (!drag.moved) {
                // Capture moves the click off the path. Restore ordinary selection.
                const target = [...drag.element.querySelectorAll(".react-flow__edge")].find(el => el.dataset.id === drag.hit.key);
                target?.dispatchEvent(new MouseEvent("click", {bubbles: true, ctrlKey: event.ctrlKey, metaKey: event.metaKey, shiftKey: event.shiftKey}));
                target?.focus();
            } else if (current && drag.geometry && !drag.invalid && !crosses(current.points, Object.values(routes.rects))) {
                edit(d => setPath(d, drag.edge, drag.geometry));
            }
            cancel();
        }
        function keydown(event) {
            if (active.current && event.key === "Escape") { event.stopPropagation(); cancel(); return; }
            const key = edgeOf(event.target), route = routes.connections[key];
            if (!route || route.points.length < 2 || event.metaKey || event.ctrlKey || active.current) return;
            const edge = drawn.connections.find(c => edgeKey(c) === key);
            const points = route.points, count = 2 * points.length - 3;
            let index = grip?.key === key ? Math.min(grip.index ?? 0, count - 1) : 0;
            const hit = onPath(points, index);
            const arrows = ["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"];
            const direction = arrows.indexOf(event.key);
            if (event.key === "[" || event.key === "]") {
                index = (index + (event.key === "[" ? -1 : 1) + count) % count;
            } else if (event.key.toLowerCase() === "r") {
                edit(d => setPath(d, edge, null));
                index = 0;
            } else if (hit.kind === "corner" && ["Backspace", "Delete"].includes(event.key)) {
                const via = points.slice(1, -1).filter((_, i) => i !== hit.i - 1);
                edit(d => setPath(d, edge, {...edge, waypoints: via.length ? via : undefined}));
                index = 0;
            } else if (direction >= 0) {
                const p = [...hit.point];
                p[Math.floor(direction / 2)] += (direction % 2 ? 1 : -1) * (event.shiftKey ? 10 : 2);
                if (hit.axis == null || hit.axis === Math.floor(direction / 2)) {
                    const geometry = reshape(points, hit, p, routes.rects[edge.from], routes.rects[edge.to], route);
                    edit(d => setPath(d, edge, geometry));
                }
            } else return;
            event.preventDefault();
            event.stopPropagation();
            setGrip({key, index, zoom: board.current.getZoom()});
        }
        return {onPointerDownCapture: begin, onPointerMoveCapture: move, onPointerUpCapture: finish,
            onBlurCapture: e => { if (!active.current && edgeOf(e.target)) setGrip(null); },
            ...lost, onPointerLeave: () => { if (!active.current) setGrip(null); }, onKeyDownCapture: keydown};
    }
    return {preview, grip, events, active, cancel};
}

// How near a point the pointer must come for a token dragged to be put there, in pixels on the screen at any zoom.
export const REACH = 40;

// Where a pointer is on the board of a React Flow (its element): in the coordinates of the board, as the transform of its
// viewport says them.
function onBoard(flow, x, y) {
    const viewport = flow.querySelector(".react-flow__viewport"), box = flow.getBoundingClientRect();
    const {a, d, e, f} = new DOMMatrixReadOnly(globalThis.getComputedStyle(viewport).transform);
    return [(x - box.left - e) / (a || 1), (y - box.top - f) / (d || 1)];
}

// The point a pointer means on the board a token was taken on (flow): a point of that board right under the pointer, else
// the nearest point of that board within REACH (pointMeant), while the pointer is over the board; none when it is over
// anything else, as a subflow opened over the board, the backdrop round it or the head of the subflow. Only the points a
// person sees there count: a point whose centre is covered by what takes the pointer, as the subflow opened over its
// board, or clipped at the edge of its board, is not where the page finds it (elementFromPoint); one under what the board
// draws over it without taking the pointer, the hint at its foot, lies in the box of that (covers). A point right under
// the pointer counts also when its centre is clipped.
function pointNear(flow, x, y) {
    const page = globalThis.document, over = page.elementFromPoint(x, y);
    if (over?.closest?.(".react-flow") !== flow) return null;
    // The hint of the board lies over the board below, and under a subflow opened over it.
    const covers = flow.closest(".ff-overlay") ? [] : [...flow.closest(".ff-board")?.querySelectorAll(":scope > .ff-pending") ?? []].map(element => element.getBoundingClientRect());
    const seen = [];
    for (const element of flow.querySelectorAll("[data-point]")) {
        const box = element.getBoundingClientRect(), cx = box.left + box.width / 2, cy = box.top + box.height / 2;
        if (Math.abs(cx - x) > REACH || Math.abs(cy - y) > REACH || page.elementFromPoint(cx, cy)?.closest?.("[data-point]") !== element) continue;
        seen.push({name: element.dataset.point, edge: element.dataset.edge ?? null, x: cx, y: cy});
    }
    const under = over.closest("[data-point]");
    return pointMeant(seen, [x, y], REACH, {under: under ? {name: under.dataset.point, edge: under.dataset.edge ?? null} : null, covers});
}

// The gesture of moving a token in a preview of continuing a run, on the grab of the editor: a token the list stands for
// (data-place) is pressed and dragged, and is put at the point it is released near (pointNear), not only over one;
// released where it was pressed, it is taken away. While a token is to be added (adding), a click on a point puts it there,
// the point clicked. Escape gives a drag up. While a token is dragged or one is to be added, the points take the pointer
// (styles). drag: what is shown of the drag on its way, {place, flow, at, over, edge, near}: the place taken, the element
// of the board it was taken on, where the pointer is on that board (at, in its coordinates), and the point meant (over, by
// its place, null for none), the connection it lies on (edge) and how near the pointer is to it (near, 0 to 1); null while
// nothing is dragged. pressed: whether a token is pressed, from the press to its release or until it is given up, also
// when it does not become a drag. act: {put(from,
// to, begun), take(place, begun), add(to), reads}, each what the list "Go on at" does too; a drop and a click count for
// the preview the press began on (reads then, begun), which the edits check.
export function useTokenGesture(scope, adding, act) {
    const [drag, setDrag] = useState(null), [pressed, setPressed] = useState(false);
    const {active, hold, moves, release, cancel, lost} = useGrab(scope, () => { setDrag(null); setPressed(false); });
    const aim = (held, event) => {
        const meant = pointNear(held.flow, event.clientX, event.clientY);
        return {place: held.place, flow: held.flow, at: onBoard(held.flow, event.clientX, event.clientY), over: meant?.name ?? null, edge: meant?.edge ?? null, near: meant?.near ?? 0};
    };
    if (!scope) return {drag: null, pressed: false, events: {}, active, cancel};
    return {drag, pressed, active, cancel, events: {
        onPointerDownCapture: event => {
            if (event.button !== 0 || active.current || !event.isPrimary) return;
            const point = event.target.closest?.("[data-point]")?.dataset.point;
            if (adding && point) { event.stopPropagation(); event.preventDefault(); act.add(point); return; }
            const place = event.target.closest?.("[data-place]")?.dataset.place, flow = event.target.closest?.(".react-flow");
            if (place && flow) { hold(event, {place, flow, begun: act.reads}); setPressed(true); }
        },
        onPointerMoveCapture: event => {
            const held = active.current;
            if (!held || event.pointerId !== held.id) return;
            event.stopPropagation();
            if (moves(held, event)) setDrag(aim(held, event));
        },
        onPointerUpCapture: event => {
            const held = active.current;
            if (!held || held.id !== event.pointerId) return;
            event.stopPropagation();
            const to = held.moved ? aim(held, event).over : null;
            release();
            setDrag(null);
            setPressed(false);
            if (!held.moved) act.take(held.place, held.begun);
            else if (to && to !== held.place) act.put(held.place, to, held.begun);
        },
        onKeyDownCapture: event => { if (active.current && event.key === "Escape") { event.stopPropagation(); cancel(); } },
        ...lost}};
}
