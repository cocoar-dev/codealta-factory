import * as cli from 'cli';
import * as run from 'run';

const pr = run.Source?.id;
const diff = pr ? await cli.Run(`gh pr diff ${pr}`) : await cli.Run('git diff origin/main...HEAD');
export const result = {
  port: 'next',
  output: {
    summary: pr ? `Diff für PR #${pr} geladen` : 'Lokaler Diff geladen',
    diff: diff.stdout
  }
};
