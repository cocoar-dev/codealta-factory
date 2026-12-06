import * as agent from 'agent';
import * as run from 'run';

// Ein Reviewer mit einem Schwerpunkt. Der Baustein endet immer mit dem Port "next";
// sein Urteil ist die Ausgabe, die spätere Bausteine über run.Outputs.security lesen.
const answer = await agent.Ask(
  `Du prüfst einen Auftrag aus Sicht der Sicherheit. Lies keine Dateien und ändere nichts.\n` +
  `Auftrag: ${run.Task}\n` +
  `Antworte nur mit JSON: {"ok": true oder false, "note": "ein kurzer Satz"}`,
  { tier: "quick" });

function verdict(text: string) {
  const found = /\{[\s\S]*\}/.exec(text);
  return found ? JSON.parse(found[0]) : { ok: false, note: text };
}

export const result = answer.NeedsInput
  ? { port: "next", output: { ok: false, note: "Rückfrage: " + answer.NeedsInput } }
  : { port: "next", output: verdict(answer.Text) };
