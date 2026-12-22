import assert from "node:assert/strict";
import {limitsReturns, limitReturns, returnLimit, cardSize, presentation, setSide, automationText, checksParagraph, automationWorkflows, ERROR, canFail, commandOf, repoPlaceholders, repoProblems, handlesOf, outputOf, placeholderValue, addBlock, arrange, briefingOf, checksOf, loopsOf, openPorts, pathOf, placeAfter, problemsOf, tagOf, connect, copyOf, detach, paste, presetPrompt, withPresets, disconnect, edgeKey, emptyWorkflow, extract, incoming, latestBlocks, layoutOf, pointsOf, crosses, portsOf, removeBlock, renameBlock, routesOf, skipPortOf, subflowState, updateBlock, updateWorkflow, validId, viewOf} from "../ui/graph.js";

// An agent block has one port until it is given others; what the workflow says for all agents is left out when it is empty.
const withAgent = addBlock(emptyWorkflow(), "agent");
assert.deepEqual(withAgent.definition.blocks[0], {id: "agent-1", type: "agent", prompt: "", ports: ["next"]});
assert.deepEqual(portsOf("a", {blocks: [{id: "a", type: "agent", prompt: "x"}], connections: []}), ["next"]);
assert.deepEqual(portsOf("agent-1", updateBlock(withAgent.definition, "agent-1", {ports: ["pass", "rework"]})), ["pass", "rework"]);
assert.equal(cardSize({color: "mint"}), undefined);
assert.deepEqual(cardSize({width: 80, height: 15}), {width: 144, height: 60});
const custom = {appearance: {color: "mint", width: 380, height: 180}};
assert.deepEqual(presentation(custom, {width: null, height: null}), {appearance: {color: "mint"}});
assert.deepEqual(presentation({appearance: {icon: "video"}}, {icon: null}), {appearance: null});
let settings = updateWorkflow(emptyWorkflow(), {worktree: true, maxRounds: 0, context: "Ziel ist develop.", defaultModelProfile: "schnell"});
assert.deepEqual([settings.worktree, settings.maxRounds, settings.context, settings.defaultModelProfile], [true, 0, "Ziel ist develop.", "schnell"]);
settings = updateWorkflow(settings, {worktree: false, maxRounds: null, context: "", defaultModelProfile: null});
assert.deepEqual(settings, emptyWorkflow());
settings = updateWorkflow(settings, {questionsOnSource: false});
assert.equal(settings.questionsOnSource, false);
assert.deepEqual(updateWorkflow(settings, {questionsOnSource: null}), emptyWorkflow());

// From format 3 a connection can limit how often it sends work back; without a number of its own it has that of the workflow.
{
    const loop = {version: 3, maxReturns: 4, blocks: [], connections: [{from: "review", port: "rework", to: "work", toSide: "top"}, {from: "work", port: "next", to: "review"}]};
    assert.equal(limitsReturns(loop), true);
    assert.equal(limitsReturns({version: 2}), false);
    assert.equal(emptyWorkflow().version, 4);
    assert.equal(limitsReturns(emptyWorkflow()), true);
    const limited = limitReturns(loop, "review|rework|work", 0);
    assert.deepEqual(limited.connections[0], {from: "review", port: "rework", to: "work", toSide: "top", maxReturns: 0});
    assert.deepEqual([returnLimit(limited, limited.connections[0]), returnLimit(limited, limited.connections[1]), returnLimit({version: 3}, null)], [0, 4, 2]);
    assert.deepEqual(limitReturns(limited, "review|rework|work", null), loop);
}

let {definition, id: review} = addBlock(emptyWorkflow(), "script");
assert.equal(review, "script-1");
assert.deepEqual(definition.blocks[0], {id: "script-1", type: "script", file: "script-1.ts", ports: ["next"]});
let lint, approval, second;
({definition, id: second} = addBlock(definition, "script"));
({definition, id: lint} = addBlock(definition, "command"));
({definition, id: approval} = addBlock(definition, "wait"));
assert.equal(second, "script-2");
assert.deepEqual(portsOf(lint, definition), ["pass", "fail"]);
assert.deepEqual(portsOf(approval, definition), ["approve", "revise"]);
// A new wait block has an agent sum up for the person what the decision is about.
assert.equal(definition.blocks.find(b => b.id === approval).summarize, true);
// A skip always needs a deliberate choice. Adding ports preserves it; removing that port restores Manual,
// never another port (in particular, not the first one, "approve").
{
    const wait = d => d.blocks.find(b => b.id === approval);
    const manual = updateBlock(definition, approval, {prompt: "Check it", tier: "quick", reads: [review], source: "summary"});
    assert.equal(wait(manual).decisionMode, undefined);
    const agent = updateBlock(manual, approval, {decisionMode: "agent", decisionInstructions: "Require passing tests."});
    const skip = updateBlock(agent, approval, {decisionMode: "skip"});
    assert.equal(skipPortOf(wait(skip)), null);
    assert.equal(skipPortOf({...wait(skip), skipPort: "missing"}), null);
    const chosen = updateBlock(skip, approval, {skipPort: "revise"});
    const more = updateBlock(chosen, approval, {ports: ["approve", "revise", "stop"]});
    assert.equal(skipPortOf(wait(more)), "revise");
    assert.deepEqual(handlesOf(approval, chosen), handlesOf(approval, manual));
    const described = updateBlock(more, approval, {portDescriptions: {approve: "Merges it.", stop: "Ends the run."}});
    assert.deepEqual(wait(updateBlock(described, approval, {ports: ["approve", "revise"]})).portDescriptions, {approve: "Merges it."});
    assert.equal(wait(updateBlock(described, approval, {ports: ["revise"]})).portDescriptions, undefined);
    const removed = updateBlock(more, approval, {ports: ["approve"]});
    assert.deepEqual(wait(removed), {...wait(manual), ports: ["approve"], decisionInstructions: "Require passing tests."});
    assert.equal(skipPortOf(wait(chosen)), "revise");
}
assert.deepEqual(portsOf("start", definition), ["next"]);
assert.deepEqual(portsOf("end", definition), []);

// Two connections at the same output stay both: the branches start at once.
definition = connect(definition, "start", "next", review);
definition = connect(definition, "start", "next", second);
definition = connect(definition, "start", "next", second);
assert.deepEqual(definition.connections.map(edgeKey), ["start|next|script-1", "start|next|script-2"]);
definition = connect(definition, review, "next", lint);
definition = connect(definition, second, "next", lint);
assert.equal(incoming(definition, lint), 2);
assert.equal(connect(definition, "end", "next", lint), definition);
assert.equal(connect(definition, lint, "pass", "start"), definition);

// A script of the first stage has the ports its connections name.
const old = {version: 2, blocks: [{id: "a", type: "script", file: "a.ts"}], connections: [{from: "a", port: "yes", to: "end"}, {from: "a", port: "no", to: "end"}]};
assert.deepEqual(portsOf("a", old), ["yes", "no"]);

// Removing a port removes its connections; removing a block removes what touches it.
definition = connect(definition, approval, "revise", review);
definition = updateBlock(definition, approval, {ports: ["approve"]});
assert.ok(!definition.connections.some(c => c.port === "revise"));
definition = updateBlock(definition, lint, {join: "all", command: "pnpm lint"});
assert.equal(definition.blocks.find(b => b.id === lint).join, "all");
definition = updateBlock(definition, lint, {join: null});
assert.ok(!("join" in definition.blocks.find(b => b.id === lint)));

// A new name follows into the connections and the positions.
const renamed = renameBlock(definition, review, "security");
assert.ok(renamed.connections.some(c => edgeKey(c) === "start|next|security"));
assert.ok(renamed.connections.some(c => edgeKey(c) === "security|next|command-1"));
assert.ok(renamed.layout.security && !renamed.layout[review]);
assert.equal(renameBlock(definition, review, second), definition);
assert.equal(renameBlock(definition, review, "end"), definition);
assert.ok(!validId("1x") && !validId("start") && validId("lint_2"));

const without = removeBlock(definition, second);
assert.ok(!without.connections.some(c => c.from === second || c.to === second));
assert.equal(removeBlock(definition, "start"), definition);
assert.equal(disconnect(definition, "start|next|script-1").connections.length, definition.connections.length - 1);

// Without positions a workflow runs in rows of four, and every second row runs right to left like a snake.
const flat = {...definition, layout: undefined};
const layout = arrange(flat);
assert.deepEqual(layout.start, [0, 0]);
assert.notDeepEqual(layout[review], layout[second]);
assert.deepEqual(layoutOf({...flat, layout: {[lint]: [5, 6]}})[lint], [5, 6]);
const chain = {version: 2, blocks: ["a", "b", "c", "d", "e"].map(id => ({id, type: "command", command: "true"})),
    connections: [["start", "next", "a"], ["a", "pass", "b"], ["b", "pass", "c"], ["c", "pass", "d"], ["d", "pass", "e"], ["e", "pass", "end"], ["d", "fail", "a"]]
        .map(([from, port, to]) => ({from, port, to}))};
const wide = updateBlock(chain, "a", custom);
assert.equal(arrange(wide, "horizontal").b[0] - arrange(wide, "horizontal").a[0], 450);
assert.equal(routesOf(wide, arrange(wide), () => ({w: 230, h: 108})).rects.a.w, 380);
assert.ok(placeAfter(wide, "a")[0] >= layoutOf(wide).a[0] + 380);
const snake = arrange(chain);
assert.deepEqual([snake.start, snake.a, snake.b, snake.c], [[0, 0], [300, 0], [600, 0], [900, 0]]);
assert.ok(snake.d[1] > 0 && snake.d[0] === 900 && snake.e[0] === 600 && snake.end[0] === 300);

// A five-column chain folds 3 + 2 rather than leaving the end alone on the second row.
const short = {blocks: chain.blocks.slice(0, 3), connections: chain.connections.slice(0, 3)};
const compact = arrange(short);
assert.equal(compact.b[0], compact.c[0]);
assert.equal(compact.c[1], compact.end[1]);
assert.ok(compact.end[0] < compact.c[0]);
assert.ok(Object.values(arrange(chain, "horizontal")).every(([, y]) => y === 0));
assert.ok(Object.values(arrange(chain, "vertical")).every(([x]) => x === 0));

// A connection leaves on the side where its target lies. A loop to another row runs straight up when its blocks stand
// in one column and nothing is in the way; else through the space between the rows, out of the top and into the
// bottom; and when a block stands in that space, around all blocks, out on the outer side and into the top.
// The connection that closes a circle leads back; connections that meet at one block do not.
assert.deepEqual(chain.connections.filter(loopsOf(chain)).map(edgeKey), ["d|fail|a"]);
const meet = {blocks: [{id: "x", type: "command"}, {id: "y", type: "command"}, {id: "out", type: "exit"}],
    connections: [["start", "next", "x"], ["x", "pass", "y"], ["x", "fail", "out"], ["y", "fail", "out"]].map(([from, port, to]) => ({from, port, to}))};
assert.deepEqual(meet.connections.filter(loopsOf(meet)), []);
const sideOf = ({back, out, in: into}) => ({back, out, in: into});
const sides = routesOf(chain, snake);
assert.deepEqual(sideOf(sides.connections["c|pass|d"]), {back: false, out: "bottom", in: "top"});
assert.deepEqual(sideOf(sides.connections["d|pass|e"]), {back: false, out: "left", in: "right"});
assert.equal(sides.connections["d|pass|e"].target, "in-d|pass|e");
const between = sides.connections["d|fail|a"];
assert.deepEqual([between.out, between.in, between.lane.kind], ["top", "bottom", "bottom"]);
assert.ok(between.lane.y > 58 && between.lane.y < snake.d[1]);
const gapped = routesOf({...chain, blocks: [...chain.blocks, {id: "z", type: "command", command: "true"}]}, {...snake, z: [450, 70]});
const around = gapped.connections["d|fail|a"];
assert.deepEqual([around.out, around.in, around.lane.kind], ["right", "top", "outer"]);
assert.ok(around.lane.x > 900 + 220 && around.lane.y < 0);
assert.deepEqual(sideOf(routesOf(chain, {...snake, d: [0, 240]}).connections["c|pass|d"]), {back: false, out: "bottom", in: "top"});
const column = routesOf(chain, {...snake, d: [300, 240], e: [0, 240], end: [0, 480]});
assert.deepEqual(sideOf(column.connections["d|fail|a"]), {back: true, out: "top", in: "bottom"});
assert.equal(column.handles("d").find(h => h.id === "fail").side, "top");
assert.deepEqual(column.handles("a").filter(h => h.target).map(h => h.side).sort(), ["bottom", "left"]);
// A line straight from a port into a side of its own enters in line with that port.
const fail = column.handles("d").find(h => h.id === "fail"), into = column.handles("a").find(h => h.id === "in-d|fail|a");
assert.equal(snake.a[0] + into.offset, 300 + fail.offset);
// Lines into one side are spread along it: the one from further off enters further in.
const twice = routesOf({...chain, connections: [...chain.connections, {from: "e", port: "fail", to: "a"}]}, snake);
const bottoms = twice.handles("a").filter(h => h.side === "bottom").map(h => h.id);
assert.deepEqual(bottoms.length, 2);
assert.deepEqual(sides.handles("start").filter(h => h.target), []);
assert.equal(routesOf({...chain, connections: [...chain.connections, {from: "a", port: "fail", to: "gone"}]}, snake).connections["a|fail|gone"], undefined);

// The cards still overlap vertically even though their tops differ by more than 60.
const offset = {blocks: [{id: "unmark", type: "labels"}], connections: [{from: "unmark", port: "next", to: "end"}]};
const positions = {unmark: [0, 0], end: [310, 92]};
const line = offset.connections[0], key = edgeKey(line);
assert.deepEqual(sideOf(routesOf(offset, positions).connections[key]), {back: false, out: "right", in: "left"});
for (const fromSide of ["top", "bottom", "left", "right"]) for (const toSide of ["top", "bottom", "left", "right"]) {
    const pinned = setSide(setSide(offset, line, "fromSide", fromSide), line, "toSide", toSide);
    const routed = routesOf(viewOf(pinned).definition, positions);
    const route = routed.connections[key];
    assert.deepEqual(sideOf(route), {back: false, out: fromSide, in: toSide});
    const points = pointsOf(route, routed.rects.unmark, routed.rects.end);
    assert.ok(!crosses(points, Object.values(routed.rects)), fromSide + " to " + toSide);
    assert.ok(points.slice(1).every(([x, y], i) => x === points[i][0] || y === points[i][1]));
    assert.deepEqual(setSide(setSide(pinned, line, "fromSide", ""), line, "toSide", ""), offset);
}
const fork = connect(offset, "unmark", "next", "other");
const pinnedFork = setSide(setSide(fork, line, "fromSide", "top"), line, "toSide", "right");
assert.deepEqual(pinnedFork.connections.map(c => [c.fromSide, c.toSide]), [["top", "right"], ["top", undefined]]);
assert.equal(renameBlock(pinnedFork, "unmark", "label").connections[0].toSide, "right");

// Bug → fix → pull request: lift unmark halfway towards approval. Both
// connections should still use the side gaps; merge → post must stay straight.
{
    const blocks = ["merge", "approval", "post", "unmark"].map(id => ({id, type: "agent"}));
    const links = ["merge", "post", "unmark", "end"];
    const flow = {blocks, connections: links.slice(1).map((to, i) => ({from: links[i], port: "next", to}))};
    const layout = {merge: [0, 0], approval: [300, 0], post: [0, 390], unmark: [300, 390], end: [600, 390]};
    const size = id => ({w: id === "end" ? 124 : 230, h: 110});
    const initial = routesOf(flow, layout, size).connections["merge|next|post"].points;
    for (let lift = 0; lift <= 200; lift += 5) {
        const placed = {...layout, unmark: [300, 390 - lift]};
        const {connections} = routesOf(flow, placed, size);
        assert.deepEqual(connections["merge|next|post"].points, initial);
        for (const key of ["post|next|unmark", "unmark|next|end"]) {
            assert.deepEqual(sideOf(connections[key]), {back: false, out: "right", in: "left"}, key + " at " + lift);
        }
    }
    const tall = routesOf(flow, {...layout, unmark: [300, 760]}, size);
    assert.equal(tall.connections["post|next|unmark"].out, "bottom");
}

// Opposing steps between two columns must not share the same vertical segment.
const parallel = {blocks: [{id: "a", type: "wait", ports: ["yes", "no"]}, {id: "b", type: "agent"}],
    connections: ["no", "yes"].map(port => ({from: "a", port, to: "b"}))};
const steps = routesOf(parallel, {a: [0, 0], b: [300, 0]});
const bends = parallel.connections.map(c => {
    const route = steps.connections[edgeKey(c)];
    const start = [230, steps.handles("a").find(h => h.id === c.port).offset];
    const end = [300, steps.handles("b").find(h => h.id === route.target).offset];
    return pointsOf({...route, start, end});
});
assert.notEqual(bends[0][1][0], bends[1][1][0]);

// A loop in the same row runs in a lane over the row; one whose straight way is blocked runs around all blocks.
const row = {version: 2, blocks: ["a", "b", "c"].map(id => ({id, type: "command", command: "true"})),
    connections: [["start", "next", "a"], ["a", "pass", "b"], ["b", "pass", "c"], ["c", "pass", "end"], ["c", "fail", "a"]].map(([from, port, to]) => ({from, port, to}))};
const flat2 = {start: [0, 0], a: [300, 0], b: [600, 0], c: [900, 0], end: [900, 240]};
const loop = routesOf(row, flat2).connections["c|fail|a"];
assert.deepEqual([loop.out, loop.in, loop.lane.kind], ["top", "top", "top"]);
assert.ok(loop.lane.y < 0);
const blocked = routesOf(chain, {...snake, b: [900, 120]}).connections["d|fail|a"];
assert.equal(blocked.lane.kind, "outer");
// A forward connection whose way passes a block runs in a lane under its row.
const skip = {...row, connections: [...row.connections, {from: "a", port: "fail", to: "c"}]};
const under = routesOf(skip, flat2).connections["a|fail|c"];
assert.deepEqual([under.out, under.lane.kind], ["bottom", "bottom"]);
assert.ok(under.lane.y > 64);

// In every example workflow, no line runs behind a block it does not join.
import {readdirSync, readFileSync, existsSync} from "node:fs";
const examples = new URL("../samples/workflows/", import.meta.url);
for (const name of readdirSync(examples)) {
    const file = new URL(name + "/workflow.json", examples);
    if (!existsSync(file)) continue;
    const definition = JSON.parse(readFileSync(file, "utf8"));
    if (name === "issue-to-merge") {
        const folded = arrange(definition);
        assert.equal(folded.merge[0], folded.implement[0]);
        assert.equal(folded.merge[0], folded.summarize[0]);
        const vertical = routesOf(definition, arrange(definition, "vertical"));
        const tracks = ["review|rework|implement", "approval|rework|implement", "merge|checks-failed|implement"]
            .map(key => vertical.connections[key].lane.x);
        assert.equal(new Set(tracks).size, 3);
    }
    for (const placed of [layoutOf(definition), arrange(definition), arrange(definition, "horizontal"), arrange(definition, "vertical")]) {
        const routes = routesOf(definition, placed, id => id === "start" || id === "end" ? {w: 124, h: 108} : null);
        for (const c of definition.connections) {
            const route = routes.connections[edgeKey(c)];
            if (!route) continue;
            const others = Object.entries(routes.rects).filter(([id]) => id !== c.from && id !== c.to).map(([, rect]) => rect);
            assert.ok(!crosses(pointsOf(route, routes.rects[c.from], routes.rects[c.to]), others), name + ": " + edgeKey(c) + " runs behind a block");
        }
    }
}

// A subflow block has the exits of its workflow as ports; an exit has none.
const withFlow = addBlock(emptyWorkflow(), "flow");
assert.deepEqual(withFlow.definition.blocks[0], {id: "flow-1", type: "flow", flow: "", ports: []});
assert.deepEqual(portsOf("gates", {blocks: [{id: "gates", type: "flow", flow: "quality-gates", ports: ["pass", "fail"]}], connections: []}), ["pass", "fail"]);
assert.deepEqual(portsOf("exit-1", addBlock(emptyWorkflow(), "exit").definition), []);

// Blocks move into a subflow: what leads in reaches its start, and every port they lead out by becomes an exit.
const moved = extract({...chain, layout: snake}, ["b", "c", "d"], "gates", "Gates");
assert.equal(moved.id, "gates");
assert.deepEqual(moved.outer.blocks.map(b => b.id), ["a", "e", "gates"]);
assert.deepEqual(moved.outer.blocks.at(-1), {id: "gates", type: "flow", flow: "gates", ports: ["pass", "fail"]});
assert.deepEqual(moved.outer.connections.map(edgeKey), ["start|next|a", "e|pass|end", "a|pass|gates", "gates|pass|e", "gates|fail|a"]);
assert.deepEqual(moved.outer.layout.gates, snake.b);
assert.equal(moved.outer.layout.c, undefined);
assert.equal(moved.inner.displayName, "Gates");
assert.deepEqual(moved.inner.blocks.map(b => [b.id, b.type]), [["b", "command"], ["c", "command"], ["d", "command"], ["pass", "exit"], ["fail", "exit"]]);
assert.deepEqual(moved.inner.connections.map(edgeKey), ["start|next|b", "b|pass|c", "c|pass|d", "d|pass|pass", "d|fail|fail"]);
assert.ok(moved.inner.layout.start[0] < moved.inner.layout.b[0] && moved.inner.layout.d[0] < moved.inner.layout.pass[0]);
// A port that leads to several blocks gives an exit for each, named by port and target.
const spread = extract({...chain, connections: [...chain.connections, {from: "c", port: "fail", to: "e"}]}, ["b", "c", "d"], "gates");
assert.deepEqual(spread.outer.blocks.at(-1).ports, ["pass", "fail-a", "fail-e"]);
assert.ok(spread.outer.connections.some(c => edgeKey(c) === "gates|fail-e|e"));
// A subflow starts at one block, holds no script yet, and does not take the name of a block that stays.
assert.equal(extract(chain, ["b", "d"], "x").error, "What leads into these blocks reaches {count} of them; a subflow starts at one.");
assert.equal(extract({...chain, blocks: chain.blocks.map(b => b.id === "c" ? {id: "c", type: "script", file: "c.ts"} : b)}, ["b", "c"], "x").params.blocks, "c");
assert.equal(extract(chain, ["b", "c"], "a").id, "a-2");
const unsafeMove = (definition, where) => {
    const original = JSON.stringify(definition);
    const refused = extract(definition, ["b", "c", "d"], "safe");
    assert.equal(refused.params.where, where);
    assert.equal(refused.inner, undefined);
    assert.equal(refused.outer, undefined);
    assert.equal(JSON.stringify(definition), original);
};
unsafeMove(updateBlock(chain, "b", {command: "echo {input.target}"}), "b");
unsafeMove(updateBlock(chain, "c", {command: "echo {a.stdout}"}), "c");
unsafeMove(updateBlock(chain, "e", {command: "echo {d.stdout}"}), "e");
unsafeMove(updateBlock(chain, "b", {command: 'echo "$INPUT_TARGET"'}), "b");
unsafeMove({...chain, connections: chain.connections.map(c => c.from === "d" && c.to === "a" ? {...c, maxReturns: 1} : c)}, "d → a");

// Copied blocks keep the connections among them and their arrangement; pasted, they get free ids and a place on the right.
const copied = copyOf({...chain, layout: snake}, ["b", "c", "start"]);
assert.deepEqual(copied.blocks.map(b => b.id), ["b", "c"]);
assert.deepEqual(copied.connections.map(edgeKey), ["b|pass|c"]);
assert.deepEqual(copied.layout, {b: [0, 0], c: [300, 0]});
assert.equal(copyOf(chain, ["start"]), null);
const pasted = paste({...chain, layout: snake}, copied);
assert.deepEqual(pasted.ids, ["b-2", "c-2"]);
assert.ok(pasted.definition.connections.some(c => edgeKey(c) === "b-2|pass|c-2"));
assert.equal(pasted.definition.blocks.length, chain.blocks.length + 2);
assert.ok(pasted.definition.layout["b-2"][0] > Math.max(...Object.entries(snake).filter(([k]) => k !== "end").map(([, at]) => at[0])));
assert.equal(pasted.definition.layout["c-2"][0] - pasted.definition.layout["b-2"][0], 300);
const elsewhere = paste({version: 2, blocks: [], connections: []}, copied);
assert.deepEqual(elsewhere.ids, ["b", "c"]);

// In a run, a subflow the service put in is one block again, with the ports its blocks lead out by.
const ran = {version: 2, blocks: ["a", "gates.b", "gates.c", "e"].map(id => ({id, type: "command", command: "true"})),
    connections: [["start", "next", "a"], ["a", "pass", "gates.b"], ["gates.b", "pass", "gates.c"], ["gates.c", "pass", "e"], ["gates.b", "fail", "a"], ["gates.c", "fail", "a"], ["e", "pass", "end"]]
        .map(([from, port, to]) => ({from, port, to})),
    subflows: [{id: "gates", flow: "quality-gates", label: "Quality gates", blocks: ["gates.b", "gates.c"]}]};
Object.assign(ran.subflows[0], {...custom, displayLabel: "Verify", description: "Run tests"});
const {definition: shown, merged} = viewOf(ran);
assert.deepEqual(shown.blocks.map(b => [b.id, b.type]), [["a", "command"], ["e", "command"], ["gates", "flow"]]);
assert.equal(shown.blocks[2].label, "Verify");
assert.equal(shown.blocks[2].description, "Run tests");
assert.deepEqual(shown.blocks[2].appearance, custom.appearance);
assert.deepEqual(portsOf("gates", shown), ["pass", "fail"]);
assert.deepEqual(merged["gates|fail|a"], ["gates.b|fail|a", "gates.c|fail|a"]);

// Where a subflow stands: the most urgent state among its blocks, with the block it comes from.
const gates = ran.subflows[0];
assert.equal(subflowState(gates, {}), null);
assert.deepEqual(subflowState(gates, {"gates.b": {block: "gates.b", status: "done"}, "gates.c": {block: "gates.c", status: "running"}}), {status: "running", block: "gates.c"});
assert.deepEqual(subflowState(gates, {"gates.b": {block: "gates.b", status: "failed"}, "gates.c": {block: "gates.c", status: "asking"}}), {status: "asking", block: "gates.c"});

assert.deepEqual(latestBlocks({blocks: [{block: "a", round: 0, status: "done"}, {block: "a", round: 1, status: "running"}, {block: "b", round: 0, status: "done"}]}),
    {a: {block: "a", round: 1, status: "running"}, b: {block: "b", round: 0, status: "done"}});
// A round a pause holds gives way to an older round of its block that still asks, works or waits, in either order of the
// rounds; over one that ended it is the latest.
const held = {block: "c", round: 1, status: "paused"}, asks = {block: "c", round: 0, status: "asking"};
assert.deepEqual(latestBlocks({blocks: [asks, held]}).c, asks);
assert.deepEqual(latestBlocks({blocks: [held, asks]}).c, asks);
assert.deepEqual(latestBlocks({blocks: [{block: "c", round: 0, status: "running"}, held]}).c.status, "running");
assert.deepEqual(latestBlocks({blocks: [{block: "c", round: 0, status: "done"}, held]}).c, held);
assert.deepEqual(latestBlocks({blocks: [{block: "c", round: 0, status: "paused"}, {block: "c", round: 1, status: "running"}]}).c.status, "running");
// A preset becomes an agent block named after it, which keeps only "use" in the file.
const triage = {name: "triage", origin: "project", prompt: "Reproduce it.", ports: ["next", "unclear"], outputs: ["criteria"], tier: "standard", report: true};
let presetDefinition;
({definition: presetDefinition} = addBlock(emptyWorkflow(), "agent", triage));
({definition: presetDefinition} = addBlock(presetDefinition, "agent", triage));
assert.deepEqual(presetDefinition.blocks.map(b => [b.id, b.type, b.use, b.prompt]), [["triage", "agent", "triage", undefined], ["triage-2", "agent", "triage", undefined]]);
// The editor shows the ports of the preset; a missing preset is null; the file is left as it is.
const withTriage = withPresets({...presetDefinition, blocks: [...presetDefinition.blocks, {id: "gone", type: "agent", use: "nothing"}]}, [triage]);
assert.deepEqual(portsOf("triage", withTriage), ["next", "unclear"]);
assert.equal(withTriage.blocks.find(b => b.id === "gone").preset, null);
assert.equal(presetDefinition.blocks[0].preset, undefined);
// The task as the service puts it together, and a block detached from its preset.
assert.equal(presetPrompt(triage, " iOS too "), "Reproduce it.\n\nBesides the summary, your result block has the fields: criteria.\n\nAdditionally for this workflow:\niOS too");
const detached = detach(updateBlock(presetDefinition, "triage", {prompt: "iOS too"}), "triage", triage).blocks[0];
assert.deepEqual(detached, {id: "triage", type: "agent", prompt: presetPrompt(triage, "iOS too"), ports: ["next", "unclear"], tier: "standard", report: true});

// What is wrong: a port that leads nowhere (a fail of a command may), and the faults of the service by block, without
// its own note on such a port.
const faulty = {blocks: [{id: "a", type: "agent", ports: ["done", "stuck"]}, {id: "c", type: "command", command: "make"}],
    connections: [{from: "start", port: "next", to: "a"}, {from: "a", port: "done", to: "c"}, {from: "c", port: "pass", to: "end"}]};
assert.deepEqual(openPorts(faulty, "a"), ["stuck"]);
assert.deepEqual(openPorts(faulty, "c"), []);
assert.deepEqual(problemsOf(faulty, [{en: "a.stuck: connect the port.", de: "x"}, {en: "c: name every port once.", de: "y"}, {en: "Something else.", de: "z"}]),
    [{block: "a", port: "stuck"}, {block: "c", message: {en: "c: name every port once.", de: "y"}}, {block: null, message: {en: "Something else.", de: "z"}}]);
assert.deepEqual(problemsOf({blocks: [], connections: []}).map(p => [p.block, p.port]), [["start", "next"]]);

// A block added after another one stands right of it, or below where that place is taken; it goes there.
const lined = {blocks: [{id: "a", type: "agent"}, {id: "b", type: "agent"}], connections: [], layout: {start: [0, 0], a: [300, 0], b: [600, 0], end: [900, 0]}};
assert.deepEqual(placeAfter(lined, "a"), [600, 150]);
assert.deepEqual(placeAfter(lined, "end"), null);
const placed = addBlock(lined, "command", null, [600, 150]).definition;
assert.deepEqual([placed.layout["command-1"], placed.layout.end], [[600, 150], [900, 0]]);

// A line has rounded corners, and the name of its port sits near the handle it leaves, past a corner that comes at once.
assert.equal(pathOf([[0, 0], [0, 40], [100, 40]]), "M0 0 L0 30 Q0 40 10 40 L100 40");
assert.deepEqual(tagOf([[0, 0], [0, 200]]), [0, 22]);
assert.deepEqual(tagOf([[940, 358], [972, 358], [972, 20], [560, 20]]), [972, 318]);

// Quality gates: the agents are told about the checks when the workflow says it runs them, whichever way a run takes.
const gated = {displayName: "Feature", blocks: [{id: "triage", type: "agent"}, {id: "implement", type: "agent"},
    {id: "gates", type: "checks", checks: [{name: "build", command: "make"}, {name: "tests", command: "make test"}]}, {id: "review", type: "agent", ports: ["pass", "rework"]},
    {id: "again", type: "checks", checks: [{name: "build", command: "make"}]}],
    connections: [["start", "next", "triage"], ["triage", "next", "implement"], ["implement", "next", "gates"], ["gates", "fail", "implement"], ["gates", "pass", "review"],
        ["review", "rework", "implement"], ["review", "pass", "again"], ["again", "pass", "end"]].map(([from, port, to]) => ({from, port, to}))};
assert.deepEqual(portsOf("gates", gated), ["pass", "fail"]);
assert.deepEqual(openPorts({...gated, connections: []}, "gates"), ["pass"]);
assert.deepEqual(checksOf(gated).map(c => c.name), ["build", "tests"]);
// A check that runs in a further repository says so, as the service tells the agents.
assert.match(checksParagraph({blocks: [{id: "g", type: "checks", repo: "svc", checks: [{name: "build", command: "make"}]}], connections: []}),
    /build \(`make`, in the repository svc\)/);
assert.equal(briefingOf(gated, "feature", "implement", "r1").checks, false);
const told = {...gated, runsChecks: true};
assert.equal(briefingOf(told, "feature", "implement", "r1").text, "You work in a workflow of the CodeAlta Factory: “Feature” (feature), run r1, block implement, round 1. "
    + "The workflow decides what happens before and after you: do your part, no more.\n\nThis workflow runs the checks of the work itself: build (`make`), tests (`make test`). "
    + "Do not run them yourself, not even at the end to confirm; while you work, run only the tests you write or change. If a check fails, you come back with its output.");
assert.ok(briefingOf(told, "feature", "review").checks && !briefingOf(told, "feature", "review").text.includes("come back"));
assert.deepEqual(addBlock(emptyWorkflow(), "checks").definition.blocks[0], {id: "checks-1", type: "checks", checks: [{name: "check", command: ""}]});

// An end block ends its branch with an outcome; a new one stops the run, and it has no port.
const ending = addBlock(emptyWorkflow(), "end");
assert.deepEqual(ending.definition.blocks[0], {id: "end-1", type: "end", outcome: "stopped"});
assert.deepEqual(portsOf("end-1", ending.definition), []);
assert.deepEqual(openPorts(ending.definition, "end-1"), []);
assert.deepEqual(handlesOf("end-1", connect(ending.definition, "end-1", ERROR, "end")), []);
assert.equal(canFail(ending.definition.blocks[0]), false);

// The error port of a block that can fail: none of its ports, never open, shown on the board only while it leads somewhere.
let failing = {blocks: [{id: "lint", type: "command", command: "make lint"}, {id: "fix", type: "agent", prompt: "", ports: ["next"]},
    {id: "approval", type: "wait", ports: ["approve"]}, {id: "probe", type: "script", file: "probe.ts"}, {id: "stop", type: "end", outcome: "failed"}],
    connections: [{from: "start", port: "next", to: "lint"}, {from: "lint", port: "pass", to: "approval"}, {from: "approval", port: "approve", to: "end"}]};
assert.deepEqual(handlesOf("lint", failing), ["pass", "fail"]);
failing = connect(failing, "lint", ERROR, "stop");
failing = connect(failing, "fix", ERROR, "stop");
failing = connect(failing, "probe", "next", "end");
failing = connect(failing, "probe", ERROR, "fix");
assert.deepEqual(portsOf("lint", failing), ["pass", "fail"]);
assert.deepEqual(handlesOf("lint", failing), ["pass", "fail", ERROR]);
// A script of the first stage has the ports its connections use, but not its error port.
assert.deepEqual(portsOf("probe", failing), ["next"]);
assert.deepEqual(handlesOf("probe", failing), ["next", ERROR]);
assert.deepEqual(openPorts(failing, "fix"), ["next"]);
assert.ok(!problemsOf(failing).some(p => p.port === ERROR));
assert.deepEqual(problemsOf(failing).map(p => p.block + "." + p.port), ["fix.next"]);
// A block that only waits or ends has no error port: a connection by it is no handle of its own.
assert.equal(canFail(failing.blocks.find(b => b.id === "approval")), false);
assert.deepEqual(handlesOf("approval", connect(failing, "approval", ERROR, "end")), ["approve"]);
// A change of the ports keeps the error connections; a port that is gone takes its own.
failing = connect(failing, "fix", "next", "lint");
const reported = updateBlock(failing, "fix", {ports: ["done"]});
assert.ok(reported.connections.some(c => c.from === "fix" && c.port === ERROR && c.to === "stop"));
assert.ok(!reported.connections.some(c => c.from === "fix" && c.port === "next"));
// The routes place a handle for the error port, which a connection leaves by.
const routed = routesOf(failing, layoutOf(failing));
assert.ok(routed.handles("lint").some(h => h.id === ERROR && !h.target));
assert.ok(!routed.handles("approval").some(h => h.id === ERROR));
assert.ok(routed.connections[edgeKey({from: "lint", port: ERROR, to: "stop"})]);

// The command line of a git or gh block in a run: its values, its inputs and the fields of outputs it read.
const ranWith = {source: {kind: "pr", id: "15", url: "https://github.com/acme/shop/pull/15"}, targetCommit: "abc123", targetBranch: "main",
    inputs: {version: "1.2.0", note: "two words", empty: ""},
    blocks: [{block: "publish", round: 0, status: "done", output: JSON.stringify({pullRequest: "https://github.com/acme/shop/pull/16", count: 3, stdout: "ok\n"})}]};
assert.equal(commandOf({type: "github", args: "release create v{input.version} --notes {input.note} --target {target}"}, ranWith),
    "gh release create v1.2.0 --notes 'two words' --target main");
assert.equal(commandOf({type: "git", args: "tag {input.empty}"}, ranWith), "git tag ''");
assert.equal(commandOf({type: "github", args: "pr view {publish.pullRequest} --json {publish.count}"}, ranWith), "gh pr view https://github.com/acme/shop/pull/16 --json 3");
assert.equal(placeholderValue("publish.stdout", ranWith), "ok");
assert.equal(outputOf("publish.missing", ranWith), null);
// A run without the value, as a list of runs without outputs or a run without that input, shows no command line.
assert.equal(commandOf({type: "git", args: "tag {input.other}"}, ranWith), null);
assert.equal(commandOf({type: "github", args: "pr view {publish.pullRequest}"}, {...ranWith, blocks: [{block: "publish", round: 0, status: "done"}]}), null);

// The values of the further repositories of a run, in the command line and as placeholders the editor offers.
const inRepos = {...ranWith, repos: [{name: "svc", directory: "/src/svc", targetBranch: "main", targetCommit: "def456", worktree: "/w/svc-run"}]};
assert.equal(commandOf({type: "git", args: "log -1 {repos.svc.base} --format=%H"}, inRepos), "git log -1 def456 --format=%H");
assert.equal(placeholderValue("repos.svc.worktree", inRepos), "/w/svc-run");
assert.equal(placeholderValue("repos.svc.target", inRepos), "main");
assert.equal(placeholderValue("repos.lib.target", inRepos), null);
assert.equal(commandOf({type: "git", args: "-C {repos.svc.worktree} status"}, {...inRepos, repos: [{...inRepos.repos[0], worktree: null}]}), null);
const twoRepos = {version: 2, repos: [{name: "svc"}, {name: "lib", branch: "release"}], blocks: [], connections: []};
assert.deepEqual(repoPlaceholders(twoRepos), ["repos.svc.worktree", "repos.svc.target", "repos.svc.base", "repos.lib.worktree", "repos.lib.target", "repos.lib.base"]);
// A comment names no folder of this computer.
assert.deepEqual(repoPlaceholders(twoRepos, true), ["repos.svc.target", "repos.svc.base", "repos.lib.target", "repos.lib.base"]);
assert.deepEqual(repoPlaceholders(emptyWorkflow()), []);
// A block that names a repository the workflow does not have is a problem of the draft, before it is saved, once.
const naming = {...twoRepos, blocks: [{id: "build", type: "command", command: "make", repo: "web"}, {id: "push", type: "git", args: "push", repo: "svc"},
    {id: "ask", type: "agent", prompt: "Go.", repo: "svc"}]};
assert.deepEqual(repoProblems(naming).map(p => [p.block, p.message.en]),
    [["build", "build: the workflow has no repository 'web'."], ["ask", "ask: 'repo' is for commands, checks, git, gh and merge."]]);
assert.ok(repoProblems(naming).every(p => p.message.de.length > 0));
assert.equal(problemsOf(naming, [{en: "build: the workflow has no repository 'web'.", de: "x"}]).filter(p => p.block === "build" && !p.port).length, 1);
assert.ok(problemsOf(naming).some(p => p.block === "build" && p.message?.en === "build: the workflow has no repository 'web'."));


// Direct manipulation uses unrounded points and screen-space tolerances.
import {attachment, hitLine, reshape, setPath, simplify, snapPoint} from "../ui/line-edit.js";
import {autoArrange, dashAround, extentOf, flowAt, flowSince, flowTime, frameOf, lengthOf, placesOf, moveHandle, reconnect, reposition, stretch} from "../ui/graph.js";
const straight = {blocks: [{id:"a", type:"agent"}, {id:"b", type:"agent"}],
    connections: [{from:"a", port:"next", to:"b"}], layout: {a:[0,0], b:[480,0]}};
const wire = straight.connections[0], wireKey = edgeKey(wire);
const straightRoutes = routesOf(straight, straight.layout);
const segment = straightRoutes.connections[wireKey];
// At half zoom the 35-unit end legs used to fall entirely inside the port
// and corner exclusion zones. Test the actual handle positions after routing.
const staggered = {...straight, layout: {a: [0, 0], b: [300, 90]}};
const staggeredRoutes = routesOf(staggered, staggered.layout);
const stepLine = staggeredRoutes.connections[wireKey];
for (const zoom of [.35, .5, .75, 1]) {
    for (const i of [0, 2]) {
        const [x, y] = stepLine.points[i];
        const hit = hitLine(stepLine.points, [x + 17.5, y], zoom);
        assert.equal(hit?.kind, "segment");
        assert.equal(hit.i, i);
        const geometry = reshape(stepLine.points, hit, [x + 17.5, y + 26],
            staggeredRoutes.rects.a, staggeredRoutes.rects.b, stepLine);
        const after = routesOf(setPath(staggered, wire, geometry), staggered.layout);
        const source = after.handles("a").find(h => h.id === "next");
        const target = after.handles("b").find(h => h.target);
        assert.equal(source.offset, i === 0 ? 80 : 54);
        assert.equal(target.offset, i === 2 ? 80 : 54);
        assert.equal(after.connections[wireKey].points[i][1], y + 26);
    }
    assert.equal(hitLine(stepLine.points, stepLine.points[0], zoom), null);
    assert.equal(hitLine(stepLine.points, stepLine.points[1], zoom).kind, "corner");
}
const handle = hitLine(segment.points, [345,54], 1);
const draw = y => reshape(segment.points, handle, [345,y], straightRoutes.rects.a, straightRoutes.rects.b, segment);
assert.equal(handle.kind, "segment");
assert.equal(hitLine(segment.points, [233,54], 1), null);
assert.equal(hitLine(segment.points, [250,54], 1).kind, "insert");
assert.equal(draw(80).waypoints, undefined);
assert.equal(draw(154).waypoints.length, 4);
assert.deepEqual(draw(54), {fromSide:"right", fromOffset:.5, toSide:"left", toOffset:.5});
const manualLine = setPath(straight, wire, draw(154));
const routedLine = (d, size) => routesOf(d, d.layout, size).connections[wireKey].points;
const bent = routedLine(manualLine);
assert.deepEqual(bent, [[230,96],[248,96],[248,154],[462,154],[462,96],[480,96]]);
assert.deepEqual(simplify(simplify(bent)), bent);
const cornerHit = hitLine(bent, [248,154], 1);
const adjusted = reshape(bent, cornerHit, [264,178], straightRoutes.rects.a, straightRoutes.rects.b, segment);
assert.deepEqual(adjusted.waypoints, [[264,96],[264,178],[462,178],[462,96]]);
const inserted = reshape(segment.points, hitLine(segment.points, [250,54], 1), [250,74],
    straightRoutes.rects.a, straightRoutes.rects.b, segment);
assert.deepEqual(inserted.waypoints, [[250,74],[250,54]]);
assert.deepEqual(simplify([[0,0],[20,0],[20,0],[40,0],[40,50]]), [[0,0],[40,0],[40,50]]);
assert.deepEqual(routedLine(setPath(straight, wire, {...inserted, waypoints: [[null]]})),
    routedLine(setPath(straight, wire, {...inserted, waypoints: undefined})));
const inside = {...manualLine, layout: {...manualLine.layout, start: [-300,0], end: [800,0]}, connections: [{from: "start", port: "next", to: "a"},
    manualLine.connections[0], {from: "b", port: "next", to: "end", toSide: "top", toOffset: .3}]};
const split = extract(inside, ["a", "b"], "pair");
assert.deepEqual(split.inner.connections[1].waypoints[0], [548,96]);
assert.equal(split.outer.connections.at(-1).toOffset, .3);
assert.equal(hitLine(bent, [248,154], 1).kind, "corner");
assert.deepEqual(snapPoint(handle, segment.points, [], [20,4], 2).point, handle.point);
assert.deepEqual(snapPoint(handle, segment.points, [], [20,6], 2, [,54]).point, [345,60]);
assert.equal(snapPoint(handle, segment.points, [], [0,-20], .5, [,54]).point[1], 34);
assert.equal(snapPoint(handle, segment.points, [], [0,36], 1, [,80]).point[1], 80);
assert.equal(snapPoint(handle, segment.points, [], [20,7], 2, [,54]).point[1], 61);
assert.deepEqual(routedLine(JSON.parse(JSON.stringify(manualLine))), bent);
assert.deepEqual(setPath(manualLine, wire, null), straight);
assert.equal(setPath(straight, wire, null), straight);
assert.equal(setPath(manualLine, wire, draw(154)), manualLine);
assert.deepEqual(routedLine(reposition(manualLine, {a:[0,5], b:[480,0]})).slice(2), bent.slice(2));
const shifted = reposition(manualLine, {a:[50,20], b:[530,20]});
assert.deepEqual(routedLine(shifted), bent.map(([x,y]) => [x+50,y+20]));
assert.deepEqual(copyOf(shifted, ["a","b"]).connections, manualLine.connections);
const duplicate = paste(shifted, copyOf(shifted, ["a","b"])).definition;
const [tx, ty] = duplicate.layout["a-2"];
assert.deepEqual(duplicate.connections.at(-1).waypoints, draw(154).waypoints.map(([x,y]) => [x+tx,y+ty]));
const retargeted = reconnect(manualLine, wireKey, "a", "next", "end").connections[0];
assert.equal(retargeted.fromSide, "right");
assert.ok(!retargeted.waypoints && !retargeted.toSide);
const branched = connect(manualLine,"a","next","end");
const card = {x: 300, y: 120, w: 230, h: 108};
for (const [side, point] of [["left",[299,147]], ["right",[531,147]], ["top",[357.5,120]], ["bottom",[357.5,230]]]) {
    assert.deepEqual(attachment(card, point, true), {toSide:side, toOffset:.25});
    assert.deepEqual(attachment(card, point, false), {fromSide:side, fromOffset:.25});
}
const shiftedInput = moveHandle(branched, wire, true, attachment(card, [300,147], true));
assert.equal(shiftedInput.connections[1], branched.connections[1]);
assert.deepEqual(shiftedInput.connections[0], {...branched.connections[0], toSide:"left", toOffset:.25});
const shiftedOutput = moveHandle(branched, wire, false, attachment(card, [357.5,230], false));
assert.ok(shiftedOutput.connections.every(c => c.fromSide === "bottom" && c.fromOffset === .25));
assert.deepEqual(shiftedOutput.connections.map(edgeKey), branched.connections.map(edgeKey));
const resized = updateBlock(shiftedOutput, "a", custom);
assert.equal(resized.connections, shiftedOutput.connections);
const resizedRoute = routesOf(resized, resized.layout).connections[wireKey];
assert.deepEqual(resizedRoute.points[0], [resized.layout.a[0] + 95, resized.layout.a[1] + 180]);
const resetBranch = setPath(branched, wire, null);
assert.equal(resetBranch.connections[0].fromOffset, branched.connections[1].fromOffset);
assert.equal(resetBranch.connections[1], branched.connections[1]);
const obstruction = {...manualLine, blocks:[...manualLine.blocks,{id:"x",type:"agent"}],layout:{...manualLine.layout,x:[300,130]}};
const obstacle = routesOf(obstruction, obstruction.layout, id => id === "x" ? {w:90,h:70} : null);
assert.ok(!crosses(obstacle.connections[wireKey].points, Object.values(obstacle.rects)));
for (const mode of ["compact","horizontal","vertical"]) {
    const big = id => id === "a" ? {w:440, h:210} : null;
    const layout = arrange(chain, mode, big);
    const rects = Object.values(routesOf(chain, layout, big).rects);
    for (const r of rects) for (const q of rects) if (r !== q)
        assert.ok(r.x+r.w <= q.x || q.x+q.w <= r.x || r.y+r.h <= q.y || q.y+q.h <= r.y);
    const reset = autoArrange(shiftedOutput, mode, big);
    assert.deepEqual(reset.layout, arrange(shiftedOutput, mode, big));
    assert.deepEqual(reset.connections, [wire, {from: "a", port: "next", to: "end"}]);
    assert.deepEqual(autoArrange(reset, mode, big), reset);
    assert.equal(shiftedOutput.connections[0].fromSide, "bottom");
    assert.ok(shiftedOutput.connections[0].waypoints.length);
    const newLayout = arrange(manualLine, mode, big);
    const result = routedLine(reposition(manualLine, newLayout, big), big);
    assert.ok(result.slice(1).every(([x,y],i) => x === result[i][0] || y === result[i][1]));
}

console.log("PASS editing a workflow definition");

// An automation belongs to the workflows its name names: one, or those its routes choose among.
assert.deepEqual(automationWorkflows("Factory: issue-classify on new issues"), ["issue-classify"]);
assert.deepEqual(automationWorkflows("Factory: bugfix, feature on the label factory-implement"), ["bugfix", "feature"]);
assert.deepEqual(automationWorkflows("Factory: shared/dependency-check on a schedule"), ["shared/dependency-check"]);
assert.deepEqual(automationWorkflows("Nightly cleanup"), []);
assert.equal(automationText("Factory: release on the label ship", "release"), "on the label ship");
assert.equal(automationText("Factory: bugfix, feature on the label factory-implement", "bugfix"), "feature · on the label factory-implement");

// A merge block has its three ports; only merged must lead somewhere, and a new one names the pull request and the
// commit of publish.
{
    const merging = {blocks: [{id: "land", type: "merge", pullRequest: "{publish.pullRequest}"}], connections: [{from: "land", port: "merged", to: "end"}]};
    assert.deepEqual(portsOf("land", merging), ["merged", "checks-failed", "refused"]);
    assert.deepEqual(openPorts(merging, "land"), []);
    assert.deepEqual(openPorts({...merging, connections: []}, "land"), ["merged"]);
    const added = addBlock(emptyWorkflow(), "merge");
    assert.deepEqual(added.definition.blocks.find(b => b.id === added.id), {id: added.id, type: "merge", pullRequest: "{publish.pullRequest}", head: "{publish.head}"});
}

// The frame of a block, on the border of a card of 100 by 40 at the origin, its corners round by 13px: it begins at the
// middle of its left side and goes up and round. How far along it a point of each side lies, also below its start, which is
// near its end.
{
    const frame = frameOf({x: 0, y: 0, w: 100, h: 40});
    const round = value => Math.round(value * 100) / 100;
    assert.ok(frame.d.startsWith("M0 20 L0 13 A13 13 0 0 1 13 0"));
    assert.equal(round(frame.length), round(2 * 74 + 2 * 14 + 2 * Math.PI * 13));
    assert.deepEqual([[0, 20], [0, 10], [50, 0], [100, 20], [100, 30], [50, 40], [0, 30]].map(point => round(frame.at(point))),
        [0, 10, round(7 + Math.PI * 13 / 2 + 37), round(frame.length / 2), round(frame.length / 2 + 10), round(frame.length / 2 + 7 + Math.PI * 13 / 2 + 37), round(frame.length - 10)]);
    // The first or last stretch of a line, round its bend, and the whole of a line shorter than the stretch.
    const bent = [[0, 0], [10, 0], [10, 30]];
    assert.deepEqual(stretch(bent, 34, true), [[6, 0], [10, 0], [10, 30]]);
    assert.deepEqual(stretch(bent, 34), [[0, 0], [10, 0], [10, 24]]);
    assert.deepEqual(stretch([[0, 0], [10, 0]], 34, true), [[0, 0], [10, 0]]);
    // A flow takes half a second to 1.2 seconds by the length of its line.
    assert.equal(lengthOf(bent), 40);
    assert.deepEqual([flowTime(0), flowTime(200), flowTime(2000)], [500, 690, 1200]);
    // A flow drawn again while it runs goes on from the time it has run: none before its start, all of it after its end.
    assert.deepEqual([flowSince(1000, 600, 1250), flowSince(1000, 600, 900), flowSince(1000, 600, 1600), flowSince(1000, 600, 2000)],
        [{passed: 250, left: 350}, {passed: 0, left: 600}, {passed: 600, left: 0}, {passed: 600, left: 0}]);
    // A mass that leaves a frame and crosses a line of 100 to grow round the block it reaches: at its start the frame left is
    // whole and nothing lies on the line; in the middle the frame left is gone, the head is near the end and the tail behind
    // it; at its end the mass lies at the end of the line, all of it in the frame reached.
    const way = {from: [0, 0], to: [100, 100]};
    assert.deepEqual(flowAt(0, way), {leaving: 1, head: 0, tail: 0, grown: 0});
    const middle = flowAt(0.5, way);
    assert.equal(middle.leaving, 0);
    assert.ok(middle.head > 80 && middle.tail > 0 && middle.tail < middle.head && middle.grown === 0, JSON.stringify(middle));
    assert.deepEqual(flowAt(1, way), {leaving: 0, head: 100, tail: 100, grown: 1});
    // One that only grows round its block grows from the start of the flow.
    assert.equal(flowAt(0.5, {begin: 0}).grown, 0.5);
    // A dash round a point of a frame, and the whole frame from half its length on.
    assert.deepEqual(dashAround(200, 50, 24), {dasharray: "48 152", dashoffset: -26});
    assert.deepEqual(dashAround(200, 50, 150), {dasharray: "200 0", dashoffset: 50});
    // The layer of the masses holds the cards and every line, also one drawn by hand far outside them.
    const board = {rects: {a: {x: 0, y: 0, w: 100, h: 40}, b: {x: 300, y: 0, w: 100, h: 40}},
        connections: {"a|next|b": {points: [[100, 20], [150, 20], [150, -400], [300, -400], [300, 20]]}}};
    assert.deepEqual(extentOf(board), {left: -80, top: -480, width: 560, height: 600});
    assert.equal(extentOf({rects: {}, connections: {}}), null);
    // What a flow depends on changes with a card or a line it uses, and not with another.
    const uses = placesOf(board, ["a"], ["a|next|b"]);
    assert.equal(placesOf({...board, rects: {...board.rects, b: {x: 300, y: 0, w: 120, h: 40}}}, ["a"], ["a|next|b"]), uses);
    assert.notEqual(placesOf({...board, rects: {...board.rects, a: {x: 0, y: 0, w: 100, h: 58}}}, ["a"], ["a|next|b"]), uses);
    assert.notEqual(placesOf({...board, connections: {"a|next|b": {points: [[100, 20], [300, 20]]}}}, ["a"], ["a|next|b"]), uses);
    console.log("PASS the frame of a block and the stretch of a line a mass lies on");
}