import assert from "node:assert/strict";
import {duration, endings, enough, groupName, money, nameOf, parts, percent, pick, shareOf, spent, tokens, unplannedOf, usedTokens} from "../ui/stats.js";

globalThis.document = {documentElement: {lang: "en"}};

// Numbers as a person reads them.
assert.equal(money(18.4, "USD"), "$18.40");
assert.equal(money(0.5, null), "$0.50");
assert.equal(money(3, "EUR"), "3.00 EUR");
assert.equal(money(null, "USD"), null);
assert.equal(tokens(950), "950");
assert.equal(tokens(41_200), "41 k");
assert.equal(tokens(41_200_000), "41.2 M");
assert.equal(duration(null), "–");
assert.equal(duration(3.44), "3.4 s");
assert.equal(duration(24), "24 s");
assert.equal(duration(174), "2.9 min");
assert.equal(percent(0.624), "62%");
assert.equal(percent(null), "–");

// What a person had to do that the workflow did not plan: a failure is what a retry answers, and is not counted twice.
assert.equal(unplannedOf({unplanned: {questions: 3, retries: 2, cancels: 1, restarts: 0, roundLimits: 1, failures: 5}}), 7);
assert.equal(unplannedOf({}), 0);

// The cost where the providers report one, else the tokens; nothing for runs kept before usage was recorded.
const priced = {inputTokens: 900_000, outputTokens: 100_000, cost: 12, costUnit: "USD"};
const unpriced = {inputTokens: 300_000, outputTokens: 100_000};
assert.equal(usedTokens(priced), 1_000_000);
assert.equal(spent(priced), "$12.00");
assert.equal(spent(unpriced), "400 k tokens");
assert.equal(spent(undefined), null);
// The share of a block: by cost where both have one, else by tokens.
assert.equal(shareOf({inputTokens: 1, outputTokens: 1, cost: 3}, priced), 0.25);
assert.equal(shareOf(unpriced, {inputTokens: 1_500_000, outputTokens: 100_000}), 0.25);
assert.equal(shareOf(undefined, priced), null);
assert.equal(shareOf(unpriced, {inputTokens: 0, outputTokens: 0}), null);

// A workflow by its name in the canvas; the one asked for when it has runs, else the one with the most.
assert.equal(nameOf("projects/shop/issue-to-merge"), "issue-to-merge");
assert.equal(nameOf("shared/pr-review"), "shared/pr-review");
const counted = [{workflow: "projects/shop/triage", counts: {runs: 2}}, {workflow: "projects/shop/issue-to-merge", counts: {runs: 9}}, {workflow: "shared/pr-review", counts: {runs: 4}}];
assert.equal(pick(counted, "triage").workflow, "projects/shop/triage");
assert.equal(pick(counted, "shared/pr-review").workflow, "shared/pr-review");
assert.equal(pick(counted, "gone").workflow, "projects/shop/issue-to-merge");
assert.equal(pick(counted, null).workflow, "projects/shop/issue-to-merge");
assert.equal(pick([], "triage"), null);

// The groups of runs, for a person.
assert.equal(groupName("label:bug"), "Label bug");
assert.equal(groupName("source:issue"), "From an issue");
assert.equal(groupName("input:environment=staging"), "environment: staging");
assert.equal(groupName("label:area:ui"), "Label area:ui");

assert.equal(endings({cancelled: 3, success: 19, blocked: 2}), "19 success · 3 cancelled · 2 blocked");
assert.equal(endings(undefined), "");
assert.deepEqual(parts({check: 1, work: 5}), [["work", 5], ["check", 1]]);
assert.deepEqual(parts(undefined), []);
assert.equal(enough, 10);

// In German the numbers take the comma.
document.documentElement.lang = "de";
assert.equal(money(18.4, "USD"), "$18,40");
assert.equal(duration(174), "2,9 min");
assert.equal(groupName("source:pr"), "Aus einem Pull Request");
console.log("PASS the numbers of the Insights view");
