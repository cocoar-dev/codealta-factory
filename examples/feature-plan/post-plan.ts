import * as run from 'run';
import * as source from 'source';

const planOut = run.Outputs.plan ?? {};
const markdown = typeof planOut.plan === 'string' && planOut.plan.trim().length > 0
  ? planOut.plan.trim()
  : (planOut.summary ?? 'Kein Plan-Text geliefert.');

const url = await source.Comment(markdown, { marker: 'plan' });
export const result = { port: 'next', output: { summary: url ? `Plan gepostet: ${url}` : 'Plan erstellt (kein Quellen-Kanal)' } };
