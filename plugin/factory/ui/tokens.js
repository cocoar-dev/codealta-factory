// The tokens of a run on a board: where each lies, as a mass, and what it says. Where the tokens are is not worked out
// here: a run says it (run.tokens), and whatever else gives tokens of the same form, as a preview of continuing a run
// does, is drawn the same way.
import {t} from "./i18n.js";
import {edgeKey, START} from "./graph.js";
import {placeOf} from "./runs.js";

// What tells one token from another: the block it is at, the round it belongs to, and the connection it came by.
export const tokenKey = token => `${token.at}#${token.round}|${token.from ?? ""}.${token.port ?? ""}`;

// The tokens that are new since the board last showed tokens of the same run: their keys. None when the board shows
// them first, so that opening a run makes nothing flow. before: the keys shown then, null for none; now: the keys shown now.
export function newTokens(before, now) {
    if (before == null) return new Set();
    const seen = new Set(before);
    return new Set(now.filter(key => !seen.has(key)));
}

// The blocks a run stands at, which a board that follows it shows: the block of each token, and for a token a pause holds
// also the block it left, at whose port its mass lies; each once, in the order of the tokens.
export const standsAt = tokens => [...new Set((tokens ?? []).flatMap(token => token.state === "paused" && token.from != null ? [token.from, token.at] : [token.at]))];

// The board's connection a token came by, by its key: prefix, the board shows the subflow of this prefix ("gates."),
// "" the workflow, whose tokens are those inside; one that came from outside came in at its start. Null for a token
// that nothing led to its block.
export function tokenLine(token, prefix = "") {
    const inside = id => id != null && id.startsWith(prefix);
    if (token.from == null || !inside(token.at)) return null;
    const at = token.at.slice(prefix.length);
    return inside(token.from) ? edgeKey({from: token.from.slice(prefix.length), port: token.port, to: at}) : edgeKey({from: START, port: "next", to: at});
}

// Where each token of a board is: the block shown it is at (node), and the connection shown it came by (edge: its key),
// null where none shown led it there. prefix: as for tokenLine. A token in a collapsed subflow is at that subflow's block.
// drawn: the definition shown; merged: for each connection shown, the keys of the connections of the run it stands
// for (viewOf).
export function tokenPlaces(tokens, drawn, merged, prefix = "") {
    const shownAs = id => drawn.blocks.find(b => b.members?.includes(id))?.id ?? id;
    return tokens.filter(token => token.at.startsWith(prefix)).map(token => {
        const key = tokenLine(token, prefix);
        const edge = key == null ? null : Object.keys(merged).find(shown => merged[shown].includes(key)) ?? null;
        return {token, node: shownAs(token.at.slice(prefix.length)), edge};
    });
}

// The states of tokens, the most urgent first: the colour of a mass of several is that of the most urgent of them.
const URGENCY = ["stopped", "waiting", "working", "paused", "held"];

// The masses of a board: what is drawn of its tokens, one shape for all tokens drawn at one spot, and what the blocks
// tokens arrive at say of them. kind: round, all round the block node, as a token there works, waits for a person or
// stands still in a run, also one held there by no connection shown; before, at the end of the connections shown
// (edges) and holding the block where they dock, as a token held for other branches, whose place is the end of the
// connection it came by, and in a preview a token before a block, on all the connections the service names for its
// place, or holding the entry of its block when none of them is shown (edges empty); behind, at the port of the block
// node and on the beginning of connections shown of that port: in a run a token a pause holds, at the port it left by,
// on the connection it came by (round its block where that is not shown, as out of a block inside a collapsed subflow),
// and in a preview a token put there, on every connection of that port. In a preview nothing is round its block:
// nothing runs yet. A token put behind a block lies at its port only where a connection shown has the point of that
// place (points, as pointsOf gives them); where the board has the block and not that port, as inside a collapsed
// subflow, it lies where the service says it is; where the board has not the block, it is not drawn. Either way the
// block shown it arrives at tells of it (arrivals: {node, text}).
// Several places of a request drawn at one spot are one mass, which no place is grabbed by on that board; tokens held on
// two connections into one block are two masses. Masses round a block come last, so that their frame is whole and of
// one colour. tone: the state of the most urgent of its tokens, stopped where the service refuses one of its places;
// count: how many places lie there, a token no place names counting each; texts: what its tokens say; place: the place
// of the request it is grabbed by while tokens are moved (moving), null where none is; came: each of its tokens, by its
// key, with its state, the connection shown it came by (edge) and the block that connection leaves (from), each null
// where none is shown. tokens: all of the run, also those
// of other boards; drawn, merged, prefix: as for tokenPlaces. preview: the tokens are of a preview of continuing a run;
// definition: the workflow whose labels name the blocks; blocks: those of the workflow the preview read, which name its
// places; refused: the places the service refuses; dragged: the place of the token dragged now. holding: while a token is
// dragged on this board, {from, to, edge}: the place it was taken from, the place of the point it would be put at now
// (pointMeant), null for none, and the connection that point lies on. Then held says what is drawn of it: {tone, reach}, tone the colour of what is held, that of
// the tokens of its place, red where the service refuses it; reach, the mass a token put at the point would be on this
// board (kind, node, edges): before a block at the end of the connection of the point meant, where the pointer puts it;
// behind a block at its port and on every connection of that port, as a token the service put there; red where the
// service refuses that place and in the colour of what is held elsewhere; null where the board has no connection with
// that point.
export function massesOf(tokens, drawn, merged, prefix = "", {preview = false, definition = null, blocks = null, points = {}, refused = [], moving = false, dragged = null, holding = null} = {}) {
    const labelOf = id => blocks?.find(b => b.id === id)?.label?.trim() || id;
    const exitOf = token => preview && token.place ? placeOf(token.place, blocks) : null;
    // The port of the board a place behind a block lies at: the connection shown with its point, and those beside it.
    const portOf = place => {
        const key = Object.keys(points).find(key => points[key]?.start === place);
        const shown = key && drawn.connections.find(c => edgeKey(c) === key);
        return shown ? {node: shown.from, edges: drawn.connections.filter(c => c.from === shown.from && c.port === shown.port).map(edgeKey)} : null;
    };
    const arrivals = [], placed = [], rest = [];
    const arrives = (token, exit) => {
        const at = tokenPlaces([token], drawn, merged, prefix)[0];
        const text = t("The token put behind {block}, at {port}, arrives here.", {block: labelOf(exit.block), port: exit.port});
        if (at && !arrivals.some(a => a.node === at.node && a.text === text)) arrivals.push({node: at.node, text});
    };
    for (const token of tokens) {
        const exit = exitOf(token);
        const port = exit?.port != null && exit.block.startsWith(prefix) ? portOf(token.place) : null;
        if (port) placed.push({token, kind: "behind", node: port.node, edges: port.edges, place: token.place, came: {key: tokenKey(token), state: token.state, edge: null, from: null}});
        if (port || exit?.port != null && !exit.block.startsWith(prefix)) arrives(token, exit);
        else rest.push(token);
    }
    for (const {token, node, edge} of tokenPlaces(rest, drawn, merged, prefix)) {
        const line = edge ? drawn.connections.find(c => edgeKey(c) === edge) : null;
        const kind = preview || token.state === "held" && edge ? "before" : token.state === "paused" && line ? "behind" : "round";
        placed.push({token, kind, node: kind === "behind" ? line.from : node, edges: kind !== "round" && edge ? [edge] : [], place: token.place ?? null,
            came: {key: tokenKey(token), state: token.state, edge, from: line?.from ?? null}});
    }
    // First what each place of a request is, on all its connections, and each token no place names; then those drawn at one
    // spot together.
    const units = new Map();
    for (const {token, place, edges, came, ...at} of placed) {
        const key = place ?? at.kind + ":" + at.node + ":" + edges.join(",") + ":" + tokenKey(token);
        const unit = units.get(key) ?? units.set(key, {...at, place, edges: [], tokens: [], came: []}).get(key);
        unit.tokens.push(token);
        unit.came.push(came);
        for (const edge of edges) if (!unit.edges.includes(edge)) unit.edges.push(edge);
    }
    const spots = new Map();
    for (const unit of units.values()) {
        const key = unit.kind + ":" + unit.node + ":" + [...unit.edges].sort().join(",");
        (spots.get(key) ?? spots.set(key, []).get(key)).push(unit);
    }
    const hint = t("Drag it to a point to move it, or click it to take it away.");
    const masses = [...spots].map(([key, here]) => {
        const tokens = here.flatMap(unit => unit.tokens), places = [...new Set(here.map(unit => unit.place).filter(place => place != null))];
        const texts = [...new Set(here.flatMap(unit => unit.kind === "behind" && unit.place != null
            ? [t("The token lies behind {block}, at {port}; the new run crosses to {blocks}.", {block: labelOf(placeOf(unit.place, blocks).block),
                port: placeOf(unit.place, blocks).port, blocks: [...new Set(unit.tokens.map(token => labelOf(token.at)))].join(", ")})]
            : unit.tokens.map(token => tokenText(token, definition, preview))))];
        const grabbed = moving && places.length === 1 ? places[0] : null;
        if (grabbed) texts[texts.length - 1] += " · " + hint;
        else if (moving && places.length > 1) texts.push(t("Several tokens lie here: open the subflow to move one of them."));
        const faulty = places.some(place => refused.includes(place));
        return {kind: here[0].kind, node: here[0].node, edges: here[0].edges, key, faulty, came: here.flatMap(unit => unit.came),
            tone: faulty ? "stopped" : URGENCY.find(state => tokens.some(token => token.state === state)) ?? "held",
            count: here.reduce((sum, unit) => sum + (unit.place != null ? 1 : unit.tokens.length), 0), texts, place: grabbed, dragged: grabbed != null && grabbed === dragged};
    });
    return {masses: [...masses.filter(mass => mass.kind !== "round"), ...masses.filter(mass => mass.kind === "round")], arrivals,
        held: holding && heldOf(holding, tokens, drawn, points, refused, portOf)};
}

// What is drawn of a token held while it is dragged (see massesOf, holding): the place of a point is before a block where
// it ends connections shown, as pointsOf names their ends, and the mass lies at the end of the one meant (edge), or of
// the first where none is named; behind one where portOf finds its port.
function heldOf({from, to, edge = null}, tokens, drawn, points, refused, portOf) {
    const toneAt = place => refused.includes(place) ? "stopped" : URGENCY.find(state => tokens.some(token => token.place === place && token.state === state)) ?? "working";
    const tone = toneAt(from);
    const ends = to == null ? [] : drawn.connections.filter(c => points[edgeKey(c)]?.end === to);
    const port = to != null && ends.length === 0 ? portOf(to) : null;
    const end = ends.find(c => edgeKey(c) === edge) ?? ends[0];
    const at = end ? {kind: "before", node: end.to, edges: [edgeKey(end)]} : port ? {kind: "behind", ...port} : null;
    return {tone, reach: at && {...at, key: "reach:" + to, tone: refused.includes(to) ? "stopped" : tone, place: null, dragged: false, texts: [], count: 1, came: []}};
}

// The point a pointer means while a token is dragged: the point right under it (under, {name, edge}), else the nearest of
// the points within reach of it, by the distance on the screen, the first of them at the same distance: {name, edge,
// near}, its place, the connection it lies on, and how near the pointer is, from 0 at the reach to 1 right on it. points:
// {name, edge, x, y} each, where its centre is; at: where the pointer is,
// [x, y], on the same screen; covers: the boxes {left, top, right, bottom} of what is drawn over the points without taking
// the pointer, as the hint under the board: a point whose centre lies under one is not seen and not meant, nor is the
// point under the pointer while the pointer is over one. Null when none is meant.
export function pointMeant(points, [x, y], reach, {under = null, covers = []} = {}) {
    const covered = ([px, py]) => covers.some(box => px >= box.left && px <= box.right && py >= box.top && py <= box.bottom);
    if (under != null && !covered([x, y])) return {name: under.name, edge: under.edge ?? null, near: 1};
    let best = null;
    for (const point of points) {
        const distance = Math.hypot(point.x - x, point.y - y);
        if (distance <= reach && !covered([point.x, point.y]) && (best == null || distance < best.distance)) best = {name: point.name, edge: point.edge ?? null, distance};
    }
    return best && {name: best.name, edge: best.edge, near: reach > 0 ? 1 - best.distance / reach : 1};
}

// What flows when the masses of a board change, from those it showed before to those it shows now: the board draws
// the masses now at once, and a flow only shows how they got there. Each flow is one way into a mass now (mass: its
// key): along a connection shown (edge), from the start of the line (line), from the piece at its end where a token was
// held for other branches and its block now begins (held), from the piece at its start where a pause held a token and
// the run goes on (behind), or, with no connection shown, from the entry of the block (entry); into a mass a pause holds
// behind a block, the frame of that block draws together to its port and the mass reaches out on the line (port);
// left: the block that line leaves when a mass was round it and is no more, whose frame the mass leaves, or behind it,
// whose piece of the frame at the port goes; grows: the mass is new, and its frame grows from where the connection
// docks, or from the entry. A mass that was there
// before takes in what is new in it: the tokens that came by a line and were not on the board before (newTokens). A
// new mass takes in all its tokens, and the masses held before its block that are gone. A mass round a block none of
// whose tokens begins there (works, or waits for a person) flows nowhere: its tokens stand still, as when a run is
// cancelled and its held tokens are stopped round their block, and it appears where it is, taking in the masses held
// before it without a fade. A port with several connections is a flow along each, all leaving the same block. fades:
// the keys of the masses gone that nothing flows out of, as at the end of a run or a token that went on into another
// board. before: the masses the board showed last, null when it shows these first: nothing flows then.
export function flowsOf(before, now) {
    if (before == null) return {flows: [], fades: []};
    const keysOf = masses => masses.flatMap(mass => mass.came.map(came => came.key));
    const fresh = newTokens(keysOf(before), keysOf(now));
    const was = new Set(before.map(mass => mass.key)), is = new Set(now.map(mass => mass.key));
    const gone = before.filter(mass => !is.has(mass.key)), roundNow = new Set(now.filter(mass => mass.kind === "round").map(mass => mass.node));
    const used = new Set(), flows = [];
    // The mass round the block a line leaves, when there was one and it is gone: the mass leaves it.
    const leaving = node => {
        const round = gone.find(mass => mass.kind === "round" && mass.node === node);
        if (!round || roundNow.has(node)) return null;
        used.add(round.key);
        return node;
    };
    // The mass behind a block a pause held on a line, when it is gone: what goes on along that line comes out of it.
    const behind = edge => {
        const mass = gone.find(m => m.kind === "behind" && m.edges.includes(edge) && !used.has(m.key));
        if (mass) used.add(mass.key);
        return mass;
    };
    for (const mass of now) {
        const grows = !was.has(mass.key), into = [];
        if (mass.kind === "behind") {
            for (const came of mass.came) if (came.edge != null && came.from != null && (grows || fresh.has(came.key)))
                into.push({mass: mass.key, edge: came.edge, from: "port", left: leaving(came.from), grows});
            flows.push(...into);
            continue;
        }
        const held = mass.kind === "round" && grows ? gone.filter(m => m.kind === "before" && m.node === mass.node) : [];
        if (mass.kind === "round" && !mass.came.some(came => came.state === "working" || came.state === "waiting")) {
            for (const m of held) used.add(m.key);
            continue;
        }
        for (const m of held) {
            used.add(m.key);
            for (const edge of m.edges) into.push({mass: mass.key, edge, from: "held", left: null, grows});
        }
        const lines = new Map();
        for (const came of mass.came) {
            if (came.edge != null && (grows || fresh.has(came.key)) && !held.some(m => m.edges.includes(came.edge))) lines.set(came.edge, came.from);
        }
        for (const [edge, from] of lines) {
            const out = behind(edge);
            into.push(out ? {mass: mass.key, edge, from: "behind", left: out.node, grows} : {mass: mass.key, edge, from: "line", left: from == null ? null : leaving(from), grows});
        }
        if (grows && into.length === 0) into.push({mass: mass.key, edge: null, from: "entry", left: null, grows});
        flows.push(...into);
    }
    return {flows, fades: gone.filter(mass => !used.has(mass.key)).map(mass => mass.key)};
}

// What a change of the tokens of a run says to a screen reader: the tokens that came to rest where a person is needed,
// where the run stands still or where its pause holds them, as they were not before; not every step of a run that works, and nothing when the board
// shows the run first. before: the tokens shown then, null for none.
export function announcement(before, now, definition) {
    if (before == null) return "";
    const was = new Set(before.map(token => tokenKey(token) + "|" + token.state));
    return now.filter(token => ["waiting", "stopped", "paused"].includes(token.state) && !was.has(tokenKey(token) + "|" + token.state))
        .map(token => tokenText(token, definition)).join(". ");
}

// What a token says, as its tooltip and its name for a screen reader, with its round after the first. definition: the
// workflow of the run, whose labels name the blocks; preview: the token is one of a preview of continuing a run, where
// nothing runs yet, and says what a new run would do there, whether or not one takes over.
export function tokenText(token, definition, preview = false) {
    const name = id => definition?.blocks.find(b => b.id === id)?.label?.trim() || id;
    const block = name(token.at);
    if (preview) {
        const would = token.state === "working" ? t("A new run would go on at {block}: it would work", {block})
            : token.state === "waiting" ? t("A new run would go on at {block}: it would wait for you", {block})
            : token.state === "held" ? t("Came from {from}: would wait at {block} for the other branches", {from: name(token.from), block})
            : t("A new run would stand still at {block}", {block});
        return token.round > 0 ? would + " · " + t("Round {round}", {round: token.round + 1}) : would;
    }
    const said = token.state === "working" ? t("{block} works", {block})
        : token.state === "waiting" ? definition?.blocks.find(b => b.id === token.at)?.type === "wait"
            ? t("{block} waits for your decision", {block}) : t("{block} asks and waits for your answer", {block})
        : token.state === "held" ? t("Came from {from}: waits at {block} for the other branches", {from: name(token.from), block})
        : token.state === "paused" ? token.from != null ? t("Paused: left {from} by {port}; {block} begins when the run goes on", {from: name(token.from), port: token.port, block})
            : t("Paused: {block} begins when the run goes on", {block})
        : t("The run stands still at {block}", {block});
    return token.round > 0 ? said + " · " + t("Round {round}", {round: token.round + 1}) : said;
}

// A line as its pieces: each from a point to the next, with its length.
const piecesOf = points => points.slice(1).map((to, i) => ({from: points[i], to, length: Math.hypot(to[0] - points[i][0], to[1] - points[i][1])}));
const along = (piece, distance) => {
    const share = piece.length ? distance / piece.length : 0;
    return [piece.from[0] + (piece.to[0] - piece.from[0]) * share, piece.from[1] + (piece.to[1] - piece.from[1]) * share];
};

// Where a point sits on a line back from its end, as the point before a block does, clear of its arrow; at its start
// when the line is shorter.
export function pointBefore(points, back) {
    const pieces = piecesOf(points);
    let left = Math.max(0, pieces.reduce((sum, p) => sum + p.length, 0) - back);
    for (const piece of pieces) {
        if (left <= piece.length) return along(piece, left);
        left -= piece.length;
    }
    return points[0];
}

// Where a share of a line lies from its start, by its length, and further along by more: where its counters stand.
export const pointAlong = (points, share, more = 0) => {
    const total = piecesOf(points).reduce((sum, p) => sum + p.length, 0);
    return pointBefore(points, Math.max(0, total * (1 - share) - more));
};
