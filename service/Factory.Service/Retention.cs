using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// Removes the finished and cancelled runs that are past the days their workflow keeps them (keepRuns, 30 when it says
// nothing, 0 for good), with their worktrees, those of their further repositories too. What the workflow says now
// counts, read from its file; the definition the run started with when the file is gone. A run with a worktree git does
// not remove, as one with changes not committed, stays with it, so that no work is lost and the list of runs still
// shows it; the others of its worktrees go.
// The facts of a run it removes stay (Facts.cs) for keepFacts days after the run started, 0 for good: the counts of
// its workflow go on reading them.
public sealed class Retention(FactoryStore store, RunEngine engine, IClientTransport transport, string sharedRoot, TimeProvider clock, int keepFacts = 365)
{
    // A run that finished has its work on its branch and its results in its rows: its worktree goes at once, when
    // git removes it (its branch too once origin has its work, see Git.RemoveWorktree), and its sessions are
    // archived, unless its workflow keeps them. A run that failed or was cancelled keeps both, for a retry and to see
    // what happened, until its days are over.
    public async Task Finished(RunRow run)
    {
        var definition = System.Text.Json.JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition, WorkflowDefinition.Json);
        if (definition == null) return;
        if (definition.KeepWorktree != true && await engine.HasWorktree(run))
        {
            try { await engine.CleanupWorktree(run.Id); }
            catch (Exception error) when (error is not OperationCanceledException) { }
        }
        if (definition.KeepSessions == true) return;
        if (!await Archive(run))
        {
            // Its CodeAlta is away: archiving waits until it connects again.
            await using var db = store.Open();
            if (await db.Runs.FindAsync(run.Id) is { } row) { row.ArchivePending = true; await db.SaveChangesAsync(); }
        }
    }

    // The sessions of the run's agents are archived; false when its CodeAlta could not be reached.
    private async Task<bool> Archive(RunRow run)
    {
        string[] sessions;
        await using (var db = store.Open())
            sessions = await db.Blocks.Where(b => b.RunId == run.Id && b.Session != null && b.CarriedFrom == null).Select(b => b.Session!).Distinct().ToArrayAsync();
        return sessions.Length == 0 || await transport.ArchiveSessions(run.Connection, run.Project, sessions);
    }

    // A CodeAlta connected again: the sessions of its runs that finished while it was away are archived now.
    public async Task Reconnected(string connection)
    {
        List<RunRow> pending;
        await using (var db = store.Open())
            pending = await db.Runs.AsNoTracking().Where(r => r.ArchivePending && r.Connection == connection).ToListAsync();
        foreach (var run in pending)
        {
            if (!await Archive(run)) return;
            await using var db = store.Open();
            if (await db.Runs.FindAsync(run.Id) is { } row) { row.ArchivePending = false; await db.SaveChangesAsync(); }
        }
    }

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
        var reasons = new Dictionary<string, Message>();
        var keeps = new Dictionary<(string, string), int>();
        foreach (var run in over)
        {
            token.ThrowIfCancellationRequested();
            var keep = days ?? (keeps.TryGetValue((run.ProjectDirectory, run.Workflow), out var known) ? known : keeps[(run.ProjectDirectory, run.Workflow)] = KeepOf(run));
            if (days == null && keep == 0 || (run.EndedAt ?? run.CreatedAt).AddDays(keep) > now) continue;
            try
            {
                // This guard matters even without a worktree: a private outstanding call must not
                // be archived or lose its audit rows when a cancelled root is swept.
                await using (var db = store.Open()) await RunEngine.KeepUnconfirmedInvocationWork(db, run);
                if (await engine.HasWorktree(run)) await engine.CleanupWorktree(run.Id);
                if (run.ArchivePending) await Archive(run);
                await engine.DeleteRun(run.Id, keepFacts: true);
                removed.Add(run.Id);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                kept.Add(run.Id);
                reasons[run.Id] = error is IHasText said ? said.Text : Message.Same(error.Message);
            }
        }
        if (keepFacts > 0)
        {
            await using var db = store.Open();
            var before = now.AddDays(-keepFacts);
            await db.Facts.Where(f => f.CreatedAt < before && (project == null || f.Project == project)).ExecuteDeleteAsync(token);
        }
        return new RunCleanup([.. removed], [.. kept], reasons);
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
