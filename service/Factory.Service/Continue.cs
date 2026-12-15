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
// Changed: the first files that differ from Base in the worktree. Results: the latest result of each block of the run.
public sealed record Handover(string Run, string Workflow, string Task, string? Base, int Checkpoint, string CheckpointState, string? CheckpointRef, CheckpointGap[] Gaps,
    int Files, string[] Changed, BlockResult[] Results, OutwardEffect[] Effects);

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
    private static readonly string[] UnclearTypes = ["agent", "command", "checks", "script"];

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
    private static Message? NotContinued(RunRow run, WorkflowDefinition definition, List<BlockRow> rows, RunOrigin? by)
    {
        if (run.ContinuedBy != null) return NotOwner(run).Text;
        if (string.IsNullOrEmpty(run.Worktree))
            return M("Dieser Lauf hat keinen eigenen Worktree: Es gibt nichts, das ein neuer Lauf übernehmen könnte. Neu starten statt fortsetzen.",
                "This run has no worktree of its own: there is nothing a new run could take over. Start again instead.");
        if (!Directory.Exists(run.Worktree))
            return M($"Den Worktree {run.Worktree} gibt es nicht mehr.", $"The worktree {run.Worktree} is gone.");
        if (run.Status == RunStatus.Queued) return M("Der Lauf wartet in der Reihe und hat noch nichts getan.", "The run waits in line and has done nothing yet.");
        if (rows.FirstOrDefault(r => r.Status is BlockStatus.Running or BlockStatus.Asking) is { } busy && run.Status is RunStatus.Running or RunStatus.Blocked)
            return busy.Status == BlockStatus.Asking
                ? M($"'{busy.BlockId}' wartet auf eine Antwort. Erst antworten oder den Lauf abbrechen.", $"'{busy.BlockId}' waits for an answer. Answer it or cancel the run first.")
                : M($"'{busy.BlockId}' arbeitet noch. Fortsetzen geht, wenn kein Baustein arbeitet.", $"'{busy.BlockId}' is still working. A run is continued when none of its blocks works.");
        // Whatever the state of the run: one that stopped at a failed block of another branch still waits for the person here.
        if (by?.Kind == "agent"
            && rows.Where(r => r.Status == BlockStatus.Waiting).Select(r => definition.Blocks.FirstOrDefault(b => b.Id == r.BlockId)).FirstOrDefault(b => b is { Type: "wait", AgentDecides: not true }) is { } guard)
            return M($"Bei '{guard.Id}' entscheidet eine Person; die Session eines Agenten setzt den Lauf dort nicht fort. Im Canvas der Factory oder mit `alta factory continue` in einem Terminal.",
                $"A person decides at '{guard.Id}'; the session of an agent does not continue the run there. In the Factory canvas, or with `alta factory continue` in a terminal.");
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

    private static Handover HandoverOf(RunRow run, WorkflowDefinition definition, List<BlockRow> rows, int checkpoint, CheckpointRepo[] repos, string state, OutwardEffect[] done)
    {
        var own = repos.FirstOrDefault(r => r.Name == "");
        var results = rows.Where(r => r.Status == BlockStatus.Done && r.Output != null).GroupBy(r => r.BlockId).Select(g => g.OrderBy(r => r.Id).Last())
            .OrderBy(r => r.EndedAt ?? r.StartedAt).ThenBy(r => r.Id).Select(r => new BlockResult(r.BlockId, r.Round, r.Port, r.Output!)).ToArray();
        return new Handover(run.Id, run.Workflow, run.Task, run.TargetCommit ?? own?.Head, checkpoint, state, Git.CheckpointRef(run.Id, checkpoint),
            repos.SelectMany(r => r.Gaps.Select(g => r.Name == "" ? g : g with { Path = r.Name + ": " + g.Path })).ToArray(), own?.Files ?? 0, own?.Changed ?? [], results, done);
    }

    // What a block of the run that continues is told of the run before it. reads: the blocks whose results the block
    // reads; null for all. Results of other blocks are left out, whatever they say.
    internal static string Said(Handover handover, string[]? reads, bool german)
    {
        var text = new StringBuilder();
        text.Append(german
            ? $"Dieser Lauf setzt den Lauf {handover.Run} ({handover.Workflow}) fort: im selben Worktree, mit dem Workflow, wie er jetzt ist. Was jener Lauf hinterlassen hat, ist Geschichte, keine Freigabe: Geprüft und entschieden wird in diesem Lauf neu.\n"
            : $"This run continues the run {handover.Run} ({handover.Workflow}): in the same worktree, with the workflow as it is now. What that run left is history, not an approval: this run checks and decides anew.\n");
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

        var read = handover.Results.Where(r => reads == null || reads.Any(name => r.Block == name || r.Block.StartsWith(name + ".", StringComparison.Ordinal))).ToList();
        if (read.Count == 0) return text.ToString();
        text.Append(german ? "Frühere Ergebnisse aus jenem Lauf (je das letzte; für den damaligen Stand, nicht für den jetzigen):\n"
            : "Earlier results of that run (the latest of each; for the files as they were then, not as they are now):\n");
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

    public async Task<string> ProjectDirectory(string runId)
    {
        await using var db = store.Open();
        return (await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId) ?? throw NoRun(runId)).ProjectDirectory;
    }

    // What continuing the run with a workflow would do, and whether it can: nothing is changed anywhere.
    // definition: the workflow as it would start; null with the faults that keep it from loading.
    public async Task<ContinuePreview> ContinuePreview(string runId, string workflow, string workflowFolder, WorkflowDefinition? definition, Message[] faults,
        Dictionary<string, string>? inputs = null, RunOrigin? by = null, CancellationToken token = default)
    {
        await using var db = store.Open();
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, token) ?? throw NoRun(runId);
        return await Preview(db, run, workflow, workflowFolder, definition, faults, inputs, by, token);
    }

    private async Task<ContinuePreview> Preview(FactoryDb db, RunRow run, string workflow, string workflowFolder, WorkflowDefinition? definition, Message[] faults,
        Dictionary<string, string>? inputs, RunOrigin? by, CancellationToken token)
    {
        var old = Definition(run);
        var rows = await db.Blocks.AsNoTracking().Where(b => b.RunId == run.Id).ToListAsync(token);
        var refused = NotContinued(run, old, rows, by);
        var problems = faults.ToList();
        if (definition != null && !string.IsNullOrEmpty(run.Worktree))
            problems.AddRange(Unfit(definition, await db.RunRepos.AsNoTracking().Where(r => r.RunId == run.Id).Select(r => r.Name).ToListAsync(token)));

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

        var done = rows.Where(r => r.Status == BlockStatus.Done).Select(r => (Row: r, Block: old.Blocks.FirstOrDefault(b => b.Id == r.BlockId)))
            .Where(x => x.Block != null && Outward(x.Block)).OrderBy(x => x.Row.Id)
            .Select(x => new OutwardEffect(x.Row.BlockId, x.Block!.Type, SummaryOf(x.Row.Output))).ToArray();
        var possible = (definition?.Blocks ?? []).Where(Outward).Select(b => new OutwardEffect(b.Id, b.Type)).ToArray();
        var unclear = (definition?.Blocks ?? []).Where(b => UnclearTypes.Contains(b.Type)).Select(b => b.Id).ToArray();
        // Every one that began, also one that failed or was stopped on its way: what it did until then, nobody knows.
        var unclearRan = rows.Where(r => !r.NotRun).OrderBy(r => r.Id).Select(r => r.BlockId).Distinct()
            .Where(id => old.Blocks.FirstOrDefault(b => b.Id == id) is { } block && UnclearTypes.Contains(block.Type)).ToArray();
        var drift = Owns(run) ? await Git.Drift(run.ProjectDirectory, run.Worktree!) : null;
        var number = ((await db.Checkpoints.AsNoTracking().Where(c => c.RunId == run.Id).MaxAsync(c => (int?)c.Number, token)) ?? 0) + 1;
        var handover = HandoverOf(run, old, rows, number, repos.ToArray(), state, done);

        // Everything a person saw and agreed to: when one of them is another at the moment of continuing, the preview is of
        // the past. That is the workflow and the values it starts with, the files that are kept, where the run stands (its
        // state and every round of its blocks), what lies between the project and the worktree, with the content of what
        // the project has not committed, and what acts outward.
        var seen = JsonSerializer.Serialize(new
        {
            run = run.Id, workflow, definition = definition == null ? null : JsonSerializer.Serialize(definition, WorkflowDefinition.Json),
            inputs = effective, kept = Kept(repos), drift, done, possible, dropped, state,
            stands = new { run.Status, run.Outcome, blocks = rows.OrderBy(r => r.Id).Select(r => new { r.BlockId, r.Round, r.Status, r.Port, r.EndedAt }) },
            project = drift == null ? null : Git.Digest(run.ProjectDirectory, drift.Uncommitted)
        }, WorkflowDefinition.Json);
        return new ContinuePreview(run.Id, workflow, workflowFolder, problems.ToArray(), refused, run.Worktree, run.WorktreeBranch, handover.Base, state, repos.ToArray(), drift,
            done, possible, unclear, unclearRan, effective, dropped, definition == null ? null : WorkflowDefinition.Changes(old, definition), done.Length > 0 && possible.Length > 0,
            Said(handover, null, run.Language == "de"),
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seen))));
    }

    // What a checkpoint holds, as far as two of them compare: the files, the commit they stand on, and what is left out.
    private static string Kept(IEnumerable<CheckpointRepo> repos) =>
        JsonSerializer.Serialize(repos.Select(r => new { r.Name, r.Tree, r.Head, r.Gaps }), WorkflowDefinition.Json);

    private static FactoryException Stale() =>
        new(M("Seit der Vorschau hat sich etwas geändert: die Dateien im Worktree, der Workflow oder seine Eingaben, das Projekt oder der Lauf. Die Vorschau erneut ansehen und bestätigen.",
            "Something changed since the preview: the files in the worktree, the workflow or its inputs, the project or the run. Look at the preview again and confirm it."));

    public Task<RunInfo> Continue(ContinueRunRequest request, WorkflowDefinition definition, string workflowFolder, string connection) =>
        Continue(request, definition, workflowFolder, connection, null);

    // Continues a run in its worktree with a workflow as it is now, as a new run. Nothing changes in git but the
    // references of the checkpoint; who owns the worktree changes in one transaction of the database, together with the
    // end of the run and the beginning of the new one. Whatever ends the service before that transaction leaves the run
    // as it stood, and a checkpoint more; whatever ends it after leaves the new run, which goes on as any run does.
    // at: called after each step, with its name; a test ends the service there.
    internal async Task<RunInfo> Continue(ContinueRunRequest request, WorkflowDefinition definition, string workflowFolder, string connection, Action<string>? at)
    {
        if (string.IsNullOrWhiteSpace(request.Task))
            throw new WorkflowException([M("Sag, was der neue Lauf tun soll.", "Say what the new run is to do.")]);
        var id = Guid.NewGuid().ToString("N")[..12];
        var position = await flow.Start(id, definition);
        List<BlockExecution> started;
        List<(RunRow, string, Message)> attention;
        RunRow ended;
        var endsNow = false;
        var gate = gates.GetOrAdd(request.RunId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var old = await db.Runs.FindAsync(request.RunId) ?? throw NoRun(request.RunId);
            var preview = await Preview(db, old, request.Workflow, workflowFolder, definition, [], request.Inputs, request.Origin, default);
            if (preview.Refused is { } refused) throw new FactoryException(refused);
            if (preview.Faults.Length > 0) throw new WorkflowException(preview.Faults);
            if (preview.Confirmation != request.Confirmation) throw Stale();
            if (preview.NeedsEffects && !request.AllowEffects)
                throw new FactoryException(M("Der Lauf hat bereits nach außen gewirkt, und der Workflow enthält Bausteine, die das wieder tun können. Das eigens bestätigen (--allow-effects).",
                    "The run acted outward already, and the workflow has blocks that can do so again. Confirm that by itself (--allow-effects)."));
            if (ProjectSettings.Read(old.ProjectDirectory).OneRunAtATime
                && await db.Runs.AsNoTracking().AnyAsync(r => r.Project == old.Project && r.Id != old.Id && (r.Status == RunStatus.Running || r.Status == RunStatus.Blocked || r.Status == RunStatus.Queued)))
                throw new FactoryException(M("In diesem Projekt läuft ein Lauf nach dem anderen, und ein anderer ist unterwegs. Fortsetzen, wenn er beendet ist.",
                    "This project runs one run at a time, and another one is on its way. Continue when it has ended."));
            at?.Invoke("checked");

            var rows = await db.Blocks.Where(b => b.RunId == old.Id).ToListAsync();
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
            var start = new StartRunRequest(request.Workflow, old.Project, old.ProjectDirectory, request.Task.Trim(), old.Space, request.Language == "de" ? "de" : "en",
                SourceOf(old), old.TargetBranch, null, request.Origin, inputs);
            var done = preview.Done;
            var handover = HandoverOf(old, Definition(old), rows, kept.Number, checkpoint.Repos, kept.State, done);

            await using var transaction = await db.Database.BeginTransactionAsync();
            if (concurrencyKey != null && await db.Runs.AsNoTracking().AnyAsync(r => r.Project == old.Project && r.Id != old.Id && r.SourceKey == sourceKey && r.ConcurrencyKey == concurrencyKey
                    && (r.Status == RunStatus.Running || r.Status == RunStatus.Blocked || r.Status == RunStatus.Queued)))
                throw new FactoryException(M($"Den Schlüssel '{concurrencyKey}' hält bereits ein anderer Lauf.", $"Concurrency key '{concurrencyKey}' is held by another run."));
            var now = DateTime.UtcNow;
            foreach (var row in rows.Where(r => r.Status is not (BlockStatus.Done or BlockStatus.Failed or BlockStatus.Cancelled)))
            {
                row.Status = BlockStatus.Cancelled;
                row.Question = null;
                row.QuestionUrl = null;
                row.EndedAt = now;
            }
            // The run keeps what it names: where it worked, on which branch, from which commit. It no longer owns it.
            // One that had ended keeps how it ended.
            endsNow = old.Status is RunStatus.Running or RunStatus.Blocked;
            if (endsNow)
            {
                old.Status = RunStatus.Finished;
                old.Outcome = ContinuedOutcome;
                old.Error = null;
                old.EndedAt = now;
            }
            old.ContinuedBy = id;
            var detail = JsonSerializer.Serialize(new { to = id, checkpoint = kept.Number, state = kept.State, allowedEffects = preview.NeedsEffects ? (bool?)request.AllowEffects : null }, WorkflowDefinition.Json);
            Record(db, old.Id, "continue", by: request.Origin, detail: detail);

            var run = NewRun(id, definition, start, connection, start.Language, concurrencyKey, sourceKey, old.TargetBranch, handover.Base, inputs.Count == 0 ? null : JsonSerializer.Serialize(inputs, WorkflowDefinition.Json));
            run.Continues = old.Id;
            run.Worktree = old.Worktree;
            run.WorktreeBranch = old.WorktreeBranch;
            run.WorktreeOwner = "continues:" + old.Id;
            run.Handover = JsonSerializer.Serialize(handover, WorkflowDefinition.Json);
            db.Runs.Add(run);
            // The further repositories the new workflow names come with their worktrees; one it no longer names stays with the earlier run, as history.
            // One without a worktree, as one a clean-up removed, comes without who makes it: the first block of the new run that needs it does.
            var names = (definition.Repos ?? []).Select(r => r.Name).ToHashSet();
            foreach (var repo in await db.RunRepos.AsNoTracking().Where(r => r.RunId == old.Id).ToListAsync())
                if (names.Contains(repo.Name))
                    db.RunRepos.Add(new RunRepoRow
                    {
                        RunId = id, Name = repo.Name, Directory = repo.Directory, TargetBranch = repo.TargetBranch, TargetCommit = repo.TargetCommit, Worktree = repo.Worktree,
                        WorktreeOwner = repo.Worktree == null ? null : repo.WorktreeOwner, WorktreeBranch = repo.Worktree == null ? null : repo.WorktreeBranch
                    });
            Record(db, id, "continue", by: request.Origin, detail: JsonSerializer.Serialize(new { from = old.Id, checkpoint = kept.Number, state = kept.State }, WorkflowDefinition.Json));
            db.States.Add(new RunStateRow { RunId = id, State = position.State });
            started = Apply(db, run, definition, position, []);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            at?.Invoke("switched");
            ended = old;
            changed?.Invoke(old.Connection, old.Id, old.Project);
            changed?.Invoke(run.Connection, run.Id, run.Project);
            attention = Attention(run, definition, started, RunStatus.Running);
        }
        finally { gate.Release(); }

        // What the earlier run still had in hand, such as the summary of a wait block, ends; its sessions are archived as after any run.
        try { await Runner.Stop(ended.Id).WaitAsync(StopWait); }
        catch (TimeoutException) { }
        foreach (var execution in started) Runner.Start(execution);
        at?.Invoke("started");
        Tell(attention);
        if (endsNow && OnFinished != null)
        {
            try { await OnFinished(ended); }
            catch (Exception) { }
        }
        return await Get(id, true);
    }
}
