import * as run from 'run';
import * as factory from 'factory';

// The counts of the workflow this retrospective looks at, over the runs of the last days. No model.
const workflow = run.Inputs.workflow;
const days = Number(run.Inputs.days || 30);
const stats = await factory.Stats({ workflow, days });
const found = stats.workflows.length > 0 ? stats.workflows[0] : null;

export const result = {
    port: 'next',
    output: found
        ? { summary: `${found.counts.runs} runs of ${found.workflow} in ${days} days, work was sent back ${found.counts.sentBack} times, in ${found.counts.runsWithRework} of them.`, stats: found }
        : { summary: `No runs of '${workflow}' in the last ${days} days.` }
};
