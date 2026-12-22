using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public sealed partial class RunEngine
{
    private sealed class RunWork(WorkflowDefinition root, List<BlockRow> rows, List<FlowInvocationRow> attempts, List<CallRow> calls)
    {
        private readonly Dictionary<string, FlowInvocationRow> scopes = attempts.ToDictionary(i => i.Id);
        private readonly Dictionary<string, WorkflowDefinition> definitions = attempts.ToDictionary(i => i.Id, Definition);
        private readonly Dictionary<(string Scope, string Block), BlockRow> latest = rows.GroupBy(r => (r.InvocationId, r.BlockId))
            .ToDictionary(g => g.Key, g => g.MaxBy(r => r.Round)!);
        public readonly List<BlockRow> Rows = rows;
        public readonly List<FlowInvocationRow> Attempts = attempts;
        public readonly List<CallRow> Calls = calls;
        public BlockDefinition? Block(BlockRow row) =>
            (row.InvocationId == "" ? root : definitions.GetValueOrDefault(row.InvocationId))?.Blocks.FirstOrDefault(b => b.Id == row.BlockId);
        public bool Container(BlockRow row) => Block(row)?.Type == "flow" &&
            Attempts.Any(i => i.ParentId == row.InvocationId && i.BlockId == row.BlockId && i.Round == row.Round &&
                i.Attempt == row.CallAttempt && i.Status is RunStatus.Running or RunStatus.Queued);

        // Historical effects still count, but a decision in a superseded attempt (or in one of
        // its descendants) no longer holds the root. Missing history alone cannot prove supersession.
        public bool CurrentDecision(BlockRow row)
        {
            if (latest[(row.InvocationId, row.BlockId)].Round != row.Round) return false;
            var id = row.InvocationId;
            for (var depth = 1; depth <= Subflows.Depth && scopes.TryGetValue(id, out var scope); depth++)
            {
                if (latest.TryGetValue((scope.ParentId, scope.BlockId), out var caller) &&
                    (caller.Round > scope.Round || caller.Round == scope.Round && caller.CallAttempt > scope.Attempt)) return false;
                id = scope.ParentId;
            }
            return true;
        }

        public string PublicBlock(BlockRow row)
        {
            if (row.InvocationId == "") return row.BlockId;
            var id = row.InvocationId;
            for (var depth = 1; depth <= Subflows.Depth && scopes.TryGetValue(id, out var scope); depth++)
            {
                if (scope.ParentId == "") return scope.BlockId;
                id = scope.ParentId;
            }
            return "subflow";
        }

        public bool UnverifiedCalls(RunRow root) => Calls.Any(c => c.EndedAt == null && !MergeModule.ReviewedIntent(c) &&
            (c.InvocationId == "" ? root.StopReviewedAt == null : scopes.GetValueOrDefault(c.InvocationId)?.StopState != StopConfirmed));

        public bool HasUncertainMerge() => Calls.Any(c => UncertainMerge(c, Calls));

        private static string CallBlock(CallRow call)
        {
            var prefix = call.InvocationId == "" ? $"{call.RunId}/" : $"{call.RunId}/{call.InvocationId}/";
            return call.Key.StartsWith(prefix, StringComparison.Ordinal) ? call.Key[prefix.Length..].Split('/')[0] : "work";
        }

        public string PublicCall(CallRow call) =>
            PublicBlock(new BlockRow { InvocationId = call.InvocationId, BlockId = CallBlock(call) });

        public OutwardEffect? JournaledEffect(CallRow call)
        {
            if ((call.Result == null || call.EndedAt == null) && !MergeModule.SuccessfulIntent(call, Calls)) return null;
            var type = call.Name switch
            {
                "source.comment" => "comment",
                "source.tags" => "labels",
                "cli.run" when MergeModule.SuccessfulIntent(call, Calls) => "merge",
                "cli.run" when MergeModule.RecordedOutcome(call) is { ExitCode: 0 } &&
                    Block(new BlockRow { InvocationId = call.InvocationId, BlockId = CallBlock(call) }) is { } block &&
                    block.Type is "git" or "github" && Outward(block) => block.Type,
                _ => null
            };
            return type == null ? null : new(PublicCall(call), type);
        }
    }

    private static async Task<RunWork> ReadRunWork(FactoryDb db, RunRow root, WorkflowDefinition definition, CancellationToken token) =>
        new(definition, await db.Blocks.AsNoTracking().Where(b => b.RunId == root.Id).ToListAsync(token),
            await db.Invocations.AsNoTracking().Where(i => i.RunId == root.Id).ToListAsync(token),
            await db.Calls.AsNoTracking().Where(c => c.RunId == root.Id).ToListAsync(token));

    private Message? InvocationHandoverFault(RunRow run, RunWork work)
    {
        if (run.ScopedStop && run.StopReviewedAt == null && (run.Cancellation is StopPending or StopUncertain)
            || work.Attempts.Any(i => i.StopState is StopPending or StopUncertain) || work.UnverifiedCalls(run))
            return M("Arbeit im Lauf oder in seinen Subflows ist noch nicht nachweislich beendet.",
                "Work in the run or its subflows has not been confirmed stopped.");
        if (!IsOpen(run)) return null;
        if (work.Rows.Any(row => row.Status == BlockStatus.Asking))
            return M("Ein Schritt wartet noch auf eine Antwort.", "A step is still waiting for an answer.");
        if (work.Rows.Any(row => row.Status == BlockStatus.Running && !work.Container(row) ||
            row.Status == BlockStatus.Waiting && work.Block(row)?.Summarize == true
                && row.Brief == null && (Runner.IsActive(BlockExecution.Of(row)) || row.Reason == null)))
            return M("Im Lauf oder in einem Subflow arbeitet noch ein Schritt.", "A step in the run or a subflow is still working.");
        return null;
    }

    private static bool PreparingWorktree(RunRow run, IEnumerable<RunRepoRow> repos) =>
        run.Worktree == null && run.WorktreeOwner != null || repos.Any(repo => repo.Worktree == null && repo.WorktreeOwner != null);

    private static IEnumerable<(BlockDefinition Block, string PublicBlock)> PossibleBlocks(WorkflowDefinition graph, string? outer = null)
    {
        foreach (var b in graph.Blocks)
        {
            var visible = outer ?? b.Id;
            yield return (b, visible);
            if (graph.ResolvedFlows?.GetValueOrDefault(b.Id) is { } child)
                foreach (var nested in PossibleBlocks(child.Definition, visible)) yield return nested;
        }
    }

    private static async Task EndInvocationHandover(FactoryDb db, RunRow root)
    {
        var scopes = await db.Invocations.Where(i => i.RunId == root.Id).ToListAsync();
        foreach (var scope in scopes)
        {
            if (scope.Status is RunStatus.Running or RunStatus.Queued)
            {
                scope.Status = RunStatus.Cancelled;
                scope.StopState = StopConfirmed;
                scope.EndedAt = DateTime.UtcNow;
            }
            scope.LockHeld = false;
            scope.ErrorPortPending = false;
        }
    }
}
