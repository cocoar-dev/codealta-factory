// The script factory/start, as plugin.cs ships it, run with a stand-in for alta: which workflow it starts, and why
// it starts none.
import assert from "node:assert/strict";
import {readFileSync} from "node:fs";

const source = readFileSync(new URL("../plugin.cs", import.meta.url), "utf8");
const body = source.split('private const string StartScript = """')[1].split('""";')[0]
    .split("\n").map(line => line.replace(/^ {8}/, "")).join("\n").replace("export const meta", "const meta");
const AsyncFunction = (async () => {}).constructor;
const script = new AsyncFunction("args", "alta", body);

async function run(args) {
    const started = [];
    const alta = {factory: {start: async options => { started.push(options); return {id: "run-1"}; }}};
    return {result: await script(args, alta), started};
}
const issue = (labels, label = "factory-implement") => ({kind: "issue", event: "labeled", number: 7, label, labels});
const routes = {bug: "bugfix", enhancement: "feature"};

// A label of the issue chooses the workflow; matching ignores case, and labels may come as objects with a name.
let {result, started} = await run({routes, event: issue(["factory-implement", "Bug"])});
assert.deepEqual(started, [{workflow: "bugfix", issue: "7"}]);
assert.equal(result.workflow, "bugfix");
assert.equal(result.label, "bug");
({started} = await run({routes, event: issue([{name: "enhancement"}, {name: "factory-implement"}])}));
assert.deepEqual(started, [{workflow: "feature", issue: "7"}]);

// None or several fit: nothing starts, and the automation fails with the reason.
await assert.rejects(run({routes, event: issue(["factory-implement"])}), /issue #7 has none of the labels bug, enhancement: no workflow started/);
await assert.rejects(run({routes, event: issue(["bug", "enhancement", "factory-implement"])}), /issue #7 has several of the labels bug, enhancement: no workflow started/);

// A workflow beside routes is the one for an issue none of whose labels has a route.
({started} = await run({routes, workflow: "triage", event: issue(["factory-implement"])}));
assert.deepEqual(started, [{workflow: "triage", issue: "7"}]);

// Without routes, as before: the workflow of the arguments, for an issue, a pull request or a schedule.
({started} = await run({workflow: "issue-classify", event: {kind: "issue", event: "opened", number: 3, labels: []}}));
assert.deepEqual(started, [{workflow: "issue-classify", issue: "3"}]);
({started} = await run({workflow: "review", event: {kind: "pull_request", number: 5, labels: []}, inputs: {depth: 2}}));
assert.deepEqual(started, [{workflow: "review", inputs: "{\"depth\":\"2\"}", pr: "5"}]);
// The folders of the further repositories of the workflow go with the start, as one JSON object.
({started} = await run({workflow: "release", task: "Release 2.0.", repos: {service: "/src/service"}}));
assert.deepEqual(started, [{workflow: "release", repos: "{\"service\":\"/src/service\"}", stdin: "Release 2.0."}]);
({started} = await run({workflow: "weekly", task: "Sum up the week."}));
assert.deepEqual(started, [{workflow: "weekly", stdin: "Sum up the week."}]);
await assert.rejects(run({routes, task: "Sum up the week."}), /needs a workflow for a run on a schedule/);
await assert.rejects(run({event: issue(["bug"])}), /needs a workflow, or routes/);

// A start the Factory refuses fails with the reason the command gave, not only with its exit code.
const refusing = {factory: {start: async () => { const error = new Error("`alta factory start` failed with exit code 1."); error.code = "alta.failed";
    error.data = {exitCode: 1, command: "factory start", records: [{type: "factory.start.error", message: "git fetch: fatal: couldn't find remote ref refs/heads/main"}]}; throw error; }}};
await assert.rejects(script({routes, event: issue(["bug"])}, refusing), /The Factory did not start bugfix: git fetch: fatal: couldn't find remote ref refs\/heads\/main/);
const silent = {factory: {start: async () => { throw new Error("`alta factory start` failed with exit code 1."); }}};
await assert.rejects(script({workflow: "weekly", task: "x"}, silent), /failed with exit code 1/);

// The worker runs the same start script in a session. Only the worker ID may be used for completion.
const workerBody = readFileSync(new URL("../Worker.cs", import.meta.url), "utf8")
    .split('private const string WorkerScript = """')[1].split('""";')[0].replace("export const meta", "const meta");
const worker = new AsyncFunction("args", "alta", "workflow", "step", "tools", "log", workerBody);
const event = {kind: "issue", event: "ready", number: 7, labels: ["bug"], repository: "acme/shop", url: "https://github.com/acme/shop/issues/7"};
function trial(state, {detail = "#7 Test", owner = "session", scriptName = "factory/worker", args = {routes},
    confirm = {}, workerStatus = "running", startLost = false} = {}) {
    const calls = [];
    const finish = status => async ({runId}) => {
        calls.push([status, runId]);
        if (confirm === null) throw new Error("reply lost");
        return {type: "alta.automation.work.ended", runId, status, ...confirm};
    };
    const alta = {
        automation: {
            current: async () => [
                {type: "alta.automation", script: scriptName, triggers: ["issue@ready:factory-trial"]},
                {type: "alta.automation.run", id: "worker", projectId: "project", sessionId: "session", status: workerStatus, trigger: "issue", detail}
            ],
            work: {complete: finish("completed"), fail: finish("failed")}
        },
        factory: {
            start: async options => {
                calls.push(options);
                if (startLost) throw new Error("reply lost");
                return {result: {id: "first", origin: {kind: "agent", id: owner}}};
            }
        }
    };
    const tools = {
        factory_wait: async ({runId}) => {
            calls.push(runId);
            if (!state) throw new Error("offline");
            return {id: runId, project: "project", source: {kind: "issue", id: "7", url: event.url}, ...state};
        }
    };
    const nested = (name, args) => {
        assert.equal(name, "factory/start");
        return script(args, alta);
    };
    const result = worker({event, ...args}, alta, nested, (_, fn) => fn(), tools, () => {});
    return {calls, result};
}

const demo = trial({status: "finished", outcome: "success"}, {args: {workflow: "worker-trial"}});
assert.equal((await demo.result).outcome, "success");
assert.deepEqual(demo.calls, [{workflow: "worker-trial", issue: "7"}, "first", ["completed", "worker"]]);

const startBug = {workflow: "bugfix", issue: "7"};
const held = trial({id: "second", status: "finished", outcome: "success"});
assert.equal((await held.result).runId, "second");
assert.deepEqual(held.calls, [startBug, "first", ["completed", "worker"]]);
for (const outcome of ["failed", "stopped"]) {
    const failed = trial({status: "finished", outcome});
    await failed.result;
    assert.deepEqual(failed.calls, [startBug, "first", ["failed", "worker"]]);
}
const cancelled = trial({status: "cancelled", cancellation: "confirmed"});
assert.equal((await cancelled.result).outcome, "cancelled");
assert.deepEqual(cancelled.calls, [startBug, "first", ["failed", "worker"]]);
for (const state of [null, {status: "cancelled"}, {status: "cancelled", cancellation: "pending"},
    {status: "cancelled", cancellation: "uncertain"}, {status: "cancelled", cancellation: "restarted"},
    {status: "cancelled", cancellation: "confirmed", project: "other"}, {status: "finished", outcome: "unknown"},
    {status: "finished", outcome: "success", project: "other"}]) {
    const unclear = trial(state);
    await assert.rejects(unclear.result, /Check both runs manually/);
    assert.deepEqual(unclear.calls, [startBug, "first"]);
}
for (const options of [{detail: "#71 Other"}, {scriptName: "other/script"}, {workerStatus: "interrupted"}]) {
    const wrongWorker = trial(null, options);
    await assert.rejects(wrongWorker.result, /single issue@ready/);
    assert.deepEqual(wrongWorker.calls, []);
}
// A lost response does not mean the start or the settlement failed. Neither may be repeated.
const lost = trial(null, {startLost: true});
await assert.rejects(lost.result, /start not confirmed/);
assert.deepEqual(lost.calls, [startBug]);
for (const [outcome, status] of [["success", "completed"], ["failed", "failed"]]) {
    for (const confirm of [null, {runId: "other"}, {status: undefined}, {status: status === "completed" ? "failed" : "completed"}]) {
        const unknown = trial({status: "finished", outcome}, {confirm});
        await assert.rejects(unknown.result, /Check both runs manually/);
        assert.deepEqual(unknown.calls, [startBug, "first", [status, "worker"]]);
    }
}

const foreign = trial(null, {owner: "other"});
await assert.rejects(foreign.result, /owned by this session/);
assert.deepEqual(foreign.calls, [startBug]);

console.log("start-script ok");
