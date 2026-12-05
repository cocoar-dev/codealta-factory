import assert from "node:assert/strict";
import {addBlock, addToGroup, arrange, arrangeGroup, connect, disconnect, edgeKey, emptyWorkflow, group, groupOf, groupState, incoming, insideOf, latestBlocks, layoutOf, portsOf, removeBlock, renameBlock, sidesOf, ungroup, updateBlock, updateGroup, updateWorkflow, validId, viewOf} from "../ui/graph.js";

// An agent block has one port until it is given others; what the workflow says for all agents is left out when it is empty.
const withAgent = addBlock(emptyWorkflow(), "agent");
assert.deepEqual(withAgent.definition.blocks[0], {id: "agent-1", type: "agent", prompt: "", ports: ["next"]});
assert.deepEqual(portsOf("a", {blocks: [{id: "a", type: "agent", prompt: "x"}], connections: []}), ["next"]);
assert.deepEqual(portsOf("agent-1", updateBlock(withAgent.definition, "agent-1", {ports: ["pass", "rework"]})), ["pass", "rework"]);
let settings = updateWorkflow(emptyWorkflow(), {worktree: true, maxRounds: 0, context: "Ziel ist develop.", defaultModelProfile: "schnell"});
assert.deepEqual([settings.worktree, settings.maxRounds, settings.context, settings.defaultModelProfile], [true, 0, "Ziel ist develop.", "schnell"]);
settings = updateWorkflow(settings, {worktree: false, maxRounds: null, context: "", defaultModelProfile: null});
assert.deepEqual(settings, emptyWorkflow());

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
const snake = arrange(chain);
assert.deepEqual([snake.start, snake.a, snake.b, snake.c], [[0, 0], [300, 0], [600, 0], [900, 0]]);
assert.ok(snake.d[1] > 0 && snake.d[0] === 900 && snake.e[0] === 600 && snake.end[0] === 300);

// A connection leaves on the side where its target lies; one back to a block nearer the start leaves below and enters from above.
const sides = sidesOf(chain, snake);
assert.deepEqual(sides.connections["c|pass|d"], {back: false, out: "bottom", in: "top"});
assert.deepEqual(sides.connections["d|pass|e"], {back: false, out: "left", in: "right"});
assert.deepEqual(sides.connections["d|fail|a"], {back: true, out: "bottom", in: "top"});
assert.deepEqual(sidesOf(chain, {...snake, d: [0, 240]}).connections["c|pass|d"], {back: false, out: "bottom", in: "top"});
assert.deepEqual(sides.handles("d"), {inputs: ["top"], outputs: {pass: "left", fail: "bottom"}});
assert.deepEqual(sides.handles("a").inputs.sort(), ["left", "top"]);
assert.deepEqual(sides.handles("start").inputs, []);
assert.equal(sidesOf({...chain, connections: [...chain.connections, {from: "a", port: "fail", to: "gone"}]}, snake).connections["a|fail|gone"], undefined);

// A subflow block has the exits of its workflow as ports; an exit has none.
const withFlow = addBlock(emptyWorkflow(), "flow");
assert.deepEqual(withFlow.definition.blocks[0], {id: "flow-1", type: "flow", flow: "", ports: []});
assert.deepEqual(portsOf("gates", {blocks: [{id: "gates", type: "flow", flow: "quality-gates", ports: ["pass", "fail"]}], connections: []}), ["pass", "fail"]);
assert.deepEqual(portsOf("exit-1", addBlock(emptyWorkflow(), "exit").definition), []);

// A group is one block: what runs inside it is left out, and its connections out are merged by port and target.
const gated = {...chain, groups: [{id: "gates", label: "Gates", blocks: ["b", "c", "d"]}]};
const {definition: shown, merged} = viewOf(gated);
assert.deepEqual(shown.blocks.map(b => b.id), ["a", "e", "gates"]);
assert.deepEqual(shown.connections.map(edgeKey), ["start|next|a", "a|pass|gates", "gates|pass|e", "e|pass|end", "gates|fail|a"]);
assert.deepEqual(merged["gates|fail|a"], ["d|fail|a"]);
assert.deepEqual(portsOf("gates", shown), ["pass", "fail"]);
assert.ok(arrange(shown).gates);
const twoFails = {...gated, connections: [...gated.connections, {from: "b", port: "fail", to: "a"}]};
assert.deepEqual(viewOf(twoFails).merged["gates|fail|a"], ["d|fail|a", "b|fail|a"]);

// Where a closed group stands: the most urgent state among its blocks, with the block it comes from.
assert.equal(groupState(gated.groups[0], {}), null);
assert.deepEqual(groupState(gated.groups[0], {b: {block: "b", status: "done"}, c: {block: "c", status: "running"}}), {status: "running", block: "c"});
assert.deepEqual(groupState(gated.groups[0], {b: {block: "b", status: "failed"}, c: {block: "c", status: "asking"}}), {status: "asking", block: "c"});
assert.deepEqual(groupState(gated.groups[0], {b: {block: "b", status: "done"}, d: {block: "d", status: "failed"}}), {status: "failed", block: "d"});

// Grouping, renaming, removing and closing keep the groups right.
const grouped = group(chain, ["b", "c", "start"], "Checks");
assert.equal(grouped.id, "group-1");
assert.deepEqual(grouped.definition.groups, [{id: "group-1", label: "Checks", blocks: ["b", "c"]}]);
const regrouped = group(grouped.definition, ["c", "d"]).definition;
assert.deepEqual(regrouped.groups.map(g => [g.id, g.blocks]), [["group-1", ["b"]], ["group-2", ["c", "d"]]]);
assert.equal(groupOf(regrouped, "d").id, "group-2");
assert.deepEqual(removeBlock(gated, "b").groups[0].blocks, ["c", "d"]);
assert.equal(removeBlock(removeBlock(removeBlock(gated, "b"), "c"), "d").groups, undefined);
assert.deepEqual(renameBlock(gated, "c", "check").groups[0].blocks, ["b", "check", "d"]);
assert.equal(renameBlock(gated, "c", "gates"), gated);
assert.equal(ungroup(gated, "gates").groups, undefined);
assert.equal(updateGroup(gated, "gates", {label: "Checks"}).groups[0].label, "Checks");

// The inside of a group shows its blocks, and where its connections come from and lead to, on either side.
const inside = insideOf({...gated, layout: snake}, "gates");
assert.equal(inside.label, "Gates");
assert.deepEqual(inside.definition.blocks.map(b => b.id), ["from:a", "b", "c", "d", "to:e", "to:a"]);
assert.deepEqual(inside.definition.connections.map(edgeKey), ["from:a|pass|b", "b|pass|c", "c|pass|d", "d|pass|to:e", "d|fail|to:a"]);
assert.deepEqual(inside.merged["d|fail|to:a"], ["d|fail|a"]);
assert.deepEqual(inside.definition.layout.b, snake.b);
assert.ok(inside.definition.layout["from:a"][0] < Math.min(snake.b[0], snake.c[0], snake.d[0]));
assert.ok(inside.definition.layout["to:e"][0] > Math.max(snake.b[0], snake.c[0], snake.d[0]));
assert.ok(insideOf(gated, "gates").definition.layout.b, "without places the blocks are arranged");
assert.equal(insideOf(gated, "missing"), null);

// A new block in an open group goes into the group, right of its blocks; arranging a group moves only its blocks.
const grown = addToGroup({...gated, layout: snake}, "command", "gates");
assert.deepEqual(grown.definition.groups[0].blocks, ["b", "c", "d", grown.id]);
assert.equal(grown.definition.layout[grown.id][0], Math.max(snake.b[0], snake.c[0], snake.d[0]) + 300);
const rearranged = arrangeGroup({...gated, layout: snake}, "gates");
assert.deepEqual(rearranged.layout.a, snake.a);
assert.deepEqual(rearranged.layout.e, snake.e);
assert.ok(rearranged.layout.b[0] < rearranged.layout.c[0] && rearranged.layout.c[0] < rearranged.layout.d[0]);

assert.deepEqual(latestBlocks({blocks: [{block: "a", round: 0, status: "done"}, {block: "a", round: 1, status: "running"}, {block: "b", round: 0, status: "done"}]}),
    {a: {block: "a", round: 1, status: "running"}, b: {block: "b", round: 0, status: "done"}});
console.log("PASS editing a workflow definition");
