// What the Insights view makes of the counts of the runs (alta factory stats): numbers as texts, and what to show.
// No component is here, so that the tests read it without the window.
import {language, t} from "./i18n.js";

// The runs of a version below which a comparison says nothing yet.
export const enough = 10;
// The periods the view offers, in days; 0 is every run that is kept. CUSTOM is a period between two moments instead.
export const periods = [7, 14, 30, 90, 0];
export const CUSTOM = "custom";

const two = number => String(number).padStart(2, "0");
// A moment as an input of the type datetime-local holds it: the time of this computer, to the minute.
export const localInput = date => date.getFullYear() + "-" + two(date.getMonth() + 1) + "-" + two(date.getDate()) + "T" + two(date.getHours()) + ":" + two(date.getMinutes());
// The moment such an input holds, as the service reads it; null for an input that is empty or not complete.
export const momentOf = local => { const date = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/.test(local ?? "") ? new Date(local) : null; return date && !Number.isNaN(date.getTime()) ? date.toISOString() : null; };
// The period that begins with a choice of "From – to…": the last days that were shown, up to now (no end).
export const rangeOf = (days, now = new Date()) => ({from: localInput(new Date(now.getTime() - (days > 0 ? days : 30) * 86400000)), to: ""});
// What the counts are asked for: the last days, or the runs that began between two moments. ends: false for a period
// that ends before it begins, which is counted without its end until the person corrects it.
export function periodOf(days, range) {
    if (days !== CUSTOM) return {days, from: null, to: null, ends: true};
    const from = momentOf(range?.from), to = momentOf(range?.to);
    const ends = !(from && to && from >= to);
    return {days: 0, from, to: ends ? to : null, ends};
}

// Which runs of the period are counted: all, those of one group, or one run. The choice is one text, as a select holds it.
export const scopeOf = choice => choice.startsWith("run:") ? {group: null, runId: choice.slice(4)} : {group: choice.startsWith("group:") ? choice.slice(6) : null, runId: null};

const number = (value, digits) => value.toLocaleString(language(), {minimumFractionDigits: digits, maximumFractionDigits: digits});

// A cost with its unit: $ for dollars, else the unit behind the number.
export const money = (cost, unit) => cost == null ? null : !unit || unit.toUpperCase() === "USD" ? "$" + number(cost, 2) : number(cost, 2) + " " + unit;

export const tokens = count => count >= 1e6 ? number(count / 1e6, 1) + " M" : count >= 1e3 ? number(count / 1e3, 0) + " k" : String(count);

// A time a person reads at a glance: seconds up to a minute and a half, then minutes.
export const duration = seconds => seconds == null ? "–" : seconds < 90 ? number(seconds, seconds < 10 ? 1 : 0) + " s" : number(seconds / 60, 1) + " min";

export const percent = share => share == null ? "–" : Math.round(share * 100) + "%";

// What a person had to do that the workflow did not plan. A failure is not among them: it is what a retry answers.
export const unplannedOf = counts => ["questions", "retries", "cancels", "restarts", "roundLimits"].reduce((sum, key) => sum + (counts.unplanned?.[key] ?? 0), 0);

export const usedTokens = usage => usage ? (usage.inputTokens ?? 0) + (usage.outputTokens ?? 0) : 0;

// What the runs cost, as a text: the cost where the providers report one, else the tokens; null without usage.
export const spent = usage => !usage ? null : Object.keys(usage.costs ?? {}).length > 1
    ? Object.entries(usage.costs).map(([unit, cost]) => money(cost, unit)).join(" · ")
    : money(usage.cost, usage.costUnit) ?? tokens(usedTokens(usage)) + " " + t("tokens");

// The share of a part in what the whole cost: by cost where both have one, else by tokens.
export function shareOf(part, whole) {
    if (!part || !whole) return null;
    if (part.cost != null && whole.cost > 0 && (part.costUnit ?? "USD").toUpperCase() === (whole.costUnit ?? "USD").toUpperCase())
        return Math.min(1, part.cost / whole.cost);
    const all = usedTokens(whole);
    return all > 0 ? Math.min(1, usedTokens(part) / all) : null;
}

// The name of a workflow in the canvas, from its address in the counts: projects/<project>/<name>, or shared/<name>.
export const nameOf = address => address.startsWith("shared/") ? address : address.split("/").pop();

// The workflow to show: the one asked for when it has runs, else the one with the most runs.
export function pick(counted, wanted) {
    return counted.find(w => nameOf(w.workflow) === wanted) ?? [...counted].sort((a, b) => b.counts.runs - a.counts.runs)[0] ?? null;
}

// A group of runs as the counts name it (label:bug, source:issue, input:environment=staging), for a person.
export function groupName(key) {
    const [kind, ...rest] = key.split(":");
    const value = rest.join(":");
    if (kind === "label") return t("Label {name}", {name: value});
    if (kind === "source") return {issue: t("From an issue"), pr: t("From a pull request"), workItem: t("From a work item"), text: t("From text")}[value] ?? value;
    return value.replace("=", ": ");
}

// Where the fault lay when work went back, as a block said it (its output field "fault"), for a person.
export const faultName = fault => ({work: t("work"), check: t("check"), environment: t("environment")})[fault] ?? fault;

// Why an agent sent work back (an entry of its output field "reasons"), for a person.
export const whyName = why => ({missing: t("not specified"), unclear: t("specified unclearly"), unmet: t("specified, not met"),
    untested: t("not proven by a test"), defect: t("technical defect")})[why] ?? why;

// How the runs ended, the commonest first: "19 success · 3 cancelled".
export const endings = outcomes => Object.entries(outcomes ?? {}).sort((a, b) => b[1] - a[1]).map(([name, count]) => count + " " + t(name)).join(" · ");

// The parts of a count by name, the largest first: [["work", 5], ["check", 1]].
export const parts = counts => Object.entries(counts ?? {}).sort((a, b) => b[1] - a[1]);
