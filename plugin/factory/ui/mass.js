// The layer of the masses of a board: the tokens of a run as one shape each, round a block, before it or behind it, as
// massesOf in tokens.js says them. One SVG per board in the layer of React Flow that holds the labels of its lines, so
// that it moves and zooms with the board: over the lines and the blocks, and under the counters, points and port tags,
// which stand higher in that layer. A mass is translucent and glows (massLook, in one filter: Merge), so that the border
// and the handles of a block and the lines show through it. Nothing of it takes the pointer, but a mass that is grabbed
// while tokens are moved. What a token held while it is dragged shows (Masses, holding) lies in a layer of the viewport
// of its own, over the masses and the blocks and under the counts, counters and points, so that the point meant shows.
//
// The filter is the CSS filter of the SVG of a layer (Layer), not the filter attribute of a group in that SVG. A glow
// reaches some pixels beyond what it glows round, and a browser has to paint it again wherever it was when a mass goes,
// shrinks or flows on. With the filter on a group inside the SVG, WebKit (the WKWebView CodeAlta shows the canvas in)
// seems to paint again only round the shape that changed: a strip of the glow stayed beside a block the token had left
// (2026-12-17), until something else was painted there, as when the pointer moved over it. It shows on a board that
// stands still, moved or zoomed by hand, where nothing else is painted again; a board that follows the run is painted
// anew at each step and hides it. The filter of an element's own layer is meant to be painted again with its glow when
// something in it changes. That it does so here is reasoned, not measured: a screenshot of the page cannot tell, as it
// paints the page afresh, and only a picture of the screen would.
//
// When the masses change, what flows (flowsOf) is shown moving: the frame of the block a mass leaves shrinks towards
// its port, the mass crosses the line head first, and the frame of the block it reaches grows from where the line docks;
// a mass gone that nothing flows out of fades. Where a pause holds a token, the frame shrinks to the piece a mass behind
// the block holds at its port, and the mass reaches out on the line; when the run goes on, it crosses from there. The
// movement is decoration: what React draws is always the masses now, and everything that exists only for a flow is
// invisible by its own attributes and visible only through its animation.
// A flow not drawn, cancelled or cut short by the next change leaves the masses now, and its pieces go at its end. A
// block or line it runs along that changes while it runs (the card it reaches grows with its state) does not end it: it
// is drawn again along the places of now, from where it is in time.
import {EdgeLabelRenderer, ViewportPortal} from "@xyflow/react";
import {html} from "codealta";
import {useEffect, useLayoutEffect, useRef, useState} from "react";
import {dashAround, extentOf, flowAt, flowSince, flowTime, frameOf, lengthOf, pathOf, placesOf, stretch} from "./graph.js";
import {massLook} from "./styles.js";
import {flowsOf} from "./tokens.js";

// The frame of a block lies on the border of its card. A mass before or behind a block holds as much of that frame on
// either side of where its line docks (CLING) and lies on as much of the line (PIECE). A subflow shown as one block has a
// card stacked behind it, a little to the right and below (STACK), which its frame goes round too.
const CLING = 24, PIECE = 34, STACK = 4;
// The ring a mass round a working block breathes with lies this far outside its frame, clear of its stroke.
const BREATH = 8;
const SVG = "http://www.w3.org/2000/svg";

// Where the input of a block is: its first, or the middle of its left side.
const entryOf = (routes, node) => {
    const rect = routes.rects[node], handle = routes.handles(node).find(h => h.target);
    if (!rect) return null;
    if (!handle) return [rect.x, rect.y + rect.h / 2];
    const {side, offset} = handle;
    return side === "left" ? [rect.x, rect.y + offset] : side === "right" ? [rect.x + rect.w, rect.y + offset]
        : side === "top" ? [rect.x + offset, rect.y] : [rect.x + offset, rect.y + rect.h];
};

// The frame round a block, and round the card stacked behind it where it is a subflow shown as one block.
const frameAt = (routes, stacked, node) => {
    const rect = routes.rects[node];
    return rect && frameOf(stacked(node) ? {...rect, w: rect.w + STACK, h: rect.h + STACK} : rect);
};

// What is drawn of one mass: the frame of its block, or pieces of it where lines dock and pieces of those lines, and
// where its count stands: round a block, at the bottom right corner of its frame, which the marks of the block leave
// free (the "?" and the fault at the top right, the peek of a subflow inside it, Continue from here… above the top left,
// the state of a short card below the bottom left). grown: how much of a mass before or behind a block is there, from
// 0 to 1, as of one that reaches out for a token held near its point.
function shapesOf(mass, routes, stacked, grown = 1) {
    const rect = routes.rects[mass.node];
    if (!rect) return null;
    const frame = frameAt(routes, stacked, mass.node), grow = stacked(mass.node) ? STACK : 0;
    if (mass.kind === "round") return {frames: [{d: frame.d}], pieces: [], badge: [rect.x + rect.w + grow, rect.y + rect.h + grow]};
    const lines = mass.edges.map(key => routes.connections[key]?.points).filter(points => points?.length > 1);
    const docks = lines.length > 0 ? lines.map(points => mass.kind === "before" ? points[points.length - 1] : points[0])
        : [entryOf(routes, mass.node)].filter(Boolean);
    const cling = CLING * grown;
    const frames = docks.map(point => ({d: frame.d, length: frame.length, from: frame.at(point) - cling, cling}));
    const pieces = lines.map(points => pathOf(stretch(points, PIECE * grown, mass.kind === "before")));
    const near = lines.length > 0 ? stretch(lines[0], PIECE / 2, mass.kind === "before")[mass.kind === "before" ? 0 : 1] : docks[0];
    return near ? {frames, pieces, badge: [near[0], near[1] - 16]} : null;
}

// One mass, with the place it is grabbed by. The one dragged now lies outside the filter that merges its pieces, whose
// threshold would leave nothing of a mass drawn faint.
const Mass = ({mass, shapes}) => html`<g key=${mass.key} className=${"ff-mass ff-mass-" + mass.tone + (mass.place != null ? " ff-mass-movable" : "") + (mass.dragged ? " ff-mass-dragged" : "")}
    data-place=${mass.place ?? undefined} data-mass=${mass.kind} data-key=${mass.key}>
    ${mass.place != null && html`<title>${mass.texts.join("\n")}</title>`}
    ${shapes.frames.map((frame, index) => html`<path key=${"f" + index} className="ff-mass-frame" d=${frame.d} ...${frame.length == null ? {}
        : {pathLength: frame.length, strokeDasharray: `${2 * frame.cling} ${frame.length - 2 * frame.cling}`, strokeDashoffset: -frame.from}}/>`)}
    ${shapes.pieces.map((d, index) => html`<path key=${"p" + index} className="ff-mass-piece" d=${d}/>`)}</g>`;

// How a flow looks over its time: so many keyframes, each where the course of the prototype stands then, run linearly.
const STEPS = 24, FADE = 450;
// The drops a mass leaves behind its tail while it moves: how far behind, and how thick.
const DROPS = [[10, 8.4], [21, 5.6]];

// Whether the masses may be shown moving: the page is seen and motion is not reduced. A flow starts only then, and one
// that runs stops when either changes.
const REDUCED = "(prefers-reduced-motion: reduce)";
const moving = () => globalThis.document?.visibilityState === "visible" && !globalThis.matchMedia?.(REDUCED).matches;

// An element of a flow, in the layer of flows: invisible by its attributes (opacity 0), so that when its animation ends,
// is cancelled or never runs, nothing of it shows.
function piece(layer, tone, attributes) {
    const group = layer.ownerDocument.createElementNS(SVG, "g");
    group.setAttribute("class", "ff-mass ff-flow ff-mass-" + tone);
    const path = layer.ownerDocument.createElementNS(SVG, "path");
    for (const [name, value] of Object.entries({...attributes, opacity: 0})) path.setAttribute(name, value);
    group.append(path);
    layer.append(group);
    return path;
}

// Starts the flows of one change: elements of its own for what moves, and the masses now kept hidden until it ends.
// Returns what it started: the animations and the elements to take away at its end, its time, and what it is drawn
// along: blocks and lines (nodes, edges), and the blocks whose frame grows from their input, with no line (entries). A
// flow drawn again along the places of now keeps the time it began with (time) and starts where it was (passed, in
// milliseconds).
function flow({flows, fades}, {svg, layer, masses, routes, stacked, before, time: kept = null, passed = 0}) {
    const started = {animations: [], pieces: [], time: 0, nodes: [], edges: [], entries: []};
    const uses = (nodes, edges) => {
        for (const node of nodes) if (node != null && !started.nodes.includes(node)) started.nodes.push(node);
        for (const edge of edges) if (edge != null && !started.edges.includes(edge)) started.edges.push(edge);
    };
    const byKey = new Map(masses.map(mass => [mass.key, mass]));
    const lineOf = edge => edge != null ? routes.connections[edge]?.points : null;
    const time = kept ?? Math.max(500, ...flows.map(f => lineOf(f.edge)).filter(Boolean).map(points => flowTime(lengthOf(points))));
    started.time = flows.length > 0 ? time : 0;
    const animate = (element, keyframes, duration = time) => started.animations.push(element.animate(keyframes, {duration, easing: "linear"}));
    const course = make => Array.from({length: STEPS + 1}, (_, i) => ({...make(i / STEPS), offset: i / STEPS}));
    const shown = mass => [...svg.querySelectorAll("[data-key]")].find(element => element.getAttribute("data-key") === mass.key);
    // The masses that grow are hidden while they come: what flows draws them, and ends where they lie.
    const hidden = new Set();
    for (const f of flows) {
        const mass = byKey.get(f.mass);
        if (!mass || hidden.has(mass.key) || !f.grows) continue;
        hidden.add(mass.key);
        const element = shown(mass);
        if (element) animate(element, [{opacity: 0}, {opacity: 0}]);
    }
    const left = new Set();
    for (const f of flows) {
        const mass = byKey.get(f.mass), frame = mass && frameAt(routes, stacked, mass.node);
        if (!frame) continue;
        uses([mass.node, f.left], [f.edge, ...mass.edges]);
        const points = lineOf(f.edge), length = points ? lengthOf(points) : 0;
        const dock = !points ? entryOf(routes, mass.node) : mass.kind === "behind" ? points[0] : points[points.length - 1];
        if (!points) started.entries.push(mass.node);
        const crossing = f.from !== "entry" && points != null;
        const way = !crossing ? {} : {from: f.from === "held" ? [length - PIECE, length] : f.from === "behind" ? [0, PIECE] : [0, 0],
            to: mass.kind === "before" ? [length - PIECE, length] : mass.kind === "behind" ? [0, PIECE] : [length, length], begin: 0.6};
        // The frame left shrinks towards the port the line leaves by: all of it, or the piece a mass behind it held there;
        // into a mass behind it, to that piece, in its colour.
        const shrinks = f.left != null && !left.has(f.left) && points != null;
        if (shrinks) {
            left.add(f.left);
            const was = before.find(m => m.kind === (f.from === "behind" ? "behind" : "round") && m.node === f.left), out = frameAt(routes, stacked, f.left);
            if (out) {
                const whole = f.from === "behind" ? CLING : out.length / 2, rest = f.from === "port" ? CLING : 0;
                const at = out.at(points[0]), path = piece(layer, f.from === "port" ? mass.tone : was?.tone ?? "working", {d: out.d, pathLength: out.length, class: "ff-mass-frame"});
                started.pieces.push(path);
                animate(path, course(u => {
                    const half = rest + (whole - rest) * flowAt(u, way).leaving, dash = dashAround(out.length, at, half);
                    return {opacity: half > 0.5 ? 1 : 0, strokeDasharray: dash.dasharray, strokeDashoffset: `${dash.dashoffset}`};
                }));
            }
        }
        // The mass along the line, head first, and the drops behind its tail.
        if (crossing) {
            const tone = mass.kind === "round" ? "working" : mass.tone;
            const body = piece(layer, tone, {d: pathOf(points), pathLength: length, class: "ff-mass-piece"});
            started.pieces.push(body);
            animate(body, course(u => {
                const {head, tail} = flowAt(u, way);
                return {opacity: head - tail > 0.5 ? 1 : 0, strokeDasharray: `${Math.max(0, head - tail)} ${length + 200}`, strokeDashoffset: `${-tail}`};
            }));
            if (f.from === "line" || f.from === "behind") for (const [behind, width] of DROPS) {
                const drop = piece(layer, tone, {d: pathOf(points), pathLength: length, class: "ff-flow-drop", "stroke-width": width});
                started.pieces.push(drop);
                animate(drop, course(u => {
                    const {tail} = flowAt(u, way);
                    return {opacity: u > 0.04 && u < 0.97 && tail - behind >= 2 ? 1 : 0, strokeDasharray: `0.01 ${length + 200}`, strokeDashoffset: `${-(tail - behind)}`};
                }));
            }
        }
        // The frame reached grows from where the line docks, both ways round: all round a block, or as much as a mass
        // before or behind it holds. A mass that was there before already has its frame, and one behind a block whose
        // frame drew together to it has it from there.
        if (f.grows && dock && !(f.from === "port" && shrinks)) {
            const at = frame.at(dock), whole = mass.kind === "round" ? frame.length / 2 : CLING, from = f.from === "held" ? CLING : 0;
            const path = piece(layer, mass.tone, {d: frame.d, pathLength: frame.length, class: "ff-mass-frame"});
            started.pieces.push(path);
            animate(path, course(u => {
                const half = from + (whole - from) * flowAt(u, {...way, begin: crossing ? 0.6 : 0}).grown;
                const dash = dashAround(frame.length, at, half);
                return {opacity: half > 0.5 ? 1 : 0, strokeDasharray: dash.dasharray, strokeDashoffset: `${dash.dashoffset}`};
            }));
        }
    }
    // A mass gone that nothing flows out of fades where it was.
    for (const key of fades) {
        const was = before.find(m => m.key === key);
        const shapes = was && shapesOf(was, routes, stacked);
        if (!shapes) continue;
        uses([was.node], was.edges);
        for (const frame of shapes.frames) {
            const path = piece(layer, was.tone, {d: frame.d, class: "ff-mass-frame", ...(frame.length == null ? {}
                : {pathLength: frame.length, "stroke-dasharray": `${2 * CLING} ${frame.length - 2 * CLING}`, "stroke-dashoffset": -frame.from})});
            started.pieces.push(path);
            animate(path, [{opacity: 1}, {opacity: 0}], FADE);
        }
        for (const d of shapes.pieces) {
            const path = piece(layer, was.tone, {d, class: "ff-mass-piece"});
            started.pieces.push(path);
            animate(path, [{opacity: 1}, {opacity: 0}], FADE);
        }
        started.time = Math.max(started.time, FADE);
    }
    for (const animation of started.animations) animation.currentTime = passed;
    return started;
}

// Where what a flow is drawn along lies, as text that changes when any of it does: its blocks and lines, and the inputs
// its frames grow from (an input moves along the side of its block with the block before it).
const placesAt = (routes, {nodes, edges, entries}) => placesOf(routes, nodes, edges) + JSON.stringify(entries.map(node => entryOf(routes, node)));

// Takes away what a flow started: its animations end where they stand, which leaves the masses now, and its elements go.
function stop(started) {
    if (!started) return;
    clearTimeout(started.timer);
    for (const animation of started.animations) animation.cancel();
    for (const element of started.pieces) element.parentNode?.remove();
}

// How large the drop a token is while it is held: the radius of a circle, as thick as a mass on a line and a little more.
const DROP = 12;

// The filter of a layer of masses (massLook): the pieces of a mass merge into one shape (a blur with a threshold),
// which is as opaque as the look says as a whole, so that where a piece of a line and a frame overlap it is
// not darker; under it, its glow, the same shapes blurred wider and fainter, in their colours. One filter for all of it,
// so that whatever lies in the layer, a flow too, merges, shows through and glows alike, and whatever leaves it leaves
// no glow behind. It is the CSS filter of the SVG of the layer (Layer), and so draws over its box, in its own
// coordinates: a filter on a group inside the SVG would leave glow behind (see the top of this file).
const Merge = ({id, width, height}) => html`<filter id=${id} filterUnits="userSpaceOnUse" x="0" y="0" width=${width} height=${height} colorInterpolationFilters="sRGB">
    <feGaussianBlur in="SourceGraphic" stdDeviation=${3 + 6 * massLook.glow} result="spread"/>
    <feComponentTransfer in="spread" result="glow"><feFuncA type="linear" slope=${Math.min(1, 1.1 * massLook.glow)}/></feComponentTransfer>
    <feGaussianBlur in="SourceGraphic" stdDeviation="3" result="soft"/>
    <feColorMatrix in="soft" type="matrix" values="1 0 0 0 0  0 1 0 0 0  0 0 1 0 0  0 0 0 19 -7.5" result="whole"/>
    <feComponentTransfer in="whole" result="mass"><feFuncA type="linear" slope=${massLook.opacity}/></feComponentTransfer>
    <feMerge><feMergeNode in="glow"/><feMergeNode in="mass"/></feMerge></filter>`;

// An SVG of masses over the region of a board, what it holds in the coordinates of the board. merged: whether that
// merges and glows, by its filter (Merge) as the CSS filter of the SVG itself; a mass dragged lies in one without it,
// whose threshold would leave nothing of a mass drawn faint. Its own coordinates begin where it does (viewBox 0 0), and
// the board is moved into place inside it: WebKit reads the region of a CSS filter on an SVG in the coordinates of its
// viewBox, Chromium in those of the element, and from the same origin both are the same. A filter on an element round
// the SVG is no way out: WebKit draws what it filters there shifted by where the board begins.
const Layer = ({id, region, className, svg, merged = true, children}) => {
    const {left, top, width, height} = region;
    return html`<svg ref=${svg} className=${className} aria-hidden="true" viewBox=${`0 0 ${width} ${height}`} width=${width} height=${height}
        style=${{left, top, filter: merged ? `url(#${id})` : undefined}}>${merged && html`<defs><${Merge} id=${id} width=${width} height=${height}/></defs>`}
        <g transform=${`translate(${-left} ${-top})`}>${children}</g></svg>`;
};

// The masses of a board over its lines and blocks. masses: as massesOf gives them; routes: those of the board
// (routesOf); stacked: whether a block is a subflow shown as one block; id: what tells the filters of this board from
// those of the other; board: what the board shows the masses of (the run, whether it is a preview, the subflow), null
// for none: the masses of a board that shows something else than before do not flow, nor do those of a still board (a
// preview, where nothing runs). holding: while a token is dragged on this board, {at, near, tone, reach}: what is held is a drop of its colour
// (tone) at the pointer (at, in the coordinates of the board), and the point it would be put at reaches out for it with
// the mass a token there would be (reach, as massesOf gives it as held, null for none), the more the nearer the pointer
// is (near, 0 to 1), from a quarter of it to all of it. Both follow the pointer and nothing else: nothing eases or
// settles, with reduced motion too. They lie in a layer of the viewport of their own, over the masses and the blocks and
// under the counts, counters and points, so that the point meant shows, with a filter of its own, so that the drop and
// what reaches out for it merge as they meet.
export function Masses({masses, routes, stacked, id, board = null, still = false, holding = null}) {
    const svg = useRef(null), layer = useRef(null), seen = useRef({board: null, signature: null, masses: null}), running = useRef(null);
    // While masses gone fade, the layer stays, also with no mass left.
    const [fading, setFading] = useState(false);
    const signature = masses.map(mass => mass.key + "=" + mass.tone + ":" + mass.came.map(came => came.key).join(",")).join(";");
    // Stops the flow that runs, which leaves the masses of now.
    const halt = () => {
        stop(running.current);
        running.current = null;
        setFading(false);
    };
    // Starts the flow of a change (plan, from the masses before), or draws the one that runs (was) again along the places
    // of now: the same flow and time, from the time it has run, to the same end. One whose time is over is not drawn
    // again: it stops, so that a block that goes on changing cannot keep it.
    const run = (plan, before, was = null) => {
        const now = globalThis.performance.now(), {passed, left} = was ? flowSince(was.start, was.time, now) : {passed: 0, left: null};
        if (left === 0) return halt();
        stop(was);
        const started = flow(plan, {svg: svg.current, layer: layer.current, masses, routes, stacked, before, time: was?.time, passed});
        Object.assign(started, {plan, before, start: was?.start ?? now, places: placesAt(routes, started)});
        running.current = started;
        // The end is kept by a timer, not by the animations: a page that draws no frames ends no animation.
        started.timer = setTimeout(() => {
            stop(started);
            if (running.current === started) running.current = null;
            setFading(false);
        }, (left ?? started.time) + 60);
    };
    useLayoutEffect(() => {
        const last = seen.current;
        if (last.board === board && last.signature === signature) {
            // A flow is drawn along the blocks and lines as they are: when one of them changes while it runs (the card it
            // reaches gets its state, a line another way), it goes on along them as they are now.
            const was = running.current;
            if (was && placesAt(routes, was) !== was.places) run(was.plan, was.before, was);
            return;
        }
        stop(running.current);
        running.current = null;
        seen.current = {board, signature, masses};
        const plan = board == null || last.board !== board || still || !svg.current || !layer.current || !moving() ? null : flowsOf(last.masses, masses);
        if (fading !== (plan?.fades.length > 0)) setFading(plan?.fades.length > 0);
        if (!plan || plan.flows.length === 0 && plan.fades.length === 0) return;
        run(plan, last.masses);
    });
    // What a flow started goes with the board, and stops when the page is no more seen or motion is reduced.
    useLayoutEffect(() => () => stop(running.current), []);
    useEffect(() => {
        const check = () => { if (running.current && !moving()) halt(); };
        const reduced = globalThis.matchMedia?.(REDUCED);
        globalThis.document?.addEventListener("visibilitychange", check);
        reduced?.addEventListener?.("change", check);
        return () => {
            globalThis.document?.removeEventListener("visibilitychange", check);
            reduced?.removeEventListener?.("change", check);
        };
    }, []);
    const drawn = masses.map(mass => ({mass, shapes: shapesOf(mass, routes, stacked)})).filter(m => m.shapes);
    const reach = holding?.reach ? {mass: holding.reach, shapes: shapesOf(holding.reach, routes, stacked, 0.25 + 0.75 * holding.near)} : null;
    if (drawn.length === 0 && !holding && !fading && !(seen.current.masses?.length > 0 && board != null)) return null;
    const extent = extentOf(routes);
    if (!extent) return null;
    // The drop is drawn wherever the pointer takes it, also beyond the lines and cards of the board, with room for its glow.
    const [hx, hy] = holding?.at ?? [], room = holding ? DROP + 24 : 0;
    const left = holding ? Math.min(extent.left, hx - room) : extent.left, top = holding ? Math.min(extent.top, hy - room) : extent.top;
    const region = {left, top, width: holding ? Math.max(extent.left + extent.width, hx + room) - left : extent.width,
        height: holding ? Math.max(extent.top + extent.height, hy + room) - top : extent.height};
    return html`<${EdgeLabelRenderer}>
        <${Layer} svg=${svg} id=${id} region=${region} className="ff-masses">${drawn.filter(({mass}) => !mass.dragged).map(Mass)}<g ref=${layer} className="ff-flows"></g><//>
        ${drawn.some(({mass}) => mass.dragged) && html`<${Layer} id=${id + "-dragged"} region=${region} className="ff-masses" merged=${false}>${drawn.filter(({mass}) => mass.dragged).map(Mass)}<//>`}
        ${holding && html`<${ViewportPortal}><${Layer} id=${id + "-held"} region=${region} className="ff-masses ff-masses-held">
            ${reach?.shapes && html`<g data-reach=${holding.reach.kind}>${Mass(reach)}</g>`}
            <g className=${"ff-mass ff-mass-drop ff-mass-" + holding.tone}><circle cx=${hx} cy=${hy} r=${DROP}/></g><//><//>`}
        ${drawn.filter(({mass}) => mass.kind === "round" && mass.tone === "working").map(({mass}) => {
            const rect = routes.rects[mass.node], grown = stacked(mass.node) ? STACK : 0, out = BREATH;
            return html`<span key=${"b" + mass.key} className="ff-mass-breath ff-mass-working" aria-hidden="true" style=${{width: rect.w + grown + 2 * out,
                height: rect.h + grown + 2 * out, borderRadius: 13 + out, transform: `translate(${rect.x - out}px, ${rect.y - out}px)`}}></span>`;
        })}
        ${drawn.filter(({mass}) => mass.count > 1).map(({mass, shapes}) => html`<span key=${mass.key} className=${"ff-mass-count ff-mass-" + mass.tone} aria-hidden="true"
            style=${{transform: `translate(-50%, -50%) translate(${shapes.badge[0]}px, ${shapes.badge[1]}px)`}}>${mass.count}</span>`)}
        ${drawn.filter(({mass}) => mass.tone === "paused").map(({mass, shapes}) => html`<span key=${"p" + mass.key} className="ff-mass-pause ff-mass-paused" aria-hidden="true"
            data-mass=${mass.kind} style=${{transform: `translate(-50%, -50%) translate(${shapes.badge[0] - (mass.count > 1 ? 22 : 0)}px, ${shapes.badge[1]}px)`}}><i></i><i></i></span>`)}<//>`;
}
