using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public sealed partial class RunEngine
{
    private static InvocationSummary Summary(FlowInvocationRow row, bool needsInput = false) =>
        new(row.Id, row.ParentId.Length == 0 ? null : row.ParentId, row.BlockId, row.Round, row.Attempt,
            row.Status, row.StopState, row.StartedAt, row.EndedAt, row.Deadline, needsInput);

    private sealed record InvocationView(InvocationSummary[] Summaries, InvocationMeasurements Measurements, RunPause? Pause);

    private static RunInfo WithInvocationView(RunInfo result, InvocationView? view)
    {
        if (view == null) return result;
        var scopes = view.Summaries.Where(i => i.Parent == null).ToArray();
        var tokens = result.Tokens?.Select(token =>
        {
            if (token.State != RunToken.Working) return token;
            var attempt = scopes.Where(i => i.Block == token.At && i.Round == token.Round).MaxBy(i => i.Attempt);
            return attempt?.NeedsInput == true ? token with { State = RunToken.Waiting }
                : result.Pause != null && view.Pause?.State == RunPause.Paused && attempt?.Status == RunStatus.Running
                    ? token with { State = RunToken.Paused } : token;
        }).ToArray();
        return result with { Invocations = scopes, Tokens = tokens, Pause = view.Pause ?? result.Pause };
    }

    private async Task<InvocationView> InvocationPresentation(FactoryDb db, RunRow root, WorkflowDefinition definition)
    {
        var runId = root.Id;
        var all = await db.Invocations.AsNoTracking().Where(i => i.RunId == runId).ToListAsync();
        var rows = await MeasuredRows(db.Blocks.AsNoTracking().Where(b => b.RunId == runId)).ToListAsync();
        var events = await MeasuredEvents(db.Events.AsNoTracking().Where(e => e.RunId == runId)).ToListAsync();
        return InvocationPresentation(root, definition, all, rows, events);
    }

    private static IQueryable<BlockRow> MeasuredRows(IQueryable<BlockRow> query) =>
        query.Select(b => new BlockRow { RunId = b.RunId, InvocationId = b.InvocationId, BlockId = b.BlockId, Round = b.Round, Status = b.Status,
            StartedAt = b.StartedAt, EndedAt = b.EndedAt, Usage = b.Usage, Dialog = b.Dialog, NotRun = b.NotRun,
            CallAttempt = b.CallAttempt, NeverBegan = b.NeverBegan, Port = b.Port });

    private static IQueryable<EventRow> MeasuredEvents(IQueryable<EventRow> query) =>
        query.Where(e => e.Kind == "escalate" || e.Kind == "decide" || e.Kind == InvocationMeasurements.RetiredWait);

    private InvocationView InvocationPresentation(RunRow root, WorkflowDefinition definition,
        IReadOnlyList<FlowInvocationRow> all, IReadOnlyList<BlockRow> rows, IReadOnlyList<EventRow> events)
    {
        var active = ActiveInvocationAttempts(all, rows);
        var measurements = new InvocationMeasurements(root, definition, all, rows, events, UtcNow);
        var waiting = rows.Where(b => !b.NotRun && b.InvocationId != "" && b.Status is BlockStatus.Asking or BlockStatus.Waiting)
            .Select(b => (b.InvocationId, b.Status)).Distinct().OrderBy(w => w.Status, StringComparer.Ordinal);
        var needs = new Dictionary<string, string>();
        foreach (var (id, status) in waiting)
        {
            var current = id;
            for (var depth = 1; depth <= Subflows.Depth && active.TryGetValue(current, out var scope); depth++)
            {
                needs.TryAdd(current, status);
                current = scope.ParentId;
            }
        }
        var pause = root.Pause == null ? null : PauseOf(root, [], InvocationWork(active, rows));
        return new(all.OrderBy(i => i.StartedAt).ThenBy(i => i.Id)
            .Select(i => Summary(i, needs.ContainsKey(i.Id)) with { Measure = measurements.ForAttempt(i), InputStatus = needs.GetValueOrDefault(i.Id) })
            .ToArray(), measurements, pause);
    }

    // The subflows of a run for the list of the runs (RunSubflow).
    private static RunSubflow[] SubflowsOf(WorkflowDefinition root, IReadOnlyList<FlowInvocationRow> all, IReadOnlyList<BlockRow> rows, InvocationView view)
    {
        var attempts = all.ToLookup(i => (i.ParentId, i.BlockId));
        var rounds = rows.Where(r => !r.NotRun).ToLookup(r => r.InvocationId);
        var needs = view.Summaries.Where(i => i.NeedsInput).ToDictionary(i => i.Id, i => i.InputStatus);
        return Inside(root, "", []).ToArray();

        FlowInvocationRow? Latest(string scope, string block) => attempts[(scope, block)].MaxBy(i => (i.Round, i.Attempt));

        string StatusOf(BlockRow row) => row.Status != BlockStatus.Running || Latest(row.InvocationId, row.BlockId) is not { } attempt || attempt.Round != row.Round ? row.Status
            : needs.GetValueOrDefault(attempt.Id) ?? (attempt.Status == RunStatus.Queued ? RunStatus.Queued : row.Status);

        IEnumerable<RunSubflow> Inside(WorkflowDefinition graph, string scope, string[] path)
        {
            foreach (var calls in rounds[scope].GroupBy(r => r.BlockId).OrderBy(g => g.Min(r => r.StartedAt)))
            {
                // A round that was carried over from another run, or was held until the run ended, called nothing here.
                if (graph.ResolvedFlows?.GetValueOrDefault(calls.Key) is not { } flow || Latest(scope, calls.Key) is not { } attempt
                    || calls.FirstOrDefault(r => r.Round == attempt.Round) is not { } call) continue;
                var here = path.Append(attempt.Id).ToArray();
                var reached = rounds[attempt.Id].GroupBy(r => r.BlockId).OrderBy(g => g.Min(r => r.StartedAt)).Select(g => g.MaxBy(r => r.Round)!)
                    .Where(r => flow.Definition.Blocks.FirstOrDefault(b => b.Id == r.BlockId)?.Type != "exit").ToArray();
                var measured = calls.Select(view.Measurements.ForCaller).OfType<InvocationMeasure>().ToArray();
                yield return new RunSubflow(here, calls.Key, flow.Source, attempt.Round, StatusOf(call), call.Port,
                    calls.FirstOrDefault(r => r.Round == attempt.Round - 1)?.Port, measured.Sum(m => m.Seconds),
                    InvocationMeasurements.Usage(measured.Select(m => m.Usage).OfType<BlockUsage>()),
                    [.. reached.Select(r => new SubflowBlock(r.BlockId, StatusOf(r), r.Round)),
                     .. flow.Definition.Blocks.Where(b => b.Type != "exit" && reached.All(r => r.BlockId != b.Id)).Select(b => new SubflowBlock(b.Id, null, 0))]);
                foreach (var inner in Inside(flow.Definition, attempt.Id, here)) yield return inner;
            }
        }
    }

    internal static Dictionary<string, FlowInvocationRow> ActiveInvocationAttempts(IEnumerable<FlowInvocationRow> all, IEnumerable<BlockRow> rows)
    {
        var active = new Dictionary<string, FlowInvocationRow>(StringComparer.Ordinal);
        var callers = rows.Where(r => r.Status == BlockStatus.Running)
            .Select(r => (r.InvocationId, r.BlockId, r.Round, r.CallAttempt)).ToHashSet();
        var byParent = all.Where(i => i.Status == RunStatus.Running &&
            callers.Contains((i.ParentId, i.BlockId, i.Round, i.Attempt))).ToLookup(i => i.ParentId);
        Visit("", 1);
        return active;

        void Visit(string parent, int depth)
        {
            if (depth > Subflows.Depth) return;
            foreach (var child in byParent[parent])
                if (active.TryAdd(child.Id, child)) Visit(child.Id, depth + 1);
        }
    }

    internal static string[] InvocationWork(IReadOnlyDictionary<string, FlowInvocationRow> active, IEnumerable<BlockRow> rows)
    {
        var containers = active.Values.Select(scope => (scope.ParentId, scope.BlockId, scope.Round, scope.Attempt)).ToHashSet();
        return rows.Where(row => Works(row.Status) && !containers.Contains((row.InvocationId, row.BlockId, row.Round, row.CallAttempt)))
            .Select(PublicWork).OfType<string>().Distinct().ToArray();

        string? PublicWork(BlockRow row)
        {
            if (row.InvocationId == "") return row.BlockId;
            var current = row.InvocationId;
            for (var depth = 1; depth <= Subflows.Depth && active.TryGetValue(current, out var scope); depth++)
            {
                if (scope.ParentId == "") return scope.BlockId;
                current = scope.ParentId;
            }
            return null;
        }
    }

    private static async Task<bool> InvocationWorking(FactoryDb db, string runId)
    {
        var scopes = await db.Invocations.AsNoTracking().Where(i => i.RunId == runId).ToListAsync();
        var rounds = await MeasuredRows(db.Blocks.AsNoTracking().Where(r => r.RunId == runId)).ToListAsync();
        return InvocationWork(ActiveInvocationAttempts(scopes, rounds), rounds).Length != 0;
    }

    internal async Task<InvocationDetail> InvocationDetails(string runId, string invocation, string connection)
    {
        await using var db = store.Open();
        await using var read = await db.Database.BeginTransactionAsync();
        var root = await OwnedRoot(db, runId, connection);
        var scope = await InvocationAt(db, runId, invocation);
        var rows = await db.RoundsIn(runId, scope.Id).AsNoTracking().OrderBy(b => b.Id).ToListAsync();
        var events = await db.Events.AsNoTracking().Where(e => e.RunId == runId && e.InvocationId == scope.Id).OrderBy(e => e.Id).ToListAsync();
        var presentation = await InvocationPresentation(db, root, Definition(root));
        var summaries = presentation.Summaries;
        var summary = summaries.Single(i => i.Id == scope.Id);
        var definition = Definition(scope);
        var shown = definition with { ResolvedFlows = null, Blocks = definition.Blocks.Select(b => b with { Script = null }).ToArray() };
        return new(runId, summary, rows.Select(b => new InvocationStep(DescribeBlock(b, true, true, presentation.Measurements), b.WorkGeneration)).ToArray(),
            summaries.Where(i => i.Parent == scope.Id).ToArray(), events.Select(DescribeEvent).ToArray(), await ReadMergeReviews(db, runId, scope.Id),
            JsonSerializer.Serialize(shown, WorkflowDefinition.Json), InputsOf(scope));
    }

    private static async Task<FlowInvocationRow> InvocationAt(FactoryDb db, string runId, string id) =>
        await db.Invocations.FindAsync(runId, id) ?? throw new FactoryException(M("Dieser Aufruf gehört nicht zum Lauf.", "That invocation does not belong to the run."));

    private async Task<RunRow> OwnedRoot(FactoryDb db, string runId, string connection)
    {
        var root = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
        if (root.Connection != connection)
            throw new FactoryException(M("Dieser Lauf gehört zu einer anderen CodeAlta-Verbindung.", "This run belongs to another CodeAlta connection."));
        return root;
    }

    private async Task<(FlowInvocationRow Scope, BlockRow Row)> InvocationStepAt(FactoryDb db, RunRow root, InvocationBlockRef step, string status)
    {
        var scope = await InvocationAt(db, root.Id, step.Invocation);
        var row = await db.RoundsIn(root.Id, scope.Id)
            .SingleOrDefaultAsync(b => b.BlockId == step.Block && b.Round == step.Round);
        if (!FrozenInvocations(Definition(root)) || !IsOpen(root) || scope.Attempt != step.Attempt || row == null ||
            row.WorkGeneration != step.Generation || row.Status != status ||
            status != BlockStatus.Failed && !await AddressableScope(db, root.Id, scope))
            throw DecisionNoLongerOpen();
        return (scope, row);
    }

    private async Task<bool> AddressableScope(FactoryDb db, string runId, FlowInvocationRow scope)
    {
        for (var depth = 1; depth <= Subflows.Depth; depth++)
        {
            if (scope.Status != RunStatus.Running || DeadlinePassed(scope)) return false;
            var caller = await db.RoundsIn(runId, scope.ParentId)
                .SingleOrDefaultAsync(b => b.BlockId == scope.BlockId && b.Round == scope.Round);
            if (caller is not { Status: BlockStatus.Running } || caller.CallAttempt != scope.Attempt) return false;
            if (scope.ParentId.Length == 0) return true;
            if (await db.Invocations.FindAsync(runId, scope.ParentId) is not { } parent) return false;
            scope = parent;
        }
        return false;
    }

    internal async Task<RunInfo> DecideInInvocation(string runId, InvocationBlockRef step, string port, string? note, string connection,
        Func<HumanReviewPrompt, Task<string?>> verifyPerson)
    {
        BlockExecution execution;
        bool personRequired;
        await using (var db = store.Open())
        {
            var root = await OwnedRoot(db, runId, connection);
            var (scope, row) = await InvocationStepAt(db, root, step, BlockStatus.Waiting);
            var block = Definition(scope).Block(row.BlockId);
            if (block.Type != "wait" || block.Ports?.Contains(port) != true) throw DecisionNoLongerOpen();
            personRequired = !block.AllowsAgentDecision;
            execution = BlockExecution.Of(row);
        }
        if (personRequired && await verifyPerson(new("invocation-decision", runId, step.Invocation,
            $"{step.Block}, round {step.Round}, attempt {step.Attempt}: {port}", [], false)) == null)
            throw ReviewDenied();
        await Decision(execution, port, note, new RunOrigin(personRequired ? "human-host" : "agent", connection), requireWaiting: true);
        Runner.Stop(execution);
        return await Get(runId, false);
    }

    internal async Task<InvocationRetryPreview> ReviewInvocationRetry(string runId, string invocation, InvocationBlockRef? step,
        string connection, string? confirmation = null, RunOrigin? by = null)
    {
        FlowInvocationRow scope;
        BlockExecution? execution = null;
        await using (var db = store.Open())
        {
            var root = await OwnedRoot(db, runId, connection);
            scope = await InvocationAt(db, runId, invocation);
            if (step != null)
            {
                if (step.Invocation != invocation) throw DecisionNoLongerOpen();
                var (_, row) = await InvocationStepAt(db, root, step, BlockStatus.Failed);
                execution = BlockExecution.Of(row);
            }
        }
        if (execution is { } leaf)
        {
            var review = await PreviewInvocationBlockRetry(leaf);
            if (confirmation != null) await RetryInvocationBlock(leaf, confirmation, by);
            return new(scope.Id, scope.Attempt, leaf.BlockId, leaf.Round, review.Replays, review.Confirmation);
        }
        var whole = await PreviewInvocationRetry(runId, scope.ParentId, scope.BlockId, scope.Round);
        if (whole.InvocationId != scope.Id) throw DecisionNoLongerOpen();
        if (confirmation != null) await RetryInvocation(runId, scope.ParentId, scope.BlockId, scope.Round, confirmation);
        return new(scope.Id, scope.Attempt, null, scope.Round, whole.Effects, whole.Confirmation);
    }

    internal async Task<StopReviewPreview> PreviewStopReview(string runId, string? invocation, string connection)
    {
        await using var db = store.Open();
        await using var read = await db.Database.BeginTransactionAsync();
        var root = await OwnedRoot(db, runId, connection);
        if (rootStopsInFlight.ContainsKey(runId)) throw ReviewDenied();
        var scope = invocation == null ? null : await InvocationAt(db, runId, invocation);
        var ended = scope == null && root is { Status: RunStatus.Cancelled, ScopedStop: true, Cancellation: StopUncertain, StopReviewedAt: null }
            ? root.EndedAt : scope is { StopState: StopUncertain } ? scope.EndedAt : null;
        if (ended == null) throw ReviewDenied();
        if (await HasUncertainMerge(db.CallsIn(runId, invocation ?? ""))) throw MergeModule.EarlierMerge();
        var tree = scope == null ? await db.Invocations.Where(i => i.RunId == runId).ToListAsync() : await InvocationTree(db, runId, scope.Id);
        var unsettled = tree.Where(i => i.Id != invocation && !ScopeIsStopped(i)).Select(i => i.Id).Order(StringComparer.Ordinal).ToArray();
        var calls = await db.CallsIn(runId, invocation ?? "").Where(c => c.EndedAt == null).Select(c => c.Key).OrderBy(k => k).ToArrayAsync();
        return new(runId, invocation, ended.Value, calls, unsettled);
    }

    internal static FactoryException ReviewDenied() => new(M("Die Aktion braucht eine aktuelle, im CodeAlta-Fenster bestätigte Prüfung.",
        "This action needs a current review confirmed in the CodeAlta window."));
}
