import assert from "node:assert/strict";
import {receiveDraft,resolveDraft} from "../ui/draft.js";

const original={context:"",nodes:[{id:"check",prompt:"Test",x:0}],edges:[]};
const initial=receiveDraft(null,{graph:original,draftVersion:"v1"});
const changed={...initial,graph:{...original,nodes:[{id:"check",prompt:"Test",x:120}]}};
const accepted={...original,nodes:[{id:"check",prompt:"Test /tools/test",x:0}]};
const merged=receiveDraft(changed,{graph:accepted,draftVersion:"v2"});
assert.deepEqual(merged.graph.nodes,[{id:"check",prompt:"Test /tools/test",x:120}]);
assert.equal(merged.version,"v2");
const editBoth={...changed,graph:{...original,nodes:[{id:"check",prompt:"Test manuell",x:120}]}};
const conflict=receiveDraft(editBoth,{graph:accepted,draftVersion:"v2"});
assert.ok(conflict.conflicts.length);
assert.equal(resolveDraft(conflict,false).graph.nodes[0].prompt,"Test manuell");
assert.deepEqual(resolveDraft(conflict,true).graph,merged.graph);
console.log("PASS offene Editoränderungen und konkurrierende Lernfreigabe");
