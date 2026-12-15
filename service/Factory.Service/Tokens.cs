using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

public sealed partial class RunEngine
{
    // Where the tokens of a run lie, for the canvas to draw them: one at each round the run stands at (Stood), and one
    // on each connection whose token the engine holds there while the block it leads to waits for its other branches.
    // A run that finished, or that another run continues, has none; a round carried from the run before is none. In a
    // cancelled run every token is stopped.
    // causes: what led to each round the run ran, by the id of its row, as the run says it (Describe). engine: the tokens
    // the engine holds (FlowRunner.Tokens); null when its state could not be read, and then no token is said to be held.
    internal static RunToken[] TokensOf(RunRow run, List<BlockRow> rows, IReadOnlyDictionary<long, BlockCause?> causes, EngineToken[]? engine)
    {
        if (run.Status == RunStatus.Finished || run.ContinuedBy != null || rows.Count == 0) return [];
        var stood = Stood(run, rows);
        var definition = Definition(run);
        var cancelled = run.Status == RunStatus.Cancelled;
        BlockCause? CauseOf(BlockRow row) => causes.TryGetValue(row.Id, out var known) ? known : Facts.Cause(row);
        var tokens = stood.Select(row =>
        {
            var cause = CauseOf(row);
            // A token comes by a connection of the workflow; a cause that names none, as one of a run before whose
            // workflow had another, says nothing of where the token came from.
            if (cause != null && !definition.Connections.Any(c => c.From == cause.Block && c.Port == cause.Port && c.To == row.BlockId)) cause = null;
            return new RunToken(row.BlockId, row.Round, cause?.Block, cause?.Port, cancelled ? RunToken.Stopped : StateOf(row));
        }).ToList();
        var own = rows.Where(r => r.CarriedFrom == null).ToList();
        BlockCause? Led(BlockRow row) => CauseOf(row) is { } led && own.Any(o => o.BlockId == led.Block && o.Round == led.Round) ? led : null;
        return [.. tokens, .. Held(engine ?? [], stood, Led, WalkOf(run)?.Took).Select(h => new RunToken(h.To,
            rows.Where(r => r.BlockId == h.To).Select(r => r.Round + 1).DefaultIfEmpty(0).Max(), h.From, h.Port, cancelled ? RunToken.Stopped : RunToken.Held))];
    }

    // Where the tokens of a run that continues another would lie as it begins, as that run would say them (TokensOf): with
    // the rounds it carries, a round at each block the engine is left waiting at, begun as Apply begins it, and what led to
    // each as continuing gives it. Nothing is kept. old: the run before; position: where the walk to the entries, or the
    // start for a run that begins afresh, left the engine; walk: what the new run keeps of the walk, null for one that
    // begins afresh; carried: the rounds it carries, under the ids of the workflow; causes: what led to the round at a
    // block (EntryCauses), null for none.
    private RunToken[] TokensAfter(RunRow old, WorkflowDefinition definition, FlowPosition position, RunWalk? walk, List<BlockRow> carried, Func<string, string?>? causes)
    {
        var run = new RunRow
        {
            Id = "preview", Status = RunStatus.Running, Continues = old.Id, Definition = JsonSerializer.Serialize(definition, WorkflowDefinition.Json),
            Walk = walk == null ? null : JsonSerializer.Serialize(walk, WorkflowDefinition.Json)
        };
        var rows = carried.Select(r => new BlockRow { RunId = run.Id, BlockId = r.BlockId, Round = r.Round, Status = BlockStatus.Done, Port = r.Port, CarriedFrom = r.CarriedFrom ?? old.Id })
            .ToList();
        var walked = walk?.Passed.Select(p => p.Block).ToArray() ?? [];
        foreach (var waiting in position.Waiting.GroupBy(id => id))
            for (var i = 0; i < waiting.Count(); i++) rows.Add(Begin(run.Id, definition, rows, walked, waiting.Key, null));
        foreach (var row in rows.Where(r => r.CarriedFrom == null)) row.Cause = causes?.Invoke(row.BlockId);
        // As they would be saved, in this order.
        for (var i = 0; i < rows.Count; i++) rows[i].Id = i + 1;
        return TokensOf(run, rows, new Dictionary<long, BlockCause?>(), flow.Tokens(position.State));
    }

    private static string StateOf(BlockRow row) => row.Status switch
    {
        BlockStatus.Running => RunToken.Working,
        BlockStatus.Waiting or BlockStatus.Asking => RunToken.Waiting,
        _ => RunToken.Stopped
    };

    // The tokens of the engine that lie on their connection: those no open round of their block took. The engine keeps a
    // token on a connection into a block until the block ends, also while the block works, in the order it laid them, and
    // says nothing of which round of the block took it. A round that a result of this run started (led) took the tokens
    // laid into its block up to the last of that result; a round the run began with, at its start or as the walk of a
    // run that continues another left it, took as many as the walk counted when it began to wait (took), or all when
    // nobody counted. Where it is not known, every token is taken: none is said to lie where the engine may not keep it.
    private static List<EngineToken> Held(EngineToken[] engine, List<BlockRow> stood, Func<BlockRow, BlockCause?> led, IReadOnlyDictionary<string, int>? took)
    {
        var taken = new bool[engine.Length];
        foreach (var round in stood)
        {
            var into = Enumerable.Range(0, engine.Length).Where(i => engine[i].To == round.BlockId).ToList();
            var count = led(round) is { } cause ? into.FindLastIndex(i => engine[i].From == cause.Block && engine[i].Port == cause.Port) + 1
                : took?.GetValueOrDefault(round.BlockId, into.Count) ?? into.Count;
            foreach (var i in count <= 0 ? into : into.Take(count)) taken[i] = true;
        }
        return engine.Where((_, i) => !taken[i]).Distinct().ToList();
    }
}
