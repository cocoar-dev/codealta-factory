import * as run from 'run';
import * as source from 'source';

const synth = run.Outputs.synthesize ?? {};
const body = typeof synth.review === 'string' && synth.review.trim().length > 0
  ? synth.review.trim()
  : (synth.summary ?? 'Review completed.');

const url = await source.Comment(body, { marker: 'review' });
export const result = { port: 'next', output: { summary: url ? `Review posted: ${url}` : 'Review created (no source channel)' } };
