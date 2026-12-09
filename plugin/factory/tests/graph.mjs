import assert from "node:assert/strict";
import {addBlock, arrange, connect, copyOf, detach, paste, presetPrompt, withPresets, disconnect, edgeKey, emptyWorkflow, extract, incoming, latestBlocks, layoutOf, portsOf, removeBlock, renameBlock, sidesOf, subflowState, updateBlock, updateWorkflow, validId, viewOf} from "../ui/graph.js";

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
// A new wait block has an agent sum up for the person what the decision is about.
assert.equal(definition.blocks.find(b => b.id === approval).summarize, true);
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
const {definition: shown, merged} = viewOf(ran);
assert.deepEqual(shown.blocks.map(b => [b.id, b.type]), [["a", "command"], ["e", "command"], ["gates", "flow"]]);
assert.deepEqual(portsOf("gates", shown), ["pass", "fail"]);
assert.deepEqual(merged["gates|fail|a"], ["gates.b|fail|a", "gates.c|fail|a"]);

// Where a subflow stands: the most urgent state among its blocks, with the block it comes from.
const gates = ran.subflows[0];
assert.equal(subflowState(gates, {}), null);
assert.deepEqual(subflowState(gates, {"gates.b": {block: "gates.b", status: "done"}, "gates.c": {block: "gates.c", status: "running"}}), {status: "running", block: "gates.c"});
assert.deepEqual(subflowState(gates, {"gates.b": {block: "gates.b", status: "failed"}, "gates.c": {block: "gates.c", status: "asking"}}), {status: "asking", block: "gates.c"});

assert.deepEqual(latestBlocks({blocks: [{block: "a", round: 0, status: "done"}, {block: "a", round: 1, status: "running"}, {block: "b", round: 0, status: "done"}]}),
    {a: {block: "a", round: 1, status: "running"}, b: {block: "b", round: 0, status: "done"}});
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

console.log("PASS editing a workflow definition");