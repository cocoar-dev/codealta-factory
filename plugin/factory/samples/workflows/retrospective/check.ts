import * as run from 'run';
import * as factory from 'factory';

// The changed workflow as a run would start it, from the worktree of this run. No model.
const checked = await factory.Check(run.Inputs.workflow);

export const result = {
    port: checked.ok ? 'pass' : 'fail',
    output: checked.ok
        ? { summary: `'${run.Inputs.workflow}' can start.` }
        : { summary: `'${run.Inputs.workflow}' has faults: ` + checked.faults.join(' '), faults: checked.faults }
};
