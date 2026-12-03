import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import {german, language, t, translate} from "../ui/i18n.js";

const parameters = message => [...message.matchAll(/\{(\w+)\}/g)].map(match=>match[1]).sort();
for (const [en,de] of Object.entries(german)) {
    assert.ok(de.trim(), en);
    assert.deepEqual(parameters(de),parameters(en),en);
    assert.equal(translate("en",en),en);
    assert.equal(translate("de",en),de);
}
for (const file of ["factory","pool","modelProfiles","learning","report"]) {
    const source=readFileSync(new URL("../ui/"+file+".js",import.meta.url),"utf8");
    for (const [,key] of source.matchAll(/\bt\("([^"]+)"/g))
        assert.ok(Object.hasOwn(german,key), "Missing German translation in "+file+": "+key);
    for (const [,entries] of source.matchAll(/^const (?:names|labels|states|descriptions)\s*=\s*\{([^\n]+)\};/gm))
        for (const [,key] of entries.matchAll(/:\s*"([^"]+)"/g))
            assert.ok(Object.hasOwn(german,key), "Missing metadata translation: "+key);
}

globalThis.document = {documentElement:{lang:"de-AT"}};
assert.equal(language(),"de");
assert.equal(t("Yes/no gateway"),"Ja/Nein-Gateway");
assert.equal(t("Approve revision {revision}",{revision:7}),"Revision 7 freigeben");
const name = 'My {workflow} · $& · „Approve“';
assert.ok(t("Archive “{name}”? Previous runs will remain available.",{name}).includes(name));
document.documentElement.lang="en-GB";
assert.equal(t("Yes/no gateway"),"Yes/no gateway");
assert.equal(t("Approve revision {revision}",{revision:7}),"Approve revision 7");
document.documentElement.lang="fr";
assert.equal(language(),"en");
assert.equal(t(undefined),undefined);
console.log("PASS DE/EN labels, parameters, canvas language changes and fallback");
