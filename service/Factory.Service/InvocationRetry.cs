using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

internal sealed record InvocationRetryReview(string InvocationId, int Attempt, string[] Effects, string Confirmation);

public sealed partial class RunEngine
{
    // The scoped control path binds this preview to the explicitly selected attempt; it never includes private outputs.
    internal async Task<InvocationRetryReview> PreviewInvocationRetry(string runId, string parentId, string block, int round)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var root = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            return (await RetryCandidate(db, root, parentId, block, round)).Review;
        }
        finally { gate.Release(); }
    }

    internal async Task RetryInvocation(string runId, string parentId, string block, int round, string? confirmation = null)
    {
        if (!await IsScopedRun(runId)) throw new InvalidOperationException("The run has no frozen subflows.");
        await ChangeInvocationGraph(runId, async (db, root, step) =>
        {
            var (caller, review) = await RetryCandidate(db, root, parentId, block, round);
            if (confirmation != null && !string.Equals(confirmation, review.Confirmation, StringComparison.Ordinal))
                throw new InvalidOperationException("The retry review changed. Preview the attempt again.");
            if (review.Effects.Length != 0 && confirmation == null)
                throw new InvalidOperationException("Confirm the retry review before repeating work that may have had effects.");
            caller.CallAttempt++;
            caller.Status = BlockStatus.Running;
            caller.Reason = null;
            caller.EndedAt = null;
            Record(db, root.Id, "invocation-retry", caller.BlockId, caller.Round,
                detail: $"attempt {review.Attempt + 1}; replaces {review.InvocationId}", invocationId: parentId);
            step.Started.Add(BlockExecution.Of(caller));
            return true;
        });
    }

    private async Task<(BlockRow Caller, InvocationRetryReview Review)> RetryCandidate(FactoryDb db,
        RunRow root, string parentId, string block, int round)
    {
        if (!FrozenInvocations(Definition(root)) || !IsOpen(root) ||
            await ReadFrame(db, root, parentId) is not { } parent ||
            parent.Rounds.SingleOrDefault(r => r.BlockId == block && r.Round == round) is not { Status: BlockStatus.Failed, BookmarkId: not null } caller ||
            parent.Definition.Block(block).Type != "flow")
            throw new InvalidOperationException("There is no failed invocation at this active caller.");
        var attempt = await Attempts(db, root.Id, parentId, block, round).SingleOrDefaultAsync(i => i.Attempt == caller.CallAttempt);
        if (attempt is not { Status: RunStatus.Blocked, StopState: StopConfirmed })
            throw new InvalidOperationException("The previous invocation must have a confirmed stop before it can be retried.");
        var tree = await InvocationTree(db, root.Id, attempt.Id);
        if (tree.Any(i => i.Status == RunStatus.Running || i.StopState is StopPending or StopUncertain))
            throw new InvalidOperationException("Some work of the previous invocation has not been confirmed stopped.");
        var ids = tree.Select(i => i.Id).ToArray();
        var rounds = await db.Blocks.AsNoTracking().Where(b => b.RunId == root.Id && ids.Contains(b.InvocationId)).OrderBy(b => b.Id).ToListAsync();
        var calls = await db.Calls.AsNoTracking().Where(c => c.RunId == root.Id && ids.Contains(c.InvocationId)).OrderBy(c => c.Key).ToListAsync();
        if (calls.Any(MergeModule.BlocksAnotherMerge)) throw MergeModule.EarlierMerge();
        var definitions = tree.ToDictionary(i => i.Id, Definition);
        // Shell and agent work can also act outward. Even a failed or stopped round is potentially effective.
        var effects = rounds.Where(b => !b.NotRun && MayHaveEffects(definitions[b.InvocationId].Block(b.BlockId)))
            .Select(b => $"{b.InvocationId}/{b.BlockId}#{b.Round}: {definitions[b.InvocationId].Block(b.BlockId).Type} ({b.Status})")
            .Concat(calls.Where(c => c.Name != "block.inputs").Select(c => $"{c.Key}: {c.Name} ({(c.EndedAt == null ? "end was unverified" : "recorded")})"))
            .ToArray();
        var seen = JsonSerializer.Serialize(new
        {
            run = root.Id, root.Worktree, root.TargetCommit, root.SourceKey,
            parentId, block, round, caller.BookmarkId, attempt = attempt.Id, caller.CallAttempt,
            scopes = tree.OrderBy(i => i.Id).Select(i => new { i.Id, i.Definition, i.Inputs, i.Status, i.StopState, i.EndedAt }),
            rounds = rounds.Select(b => new { b.Id, b.Status, b.Output, b.StartedAt, b.EndedAt }),
            calls = calls.Select(c => new { c.Key, c.Argument, c.Result, c.State, c.StartedAt, c.EndedAt })
        }, WorkflowDefinition.Json);
        var confirmation = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seen)));
        return (caller, new InvocationRetryReview(attempt.Id, attempt.Attempt, effects, confirmation));
    }

    private static bool MayHaveEffects(BlockDefinition block) =>
        block.Type is "command" or "checks" or "script" or "agent" or "git" or "github" or "merge" or "labels" or "comment"
        || block.Type == "wait" && (block.DecisionMode == "agent" || block.Summarize == true);
}
