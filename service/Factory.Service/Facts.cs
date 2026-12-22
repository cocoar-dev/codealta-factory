using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

// The facts of a run: what the service observed of it, as names, numbers and choices from fixed lists, without what
// agents, sources and people wrote. They are what the counts of a workflow are made of, and what stays of a run when a
// clean-up removes it.
public sealed record CheckFact(string Name, string Status, double? Seconds);

// One round of a block. Seconds: how long it worked, without WaitedSeconds, the time it waited for a person (an answer
// to a question, or the decision of a wait block). NotRun: the row of a round limit, a round that never ran.
// NeverBegan: a pause holds the round, or held it until its run ended: it has no time and is no attempt of its block,
// while the way back that sent the work there counts.
// Fault: where the agent of a later round saw the fault that sent the work back: work, check or environment. What the
// problem was, in the agent's words, is not a fact: it stays with the run. Crossed: what led to the round is the token a
// person put behind CauseBlock by CausePort when the run began (BlockCause.Crossed). Reasons: why the agent of this round
// sent the work back (ReturnReason.Why), one for each of its findings.
public sealed record BlockFact(string Block, string Type, string? Preset, string? PresetVersion, int Round, string Status, string? Port,
    string? CauseBlock, string? CausePort, DateTime StartedAt, DateTime? EndedAt, double? Seconds, double WaitedSeconds, int Questions, string[] AnsweredIn,
    string? DecidedBy, bool HadNote, string? Fault, string? Verdict, Dictionary<string, double>? Metrics, CheckFact[]? Checks, BlockUsage? Usage, bool NotRun,
    int? CauseRound = null, string[]? SubflowFailedChecks = null, bool? Crossed = null, bool? NeverBegan = null, string[]? Reasons = null);

public sealed record EventFact(DateTime At, string Kind, string? Block, int? Round, string? By);
public sealed record InvocationCheckFact(string Block, int Round, CheckFact[] Checks);
// One decision of a wait block, with the fields of BlockFact.
public sealed record DecisionFact(string Block, int Round, string? Port, string? DecidedBy, bool HadNote, DateTime? EndedAt, double WaitedSeconds);
public sealed record InvocationFact(string Workflow, string Fingerprint, string Status, bool Ended, InvocationMeasure Measure, BlockUsage? LocalUsage,
    InvocationCheckFact[]? Checks = null, DecisionFact[]? Decisions = null);

// SourceKey: a hash of what the run started from, which tells that two runs had the same source without saying which.
// Labels: the labels of the source that read as names. Groups: what runs can be compared by besides their workflow:
// the values of the inputs that have fixed choices.
// Verdict: how the result was judged, by a person afterwards (VerdictBy: canvas, agent or alta) or else by the last
// block that gave one (VerdictBy: block). Walked: the blocks the token of a run that continues another passed when it
// began, in order, which count as visited before any round it ran. Crossed: the connections a person put its token on
// at their beginning then (RunWalk.Crossed), each a way back of the run when Back.
public sealed record RunFact(string Id, string Project, string? Space, string Workflow, string Fingerprint, string SourceKind, string? SourceKey, string[] Labels,
    Dictionary<string, string> Groups, string? Origin, string Status, string? Outcome, DateTime CreatedAt, DateTime? EndedAt, string? RestartOf, string? Verdict,
    string? VerdictBy, BlockFact[] Blocks, EventFact[] Events, string? Continues = null, string? ContinuedBy = null,
    InvocationFact[]? Invocations = null, double? HumanWaitSeconds = null, double? LockWaitSeconds = null, string[]? Walked = null, CrossedLine[]? Crossed = null);

public static class Facts
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public static readonly string[] Faults = ["work", "check", "environment"];
    // Why an agent sends work back: the requirement was not written down, was written so that it could be read in more
    // than one way, or was clear and is not met; no test proves it; or a technical fault no requirement speaks of.
    public static readonly string[] Whys = ["missing", "unclear", "unmet", "untested", "defect"];
    private const int MetricsLimit = 20, MetricName = 40, LabelsLimit = 20, LabelLength = 50, ReasonsLimit = 20, CriterionLength = 20;
    private static readonly string[] Actors = ["canvas", "agent", "alta", "trigger", "block", "person", "delegated", "skip"];
    private static readonly string[] CheckStates = ["pass", "fail", "skip"];

    // A label of a tracker is written by people: it is kept when it reads as a name, not as a sentence.
    private static bool IsName(string text, int length) =>
        text.Length > 0 && text.Length <= length && text.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '_' or '-' or ':' or '/') && text.Count(c => c == ' ') <= 3;

    private static string? Hashed(string? key) =>
        key == null ? null : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();

    // The version of a workflow as far as it changes what a run does: its blocks, connections, subflows, presets, scripts
    // and the commands of its checks. Where the canvas draws a block, what the workflow is called and how long its runs
    // are kept change nothing a run does, and so do not change the fingerprint.
    public static string Fingerprint(WorkflowDefinition definition)
    {
        var behaviour = definition.WithoutDrawing() with { DisplayName = null, KeepRuns = null, KeepWorktree = null, KeepSessions = null };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(behaviour, WorkflowDefinition.Json))))[..12].ToLowerInvariant();
    }

    public static RunFact Of(RunRow run, IReadOnlyList<BlockRow> rows, IReadOnlyList<EventRow> events) => Of(run, rows, events, []);

    internal static RunFact Of(RunRow run, IReadOnlyList<BlockRow> rows, IReadOnlyList<EventRow> events, FlowInvocationRow[] attempts)
    {
        WorkflowDefinition? definition = null;
        try { definition = JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition, WorkflowDefinition.Json); }
        catch (JsonException) { }
        var source = RunEngine.SourceOf(run);
        var inputs = RunEngine.InputsOf(run);
        var groups = (definition?.Inputs ?? []).Where(input => input.Choices is { Length: > 0 } && inputs.TryGetValue(input.Name, out var value) && value.Length > 0)
            .ToDictionary(input => input.Name, input => inputs[input.Name]);
        var walk = RunEngine.WalkOf(run);
        var rootRows = rows.Where(r => r.InvocationId == "" && r.CarriedFrom == null).ToArray();
        var rootEvents = events.Where(e => e.InvocationId == "").ToArray();
        var measurements = definition == null || attempts.Length == 0 ? null
            : new InvocationMeasurements(run, definition, attempts, rows, events, run.EndedAt ?? DateTime.UtcNow);
        var rootRounds = rootRows.ToLookup(r => (r.BlockId, r.Round));
        var blocks = rootRows.OrderBy(row => row.Id).Select(row =>
        {
            var cause = Cause(row);
            var fact = Of(row, definition?.Blocks.FirstOrDefault(b => b.Id == row.BlockId),
                CauseOf(row, rootRows, definition, walk == null), rootEvents);
            if (measurements != null && cause is { Crossed: not true } && row.Round > 0 &&
                definition!.Connections.Any(c => c.From == cause.Block && c.Port == cause.Port && c.To == row.BlockId) &&
                rootRounds[(cause.Block, cause.Round)].ToArray() is [var caller])
                fact = fact with { SubflowFailedChecks = measurements.ReturnedCheckFailures(caller, cause.Port) };
            return measurements?.ForCaller(row) is { } measure ? fact with
            {
                Seconds = row.EndedAt != null ? measure.Seconds : null, WaitedSeconds = measure.HumanWaitSeconds, Usage = measure.Usage
            } : fact;
        }).ToArray();
        var given = run.Verdict == null ? null : JsonSerializer.Deserialize<RunVerdict>(run.Verdict, WorkflowDefinition.Json);
        var judged = blocks.LastOrDefault(b => b.Verdict != null);
        return new RunFact(run.Id, run.Project, run.Space, run.Workflow, definition == null ? "" : Fingerprint(definition), source?.Kind ?? "text", Hashed(run.SourceKey),
            (source?.Labels ?? []).Where(label => IsName(label, LabelLength)).Distinct().Take(LabelsLimit).ToArray(), groups, OriginKind(run.Origin), run.Status, run.Outcome,
            run.CreatedAt, run.EndedAt, run.RestartOf,
            given?.Value ?? judged?.Verdict, given != null ? given.By?.Kind ?? "person" : judged != null ? "block" : null, blocks,
            rootEvents.OrderBy(e => e.Id).Select(e => new EventFact(e.At, e.Kind, e.BlockId, e.Round, OriginKind(e.By))).ToArray(), run.Continues, run.ContinuedBy,
            measurements?.Facts(attempts), measurements?.ForRoot().HumanWaitSeconds, measurements?.ForRoot().LockWaitSeconds, walk?.Passed.Select(p => p.Block).ToArray(), walk?.Crossed);
    }

    // What led to a round, as the facts of its run say it, for Insights and the counters of the ways back alike: the cause
    // it recorded, or for a run kept before rounds said so (inferring: it has no walk) the one they infer.
    // own: the rounds the run ran itself.
    internal static BlockCause? CauseOf(BlockRow row, IReadOnlyList<BlockRow> own, WorkflowDefinition? definition, bool inferring) =>
        Cause(row) ?? (inferring ? Inferred(row, own, definition) : null);

    private static string? OriginKind(string? origin)
    {
        if (origin == null) return null;
        // Who did something is one of a few kinds; anything else a caller said is "other".
        try { return JsonSerializer.Deserialize<RunOrigin>(origin, WorkflowDefinition.Json)?.Kind is { } kind ? Actors.Contains(kind) ? kind : "other" : null; }
        catch (JsonException) { return null; }
    }

    // What led to a round that was kept before rounds said so: the last result before it whose port leads to the block,
    // by when it ended, of a round saved before it. The prompt of the round is told the same (BlockRunner), and a run that
    // continues such a run takes it for the round at an entry. What such a run cannot tell: of two blocks that started
    // together where one also leads to the other, the one that ended within the second before may be taken for the cause
    // of the other's first round; a run that records causes knows. Where branches ran side by side this is a guess, which is why a round now records it when it starts.
    internal static BlockCause? Inferred(BlockRow row, IReadOnlyList<BlockRow> rows, WorkflowDefinition? definition) =>
        definition == null ? null : rows.Where(r => r.Id < row.Id && r.Status == BlockStatus.Done && r.Port != null && r.EndedAt != null && r.EndedAt <= row.StartedAt.AddSeconds(1)
                && definition.Connections.Any(c => c.From == r.BlockId && c.Port == r.Port && c.To == row.BlockId))
            .OrderBy(r => r.EndedAt).ThenBy(r => r.Id).Select(r => new BlockCause(r.BlockId, r.Port!, r.Round)).LastOrDefault();

    private static BlockFact Of(BlockRow row, BlockDefinition? block, BlockCause? cause, IReadOnlyList<EventRow> events)
    {
        string? fault = null, verdict = null, decidedBy = null;
        var hadNote = false;
        Dictionary<string, double>? metrics = null;
        CheckFact[]? checks = null;
        string[]? reasons = null;
        try
        {
            using var output = JsonDocument.Parse(row.Output ?? "null");
            if (output.RootElement is { ValueKind: JsonValueKind.Object } result)
            {
                if (Text(result, "fault") is { } said && Faults.Contains(said)) fault = said;
                if (Text(result, "verdict") is { } judged && RunVerdict.Values.Contains(judged)) verdict = judged;
                if (result.TryGetProperty("metrics", out var numbers) && numbers.ValueKind == JsonValueKind.Object)
                    // A name of a number is a name: letters, digits, '.', '_' and '-'. So no sentence comes into the facts this way.
                    metrics = numbers.EnumerateObject().Where(n => Finite(n.Value) != null && n.Name.Length is > 0 and <= MetricName
                            && n.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
                        .DistinctBy(n => n.Name).Take(MetricsLimit).ToDictionary(n => n.Name, n => Finite(n.Value)!.Value);
                if (metrics is { Count: 0 }) metrics = null;
                checks = DefinedChecks(block, result);
                reasons = Reasons(result)?.Select(r => r.Why).ToArray();
                if (block?.Type == "wait")
                {
                    hadNote = !string.IsNullOrWhiteSpace(Text(result, "note"));
                    if (result.TryGetProperty("by", out var who) && who.ValueKind == JsonValueKind.Object && Text(who, "kind") is { } kind)
                        decidedBy = Actors.Contains(kind) ? kind : "other";
                }
            }
        }
        catch (JsonException) { }
        var dialog = row.Dialog == null ? [] : JsonSerializer.Deserialize<List<DialogEntry>>(row.Dialog, WorkflowDefinition.Json) ?? [];
        // The time a question waited for its answer; an open one waits until the round ended.
        var asked = dialog.Sum(entry => DateTime.TryParse(entry.AskedAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var from)
            ? Math.Max(0, ((DateTime.TryParse(entry.AnsweredAt, null, System.Globalization.DateTimeStyles.RoundtripKind, out var to) ? to : row.EndedAt ?? from) - from).TotalSeconds) : 0);
        var began = !RunEngine.NeverBegan(row);
        var whole = began && row.EndedAt is { } ended ? Math.Max(0, (ended - row.StartedAt).TotalSeconds) : (double?)null;
        // A delegated decision only waits for a person after handing the round back.
        var waited = block?.ManualDecision == true ? whole ?? 0 : asked;
        if (block is { Type: "wait", DecisionMode: "agent" } && row.EndedAt is { } end
            && events.LastOrDefault(e => e.Kind == "escalate" && e.BlockId == row.BlockId && e.Round == row.Round) is { } handoff)
            waited = Math.Max(0, (end - handoff.At).TotalSeconds);
        return new BlockFact(row.BlockId, block?.Type ?? "", block?.Use, block?.UseVersion, row.Round, row.Status, row.Port, cause?.Block, cause?.Port,
            row.StartedAt, row.EndedAt, whole is { } all ? Math.Round(Math.Max(0, all - waited), 1) : null, Math.Round(waited, 1), dialog.Count,
            dialog.Where(d => d.AnsweredIn != null).Select(d => d.AnsweredIn!).Distinct().ToArray(), decidedBy, hadNote, fault, verdict, metrics, checks,
            row.Usage == null ? null : JsonSerializer.Deserialize<BlockUsage>(row.Usage, WorkflowDefinition.Json) is { } used ? used with { LastTurn = null, Sessions = null } : null,
            row.NotRun, cause?.Round, Crossed: cause?.Crossed, NeverBegan: began ? null : true, Reasons: reasons);
    }

    // Neither a script's own "checks" nor a subflow's published returns are check evidence.
    private static CheckFact[]? DefinedChecks(BlockDefinition? block, JsonElement result)
    {
        if (block is not { Type: "checks", Checks: { } defined } || !result.TryGetProperty("checks", out var ran) ||
            ran.ValueKind != JsonValueKind.Array) return null;
        var names = defined.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        return ran.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object && Text(c, "name") is { } name && names.Contains(name))
            .GroupBy(c => Text(c, "name")!).Where(g => g.Count() == 1)
            .Select(g => (g.Key, Check: g.Single())).Where(c => CheckStates.Contains(Text(c.Check, "status")))
            .Select(c => new CheckFact(c.Key, Text(c.Check, "status")!,
                c.Check.TryGetProperty("seconds", out var took) && Finite(took) is double seconds &&
                seconds >= 0 && seconds <= TimeSpan.MaxValue.TotalSeconds ? seconds : null)).ToArray();
    }

    internal static CheckFact[] ReadChecks(BlockRow row, BlockDefinition? block)
    {
        if (block?.Type != "checks" || row.Output == null || row.NotRun || row.Status is not (BlockStatus.Done or BlockStatus.Failed)) return [];
        try
        {
            using var output = JsonDocument.Parse(row.Output);
            return output.RootElement.ValueKind == JsonValueKind.Object ? DefinedChecks(block, output.RootElement) ?? [] : [];
        }
        catch (JsonException) { return []; }
    }

    // The decision a wait block of a subflow took in this round; events are those of its invocation.
    internal static DecisionFact? ReadDecision(BlockRow row, BlockDefinition block, IReadOnlyList<EventRow> events) =>
        block.Type == "wait" && row.Status == BlockStatus.Done && !row.NotRun ? DecisionOf(Of(row, block, null, events)) : null;

    internal static DecisionFact DecisionOf(BlockFact round) =>
        new(round.Block, round.Round, round.Port, round.DecidedBy, round.HadNote, round.EndedAt, round.WaitedSeconds);

    private const int ProblemLength = 240;

    // What a block said was wrong: the problem (its output field "problem") as one line of limited length, and where
    // the fault lay (its field "fault"), and why it sent the work back (its field "reasons"); null for what it did not say.
    // The sentence and the criterion of a reason are the words of an agent, read from a run that is still kept, and never
    // part of the facts.
    public static (string? Problem, string? Fault, ReturnReason[]? Reasons) Said(string? output)
    {
        try
        {
            using var parsed = JsonDocument.Parse(output ?? "null");
            if (parsed.RootElement.ValueKind != JsonValueKind.Object) return default;
            var line = string.Join(' ', (Text(parsed.RootElement, "problem") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return (line.Length == 0 ? null : line.Length <= ProblemLength ? line : line[..(ProblemLength - 1)] + "…",
                Text(parsed.RootElement, "fault") is { } fault && Faults.Contains(fault) ? fault : null, Reasons(parsed.RootElement));
        }
        catch (JsonException) { return default; }
    }

    // The reasons an agent gave for sending the work back, one for each finding. One with a "why" that is not of the list
    // is left out; a criterion that is a sentence rather than a number such as AC-2 is left out of its reason.
    private static ReturnReason[]? Reasons(JsonElement output) =>
        output.TryGetProperty("reasons", out var given) && given.ValueKind == JsonValueKind.Array
            && given.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object && Whys.Contains(Text(r, "why"))).Take(ReasonsLimit)
                .Select(r => new ReturnReason(Text(r, "why")!, Text(r, "criterion")?.Trim() is { } criterion && IsName(criterion, CriterionLength) ? criterion : null)).ToArray()
                is { Length: > 0 } reasons ? reasons : null;

    public static string? Problem(string? output) => Said(output).Problem;

    internal static BlockCause? Cause(BlockRow row) => row.Cause == null ? null : JsonSerializer.Deserialize<BlockCause>(row.Cause, WorkflowDefinition.Json);

    // A number that can be counted and written again: not one past what a double holds.
    private static double? Finite(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

// The counts of the runs of a workflow, made from their facts without a model: how runs ended, where work went back,
// which checks fail, what people decide, what it took and cost. Every number says what it is counted over.
public static class Stats
{
    private static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? null : Math.Round(sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2, 1);
    }

    private static double? Share(int part, int whole) => whole == 0 ? null : Math.Round((double)part / whole, 2);

    private static object[] CheckCounts(IEnumerable<(string Block, int Round, CheckFact Check)> rounds) =>
        rounds.GroupBy(x => (x.Block, x.Check.Name)).Select(check => new
        {
            block = check.Key.Block, check = check.Key.Name, ran = check.Count(x => x.Check.Status is "pass" or "fail"),
            failed = check.Count(x => x.Check.Status == "fail"), failedInFirstRound = check.Count(x => x.Check.Status == "fail" && x.Round == 0),
            skipped = check.Count(x => x.Check.Status == "skip"), medianSeconds = Median(check.Where(x => x.Check.Seconds != null).Select(x => x.Check.Seconds!.Value))
        }).ToArray();

    private static object[] DecisionCounts(IEnumerable<DecisionFact> rounds) =>
        rounds.GroupBy(d => d.Block).Select(at =>
        {
            var inOrder = at.OrderBy(d => d.EndedAt).ToList();
            var latest = inOrder[^1].Port;
            return new
            {
                block = at.Key, decisions = inOrder.Count, ports = Count(inOrder, d => d.Port), withNote = inOrder.Count(d => d.HadNote),
                by = Count(inOrder, d => d.DecidedBy ?? "unknown"),
                // How often the latest choice was made without another one in between.
                latest, latestInARow = inOrder.AsEnumerable().Reverse().TakeWhile(d => d.Port == latest).Count(),
                medianWaitedMinutes = Median(inOrder.Select(d => d.WaitedSeconds / 60))
            };
        }).ToArray();

    private static Dictionary<string, int> Count<T>(IEnumerable<T> items, Func<T, string?> key) =>
        items.Select(key).Where(k => k != null).GroupBy(k => k!).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count());

    // How a run ended, with what is on its way named as what it is.
    private static string Ending(RunFact run) => run.Status switch
    {
        RunStatus.Finished => run.Outcome ?? "success",
        var other => other
    };

    private static object? Usage(IEnumerable<BlockFact> blocks) => Usage(blocks.Select(b => b.Usage).OfType<BlockUsage>());

    private static object? Usage(IEnumerable<BlockUsage> usage)
    {
        var used = usage.ToList();
        if (used.Count == 0) return null;
        var costs = InvocationMeasurements.Costs(used);
        return new
        {
            rounds = used.Count, turns = used.Sum(u => u.Turns), inputTokens = used.Sum(u => u.InputTokens), outputTokens = used.Sum(u => u.OutputTokens),
            cachedInputTokens = used.Sum(u => u.CachedInputTokens), reasoningTokens = used.Sum(u => u.ReasoningTokens),
            // Costs in different units are not added up.
            cost = costs.Count == 1 ? Math.Round(costs.Values.Single(), 4) : (double?)null, costUnit = costs.Count == 1 ? costs.Keys.Single() : null,
            costs = costs.Count > 1 ? costs.ToDictionary(p => p.Key, p => Math.Round(p.Value, 4)) : null,
            toolCalls = used.Sum(u => u.ToolCalls), medianPromptChars = Median(used.Where(u => u.PromptChars > 0).Select(u => (double)u.PromptChars)),
            models = Count(used.SelectMany(u => u.Models), model => model)
        };
    }

    // The rounds of the blocks of a run that began because work was sent back, by the rule of the limits (RunEngine.Ours
    // and RunEngine.Back), over the order of the rounds, which is that of their rows. A cause kept without its round, as
    // facts of a run kept before rounds said it, counts as one of this run. The connections a person put the token on
    // are not among them: they are ways back of their own (WaysBack).
    internal static IEnumerable<BlockFact> SentBack(RunFact run)
    {
        var walked = run.Walked ?? [];
        var ran = run.Blocks.Where(b => !b.NotRun).ToList();
        (int, long) First(string block) => RunEngine.FirstVisit(walked, block, ran.FindIndex(b => b.Block == block) is var at and >= 0 ? at : null);
        bool Own(string block, int round) => ran.Any(c => c.Block == block && c.Round == round);
        return ran.Where(b => b is { CauseBlock: { } from, CausePort: { } port }
            && (b.CauseRound is not { } round || RunEngine.Ours(new BlockCause(from, port, round, b.Crossed), Own)) && RunEngine.Back(b.Block, from, First));
    }

    // Every way back of a run, each once: the rounds that came back (SentBack), and the connections a person put the token
    // on that send work back (RunFact.Crossed), which no round of the run stands for.
    internal static IEnumerable<(string From, string Port, string To, BlockFact? Round)> WaysBack(RunFact run) =>
        SentBack(run).Select(b => (b.CauseBlock!, b.CausePort!, b.Block, (BlockFact?)b)).Concat((run.Crossed ?? []).Where(c => c.Back).Select(c => (c.From, c.Port, c.To, (BlockFact?)null)));

    // Whether a round is the first a block ran in its run.
    private static bool FirstRound(RunFact run, BlockFact block) => ReferenceEquals(run.Blocks.FirstOrDefault(b => b.Block == block.Block && Began(b)), block);

    // Whether a round began: not one its limit stopped, and not one a pause holds or held until its run ended.
    private static bool Began(BlockFact block) => !block.NotRun && block.NeverBegan != true;

    // Why the agent of a round that sent work back did so, one for each of its findings.
    private static IEnumerable<string> ReasonsOf(RunFact run, string? block, int? round) =>
        run.Blocks.Where(b => b.Block == block && b.Round == round && b.Reasons != null).SelectMany(b => b.Reasons!);

    private static object Summary(IReadOnlyList<RunFact> runs)
    {
        var ended = runs.Where(r => r.EndedAt != null).ToList();
        var ran = runs.SelectMany(r => r.Blocks).Where(Began).ToList();
        var sentBack = runs.Sum(r => WaysBack(r).Count());
        int Events(string kind) => runs.Sum(r => r.Events.Count(e => e.Kind == kind));
        return new
        {
            runs = runs.Count,
            first = runs.Min(r => r.CreatedAt).ToString("yyyy-MM-dd"), last = runs.Max(r => r.CreatedAt).ToString("yyyy-MM-dd"),
            outcomes = Count(runs, Ending),
            verdicts = Count(runs, r => r.Verdict) is { Count: > 0 } verdicts ? verdicts : null,
            // How often work was sent back, and in how many of the runs.
            sentBack, sentBackPerRun = Math.Round((double)sentBack / runs.Count, 2), runsWithRework = runs.Count(r => WaysBack(r).Any()),
            // Why the agents sent it back, one for each finding; a round that sent work back to several blocks counts once.
            reasons = Count(runs.SelectMany(r => SentBack(r).Select(b => (b.CauseBlock, b.CauseRound)).Distinct().SelectMany(from => ReasonsOf(r, from.CauseBlock, from.CauseRound))),
                why => why) is { Count: > 0 } reasons ? reasons : null,
            // What a person had to do that the workflow did not plan: answer a question, retry, cancel, restart.
            unplanned = new
            {
                questions = ran.Sum(b => b.Questions), retries = Events("retry"), cancels = Events("cancel"), restarts = runs.Count(r => r.RestartOf != null),
                // A retry lets the block run after all, so the event counts; a run kept from before events has only the row.
                roundLimits = runs.Sum(r => Math.Max(r.Events.Count(e => e.Kind == "round-limit"), r.Blocks.Count(b => b.NotRun))), failures = Events("failed")
            },
            medianMinutes = Median(ended.Select(r => (r.EndedAt!.Value - r.CreatedAt).TotalMinutes)),
            medianWaitedMinutes = Median(ended.Select(r => (r.HumanWaitSeconds ?? r.Blocks.Sum(b => b.WaitedSeconds)) / 60)),
            medianLockWaitedMinutes = Median(ended.Where(r => r.LockWaitSeconds != null).Select(r => r.LockWaitSeconds!.Value / 60)),
            usage = Usage(ran)
        };
    }

    private const int ProblemsShown = 8;

    // The groups a run belongs to besides its workflow: each label of its source, the kind of its source, and each
    // value of an input that has fixed choices.
    private static IEnumerable<string> GroupsOf(RunFact run) =>
        run.Labels.Select(label => "label:" + label).Concat(run.Groups.Select(g => "input:" + g.Key + "=" + g.Value)).Append("source:" + run.SourceKind).Distinct();

    // said: what the blocks of the runs that are still kept said the problem was, by run, block and round.
    // group: only the runs of this group, as GroupsOf names it. The groups of a workflow are named over all its runs, so
    // that the others can still be chosen.
    // The times a person names for the runs to count, as the moments they began between: a text with a zone is that
    // moment, one without is of this computer, and a day alone is the whole day, so that "to" a day includes it.
    public static (DateTime? From, DateTime? To) Between(string? from, string? to)
    {
        static DateTime? Moment(string? text, bool end)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (!DateTimeOffset.TryParse(text.Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var moment))
                throw new FactoryException(new($"'{text}' ist kein Zeitpunkt. Zum Beispiel 2026-12-14 oder 2026-12-14T08:30.", $"'{text}' is no date or time. For example 2026-12-14 or 2026-12-14T08:30."));
            return (end && DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", out _) ? moment.AddDays(1) : moment).UtcDateTime;
        }
        var between = (From: Moment(from, false), To: Moment(to, true));
        return between.From >= between.To ? throw new FactoryException(new("Der Zeitraum endet, bevor er beginnt.", "The period ends before it begins.")) : between;
    }

    // from, to: only the runs that began from the one moment up to the other, besides those of the last days.
    // run: only this run, of those in the period.
    public static string Of(IEnumerable<RunFact> all, string? workflow, int days, DateTime now, IReadOnlyDictionary<(string Run, string Block, int Round), string>? said = null,
        string? group = null, DateTime? from = null, DateTime? to = null, string? run = null)
    {
        var inTime = all.Where(r => (workflow == null || r.Workflow == workflow || r.Workflow.EndsWith("/" + workflow, StringComparison.Ordinal))
            && (days <= 0 || r.CreatedAt >= now.AddDays(-days)) && (from == null || r.CreatedAt >= from) && (to == null || r.CreatedAt < to)).ToList();
        var groupsOf = inTime.GroupBy(r => r.Workflow).ToDictionary(g => g.Key, g => g.ToList());
        var chosen = inTime.Where(r => (group == null || GroupsOf(r).Contains(group)) && (run == null || r.Id == run)).ToList();
        var workflows = chosen.GroupBy(r => r.Workflow).OrderBy(g => g.Key, StringComparer.Ordinal).Select(group =>
        {
            var runs = group.OrderBy(r => r.CreatedAt).ToList();
            var rounds = runs.SelectMany(r => r.Blocks.Where(Began).Select(b => (Run: r, Block: b))).ToList();
            var blocks = rounds.GroupBy(x => x.Block.Block).Select(of =>
            {
                var perRun = of.GroupBy(x => x.Run.Id).ToList();
                return new
                {
                    block = of.Key, type = of.First().Block.Type, runs = perRun.Count, rounds = of.Count(),
                    // The runs in which the first round of the block was its last, of those that reached it.
                    firstPass = Share(perRun.Count(g => g.Count() == 1), perRun.Count),
                    medianSeconds = Median(of.Where(x => x.Block.Seconds != null).Select(x => x.Block.Seconds!.Value)),
                    questions = of.Sum(x => x.Block.Questions), failed = of.Count(x => x.Block.Status == BlockStatus.Failed),
                    faults = Count(of, x => x.Block.Fault) is { Count: > 0 } faults ? faults : null,
                    verdicts = Count(of, x => x.Block.Verdict) is { Count: > 0 } verdicts ? verdicts : null,
                    // The numbers the block reported itself, each over the rounds that reported it.
                    metrics = of.Where(x => x.Block.Metrics != null).SelectMany(x => x.Block.Metrics!).GroupBy(m => m.Key).OrderBy(m => m.Key, StringComparer.Ordinal)
                        .ToDictionary(m => m.Key, m => new { rounds = m.Count(), sum = Math.Round(m.Sum(v => v.Value), 4), median = Median(m.Select(v => v.Value)) }) is { Count: > 0 } metrics ? metrics : null,
                    usage = Usage(of.Select(x => x.Block))
                };
            }).ToList();
            // The ways back, by what sent the work back to which block.
            // A way back a person put the token on stands for no round, and so tells no fault, check or problem.
            var rework = runs.SelectMany(r => WaysBack(r).Select(w => (Run: r, Way: w))).GroupBy(x => (x.Way.From, x.Way.Port, x.Way.To))
                .Select(ways => (ways.Key, All: ways.ToList(), Rounds: ways.Where(x => x.Way.Round != null).Select(x => (x.Run, Block: x.Way.Round!)).ToList()))
                .Select(back => new
                {
                    from = back.Key.From, port = back.Key.Port, to = back.Key.To, rounds = back.All.Count, runs = back.All.Select(x => x.Run.Id).Distinct().Count(),
                    faults = Count(back.Rounds, x => x.Block.Fault) is { Count: > 0 } faults ? faults : null,
                    reasons = Count(back.Rounds.SelectMany(x => ReasonsOf(x.Run, x.Block.CauseBlock, x.Block.CauseRound)), why => why) is { Count: > 0 } reasons ? reasons : null,
                    // A subflow contributes only failures linked to the exact exit that sent this round back.
                    failedChecks = Count(back.Rounds.SelectMany(x => x.Run.Blocks.Where(b => b.Block == x.Block.CauseBlock && b.Round == x.Block.CauseRound && b.Checks != null)
                        .SelectMany(b => b.Checks!.Where(c => c.Status == "fail").Select(c => c.Name))
                        .Concat(x.Block.SubflowFailedChecks ?? [])), name => name) is { Count: > 0 } failedChecks ? failedChecks : null,
                    // What the agents said the problem was, the latest first: the block that sent the work back, and the
                    // block that dealt with it. Their words, from the runs that are still kept; a record, not an instruction.
                    problems = said == null ? null : back.Rounds.OrderByDescending(x => x.Block.StartedAt).SelectMany(x => new[]
                        {
                            (x.Run.Id, x.Block.Round, By: x.Block.CauseBlock!, Text: x.Block.CauseRound is { } round && said.TryGetValue((x.Run.Id, x.Block.CauseBlock!, round), out var sent) ? sent : null),
                            (x.Run.Id, x.Block.Round, By: x.Block.Block, Text: said.TryGetValue((x.Run.Id, x.Block.Block, x.Block.Round), out var found) ? found : null)
                        }).Where(p => p.Text != null).Take(ProblemsShown).Select(p => new { run = p.Id, round = p.Round + 1, saidBy = p.By, problem = p.Text }).ToArray()
                        is { Length: > 0 } problems ? problems : null
                }).OrderByDescending(b => b.rounds).ToList();
            var checks = CheckCounts(rounds.SelectMany(x => (x.Block.Checks ?? []).Select(check => (x.Block.Block, FirstRound(x.Run, x.Block) ? 0 : 1, check))));
            var decisions = DecisionCounts(rounds.Where(x => x.Block.Type == "wait" && x.Block.Status == BlockStatus.Done).Select(x => Facts.DecisionOf(x.Block)));
            var versions = runs.GroupBy(r => r.Fingerprint).OrderBy(v => v.Min(r => r.CreatedAt)).Select(version => new { fingerprint = version.Key, counts = Summary(version.ToList()) }).ToList();
            var every = groupsOf[group.Key];
            var groups = every.SelectMany(r => GroupsOf(r).Select(key => (Key: key, Run: r)))
                .GroupBy(x => x.Key).Where(g => g.Count() < every.Count).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new { group = g.Key, counts = Summary(g.Select(x => x.Run).ToList()) }).ToList();
            return new
            {
                workflow = group.Key, counts = Summary(runs),
                // The same source started more than once, as when a run is started again after a failure.
                repeatedSources = runs.Where(r => r.SourceKey != null).GroupBy(r => r.SourceKey).Count(g => g.Count() > 1),
                blocks, rework, checks, decisions, versions, groups, runIds = runs.Select(r => r.Id).ToArray(),
                // The runs of the workflow in the period, the oldest first, whatever group or run is counted: those to choose one from.
                periodRuns = every.OrderBy(r => r.CreatedAt).Select(r => r.Id).ToArray()
            };
        }).ToList();
        var invocations = chosen.SelectMany(r => r.Invocations ?? []).GroupBy(i => (i.Workflow, i.Fingerprint))
            .OrderBy(g => g.Key.Workflow, StringComparer.Ordinal).ThenBy(g => g.Key.Fingerprint, StringComparer.Ordinal)
            .Select(g => new
            {
                workflow = g.Key.Workflow, fingerprint = g.Key.Fingerprint, attempts = g.Count(), outcomes = Count(g, i => i.Status),
                medianSeconds = Median(g.Where(i => i.Ended).Select(i => i.Measure.Seconds)),
                medianHumanWaitSeconds = Median(g.Where(i => i.Ended).Select(i => i.Measure.HumanWaitSeconds)),
                medianLockWaitSeconds = Median(g.Where(i => i.Ended).Select(i => i.Measure.LockWaitSeconds)),
                usage = Usage(g.Select(i => i.LocalUsage).OfType<BlockUsage>()),
                checks = CheckCounts(g.SelectMany(i => i.Checks ?? []).SelectMany(r => r.Checks.Select(c => (r.Block, r.Round, c)))) is { Length: > 0 } checks ? checks : null,
                decisions = DecisionCounts(g.SelectMany(i => i.Decisions ?? [])) is { Length: > 0 } decisions ? decisions : null
            }).ToArray();
        return JsonSerializer.Serialize(new { days, from, to, group, run, runs = chosen.Count, workflows,
            invocations = invocations.Length == 0 ? null : invocations }, Facts.Json);
    }
}
