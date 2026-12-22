using Factory.Contracts;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Factory.Service;

// Internal only: the Bridge obtains this review from the authenticated host's interactive confirmation, not
// from command arguments. The reviewer attests to each still-open call shown for this particular scope.
internal sealed record StopReview(string VerifiedReviewer, string Reason, IReadOnlyCollection<string> OpenCalls, DateTime? EndedAt = null);

public sealed partial class RunEngine
{
    private const string StopPending = "pending", StopConfirmed = "confirmed", StopUncertain = "uncertain";
    private const string ManualScopeStopEvent = "invocation-stop-confirmed-by-person";

    private sealed record ScopeStop(string Id, string[] Scopes, BlockExecution[] Work);

    private sealed class GraphStep
    {
        public readonly List<BlockExecution> Started = [];
        public readonly List<(RunRow Run, string Block, Message Body)> Attention = [];
        public readonly List<ScopeStop> Stops = [];
        public readonly HashSet<string> ClosedScopes = [];
    }

    private static bool IsOpen(BlockRow row) => row.Status is BlockStatus.Running or BlockStatus.Asking or BlockStatus.Waiting;

    private async Task ChangeInvocationGraph(string runId, Func<FactoryDb, RunRow, GraphStep, Task<bool>> change)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        var step = new GraphStep();
        RunRow root;
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            if (await db.Runs.FindAsync(runId) is not { } found || !IsOpen(found) ||
                !FrozenInvocations(Definition(found))) return;
            var worked = found.Pause != null && await InvocationWorking(db, runId);
            if (!await change(db, found, step)) return;
            root = found;
            if (IsOpen(root)) await RefreshInvocationStatus(db, root);
            await db.SaveChangesAsync();
            if (worked && found.Pause != null && IsOpen(found) && !await InvocationWorking(db, runId)) ToldPaused(found, step.Attention);
            changed?.Invoke(root.Connection, root.Id, root.Project);
        }
        finally { gate.Release(); }
        foreach (var scope in step.ClosedScopes) CloseDeadline(runId, scope);
        WakeLockWaiters();
        // The committed stop fences off its subtree before any workers are signalled. Unrelated scopes can keep working.
        foreach (var stop in step.Stops) Background(() => FinishScopeStop(runId, stop));
        foreach (var execution in step.Started) Runner.Start(execution);
        Tell(step.Attention);
        if (IsOpen(root) && Owns(root)) Background(async () => await Checkpoint(root.Id, "wait"));
        if (root.Status == RunStatus.Finished)
        {
            if (Owns(root))
            {
                try { await Checkpoint(root.Id, "finish"); }
                catch (Exception error) when (error is FactoryException or IOException) { }
            }
            if (OnFinished != null)
            {
                try { await OnFinished(root); }
                catch (Exception) { }
            }
            await StartNext(root.Project);
        }
    }

    private static async Task RefreshInvocationStatus(FactoryDb db, RunRow root)
    {
        var invocations = await db.Invocations.Where(i => i.RunId == root.Id).ToListAsync();
        var rounds = await db.Blocks.Where(b => b.RunId == root.Id).OrderBy(b => b.Id).ToListAsync();
        // A query materializes tracked rows with their new values, but does not include newly added rounds.
        var current = rounds.Concat(db.Blocks.Local.Where(b => b.RunId == root.Id && db.Entry(b).State == EntityState.Added)).ToArray();
        var active = ActiveInvocationAttempts(invocations, current);
        var failed = current.FirstOrDefault(b => b.Status == BlockStatus.Failed && (b.InvocationId.Length == 0 || active.ContainsKey(b.InvocationId)));
        root.Status = failed == null ? RunStatus.Running : RunStatus.Blocked;
        root.Error = failed == null ? null : failed.InvocationId.Length == 0 ? failed.Reason
            : M("Ein Schritt eines Subflows ist gescheitert.", "A step in a subflow failed.").ToWire();
    }

    private static async Task FailGraph(FactoryDb db, RunRow root, GraphStep step, Frame frame, BlockRow row, Message reason, bool orError, bool record = true)
    {
        if (row.Status != BlockStatus.Done || frame.Invocation == null) Fail(row, reason);
        if (record) Record(db, root.Id, "failed", row.BlockId, row.Round, detail: reason.ToWire(), invocationId: frame.Id);
        if (frame.Invocation is not { } attempt)
        {
            step.Attention.Add((root, row.BlockId, reason));
            return;
        }

        var parent = await ReadFrame(db, root, attempt.ParentId);
        var caller = CallerOf(parent, attempt);
        var generic = InvocationFailed(attempt.BlockId);
        if (caller is { Status: BlockStatus.Running }) Fail(caller, generic);
        attempt.Status = RunStatus.Blocked;
        attempt.StopState = StopPending;
        var tree = await InvocationTree(db, root.Id, attempt.Id);
        var scopes = tree.Select(i => i.Id).ToArray();
        var mutations = await db.Calls.AsNoTracking().Where(c => c.RunId == root.Id && scopes.Contains(c.InvocationId) && c.Name == "cli.run").ToListAsync();
        attempt.ErrorPortPending = orError && !mutations.Any(MergeModule.BlocksAnotherMerge)
            && caller != null && parent?.Definition.Connects(attempt.BlockId, WorkflowDefinition.ErrorPort) == true;
        foreach (var child in tree.Where(i => i.Id != attempt.Id && i.Status is RunStatus.Running or RunStatus.Queued))
        {
            child.Status = RunStatus.Cancelled;
            child.StopState = StopPending;
            child.ErrorPortPending = false;
        }
        step.ClosedScopes.UnionWith(scopes);
        var rows = (await db.Blocks.Where(b => b.RunId == root.Id && scopes.Contains(b.InvocationId)).ToListAsync())
            .Concat(db.Blocks.Local.Where(b => b.RunId == root.Id && scopes.Contains(b.InvocationId) && db.Entry(b).State == EntityState.Added)).ToArray();
        // Include the failing worker (which is still unwinding) as well as work in other branches of this attempt.
        var work = rows.Where(b => IsOpen(b) || b == row).Select(BlockExecution.Of).ToArray();
        CancelRounds(rows.Where(r => IsOpen(r) || r.Status == BlockStatus.Paused));
        step.Started.RemoveAll(s => scopes.Contains(s.InvocationId));
        step.Attention.RemoveAll(n => scopes.Any(id => n.Block.StartsWith(id + "/", StringComparison.Ordinal)));
        step.Stops.Add(new ScopeStop(attempt.Id, scopes, work));
        // Parent-facing status never includes the argument values, child names, command output or underlying exception.
        step.Attention.Add(attempt.ParentId.Length == 0 ? (root, caller?.BlockId ?? "", generic)
            : (root, "", M("Ein innerer Subflow ist gescheitert.", "A nested subflow failed.")));
    }

    private static Message InvocationFailed(string block) => M($"Subflow '{block}' ist gescheitert.", $"Subflow '{block}' failed.");

    private static void Fail(BlockRow row, Message reason)
    {
        row.Status = BlockStatus.Failed;
        row.Reason = reason.ToWire();
        row.Question = row.QuestionUrl = null;
        row.EndedAt = DateTime.UtcNow;
    }

    private static void CancelRounds(IEnumerable<BlockRow> rows)
    {
        var now = DateTime.UtcNow;
        foreach (var row in rows) CancelRound(row, now);
    }

    private static async Task<List<FlowInvocationRow>> InvocationTree(FactoryDb db, string runId, string invocationId)
    {
        var all = await db.Invocations.Where(i => i.RunId == runId).ToListAsync();
        var byParent = all.ToLookup(i => i.ParentId);
        var tree = new List<FlowInvocationRow>();
        Visit(all.Single(i => i.Id == invocationId));
        return tree;

        void Visit(FlowInvocationRow node)
        {
            tree.Add(node);
            foreach (var child in byParent[node.Id]) Visit(child);
        }
    }

    private async Task FinishScopeStop(string runId, ScopeStop stop)
    {
        var drained = false;
        try { drained = await Runner.Drain(stop.Work).WaitAsync(StopWait); }
        catch (Exception) { /* A missing stop acknowledgement is not proof of termination. */ }
        await ChangeInvocationGraph(runId, async (db, root, step) =>
        {
            if (await db.Invocations.FindAsync(runId, stop.Id) is not { StopState: StopPending } attempt) return false;
            var tree = await InvocationTree(db, runId, attempt.Id);
            // Stopping a session watch is not stopping the agent. Calls without proof of an end remain in the journal.
            var confirmed = drained && !tree.Any(i => i.StopState == StopUncertain)
                && !await db.Calls.AnyAsync(c => c.RunId == runId && stop.Scopes.Contains(c.InvocationId) && c.EndedAt == null)
                && !await HasUncertainMerge(db.Calls.Where(c => c.RunId == runId && stop.Scopes.Contains(c.InvocationId)))
                && !await db.Events.AnyAsync(e => e.RunId == runId && stop.Scopes.Contains(e.InvocationId) && e.Kind == ManualScopeStopEvent);
            var route = attempt.ErrorPortPending;
            SetScopeStop(tree, confirmed);
            attempt.ErrorPortPending = false;
            Record(db, runId, confirmed ? "invocation-stop-confirmed" : "invocation-stop-uncertain", invocationId: attempt.Id);
            if (confirmed && route)
            {
                var parent = await ReadFrame(db, root, attempt.ParentId);
                var caller = CallerOf(parent, attempt);
                if (parent != null && caller is { Status: BlockStatus.Failed })
                    await Advance(db, root, step, parent, caller, WorkflowDefinition.ErrorPort,
                        ErrorResult(InvocationFailed(attempt.BlockId), root.Language));
            }
            return true;
        });
    }

    private static void SetScopeStop(IEnumerable<FlowInvocationRow> rows, bool confirmed)
    {
        foreach (var scope in rows.Where(i => i.StopState == StopPending))
        {
            scope.StopState = confirmed ? StopConfirmed : StopUncertain;
            scope.EndedAt = DateTime.UtcNow;
            scope.ErrorPortPending = false;
            if (confirmed) scope.LockHeld = false;
        }
    }

    private static async Task RecoverInvocationStops(FactoryDb db, string runId)
    {
        var pending = await db.Invocations.Where(i => i.RunId == runId && i.StopState == StopPending).ToListAsync();
        if (pending.Count == 0) return;
        SetScopeStop(pending, confirmed: false);
        foreach (var attempt in pending) Record(db, runId, "invocation-stop-uncertain", invocationId: attempt.Id);
        await db.SaveChangesAsync();
    }

    private static async Task MarkRootInvocationsStopping(FactoryDb db, string runId, bool ownsLiveWorkers)
    {
        var invocations = await db.Invocations.Where(i => i.RunId == runId && (i.Status != RunStatus.Finished ||
            db.Calls.Any(c => c.RunId == runId && c.InvocationId == i.Id && c.EndedAt == null))).ToListAsync();
        foreach (var child in invocations)
        {
            var neverStarted = child is { Status: RunStatus.Queued, State.Length: 0, AcquiredAt: null, LockHeld: false }
                && !await db.Blocks.AnyAsync(b => b.RunId == runId && b.InvocationId == child.Id)
                && !await db.CallsIn(runId, child.Id).AnyAsync()
                && !await db.Invocations.AnyAsync(i => i.RunId == runId && i.ParentId == child.Id);
            child.Status = RunStatus.Cancelled;
            // A new server's empty work list does not prove that the previous one's stop completed.
            if (neverStarted)
            {
                child.StopState = StopConfirmed;
                child.EndedAt = DateTime.UtcNow;
            }
            else if (child.StopState == null || child.StopState == StopPending && !ownsLiveWorkers)
            {
                child.StopState = ownsLiveWorkers ? StopPending : StopUncertain;
                if (!ownsLiveWorkers) child.EndedAt = DateTime.UtcNow;
            }
            child.ErrorPortPending = false;
        }
        CancelRounds((await db.Blocks.Where(b => b.RunId == runId).ToListAsync()).Where(r => IsOpen(r) || r.Status == BlockStatus.Paused));
    }

    internal static async Task KeepUnconfirmedInvocationWork(FactoryDb db, RunRow root)
    {
        var scopes = db.Invocations.Where(i => i.RunId == root.Id);
        if (await scopes.AnyAsync(i => i.StopState == StopPending || i.StopState == StopUncertain)
            || root.ScopedStop && root.StopReviewedAt == null && root.Cancellation is StopPending or StopUncertain)
            throw new FactoryException(M("Lauf und Worktrees bleiben erhalten, bis das Arbeitsende der Subflows bestätigt ist.",
                "Keep the run and its worktrees until the invocation work is confirmed stopped."));
    }

    internal async Task ConfirmInvocationStopped(string runId, string invocationId, StopReview review)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var root = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            if (rootStopsInFlight.ContainsKey(runId)) throw new InvalidOperationException("The root stop is still pending.");
            if (await db.Invocations.FindAsync(runId, invocationId) is not { StopState: StopUncertain } scope)
                throw new InvalidOperationException("Only work with an uncertain stop can be confirmed.");
            var tree = await InvocationTree(db, runId, invocationId);
            if (tree.Any(i => i.Id != invocationId && !ScopeIsStopped(i)))
                throw new InvalidOperationException("Review each unsettled descendant before confirming this attempt.");
            await RecordStopReview(db, root, scope.Id, scope.EndedAt, review, ManualScopeStopEvent);
            scope.StopState = StopConfirmed;
            scope.EndedAt = DateTime.UtcNow;
            scope.ErrorPortPending = false;
            if (root.Status != RunStatus.Cancelled) scope.LockHeld = false;
            await db.SaveChangesAsync();
            changed?.Invoke(root.Connection, root.Id, root.Project);
        }
        finally { gate.Release(); }
        WakeLockWaiters();
    }

    internal async Task ConfirmRootStopped(string runId, StopReview review)
    {
        string project;
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var root = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            if (rootStopsInFlight.ContainsKey(runId) ||
                root is not { Status: RunStatus.Cancelled, ScopedStop: true, Cancellation: StopUncertain, StopReviewedAt: null })
                throw new InvalidOperationException("Only a cancelled invocation run with an uncertain root stop can be reviewed.");
            var scopes = await db.Invocations.Where(i => i.RunId == runId).ToListAsync();
            if (scopes.Any(i => !ScopeIsStopped(i)))
                throw new InvalidOperationException("Review every unsettled invocation before confirming the root stop.");
            await RecordStopReview(db, root, "", root.EndedAt, review, "root-stop-reviewed");
            foreach (var scope in scopes) scope.LockHeld = false;
            root.StopReviewedAt = UtcNow;
            project = root.Project;
            // Leave Cancellation=uncertain: cleanup, queues and locks can now proceed, but the worker still has
            // no terminal result that was established by the runtime.
            await db.SaveChangesAsync();
            changed?.Invoke(root.Connection, root.Id, root.Project);
        }
        finally { gate.Release(); }
        WakeLockWaiters();
        await StartNext(project);
    }

    private static bool ScopeIsStopped(FlowInvocationRow scope) =>
        scope.Status == RunStatus.Finished || scope.StopState == StopConfirmed;

    private async Task RecordStopReview(FactoryDb db, RunRow root, string scope, DateTime? endedAt, StopReview review, string kind)
    {
        if (string.IsNullOrWhiteSpace(review.VerifiedReviewer) || string.IsNullOrWhiteSpace(review.Reason))
            throw new InvalidOperationException("A verified person must confirm the stopped work and record the reason.");
        if (endedAt == null || review.EndedAt != endedAt)
            throw new InvalidOperationException("Review the current stop, not an earlier stop of this execution.");
        if (await HasUncertainMerge(db.CallsIn(root.Id, scope))) throw MergeModule.EarlierMerge();
        var open = await db.CallsIn(root.Id, scope).Where(c => c.EndedAt == null).Select(c => c.Key).OrderBy(k => k).ToArrayAsync();
        if (open.Any(sendingAnswers.ContainsKey))
            throw new InvalidOperationException("An answer is still being submitted. Review the stop after its delivery attempt returns.");
        if (!open.SequenceEqual(review.OpenCalls.Order(StringComparer.Ordinal)))
            throw new InvalidOperationException("The review must identify every open call in this scope and no others.");
        Record(db, root.Id, kind, by: new RunOrigin("human-stop-review", review.VerifiedReviewer),
            detail: JsonSerializer.Serialize(new { endedAt, reason = review.Reason.Trim(), openCalls = open }, WorkflowDefinition.Json), invocationId: scope);
    }
}
