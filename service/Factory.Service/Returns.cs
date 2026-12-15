using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// The ways back of a run, by one rule for its limits (Limit), the prompts of its agents (SentBackRounds), the counts of
// Insights (Stats.SentBack) and the counters of its connections (RunInfo.Returns, ContinuePreview.Crossed). Two things
// send work back, and each counts once:
// - a round of the run whose cause is a round the run ran itself (Ours), when the block it came from was visited after
//   it, or is the block itself (Back, by FirstVisit);
// - a connection a person put the token on at its beginning when the run continued another (RunWalk.Crossed, with Back
//   as the walk decided it), whichever round took that token, and however many such tokens one round took.
// A connection counts across the runs that continue one another, from the last that began at the start or the last
// reset of its port (Ways). The causes read are those of the facts of the run (Facts.CauseOf), as Insights read them.
public sealed partial class RunEngine
{
    // The event of a run that says a port counts anew: its block, and in its detail the port and the last row of the run
    // then (ResetMark); -1 when it was reset as the run began, before the connections it crossed.
    public const string ResetKind = "returns-reset";

    // Retry: the blocks a limit of that port had stopped, which go on once retried.
    private sealed record ResetMark(string Port, long After, string[]? Retry = null);

    // Counts of the same connection under one id, as when the runs before counted it under ids that a mapping now gives
    // one block, add up.
    internal static LineCount[] Summed(IEnumerable<LineCount> lines) =>
        lines.GroupBy(l => (l.From, l.Port, l.To)).Select(g => new LineCount(g.Key.From, g.Key.Port, g.Key.To, g.Sum(l => l.Count))).Where(l => l.Count > 0).ToArray();

    // The kinds of origin a person acts through: the canvas, alta in a terminal, or a person a caller names. Every other
    // kind is none, the session of an agent, a block, an automation's trigger and a kind not known here included. An
    // automation that runs alta without a session comes as alta: CodeAlta tells a plugin no more of who calls it. The
    // origin of a request is what its caller says it is (Bridge): that boundary is as it was before the counters.
    private static readonly string[] PersonKinds = ["canvas", "alta", "person"];

    // Whether who does something is a person: the one rule for what only a person does when a run is continued (a token
    // past a wait block, the port of a block forced, a counter reset, a gate skipped) and for resetting a counter.
    internal static bool IsPerson(RunOrigin? by) => by?.Kind is { } kind && PersonKinds.Contains(kind);

    // Whether who does something decides at a block: at a wait block a person, and the session of an agent where the
    // block lets one (agentDecides), no other kind; at any other block anyone.
    internal static bool Decides(BlockDefinition block, RunOrigin? by) =>
        block.Type != "wait" || IsPerson(by) || block.AgentDecides == true && by?.Kind == "agent";

    // When a run first visited a block, for what a way back is: the blocks its token passed when it continued another
    // run, in that order, come first, then the rounds it ran by the order of their rows (a retry gives a row a new start
    // time, not a new place); a round it carried is no visit. firstRow: the place of the first round the run ran of the
    // block, null for none.
    internal static (int, long) FirstVisit(string[] walked, string block, long? firstRow) =>
        Array.IndexOf(walked, block) is var at and >= 0 ? (0, at) : firstRow is { } row ? (1, row) : (2, 0);

    // Whether a round that a result of the block from led to at block came back: from was visited after block, or is it.
    // The rounds that follow in the loop, such as the checks after the reworked work, are not ways back.
    internal static bool Back(string block, string from, Func<string, (int, long)> first) => from == block || first(block).CompareTo(first(from)) < 0;

    // Whether what led to a round is a round of this run (own: the run ran that round of that block). A round that a round
    // of the run before led to, as at an entry, is no way back of this run: the token at the end of a connection is not
    // counted. Nor is a crossing: the walk counts it (RunWalk.Crossed), not the round that took its token.
    internal static bool Ours(BlockCause cause, Func<string, int, bool> own) => cause.Crossed != true && own(cause.Block, cause.Round);

    private static long Place(BlockRow row) => row.Id == 0 ? long.MaxValue : row.Id;

    // What the counters of a run begin with: the blocks its token passed when it began (FirstVisit), how often each
    // connection had sent work back in the runs it continues (RunWalk.Returns), the ports reset in it, each with the last
    // row before its reset, and the connections it crossed as it began. Definition and Inferring: what the causes of its
    // rounds are read with (Facts.CauseOf).
    internal sealed record Ways(string[] Walked, LineCount[] Before, IReadOnlyDictionary<(string Block, string Port), long> Reset, CrossedLine[] Crossed,
        WorkflowDefinition? Definition = null, bool Inferring = false)
    {
        public static readonly Ways None = new([], [], new Dictionary<(string, string), long>(), []);

        public static Ways Of(RunRow run, IEnumerable<EventRow> events, LineCount[]? before = null)
        {
            var walk = WalkOf(run);
            var reset = new Dictionary<(string, string), long>();
            foreach (var mark in events.Where(e => e.Kind == ResetKind && e.BlockId != null && e.Detail != null).OrderBy(e => e.Id))
                if (JsonSerializer.Deserialize<ResetMark>(mark.Detail!, WorkflowDefinition.Json) is { } said) reset[(mark.BlockId!, said.Port)] = said.After;
            WorkflowDefinition? definition = null;
            try { definition = RunEngine.Definition(run); }
            catch (JsonException) { }
            return new(walk?.Passed.Select(p => p.Block).ToArray() ?? [], before ?? walk?.Returns ?? [], reset, walk?.Crossed ?? [], definition, walk == null);
        }

        // How often the connection from.port -> to sent work back: in the runs before, unless its port was reset in this
        // run; by the crossings of this run, unless its port was reset after them; and by the rounds of this run since its
        // last reset. rows: the rounds of the run; those without an id yet begin now.
        public int Counted(List<BlockRow> rows, string from, string port, string to)
        {
            long? after = Reset.TryGetValue((from, port), out var mark) ? mark : null;
            var before = after == null ? Before.Where(l => l.From == from && l.Port == port && l.To == to).Sum(l => l.Count) : 0;
            var crossed = (after ?? -1) < 0 ? Crossed.Count(c => c.Back && c.From == from && c.Port == port && c.To == to) : 0;
            if (!Back(to, from, First(rows))) return before + crossed;
            var own = rows.Where(r => r.CarriedFrom == null).ToList();
            bool Own(string block, int round) => own.Any(c => c.BlockId == block && c.Round == round);
            return before + crossed + own.Count(r => r.BlockId == to && !r.NotRun && Place(r) > (after ?? 0)
                && Facts.CauseOf(r, own, Definition, Inferring) is { } led && led.Block == from && led.Port == port && Ours(led, Own));
        }

        public Func<string, (int, long)> First(List<BlockRow> rows) =>
            id => FirstVisit(Walked, id, rows.Where(r => r.BlockId == id && r.CarriedFrom == null).Select(r => (long?)Place(r)).Min());
    }

    private static async Task<Ways> WaysOf(FactoryDb db, RunRow run) =>
        Ways.Of(run, await db.Events.AsNoTracking().Where(e => e.RunId == run.Id && e.Kind == ResetKind).ToListAsync());

    // How often the connection that led to a round of block sent work back, this round included, and its limit; null when
    // the round does not come back by the rule. rows: the rounds of the run so far, without this one.
    private static (int Count, int Limit)? Returning(WorkflowDefinition definition, List<BlockRow> rows, Ways ways, string block, BlockCause cause)
    {
        bool Own(string id, int round) => rows.Any(c => c.BlockId == id && c.Round == round && c.CarriedFrom == null);
        if (!Ours(cause, Own) || !Back(block, cause.Block, ways.First(rows))) return null;
        return (ways.Counted(rows, cause.Block, cause.Port, block) + 1, definition.ReturnLimit(cause.Block, cause.Port, block));
    }

    // Why a block that is to start does not: the limit of its workflow is reached. Null when it may run.
    // Format 2 counts how often the block ran in this run, whatever led to it, but a round it carried. From format 3 the
    // connection that leads to it counts for itself, and only when it sends work back (Returning); a crossing is held to
    // its limit by the preview, which refuses one past it.
    // rows: the rounds of the run so far; those without an id yet begin now.
    private static Message? Limit(string runId, WorkflowDefinition definition, List<BlockRow> rows, Ways ways, string block, BlockCause? cause)
    {
        if (!definition.LimitsReturns)
        {
            var ran = rows.Count(r => r.BlockId == block && r.CarriedFrom == null);
            return definition.RoundLimit > 0 && ran >= definition.RoundLimit
                ? M($"Rundenlimit erreicht: Der Baustein ist in diesem Lauf {ran}-mal gelaufen. Ein neuer Versuch erlaubt eine weitere Runde.",
                    $"Round limit reached: the block ran {ran} times in this run. A retry allows one more round.")
                : null;
        }
        if (cause == null || Returning(definition, rows, ways, block, cause) is not { } counted || counted.Limit <= 0 || counted.Count <= counted.Limit) return null;
        var returns = counted.Count - 1;
        return M($"Limit des Rückwegs erreicht: '{cause.Block}' hat die Arbeit {returns}-mal über '{cause.Port}' an '{block}' zurückgeschickt, gezählt über fortgesetzte Läufe seit dem letzten Beginn von vorn oder dem Zurücksetzen. Ein neuer Versuch erlaubt ein weiteres Mal; `alta factory returns reset {runId} {cause.Block}.{cause.Port}` zählt neu.",
            $"Limit of the way back reached: '{cause.Block}' sent the work back to '{block}' through '{cause.Port}' {(returns == 1 ? "once" : returns + " times")}, counted across continued runs since the last start at the beginning or reset. A retry allows one more; `alta factory returns reset {runId} {cause.Block}.{cause.Port}` counts anew.");
    }

    // The counters of a run (RunInfo.Returns): every connection with a limit that closes a loop of the workflow, which
    // can send work back, and every one that did. Null for a workflow before format 3, which limits rounds instead.
    private static LineCount[]? ReturnsOf(WorkflowDefinition definition, List<BlockRow> rows, Ways ways)
    {
        if (!definition.LimitsReturns) return null;
        var loops = Closing(definition);
        return definition.Connections.Where(c => c.From != WorkflowDefinition.Start && c.To != WorkflowDefinition.End)
            .Select(c => new LineCount(c.From, c.Port, c.To, ways.Counted(rows, c.From, c.Port, c.To), definition.ReturnLimit(c.From, c.Port, c.To)))
            .Where(l => l.Count > 0 || l.Limit > 0 && loops.Contains((l.From, l.Port, l.To))).ToArray();
    }

    // The connections that close a loop of a workflow: walked from its start, depth first in the order of its connections,
    // those that lead back to a block on the way there, or to their own block. They are where work can go back.
    private static HashSet<(string From, string Port, string To)> Closing(WorkflowDefinition definition)
    {
        var closing = new HashSet<(string, string, string)>();
        var done = new HashSet<string>();
        var way = new HashSet<string>();
        void Visit(string block)
        {
            way.Add(block);
            foreach (var c in definition.Connections.Where(c => c.From == block))
                if (way.Contains(c.To)) closing.Add((c.From, c.Port, c.To));
                else if (done.Add(c.To)) Visit(c.To);
            way.Remove(block);
        }
        done.Add(WorkflowDefinition.Start);
        Visit(WorkflowDefinition.Start);
        return closing;
    }

    // How often each connection had sent work back in a run, under the ids of its workflow, across the runs before it
    // (Ways.Counted): every connection that counted, also one its workflow no longer has, so that what was counted stays
    // counted through a version without it. A run that continued another before the counters were kept with the walk
    // (RunWalk.Returns null) counts back through the run it continues, to the one that began at the start, each under the
    // ids its blocks have in the run after it (CarriedMade.Was). rows: the rounds of the run, when they are read already.
    // Known limits of those chains, which are few and not built for: back through them, a block renamed twice is followed
    // by its last name only; a run removed by retention, one of another project or one whose workflow cannot be read ends
    // the chain there, as do a run seen before and more than ChainLinks links; and a run continued before the counters were
    // kept counts only its own ways back until it is continued again, the rule it was started under.
    private const int ChainLinks = 20;

    private static async Task<LineCount[]> CountsOf(FactoryDb db, RunRow run, List<BlockRow>? rows = null, CancellationToken token = default, HashSet<string>? seen = null)
    {
        seen ??= [];
        seen.Add(run.Id);
        rows ??= await db.Blocks.AsNoTracking().Where(b => b.RunId == run.Id).ToListAsync(token);
        var events = await db.Events.AsNoTracking().Where(e => e.RunId == run.Id && e.Kind == ResetKind).ToListAsync(token);
        var walk = WalkOf(run);
        LineCount[]? before = null;
        if (walk is { Returns: null } && run.Continues != null && !seen.Contains(run.Continues) && seen.Count < ChainLinks
            && await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == run.Continues, token) is { } earlier && earlier.Project == run.Project)
        {
            var now = rows.Where(r => r.CarriedFrom != null).Select(r => (Row: r, Was: MadeOf(r)?.Was)).Where(x => x.Was != null).GroupBy(x => x.Was!)
                .ToDictionary(g => g.Key, g => g.First().Row.BlockId);
            string Now(string id) => now.GetValueOrDefault(id, id);
            before = Summed((await CountsOf(db, earlier, null, token, seen)).Select(l => l with { From = Now(l.From), To = Now(l.To) }));
        }
        var ways = Ways.Of(run, events, before);
        var lines = (ways.Definition?.Connections ?? []).Where(c => c.From != WorkflowDefinition.Start && c.To != WorkflowDefinition.End).Select(c => (c.From, c.Port, c.To))
            .Concat(ways.Before.Select(l => (l.From, l.Port, l.To))).Concat(ways.Crossed.Select(c => (c.From, c.Port, c.To))).Distinct();
        return lines.Select(l => new LineCount(l.From, l.Port, l.To, ways.Counted(rows, l.From, l.Port, l.To))).Where(l => l.Count > 0).ToArray();
    }

    // A block of the workflow and one of its ports, as a person names them: <block>.<port>, where the id of a block may
    // have dots of its own (one of a subflow); the longest id that is a block, the rest its port. Null with why not.
    private static (string Block, string Port)? PortOf(WorkflowDefinition definition, string named, out Message? fault)
    {
        fault = null;
        for (var dot = named.LastIndexOf('.'); dot > 0; dot = named.LastIndexOf('.', dot - 1))
        {
            if (definition.Blocks.FirstOrDefault(b => b.Id == named[..dot]) is not { } block) continue;
            var port = named[(dot + 1)..];
            if (!Ports(definition, block).Contains(port))
                fault = M($"'{block.Id}' hat keinen Port '{port}'. Seine Ports: {string.Join(", ", Ports(definition, block))}.",
                    $"'{block.Id}' has no port '{port}'. Its ports: {string.Join(", ", Ports(definition, block))}.");
            else if (!definition.Connects(block.Id, port))
                fault = M($"Der Port '{port}' von '{block.Id}' führt nirgends hin: Er hat keine Verbindung.", $"The port '{port}' of '{block.Id}' leads nowhere: it has no connection.");
            else return (block.Id, port);
            return null;
        }
        fault = M($"Der Workflow hat keinen Baustein '{named}' und keinen, von dem das ein Port wäre.", $"The workflow has no block '{named}', and none of which it would be a port.");
        return null;
    }

    private static string[] Ports(WorkflowDefinition definition, BlockDefinition block) =>
        definition.PortsOf(block).Concat(definition.Connections.Where(c => c.From == block.Id).Select(c => c.Port)).Distinct().ToArray();

    private static readonly Message ResetByPerson = M("Den Zähler eines Rückwegs setzt eine Person zurück, mit `alta factory returns reset` oder `alta factory continue --reset` in einem Terminal; die Session eines Agenten hebt kein Limit auf.",
        "A person resets the counter of a way back, with `alta factory returns reset` or `alta factory continue --reset` in a terminal; the session of an agent lifts no limit.");

    // Counts the ways back of the connections of a port of a run anew from now on, as an event of the run with who did it.
    // The limit is the person's: a session of an agent that lifts its own limit would have none.
    public async Task<ReturnsReset> ResetReturns(string runId, string named, RunOrigin? by)
    {
        if (!IsPerson(by)) throw new FactoryException(ResetByPerson);
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            if (run.ContinuedBy != null || run.Status is not (RunStatus.Running or RunStatus.Blocked))
                throw new FactoryException(M("Zurückgesetzt wird der Zähler eines Laufs, der läuft oder steht; bei einem beendeten beim Fortsetzen (--reset).",
                    "The counter of a run that runs or stands is reset; of one that ended, when continuing it (--reset)."));
            var definition = Definition(run);
            if (!definition.LimitsReturns)
                throw new FactoryException(M("Dieser Workflow zählt Runden (Format 2), keine Rückwege: Es gibt keinen Zähler einer Verbindung.", "This workflow counts rounds (format 2), not ways back: no connection has a counter."));
            var port = PortOf(definition, named.Trim(), out var fault) ?? throw new FactoryException(fault!);
            var rows = await db.Blocks.AsNoTracking().Where(b => b.RunId == runId).ToListAsync();
            var after = rows.Select(b => (long?)b.Id).Max() ?? 0;
            // A block the limit of this port stopped stays stopped: it goes on once retried, which the event says.
            var retry = rows.Where(r => r is { NotRun: true, Status: BlockStatus.Failed } && Facts.Cause(r) is { } led && led.Block == port.Block && led.Port == port.Port)
                .Select(r => r.BlockId).Distinct().Order(StringComparer.Ordinal).ToArray();
            Record(db, runId, ResetKind, port.Block, by: by, detail: JsonSerializer.Serialize(new ResetMark(port.Port, after, retry.Length == 0 ? null : retry), WorkflowDefinition.Json));
            await db.SaveChangesAsync();
            changed?.Invoke(run.Connection, run.Id, run.Project);
            // The answer is of this reset: read under the lock, before another can follow it.
            return new ReturnsReset(port.Block, port.Port, retry, await Get(runId, false));
        }
        finally { gate.Release(); }
    }
}
