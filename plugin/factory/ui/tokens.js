// The tokens of a run on a board: where each is drawn, what it says, and which arrived since the board showed them
// last. Where the tokens are is not worked out here: a run says it (run.tokens), and whatever else gives tokens of the
// same form, as a preview of continuing a run would, is drawn the same way.
import {t} from "./i18n.js";
import {edgeKey, START} from "./graph.js";

// What tells one token from another: the block it is at, the round it belongs to, and the connection it came by.
export const tokenKey = token => `${token.at}#${token.round}|${token.from ?? ""}.${token.port ?? ""}`;

// The tokens that are new since the board last showed tokens of the same run: their keys. None when the board shows
// them first, so that opening a run replays no ride. before: the keys shown then, null for none.
export function arrivals(before, now) {
    if (before == null) return new Set();
    const seen = new Set(before);
    return new Set(now.map(tokenKey).filter(key => !seen.has(key)));
}

// The board's connection a token came by, by its key: prefix, the board shows the subflow of this prefix ("gates."),
// "" the workflow, whose tokens are those inside; one that came from outside came in at its start. Null for a token
// that nothing led to its block.
export function tokenLine(token, prefix = "") {
    const inside = id => id != null && id.startsWith(prefix);
    if (token.from == null || !inside(token.at)) return null;
    const at = token.at.slice(prefix.length);
    return inside(token.from) ? edgeKey({from: token.from.slice(prefix.length), port: token.port, to: at}) : edgeKey({from: START, port: "next", to: at});
}

// Where each token of a board is drawn: on the connection shown that it came by (edge: its key), else at the input
// side of the block shown (node). prefix: as for tokenLine. A token in a collapsed subflow is at that subflow's block.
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

// What a change of the tokens of a run says to a screen reader: the tokens that came to rest where a person is needed
// or where the run stands still, as they were not before; not every step of a run that works, and nothing when the board
// shows the run first. before: the tokens shown then, null for none.
export function announcement(before, now, definition) {
    if (before == null) return "";
    const was = new Set(before.map(token => tokenKey(token) + "|" + token.state));
    return now.filter(token => (token.state === "waiting" || token.state === "stopped") && !was.has(tokenKey(token) + "|" + token.state))
        .map(token => tokenText(token, definition)).join(". ");
}

// What a token says, as its tooltip and its name for a screen reader, with its round after the first. definition: the
// workflow of the run, whose labels name the blocks; preview: the token is one of a preview of continuing a run, where
// nothing runs yet, and says what the new run would do there.
export function tokenText(token, definition, preview = false) {
    const name = id => definition?.blocks.find(b => b.id === id)?.label?.trim() || id;
    const block = name(token.at);
    if (preview) {
        const would = token.state === "working" ? t("The new run would go on at {block}: it would work", {block})
            : token.state === "waiting" ? t("The new run would go on at {block}: it would wait for you", {block})
            : token.state === "held" ? t("Came from {from}: would wait at {block} for the other branches", {from: name(token.from), block})
            : t("The new run would stand still at {block}", {block});
        return token.round > 0 ? would + " · " + t("Round {round}", {round: token.round + 1}) : would;
    }
    const said = token.state === "working" ? t("{block} works", {block})
        : token.state === "waiting" ? definition?.blocks.find(b => b.id === token.at)?.type === "wait"
            ? t("{block} waits for your decision", {block}) : t("{block} asks and waits for your answer", {block})
        : token.state === "held" ? t("Came from {from}: waits at {block} for the other branches", {from: name(token.from), block})
        : t("The run stands still at {block}", {block});
    return token.round > 0 ? said + " · " + t("Round {round}", {round: token.round + 1}) : said;
}

// A line as its pieces: each from a point to the next, with its length.
const piecesOf = points => points.slice(1).map((to, i) => ({from: points[i], to, length: Math.hypot(to[0] - points[i][0], to[1] - points[i][1])}));
const along = (piece, distance) => {
    const share = piece.length ? distance / piece.length : 0;
    return [piece.from[0] + (piece.to[0] - piece.from[0]) * share, piece.from[1] + (piece.to[1] - piece.from[1]) * share];
};

// Where a token sits on a line: back from its end, before its arrow; at its start when the line is shorter.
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

// The ride of a token along a line to where it sits (pointBefore), as keyframes of a move that ends at its place:
// one at the start of the line and at each corner on the way, timed by the length covered.
export function rideOf(points, back) {
    const [x, y] = pointBefore(points, back);
    const pieces = piecesOf(points);
    const total = Math.max(0, pieces.reduce((sum, p) => sum + p.length, 0) - back);
    const frame = ([px, py], offset) => ({transform: `translate(${px - x}px, ${py - y}px)`, offset});
    if (total === 0) return [frame([x, y], 0), frame([x, y], 1)];
    const frames = [frame(points[0], 0)];
    let covered = 0;
    for (const piece of pieces) {
        if (covered + piece.length >= total) break;
        covered += piece.length;
        frames.push(frame(piece.to, covered / total));
    }
    return [...frames, frame([x, y], 1)];
}
