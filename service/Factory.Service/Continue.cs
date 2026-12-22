using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// What a run hands over to the run that continues it: where it stood, as data. Each block of the new run is told what
// it may know of it when its first prompt is built (Modules.Head): the results of the earlier blocks only as far as its
// `reads` lets it read blocks of those names, so that a reviewer who reads only the checks does not learn how the
// reviewer before it judged.
// Changed: the first files that differ from Base in the worktree. Results: the latest result of each block of the run
// that the new run does not carry over. Fresh: the new run began at the start and carries nothing. At: the blocks it
// went on at when a person named them; null where the run stood. Carried: how many results it carries. Crossed: the
// connections the token was put on at their beginning, behind a block a person named with one of its ports.
// Migrated: the new run took the workflow as it is now; else it goes on with the version the run had. Handovers kept
// before there was a choice all migrated.
public sealed record Handover(string Run, string Workflow, string Task, string? Base, int Checkpoint, string CheckpointState, string? CheckpointRef, CheckpointGap[] Gaps,
    int Files, string[] Changed, BlockResult[] Results, OutwardEffect[] Effects, bool Fresh = true, string[]? At = null, int Carried = 0, CrossedLine[]? Crossed = null,
    bool Migrated = true)
{
    public string[]? UnclearEffects { get; init; }
}

// What the block that gave a carried round was when it gave it, kept with the round however often it is carried on:
// its type, its repository, whether it acted outward, whether it changed since, and whether a later round of the block
// did not end as done, so that nothing confirmed the result again. Changed and Unconfirmed, once true, stay so.
// Changed also holds for a block given other values than when it ran (GivenTypes). Was: the id of the block that made it,
// when a person mapped it to a block of another id; kept as the first it had.
public sealed record CarriedMade(string Type, string? Repo, bool Outward, bool Changed, bool Unconfirmed = false, string? Was = null);

public static partial class Git
{
    // The paths git says are changed in a working tree, new files each by itself, without taking a lock or writing the index.
    private static async Task<string[]> Changed(string directory)
    {
        // As git wrote it: the two letters of an entry may begin with a space, which Run would take from the first one.
        var status = await Cli.RunProgramAsync(directory, "git", ["--no-optional-locks", "status", "--porcelain=v1", "-z", "--untracked-files=all"], default);
        if (status.ExitCode != 0) throw new FactoryException(Message.Same("git status: " + status.Stderr.Trim()));
        var entries = Listed(status.Stdout);
        var paths = new List<string>();
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i].Length < 4) continue;
            paths.Add(entries[i][3..]);
            // A rename or a copy names the path it came from next.
            if (entries[i][0] is 'R' or 'C' && i + 1 < entries.Length) paths.Add(entries[++i]);
        }
        return paths.ToArray();
    }

    // What files of a folder hold now, as one value: for the paths git names as changed, so that a change of one of them is noticed.
    // A file past the size limit counts by its size and time, one that is gone or cannot be read by its name.
    internal static string Digest(string directory, IEnumerable<string> paths)
    {
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in paths.Order(StringComparer.Ordinal))
        {
            all.AppendData(Encoding.UTF8.GetBytes(path + "\n"));
            try
            {
                var file = new FileInfo(Path.Combine(directory, path));
                if (!file.Exists) continue;
                if (file.Length > LargeFile) all.AppendData(Encoding.UTF8.GetBytes($"{file.Length} {file.LastWriteTimeUtc.Ticks}\n"));
                else
                {
                    using var stream = file.OpenRead();
                    all.AppendData(SHA256.HashData(stream));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return Convert.ToHexStringLower(all.GetHashAndReset());
    }

    // What lies between the folder of a project and a worktree of it. Nothing is changed in either.
    internal static async Task<ProjectDrift?> Drift(string project, string worktree)
    {
        try
        {
            if (!Directory.Exists(project) || !Directory.Exists(worktree)) return null;
            var projectHead = await Run(project, "rev-parse", "--verify", "HEAD");
            var worktreeHead = await Run(worktree, "rev-parse", "--verify", "HEAD");
            string? common = null;
            try { common = await Run(project, "merge-base", projectHead, worktreeHead); }
            catch (FactoryException) { }
            async Task<string[]> Between(string to) => common == null || common == to ? [] : Listed(await Run(project, "diff", "--name-only", "--no-renames", "-z", common, to));
            var committed = await Between(projectHead);
            var uncommitted = await Changed(project);
            var worked = (await Between(worktreeHead)).Concat(await Changed(worktree)).Distinct().Order(StringComparer.Ordinal).ToArray();
            var overlap = committed.Concat(uncommitted).Intersect(worked).Distinct().Order(StringComparer.Ordinal).ToArray();
            return new ProjectDrift(projectHead, worktreeHead, common, committed, uncommitted, worked, overlap);
        }
        catch (Exception error) when (error is FactoryException or System.ComponentModel.Win32Exception) { return null; }
    }
}

public sealed partial class RunEngine
{
    public const string ContinuedOutcome = "continued";
    private static readonly string[] OutwardTypes = ["github", "merge", "comment", "labels"];
    // Blocks whose work the Factory cannot see into: any of them can act outward, and none is recognised when it does.
    private static bool Unclear(BlockDefinition block) =>
        block.Type is "agent" or "command" or "checks" or "script" || block.DecisionMode == "agent";

    private static bool Outward(BlockDefinition block) =>
        OutwardTypes.Contains(block.Type) || block.Type == "git" && (block.Args ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() == "push";

    private static string? SummaryOf(string? output)
    {
        if (output == null) return null;
        try
        {
            using var json = JsonDocument.Parse(output);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.String
                ? summary.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    // Why a run cannot be continued now; null when it can. A run is continued where nothing of it works: at its wait
    // blocks, stopped at a failed block, finished or cancelled, and only by who owns its worktree.
    // by: the session of an agent does not continue a run past a wait block that takes no decision from one.
    private Message? NotContinued(RunRow run, RunWork work, bool scoped, RunOrigin? by)
    {
        if (run.ContinuedBy != null) return NotOwner(run).Text;
        if (string.IsNullOrEmpty(run.Worktree))
            return M("Dieser Lauf hat keinen eigenen Worktree: Es gibt nichts, das ein neuer Lauf übernehmen könnte. Neu starten statt fortsetzen.",
                "This run has no worktree of its own: there is nothing a new run could take over. Start again instead.");
        if (!Directory.Exists(run.Worktree))
            return M($"Den Worktree {run.Worktree} gibt es nicht mehr.", $"The worktree {run.Worktree} is gone.");
        if (run.Status == RunStatus.Queued) return M("Der Lauf wartet in der Reihe und hat noch nichts getan.", "The run waits in line and has done nothing yet.");
        // Continuing a paused run lets its work go on, as letting it run does: after the pause of a person, a person's.
        if (PausedByPerson(run) && !IsPerson(by) && run.Status == RunStatus.Cancelled)
            return M($"Eine Person hatte den Lauf pausiert, bevor er abgebrochen wurde: Fortsetzen tut eine Person, mit „Fortsetzen…“ im Canvas der Factory oder mit `alta factory continue {run.Id}` in einem Terminal. Die Session eines Agenten hebt die Pause einer Person nicht auf, auch nicht durch Abbrechen und Fortsetzen.",
                $"A person had paused the run before it was cancelled: a person continues it, with Continue… in the Factory canvas or with `alta factory continue {run.Id}` in a terminal. The session of an agent does not lift the pause of a person, also not by cancelling and continuing the run.");
        if (PausedByPerson(run) && !IsPerson(by))
            return M($"Eine Person hat den Lauf pausiert: Weiter geht er durch eine Person, mit „Lauf manipulieren…“ oder „Weiterlaufen lassen“ im Canvas der Factory, oder mit `alta factory continue {run.Id}` oder `alta factory resume {run.Id}` in einem Terminal. Die Session eines Agenten hebt die Pause einer Person nicht auf, auch nicht durch Fortsetzen.",
                $"A person paused the run: a person lets it go on, with Manipulate… or Let it run in the Factory canvas, or with `alta factory continue {run.Id}` or `alta factory resume {run.Id}` in a terminal. The session of an agent does not lift the pause of a person, also not by continuing.");
        if (work.HasUncertainMerge()) return MergeModule.EarlierMerge().Text;
        if ((scoped || run.ScopedStop) && InvocationHandoverFault(run, work) is { } fault) return fault;
        if (!scoped && work.Rows.FirstOrDefault(r => r.Status is BlockStatus.Running or BlockStatus.Asking) is { } busy &&
            run.Status is RunStatus.Running or RunStatus.Blocked)
            return busy.Status == BlockStatus.Asking
                ? M($"'{busy.BlockId}' wartet auf eine Antwort. Erst antworten oder den Lauf abbrechen.", $"'{busy.BlockId}' waits for an answer. Answer it or cancel the run first.")
                : M($"'{busy.BlockId}' arbeitet noch. Fortsetzen geht, wenn kein Baustein arbeitet.", $"'{busy.BlockId}' is still working. A run is continued when none of its blocks works.");
        // Whatever the state of the run: one that stopped at a failed block of another branch still waits for the person here.
        if (work.Rows.FirstOrDefault(r => (r.Status is BlockStatus.Waiting or BlockStatus.Paused ||
                scoped && r.InvocationId != "" && r.Status == BlockStatus.Cancelled && !r.NotRun)
                && (!scoped || work.CurrentDecision(r))
                && work.Block(r) is { Type: "wait" } wait && !Decides(wait, by)) is { } guard)
            return M($"Bei '{work.PublicBlock(guard)}' entscheidet eine Person; die Session eines Agenten setzt den Lauf dort nicht fort. Im Canvas der Factory oder mit `alta factory continue` in einem Terminal.",
                $"A person decides at '{work.PublicBlock(guard)}'; the session of an agent does not continue the run there. In the Factory canvas, or with `alta factory continue` in a terminal.");
        return null;
    }

    // What keeps a workflow from continuing a run in its worktree, though it could start a run of its own: one that works
    // in no worktree runs its commands, checks and agents in the folder of the project (BlockContext.WorkDirectory), not
    // in the worktree that is handed over; and a further repository is given where it lies when a run starts, so one
    // the run did not work in has no folder.
    private static IEnumerable<Message> Unfit(WorkflowDefinition definition, IReadOnlyCollection<string> repos)
    {
        if (definition.Worktree != true)
            yield return M("Dieser Workflow arbeitet in keinem Worktree: Seine Befehle, Checks und Agenten würden im Ordner des Projekts laufen, nicht im Worktree, den der Lauf übergibt. In den Einstellungen des Workflows „Jeder Lauf arbeitet in einem eigenen Git-Worktree“ einschalten (worktree: true), oder einen neuen Lauf starten.",
                "This workflow works in no worktree: its commands, checks and agents would run in the folder of the project, not in the worktree the run hands over. Turn on \"Each run works in a git worktree of its own\" in the settings of the workflow (worktree: true), or start a new run.");
        foreach (var repo in (definition.Repos ?? []).Where(r => !repos.Contains(r.Name)))
            yield return M($"Der Workflow nennt das Repository '{repo.Name}', in dem dieser Lauf nicht gearbeitet hat: Wo ein Repository liegt, wird beim Start eines Laufs angegeben. Einen neuen Lauf starten, oder mit einem Workflow fortsetzen, der dieses Repository nicht braucht.",
                $"The workflow names the repository '{repo.Name}', which this run did not work in: where a repository lies is given when a run starts. Start a new run, or continue with a workflow that does not need it.");
    }

    // carried: the rounds the new run carries over, whose results it is not told of again; none for a fresh one.
    // at: the blocks a person named to go on at; crossed: the connections the token was put on at their beginning.
    // migrated: the new run takes the workflow as it is now, not the version of the run.
    private static Handover HandoverOf(RunRow run, List<BlockRow> rows, int checkpoint, CheckpointRepo[] repos, string state, OutwardEffect[] done, List<BlockRow>? carried,
        string[]? at, CrossedLine[]? crossed, bool migrated, string[]? unclear = null)
    {
        var own = repos.FirstOrDefault(r => r.Name == "");
        var results = Latest(rows.Where(r => r.InvocationId == "").ToList()).Where(r => r.Output != null && carried?.Contains(r) != true)
            .OrderBy(r => r.EndedAt ?? r.StartedAt).ThenBy(r => r.Id).Select(r => new BlockResult(r.BlockId, r.Round, r.Port, r.Output!)).ToArray();
        return new Handover(run.Id, run.Workflow, run.Task, run.TargetCommit ?? own?.Head, checkpoint, state, Git.CheckpointRef(run.Id, checkpoint),
            repos.SelectMany(r => r.Gaps.Select(g => r.Name == "" ? g : g with { Path = r.Name + ": " + g.Path })).ToArray(), own?.Files ?? 0, own?.Changed ?? [], results, done,
            carried == null, at, carried?.Count ?? 0, crossed is { Length: > 0 } ? crossed : null, migrated) { UnclearEffects = unclear };
    }

    internal static CarriedMade? MadeOf(BlockRow row) => row.MadeBy == null ? null : JsonSerializer.Deserialize<CarriedMade>(row.MadeBy, WorkflowDefinition.Json);

    // The blocks the values of the run reach as their environment: the inputs (INPUT_<NAME>) of a command, the checks of
    // a Quality gates block, git and gh; a script reads them besides. The task reaches none of their environments.
    private static readonly string[] GivenTypes = ["command", "checks", "script", "git", "github"];

    // What made a round of a run, as it is to be kept when the round is carried on. rows: the rounds of its run, as the
    // run that continues takes them; definition: the workflow of its run; was: the id the round has there, when the run
    // that continues takes it under another; now: the workflow it is carried into, whose block may differ from the one
    // that made it, compared as Changes compares a block of one id (the id left out); given: the new run starts with
    // other values of the inputs than its run had.
    private static CarriedMade? MadeOf(BlockRow row, List<BlockRow> rows, WorkflowDefinition definition, WorkflowDefinition? now = null, bool given = false, string? was = null)
    {
        var id = was ?? row.BlockId;
        var made = MadeOf(row) ?? (definition.Blocks.FirstOrDefault(b => b.Id == id) is { } block ? new CarriedMade(block.Type, block.Repo, Outward(block), false) : null);
        return made == null ? null : made with
        {
            Changed = made.Changed || now != null && WorkflowDefinition.Changed(definition, id, now, row.BlockId).Length > 0 || given && GivenTypes.Contains(made.Type),
            Unconfirmed = made.Unconfirmed || rows.Any(r => r.BlockId == row.BlockId && r.Round > row.Round && r.Status != BlockStatus.Done),
            Was = made.Was ?? (id != row.BlockId ? id : null)
        };
    }

    // The rounds of the run before as the run that continues takes them, when a person mapped blocks whose id changed to
    // the blocks they are now (old id -> id): a round of an old id stands under the new one, and so does a cause that
    // names one. The rounds of the run before stay as they are: what that run did, it did under its own ids.
    private sealed class Mapped
    {
        private readonly Dictionary<long, string> was;

        public Mapped(Dictionary<string, string> ids, List<BlockRow> rows)
        {
            Ids = ids;
            was = rows.ToDictionary(r => r.Id, r => r.BlockId);
            Rows = ids.Count == 0 ? rows : rows.Select(Copy).ToList();
        }

        public Dictionary<string, string> Ids { get; }
        public List<BlockRow> Rows { get; }

        // The id a round had in the run before, and the id a block of the workflow had there.
        public string Was(BlockRow row) => was.GetValueOrDefault(row.Id, row.BlockId);
        public string Was(string block) => Ids.FirstOrDefault(i => i.Value == block).Key ?? block;

        public string? Cause(string? cause) => Facts.Cause(new BlockRow { Cause = cause }) is { } led && Ids.TryGetValue(led.Block, out var now)
            ? JsonSerializer.Serialize(led with { Block = now }, WorkflowDefinition.Json) : cause;

        private BlockRow Copy(BlockRow row) => !Ids.ContainsKey(row.BlockId) && Cause(row.Cause) == row.Cause ? row : new BlockRow
        {
            Id = row.Id, RunId = row.RunId, BlockId = Ids.GetValueOrDefault(row.BlockId, row.BlockId), Round = row.Round, Status = row.Status, Port = row.Port, Output = row.Output,
            Reason = row.Reason, StartedAt = row.StartedAt, EndedAt = row.EndedAt, Session = row.Session, Question = row.Question, QuestionUrl = row.QuestionUrl, Dialog = row.Dialog,
            Brief = row.Brief, Cause = Cause(row.Cause), Usage = row.Usage, NotRun = row.NotRun, NeverBegan = row.NeverBegan, CarriedFrom = row.CarriedFrom, MadeBy = row.MadeBy
        };
    }

    // A mapping as the service uses it, old id -> id: each pair once.
    private static Dictionary<string, string> Pairs(IEnumerable<BlockMap> map) =>
        map.Where(m => m.From.Length > 0 && m.To.Length > 0).GroupBy(m => m.From).ToDictionary(g => g.Key, g => g.First().To);

    // Why blocks cannot be mapped as asked, each in the words of a person. stood: where the run stood; old: its workflow.
    private static IEnumerable<Message> Unmapped(Dictionary<string, string> map, List<BlockRow> rows, string[] stood, WorkflowDefinition old, WorkflowDefinition definition)
    {
        foreach (var (was, now) in map)
        {
            if (definition.Blocks.Any(b => b.Id == was))
                yield return M($"Der Workflow hat den Baustein '{was}' noch: Sein Ergebnis bleibt unter dieser Kennung, zuzuordnen ist nichts.",
                    $"The workflow still has the block '{was}': its result stays under that id, and there is nothing to map.");
            else if (!rows.Any(r => r.BlockId == was && r.Status == BlockStatus.Done) && !stood.Contains(was))
                yield return M($"Der Lauf hat kein Ergebnis von '{was}' und stand nicht dort: Zuzuordnen ist nichts.",
                    $"The run has no result of '{was}' and did not stand there: there is nothing to map.");
            else if (old.Blocks.FirstOrDefault(b => b.Id == was)?.Type == "end")
                yield return M($"'{was}' war ein End-Baustein: Sein Ergebnis wird nicht übernommen, der neue Lauf erreicht seine Enden selbst.",
                    $"'{was}' was an end block: its result is not carried, as the new run reaches its ends itself.");
            if (definition.Blocks.FirstOrDefault(b => b.Id == now) is not { } block)
                yield return M($"Der Workflow hat keinen Baustein '{now}', dem '{was}' zugeordnet werden könnte.", $"The workflow has no block '{now}' to map '{was}' to.");
            else if (block.Type == "end")
                yield return M($"'{now}' ist ein End-Baustein: Er übernimmt kein Ergebnis, der neue Lauf erreicht seine Enden selbst.",
                    $"'{now}' is an end block: it takes no result, as the new run reaches its ends itself.");
            else if (rows.Any(r => r.BlockId == now))
                yield return M($"'{now}' hat im Lauf zuvor eigene Runden: Ein Baustein übernimmt keine zweite Geschichte. '{was}' einem Baustein ohne Runden zuordnen.",
                    $"'{now}' has rounds of its own in the run before: a block takes no second history. Map '{was}' to a block without rounds.");
        }
        foreach (var onto in map.GroupBy(m => m.Value).Where(g => g.Count() > 1))
            yield return M($"{string.Join(" und ", onto.Select(m => $"'{m.Key}'"))} sind beide '{onto.Key}' zugeordnet: Ein Baustein übernimmt höchstens eines.",
                $"{string.Join(" and ", onto.Select(m => $"'{m.Key}'"))} are both mapped to '{onto.Key}': a block takes one at most.");
    }

    private static bool Same(IReadOnlyDictionary<string, string> one, IReadOnlyDictionary<string, string> other) =>
        one.Count == other.Count && one.All(value => other.TryGetValue(value.Key, out var same) && same == value.Value);

    // What led to a round, kept only when it names a round the new run carries, as it was: a cause of a round that is
    // not there would lead nowhere, or to a round the new run makes later.
    private static string? CauseIn(string? cause, List<BlockRow> carried) =>
        Facts.Cause(new BlockRow { Cause = cause }) is { } led && carried.Any(r => r.BlockId == led.Block && r.Round == led.Round && r.Port == led.Port) ? cause : null;

    // The rounds a run that continues another carries: the latest done round of each block of that run the workflow has,
    // but of an end block, which ends only a branch of the run that reaches it.
    // mapping: the rows are those of the mapping, under the ids the workflow has.
    private static List<BlockRow> CarriedOf(Mapped mapping, WorkflowDefinition old, WorkflowDefinition definition) =>
        Latest(mapping.Rows).Where(r => definition.Blocks.Any(b => b.Id == r.BlockId) && MadeOf(r, mapping.Rows, old, was: mapping.Was(r))?.Type != "end").ToList();

    // The latest done round of each block of a run, in the order the blocks first ran.
    private static List<BlockRow> Latest(List<BlockRow> rows) => rows.Where(r => r.Status == BlockStatus.Done).GroupBy(r => r.BlockId)
        .OrderBy(g => rows.Where(r => r.BlockId == g.Key).Min(r => r.Id)).Select(g => g.MaxBy(r => r.Round)!).ToList();

    // Where a run stood: the rounds that did not end as done, as one that works, waits, failed, reached a round limit, was
    // held by a pause or was cancelled while it worked, in the order they began; each is a token the engine holds (Apply keeps one open round
    // for each), and a block may hold two, as one that branches of different lengths lead to without a join. A run that
    // finished stood nowhere. This is where continuing goes on and where the tokens of a run are (TokensOf).
    private static List<BlockRow> Stood(RunRow run, List<BlockRow> rows) => run.Status == RunStatus.Finished ? [] : OpenRounds(rows).ToList();

    private static IEnumerable<BlockRow> OpenRounds(List<BlockRow> rows) => rows.Where(r => r.Status != BlockStatus.Done).OrderBy(r => r.Id);

    // The round a run stands at in a block, which continuing goes on with: its open round, whatever rounds of the block
    // ended since. Asked of the rows alone, also once the run itself has ended as continued. A block with two open rounds
    // is not continued at (Twice); one with one open round beside a newer one that ended is, as long as the walk brings it
    // one token, which depends on the order the walk passes the branches into it.
    private static BlockRow? OpenRound(List<BlockRow> rows, string block) => OpenRounds(rows).FirstOrDefault(r => r.BlockId == block);

    private static string[] StoodAt(RunRow run, List<BlockRow> rows) => Stood(run, rows).Select(r => r.BlockId).Distinct().ToArray();

    // The blocks that read a block: by its name in their reads, or by a placeholder of a field of its output.
    private static string[] ReadBy(WorkflowDefinition definition, string block) => definition.Blocks.Where(b =>
            (b.Reads ?? []).Any(read => block == read || block.StartsWith(read + ".", StringComparison.Ordinal))
            || new[] { b.Args, b.Body, b.PullRequest, b.Head }.SelectMany(Placeholders.Names).Any(name => name.StartsWith(block + ".", StringComparison.Ordinal)))
        .Select(b => b.Id).ToArray();

    // The blocks a run can still come to from where its tokens stand, along any connection.
    private static HashSet<string> Reachable(WorkflowDefinition definition, IEnumerable<string> from)
    {
        var reached = from.ToHashSet();
        var open = new Queue<string>(reached);
        while (open.TryDequeue(out var at))
            foreach (var next in definition.Connections.Where(c => c.From == at).Select(c => c.To))
                if (reached.Add(next)) open.Enqueue(next);
        return reached;
    }

    // What a block of the run that continues is told of the run before it. reads: the blocks whose results the block
    // reads; null for all. Results of other blocks are left out, whatever they say.
    internal static string Said(Handover handover, string[]? reads, bool german)
    {
        var text = new StringBuilder();
        // Where it went on: before the blocks named, and behind those named with a port.
        var at = string.Join(german ? " und " : " and ", new[] { (handover.At ?? []).Length == 0 ? null : (german ? "bei " : "at ") + string.Join(", ", handover.At!.Select(block => $"'{block}'")) }
            .Concat((handover.Crossed ?? []).Select(c => (c.From, c.Port)).Distinct().Select(exit => german ? $"hinter '{exit.From}' über „{exit.Port}“" : $"behind '{exit.From}' by '{exit.Port}'"))
            .Where(part => part != null));
        var named = at.Length > 0;
        var with = handover.Migrated
            ? german ? "mit dem Workflow, wie er jetzt ist" : "with the workflow as it is now"
            : german ? "mit demselben Workflow" : "with the same workflow";
        if (handover.Fresh)
            text.Append(german
                ? $"Dieser Lauf setzt den Lauf {handover.Run} ({handover.Workflow}) fort: im selben Worktree, {with}. Was jener Lauf hinterlassen hat, ist Geschichte, keine Freigabe: Geprüft und entschieden wird in diesem Lauf neu.\n"
                : $"This run continues the run {handover.Run} ({handover.Workflow}): in the same worktree, {with}. What that run left is history, not an approval: this run checks and decides anew.\n");
        else
        {
            var carried = handover.Carried == 0
                ? german ? "Von den Ergebnissen seiner Bausteine ist keines übernommen." : "None of the results of its blocks is carried over."
                : german ? "Die Ergebnisse seiner Bausteine sind übernommen und stehen bei den Ergebnissen dieses Laufs, je als übernommen benannt; sie gelten für die Dateien, wie sie damals waren."
                    : "The results of its blocks are carried over and stand with the results of this run, each named so; they hold for the files as they were then.";
            text.Append(german
                ? $"Dieser Lauf setzt den Lauf {handover.Run} ({handover.Workflow}) {(!named ? "dort fort, wo er stand" : at + " fort")}: im selben Worktree, {with}. {carried}\n"
                : $"This run continues the run {handover.Run} ({handover.Workflow}) {(!named ? "where it stood" : at)}: in the same worktree, {with}. {carried}\n");
        }
        text.Append(german ? "- Aufgabe jenes Laufs: " : "- The task of that run: ").Append(handover.Task.Trim().ReplaceLineEndings(" ")).Append('\n');
        text.Append(german
            ? $"- Stand der Dateien: {handover.Files} gegenüber {handover.Base ?? "dem Anfang"} geändert oder neu, uncommittet im Worktree"
            : $"- The files: {handover.Files} changed or new against {handover.Base ?? "the beginning"}, not committed, in the worktree");
        if (handover.Changed.Length > 0)
            text.Append(": ").Append(string.Join(", ", handover.Changed.Take(40))).Append(handover.Files > 40 ? (german ? " und weitere" : " and more") : "");
        text.Append(".\n");
        text.Append(german
            ? $"- Gesichert als Checkpoint {handover.Checkpoint} ({handover.CheckpointState}) unter {handover.CheckpointRef}; `git diff {handover.CheckpointRef}` zeigt, was sich seither geändert hat."
            : $"- Kept as checkpoint {handover.Checkpoint} ({handover.CheckpointState}) under {handover.CheckpointRef}; `git diff {handover.CheckpointRef}` shows what changed since.");
        if (handover.Gaps.Length > 0)
            text.Append(german ? " Nicht darin: " : " Not in it: ").Append(string.Join(", ", handover.Gaps.Select(g => $"{g.Path} ({g.Kind})")));
        text.Append('\n');
        if (handover.Effects.Length > 0)
            text.Append(german ? "- Nach außen ging bereits, und ist nicht noch einmal zu tun: " : "- What went outward already, and is not to be done again: ")
                .Append(string.Join("; ", handover.Effects.Select(e => $"{e.Block} ({e.Type}){(e.Summary == null ? "" : ": " + e.Summary)}"))).Append('\n');
        if (handover.UnclearEffects is { Length: > 0 } unclear)
            text.Append(german ? "- Mögliche weitere Außenwirkungen vor Wiederholung prüfen: " : "- Check for other possible outward effects before repeating: ")
                .Append(string.Join(", ", unclear)).Append(".\n");

        var read = handover.Results.Where(r => reads == null || reads.Any(name => r.Block == name || r.Block.StartsWith(name + ".", StringComparison.Ordinal))).ToList();
        if (read.Count == 0) return text.ToString();
        text.Append(handover.Fresh
            ? german ? "Frühere Ergebnisse aus jenem Lauf (je das letzte; für den damaligen Stand, nicht für den jetzigen):\n"
                : "Earlier results of that run (the latest of each; for the files as they were then, not as they are now):\n"
            : german ? "Ergebnisse jenes Laufs, die dieser Lauf nicht übernimmt (je das letzte; für den damaligen Stand):\n"
                : "Results of that run this run does not carry over (the latest of each; for the files as they were then):\n");
        var room = AgentModule.ResultsRoom;
        var lines = new List<string>();
        foreach (var result in Enumerable.Reverse(read))
        {
            var line = $"- {result.Block} ({(german ? "Runde" : "round")} {result.Round + 1}{(result.Port == null ? "" : ", " + result.Port)}): {AgentModule.Shortened(result.Output)}";
            if (line.Length > room && lines.Count > 0) break;
            lines.Insert(0, line);
            room -= line.Length;
        }
        foreach (var line in lines) text.Append(line).Append('\n');
        return text.ToString();
    }

    // Where the token of a run that continues another stands once it was walked from the start of the workflow to its
    // entries. Passed: the blocks the walk passed, in order, each with the port it took. Beside: the blocks that keep a
    // token besides the entries, as the walk could not pass them. Unreached: the entries no token came to; Twice: the
    // blocks that hold more than one token.
    // Took: for each block that holds a token at the end, how many tokens of the engine lay on the connections into it
    // when it began to wait (RunWalk.Took). Lines: the connections it put the token on at their beginning, behind a
    // block named with a port, in order.
    internal sealed record Walk(FlowPosition Position, PassedBlock[] Passed, string[] Beside, string[] Unreached, string[] Twice, Dictionary<string, int> Took,
        (string From, string Port, string To)[] Lines)
    {
        // What the run that begins with the walk keeps of it: its entries, the blocks passed and beside, the entries whose
        // open round was sent back (sentBack), the tokens taken by each block that holds one at the end, the connections
        // crossed with their counts, the gates passed without a fitting result that a person agreed to (skippedGates),
        // and how often each connection had sent work back before (before), empty for none: null is a walk kept before
        // the counters were.
        public RunWalk Kept(string[] entries, string[]? sentBack, CrossedLine[] crossed, string[] skippedGates, LineCount[] before) =>
            new(entries, Passed, Beside, sentBack, Took.Where(t => Position.Waiting.Contains(t.Key)).ToDictionary(), crossed.Length == 0 ? null : crossed,
                skippedGates.Length == 0 ? null : skippedGates, before);
    }

    // A block named with one of its ports: the token goes on behind it, on every connection of that port.
    internal sealed record Exit(string Block, string Port);

    // What led to the round a run that continues another begins at a block with, by the block: what led to the open round
    // of that block in the run before, as its facts have it (the cause it recorded, or for a run kept before rounds said so
    // the one they infer), under the ids of the workflow, and only when it names a round the new run carries; null where
    // the run before did not stand at the block. rows, facts: the rounds of the run before and its facts, of these rows.
    // At a block behind a connection the token was put on (lines), that crossing led to it: a cause of this run
    // (BlockCause.Crossed), with the round of the block it came from that the run carries when its result took that port.
    // Of the rounds a block begins with, the one at index takes the crossing of that index into the block, as the engine
    // laid their tokens in the order of the connections crossed; a round beyond them came by another way, as a carried
    // result leads there, and has the cause its open round had where the run stood.
    private static Func<string, int, BlockCause?> EntryCauses(List<BlockRow> rows, RunFact facts, Mapped mapping, List<BlockRow> carried, (string From, string Port, string To)[] lines)
    {
        var own = rows.Where(r => r.CarriedFrom == null).OrderBy(r => r.Id).ToList();
        string? CauseOf(BlockRow row) => own.IndexOf(row) is var at and >= 0 && facts.Blocks[at] is { CauseBlock: { } by, CausePort: { } port, CauseRound: { } round }
            ? JsonSerializer.Serialize(new BlockCause(by, port, round), WorkflowDefinition.Json) : row.Cause;
        // An open round a crossing led to keeps it: the token went on behind that block, whichever run it was. Known limit,
        // not built for: of an open round that took several crossings, or that a crossing led to at a join another branch
        // completed, only what led to the round is kept, and a crossing told there is told as placed when this run began.
        return (block, index) => lines.Where(l => l.To == block).ElementAtOrDefault(index) is { From: not null } line
                ? Crossing(line.From, line.Port, carried)
            : OpenRound(rows, mapping.Was(block)) is not { } open ? null
            : Facts.Cause(open) is { Crossed: true } crossing ? Crossing(mapping.Ids.GetValueOrDefault(crossing.Block, crossing.Block), crossing.Port, carried)
            : Facts.Cause(new BlockRow { Cause = CauseIn(mapping.Cause(CauseOf(open)), carried) });
    }

    private static BlockCause Crossing(string from, string port, List<BlockRow> carried) =>
        new(from, port, carried.FirstOrDefault(r => r.BlockId == from && r.Port == port)?.Round ?? -1, true);

    // The token is walked forward on the real graph, and no block works on the way: Elsa takes what is forward from the
    // start of a flowchart, so that a join (join: all) of one started at the entries waits for the wrong branches in a
    // later round. The walk follows what happened: a block that carries a result is passed with its port, and only a
    // block without one goes the way to an entry not reached yet, through no block passed already; a block for which
    // there is neither keeps its token. When an entry stays unreached so, the walk is taken again, and a block that
    // carries a result goes a way too where one leads to an entry. No block is passed twice.
    // A block named with a port (exits) is left by that port, whatever its result took and also without one, and the
    // walk stops at the blocks its connections lead to, every one: the engine lays a token on each connection of a port.
    // carried: the port of the carried result of each block that has one.
    internal static async Task<Walk> WalkTo(FlowRunner flow, string runId, WorkflowDefinition definition, IReadOnlyCollection<string> entries,
        IReadOnlyDictionary<string, string?> carried, IReadOnlyCollection<Exit>? exits = null)
    {
        exits ??= [];
        var walk = await WalkOnce(flow, runId, definition, entries, exits, carried, rerouting: false);
        return walk.Unreached.Length == 0 ? walk : await WalkOnce(flow, runId, definition, entries, exits, carried, rerouting: true);
    }

    private static async Task<Walk> WalkOnce(FlowRunner flow, string runId, WorkflowDefinition definition, IReadOnlyCollection<string> entries, IReadOnlyCollection<Exit> exits,
        IReadOnlyDictionary<string, string?> carried, bool rerouting)
    {
        var position = await flow.Start(runId, definition);
        // How many tokens lay into each block as it began to wait: the round it goes on with took those; a block the
        // walk passes takes its tokens, and counts anew should it wait again.
        var took = new Dictionary<string, int>();
        void Waits()
        {
            var lying = flow.Tokens(position.State);
            foreach (var waiting in position.Waiting.Distinct().Where(b => !took.ContainsKey(b)))
                if (lying != null) took[waiting] = lying.Count(t => t.To == waiting);
        }
        Waits();
        var passed = new List<PassedBlock>();
        var kept = new HashSet<string>();
        // Where the walk stops: the entries, and the blocks behind a block it left by the port named.
        var stops = entries.ToHashSet();
        var lines = new List<(string From, string Port, string To)>();
        var order = definition.Blocks.Select((block, index) => (block.Id, index)).ToDictionary(b => b.Id, b => b.index);
        while (!position.Finished && position.Incident == null
            && position.Waiting.Where(b => !stops.Contains(b) && !kept.Contains(b)).OrderBy(b => order[b]).FirstOrDefault() is { } block)
        {
            var had = carried.GetValueOrDefault(block);
            var own = had != null && definition.Connects(block, had) ? had : null;
            var first = passed.All(p => p.Block != block);
            var exit = first ? exits.FirstOrDefault(x => x.Block == block) : null;
            string? port = null;
            if (exit != null) port = exit.Port;
            else if (first)
                port = own != null && !rerouting ? own
                    : WayTo(definition, block, own, entries.Where(e => !position.Waiting.Contains(e)).Concat(exits.Select(x => x.Block).Where(x => passed.All(p => p.Block != x))).ToHashSet(),
                        passed.Select(p => p.Block).Append(block).Concat(entries).Concat(kept).ToHashSet()) ?? own;
            if (port == null)
            {
                kept.Add(block);
                continue;
            }
            position = await flow.Resume(runId, definition, position.State, block, port);
            passed.Add(new PassedBlock(block, port, had != null && had != port));
            took.Remove(block);
            if (exit != null)
                foreach (var to in definition.Connections.Where(c => c.From == block && c.Port == port).Select(c => c.To))
                {
                    stops.Add(to);
                    lines.Add((block, port, to));
                }
            Waits();
        }
        // What the walk leaves is counted as tokens: an entry is reached by one token, and a block may hold no more than one.
        var tokens = position.Waiting.GroupBy(b => b).ToDictionary(g => g.Key, g => g.Count());
        return new Walk(position, passed.ToArray(), tokens.Keys.Where(b => !stops.Contains(b)).ToArray(),
            entries.Where(e => !tokens.ContainsKey(e)).Concat(exits.Select(x => x.Block).Where(x => passed.All(p => p.Block != x))).Distinct().ToArray(),
            tokens.Where(t => t.Value > 1).Select(t => t.Key).ToArray(), took, lines.ToArray());
    }

    // The port of a block from which entries not reached yet are reached: the most of them, then the nearest, a way that
    // is no error path before one that is, and the port of the carried result before another.
    // open: the entries not reached yet; closed: the blocks a way to them may not go through.
    private static string? WayTo(WorkflowDefinition definition, string block, string? carried, HashSet<string> open, HashSet<string> closed)
    {
        (int Reached, int Steps) Way(string port)
        {
            var seen = new HashSet<string>();
            var reached = new HashSet<string>();
            var nearest = 0;
            var next = definition.Connections.Where(c => c.From == block && c.Port == port).Select(c => c.To).ToList();
            for (var steps = 1; next.Count > 0; steps++)
            {
                foreach (var entry in next.Where(open.Contains))
                    if (reached.Add(entry) && nearest == 0) nearest = steps;
                next = next.Where(b => b != WorkflowDefinition.End && !open.Contains(b) && !closed.Contains(b) && seen.Add(b))
                    .SelectMany(b => definition.Connections.Where(c => c.From == b).Select(c => c.To)).ToList();
            }
            return (reached.Count, nearest);
        }
        return definition.Connections.Where(c => c.From == block).Select(c => c.Port).Distinct().Select((port, index) => (Port: port, Way: Way(port), Index: index))
            .Where(p => p.Way.Reached > 0)
            .OrderByDescending(p => p.Way.Reached).ThenBy(p => p.Way.Steps).ThenBy(p => p.Port == WorkflowDefinition.ErrorPort).ThenBy(p => p.Port != carried).ThenBy(p => p.Index)
            .Select(p => p.Port).FirstOrDefault();
    }

    public async Task<string> ProjectDirectory(string runId)
    {
        await using var db = store.Open();
        return (await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId) ?? throw NoRun(runId)).ProjectDirectory;
    }

    // What continuing the run would do, and whether it can: nothing is changed anywhere. It goes on with the version of
    // the workflow the run has, unless it migrates to the workflow as it is now (migrate), which may be another workflow.
    // now: the workflow as it is now; null with the faults that keep it from loading, which keep the preview from
    // continuing only when it migrates.
    // from: the blocks to go on at instead of where the run stood, alone or as <block>.<port>; fresh: begin at the start
    // and carry nothing; map: blocks of the run before whose id changed, each given to the block it is now; reset: ports
    // as <block>.<port> whose connections count anew in the new run.
    public async Task<ContinuePreview> ContinuePreview(string runId, string workflow, string workflowFolder, WorkflowDefinition? now, Message[] faults,
        Dictionary<string, string>? inputs = null, RunOrigin? by = null, string[]? from = null, bool fresh = false, BlockMap[]? map = null, string[]? reset = null,
        bool migrate = false, CancellationToken token = default)
    {
        await using var db = store.Open();
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, token) ?? throw NoRun(runId);
        return (await Preview(db, run, workflow, workflowFolder, now, faults, inputs, by, from, fresh, map, reset, migrate, "preview", token)).Preview;
    }

    private static Message Twice(string block) =>
        M($"'{block}' hätte mehr als einen Token, wie ein Baustein, zu dem zwei Zweige ohne Zusammenführung führen; welcher wo weitergeht, wählt das Fortsetzen nicht. Von vorn beginnen, oder fortsetzen, wenn der Lauf diese Stelle hinter sich hat.",
            $"'{block}' would hold more than one token, as a block two branches lead to without a join does; continuing does not choose which goes on where. Begin at the start, or continue once the run has passed that point.");

    private static readonly Message NoSuchBlock = M("Der Workflow hat keinen Baustein dieser Kennung.", "The workflow has no block of this id.");
    private static readonly Message StoodGone = M("Der Lauf stand bei diesem Baustein, und der Workflow hat keinen Baustein dieser Kennung.",
        "The run stood at this block, and the workflow has no block of this id.");
    private static readonly Message EndNotCarried = M("Ein End-Baustein beendet nur den Zweig, der ihn erreicht: Der neue Lauf erreicht seine Enden selbst.",
        "An end block ends only the branch that reaches it: the new run reaches its ends itself.");

    // walkId: the id of the run the token is walked for: the flow state of the walk is that of a run of this id.
    // map: blocks of the run before whose id changed, each given to the block it is now. Counted: how often each connection
    // had sent work back in the runs the new one continues, which its counters begin with (RunWalk.Returns).
    // now, faults: the workflow as it is now, or what keeps it from loading; the new run starts with it only when it
    // migrates, and else with the version of the run, which neither binds.
    private async Task<(ContinuePreview Preview, Walk? Walk, LineCount[] Counted)> Preview(FactoryDb db, RunRow run, string workflow, string workflowFolder, WorkflowDefinition? now,
        Message[] faults, Dictionary<string, string>? inputs, RunOrigin? by, string[]? from, bool fresh, BlockMap[]? map, string[]? reset, bool migrate, string walkId, CancellationToken token)
    {
        if (!migrate && workflow != run.Workflow)
            throw new FactoryException(M($"Ohne Migrieren geht ein Lauf mit seiner eigenen Version von '{run.Workflow}' weiter. Um mit '{workflow}' fortzusetzen, auf ihn migrieren (--migrate).",
                $"Without migrating, a run goes on with its own version of '{run.Workflow}'. To continue with '{workflow}', migrate to it (--migrate)."));
        var old = Definition(run);
        // The workflow the new run starts with: the version of the run, or with migrate the workflow as it is now.
        var definition = migrate ? now : old;
        // Whether the request asked to begin afresh, which the confirmation binds as asked (below).
        var askedFresh = fresh;
        var scoped = HasInvocationGraph(old);
        var work = await ReadRunWork(db, run, old, token);
        var rows = work.Rows.Where(row => row.InvocationId == "").ToList();
        var refused = NotContinued(run, work, scoped, by);
        var scopedEffects = scoped || definition != null && HasInvocationGraph(definition);
        if (scopedEffects)
        {
            if (from is { Length: > 0 } || map is { Length: > 0 } || reset is { Length: > 0 })
                refused ??= M("Läufe mit echten Subflows werden nur von vorn fortgesetzt: keine Tokens, Ergebnisse oder Zähler übernehmen.",
                    "Runs with scoped subflows can only continue from the start, without carrying tokens, results or return counters.");
            fresh = true;
        }
        var problems = migrate ? faults.ToList() : [];
        var repoNames = await db.RunRepos.AsNoTracking().Where(r => r.RunId == run.Id).Select(r => r.Name).ToListAsync(token);
        if (definition != null && !string.IsNullOrEmpty(run.Worktree)) problems.AddRange(Unfit(definition, repoNames));
        // Why migrating would not do now, said beside a preview that does not migrate, where it is no fault of its own.
        var migrateFaults = migrate ? [] : faults.Concat(now == null || string.IsNullOrEmpty(run.Worktree) ? [] : Unfit(now, repoNames)).ToArray();
        if (scoped && PreparingWorktree(run, await db.RunRepos.AsNoTracking().Where(r => r.RunId == run.Id).ToListAsync(token)))
            refused ??= M("Ein Worktree wird noch vorbereitet.", "A worktree is still being prepared.");
        if (definition != null && (migrate ? WorkflowFormatsPolicy.StartFault(definition) : WorkflowFormatsPolicy.StoredStartFault(definition)) is { } startFault)
            problems.Add(startFault);

        var repos = new List<CheckpointRepo>();
        var state = CheckpointState.Failed;
        if (Owns(run) && Directory.Exists(run.Worktree))
        {
            try
            {
                foreach (var (name, directory) in await Worktrees(db, run)) repos.Add(await Git.Checkpoint(directory, name, null, "", token));
                state = StateOf(repos);
            }
            catch (Exception error) when (error is FactoryException or IOException or UnauthorizedAccessException)
            {
                repos.Clear();
                refused ??= M($"Der Stand der Dateien lässt sich nicht sichern: {TextOf(error).De}", $"The files cannot be kept as a checkpoint: {TextOf(error).En}");
            }
        }

        var before = InputsOf(run);
        var given = new Dictionary<string, string>(before);
        foreach (var (name, value) in inputs ?? []) given[name] = value;
        var known = (definition?.Inputs ?? []).Select(i => i.Name).ToHashSet();
        var dropped = definition == null ? [] : given.Keys.Where(name => !known.Contains(name)).Order(StringComparer.Ordinal).ToArray();
        // The values the new run would start with, each with where it comes from.
        ContinueInput[] effective = [];
        if (definition != null)
        {
            try
            {
                var values = definition.InputsOf(given.Where(i => known.Contains(i.Key)).ToDictionary());
                bool Has(IReadOnlyDictionary<string, string>? from, string name) => from?.GetValueOrDefault(name)?.Trim() is { Length: > 0 };
                effective = (definition.Inputs ?? []).Select(i => new ContinueInput(i.Name, values[i.Name], Has(inputs, i.Name) ? "given" : Has(before, i.Name) ? "run" : "default")).ToArray();
            }
            catch (Exception error) when (error is FactoryException or WorkflowException) { problems.Add(TextOf(error)); }
        }

        // Where the new run goes on, and what it brings: at the blocks the run stood at, unless it begins afresh, as one
        // that had finished does. Changes: how the workflow as it is now differs from the version of the run, whether it
        // migrates or not, so that migrating can be offered.
        var changes = now == null ? null : WorkflowDefinition.Changes(old, now);
        var otherValues = !Same(before, effective.ToDictionary(i => i.Name, i => i.Value));
        var named = (from ?? []).Select(f => f.Trim()).Where(f => f.Length > 0).Distinct().ToArray();
        var resets = (reset ?? []).Select(f => f.Trim()).Where(f => f.Length > 0).Distinct().ToArray();
        // The faults found from here on are about where the new run goes on, which the canvas says in that row too; one about
        // an entry, exit or reset of the request also at its place on the graph (at), by its name as asked.
        var placed = problems.Count;
        var at = new List<EntryFault>();
        void FaultAt(Message fault, params string[] names)
        {
            problems.Add(fault);
            at.AddRange(names.Distinct().Select(name => new EntryFault(name, fault)));
        }
        if (fresh && named.Length > 0)
            problems.Add(M("Entweder von vorn, ohne etwas zu übernehmen, oder an den genannten Bausteinen: beides zusammen geht nicht.",
                "Either from the start, carrying nothing, or at the blocks named: not both."));
        // A name is a block when the workflow has a block of that id; else the longest id of a block in it, and the rest
        // its port, behind which the token goes on. A name that is both is said, never guessed.
        var blocksNamed = new List<string>();
        var exits = new List<Exit>();
        var misnamed = problems.Count;
        foreach (var name in named)
        {
            Message? fault = null;
            var port = definition == null ? null : PortOf(definition, name, out fault);
            var block = definition?.Blocks.Any(b => b.Id == name) != false;
            if (block && port != null)
                FaultAt(M($"'{name}' ist ein Baustein und auch der Port '{port.Value.Port}' von '{port.Value.Block}'. Einen der beiden umbenennen, um ihn zu nennen.",
                    $"'{name}' is a block, and also the port '{port.Value.Port}' of '{port.Value.Block}'. Rename one of them to name it."), name);
            else if (block || port == null && !name.Contains('.')) blocksNamed.Add(name);
            else if (port == null) FaultAt(fault!, name);
            else exits.Add(new Exit(port.Value.Block, port.Value.Port));
        }
        string Named(Exit exit) => exit.Block + "." + exit.Port;
        foreach (var both in exits.Select(x => x.Block).Distinct().Where(blocksNamed.Contains))
            FaultAt(M($"'{both}' ist als Einstieg und als Ausgang genannt: Der Token steht entweder vor dem Baustein oder hinter ihm.",
                $"'{both}' is named as an entry and as an exit: the token stands either before the block or behind it."), [both, .. exits.Where(x => x.Block == both).Select(Named)]);
        foreach (var twice in exits.GroupBy(x => x.Block).Where(g => g.Count() > 1))
            FaultAt(M($"'{twice.Key}' ist mit mehreren Ports genannt ({string.Join(", ", twice.Select(x => x.Port))}): Ein Baustein wird über einen Port verlassen.",
                $"'{twice.Key}' is named with more than one port ({string.Join(", ", twice.Select(x => x.Port))}): a block is left by one port."), twice.Select(Named).ToArray());
        var wellNamed = problems.Count == misnamed;
        // A port whose connections count anew, as a person decides; never for the session of an agent, nor from the start,
        // where every connection counts from nothing.
        var anew = new List<Exit>();
        foreach (var name in resets)
        {
            if (definition == null) break;
            if (PortOf(definition, name, out var fault) is { } port) anew.Add(new Exit(port.Block, port.Port));
            else FaultAt(fault!, name);
        }
        if (resets.Length > 0 && definition is { LimitsReturns: false })
            problems.Add(M("Dieser Workflow zählt Runden (Format 2), keine Rückwege: Es gibt keinen Zähler zurückzusetzen.", "This workflow counts rounds (format 2), not ways back: there is no counter to reset."));
        if (resets.Length > 0 && !IsPerson(by)) refused ??= ResetByPerson;
        // Blocks whose id changed, mapped by the person to the blocks they are now: all of them, or none when one of them
        // cannot be. What was asked is bound as it was asked, so that the confirmation of a refused mapping continues nothing.
        var stood = StoodAt(run, rows);
        var asked = (map ?? []).Select(m => new BlockMap((m.From ?? "").Trim(), (m.To ?? "").Trim())).ToArray();
        var askedFaults = problems.Count;
        foreach (var half in asked.Where(m => m.From.Length == 0 || m.To.Length == 0))
            problems.Add(M($"Eine Zuordnung nennt auf beiden Seiten einen Baustein, alt=neu, nicht '{half.From}={half.To}'.",
                $"A mapping names a block on both sides, old=new, not '{half.From}={half.To}'."));
        foreach (var twice in asked.Where(m => m.From.Length > 0 && m.To.Length > 0).GroupBy(m => m.From).Where(g => g.Select(m => m.To).Distinct().Count() > 1))
            problems.Add(M($"'{twice.Key}' ist mehreren Bausteinen zugeordnet ({string.Join(", ", twice.Select(m => $"'{m.To}'").Distinct())}): Ein Ergebnis geht an einen.",
                $"'{twice.Key}' is mapped to more than one block ({string.Join(", ", twice.Select(m => $"'{m.To}'").Distinct())}): a result goes to one."));
        var pairs = Pairs(asked);
        var begins = fresh || named.Length == 0 && stood.Length == 0;
        if (asked.Length > 0 && begins)
            problems.Add(M("Von vorn wird nichts übernommen: Es gibt nichts zuzuordnen.", "From the start nothing is carried: there is nothing to map."));
        if (problems.Count == askedFaults && pairs.Count > 0 && definition != null) problems.AddRange(Unmapped(pairs, rows, stood, old, definition));
        var mapFaults = problems.Skip(askedFaults).ToArray();
        var mapping = new Mapped(problems.Count > askedFaults || begins || definition == null ? [] : pairs, rows);
        var entries = fresh ? [] : named.Length > 0 ? blocksNamed.ToArray() : StoodAt(run, mapping.Rows);
        if (fresh) exits.Clear();
        fresh = entries.Length == 0 && exits.Count == 0;
        if (fresh && resets.Length > 0)
            problems.Add(M("Von vorn zählt jede Verbindung ab null: Es gibt nichts zurückzusetzen.", "From the start every connection counts from nothing: there is nothing to reset."));
        // A block that holds several tokens, as one two branches lead to without a join: which of them goes on where is
        // not chosen for the person.
        if (!fresh && named.Length == 0)
            foreach (var block in mapping.Rows.Where(r => r.Status != BlockStatus.Done).GroupBy(r => r.BlockId).Where(g => g.Count() > 1).Select(g => g.Key))
                problems.Add(Twice(block));
        var carried = definition == null || fresh ? [] : CarriedOf(mapping, old, definition);
        Walk? walk = null;
        if (definition != null && !fresh)
        {
            foreach (var block in entries.Where(e => definition.Blocks.All(b => b.Id != e)))
                if (named.Length > 0) FaultAt(M($"Der Workflow hat keinen Baustein '{block}'.", $"The workflow has no block '{block}'."), block);
                else problems.Add(old.Blocks.FirstOrDefault(b => b.Id == mapping.Was(block))?.Type == "end"
                    ? M($"Der Lauf stand beim End-Baustein '{block}', den der Workflow nicht mehr hat. Einen anderen Baustein zum Fortsetzen nennen, oder von vorn beginnen, ohne etwas zu übernehmen.",
                        $"The run stood at the end block '{block}', which the workflow no longer has. Name another block to go on at, or begin at the start and carry nothing.")
                    : M($"Der Lauf stand bei '{block}', den der Workflow nicht mehr hat. Ihn dem Baustein zuordnen, der er jetzt ist (--map {block}=<Baustein>), einen anderen Baustein zum Fortsetzen nennen, oder von vorn beginnen, ohne etwas zu übernehmen.",
                        $"The run stood at '{block}', which the workflow no longer has. Map it to the block it is now (--map {block}=<block>), name another block to go on at, or begin at the start and carry nothing."));
            if (entries.All(e => definition.Blocks.Any(b => b.Id == e)) && wellNamed)
            {
                try
                {
                    walk = await WalkTo(flow, walkId, definition, entries, carried.ToDictionary(r => r.BlockId, r => r.Port), exits);
                    // The places of the request a fault is about: a block the walk does not reach is the entry named so, or the
                    // exit of that block; a block that would hold more than one token, every place whose token comes there,
                    // the entry and the exits whose connections lead to it.
                    string[] Asked(string block) => named.Length == 0 ? [] : blocksNamed.Contains(block) ? [block] : exits.Where(x => x.Block == block).Select(Named).ToArray();
                    string[] Arriving(string block) => named.Length == 0 ? [] : [.. blocksNamed.Where(b => b == block),
                        .. exits.Where(x => walk.Lines.Any(l => l.From == x.Block && l.Port == x.Port && l.To == block)).Select(Named)];
                    foreach (var block in walk.Unreached)
                        FaultAt(M($"Der Weg vom Start fand nicht zu '{block}': Er nimmt je Baustein einen Weg, passiert keinen Baustein zweimal und geht durch keinen anderen Einstieg; einen anderen sucht er nicht. An einem Baustein davor fortsetzen, die Einstiege einzeln nennen, oder von vorn beginnen.",
                            $"The walk from the start found no way to '{block}': it takes one way at each block, passes no block twice and goes through no other entry, and tries no other. Go on at a block before it, name the entries one at a time, or begin at the start."), Asked(block));
                    foreach (var block in walk.Twice) FaultAt(Twice(block), Arriving(block));
                    if (walk.Position.Incident is { } incident) problems.Add(Message.Same(incident));
                    // Passing a wait block decides there: the session of an agent does not, unless the block lets it.
                    if (walk.Passed.Select(p => definition.Block(p.Block)).FirstOrDefault(b => !Decides(b, by)) is { } person)
                        refused ??= M($"Der Weg zum Einstieg führt an '{person.Id}' vorbei, wo eine Person entscheidet; die Session eines Agenten setzt den Lauf dort nicht fort. Im Canvas der Factory oder mit `alta factory continue` in einem Terminal.",
                            $"The way to the entries passes '{person.Id}', where a person decides; the session of an agent does not continue the run past it. In the Factory canvas, or with `alta factory continue` in a terminal.");
                }
                catch (InvalidOperationException error) { problems.Add(TextOf(error)); }
            }
        }
        // How often each connection had sent work back in the runs the new one continues, and the ports a person counts
        // anew now: what the counters of the new run begin with. A connection crossed counts with the crossing, by the
        // rule of the limits; one whose limit is reached is not crossed again, but gone on at its end, or counted anew.
        // Each connection crossed counts once, whatever round of the new run takes its token: the connections of a port a
        // person reset now count from nothing, before the crossing (ResetMark.After -1).
        var counted = definition == null || fresh ? []
            : Summed((await CountsOf(db, run, rows, token)).Select(l => l with { From = mapping.Ids.GetValueOrDefault(l.From, l.From), To = mapping.Ids.GetValueOrDefault(l.To, l.To) }));
        var ways = new Ways(walk?.Passed.Select(p => p.Block).ToArray() ?? [], counted, anew.Distinct().ToDictionary(x => (x.Block, x.Port), _ => -1L), []);
        var crossed = walk == null ? [] : walk.Lines.Select(line =>
        {
            var back = Back(line.To, line.From, ways.First([]));
            int? Counted() => back && definition!.LimitsReturns ? ways.Counted([], line.From, line.Port, line.To) + 1 : null;
            return new CrossedLine(line.From, line.Port, line.To, back, Counted(), Counted() == null ? null : definition!.ReturnLimit(line.From, line.Port, line.To));
        }).ToArray();
        foreach (var line in crossed.Where(c => c.Limit > 0 && c.Count > c.Limit))
            FaultAt(M($"Die Verbindung '{line.From}' „{line.Port}“ → '{line.To}' hat die Arbeit schon {line.Count - 1}-mal zurückgeschickt, über fortgesetzte Läufe hinweg; ihr Limit ist {line.Limit}. Ihren Zähler zurücksetzen (am Zähler der Verbindung im Canvas, oder --reset {line.From}.{line.Port}), oder am Ende der Verbindung fortsetzen, vor '{line.To}' (--from {line.To}), was nicht zählt.",
                $"The connection '{line.From}' '{line.Port}' → '{line.To}' sent the work back {(line.Count - 1 == 1 ? "once" : line.Count - 1 + " times")} already, across continued runs; its limit is {line.Limit}. Reset its counter (at the counter of the connection in the canvas, or --reset {line.From}.{line.Port}), or go on at the end of the connection, before '{line.To}' (--from {line.To}), which does not count."),
                line.From + "." + line.Port);
        // The counters the new run begins with, with the ports reset and the connections crossed, as its RunInfo.Returns
        // will say them; from the start, every connection counts from nothing.
        var returns = definition is not { LimitsReturns: true } ? null : ReturnsOf(definition, [], fresh ? Ways.None : ways with { Crossed = crossed });
        // The Quality gates the token passes without a result of their own that took the port it takes: a merge would not
        // see that they did not pass. A person agrees to that by a word of their own; the session of an agent does not.
        var skippedGates = walk == null ? [] : walk.Passed.Where(p => definition!.Block(p.Block).Type == "checks" && carried.FirstOrDefault(r => r.BlockId == p.Block)?.Port != p.Port)
            .Select(p => p.Block).ToArray();
        // Leaving a block by another port than its result took makes the block's decision for it, and that is a person's,
        // however it is asked: by naming the block with that port, or by an entry the walk reaches that way (a pass that is
        // rerouted). So is leaving a block named with a port that has no result of its own. A block the walk passes that
        // has no result at all, as one new in the workflow, decides nothing; a gate among them is skipped (below). A result a
        // later round of its block did not confirm is no decision to follow either: the run stood at that block.
        bool Unconfirmed(string block) => carried.FirstOrDefault(r => r.BlockId == block) is { } row && MadeOf(row, mapping.Rows, old, was: mapping.Was(row))?.Unconfirmed == true;
        if (!IsPerson(by) && walk?.Passed.FirstOrDefault(p => p.Rerouted || Unconfirmed(p.Block) || exits.Any(x => x.Block == p.Block) && carried.All(r => r.BlockId != p.Block)) is { } decided)
            refused ??= carried.FirstOrDefault(r => r.BlockId == decided.Block)?.Port is not { } took
                ? M($"Der Weg verlässt '{decided.Block}' über „{decided.Port}“, ohne dass es ein Ergebnis hat: Das ist eine Entscheidung für den Baustein, und die trifft eine Person, im Canvas der Factory oder mit `alta factory continue`. Die Session eines Agenten setzt den Lauf nur auf Wegen fort, die die Ergebnisse nahmen.",
                    $"The way leaves '{decided.Block}' by '{decided.Port}' without a result of it: that is a decision for the block, which a person makes, in the Factory canvas or with `alta factory continue`. The session of an agent continues a run only on the ways the results took.")
                : decided.Rerouted
                ? M($"Der Weg verlässt '{decided.Block}' über „{decided.Port}“, sein Ergebnis nahm aber „{took}“: Das ist eine Entscheidung für den Baustein, und die trifft eine Person, im Canvas der Factory oder mit `alta factory continue`. Die Session eines Agenten setzt den Lauf nur auf Wegen fort, die die Ergebnisse nahmen.",
                    $"The way leaves '{decided.Block}' by '{decided.Port}', while its result took '{took}': that is a decision for the block, which a person makes, in the Factory canvas or with `alta factory continue`. The session of an agent continues a run only on the ways the results took.")
                : M($"Der Weg geht an '{decided.Block}' über „{took}“ vorbei, das Ergebnis einer Runde, die eine spätere nicht bestätigt hat: Der Lauf stand dort. Das entscheidet eine Person, im Canvas der Factory oder mit `alta factory continue`.",
                    $"The way passes '{decided.Block}' by '{took}', the result of a round a later round did not confirm: the run stood there. A person decides that, in the Factory canvas or with `alta factory continue`.");
        if (skippedGates.Length > 0 && !IsPerson(by))
            refused ??= M($"Der Token überspringt das Gate {string.Join(", ", skippedGates.Select(g => $"'{g}'"))}: Es hat kein eigenes Ergebnis, das den Port nahm, über den der Token es verlässt. Das bestätigt eine Person, nicht die Session eines Agenten. Im Canvas der Factory oder mit `alta factory continue --allow-skipped-gates` in einem Terminal.",
                $"The token skips the gate {string.Join(", ", skippedGates.Select(g => $"'{g}'"))}: it has no result of its own that took the port the token leaves it by. A person agrees to that, not the session of an agent. In the Factory canvas, or with `alta factory continue --allow-skipped-gates` in a terminal.");
        // Going on at a block whose open round its limit stopped lets it go round once more, as a retry does: a person's.
        if (!IsPerson(by) && definition != null && entries.FirstOrDefault(e => OpenRound(mapping.Rows, e) is { NotRun: true }) is { } stopped)
            refused ??= ContinueByPerson(stopped, definition);
        var entryFaults = problems.Skip(placed).ToArray();
        CarriedMade? Made(BlockRow row) => MadeOf(row, mapping.Rows, old, definition, otherValues, mapping.Was(row));
        var shownCarried = carried.Select(r => (Row: r, Made: Made(r)))
            .Select(c => new CarriedResult(c.Row.BlockId, c.Row.Round, c.Row.Port, c.Made?.Changed == true, c.Row.CarriedFrom ?? run.Id, c.Made?.Unconfirmed == true, c.Made?.Was, c.Made?.Type)).ToArray();
        var skipped = walk == null ? [] : walk.Passed.Where(p => carried.All(r => r.BlockId != p.Block)).Select(p => new SkippedBlock(p.Block, ReadBy(definition!, p.Block))).ToArray();
        // What is left, and for a block whose id the workflow no longer has, the blocks that could take it: those of the
        // workflow with no round in the run before, which nothing is mapped to yet.
        var targets = definition == null ? [] : definition.Blocks.Where(b => b.Type != "end" && rows.All(r => r.BlockId != b.Id) && !mapping.Ids.ContainsValue(b.Id))
            .Select(b => b.Id).ToArray();
        // An end block is not carried, whatever its id; of the others, a block whose id is gone may be mapped. Each says
        // whether the run stood at it, with the round it stood at.
        var stoodNow = StoodAt(run, mapping.Rows);
        int? Open(string block) => stoodNow.Contains(block) ? OpenRound(mapping.Rows, block)?.Round : null;
        var left = definition == null || fresh ? [] : Latest(mapping.Rows).Where(r => !carried.Contains(r))
            .Select(r => MadeOf(r, mapping.Rows, old, was: mapping.Was(r))?.Type == "end" ? new LeftResult(r.BlockId, r.Round, EndNotCarried, null, Open(r.BlockId))
                : new LeftResult(r.BlockId, r.Round, NoSuchBlock, targets, Open(r.BlockId)))
            .Concat(stoodNow.Where(b => definition.Blocks.All(d => d.Id != b) && !Latest(mapping.Rows).Any(r => r.BlockId == b))
                .Select(b => old.Blocks.FirstOrDefault(d => d.Id == mapping.Was(b))?.Type == "end" ? new LeftResult(b, Open(b)!.Value, EndNotCarried, null, Open(b))
                    : new LeftResult(b, Open(b)!.Value, StoodGone, targets, Open(b)))).ToArray();
        // The mapping as it was taken, each with what it could be given to instead, so that a person may choose another.
        var mapped = definition == null || fresh ? [] : mapping.Ids.Select(m => new MappedResult(m.Key, m.Value,
            Latest(rows).FirstOrDefault(r => r.BlockId == m.Key)?.Round ?? Open(m.Value) ?? 0, Open(m.Value), [m.Value, .. targets])).ToArray();

        // What a round did is what its block was when it ran, also for one carried from a run before.
        var done = rows.Where(r => r.Status == BlockStatus.Done)
            .Select(r => (Row: r, Made: MadeOf(r, rows, old)))
            .Where(x => x.Made is { Outward: true } && (x.Made.Type != "merge" || x.Row.Port == "merged")).OrderBy(x => x.Row.Id)
            .Select(x => new OutwardEffect(x.Row.BlockId, x.Made!.Type, SummaryOf(x.Row.Output))).ToArray();
        // A block the tokens can no longer come to does nothing more, outward or not.
        var reach = walk == null ? null : Reachable(definition!, walk.Position.Waiting);
        var ahead = (definition?.Blocks ?? []).Where(b => reach?.Contains(b.Id) != false).ToArray();
        var possible = ahead.Where(Outward).Select(b => new OutwardEffect(b.Id, b.Type)).ToArray();
        var unclear = ahead.Where(Unclear).Select(b => b.Id).ToArray();
        // Every one that began, also one that failed or was stopped on its way: what it did until then, nobody knows.
        var unclearRan = rows.Where(r => !r.NotRun && !NeverBegan(r)).OrderBy(r => r.Id).Select(r => r.BlockId).Distinct()
            .Where(id => rows.Where(r => r.BlockId == id).Any(r => MadeOf(r, rows, old)?.Type is "agent" or "command" or "checks" or "script"
                || r.CarriedFrom == null && work.Block(r)?.DecisionMode == "agent")).ToArray();
        if (scopedEffects)
        {
            done = done.Concat(work.Rows.Where(r => r.InvocationId != "" && r.Status == BlockStatus.Done)
                .Select(r => (Row: r, Block: work.Block(r)))
                .Where(x => x.Block != null && Outward(x.Block) && (x.Block.Type != "merge" || x.Row.Port == "merged"))
                .OrderBy(x => x.Row.Id).Select(x => new OutwardEffect(work.PublicBlock(x.Row), x.Block!.Type)))
                .Concat(work.Calls.OrderBy(c => c.Key).Select(work.JournaledEffect).OfType<OutwardEffect>()).Distinct().ToArray();
            var targetsAtAllLevels = definition == null ? [] : PossibleBlocks(definition).ToArray();
            possible = targetsAtAllLevels.Where(x => Outward(x.Block)).Select(x => new OutwardEffect(x.PublicBlock, x.Block.Type)).Distinct().ToArray();
            unclear = targetsAtAllLevels.Where(x => Unclear(x.Block) || x.Block.Type == "git" && !Outward(x.Block))
                .Select(x => x.PublicBlock).Distinct().ToArray();
            unclearRan = unclearRan.Concat(work.Rows.Where(r => r.InvocationId != "" && !r.NotRun && !NeverBegan(r) && work.Block(r) is { } block && Unclear(block))
                    .OrderBy(r => r.Id).Select(work.PublicBlock))
                .Concat(work.Calls.Where(c => c.Name != "block.inputs").OrderBy(c => c.Key).Select(work.PublicCall)).Distinct().ToArray();
        }
        var drift = Owns(run) ? await Git.Drift(run.ProjectDirectory, run.Worktree!) : null;
        var number = ((await db.Checkpoints.AsNoTracking().Where(c => c.RunId == run.Id).MaxAsync(c => (int?)c.Number, token)) ?? 0) + 1;
        var handover = HandoverOf(run, mapping.Rows, number, repos.ToArray(), state, done, fresh ? null : carried, blocksNamed.Count > 0 && !fresh ? entries : null, crossed, migrate,
            scopedEffects ? unclearRan : null);
        // Where the new run would stand as it begins: where the walk left the engine, or at the start for one that begins afresh.
        var position = walk?.Position ?? (definition != null && fresh ? await flow.Start(walkId, definition) : null);
        var tokens = position == null ? [] : TokensAfter(run, definition!, position, walk?.Kept(entries, null, crossed, skippedGates, counted), carried,
            walk == null ? null : EntryCauses(rows, Facts.Of(run, rows, []), mapping, carried, walk.Lines), ways);
        // Each token of the preview with the place of the request it belongs to, for the canvas to draw it there: the exit
        // whose crossing led to it, else the entry it stands at (one named, or where the run stood); none for one held on
        // its connection for another branch, or put beside the way.
        string? PlaceOf(RunToken token) =>
            token.From != null && exits.Any(x => x.Block == token.From && x.Port == token.Port) && walk!.Lines.Any(l => l.From == token.From && l.Port == token.Port && l.To == token.At)
                ? token.From + "." + token.Port
            : token.State != RunToken.Held && entries.Contains(token.At) ? token.At : null;
        tokens = tokens.Select(token => token with { Place = walk == null ? null : PlaceOf(token) }).ToArray();

        // Everything a person saw and agreed to: when one of them is another at the moment of continuing, the preview is of
        // the past. That is the workflow and the values it starts with (the version of the run, unless it migrates), the files that are kept, where the run stands (its
        // state and every round of its blocks), what lies between the project and the worktree, with the content of what
        // the project has not committed, what acts outward, where the new run goes on with what it carries (each by its
        // content and what made it), and the number of the checkpoint the handover names. With them the request as it was
        // asked and what keeps the preview from continuing: one with a fault or a refusal stands for no other request, and
        // its own is refused, so that its confirmation continues nothing.
        var seen = JsonSerializer.Serialize(new
        {
            request = new { from = named, fresh = askedFresh, map = asked, inputs, reset = resets, migrate }, faults = problems, refused,
            run = run.Id, workflow, definition = definition == null ? null : JsonSerializer.Serialize(definition, WorkflowDefinition.Json),
            inputs = effective, kept = Kept(repos), drift, done, possible, unclear, unclearRan, dropped, state,
            fresh, entries, beside = walk?.Beside, passed = walk?.Passed, skipped, left, number, map = asked, crossed, skippedGates, counted,
            carried = carried.Select(r => new { r.BlockId, r.Round, r.Port, r.CarriedFrom, output = r.Output == null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(r.Output))),
                made = Made(r) }),
            stands = new { run.Status, run.Outcome, run.Pause, run.Cancellation, run.StopReviewedAt,
                blocks = work.Rows.OrderBy(r => r.Id).Select(r => new { r.InvocationId, r.BlockId, r.Round, r.WorkGeneration, r.CallAttempt, r.Status, r.Port, r.EndedAt, r.Output, r.NeverBegan }),
                scopes = work.Attempts.OrderBy(i => i.Id).Select(i => new { i.Id, i.Status, i.StopState, i.EndedAt, i.LockHeld, i.Deadline }),
                journal = work.Calls.OrderBy(c => c.Key).Select(c => new { c.Key, c.Argument, c.Result, c.EndedAt }) },
            project = drift == null ? null : Git.Digest(run.ProjectDirectory, drift.Uncommitted)
        }, WorkflowDefinition.Json);
        return (new ContinuePreview(run.Id, workflow, workflowFolder, problems.ToArray(), refused, run.Worktree, run.WorktreeBranch, handover.Base, state, repos.ToArray(), drift,
            done, possible, unclear, unclearRan, effective, dropped, changes,
            scopedEffects ? (done.Length > 0 || unclearRan.Length > 0) && (possible.Length > 0 || unclear.Length > 0) : done.Length > 0 && possible.Length > 0,
            fresh, entries, walk?.Beside ?? [], walk?.Passed ?? [],
            shownCarried, skipped, left, definition?.Blocks.Select(b => new ContinueBlock(b.Id, b.Label, b.Type)).ToArray() ?? [], entryFaults, asked, mapFaults, mapped,
            Said(handover, null, run.Language == "de"),
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seen))), definition == null ? null : Shown(definition), tokens, crossed, skippedGates, returns,
            at.ToArray(), migrate, migrateFaults, ScopedFresh: scopedEffects), walk, counted);
    }

    // What a checkpoint holds, as far as two of them compare: the files, the commit they stand on, and what is left out.
    private static string Kept(IEnumerable<CheckpointRepo> repos) =>
        JsonSerializer.Serialize(repos.Select(r => new { r.Name, r.Tree, r.Head, r.Gaps }), WorkflowDefinition.Json);

    private static FactoryException Stale() =>
        new(M("Seit der Vorschau hat sich etwas geändert: die Dateien im Worktree, der Workflow oder seine Eingaben, das Projekt oder der Lauf. Die Vorschau erneut ansehen und bestätigen.",
            "Something changed since the preview: the files in the worktree, the workflow or its inputs, the project or the run. Look at the preview again and confirm it."));

    private static async Task CheckContinueSlot(FactoryDb db, RunRow old, bool onItsWay)
    {
        if (ProjectSettings.Read(old.ProjectDirectory).OneRunAtATime
            && (await OccupiesProject(db, old.Project).AnyAsync(r => r.Id != old.Id) ||
                !onItsWay && await db.Runs.AnyAsync(r => r.Project == old.Project && r.Id != old.Id && r.Status == RunStatus.Queued)))
            throw new FactoryException(M("In diesem Projekt läuft ein Lauf nach dem anderen, und ein anderer ist unterwegs. Fortsetzen, wenn er beendet ist.",
                "This project runs one run at a time, and another one is on its way. Continue when it has ended."));
    }

    public Task<RunInfo> Continue(ContinueRunRequest request, WorkflowDefinition? current, string workflowFolder, string connection) =>
        Continue(request, current, workflowFolder, connection, null);

    // Continues a run in its worktree as a new run: with the version of the workflow the run has, or with the workflow as
    // it is now when the request migrates (current, which it needs then and no other time). Nothing changes in git but the
    // references of the checkpoint; who owns the worktree changes in one transaction of the database, together with the
    // end of the run, the beginning of the new one and the results it carries. Whatever ends the service before that
    // transaction leaves the run as it stood, and a checkpoint more; whatever ends it after leaves the new run, which goes
    // on as any run does. The new run stands where the walk of the preview brought its token, unless it begins afresh.
    // at: called after each step, with its name; a test ends the service there.
    internal async Task<RunInfo> Continue(ContinueRunRequest request, WorkflowDefinition? current, string workflowFolder, string connection, Action<string>? at)
    {
        await PrepareRecovery();
        var id = Guid.NewGuid().ToString("N")[..12];
        List<BlockExecution> started;
        List<(RunRow, string, Message)> attention;
        RunRow ended;
        RunRow? finished;
        var endsNow = false;
        bool scoped;
        var gate = gates.GetOrAdd(request.RunId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var old = await db.Runs.FindAsync(request.RunId) ?? throw NoRun(request.RunId);
            scoped = HasInvocationGraph(Definition(old));
            var (preview, walk, counted) = await Preview(db, old, request.Workflow, workflowFolder, request.Migrate ? current : null, [], request.Inputs, request.Origin, request.From, request.Fresh,
                request.Map, request.Reset, request.Migrate, id, default);
            var definition = request.Migrate ? current ?? throw new ArgumentNullException(nameof(current), "Migrating needs the workflow as it is now.") : Definition(old);
            if ((request.Migrate ? WorkflowFormatsPolicy.StartFault(definition) : WorkflowFormatsPolicy.StoredStartFault(definition)) is { } fault)
                throw new WorkflowException([fault]);
            if (preview.Refused is { } refused) throw new FactoryException(refused);
            if (preview.Faults.Length > 0) throw new WorkflowException(preview.Faults);
            // At the token the task of the run goes on, unless the person gives another; a run that begins afresh is told what to do.
            if (preview.Fresh && string.IsNullOrWhiteSpace(request.Task))
                throw new WorkflowException([M("Sag, was der neue Lauf tun soll.", "Say what the new run is to do.")]);
            if (preview.Confirmation != request.Confirmation) throw Stale();
            if (preview.NeedsEffects && !request.AllowEffects)
                throw new FactoryException(M("Der Lauf hat bereits nach außen gewirkt, und der Workflow enthält Bausteine, die das wieder tun können. Das eigens bestätigen (--allow-effects).",
                    "The run acted outward already, and the workflow has blocks that can do so again. Confirm that by itself (--allow-effects)."));
            if (preview.SkippedGates.Length > 0 && !request.AllowSkippedGates)
                throw new FactoryException(M($"Der Token überspringt das Gate {string.Join(", ", preview.SkippedGates.Select(g => $"'{g}'"))} ohne ein eigenes Ergebnis, das den Port nahm, über den er es verlässt; ein Merge des neuen Laufs prüft es nicht. Das eigens bestätigen (--allow-skipped-gates).",
                    $"The token skips the gate {string.Join(", ", preview.SkippedGates.Select(g => $"'{g}'"))} without a result of its own that took the port it leaves it by, and a merge of the new run does not check it. Confirm that by itself (--allow-skipped-gates)."));
            // A run on its way keeps its place in the line of its project for the run that continues it: those that wait in
            // line behind it go on waiting. One that has ended has no place, and goes after them.
            var onItsWay = old.Status is RunStatus.Running or RunStatus.Blocked;
            await CheckContinueSlot(db, old, onItsWay);
            at?.Invoke("checked");

            var rows = await db.FlatFlow(old.Id).Rounds.ToListAsync();
            // Whether the open round an entry goes on with ran because work was sent back to it, as the run before says it:
            // the round at the entry is told so too.
            var facts = Facts.Of(old, rows, []);
            var back = SentBackRounds(old, rows, facts);
            // The rounds of the run before under the ids of the workflow, as the preview mapped them.
            var mapping = new Mapped(Pairs(preview.Map), rows);
            var returned = walk == null ? [] : preview.Entries.Where(e => OpenRound(rows, mapping.Was(e)) is { } open
                && back.Contains(open.Id) && walk.Lines.All(l => l.To != e)).ToArray();
            var kept = (await Take(db, old, "continue", null, request.Origin, at, default))!;
            var checkpoint = Describe(kept);
            if (kept.State == CheckpointState.Failed)
                throw new FactoryException(M($"Der Stand der Dateien ließ sich nicht sichern, der Lauf steht, wo er stand: {checkpoint.Problem?.De}",
                    $"The files could not be kept as a checkpoint, and the run stands where it stood: {checkpoint.Problem?.En}"));
            // The lock of the run keeps no editor from the worktree: what was kept just now is what the person agreed to, or
            // nothing is handed over. The checkpoint stays, as one more of the run.
            if (Kept(checkpoint.Repos) != Kept(preview.Checkpoint)) throw Stale();
            at?.Invoke("kept");

            var sourceKey = old.SourceKey;
            var concurrencyKey = ConcurrencyKeyOf(definition.ConcurrencyKey, sourceKey);
            var given = InputsOf(old);
            foreach (var (name, value) in request.Inputs ?? []) given[name] = value;
            var known = (definition.Inputs ?? []).Select(i => i.Name).ToHashSet();
            var inputs = definition.InputsOf(given.Where(i => known.Contains(i.Key)).ToDictionary());
            var start = new StartRunRequest(request.Workflow, old.Project, old.ProjectDirectory, string.IsNullOrWhiteSpace(request.Task) ? old.Task : request.Task.Trim(), old.Space,
                request.Language == "de" ? "de" : "en", SourceOf(old), old.TargetBranch, null, request.Origin, inputs);
            var done = preview.Done;
            var before = Definition(old);
            var carried = preview.Fresh ? null : CarriedOf(mapping, before, definition);
            var causes = carried == null || walk == null ? null : EntryCauses(rows, facts, mapping, carried, walk.Lines);
            // The blocks named alone; those named with a port are said by the connections crossed.
            var named = !preview.Fresh && request.From?.Any(f => f.Trim().Length > 0) == true && preview.Entries.Length > 0 ? preview.Entries : null;
            var handover = HandoverOf(old, mapping.Rows, kept.Number, checkpoint.Repos, kept.State, done, carried, named, preview.Crossed, request.Migrate,
                scoped || FrozenInvocations(definition) ? preview.UnclearRan : null);
            var position = walk?.Position ?? await flow.Start(id, definition);

            await using var transaction = await db.Database.BeginTransactionAsync();
            await CheckContinueSlot(db, old, onItsWay);
            if (concurrencyKey != null && await UnreviewedStops(db, old.Project).AnyAsync(r =>
                r.Id != old.Id && r.SourceKey == sourceKey && r.ConcurrencyKey == concurrencyKey)) throw ProjectStopUnreviewed();
            if (concurrencyKey != null && await db.Runs.AsNoTracking().AnyAsync(r => r.Project == old.Project && r.Id != old.Id && r.SourceKey == sourceKey && r.ConcurrencyKey == concurrencyKey
                    && (r.Status == RunStatus.Running || r.Status == RunStatus.Blocked || r.Status == RunStatus.Queued)))
                throw new FactoryException(M($"Den Schlüssel '{concurrencyKey}' hält bereits ein anderer Lauf.", $"Concurrency key '{concurrencyKey}' is held by another run."));
            var now = DateTime.UtcNow;
            foreach (var row in rows.Where(r => r.Status is not (BlockStatus.Done or BlockStatus.Failed or BlockStatus.Cancelled))) CancelRound(row, now);
            // The run keeps what it names: where it worked, on which branch, from which commit. It no longer owns it.
            // One that had ended keeps how it ended.
            endsNow = onItsWay;
            if (endsNow)
            {
                old.Status = RunStatus.Finished;
                old.Outcome = ContinuedOutcome;
                old.Error = null;
                old.EndedAt = now;
            }
            // Continued, the run is paused no more, also one cancelled while a person had paused it.
            old.Pause = null;
            old.ContinuedBy = id;
            if (scoped) await EndInvocationHandover(db, old);
            var detail = JsonSerializer.Serialize(new
            {
                to = id, checkpoint = kept.Number, state = kept.State, migrated = request.Migrate, allowedEffects = preview.NeedsEffects ? (bool?)request.AllowEffects : null,
                skippedGates = preview.SkippedGates.Length > 0 ? preview.SkippedGates : null
            }, WorkflowDefinition.Json);
            Record(db, old.Id, "continue", by: request.Origin, detail: detail);

            var run = NewRun(id, definition, start, connection, start.Language, concurrencyKey, sourceKey, old.TargetBranch, handover.Base, inputs.Count == 0 ? null : JsonSerializer.Serialize(inputs, WorkflowDefinition.Json));
            run.Continues = old.Id;
            run.Worktree = old.Worktree;
            run.WorktreeBranch = old.WorktreeBranch;
            run.WorktreeOwner = "continues:" + old.Id;
            run.Handover = JsonSerializer.Serialize(handover, WorkflowDefinition.Json);
            run.Walk = walk == null ? null
                : JsonSerializer.Serialize(walk.Kept(preview.Entries, returned.Length == 0 ? null : returned, preview.Crossed, preview.SkippedGates, counted), WorkflowDefinition.Json);
            db.Runs.Add(run);
            // The further repositories the new workflow names come with their worktrees, and the earlier run says to which
            // run it handed them; one the new workflow no longer names stays the earlier run's, which may remove it.
            // One without a worktree, as one a clean-up removed, comes without who makes it: the first block of the new run that needs it does.
            var names = (definition.Repos ?? []).Select(r => r.Name).ToHashSet();
            foreach (var repo in await db.RunRepos.Where(r => r.RunId == old.Id).ToListAsync())
                if (names.Contains(repo.Name))
                {
                    repo.HandedTo = id;
                    db.RunRepos.Add(new RunRepoRow
                    {
                        RunId = id, Name = repo.Name, Directory = repo.Directory, TargetBranch = repo.TargetBranch, TargetCommit = repo.TargetCommit, Worktree = repo.Worktree,
                        WorktreeOwner = repo.Worktree == null ? null : repo.WorktreeOwner, WorktreeBranch = repo.Worktree == null ? null : repo.WorktreeBranch
                    });
                }
            Record(db, id, "continue", by: request.Origin, detail: JsonSerializer.Serialize(new
            {
                from = old.Id, checkpoint = kept.Number, state = kept.State, migrated = request.Migrate, fresh = preview.Fresh, entries = preview.Fresh ? null : preview.Entries,
                crossed = preview.Crossed.Length > 0 ? preview.Crossed : null
            }, WorkflowDefinition.Json));
            // The ports a person counts anew: as at a run, an event with who did it, before any round of the new run.
            foreach (var reset in (request.Reset ?? []).Select(r => r.Trim()).Where(r => r.Length > 0).Distinct())
                if (PortOf(definition, reset, out _) is { } port)
                    Record(db, id, ResetKind, port.Block, by: request.Origin, detail: JsonSerializer.Serialize(new ResetMark(port.Port, -1), WorkflowDefinition.Json));
            db.States.Add(new RunStateRow { RunId = id, State = position.State });
            // The rounds it carries come first, in the order their blocks first ran, each with what made it.
            var rounds = (carried ?? []).Select(r => new BlockRow
            {
                RunId = id, BlockId = r.BlockId, Round = r.Round, Status = BlockStatus.Done, Port = r.Port, Output = r.Output, Session = r.Session,
                StartedAt = r.StartedAt, EndedAt = r.EndedAt, Cause = CauseIn(r.Cause, carried!), CarriedFrom = r.CarriedFrom ?? old.Id,
                MadeBy = JsonSerializer.Serialize(MadeOf(r, mapping.Rows, before, definition, !Same(InputsOf(old), inputs), mapping.Was(r)), WorkflowDefinition.Json)
            }).ToList();
            db.Blocks.AddRange(rounds);
            await db.SaveChangesAsync();
            // A round at an entry goes on with the open round of the run before: what led to that one led to it; behind a
            // block named with a port, the crossing did.
            started = Apply(db, run, definition, position, rounds, await WaysOf(db, run), entry: causes);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            OwnDispatch(run, definition);
            at?.Invoke("switched");
            ended = old;
            changed?.Invoke(old.Connection, old.Id, old.Project);
            changed?.Invoke(run.Connection, run.Id, run.Project);
            attention = Attention(run, definition, started, RunStatus.Running);
            finished = run.Status == RunStatus.Finished ? run : null;
        }
        finally { gate.Release(); }

        // What the earlier run still had in hand, such as the summary of a wait block, ends; its sessions are archived as after any run.
        try { await Runner.Stop(ended.Id).WaitAsync(StopWait); }
        catch (TimeoutException) { }
        if (scoped)
        {
            CloseRunDeadlines(ended.Id);
            WakeLockWaiters();
        }
        foreach (var execution in started) Runner.Start(execution);
        at?.Invoke("started");
        Tell(attention);
        if ((endsNow || scoped && ended.Status == RunStatus.Cancelled) && OnFinished != null)
        {
            try { await OnFinished(ended); }
            catch (Exception) { }
        }
        // A token put behind a block whose port leads to the end finishes the new run as it begins: it gets what any run
        // that finishes gets, its clean-up and the next run in line.
        if (finished != null)
        {
            if (OnFinished != null)
                try { await OnFinished(finished); }
                catch (Exception) { }
            await StartNext(finished.Project);
        }
        return await Get(id, true);
    }
}
