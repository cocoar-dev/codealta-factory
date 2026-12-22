// What the output of a block says, as sections to read: text as Markdown, the rest as code. The service keeps an
// output as JSON, in a shape that tells the kind of block (also for the blocks of a subflow, whose type the run does
// not list):
// - a command: {exitCode, stdout, stderr};
// - a decision at a wait block: {port, note, by};
// - an agent: the object of its result without the port, such as {summary, plan};
// - a script or subflow: whatever it gave.
// A section is {kind: "markdown" | "code", title, content, language}; title null for the main text. A text of one word,
// such as a path, a name or a branch, shows as code, so that a __name__ in it is not read as bold; an address stays a
// link. A yes or no shows as ✓ or ✗.
import {t} from "./i18n.js";
import {decisionActor} from "./runs.js";
import {whyName} from "./stats.js";

const markdown = (content, title = null) => ({kind: "markdown", title, content});
const code = (content, title = null, language = "json") => ({kind: "code", title, content, language});
const isText = value => typeof value === "string" && value.trim() !== "";
const isTextList = value => Array.isArray(value) && value.length > 0 && value.every(isText);
const isWord = text => !/\s/.test(text.trim()) && !/^https?:\/\//.test(text.trim()) && !text.includes("`");
// Why an agent sent work back: one entry for each finding, each with the criterion it is about when it has one.
const isReasons = value => Array.isArray(value) && value.length > 0 && value.every(reason => isText(reason?.why));
const inline = text => isWord(text) ? "`" + text.trim() + "`" : text.trim();

function fields(object) {
    const sections = [];
    if (isText(object.summary)) sections.push(markdown(object.summary));
    for (const [key, value] of Object.entries(object)) {
        if (key === "summary" || value == null || value === "") continue;
        if (isText(value)) sections.push(key === "failureDetail" || value.startsWith("stderr:\n")
            ? code(value, key, "text") : markdown(inline(value), key));
        else if (typeof value === "boolean") sections.push(markdown(value ? "✓ " + t("yes") : "✗ " + t("no"), key));
        else if (isTextList(value)) sections.push(markdown(value.map(item => "- " + inline(item)).join("\n"), key));
        else if (key === "reasons" && isReasons(value)) sections.push(markdown(value.map(({why, criterion}) =>
            "- " + whyName(why) + (isText(criterion) ? " · " + inline(criterion) : "")).join("\n"), t("Why it came back")));
        else sections.push(code(JSON.stringify(value, null, 2), key));
    }
    return sections;
}

const isObject = value => value != null && typeof value === "object" && !Array.isArray(value);
const hasOnly = (object, keys) => Object.keys(object).every(key => keys.includes(key));
const isCommand = value => isObject(value) && "exitCode" in value && hasOnly(value, ["exitCode", "stdout", "stderr"]);

export function commandOf(text) {
    try { return isCommand(JSON.parse(text)); } catch { return false; }
}

export function pretty(text) {
    try { return JSON.stringify(JSON.parse(text), null, 2); } catch { return text; }
}

export function checksOf(text, type) {
    return type === "checks" ? gateResult(text) : null;
}

// What the checks of a Quality gates block found, when the text is of that shape: an object with a list of checks,
// each an object. null for anything else, such as the output of an agent of a block that has that id now.
export function gateResult(text) {
    let value;
    try { value = JSON.parse(text ?? ""); } catch { return null; }
    return Array.isArray(value?.checks) && value.checks.length > 0 && value.checks.every(check =>
        isObject(check) && isText(check.name) && ["pass", "fail", "skip"].includes(check.status)) ? value : null;
}

// A result shown for a decision, whole or one field of it: missing when there is no such field, or no result to read.
export function shownSections(text, field) {
    if (!field) { const sections = sectionsOf(text); return {missing: sections.length === 0, sections}; }
    let value;
    try { value = JSON.parse(text)?.[field]; } catch { }
    return value == null ? {missing: true, sections: []}
        : {missing: false, sections: sectionsOf(JSON.stringify({[field]: value})).map(section => ({...section, title: null}))};
}

export function sectionsOf(text, type) {
    if (text == null || text === "") return [];
    let value;
    try { value = JSON.parse(text); } catch { return [code(text, null, "text")]; }
    if (type === "merge" && isObject(value) && isObject(value.verification) && Array.isArray(value.verification.path) && Array.isArray(value.verification.gates)) {
        const {verification, ...rest} = value;
        const {head, tree, gates, path, matches} = verification;
        const steps = path.map(s => `\`${s.block}\` (${t("Round {round}", {round: s.round + 1})}) → \`${s.port}\``);
        const lines = gates.map(g => `- \`${g.block}\` (${t("Round {round}", {round: g.round + 1})}) · ${g.passed ? "✓" : "✗"} \`${g.tree ?? "—"}\``);
        return [markdown([`PR HEAD · \`${head ?? "—"}\`\n\nGit tree · \`${tree ?? "—"}\``, lines.join("\n"), steps.join(" · ")].join("\n\n"),
            matches ? t("PR matches the checked tree") : t("PR has no matching checks")), ...fields(rest)];
    }
    if (isCommand(value)) {
        const sections = [];
        if (isText(value.stdout)) sections.push(code(value.stdout.trimEnd(), t("Output · exit code {code}", {code: value.exitCode}), "text"));
        if (isText(value.stderr)) sections.push(code(value.stderr.trimEnd(), t("Error output"), "text"));
        return sections.length > 0 ? sections : [markdown(t("No output · exit code {code}", {code: value.exitCode}))];
    }
    if (isObject(value) && isText(value.port) && hasOnly(value, ["port", "note", "by"]) && (value.by == null || value.by.kind)) {
        const sections = value.by ? [markdown(inline(value.port), decisionActor(value.by.kind))] : [];
        if (isText(value.note)) sections.push(markdown(value.note));
        return sections;
    }
    if (isText(value)) return [markdown(value)];
    if (isObject(value)) return fields(value);
    return [code(JSON.stringify(value, null, 2))];
}
