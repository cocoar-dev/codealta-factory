import * as run from 'run';
import * as cli from 'cli';
import * as factory from 'factory';

// The changed workflow as a run would start it, from the worktree of this run, and whether anything was changed. No model.
const name = run.Inputs.workflow;
const checked = await factory.Check(name);
const changed = (await cli.Run('git status --porcelain')).stdout.trim().length > 0;

export const result = !checked.found
    ? { port: 'nothing', output: { summary: `The files of '${name}' are not in the worktree: it is a shared workflow, or the repository does not hold it. Nothing can be changed here; the findings are in the result of diagnose.` } }
    : !checked.ok
        ? { port: 'fail', output: { summary: `'${name}' has faults: ` + checked.faults.join(' '), faults: checked.faults } }
        : !changed
            ? { port: 'nothing', output: { summary: 'Nothing was changed; the findings are in the result of diagnose.' } }
            : { port: 'pass', output: { summary: `'${name}' can start.` } };
