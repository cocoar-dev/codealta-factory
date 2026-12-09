import * as agent from 'agent';
import * as run from 'run';

// A focused reviewer block. Always exits via "next"; its verdict is stored
// as output and readable by downstream blocks via run.Outputs.usability.
const answer = await agent.Ask(
  `Review the following task from a usability perspective. Do not read or modify any files.\n` +
  `Task: ${run.Task}\n` +
  `Reply with JSON only: {"ok": true or false, "note": "one short sentence"}`,
  { tier: "quick" });

function verdict(text: string) {
  const found = /\{[\s\S]*\}/.exec(text);
  return found ? JSON.parse(found[0]) : { ok: false, note: text };
}

export const result = answer.needsInput
  ? { port: "next", output: { ok: false, note: "Question: " + answer.needsInput } }
  : { port: "next", output: verdict(answer.text) };
