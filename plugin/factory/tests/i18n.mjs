import assert from "node:assert/strict";
import {readdirSync, readFileSync} from "node:fs";
import {german, language, said, t, translate} from "../ui/i18n.js";

const parameters = message => [...message.matchAll(/\{(\w+)\}/g)].map(match => match[1]).sort();
for (const [en, de] of Object.entries(german)) {
    assert.ok(de.trim(), en);
    assert.deepEqual(parameters(de), parameters(en), en);
    assert.equal(translate("en", en), en);
    assert.equal(translate("de", en), de);
}

// Every text the canvas shows has a German version.
// Every script of the canvas and the settings page, but the texts and the graph, which show no text of their own.
const scripts = readdirSync(new URL("../ui/", import.meta.url)).filter(file => file.endsWith(".js") && !["i18n.js", "graph.js", "styles.js"].includes(file));
const source = scripts.map(file => readFileSync(new URL("../ui/" + file, import.meta.url), "utf8")).join("\n");
for (const [, key] of source.matchAll(/\b(?:t|rich)\("([^"]+)"/g))
    assert.ok(Object.hasOwn(german, key), "Missing German translation: " + key);
for (const [, entries] of source.matchAll(/^(?:export )?const (?:names|hints|states)\s*=\s*\{([^\n]+)\};/gm))
    for (const [, key] of entries.matchAll(/:\s*"([^"]+)"/g))
        assert.ok(Object.hasOwn(german, key), "Missing German translation of a name: " + key);

globalThis.document = {documentElement: {lang: "de-AT"}};
assert.equal(language(), "de");
assert.equal(t("Save"), "Speichern");
assert.equal(t("Run {id}", {id: "abc"}), "Lauf abc");
assert.equal(said({de: "Den Port verbinden.", en: "Connect the port."}), "Den Port verbinden.");
assert.equal(said('{"de":"Auftrag eingeben.","en":"Enter a task."}'), "Auftrag eingeben.");
assert.equal(said("exit 1"), "exit 1");
assert.equal(said("{not json"), "{not json");
document.documentElement.lang = "en-GB";
assert.equal(t("Save"), "Save");
assert.equal(said({de: "Den Port verbinden.", en: "Connect the port."}), "Connect the port.");
document.documentElement.lang = "fr";
assert.equal(language(), "en");
console.log("PASS texts of the canvas in German and English");
