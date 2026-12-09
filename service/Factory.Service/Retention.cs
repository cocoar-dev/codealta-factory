using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// Removes the finished and cancelled runs that are past the days their workflow keeps them (keepRuns, 30 when it says
// nothing, 0 for good), with their worktrees. What the workflow says now counts, read from its file; the definition
// the run started with when the file is gone. A run whose worktree git does not remove, as one with changes not
// committed, stays with it, so that no work is lost and the list of runs still shows it.
public sealed class Retention(FactoryStore store, RunEngine engine, string sharedRoot, TimeProvider clock)
{
    // project: only its runs; days: the age past which a run goes, for every workflow, instead of what each one says.
    public async Task<RunCleanup> Sweep(string? project = null, int? days = null, CancellationToken token = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        List<RunRow> over;
        await using (var db = store.Open())
            over = await db.Runs.Where(r => (r.Status == RunStatus.Finished || r.Status == RunStatus.Cancelled) && (project == null || r.Project == project))
                .ToListAsync(token);
        var removed = new List<string>();
        var kept = new List<string>();
        var keeps = new Dictionary<(string, string), int>();
        foreach (var run in over)
        {
            token.ThrowIfCancellationRequested();
            var keep = days ?? (keeps.TryGetValue((run.ProjectDirectory, run.Workflow), out var known) ? known : keeps[(run.ProjectDirectory, run.Workflow)] = KeepOf(run));
            if (days == null && keep == 0 || (run.EndedAt ?? run.CreatedAt).AddDays(keep) > now) continue;
            if (!string.IsNullOrEmpty(run.Worktree))
            {
                try { await engine.CleanupWorktree(run.Id); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    kept.Add(run.Id);
                    continue;
                }
            }
            await engine.DeleteRun(run.Id);
            removed.Add(run.Id);
        }
        return new RunCleanup([.. removed], [.. kept]);
    }

    private int KeepOf(RunRow run)
    {
        try
        {
            var folder = WorkflowFiles.Folder(run.Workflow, run.ProjectDirectory, sharedRoot);
            if (Directory.Exists(folder)) return WorkflowFiles.Read(folder, sharedRoot: sharedRoot).Definition.KeepRuns ?? WorkflowDefinition.DefaultKeepRuns;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or WorkflowException or System.Text.Json.JsonException) { }
        try { return System.Text.Json.JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition, WorkflowDefinition.Json)?.KeepRuns ?? WorkflowDefinition.DefaultKeepRuns; }
        catch (System.Text.Json.JsonException) { return WorkflowDefinition.DefaultKeepRuns; }
    }
}
