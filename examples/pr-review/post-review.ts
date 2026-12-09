import * as run from 'run';
import * as source from 'source';

const synth = run.Outputs.synthesize ?? {};
const body = typeof synth.review === 'string' && synth.review.trim().length > 0
  ? synth.review.trim()
  : (synth.summary ?? 'Review abgeschlossen.');

const url = await source.Comment(body, { marker: 'review' });
export const result = { port: 'next', output: { summary: url ? `Review gepostet: ${url}` : 'Review erstellt (kein Quellen-Kanal)' } };
