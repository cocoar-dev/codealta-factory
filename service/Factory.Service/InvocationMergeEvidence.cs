using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public static partial class MergeModule
{
    private sealed class EvidenceFrame(WorkflowDefinition definition, BlockRow[] rounds, FlowInvocationRow? attempt,
        EvidenceFrame? parent, BlockRow? caller, string? barrier)
    {
        public readonly WorkflowDefinition Definition = definition;
        public readonly BlockRow[] Rounds = rounds;
        public readonly FlowInvocationRow? Attempt = attempt;
        public readonly EvidenceFrame? Parent = parent;
        public readonly BlockRow? Caller = caller;
        public readonly string? Barrier = barrier;
        public string Id => Attempt?.Id ?? "";
        public readonly Dictionary<string, EvidenceFrame> Children = new();
        public BlockRow? Latest(string id) => Rounds.Where(r => r.BlockId == id).MaxBy(r => r.Round);
        public BlockRow? Find(string id, int round) => Rounds.SingleOrDefault(r => r.BlockId == id && r.Round == round);

        private HashSet<string>? possible;
        public bool Relevant(string block) => (possible ??= PossibleBlocks()).Contains(block);

        private HashSet<string> PossibleBlocks()
        {
            // Actual rounds and their recorded predecessors are evidence even after their branches have ended.
            var known = Rounds.Select(r => r.BlockId).Concat(Rounds.Select(Facts.Cause).OfType<Factory.Contracts.BlockCause>().Select(c => c.Block)).ToHashSet();
            var live = Reach(Rounds.Where(r => r.Status != BlockStatus.Done).Select(r => r.BlockId), null);
            // A completed, non-reenterable fork has actually chosen a port. Use the union of its past choices;
            // unknown or still reachable forks retain every port. This does not infer reachability from outputs.
            var chosen = Rounds.GroupBy(r => r.BlockId)
                .Where(g => !live.Contains(g.Key) && g.All(r => r.Status == BlockStatus.Done && !string.IsNullOrEmpty(r.Port)))
                .ToDictionary(g => g.Key, g => g.Select(r => r.Port!).ToHashSet());
            known.UnionWith(live);
            known.UnionWith(Reach([WorkflowDefinition.Start], chosen));
            return known;
        }

        private HashSet<string> Reach(IEnumerable<string> origins, Dictionary<string, HashSet<string>>? chosen)
        {
            var seen = new HashSet<string>();
            var next = new Stack<string>(origins);
            while (next.TryPop(out var id))
            {
                if (!seen.Add(id) || id == Barrier) continue;
                var ports = chosen?.GetValueOrDefault(id);
                foreach (var edge in Definition.Connections.Where(c => c.From == id && (ports == null || ports.Contains(c.Port)))) next.Push(edge.To);
            }
            return seen;
        }

        public bool Current(BlockRow row)
        {
            // A newer return through an earlier step can invalidate an old pass before the checks are reached again.
            // Also reject while other live branches can still reach this gate or call. Do not follow the merge's
            // own downstream error/rework edge while it is still waiting for this decision.
            var first = Rounds.GroupBy(b => b.BlockId).ToDictionary(g => g.Key, g => g.Min(b => b.Id));
            foreach (var other in Rounds)
            {
                if (other.Id == row.Id || other.BlockId == Barrier) continue;
                var open = other.Status is BlockStatus.Running or BlockStatus.Asking or BlockStatus.Waiting;
                var back = other.Id > row.Id && Latest(other.BlockId)?.Id == other.Id && Facts.Cause(other) is { } cause
                    && first.TryGetValue(cause.Block, out var from) && from >= first[other.BlockId];
                if ((open || back) && CanReach(other.BlockId, row.BlockId)) return false;
            }
            return true;
        }

        private bool CanReach(string from, string to)
        {
            var seen = new HashSet<string>();
            var next = new Stack<string>();
            next.Push(from);
            while (next.TryPop(out var id))
            {
                if (id == to) return true;
                if (id == Barrier || !seen.Add(id)) continue;
                foreach (var edge in Definition.Connections.Where(c => c.From == id)) next.Push(edge.To);
            }
            return false;
        }
    }

    internal static async Task<Verification?> VerifyInvocations(string directory, string? head, WorkflowDefinition root,
        BlockExecution merge, IReadOnlyList<BlockRow> history, IReadOnlyList<FlowInvocationRow> attempts, CancellationToken token)
    {
        var frames = new Dictionary<string, EvidenceFrame>(StringComparer.Ordinal);
        var roundsByScope = history.ToLookup(b => b.InvocationId);
        var attemptsById = attempts.ToDictionary(i => i.Id, StringComparer.Ordinal);
        var attemptsBySite = attempts.ToDictionary(i => (i.ParentId, i.BlockId, i.Round, i.Attempt));
        var barriers = new Dictionary<string, string>(StringComparer.Ordinal) { [merge.InvocationId] = merge.BlockId };
        var gates = new List<Gate>();

        // Record the live chain up to the merge. A merge from an old round or a replaced invocation cannot use
        // the newer attempt's gate evidence, even if its own callback arrived late.
        var scopeId = merge.InvocationId;
        var mergeGraph = root;
        for (var depth = 1; scopeId.Length != 0; depth++)
        {
            if (depth >= Subflows.Depth || !attemptsById.TryGetValue(scopeId, out var attempt) ||
                attempt.Status != RunStatus.Running || !barriers.TryAdd(attempt.ParentId, attempt.BlockId)) return Unavailable(head);
            if (depth == 1) mergeGraph = RunEngine.Definition(attempt);
            scopeId = attempt.ParentId;
        }
        if (mergeGraph.Blocks.FirstOrDefault(b => b.Id == merge.BlockId) is not { Type: "merge" } block) return Unavailable(head);
        var repo = block.Repo;

        Visit(root, new EvidenceFrame(root, roundsByScope[""].ToArray(), null, null, null, barriers.GetValueOrDefault("")),
            "", false, 1);
        if (!frames.TryGetValue(merge.InvocationId, out var live) ||
            live.Latest(merge.BlockId) is not { Status: BlockStatus.Running } current || current.Round != merge.Round || !merge.Matches(current))
            return Unavailable(head);
        if (gates.Count == 0) return null;

        var fullHead = FullCommitId(head) ? head : null;
        var tree = fullHead == null ? null : await Git.CommitTree(directory, fullHead, token);
        return new(fullHead, tree, gates.ToArray(), []) { ScopedPath = Trace(live, current) };

        void Visit(WorkflowDefinition definition, EvidenceFrame? frame, string address, bool stale, int depth)
        {
            if (frame != null) frames.Add(frame.Id, frame);
            foreach (var b in definition.Blocks.Where(b => b.Type == "checks" && b.Repo == repo && (frame == null || frame.Relevant(b.Id))))
            {
                var round = frame?.Latest(b.Id);
                var failure = frame == null || round == null ? "missing"
                    : stale || !frame.Current(round) ? "superseded"
                    : round.Status != BlockStatus.Done || round.Port != "pass" ? "not-passing" : null;
                var revision = failure == null ? PassingRevision(b, round!) : null;
                gates.Add(new Gate($"{address}{b.Id}", round?.Round ?? 0, revision?.Tree, revision != null)
                {
                    InvocationId = frame?.Attempt?.Id, Attempt = frame?.Attempt?.Attempt,
                    EvidenceFault = failure ?? (revision == null ? "inconsistent" : null)
                });
            }
            if (depth >= Subflows.Depth || definition.ResolvedFlows == null) return;
            foreach (var (id, frozen) in definition.ResolvedFlows)
            {
                if (frame != null && !frame.Relevant(id)) continue;
                var caller = frame?.Latest(id);
                EvidenceFrame? child = null;
                if (frame != null && caller is { Status: BlockStatus.Running or BlockStatus.Done }
                    && attemptsBySite.TryGetValue((frame.Id, id, caller.Round, caller.CallAttempt), out var attempt)
                    && attempt.StopState == null
                    && (caller.Status == BlockStatus.Running && attempt.Status == RunStatus.Running ||
                        caller.Status == BlockStatus.Done && attempt.Status == RunStatus.Finished)
                    && attempt.Definition == JsonSerializer.Serialize(frozen.Definition, WorkflowDefinition.Json))
                {
                    child = new EvidenceFrame(frozen.Definition, roundsByScope[attempt.Id].ToArray(), attempt, frame, caller, barriers.GetValueOrDefault(attempt.Id));
                    frame.Children.Add(id, child);
                }
                Visit(frozen.Definition, child, $"{address}{id}/", stale || frame != null && caller != null && !frame.Current(caller), depth + 1);
            }
        }
    }

    internal static Verification Unavailable(string? head) =>
        new(FullCommitId(head) ? head : null, null, [], []) { ScopedPath = [] };

    private static bool FullCommitId(string? id) => id?.Length is 40 or 64 && Git.IsCommitId(id);

    private static CheckedRevision? PassingRevision(BlockDefinition gate, BlockRow row)
    {
        try
        {
            using var json = JsonDocument.Parse(row.Output ?? "{}");
            var output = json.RootElement;
            if (output.ValueKind != JsonValueKind.Object || !output.TryGetProperty("checks", out var checks)
                || !output.TryGetProperty("revision", out var recorded) || recorded.ValueKind != JsonValueKind.Object
                || !recorded.TryGetProperty("changed", out var changed) || changed.ValueKind != JsonValueKind.False
                || checks.ValueKind != JsonValueKind.Array || gate.Checks is not { Length: > 0 } declared) return null;
            var actual = checks.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object &&
                c.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String && status.GetString() == "pass")
                .Select(c => c.GetProperty("name").GetString()).ToArray();
            if (actual.Length != checks.GetArrayLength() || !actual.SequenceEqual(declared.Select(c => c.Name))) return null;
            return CheckedRevision.From(output) is { Changed: false } revision && FullCommitId(revision.Head) && FullCommitId(revision.Tree) ? revision : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    // Trace saved round transitions, descending into a completed child at the real exit and ascending at its entry.
    // Neither this trace nor the gate rows are exposed through a flow's public output.
    private static EvidenceStep[] Trace(EvidenceFrame frame, BlockRow row)
    {
        var path = new List<EvidenceStep>();
        var seen = new HashSet<(string Scope, string Block, int Round)>();
        var returning = false;
        while (true)
        {
            if (seen.Add((frame.Id, row.BlockId, row.Round)))
                path.Add(new(frame.Id, row.BlockId, row.Round, row.Port));
            else if (!returning) break;
            if (!returning && frame.Children.TryGetValue(row.BlockId, out var nested) && nested.Caller?.Id == row.Id &&
                nested.Attempt?.Status == RunStatus.Finished &&
                nested.Rounds.Where(b => b.Status == BlockStatus.Done && nested.Definition.Block(b.BlockId).Type == "exit").ToArray() is [var exit])
            {
                frame = nested;
                row = exit;
            }
            else if (Facts.Cause(row) is { } cause && frame.Find(cause.Block, cause.Round) is { } prior && prior.Port == cause.Port)
            {
                row = prior;
                returning = false;
            }
            else if (frame.Parent is { } parent && frame.Caller is { } caller)
            {
                row = caller;
                frame = parent;
                returning = true;
            }
            else break;
        }
        path.Reverse();
        return path.ToArray();
    }
}
