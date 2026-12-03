import assert from "node:assert/strict";
import {questionsByStep} from "../ui/attention.js";

const item = session=>({session,attempt:"attempt-"+session,step:"Team · "+session,status:"blocked",reason:"Question?"});
const run={id:"a",workflow:"fix",node:"team",workItem:{shortId:"h474",title:"Autofill"},attention:[item("ui"),item("db")]};
const second={...run,id:"b",attention:[item("design")]};
const other={...run,id:"c",workflow:"review"};
const runs=[run,second,other];
const inEditor=questionsByStep(runs,"fix",null).get("team");
assert.deepEqual(inEditor.map(q=>q.session),["ui","db","design"]);
assert.equal(inEditor[0].task,"h474 · Autofill");
assert.deepEqual(questionsByStep(runs,"review","a").get("team").map(q=>q.session),["ui","db"]);
assert.equal(questionsByStep([{...run,attention:[]},other],"fix",null).size,0);
console.log("PASS per-step questions, parallel sessions and workflow/run scope");
