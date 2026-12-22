using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

// The same projection feeds the run, its report and retained Facts. Intervals are combined as
// a union, and only actual leaf contributions are added (never another projection's totals).
internal sealed class InvocationMeasurements
{
    internal readonly record struct Interval(DateTime From, DateTime To);
    internal const string RetiredWait = "invocation-wait-interval";
    private sealed record Work(Interval[] Waits, Interval[] Locks, BlockUsage[] Usage);
    private readonly Dictionary<string, Work> work = new();
    private readonly Dictionary<string, Work> local = new();
    private readonly ILookup<(string Parent, string Block, int Round), FlowInvocationRow> sites;
    private readonly ILookup<string, BlockRow> byScope;
    private readonly ILookup<string, EventRow> history;
    private readonly Dictionary<string, WorkflowDefinition> definitions;
    private readonly Dictionary<string, string> addresses = new();
    private readonly DateTime now;
    private readonly RunRow root;

    internal InvocationMeasurements(RunRow root, WorkflowDefinition definition, IEnumerable<FlowInvocationRow> attempts,
        IEnumerable<BlockRow> rows, IEnumerable<EventRow> events, DateTime now)
    {
        this.root = root;
        this.now = now;
        var scopes = attempts.ToArray();
        sites = scopes.ToLookup(i => (i.ParentId, i.BlockId, i.Round));
        definitions = scopes.ToDictionary(i => i.Id, RunEngine.Definition);
        definitions.Add("", definition);
        var children = scopes.ToLookup(i => i.ParentId);
        byScope = rows.Where(r => !r.NotRun).ToLookup(r => r.InvocationId);
        history = events.ToLookup(e => e.InvocationId);
        Build("", root.EndedAt ?? now, 0);

        Work Build(string id, DateTime end, int depth)
        {
            var graph = definitions[id];
            var blocks = graph.Blocks.ToDictionary(b => b.Id);
            var current = byScope[id].ToArray();
            var own = new Work(
                [.. current.SelectMany(r => Waiting(r, blocks.GetValueOrDefault(r.BlockId), history[id], end)),
                 .. history[id].Where(e => e.Kind == RetiredWait && e.Detail != null).Select(e => JsonSerializer.Deserialize<Interval>(e.Detail!, WorkflowDefinition.Json))],
                [],
                current.Where(r => r.Usage != null).Select(r => JsonSerializer.Deserialize<BlockUsage>(r.Usage!, WorkflowDefinition.Json))
                    .OfType<BlockUsage>().ToArray());
            local.Add(id, own);
            var descendant = new List<Work>();
            if (depth < Subflows.Depth)
                foreach (var child in children[id])
                {
                    if (graph.ResolvedFlows?.GetValueOrDefault(child.BlockId) is { } frozen) addresses[child.Id] = frozen.Source;
                    var endOfChild = child.EndedAt ?? end;
                    var nested = Build(child.Id, endOfChild, depth + 1);
                    if (child.LockName != null)
                        nested = nested with { Locks = [new(child.StartedAt, child.AcquiredAt ?? endOfChild), .. nested.Locks] };
                    work[child.Id] = nested;
                    descendant.Add(nested);
                }
            return work[id] = Combine([own, .. descendant]);
        }
    }

    private static Work Combine(IEnumerable<Work> items)
    {
        var array = items.ToArray();
        return new(array.SelectMany(x => x.Waits).ToArray(), array.SelectMany(x => x.Locks).ToArray(),
            array.SelectMany(x => x.Usage).ToArray());
    }

    private InvocationMeasure Measure(Work data, DateTime start, DateTime end) =>
        new(Math.Max(0, (end - start).TotalSeconds), TotalSeconds(data.Waits, start, end), TotalSeconds(data.Locks, start, end), Usage(data.Usage));

    internal InvocationMeasure? ForCaller(BlockRow row)
    {
        var parts = sites[(row.InvocationId, row.BlockId, row.Round)].Where(i => work.ContainsKey(i.Id)).Select(i => work[i.Id]).ToArray();
        return parts.Length == 0 ? null : Measure(Combine(parts), row.StartedAt, row.EndedAt ?? root.EndedAt ?? now);
    }

    internal InvocationMeasure? ForAttempt(FlowInvocationRow row) =>
        work.TryGetValue(row.Id, out var data) ? Measure(data, row.StartedAt, row.EndedAt ?? root.EndedAt ?? now) : null;

    internal InvocationMeasure ForRoot() => Measure(work[""], root.CreatedAt, root.EndedAt ?? now);

    internal InvocationFact[] Facts(IEnumerable<FlowInvocationRow> attempts) =>
        attempts.Where(i => addresses.ContainsKey(i.Id) && work.ContainsKey(i.Id))
            .Select(i => new InvocationFact(addresses[i.Id], Service.Facts.Fingerprint(definitions[i.Id]), i.Status,
                i.EndedAt != null, ForAttempt(i)! with { Usage = null }, Usage(local[i.Id].Usage), ChecksIn(i.Id), DecisionsIn(i.Id))).ToArray();

    private InvocationCheckFact[]? ChecksIn(string scope)
    {
        var blocks = definitions[scope].Blocks.Where(b => b.Type == "checks").ToDictionary(b => b.Id);
        var checks = byScope[scope].Where(r => blocks.ContainsKey(r.BlockId))
            .Select(r => new InvocationCheckFact(r.BlockId, r.Round, Service.Facts.ReadChecks(r, blocks[r.BlockId])))
            .Where(r => r.Checks.Length > 0).ToArray();
        return checks.Length == 0 ? null : checks;
    }

    private DecisionFact[]? DecisionsIn(string scope)
    {
        var blocks = definitions[scope].Blocks.Where(b => b.Type == "wait").ToDictionary(b => b.Id);
        var events = history[scope].OrderBy(e => e.Id).ToArray();
        var decisions = byScope[scope].Where(r => blocks.ContainsKey(r.BlockId))
            .Select(r => Service.Facts.ReadDecision(r, blocks[r.BlockId], events)).OfType<DecisionFact>().ToArray();
        return decisions.Length == 0 ? null : decisions;
    }

    internal string[]? ReturnedCheckFailures(BlockRow caller, string port)
    {
        if (caller.Status != BlockStatus.Done || caller.Port != port || caller.NotRun || port == WorkflowDefinition.ErrorPort ||
            definitions[caller.InvocationId].Blocks.FirstOrDefault(b => b.Id == caller.BlockId)?.Type != "flow" ||
            sites[(caller.InvocationId, caller.BlockId, caller.Round)].Where(i => i.Attempt == caller.CallAttempt).ToArray()
                is not [{ Status: RunStatus.Finished, EndedAt: not null } attempt]) return null;
        var graph = definitions[attempt.Id];
        var rows = byScope[attempt.Id];
        // Only a recorded, directly connected failed local check round that started the returned exit is evidence.
        // A join or an intervening block can make the reason ambiguous; do not infer it from output or attempt order.
        if (rows.Where(r => r.Status == BlockStatus.Done && graph.Blocks.Any(b => b.Id == r.BlockId && b.Type == "exit")).ToArray()
                is not [var exit] || exit.BlockId != port || Service.Facts.Cause(exit) is not { Port: "fail" } cause ||
            graph.Connections.Where(c => c.To == port).ToArray() is not [{ Port: "fail" } edge] || edge.From != cause.Block ||
            rows.Where(r => r.BlockId == cause.Block && r.Round == cause.Round).ToArray() is not [{ Status: BlockStatus.Done, Port: "fail" } gate])
            return null;
        var names = Service.Facts.ReadChecks(gate, graph.Blocks.FirstOrDefault(b => b.Id == gate.BlockId))
            .Where(c => c.Status == "fail").Select(c => c.Name).ToArray();
        return names.Length == 0 ? null : names;
    }

    internal static Interval[] Waiting(BlockRow row, BlockDefinition? block, IEnumerable<EventRow> events, DateTime boundary)
    {
        var end = row.EndedAt ?? boundary;
        if (row.NotRun || RunEngine.NeverBegan(row) || end < row.StartedAt) return [];
        if (block?.ManualDecision == true) return [new(row.StartedAt, end)];
        var result = new List<Interval>();
        if (block is { Type: "wait", DecisionMode: "agent" })
        {
            var pass = events.Where(e => e.BlockId == row.BlockId && e.Round == row.Round && e.At >= row.StartedAt && e.At <= end)
                .OrderBy(e => e.Id);
            DateTime? since = null;
            foreach (var e in pass)
            {
                if (e.Kind == "escalate") since ??= e.At;
                else if (e.Kind == "decide" && since is { } handedOff) { result.Add(new(handedOff, e.At)); since = null; }
            }
            if (since is { } open) result.Add(new(open, end));
        }
        if (row.Dialog != null)
            foreach (var entry in JsonSerializer.Deserialize<DialogEntry[]>(row.Dialog, WorkflowDefinition.Json) ?? [])
                if (DateTime.TryParse(entry.AskedAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var from))
                    result.Add(new(from, DateTime.TryParse(entry.AnsweredAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var to) ? to : end));
        return result.Select(r => Clip(r, row.StartedAt, end)).Where(r => r.From < r.To).ToArray();
    }

    private static Interval Clip(Interval r, DateTime start, DateTime end) =>
        new(r.From < start ? start : r.From, r.To > end ? end : r.To);

    private static double TotalSeconds(IEnumerable<Interval> intervals, DateTime start, DateTime end)
    {
        var total = 0d;
        var cursor = start;
        foreach (var span in intervals.Select(r => Clip(r, start, end)).Where(r => r.From < r.To).OrderBy(r => r.From))
        {
            var from = span.From > cursor ? span.From : cursor;
            if (span.To <= from) continue;
            total += (span.To - from).TotalSeconds;
            cursor = span.To;
        }
        return total;
    }

    internal static string? CostUnit(string? unit) =>
        string.IsNullOrEmpty(unit) ? "USD" : unit.Length <= 16 && unit.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? unit.ToUpperInvariant() : null;

    internal static Dictionary<string, double> Costs(IEnumerable<BlockUsage> usage) =>
        usage.SelectMany(u => u.Costs is { Count: > 0 } priced ? priced : u.Cost is { } cost
                ? new Dictionary<string, double> { [u.CostUnit ?? "USD"] = cost } : [])
            .Select(p => (Unit: CostUnit(p.Key), p.Value)).Where(p => p.Unit != null && double.IsFinite(p.Value))
            .GroupBy(p => p.Unit!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (g.Key, Total: g.Sum(v => v.Value))).Where(p => double.IsFinite(p.Total))
            .ToDictionary(p => p.Key, p => p.Total);

    internal static BlockUsage? Usage(IEnumerable<BlockUsage> rows)
    {
        var used = rows.ToArray();
        if (used.Length == 0) return null;
        var costs = Costs(used);
        return new(used.Sum(u => u.Turns), [], used.Sum(u => u.InputTokens), used.Sum(u => u.OutputTokens),
            used.Sum(u => u.CachedInputTokens), used.Sum(u => u.ReasoningTokens), costs.Count == 1 ? costs.Values.Single() : null,
            costs.Count == 1 ? costs.Keys.Single() : null, used.Sum(u => u.ToolCalls), used.Sum(u => u.DurationMs),
            used.Sum(u => u.PromptChars), Costs: costs.Count > 0 ? costs : null);
    }
}
