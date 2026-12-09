import * as cli from 'cli';
import * as run from 'run';

const pr = run.Source?.id;
const diff = pr ? await cli.Run(`gh pr diff ${pr}`) : await cli.Run('git diff origin/main...HEAD');
export const result = {
  port: 'next',
  output: {
    summary: pr ? `Loaded diff for PR #${pr}` : 'Loaded local diff',
    diff: diff.stdout
  }
};
