// One gesture on the stable board, not on a path that React Flow may replace.
import {useEffect, useRef, useState} from "react";
import {START, edgeKey, crosses, handlesOf, moveHandle, reconnect} from "./graph.js";
import {attachment, hitLine, reshape, setPath, snapPoint} from "./line-edit.js";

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

export function useLineGesture(board, scope, edit, setPending) {
    const active = useRef(null);
    const [grip, setGrip] = useState(null);
    const [preview, setPreview] = useState(null);
    function release() {
        const drag = active.current;
        active.current = null;
        if (drag?.element.hasPointerCapture(drag.id)) drag.element.releasePointerCapture(drag.id);
    }
    function cancel() {
        release();
        setPreview(null);
        setGrip(null);
    }
    useEffect(() => {
        cancel();
        window.addEventListener("blur", cancel);
        return () => {
            window.removeEventListener("blur", cancel);
            release();
        };
    }, [scope]);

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
            event.stopPropagation();
            event.preventDefault();
            const element = event.currentTarget;
            element.setPointerCapture(event.pointerId);
            const edge = drawn.connections.find(c => edgeKey(c) === hit.key);
            active.current = {hit, element, drawn, id: event.pointerId, edge, route: routes.connections[hit.key],
                start: pointer(board.current, event), rects: routes.rects};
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
            const {start, hit, edge, route, rects} = drag;
            const mouse = pointer(board.current, event);
            const delta = mouse.map((v, k) => v - start[k]);
            if (!drag.moved && Math.hypot(...delta) * hit.zoom < 3) return;
            drag.moved = true;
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
            onLostPointerCapture: e => { if (active.current?.id === e.pointerId) cancel(); },
            onPointerCancel: cancel, onPointerLeave: () => { if (!active.current) setGrip(null); }, onKeyDownCapture: keydown};
    }
    return {preview, grip, events, active, cancel};
}
