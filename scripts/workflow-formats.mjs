// Check the shipped service and editor without starting a service or touching a user's profile.
import assert from "node:assert/strict";
import {execFileSync} from "node:child_process";
import {readFileSync, writeFileSync} from "node:fs";
import {join, resolve} from "node:path";
import {pathToFileURL} from "node:url";

const [service, plugin, output, version] = process.argv.slice(2);
const query = flag => execFileSync("dotnet", [service, flag], {encoding: "utf8"});
const formats = JSON.parse(query("--workflow-formats"));
const schema = query("--workflow-schema");
const graph = await import(pathToFileURL(resolve(plugin, "ui/graph.js")));
const {current, readable, writable, executable, migratable, factoryVersion, subflowFormat} = formats;
assert.equal(factoryVersion, version);
assert.equal(graph.emptyWorkflow().version, current);
assert.equal(JSON.parse(schema).properties.version.const, current);
assert.equal(schema, readFileSync(new URL(`../service/Factory.Service/workflow-${current}.schema.json`, import.meta.url), "utf8"));
for (const list of [readable, writable, executable]) assert.ok(list.includes(current));
assert.equal(subflowFormat, 4);
assert.ok(executable.includes(subflowFormat));
for (const legacy of [2, 3]) assert.ok(readable.includes(legacy) && migratable.includes(legacy));
const list = values => values.join(", ") || "none";
const summary = `Factory ${factoryVersion} — workflow format ${current}; read: ${list(readable)}; write: ${list(writable)}; run: ${list(executable)}; migrate from: ${list(migratable)}.\n\n`
    + `**Upgrading from a version before format ${subflowFormat}?** Existing workflows with subflows and their legacy children need a one-time migration. `
    + "After updating, open Factory and choose **Start migration with an agent**, or ask your agent to use the `codealta-factory-migrate` skill. "
    + "The agent starts with an inspection; review the proposed diffs and approve them together before any workflow is changed. Saved flat runs still resume.\n\n"
    + "Reported cost without a currency is USD. In both flat and scoped runs, Auto-Merge or a queue entry is not a merge: if the PR is not confirmed MERGED, review it rather than retrying.";
if (output !== "-") {
    writeFileSync(join(output, "workflow-formats.json"), JSON.stringify(formats, null, 2) + "\n");
    writeFileSync(join(output, "workflow-formats.txt"), summary + "\n");
}
console.log(summary);
