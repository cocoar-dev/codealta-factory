// What the output of a block says, as sections to read: text as Markdown, the rest as code. The service keeps an
// output as JSON; its shape follows the type of the block:
// - agent: the object of its result without the port, such as {summary, plan};
// - command: {exitCode, stdout, stderr};
// - wait: {port, note};
// - script and flow: whatever the script or subflow gave.
// A section is {kind: "markdown" | "code", title, content, language}; title null for the main text.
import {t} from "./i18n.js";

const markdown = (content, title = null) => ({kind: "markdown", title, content});
const code = (content, title = null, language = "json") => ({kind: "code", title, content, language});
const isText = value => typeof value === "string" && value.trim() !== "";
const isTextList = value => Array.isArray(value) && value.length > 0 && value.every(isText);

function fields(object) {
    const sections = [];
    if (isText(object.summary)) sections.push(markdown(object.summary));
    for (const [key, value] of Object.entries(object)) {
        if (key === "summary" || value == null || value === "") continue;
        if (isText(value)) sections.push(markdown(value, key));
        else if (isTextList(value)) sections.push(markdown(value.map(item => "- " + item.trim()).join("\n"), key));
        else sections.push(code(JSON.stringify(value, null, 2), key));
    }
    return sections;
}

export function sectionsOf(type, text) {
    if (text == null || text === "") return [];
    let value;
    try { value = JSON.parse(text); } catch { return [code(text, null, "text")]; }
    if (type === "command" && value && typeof value === "object" && "exitCode" in value) {
        const sections = [];
        if (isText(value.stdout)) sections.push(code(value.stdout.trimEnd(), t("Output · exit code {code}", {code: value.exitCode}), "text"));
        if (isText(value.stderr)) sections.push(code(value.stderr.trimEnd(), t("Error output"), "text"));
        return sections.length > 0 ? sections : [markdown(t("No output · exit code {code}", {code: value.exitCode}))];
    }
    if (type === "wait" && value && typeof value === "object" && "port" in value) return isText(value.note) ? [markdown(value.note)] : [];
    if (isText(value)) return [markdown(value)];
    if (value && typeof value === "object" && !Array.isArray(value)) return fields(value);
    return [code(JSON.stringify(value, null, 2))];
}
