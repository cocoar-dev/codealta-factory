using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public sealed partial class RunEngine
{
    private static bool UncertainMerge(CallRow call, IEnumerable<CallRow> journal) =>
        MergeModule.BlocksAnotherMerge(call) && !MergeModule.SuccessfulIntent(call, journal);

    private static async Task<bool> HasUncertainMerge(IQueryable<CallRow> calls)
    {
        var journal = await calls.AsNoTracking().Where(c => c.Name == "cli.run").ToListAsync();
        return journal.Any(c => UncertainMerge(c, journal));
    }

    private static async Task<MergeReviewItem[]> ReadMergeReviews(FactoryDb db, string runId, string? scope)
    {
        var calls = await db.Calls.AsNoTracking().Where(c => c.RunId == runId && c.Name == "cli.run" &&
            (scope == null || c.InvocationId == scope)).OrderBy(c => c.Key).ToListAsync();
        return calls.Where(c => UncertainMerge(c, calls)).Select(c => new MergeReviewItem(c.Key,
            c.InvocationId.Length == 0 ? null : c.InvocationId, MergeModule.CliWords(c),
            c.StartedAt, c.EndedAt, MergeModule.RecordedOutcome(c)?.ExitCode)).ToArray();
    }

    internal async Task<MergeReviewItem[]> MergeReviews(string runId, string connection)
    {
        await using var db = store.Open();
        await OwnedRoot(db, runId, connection);
        return await ReadMergeReviews(db, runId, null);
    }

    internal async Task<RunInfo> ReviewMerge(string runId, string callId, bool applied, string connection,
        Func<HumanReviewPrompt, Task<string?>> verifyPerson)
    {
        string snapshot;
        MergeReviewItem item;
        await using (var db = store.Open())
        {
            var root = await OwnedRoot(db, runId, connection);
            var call = await ReviewableCall(db, root, callId);
            snapshot = Evidence(call);
            item = new(call.Key, call.InvocationId.Length == 0 ? null : call.InvocationId, MergeModule.CliWords(call),
                call.StartedAt, call.EndedAt, MergeModule.RecordedOutcome(call)?.ExitCode);
        }
        var reason = await verifyPerson(new(applied ? "merge-applied" : "merge-not-applied", runId, item.Invocation, item.Call,
            [string.Join(" ", item.Command), $"Started: {item.StartedAt:O}", $"Recorded exit: {item.ExitCode?.ToString() ?? "none"}"], true));
        if (string.IsNullOrWhiteSpace(reason)) throw ReviewDenied();
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            await using var write = await db.Database.BeginTransactionAsync();
            var root = await OwnedRoot(db, runId, connection);
            var call = await ReviewableCall(db, root, callId);
            if (Evidence(call) != snapshot) throw ReviewDenied();
            call.State = applied ? MergeModule.ReviewedApplied : MergeModule.ReviewedNotApplied;
            Record(db, root.Id, "merge-reviewed", by: new("human-host", connection), invocationId: call.InvocationId,
                detail: JsonSerializer.Serialize(new { call = call.Key, result = call.State, reason = reason.Trim(), evidence = item }, WorkflowDefinition.Json));
            await db.SaveChangesAsync();
            await write.CommitAsync();
            changed?.Invoke(root.Connection, root.Id, root.Project);
        }
        finally { gate.Release(); }
        return await Get(runId, false);

        static string Evidence(CallRow c) =>
            JsonSerializer.Serialize(new { c.Key, c.Argument, c.Result, c.State, c.StartedAt, c.EndedAt }, WorkflowDefinition.Json);
    }

    private async Task<CallRow> ReviewableCall(FactoryDb db, RunRow root, string callId)
    {
        if (rootStopsInFlight.ContainsKey(root.Id) || await db.Calls.FindAsync(callId) is not { } call ||
            call.RunId != root.Id || !MergeModule.BlocksAnotherMerge(call)) throw ReviewDenied();
        var journal = await db.CallsIn(root.Id, call.InvocationId).AsNoTracking().Where(c => c.Name == "cli.run").ToListAsync();
        if (!UncertainMerge(call, journal)) throw ReviewDenied();
        var rows = await db.RoundsIn(root.Id, call.InvocationId).AsNoTracking().ToListAsync();
        var block = rows.SingleOrDefault(r => call.Key.StartsWith(BlockExecution.Of(r).Key + "/", StringComparison.Ordinal)
            && call.Key.AsSpan(BlockExecution.Of(r).Key.Length + 1).IndexOf('/') < 0);
        // A legacy flat service could finish this exact merge round as "refused" without proving that the
        // remote did not apply it. Let a person settle its journal, never change the round or replay the intent.
        var oldRefusal = block is { InvocationId: "", Status: BlockStatus.Done, Port: "refused", EndedAt: not null } &&
            !HasInvocationGraph(Definition(root)) && Definition(root).Blocks.Any(b => b.Id == block.BlockId && b.Type == "merge");
        if (block == null || !oldRefusal && block.Status is not (BlockStatus.Failed or BlockStatus.Cancelled) || Runner.IsActive(BlockExecution.Of(block)))
            throw ReviewDenied();
        return call;
    }
}
