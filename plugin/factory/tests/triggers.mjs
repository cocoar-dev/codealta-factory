import assert from "node:assert/strict";
import {formOf, ruleOf} from "../ui/triggers.js";

// Saving a rule in the panel keeps the fields the panel does not show.
const issue = {id: "plan", kind: "github.issue", workflow: "feature-plan", tag: "create Plan", task: "Plan it.", targetBranch: "develop",
    onStart: {removeTags: ["create Plan"], addTags: ["planning"]}, onFinish: {addTags: ["plan-ready"], commentMarker: "factory:plan"}};
let form = {...formOf(issue, 0), tag: "plan please", finishAdd: "plan-ready, review"};
assert.deepEqual(ruleOf(form, issue), {...issue, tag: "plan please", cron: null, enabled: true,
    onStart: {addTags: ["planning"], removeTags: ["create Plan"]},
    onFinish: {commentMarker: "factory:plan", addTags: ["plan-ready", "review"], removeTags: []}});

// An action whose tags are all removed is kept for its commentMarker, and dropped when nothing is left.
form = {...formOf(issue, 0), startAdd: "", startRemove: "", finishAdd: ""};
const cleared = ruleOf(form, issue);
assert.equal(cleared.onStart, null);
assert.deepEqual(cleared.onFinish, {commentMarker: "factory:plan", addTags: [], removeTags: []});

// A schedule keeps its interval while no cron is entered; a cron replaces it.
const weekly = {id: "audit", kind: "schedule", workflow: "audit", interval: "7.00:00:00", task: "Audit the dependencies."};
assert.deepEqual(ruleOf(formOf(weekly, 1), weekly),
    {id: "audit", kind: "schedule", workflow: "audit", tag: null, cron: null, interval: "7.00:00:00", task: "Audit the dependencies.",
        onStart: null, onFinish: null, enabled: true});
const cronned = ruleOf({...formOf(weekly, 1), cron: " 0 8 * * 1 "}, weekly);
assert.equal(cronned.cron, "0 8 * * 1");
assert.equal("interval" in cronned, false);

// A rule that becomes a tag rule has no schedule left.
const tagged = ruleOf({...formOf(weekly, 1), kind: "github.issue", tag: "audit"}, weekly);
assert.deepEqual([tagged.tag, tagged.cron, "interval" in tagged], ["audit", null, false]);

// A new rule has only what the form holds.
assert.deepEqual(ruleOf({...formOf(null, -1, "plan"), id: " new ", tag: "go"}),
    {id: "new", kind: "github.issue", workflow: "plan", tag: "go", cron: null, onStart: null, onFinish: null, enabled: true});
