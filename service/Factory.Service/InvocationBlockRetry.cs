using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

internal sealed record BlockRetryReview(string InvocationId, string BlockId, int Round, string[] Replays, string Confirmation);

public sealed partial class RunEngine
{
    private sealed record BlockRetryCandidate(FlowInvocationRow Scope, BlockRow Caller, BlockRow Target,
        BlockRow[] Stopped, CallRow[] Replay, BlockRetryReview Review);

    internal async Task<BlockRetryReview> PreviewInvocationBlockRetry(BlockExecution execution)
    {
        var gate = gates.GetOrAdd(execution.RunId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            return (await FindBlockRetry(db, execution)).Review;
        }
        finally { gate.Release(); }
    }

    internal async Task RetryInvocationBlock(BlockExecution execution, string? confirmation = null, RunOrigin? by = null)
    {
        var gate = gates.GetOrAdd(execution.RunId, _ => new SemaphoreSlim(1, 1));
        BlockExecution[] workers;
        FlowInvocationRow resumed;
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var root = await db.Runs.FindAsync(execution.RunId) ?? throw NoRun(execution.RunId);
            var candidate = await FindBlockRetry(db, execution);
            if (candidate.Stopped.Any(r => r.NotRun) && !IsPerson(by))
                throw new FactoryException(RetryByPerson(root.Id, candidate.Target.BlockId, Definition(candidate.Scope)));
            if (confirmation != null && !string.Equals(confirmation, candidate.Review.Confirmation, StringComparison.Ordinal))
                throw new InvalidOperationException("The block retry review changed. Preview it again.");
            if (candidate.Replay.Length > 0 && confirmation == null)
                throw new InvalidOperationException("Confirm which failed calls can be repeated before retrying this block.");
            resumed = candidate.Scope;
            await lockAdmission.WaitAsync();
            try
            {
                if (DeadlinePassed(resumed)) throw new InvalidOperationException("The original invocation deadline has expired.");
                if (resumed.LockName is { } name && resumed.LockProject is { } project)
                {
                    var named = NamedInvocations(db, project, name);
                    if (blockLeases.Contains((project, name)) || await named.AnyAsync(i => i.LockHeld) ||
                        await EligibleWaiters(db, named).AnyAsync())
                        throw new InvalidOperationException("The original lock cannot be reacquired while another execution holds or awaits it.");
                    resumed.LockHeld = true;
                }

                // Retire only the reviewed replays (including the old observations of a refused merge).
                // The rest of the journal remains reusable at the same keys.
                foreach (var call in candidate.Replay)
                {
                    db.Calls.Remove(call);
                    db.Calls.Add(new CallRow
                    {
                        Key = $"{call.Key}/retired-{execution.WorkGeneration}", RunId = call.RunId, InvocationId = call.InvocationId,
                        Name = call.Name, Argument = call.Argument, Result = call.Result, State = call.State,
                        StartedAt = call.StartedAt, EndedAt = call.EndedAt
                    });
                }
                var now = UtcNow;
                var definition = Definition(resumed);
                var history = await db.Events.AsNoTracking().Where(e => e.RunId == root.Id && e.InvocationId == resumed.Id).ToListAsync();
                foreach (var row in candidate.Stopped)
                {
                    foreach (var wait in InvocationMeasurements.Waiting(row, definition.Block(row.BlockId), history, now))
                        Record(db, root.Id, InvocationMeasurements.RetiredWait, row.BlockId, row.Round,
                            detail: JsonSerializer.Serialize(wait, WorkflowDefinition.Json), invocationId: resumed.Id);
                    row.WorkGeneration++;
                    row.Status = root.Pause != null && row != candidate.Target ? BlockStatus.Paused : Idle(definition, row.BlockId);
                    row.Reason = row.Question = row.QuestionUrl = null;
                    row.StartedAt = now;
                    row.EndedAt = null;
                    row.NotRun = false;
                    row.NeverBegan = false;
                }
                workers = candidate.Stopped.Where(r => r.Status != BlockStatus.Paused).Select(BlockExecution.Of).ToArray();
                resumed.Status = RunStatus.Running;
                resumed.StopState = null;
                resumed.EndedAt = null;
                candidate.Caller.Status = BlockStatus.Running;
                candidate.Caller.Reason = null;
                candidate.Caller.EndedAt = null;
                Record(db, root.Id, "invocation-block-retry", candidate.Target.BlockId, candidate.Target.Round, by,
                    detail: JsonSerializer.Serialize(new { previousGeneration = execution.WorkGeneration, replays = candidate.Review.Replays },
                        WorkflowDefinition.Json), invocationId: resumed.Id);
                await RefreshInvocationStatus(db, root);
                await db.SaveChangesAsync();
                ScheduleDeadline(resumed);
            }
            finally { lockAdmission.Release(); }
            changed?.Invoke(root.Connection, root.Id, root.Project);
        }
        finally { gate.Release(); }
        foreach (var worker in workers) Runner.Start(worker);
    }

    private async Task<BlockRetryCandidate> FindBlockRetry(FactoryDb db, BlockExecution execution)
    {
        if (execution.IsRoot || await db.Runs.FindAsync(execution.RunId) is not { } root || !IsOpen(root) ||
            !FrozenInvocations(Definition(root)) ||
            await db.Invocations.FindAsync(execution.RunId, execution.InvocationId) is not { Status: RunStatus.Blocked, StopState: StopConfirmed } scope ||
            await ReadFrame(db, root, scope.ParentId) is not { } parent ||
            CallerOf(parent, scope) is not { Status: BlockStatus.Failed } caller ||
            DeadlinePassed(scope))
            throw new InvalidOperationException("The original call must still be waiting on a confirmed, unexpired attempt.");
        var rows = await db.RoundsIn(root.Id, scope.Id).ToListAsync();
        var target = rows.SingleOrDefault(r => r.BlockId == execution.BlockId && r.Round == execution.Round && execution.Matches(r));
        var definition = Definition(scope);
        if (target is not { Status: BlockStatus.Failed, BookmarkId: not null } ||
            definition.Block(target.BlockId).Type == "flow" && !await IsUnstartedInvocationRound(db, target) ||
            rows.Any(r => r != target && r.Status == BlockStatus.Failed))
            throw new InvalidOperationException("The block is not the failed, bookmarked work of this attempt.");
        var stopped = rows.Where(r => r == target || r.Status == BlockStatus.Cancelled).ToArray();
        if (stopped.Any(r => r.BookmarkId == null || r != target && definition.Block(r.BlockId).Type == "flow"))
            throw new InvalidOperationException("This attempt has stopped nested or unaddressable work. Review a retry of the entire call.");
        var calls = await db.CallsIn(root.Id, scope.Id).OrderBy(c => c.Key).ToListAsync();
        var byRound = stopped.Select(r => (Row: r, Calls: calls.Where(c => IsCurrentCall(c, BlockExecution.Of(r))).ToArray())).ToArray();
        if (byRound.Any(group => group.Calls.Any(MergeModule.BlocksAnotherMerge))) throw MergeModule.EarlierMerge();
        if (byRound.Any(group => group.Calls.Any(c => (c.Result == null || c.EndedAt == null) && !MergeModule.RejectedIntent(c))))
            throw new InvalidOperationException("Unanswered work cannot be replayed as a block retry. Review a retry of the entire call.");
        if (byRound.Any(group => definition.Block(group.Row.BlockId).Type == "checks" && group.Calls.Any(c => c.Name == "cli.run" && Succeeded(c))))
            throw new InvalidOperationException("Saved check results need fresh revision verification. Review a retry of the entire call.");
        var targetCalls = byRound.Single(group => group.Row == target).Calls;
        // A new merge attempt needs its own remote checks and post-merge observation. In
        // particular, don't replay an older OPEN observation after the replacement merge.
        var freshMerge = definition.Block(target.BlockId).Type == "merge" && targetCalls.Any(MergeModule.RejectedIntent);
        var replay = targetCalls.Where(c => c.Name == "cli.run" && (freshMerge || MergeModule.RejectedIntent(c) || !Succeeded(c))).ToArray();
        var descriptions = replay.Select(c => c.Key).ToArray();
        var evidence = JsonSerializer.Serialize(new
        {
            run = root.Id, root.Worktree, scope.Id, scope.Attempt, scope.StopState, scope.EndedAt, scope.Deadline, execution.Key,
            execution.WorkGeneration, caller.BookmarkId,
            stopped = stopped.OrderBy(r => r.Id).Select(r => new { r.Id, r.BookmarkId, r.Status, r.NotRun, r.CallAttempt, r.WorkGeneration }),
            calls = byRound.SelectMany(g => g.Calls).OrderBy(c => c.Key).Select(c => new { c.Key, c.Argument, c.Result, c.State, c.StartedAt, c.EndedAt })
        }, WorkflowDefinition.Json);
        var token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(evidence)));
        return new(scope, caller, target, stopped, replay, new(scope.Id, target.BlockId, target.Round, descriptions, token));
    }

    internal static bool IsCurrentCall(CallRow call, BlockExecution block)
    {
        var prefix = block.Key + "/";
        // Retired call rows have an extra suffix and are history, never inputs to the retry.
        return call.Key.StartsWith(prefix, StringComparison.Ordinal) && call.Key.AsSpan(prefix.Length).IndexOf('/') < 0;
    }
}
