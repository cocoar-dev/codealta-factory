import assert from "node:assert/strict";
import {checksOf, commandOf, pretty, sectionsOf, shownSections} from "../ui/outputs.js";

// An agent: its summary first as the main text, other text fields under their name, lists as Markdown lists, the rest as JSON.
assert.deepEqual(sectionsOf(JSON.stringify({plan: "## Steps\n1. Test\n2. Fix", summary: "Plan **ready**", risks: ["iOS only", "no test yet"], files: 3})), [
    {kind: "markdown", title: null, content: "Plan **ready**"},
    {kind: "markdown", title: "plan", content: "## Steps\n1. Test\n2. Fix"},
    {kind: "markdown", title: "risks", content: "- iOS only\n- no test yet"},
    {kind: "code", title: "files", content: "3", language: "json"},
]);
// A path or a name shows as code, so __tests__ stays as it is; an address stays a link; a yes or no as a mark.
assert.deepEqual(sectionsOf(JSON.stringify({changedFiles: ["web/src/__tests__/a.spec.ts", "a file with words"], branch: "alta/x__y", pullRequest: "https://github.com/o/r/pull/2", pushed: true, committed: false})), [
    {kind: "markdown", title: "changedFiles", content: "- `web/src/__tests__/a.spec.ts`\n- a file with words"},
    {kind: "markdown", title: "branch", content: "`alta/x__y`"},
    {kind: "markdown", title: "pullRequest", content: "https://github.com/o/r/pull/2"},
    {kind: "markdown", title: "pushed", content: "✓ yes"},
    {kind: "markdown", title: "committed", content: "✗ no"},
]);
// Why an agent sent work back reads as a list; a field of that name with anything else in it stays JSON.
assert.deepEqual(sectionsOf(JSON.stringify({summary: "Not yet", reasons: [{why: "unmet", criterion: "AC-2"}, {why: "untested"}]})), [
    {kind: "markdown", title: null, content: "Not yet"},
    {kind: "markdown", title: "Why it came back", content: "- specified, not met · `AC-2`\n- not proven by a test"},
]);
assert.equal(sectionsOf(JSON.stringify({summary: "Done", reasons: [{cause: 1}]}))[1].kind, "code");
// Empty fields say nothing.
assert.deepEqual(sectionsOf(JSON.stringify({summary: "Done", note: "", extra: null})), [{kind: "markdown", title: null, content: "Done"}]);

// One field shown for a decision: its text without its name. An empty text is a result, a field that is not there is none.
const notes = JSON.stringify({summary: "Done", tour: "# The tour", titles: ""});
assert.deepEqual(shownSections(notes, "tour"), {missing: false, sections: [{kind: "markdown", title: null, content: "# The tour"}]});
assert.deepEqual(shownSections(notes, "summary").sections[0].content, "Done");
assert.deepEqual(shownSections(notes, "titles"), {missing: false, sections: []});
assert.deepEqual(shownSections(notes, "pictures"), {missing: true, sections: []});
assert.equal(shownSections("{cut off", "tour").missing, true);
assert.equal(shownSections(notes, null).sections.length, 2);

// Gate diagnostics keep their literal layout, including when published under another name by a subflow.
const log = "stderr:\n# failure\n\nstdout:\n* literal";
assert.deepEqual(sectionsOf(JSON.stringify({detail: log, failureDetail: "# failed\n* literal", note: "# Next\n* Fix it"})), [
    {kind: "code", title: "detail", content: log, language: "text"},
    {kind: "code", title: "failureDetail", content: "# failed\n* literal", language: "text"},
    {kind: "markdown", title: "note", content: "# Next\n* Fix it"},
]);

// A command: its output and its errors as text, with the exit code.
assert.deepEqual(sectionsOf(JSON.stringify({exitCode: 1, stdout: "3 passed\n1 failed\n", stderr: "AssertionError\n"})), [
    {kind: "code", title: "Output · exit code 1", content: "3 passed\n1 failed", language: "text"},
    {kind: "code", title: "Error output", content: "AssertionError", language: "text"},
]);
assert.deepEqual(sectionsOf(JSON.stringify({exitCode: 0, stdout: "", stderr: ""})), [{kind: "markdown", title: null, content: "No output · exit code 0"}]);

// A decision: its note; the port is shown with the step.
assert.deepEqual(sectionsOf(JSON.stringify({port: "approve", note: "Ship it **today**."})), [{kind: "markdown", title: null, content: "Ship it **today**."}]);
assert.deepEqual(sectionsOf(JSON.stringify({port: "approve", note: null})), []);
// Current decisions include their actor. Keep the note as Markdown and name the port even in another step's basis.
assert.deepEqual(sectionsOf(JSON.stringify({port: "revise", note: "Tests **failed**.", by: {kind: "delegated"}})), [
    {kind: "markdown", title: "delegated agent", content: "`revise`"},
    {kind: "markdown", title: null, content: "Tests **failed**."},
]);
assert.deepEqual(sectionsOf(JSON.stringify({port: "stop", note: null, by: {kind: "skip"}})), [
    {kind: "markdown", title: "fixed port (Skip)", content: "`stop`"},
]);

// A merge names the gate round, the decisions that led to it and the exact head, even when it could not merge.
const verification = {head: "abc", tree: "123", matches: false,
    gates: [{block: "gates.checks", round: 1, passed: true, tree: "456"}],
    path: [{block: "review", round: 1, port: "pass"}, {block: "approve", round: 0, port: "go"}]};
const [proof, summary] = sectionsOf(JSON.stringify({verification, summary: "Check again"}), "merge");
assert.equal(proof.title, "PR has no matching checks");
assert.match(proof.content, /abc.*123.*gates\.checks.*Round 2.*456.*review.*pass.*approve.*go/s);
assert.equal(summary.content, "Check again");
assert.equal(sectionsOf(JSON.stringify({verification: {...verification, matches: true}}), "merge")[0].title, "PR matches the checked tree");

// A script: text is Markdown, anything else JSON; an output that is no JSON shows as it is.
assert.deepEqual(sectionsOf(JSON.stringify("ready")), [{kind: "markdown", title: null, content: "ready"}]);
assert.deepEqual(sectionsOf(JSON.stringify([1, 2])), [{kind: "code", title: null, content: "[\n  1,\n  2\n]", language: "json"}]);
assert.deepEqual(sectionsOf("not json"), [{kind: "code", title: null, content: "not json", language: "text"}]);
assert.deepEqual(sectionsOf(null), []);

const checkResult = {summary: "format failed", failed: "format", checks: [
    {name: "build", status: "pass"}, {name: "format", status: "fail", output: "line 41 is not formatted"},
    {name: "tests", status: "skip"},
]};
assert.deepEqual(checksOf(JSON.stringify(checkResult), "checks"), checkResult);
assert.equal(checksOf(JSON.stringify(checkResult), "script"), null);
for (const text of [null, '{"checks":[', '{"checks":[null]}', '{"checks":[{"name":"tests","status":"green"}]}'])
    assert.equal(checksOf(text, "checks"), null);
assert.equal(pretty('{"detail":{"line":41}}'), '{\n  "detail": {\n    "line": 41\n  }\n}');
assert.equal(pretty("text…"), "text…");
assert.equal(commandOf('{"exitCode":0,"stdout":"ok"}'), true);
assert.equal(commandOf('{"exitCode":0,"stdout":"ok","extra":true}'), false);
