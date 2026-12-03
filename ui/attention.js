// The workflow editor combines its runs. A run view only shows that run's sessions.
export function questionsByStep(runs,workflow,runId) {
    const groups=new Map();
    for (const run of runs) {
        if (runId ? run.id!==runId : run.workflow!==workflow) continue;
        for (const item of run.attention || []) {
            if (!groups.has(run.node)) groups.set(run.node,[]);
            groups.get(run.node).push({runId:run.id,
                task:run.workItem ? run.workItem.shortId+" · "+run.workItem.title :
                    run.issue ? "#"+run.issue.number+" · "+run.issue.title : run.task,
                ...item});
        }
    }
    return groups;
}
