using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public sealed partial class RunEngine
{
    // Stop can attest to the workers this process has taken responsibility for. This is
    // not an execution mode: the frozen definition determines how any root advances.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> dispatchedInvocations = new();

    private static bool HasInvocationGraph(WorkflowDefinition definition) =>
        definition.ResolvedFlows is { Count: > 0 } || definition.Blocks.Any(b => b.Type == "flow");

    internal static bool FrozenInvocations(WorkflowDefinition definition) =>
        definition.Version == 4 && definition.ResolvedFlows is { Count: > 0 };

    internal static bool CanDispatch(RunRow run, WorkflowDefinition definition) =>
        IsOpen(run) && (!HasInvocationGraph(definition) || FrozenInvocations(definition));

    private static bool IsOpen(RunRow run) => run.Status is RunStatus.Running or RunStatus.Blocked;

    private void OwnDispatch(RunRow run, WorkflowDefinition definition)
    {
        if (FrozenInvocations(definition)) dispatchedInvocations.TryAdd(run.Id, 0);
    }

    private async Task<bool> IsScopedRun(string runId)
    {
        await using var db = store.Open();
        return await db.Runs.FindAsync(runId) is { } run && FrozenInvocations(Definition(run));
    }

    // Called with the journal's write transaction open. Either the new call becomes visible to a
    // concurrent stop, or that stop/retry wins and the stale execution never admits external work.
    internal async Task<BlockRow> CheckCallExecution(FactoryDb db, BlockExecution execution, CancellationToken token)
    {
        var root = await db.Runs.FindAsync([execution.RunId], token);
        var round = await db.RoundsIn(execution.RunId, execution.InvocationId)
            .SingleOrDefaultAsync(b => b.BlockId == execution.BlockId && b.Round == execution.Round, token);
        if (root == null || !IsOpen(root) || round == null || !IsOpen(round) || !execution.Matches(round) ||
            !execution.IsRoot && (await ActiveInvocation(db, root.Id, execution.InvocationId) is not { } scope || DeadlinePassed(scope)))
            throw DecisionNoLongerOpen();
        return round;
    }

    internal static async Task<FlowInvocationRow?> ActiveInvocation(FactoryDb db, string runId, string invocationId)
    {
        var first = await db.Invocations.FindAsync(runId, invocationId);
        var frame = first;
        for (var depth = 1; frame != null && depth <= Subflows.Depth; depth++)
        {
            if (frame.Status != RunStatus.Running) return null;
            if (frame.ParentId.Length == 0) return first;
            frame = await db.Invocations.FindAsync(runId, frame.ParentId);
        }
        return null;
    }

    internal static WorkflowDefinition Definition(FlowInvocationRow invocation) =>
        JsonSerializer.Deserialize<WorkflowDefinition>(invocation.Definition, WorkflowDefinition.Json)!;

    internal static Dictionary<string, string> InputsOf(FlowInvocationRow invocation) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(invocation.Inputs, WorkflowDefinition.Json)!;

    private sealed class Frame(WorkflowDefinition definition, List<BlockRow> rounds, RunStateRow? rootState, FlowInvocationRow? invocation)
    {
        public WorkflowDefinition Definition => definition;
        public List<BlockRow> Rounds => rounds;
        public FlowInvocationRow? Invocation => invocation;
        public string Id => invocation?.Id ?? "";
        public string State
        {
            get => invocation?.State ?? rootState!.State;
            set { if (invocation != null) invocation.State = value; else rootState!.State = value; }
        }
        public BlockRow? Find(BlockExecution execution) =>
            Rounds.SingleOrDefault(r => r.BlockId == execution.BlockId && r.Round == execution.Round && execution.Matches(r));
    }

    private static async Task<Frame?> ReadFrame(FactoryDb db, RunRow root, string scope)
    {
        var invocation = scope.Length == 0 ? null : await ActiveInvocation(db, root.Id, scope);
        if (scope.Length != 0 && invocation == null) return null;
        var rows = await db.RoundsIn(root.Id, scope).OrderBy(b => b.Id).ToListAsync();
        return invocation == null
            ? new(Definition(root), rows, await db.FlatFlow(root.Id).LoadState(), null)
            : new(Definition(invocation), rows, null, invocation);
    }

    private Task<FlowPosition> ResumePosition(BlockExecution execution, WorkflowDefinition definition, string state, string port) =>
        execution.BookmarkId is { } id
            ? flow.ResumeBookmark(execution.InstanceId, definition, state, new(execution.InstanceId, id, execution.BlockId), port)
            : flow.Resume(execution.InstanceId, definition, state, execution.BlockId, port);

    private static Func<string, JsonElement?> ContractValues(RunRow root, Frame frame, IReadOnlyDictionary<string, RunRepo> repos)
    {
        var inputs = frame.Invocation is { } child ? InputsOf(child) : InputsOf(root);
        var outputs = frame.Rounds.Where(b => b.Status == BlockStatus.Done && b.Output != null)
            .GroupBy(b => b.BlockId).ToDictionary(g => g.Key, g => g.MaxBy(b => b.Round)!.Output!);
        var source = SourceOf(root);
        return name => Placeholders.ContractValue(frame.Definition, name, inputs, outputs, source, root.TargetCommit, root.TargetBranch, repos);
    }

    private static async Task<Dictionary<string, RunRepo>> KnownRepos(FactoryDb db, string runId) =>
        RunReposOf(await db.RunRepos.AsNoTracking().Where(r => r.RunId == runId).ToListAsync()).ToDictionary(r => r.Name);

    internal async Task EnterInvocation(BlockExecution execution, CancellationToken cancellation)
    {
        if (execution.BookmarkId == null) return;
        var gate = gates.GetOrAdd(execution.RunId, _ => new SemaphoreSlim(1, 1));
        while (true)
        {
            var signal = LockSignal();
            List<BlockExecution>? started = null;
            List<(RunRow Run, string Block, Message Body)> attention = [];
            var acquired = false;
            await gate.WaitAsync(cancellation);
            try
            {
                await using var db = store.Open();
                if (await db.Runs.FindAsync(execution.RunId) is not { } root || !IsOpen(root) || !FrozenInvocations(Definition(root)) ||
                    await ReadFrame(db, root, execution.InvocationId) is not { } parent ||
                    parent.Find(execution) is not { Status: BlockStatus.Running } caller ||
                    parent.Invocation?.Deadline is { } enclosingDeadline && enclosingDeadline <= UtcNow) return;
                var call = parent.Definition.Block(execution.BlockId);
                if (call.Type != "flow" || parent.Definition.ResolvedFlows?.GetValueOrDefault(call.Id) is not { } snapshot)
                    throw new InvalidOperationException("The pending call has no frozen definition.");
                var attempts = Attempts(db, root.Id, parent.Id, execution.BlockId, execution.Round);
                var request = await attempts.SingleOrDefaultAsync(i => i.Attempt == execution.CallAttempt, cancellation);
                if (root.Pause != null && (request == null || request.Status == RunStatus.Queued))
                {
                    // The caller can be waiting for a lock. A pause must not acquire it or dispatch children.
                    caller.Status = BlockStatus.Paused;
                    await db.SaveChangesAsync(cancellation);
                    changed?.Invoke(root.Connection, root.Id, root.Project);
                    if (!await InvocationWorking(db, root.Id))
                    {
                        ToldPaused(root, attention);
                        Tell(attention);
                    }
                    return;
                }
                var notify = request == null;
                if (request == null)
                {
                    var previous = execution.CallAttempt == 0 ? null : await attempts.SingleAsync(i => i.Attempt == execution.CallAttempt - 1, cancellation);
                    if (previous != null && previous is not { Status: RunStatus.Blocked, StopState: StopConfirmed }) return;
                    var child = previous == null ? snapshot.Definition : Definition(previous);
                    request = new FlowInvocationRow
                    {
                        RunId = root.Id, Id = Guid.NewGuid().ToString("N"), ParentId = parent.Id, BlockId = call.Id,
                        Round = execution.Round, Attempt = execution.CallAttempt, Status = RunStatus.Queued, StartedAt = UtcNow,
                        Definition = previous?.Definition ?? JsonSerializer.Serialize(child, WorkflowDefinition.Json),
                        Inputs = previous?.Inputs ?? JsonSerializer.Serialize(
                            Subflows.Bind(call, child, ContractValues(root, parent, await KnownRepos(db, root.Id))), WorkflowDefinition.Json),
                        LockProject = call.Lock == null ? null : root.Project, LockName = call.Lock
                    };
                    db.Invocations.Add(request);
                    // This is a durable request, not ownership. No worker starts while it is waiting.
                    await db.SaveChangesAsync(cancellation);
                }
                if (request.Status != RunStatus.Queued) return;
                var definition = Definition(request);
                await lockAdmission.WaitAsync(cancellation);
                try
                {
                    if (await TryClaimInvocationLock(db, request, cancellation))
                    {
                        var now = UtcNow;
                        var position = await flow.Start($"{root.Id}/{request.Id}", definition);
                        started = StartWaitingRounds(db, root.Id, request.Id, definition, position, [], null);
                        if (position.Incident != null || position.Finished || started.Count == 0)
                            throw new InvalidOperationException(position.Incident ?? "The subflow reached no work or exit at entry.");
                        request.AcquiredAt = now;
                        var own = call.TimeLimit is { } timeout ? now + timeout : (DateTime?)null;
                        request.Deadline = Earlier(own, parent.Invocation?.Deadline);
                        request.Status = RunStatus.Running;
                        request.State = position.State;
                        caller.Reason = null;
                        // Ownership, deadline and first child rounds become visible together.
                        await db.SaveChangesAsync(cancellation);
                        acquired = true;
                        notify = true;
                        ScheduleDeadline(request);
                        attention = InvocationAttention(root, definition, started);
                    }
                    else if (caller.Reason == null && call.Lock is { } name)
                    {
                        caller.Reason = WaitsForLock(name).ToWire();
                        await db.SaveChangesAsync(cancellation);
                        notify = true;
                    }
                }
                finally { lockAdmission.Release(); }
                if (notify) changed?.Invoke(root.Connection, root.Id, root.Project);
            }
            finally { gate.Release(); }
            if (acquired)
            {
                if (!cancellation.IsCancellationRequested)
                {
                    foreach (var next in started!) Runner.Start(next);
                    Tell(attention);
                    if (attention.Count > 0) Background(async () => await Checkpoint(execution.RunId, "wait"));
                }
                return;
            }
            await WaitForLockChange(signal, cancellation);
        }
    }

    private async Task CompleteInvocationGraph(BlockExecution execution, string port, JsonElement output, Action<FactoryDb>? happened,
        bool requireWaiting, MergeModule.Verification? mergeEvidence = null)
    {
        var accepted = false;
        var expired = false;
        await ChangeInvocationGraph(execution.RunId, async (db, root, step) =>
        {
            if (await ReadFrame(db, root, execution.InvocationId) is not { } frame || frame.Find(execution) is not { } row
                || !IsOpen(row) || frame.Definition.Block(row.BlockId).Type == "flow") return false;
            if (await ExpireScope(db, root, step, frame))
            {
                expired = true;
                return true;
            }
            if (requireWaiting && (row.Status != BlockStatus.Waiting ||
                frame.Definition.Block(row.BlockId).Ports?.Contains(port) != true)) return false;
            accepted = true;
            if (mergeEvidence != null) row.MergeEvidence = JsonSerializer.Serialize(mergeEvidence, WorkflowDefinition.Json);
            happened?.Invoke(db);
            await Advance(db, root, step, frame, row, port, output);
            return true;
        });
        if (requireWaiting && !accepted)
            throw expired ? new FactoryException(M("Die Gesamtfrist ist abgelaufen. Die Entscheidung wurde nicht übernommen.",
                "The subflow deadline expired. The decision was not accepted.")) : DecisionNoLongerOpen();
    }

    internal Task CompleteInvocationMerge(BlockExecution execution, string port, JsonElement output, MergeModule.Verification? evidence) =>
        CompleteInvocationGraph(execution, port, output, null, requireWaiting: false, mergeEvidence: evidence);

    internal async Task<(CliResult? Result, MergeModule.Verification? Evidence)> AdmitMerge(BlockExecution execution, string? head,
        Func<Task<MergeModule.Verification?>> verify, Func<MergeModule.Verification?, Task<Func<Task<CliResult>>>> reserve, CancellationToken token)
    {
        var gate = gates.GetOrAdd(execution.RunId, _ => new SemaphoreSlim(1, 1));
        MergeModule.Verification? evidence;
        Func<Task<CliResult>> admitted;
        await gate.WaitAsync(token);
        try
        {
            await using (var db = store.Open())
            {
                if (await db.Runs.FindAsync(execution.RunId) is not { } root || !IsOpen(root) ||
                    await ReadFrame(db, root, execution.InvocationId) is not { } frame ||
                    frame.Find(execution) is not { Status: BlockStatus.Running } ||
                    frame.Invocation is { } scope && DeadlinePassed(scope))
                    return (null, MergeModule.Unavailable(head));
            }
            evidence = await verify();
            if (!MergeModule.MayMerge(head, evidence)) return (null, evidence);
            // Committing the exact intent is the admission point. Later stop/transition
            // operations observe that intent but do not wait on the network under this gate.
            admitted = await reserve(evidence);
        }
        finally { gate.Release(); }
        return (await admitted(), evidence);
    }

    private Task BlockInvocationGraph(BlockExecution execution, Message reason, bool orError) =>
        ChangeInvocationGraph(execution.RunId, async (db, root, step) =>
        {
            if (await ReadFrame(db, root, execution.InvocationId) is not { } frame || frame.Find(execution) is not { } row || !IsOpen(row)) return false;
            if (await ExpireScope(db, root, step, frame)) return true;
            Record(db, root.Id, "failed", row.BlockId, row.Round, detail: reason.ToWire(), invocationId: frame.Id);
            var block = frame.Definition.Block(row.BlockId);
            if (block.Type == "flow" && await Attempts(db, root.Id, frame.Id, row.BlockId, row.Round)
                .SingleOrDefaultAsync(i => i.Attempt == row.CallAttempt) is { } request)
            {
                if (request.Status != RunStatus.Queued) return false; // The started attempt owns the caller.
                // The request had not acquired or dispatched anything.
                request.Status = RunStatus.Blocked;
                request.StopState = StopConfirmed;
                request.EndedAt = UtcNow;
                if (!orError || !frame.Definition.Connects(row.BlockId, WorkflowDefinition.ErrorPort))
                {
                    Fail(row, InvocationFailed(row.BlockId));
                    return true;
                }
            }
            if (orError && frame.Definition.Connects(row.BlockId, WorkflowDefinition.ErrorPort))
                await Advance(db, root, step, frame, row, WorkflowDefinition.ErrorPort,
                    ErrorResult(block.Type == "flow" ? InvocationFailed(row.BlockId) : reason, root.Language));
            else
                await FailGraph(db, root, step, frame, row, reason, orError, record: false);
            return true;
        });

    private async Task Advance(FactoryDb db, RunRow root, GraphStep step, Frame current, BlockRow completing, string chosen, JsonElement value)
    {
        var definition = current.Definition;
        var type = definition.Block(completing.BlockId).Type;
        if (!definition.Connects(completing.BlockId, chosen) && type is not ("exit" or "end"))
        {
            var reason = Message.Same($"'{completing.BlockId}' chose the unconnected port '{chosen}'.");
            if (chosen != WorkflowDefinition.ErrorPort && definition.Connects(completing.BlockId, WorkflowDefinition.ErrorPort))
            {
                Record(db, root.Id, "failed", completing.BlockId, completing.Round, detail: reason.ToWire(), invocationId: current.Id);
                chosen = WorkflowDefinition.ErrorPort;
                value = ErrorResult(reason, root.Language);
            }
            else
            {
                await FailGraph(db, root, step, current, completing, reason, true);
                return;
            }
        }
        var position = await ResumePosition(BlockExecution.Of(completing), definition, current.State, chosen);
        completing.Status = BlockStatus.Done;
        completing.Port = chosen;
        completing.Output = value.GetRawText();
        completing.Reason = null;
        completing.Question = completing.QuestionUrl = null;
        completing.EndedAt = DateTime.UtcNow;
        current.State = position.State;
        var roundsBefore = current.Rounds.Count;
        var next = StartWaitingRounds(db, root.Id, current.Id, definition, position, current.Rounds,
            new BlockCause(completing.BlockId, chosen, completing.Round),
            current.Invocation == null ? await WaysOf(db, root) : Ways.None, paused: root.Pause != null);
        step.Started.AddRange(next);
        step.Attention.AddRange(InvocationAttention(root, definition, next));
        var failed = current.Rounds.Skip(roundsBefore).FirstOrDefault(b => b.Status == BlockStatus.Failed);
        if (position.Incident != null || failed != null)
        {
            await FailGraph(db, root, step, current, failed ?? completing,
                position.Incident != null ? Message.Same(position.Incident) : Message.FromWire(failed!.Reason!), true);
            return;
        }
        if (!position.Finished) return;
        if (current.Invocation is not { } child)
        {
            if (current.Rounds.Any(b => b.Status == BlockStatus.Failed)) return;
            SetStatus(root, current.Rounds, true, null);
            root.Outcome = OutcomeOf(definition, current.Rounds);
            return;
        }

        var exits = current.Rounds.Where(b => b.Status == BlockStatus.Done && definition.Block(b.BlockId).Type == "exit").ToArray();
        if (exits.Length != 1)
        {
            await FailGraph(db, root, step, current, completing, Message.Same($"Subflow '{child.BlockId}' reached {exits.Length} exits; exactly one is required."), true);
            return;
        }
        var parent = await ReadFrame(db, root, child.ParentId);
        var caller = CallerOf(parent, child);
        if (parent == null || caller is not { Status: BlockStatus.Running })
        {
            await FailGraph(db, root, step, current, completing, Message.Same("The subflow's caller is no longer waiting."), false);
            return;
        }
        var exit = definition.Block(exits[0].BlockId);
        JsonElement returned;
        try { returned = Subflows.Publish(exit, ContractValues(root, current, await KnownRepos(db, root.Id))); }
        catch (FactoryException e) { await FailGraph(db, root, step, current, completing, e.Text, true); return; }
        // A superseded descendant can retain its original open journal entries after an explicit stop review.
        // They are historical evidence, not outstanding work of this successful path.
        var scopes = (await InvocationTree(db, root.Id, child.Id))
            .Where(i => i.Id == child.Id || i.StopState != StopConfirmed).Select(i => i.Id).ToArray();
        if (await db.Calls.AnyAsync(c => c.RunId == root.Id && scopes.Contains(c.InvocationId) && c.EndedAt == null))
        {
            await FailGraph(db, root, step, current, completing, Message.Same("Work at the call's exit has no recorded end."), false);
            return;
        }
        child.Status = RunStatus.Finished;
        child.EndedAt = UtcNow;
        child.LockHeld = false;
        step.ClosedScopes.Add(child.Id);
        await Advance(db, root, step, parent, caller, exit.Id, returned);
    }

    private static BlockRow? CallerOf(Frame? parent, FlowInvocationRow child) =>
        parent?.Rounds.SingleOrDefault(b => b.BlockId == child.BlockId && b.Round == child.Round &&
            b.CallAttempt == child.Attempt && b.BookmarkId != null);

    private static IQueryable<FlowInvocationRow> Attempts(FactoryDb db, string runId, string parent, string block, int round) =>
        db.Invocations.Where(i => i.RunId == runId && i.ParentId == parent && i.BlockId == block && i.Round == round);

    // A return limit creates a failed bookmark without dispatching it. Only that untouched round may be
    // started as a block retry. A journal entry (even retired) or any invocation attempt requires the call's
    // own recovery and review path instead.
    private static async Task<bool> IsUnstartedInvocationRound(FactoryDb db, BlockRow row)
    {
        if (row is not { Status: BlockStatus.Failed, NotRun: true, BookmarkId: not null,
            CallAttempt: 0, WorkGeneration: 0, CarriedFrom: null, Output: null, Port: null, Session: null }) return false;
        var prefix = BlockExecution.Of(row).Key + "/";
        return !await Attempts(db, row.RunId, row.InvocationId, row.BlockId, row.Round).AnyAsync() &&
            !await db.CallsIn(row.RunId, row.InvocationId).AnyAsync(call => call.Key.StartsWith(prefix));
    }

    private static JsonElement ErrorResult(Message reason, string language) =>
        JsonSerializer.SerializeToElement(new { summary = reason.In(language) }, WorkflowDefinition.Json);

    private static List<(RunRow Run, string Block, Message Body)> InvocationAttention(RunRow root, WorkflowDefinition definition,
        List<BlockExecution> started) =>
        started.Where(s => definition.Block(s.BlockId).ManualDecision)
            .Select(s => s.IsRoot
                ? (root, s.BlockId, M("Wartet auf deine Entscheidung.", "Waits for your decision."))
                : (root, "", M("Ein Subflow wartet auf deine Entscheidung.", "A subflow needs your decision."))).ToList();

    // Test helper: address an exact bookmark without the Bridge's human confirmation path.
    internal async Task DecideInvocation(BlockExecution execution, string port)
    {
        if (execution.IsRoot) throw DecisionNoLongerOpen();
        await Decision(execution, port, null, new RunOrigin("canvas"), requireWaiting: true);
        Runner.Stop(execution);
    }
}
