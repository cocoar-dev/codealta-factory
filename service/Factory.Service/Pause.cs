using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// A pause of a run: no new round of it begins. What works finishes, and its result moves the run on as always (Completed);
// the rounds that come next are made and held (Apply, BlockStatus.Paused), and begin when the pause is lifted. The run
// keeps its status, running or blocked, and with it its place in the line and its concurrency key. A retry, an answer
// or a decision is still a step a person takes at a round that is there: what it lets work, works, and what comes after
// it is held.
public sealed partial class RunEngine
{
    // What is kept of a pause (RunRow.Pause): who paused the run, when, and why.
    private sealed record PauseMark(RunOrigin? By, string At, string? Note);

    // Whether a round works: its block works, or its agent asks and waits for the answer. A run works while any of its
    // open rounds does, also beside a round of the same block a pause holds.
    internal static bool Works(string status) => status is BlockStatus.Running or BlockStatus.Asking;

    private static bool Working(IEnumerable<BlockRow> rows) => rows.Any(r => Works(r.Status));

    // A round that has not begun: one a pause holds now, or held until its run ended. It has no time and is no attempt
    // of its block; what led to it, such as a way back, still did.
    internal static bool NeverBegan(BlockRow row) => row.NeverBegan || row.Status == BlockStatus.Paused;

    private static PauseMark? MarkOf(RunRow run) => run.Pause == null ? null : JsonSerializer.Deserialize<PauseMark>(run.Pause, WorkflowDefinition.Json);

    // Whether a person paused a run: only a person lets it go on then, by letting it run or by continuing it. The pause of
    // a person stays with a run that a caller who is no person cancelled (Cancel), so that it is not continued past it.
    private static bool PausedByPerson(RunRow run) => run.ContinuedBy == null && IsPerson(MarkOf(run)?.By);

    // Why a block of a run has no round to decide on or to retry when a pause holds its round; null when none does.
    private static Message? HeldByPause(IEnumerable<BlockRow> rows, string block) => rows.Any(r => r.BlockId == block && r.Status == BlockStatus.Paused)
        ? M($"Die Pause des Laufs hält '{block}': Die Runde hat noch nicht begonnen. Erst den Lauf weiterlaufen lassen.",
            $"The pause of the run holds '{block}': its round has not begun. Let the run go on first.")
        : null;

    // The pause of a run as the canvas and alta show it: requested while a block still works or asks, paused once none
    // does. A run that is not paused, or no longer on its way, has none.
    internal static RunPause? PauseOf(RunRow run, List<BlockRow> rows, string[]? invocationWork = null)
    {
        if (run.Pause == null || run.ContinuedBy != null || run.Status is not (RunStatus.Running or RunStatus.Blocked)) return null;
        var mark = MarkOf(run)!;
        var busy = invocationWork ?? rows.Where(r => Works(r.Status)).OrderBy(r => r.Id).Select(r => r.BlockId).Distinct().ToArray();
        return new RunPause(busy.Length > 0 ? RunPause.Requested : RunPause.Paused, mark.By, mark.At, mark.Note, busy);
    }

    // The person hears once that the pause took hold: the last block that worked or asked (worked: one did before the
    // change) has ended, and the run stands. Not when the change also stopped the run: that is told already.
    private static void TookHold(RunRow run, bool worked, List<BlockRow> rows, List<(RunRow Run, string Block, Message Body)> told)
    {
        if (run.Pause != null && worked && !Working(rows)) ToldPaused(run, told);
    }

    private static void ToldPaused(RunRow run, List<(RunRow Run, string Block, Message Body)> told)
    {
        if (told.All(t => t.Block != "")) told.Add((run, "", M("Pausiert: Kein Baustein arbeitet mehr.", "Paused: no block works any more.")));
    }

    // Pauses a run on its way: no new round of it begins. Anyone pauses, as anyone cancels. A run paused already stays
    // as it was paused, unless a person pauses a run the session of an agent paused: the pause is the person's then, and
    // no agent lifts it. note: why, for whoever reads the record of the run later; by: who pauses.
    public async Task<RunInfo> Pause(string runId, string? note = null, RunOrigin? by = null)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            if (run.Status == RunStatus.Queued)
                throw new FactoryException(M("Der Lauf wartet in der Reihe und hat noch nichts getan: Anzuhalten ist nichts. Abbrechen, wenn er nicht starten soll.",
                    "The run waits in line and has done nothing yet: there is nothing to pause. Cancel it if it is not to start."));
            if (run.Status is not (RunStatus.Running or RunStatus.Blocked) || run.ContinuedBy != null)
                throw new FactoryException(M("Der Lauf ist schon beendet.", "The run has ended already."));
            if (run.Pause == null || IsPerson(by) && !IsPerson(MarkOf(run)!.By))
            {
                var said = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
                run.Pause = JsonSerializer.Serialize(new PauseMark(by, DateTime.UtcNow.ToString("O"), said), WorkflowDefinition.Json);
                Record(db, runId, "pause", by: by, detail: said);
                await db.SaveChangesAsync();
                changed?.Invoke(run.Connection, run.Id, run.Project);
            }
        }
        finally { gate.Release(); }
        WakeLockWaiters();
        return await Get(runId, true);
    }

    // Lifts the pause of a run: the rounds it held begin now, as Completed begins the rounds that come next. The session
    // of an agent does not lift the pause of a person (IsPerson): a person pauses to step in, which no agent undoes.
    public async Task<RunInfo> Unpause(string runId, RunOrigin? by = null)
    {
        var started = new List<BlockExecution>();
        var waits = false;
        List<(RunRow, string, Message)> attention;
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            if (run.Pause == null || run.Status is not (RunStatus.Running or RunStatus.Blocked) || run.ContinuedBy != null)
                throw new FactoryException(M("Der Lauf ist nicht pausiert.", "The run is not paused."));
            if (PausedByPerson(run) && !IsPerson(by))
                throw new FactoryException(M($"Eine Person hat den Lauf pausiert: Weiterlaufen lässt ihn eine Person, mit „Weiterlaufen lassen“ im Canvas der Factory oder `alta factory resume {runId}` in einem Terminal. Die Session eines Agenten hebt die Pause einer Person nicht auf.",
                    $"A person paused the run: a person lets it run again, with Let it run in the Factory canvas or `alta factory resume {runId}` in a terminal. The session of an agent does not lift the pause of a person."));
            var definition = Definition(run);
            var rows = await db.Blocks.Where(b => b.RunId == runId).ToListAsync();
            var inside = new List<(RunRow, string, Message)>();
            var now = DateTime.UtcNow;
            // Their time begins now: until then they had not begun.
            foreach (var row in rows.Where(r => r.Status == BlockStatus.Paused).OrderBy(r => r.Id))
            {
                var local = definition;
                if (row.InvocationId != "")
                {
                    if (await ActiveInvocation(db, runId, row.InvocationId) is not { } scope) continue;
                    local = Definition(scope);
                }
                row.Status = Idle(local, row.BlockId);
                row.StartedAt = now;
                started.Add(BlockExecution.Of(row));
                if (row.InvocationId != "" && row.Status == BlockStatus.Waiting)
                    inside.Add((run, "", M("Ein Subflow wartet auf deine Entscheidung.", "A subflow needs your decision.")));
            }
            run.Pause = null;
            Record(db, runId, "resume", by: by);
            // The run keeps its status and its error: a round that begins changes no round that failed.
            waits = Owns(run) && rows.Any(row => row.Status == BlockStatus.Waiting &&
                started.Any(next => next.InvocationId == row.InvocationId && next.BlockId == row.BlockId && next.Round == row.Round));
            await db.SaveChangesAsync();
            changed?.Invoke(run.Connection, run.Id, run.Project);
            attention = Attention(run, definition, started.Where(next => next.IsRoot).ToList(), run.Status);
            attention.AddRange(inside.Distinct());
        }
        finally { gate.Release(); }
        WakeLockWaiters();
        foreach (var next in started) Runner.Start(next);
        // As when a wait block begins to wait after a result: the files a person is asked to decide on are kept.
        if (waits) Background(async () => await Checkpoint(runId, "wait"));
        Tell(attention);
        return await Get(runId, true);
    }
}
