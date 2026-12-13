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
const {current, readable, writable, executable, migratable, factoryVersion} = formats;
assert.equal(factoryVersion, version);
assert.equal(graph.emptyWorkflow().version, current);
assert.equal(JSON.parse(schema).properties.version.const, current);
assert.equal(schema, readFileSync(new URL(`../service/Factory.Service/workflow-${current}.schema.json`, import.meta.url), "utf8"));
for (const list of [readable, writable, executable]) assert.ok(list.includes(current));
const list = values => values.join(", ") || "none";
const summary = `Factory ${factoryVersion} — workflow format ${current}; read: ${list(readable)}; write: ${list(writable)}; run: ${list(executable)}; migrate from: ${list(migratable)}.`;
writeFileSync(join(output, "workflow-formats.json"), JSON.stringify(formats, null, 2) + "\n");
writeFileSync(join(output, "workflow-formats.txt"), summary + "\n");
console.log(summary);
