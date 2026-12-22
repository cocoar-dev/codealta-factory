using System.Collections.Concurrent;
using System.Text.Json;
using Factory.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public sealed record BlockExecution(string RunId, string BlockId, int Round)
{
    internal string InvocationId { get; init; } = "";
    internal string? BookmarkId { get; init; }
    internal int CallAttempt { get; init; }
    internal int WorkGeneration { get; init; }
    internal bool IsRoot => InvocationId.Length == 0;
    internal string InstanceId => IsRoot ? RunId : $"{RunId}/{InvocationId}";
    internal string ScopedBlock => IsRoot ? BlockId : $"{InvocationId}/{BlockId}";
    public string Key => CallAttempt == 0 ? $"{InstanceId}/{BlockId}/{Round}" : $"{InstanceId}/{BlockId}/{Round}/attempt-{CallAttempt}";

    internal static BlockExecution Of(BlockRow row) =>
        new(row.RunId, row.BlockId, row.Round)
        {
            InvocationId = row.InvocationId, BookmarkId = row.BookmarkId, CallAttempt = row.CallAttempt, WorkGeneration = row.WorkGeneration
        };

    internal bool Matches(BlockRow row) => row.BookmarkId == BookmarkId && row.CallAttempt == CallAttempt && row.WorkGeneration == WorkGeneration;
}

// Starts the work of a block, or takes work up again that was running when the service ended. Returns at once.
// This is where the course of a run and the execution of its blocks meet: a central service would split here.
public interface IBlockRunner
{
    void Start(BlockExecution execution);
    void Resume(BlockExecution execution) => Start(execution);
    bool IsActive(BlockExecution execution) => false;
    // Ends the work of the blocks of a run: its commands are stopped, its agent sessions are no longer watched. Ends
    // when that work has ended.
    Task Stop(string runId);
    // Ends the work of one block, such as the summary of a decision that a person made already.
    void Stop(BlockExecution execution);
    // True only when the runner can attest that all of these execution workers have left.
    Task<bool> Drain(IReadOnlyCollection<BlockExecution> executions)
    {
        foreach (var execution in executions) Stop(execution);
        return Task.FromResult(false);
    }
}

public sealed class FactoryException(Message text) : InvalidOperationException(text.En), IHasText
{
    public Message Text { get; } = text;
}

// What the work of a block tells its run, and what it asks of it.
public interface IBlockResults
{
    Task Completed(BlockExecution execution, string port, JsonElement output);
    // orError: the failure follows the error port of the block when it has one; not so for an interruption, which a
    // person looks at first.
    Task Failed(BlockExecution execution, Message reason, bool orError = true);
    // An agent of the block has its session. The request that creates the worktree of the run reports it here.
    Task Session(BlockExecution execution, AgentSession session);
    // The agent of the block asks the person something in its session, or (null) works again.
    // hint says what was wrong with an answer that looked like a result, or why the question is only in the session.
    // questionUrl: where the question was put to the source of the run.
    // card: the question stands on a card of the session (DialogEntry.Card).
    Task Asking(BlockExecution execution, string? question, Message? hint, string? questionUrl = null, bool card = false);
    // The person answered the question the block asks: in the source of the run, the agent's session, or the canvas.
    Task Answered(BlockExecution execution, string answer, string answeredIn);
    Task Decision(BlockExecution execution, string port, string? note, RunOrigin? by);
    Task Escalate(BlockExecution execution, Message reason);
    // What an agent wrote for the person who decides at a wait block.
    Task Brief(BlockExecution execution, string brief);
    // A remark about the work of the block while it runs, such as that it works with the source as it was saved, or
    // that it waits for a lock; null takes it away.
    Task Note(BlockExecution execution, Message? note);
    // The block needs the CodeAlta that started its run, which may have come or gone: while that CodeAlta is not
    // connected, the block says that it waits for it, unless it has another remark. A wait block does not: it waits
    // for a person, with or without its summary.
    Task CodeAlta(BlockExecution execution);
    // The source of the run as it was read again.
    Task Source(string runId, RunSource source);
    // Where an agent of the run works: "" for the folder of the project, the path of the worktree of the run
    // once there is one, or "new" for the one request that creates it. The others wait until it is there.
    // repo: a further repository of the run instead, which always has a worktree.
    Task<string> Worktree(string runId, string request, CancellationToken cancellation, string? repo = null);
    // The request that was to create the worktree failed before there was one: another one may try.
    Task ReleaseWorktree(string runId, string request, string? repo = null);
    // The request that was to create the worktree made it itself, with git, on the branch it names.
    Task WorktreeMade(string runId, string request, string path, string branch, string? repo = null);
    // A turn of an agent of the block ended. usage: what its session has cost so far; the round gets what came since
    // the session was counted last, in this round or in an earlier one of the block. promptChars: the size of what the
    // Factory sent the agent for the turn. turn: its id; one that was counted last is not counted again.
    Task Usage(BlockExecution execution, string session, string? turn, SessionUsage? usage, long promptChars, IReadOnlyDictionary<string, SessionUsage>? subSessions = null);
    // The counts of the runs of a project, as JSON (Stats.cs).
    // from, to: only the runs that began between them (Stats.Between). run: only this one.
    Task<string> Stats(string project, string? workflow = null, int days = 0, string? group = null, string? from = null, string? to = null, string? run = null);
}

// Keeps the runs: asks Elsa for the next blocks, saves where a run stands together with the output that
// moved it on, and hands the blocks that now wait to the block runner.
// changed is told the connection, the id and the project of a run whenever what is saved of it changes.
// connected says whether the CodeAlta of a connection is there now.
public sealed partial class RunEngine(FactoryStore store, FlowRunner flow, Action<string, string, string>? changed = null, Func<string, bool>? connected = null,
    TimeProvider? clock = null) : IBlockResults
{
    private TimeProvider InvocationClock => clock ?? TimeProvider.System;
    private DateTime UtcNow => InvocationClock.GetUtcNow().UtcDateTime;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new();
    public IBlockRunner Runner { get; set; } = null!;
    public Func<RunRow, Task>? OnFinished { get; set; }

    // The runs being cancelled, until their work has ended; how long a cancel or a start waits for that at most.
    private readonly ConcurrentDictionary<string, Task> stopping = new();
    private readonly ConcurrentDictionary<string, byte> rootStopsInFlight = new();
    // Register and remove under the run lock, but never hold that lock while Git is running.
    private readonly ConcurrentDictionary<(string Run, string Block), CancellationTokenSource> retrySnapshots = new();
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(15);
    // A wait block starts to wait (block: its id), or the run has stopped on a failed block (block: empty).
    public Action<RunRow, string, Message>? OnAttention { get; set; }

    private static Message M(string de, string en) => new(de, en);

    // Keeps something that happened to a run besides the results of its blocks; saved with the change it belongs to.
    // Work beside the runs that nothing waits for, such as a checkpoint when a wait block begins to wait. A failure of
    // it stops no run. Settled waits for what is on its way, as before the service ends.
    private readonly ConcurrentDictionary<Task, bool> beside = new();

    private void Background(Func<Task> work)
    {
        var task = Task.Run(async () =>
        {
            try { await work(); }
            catch (Exception) { }
        });
        beside[task] = true;
        task.ContinueWith(done => beside.TryRemove(done, out _), TaskScheduler.Default);
    }

    public Task Settled() => Task.WhenAll(beside.Keys.ToArray());

    private static void Record(FactoryDb db, string runId, string kind, string? block = null, int? round = null, RunOrigin? by = null, string? detail = null,
        string invocationId = "", bool restart = false) =>
        db.Events.Add(new EventRow
        {
            RunId = runId, InvocationId = invocationId, At = DateTime.UtcNow, Kind = kind, BlockId = block, Round = round,
            By = by == null ? null : JsonSerializer.Serialize(by, WorkflowDefinition.Json), Detail = detail, Restart = restart
        });

    public static string? SourceKeyOf(RunSource? source)
    {
        if (source is null or { Kind: "text" }) return null;
        // GitHub preserves repository casing in its API while a manual start can use the spelling in origin.
        var identity = source.Url ?? source.Id;
        if (source.Kind is "issue" or "pr" && identity?.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) == true)
            identity = identity.ToLowerInvariant();
        return $"{source.Kind}:{identity}";
    }

    internal static string? ConcurrencyKeyOf(string? configured, string? sourceKey) =>
        configured?.Trim() ?? (sourceKey == null ? null : "default");

    private static Task<RunRow?> ActiveRun(FactoryDb db, string project, string? sourceKey, string concurrencyKey) =>
        db.Runs.AsNoTracking()
            .Where(r => r.Project == project && r.SourceKey == sourceKey && r.ConcurrencyKey == concurrencyKey
                && (r.Status == RunStatus.Running || r.Status == RunStatus.Blocked || r.Status == RunStatus.Queued))
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).FirstOrDefaultAsync();

    internal static WorkflowDefinition Definition(RunRow run) =>
        JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition, WorkflowDefinition.Json)!;

    // A workflow as the canvas is given it, for a run and for a preview of continuing one: without the texts of its scripts.
    private static string Shown(WorkflowDefinition definition) =>
        JsonSerializer.Serialize(definition with { ResolvedFlows = null, Blocks = definition.Blocks.Select(b => b with { Script = null }).ToArray() }, WorkflowDefinition.Json);

    private FactoryException NoRun(string runId) => new(M($"Den Lauf '{runId}' gibt es nicht.", $"There is no run '{runId}'."));

    public async Task<RunInfo> Start(WorkflowDefinition definition, StartRunRequest request, string connection)
    {
        WorkflowFormatsPolicy.RequireStartable(definition);
        await PrepareRecovery();
        if (string.IsNullOrWhiteSpace(request.Task)) throw new WorkflowException([M("Auftrag eingeben.", "Enter a task.")]);
        var configuredKey = request.ConcurrencyKey ?? definition.ConcurrencyKey;
        if (WorkflowDefinition.ConcurrencyKeyError(configuredKey) is { } keyError) throw new FactoryException(keyError);
        var kind = request.Source?.Kind ?? "text";
        if (definition.Sources is { Length: > 0 } sources && !sources.Contains(kind))
            throw new FactoryException(M($"Dieser Workflow startet von: {string.Join(", ", sources)}, nicht von '{kind}'.",
                $"This workflow starts from: {string.Join(", ", sources)}, not from '{kind}'."));
        var sourceKey = SourceKeyOf(request.Source);
        var concurrencyKey = ConcurrencyKeyOf(configuredKey, sourceKey);
        var oneAtATime = ProjectSettings.Read(request.ProjectDirectory).OneRunAtATime;
        // A flat stop still holds its source/key or the single-run project slot while draining. Scoped stops
        // use the durable fence below; unrelated work in a parallel project must not wait on them.
        var ending = stopping.ToArray();
        if ((oneAtATime || concurrencyKey != null) && ending.Length > 0)
        {
            await using var db = store.Open();
            var ids = ending.Select(e => e.Key).ToArray();
            var matching = (await db.Runs.Where(r => ids.Contains(r.Id) && r.Project == request.Project && !r.ScopedStop &&
                (oneAtATime || r.SourceKey == sourceKey && r.ConcurrencyKey == concurrencyKey))
                .Select(r => r.Id).ToListAsync()).ToHashSet();
            try { await Task.WhenAll(ending.Where(e => matching.Contains(e.Key)).Select(e => e.Value)).WaitAsync(StopWait); }
            catch (TimeoutException) { }
        }
        var branch = string.IsNullOrWhiteSpace(request.TargetBranch) ? null : request.TargetBranch.Trim();
        var language = request.Language == "de" ? "de" : "en";
        var inputs = definition.InputsOf(request.Inputs);
        var inputsJson = inputs.Count == 0 ? null : JsonSerializer.Serialize(inputs, WorkflowDefinition.Json);
        var folders = await RepoFolders(request.ProjectDirectory, definition.ReposOf(request.Repos));
        if (concurrencyKey != null)
        {
            await using var db = store.Open();
            if (await ActiveRun(db, request.Project, sourceKey, concurrencyKey) is { } active)
                return await ExistingRun(active);
        }

        // A project with one run at a time: the starts of its runs take turns, and a run waits in line while another
        // one of the project is on its way.
        SemaphoreSlim? turn = null;
        if (oneAtATime)
        {
            turn = projectTurns.GetOrAdd(request.Project, _ => new SemaphoreSlim(1, 1));
            await turn.WaitAsync();
        }
        try
        {
            if (turn != null && await OnItsWay(request.Project))
            {
                var queued = NewRun(Guid.NewGuid().ToString("N")[..12], definition, request, connection, language, concurrencyKey, sourceKey, branch, null, inputsJson);
                queued.Status = RunStatus.Queued;
                await using (var db = store.Open())
                {
                    db.Runs.Add(queued);
                    // Its repositories are pinned when it starts.
                    db.RunRepos.AddRange((definition.Repos ?? []).Select(repo => new RunRepoRow
                        { RunId = queued.Id, Name = repo.Name, Directory = folders[repo.Name], TargetBranch = repo.Branch?.Trim() }));
                    if (queued.RestartOf != null) Record(db, queued.Id, "restart", by: request.Origin, detail: queued.RestartOf);
                    await db.SaveChangesAsync();
                }
                changed?.Invoke(queued.Connection, queued.Id, queued.Project);
                return await Get(queued.Id, true);
            }
            return await Launch(definition, request, connection, language, concurrencyKey, sourceKey, branch, inputsJson, folders, ExistingRun);
        }
        finally { turn?.Release(); }

        async Task<RunInfo> ExistingRun(RunRow active)
        {
            // Keep the original same-workflow behavior for callers using the implicit source key.
            // On a named key, only an equivalent manual start reuses the active run, with the same folders too.
            // A restart needs its own successor, never a run that happened to acquire the key first.
            if (request.RestartOf == null && active.Workflow == request.Workflow
                && (configuredKey == null || ((active.Task, active.TargetBranch, active.Space, active.Language, active.Inputs) == (request.Task, branch, request.Space, language, inputsJson)
                    && FoldersKey((await ReposOf(active.Id)).ToDictionary(r => r.Name, r => r.Directory)) == FoldersKey(folders))))
                return await Get(active.Id, true);
            throw new FactoryException(M(
                $"Den Schlüssel '{concurrencyKey}' hält bereits der Workflow '{active.Workflow}' (Lauf {active.Id}).",
                $"Concurrency key '{concurrencyKey}' is held by workflow '{active.Workflow}' (run {active.Id})."));
        }
    }

    private static string FoldersKey(IReadOnlyDictionary<string, string> folders) => string.Join("\n", folders.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key + "=" + f.Value));

    private static FactoryException Named(string repo, Message text) => new(M($"Repository '{repo}': {text.De}", $"Repository '{repo}': {text.En}"));

    private static Message TextOf(Exception error) => error is IHasText known ? known.Text : Message.Same(error.Message);

    // The folders of the further repositories a start gives, each the top folder of its working tree: each must be a
    // git repository, not the one of the run, and no repository may come under two names. Checked before a run is saved.
    private static async Task<Dictionary<string, string>> RepoFolders(string projectDirectory, Dictionary<string, string> given)
    {
        if (given.Count == 0) return given;
        var paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string? own = null;
        try { own = (await Git.Repository(projectDirectory)).Common; }
        catch (Exception error) when (error is FactoryException or System.ComponentModel.Win32Exception) { }
        var folders = new Dictionary<string, string>();
        var commons = new Dictionary<string, string>();
        foreach (var (name, folder) in given)
        {
            (string Top, string Common) repo;
            try { repo = await Git.Repository(folder); }
            catch (Exception error) when (error is not OperationCanceledException) { throw Named(name, TextOf(error)); }
            if (own != null && paths.Equals(repo.Common, own)) throw Named(name, M("das ist das Repository des Laufs.", "it is the repository of the run."));
            if (commons.FirstOrDefault(c => paths.Equals(c.Value, repo.Common)).Key is { } other)
                throw new FactoryException(M($"'{other}' und '{name}' sind dasselbe Repository.", $"'{other}' and '{name}' are the same repository."));
            commons[name] = repo.Common;
            folders[name] = repo.Top;
        }
        return folders;
    }

    // Pins each further repository of a run: its target branch, or the default branch of origin, fetched, and the commit
    // it is on. A repository that fails names itself, and nothing has been made in any of them.
    private static async Task Pin(IEnumerable<RunRepoRow> repos)
    {
        foreach (var repo in repos)
        {
            try
            {
                await Git.Repository(repo.Directory);
                repo.TargetBranch ??= await Git.DefaultBranch(repo.Directory);
                repo.TargetCommit = await Git.FetchCommit(repo.Directory, repo.TargetBranch);
            }
            catch (Exception error) when (error is not OperationCanceledException) { throw Named(repo.Name, TextOf(error)); }
        }
    }

    private async Task<List<RunRepoRow>> ReposOf(string runId)
    {
        await using var db = store.Open();
        return await db.RunRepos.AsNoTracking().Where(r => r.RunId == runId).ToListAsync();
    }

    // Starts a run now: its target branch fetched, its flow at its first blocks, which begin to work. existing: what
    // the start gives when, holding the write lock, it finds an active run that holds its concurrency key.
    private async Task<RunInfo> Launch(WorkflowDefinition definition, StartRunRequest request, string connection, string language, string? concurrencyKey,
        string? sourceKey, string? branch, string? inputsJson, Dictionary<string, string> folders, Func<RunRow, Task<RunInfo>> existing)
    {
        if (concurrencyKey != null)
        {
            await using var probe = store.Open();
            if (await KeyStopUnreviewed(probe, request.Project, sourceKey, concurrencyKey)) throw ProjectStopUnreviewed();
        }
        var commit = branch == null ? null : await Git.FetchCommit(request.ProjectDirectory, branch);
        var id = Guid.NewGuid().ToString("N")[..12];
        var repos = (definition.Repos ?? []).Select(repo => new RunRepoRow { RunId = id, Name = repo.Name, Directory = folders[repo.Name], TargetBranch = repo.Branch?.Trim() }).ToList();
        await Pin(repos);
        var position = await flow.Start(id, definition);
        List<BlockExecution> started;
        List<(RunRow, string, Message)> attention;
        await using (var db = store.Open())
        {
            // Read the source/key stop fence under the same write lock as the insertion.
            await db.Database.OpenConnectionAsync();
            await using var transaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: false);
            await db.Database.UseTransactionAsync(transaction);
            if (concurrencyKey != null && await KeyStopUnreviewed(db, request.Project, sourceKey, concurrencyKey)) throw ProjectStopUnreviewed();
            if (concurrencyKey != null && await ActiveRun(db, request.Project, sourceKey, concurrencyKey) is { } active)
            {
                await transaction.RollbackAsync();
                return await existing(active);
            }

            var run = NewRun(id, definition, request, connection, language, concurrencyKey, sourceKey, branch, commit, inputsJson);
            db.Runs.Add(run);
            db.RunRepos.AddRange(repos);
            if (run.RestartOf != null) Record(db, run.Id, "restart", by: request.Origin, detail: run.RestartOf);
            db.FlatFlow(id).AddState(position.State);
            started = Apply(db, run, definition, position, [], Ways.None);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            OwnDispatch(run, definition);
            changed?.Invoke(run.Connection, run.Id, run.Project);
            attention = Attention(run, definition, started, RunStatus.Running);
        }
        foreach (var execution in started) Runner.Start(execution);
        Tell(attention);
        return await Get(id, true);
    }

    private static RunRow NewRun(string id, WorkflowDefinition definition, StartRunRequest request, string connection, string language, string? concurrencyKey,
        string? sourceKey, string? branch, string? commit, string? inputsJson) => new()
    {
        Id = id, Workflow = request.Workflow, Project = request.Project, ProjectDirectory = request.ProjectDirectory,
        Connection = connection, Task = request.Task, CreatedAt = DateTime.UtcNow,
        Definition = JsonSerializer.Serialize(definition, WorkflowDefinition.Json),
        Space = request.Space, Language = language, ConcurrencyKey = concurrencyKey,
        Source = request.Source == null ? null : JsonSerializer.Serialize(request.Source, WorkflowDefinition.Json), SourceKey = sourceKey,
        TargetBranch = branch, TargetCommit = commit, QuestionTag = definition.QuestionLabel,
        Origin = request.Origin is { } origin ? JsonSerializer.Serialize(origin, WorkflowDefinition.Json) : null,
        Inputs = inputsJson, RestartOf = string.IsNullOrWhiteSpace(request.RestartOf) ? null : request.RestartOf
    };

    // The starts of the runs of a project with one run at a time take turns, as do the runs that move up the line.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> projectTurns = new();

    private async Task<bool> OnItsWay(string project)
    {
        await using var db = store.Open();
        return await OccupiesProject(db, project).AnyAsync() || await db.Runs.AnyAsync(r => r.Project == project && r.Status == RunStatus.Queued);
    }

    private static IQueryable<RunRow> UnreviewedStops(FactoryDb db, string project) =>
        db.Runs.Where(r => r.Project == project && r.ScopedStop && r.StopReviewedAt == null &&
            (r.Cancellation == StopPending || r.Cancellation == StopUncertain));

    private static Task<bool> KeyStopUnreviewed(FactoryDb db, string project, string? sourceKey, string concurrencyKey) =>
        UnreviewedStops(db, project).AnyAsync(r => r.SourceKey == sourceKey && r.ConcurrencyKey == concurrencyKey);

    private static IQueryable<RunRow> OccupiesProject(FactoryDb db, string project)
    {
        var unresolved = UnreviewedStops(db, project).Select(r => r.Id);
        return db.Runs.Where(r => r.Project == project &&
            (r.Status == RunStatus.Running || r.Status == RunStatus.Blocked || unresolved.Contains(r.Id)));
    }

    private static FactoryException ProjectStopUnreviewed() => new(M("Im Projekt ist noch nicht geklärt, ob die Arbeit eines abgebrochenen Laufs beendet ist.",
        "This project still has a cancelled run whose work has not been confirmed stopped."));

    // Once no run of a project is on its way, the run that waits longest in its line starts. One whose start fails, as
    // when its target branch cannot be fetched, ends as failed with the reason, and the next one starts.
    public async Task StartNext(string project)
    {
        await PrepareRecovery();
        var turn = projectTurns.GetOrAdd(project, _ => new SemaphoreSlim(1, 1));
        await turn.WaitAsync();
        try
        {
            while (true)
            {
                RunRow? next;
                bool parallel;
                await using (var db = store.Open())
                {
                    var queued = db.Runs.AsNoTracking().Where(r => r.Project == project && r.Status == RunStatus.Queued)
                        .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id);
                    var occupants = OccupiesProject(db, project);
                    parallel = await occupants.AnyAsync();
                    if (!parallel) next = await queued.FirstOrDefaultAsync();
                    else
                    {
                        // A proven scoped restart reserves its replacement durably even in a parallel project.
                        // Its unrelated runs must not hold that replacement in the single-run queue.
                        next = await queued.FirstOrDefaultAsync(r => r.RestartOf != null &&
                            db.Runs.Any(old => old.Id == r.RestartOf && old.ScopedStop && old.RestartedBy == r.Id) &&
                            (r.ConcurrencyKey == null || !occupants.Any(other =>
                                other.SourceKey == r.SourceKey && other.ConcurrencyKey == r.ConcurrencyKey)));
                        if (next != null && ProjectSettings.Read(next.ProjectDirectory).OneRunAtATime) return;
                    }
                }
                if (next == null) return;
                try
                {
                    if (await Begin(next, parallel)) return;
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    await EndUnstarted(next.Id, error is FactoryException known ? known.Text : Message.Same(error.Message));
                }
            }
        }
        finally { turn.Release(); }
    }

    // A run that waited in line starts as a start would have started it then.
    private async Task<bool> Begin(RunRow queued, bool parallel)
    {
        var definition = Definition(queued);
        if (WorkflowFormatsPolicy.StoredStartFault(definition) is { } fault) throw new WorkflowException([fault]);
        var commit = queued.TargetBranch == null ? null : await Git.FetchCommit(queued.ProjectDirectory, queued.TargetBranch);
        var repos = await ReposOf(queued.Id);
        await Pin(repos);
        var position = await flow.Start(queued.Id, definition);
        List<BlockExecution> started;
        List<(RunRow, string, Message)> attention;
        await using (var db = store.Open())
        {
            await db.Database.OpenConnectionAsync();
            await using var transaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: false);
            await db.Database.UseTransactionAsync(transaction);
            if (await db.Runs.FindAsync(queued.Id) is not { Status: RunStatus.Queued } run) return false;
            var occupants = OccupiesProject(db, queued.Project);
            if (parallel)
            {
                if (ProjectSettings.Read(run.ProjectDirectory).OneRunAtATime ||
                    run.ConcurrencyKey != null && await occupants.AnyAsync(other =>
                        other.SourceKey == run.SourceKey && other.ConcurrencyKey == run.ConcurrencyKey)) return false;
            }
            else if (await occupants.AnyAsync()) return false;
            run.Status = RunStatus.Running;
            run.TargetCommit = commit;
            db.RunRepos.UpdateRange(repos);
            db.FlatFlow(run.Id).AddState(position.State);
            started = Apply(db, run, definition, position, [], Ways.None);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            OwnDispatch(run, definition);
            changed?.Invoke(run.Connection, run.Id, run.Project);
            attention = Attention(run, definition, started, RunStatus.Queued);
        }
        foreach (var execution in started) Runner.Start(execution);
        Tell(attention);
        return true;
    }

    private async Task EndUnstarted(string runId, Message reason)
    {
        List<(RunRow, string, Message)> attention;
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            if (await db.Runs.FindAsync(runId) is not { Status: RunStatus.Queued } run) return;
            run.Status = RunStatus.Finished;
            run.Outcome = "failed";
            run.Error = reason.ToWire();
            run.EndedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            changed?.Invoke(run.Connection, run.Id, run.Project);
            attention = Attention(run, Definition(run), [], RunStatus.Queued);
        }
        finally { gate.Release(); }
        Tell(attention);
    }

    // Brings the rows of a run in line with where Elsa says it stands. Returns the executions that are new; the rounds of
    // a paused run that begin now are held instead (BlockStatus.Paused). ways: what the counters of the run begin with (Ways.Of). cause: the block and port whose result moved the run on,
    // which is what led to the rounds that start now; entry: for a run that continues another as it begins, what led to
    // the round at each block (EntryCauses).
    private static List<BlockExecution> Apply(FactoryDb db, RunRow run, WorkflowDefinition definition, FlowPosition position, List<BlockRow> rows, Ways ways, BlockCause? cause = null,
        Func<string, int, BlockCause?>? entry = null)
    {
        var started = StartWaitingRounds(db, run.Id, "", definition, position, rows, cause, ways, run.Pause != null, entry);
        SetStatus(run, rows, position.Finished, position.Incident);
        if (position.Finished) run.Outcome = OutcomeOf(definition, rows);
        return started;
    }

    // Adds only the new local rounds. The cause is the block and port whose result moved this graph on.
    private static List<BlockExecution> StartWaitingRounds(FactoryDb db, string runId, string invocationId, WorkflowDefinition definition,
        FlowPosition position, List<BlockRow> rows, BlockCause? cause, Ways? ways = null, bool paused = false,
        Func<string, int, BlockCause?>? entry = null)
    {
        var started = new List<BlockExecution>();
        if (position.Bookmarks.Length > 0 && rows.All(r => r.Status == BlockStatus.Done || r.BookmarkId != null))
        {
            var known = rows.Select(r => r.BookmarkId).ToHashSet();
            var ordinals = new Dictionary<string, int>();
            foreach (var bookmark in position.Bookmarks)
                if (known.Add(bookmark.Id))
                {
                    var i = ordinals.GetValueOrDefault(bookmark.BlockId);
                    Add(bookmark.BlockId, bookmark.Id, i);
                    ordinals[bookmark.BlockId] = i + 1;
                }
        }
        else foreach (var waiting in position.Waiting.GroupBy(id => id))
        {
            var open = rows.Count(r => r.BlockId == waiting.Key && r.Status != BlockStatus.Done);
            for (var i = open; i < waiting.Count(); i++) Add(waiting.Key, null, i);
        }
        return started;

        void Add(string block, string? bookmark, int index)
        {
            var row = Begin(runId, definition, rows, ways ?? Ways.None, block, cause ?? entry?.Invoke(block, index), paused);
            row.InvocationId = invocationId;
            row.BookmarkId = bookmark;
            db.Blocks.Add(row);
            rows.Add(row);
            if (row.NotRun) Record(db, runId, "round-limit", row.BlockId, row.Round, invocationId: invocationId);
            else if (row.Status != BlockStatus.Paused) started.Add(BlockExecution.Of(row));
        }
    }

    // The round a block the engine left waiting begins with: after the highest round the block has, as a run that
    // continues another carries rounds it did not run; failed without running when the limit of its workflow is reached,
    // as a loop that does not end by itself stops there (a person's retry of the block lets it go round once more). Its id
    // is 0 until it is saved. rows: the rounds of the run so far; ways: what its counters begin with; cause: what led to it;
    // paused: the run is paused, and a round its limit lets run waits for the pause to be lifted (Unpause).
    private static BlockRow Begin(string runId, WorkflowDefinition definition, List<BlockRow> rows, Ways ways, string block, BlockCause? cause, bool paused = false)
    {
        var limit = Limit(runId, definition, rows, ways, block, cause);
        return new BlockRow
        {
            RunId = runId, BlockId = block, Round = rows.Where(r => r.BlockId == block).Select(r => r.Round + 1).DefaultIfEmpty(0).Max(), StartedAt = DateTime.UtcNow,
            Status = limit != null ? BlockStatus.Failed : paused ? BlockStatus.Paused : Idle(definition, block),
            Cause = cause == null ? null : JsonSerializer.Serialize(cause, WorkflowDefinition.Json), NotRun = limit != null,
            Reason = limit?.ToWire()
        };
    }

    // How a finished run ended: as its end blocks say, the worst of them when parallel branches reached several; success
    // for the end of the workflow. Only what this run reached counts.
    private static string OutcomeOf(WorkflowDefinition definition, List<BlockRow> rows)
    {
        var reached = rows.Where(r => r.Status == BlockStatus.Done && r.CarriedFrom == null).Select(r => definition.Blocks.FirstOrDefault(b => b.Id == r.BlockId))
            .Where(b => b?.Type == "end").Select(b => b!.Outcome ?? "success").ToList();
        return reached.Contains("failed") ? "failed" : reached.Contains("stopped") ? "stopped" : "success";
    }

    // A delegated decision works until it chooses a port or hands this round back to a person.
    private static string Idle(WorkflowDefinition definition, string block) =>
        definition.Block(block).ManualDecision ? BlockStatus.Waiting : BlockStatus.Running;

    private static void SetStatus(RunRow run, List<BlockRow> rows, bool finished, string? incident)
    {
        var failed = rows.FirstOrDefault(r => r.Status == BlockStatus.Failed);
        var reason = failed?.Reason == null ? null : Message.FromWire(failed.Reason);
        run.Error = incident != null ? Message.Same(incident).ToWire()
            : reason == null ? null : new Message($"{failed!.BlockId}: {reason.De}", $"{failed.BlockId}: {reason.En}").ToWire();
        run.Status = finished ? RunStatus.Finished : run.Error != null ? RunStatus.Blocked : RunStatus.Running;
        run.EndedAt = finished ? DateTime.UtcNow : null;
        // A branch that ends the workflow finishes a paused run too: no round is left that the pause could hold.
        if (finished) run.Pause = null;
    }

    public Task Completed(BlockExecution execution, string port, JsonElement output) => Completed(execution, port, output, null);

    // happened: an event that belongs to this result, such as the decision of a person or the failure an error port
    // takes up. It is saved with the result or not at all, under the lock of the run, so that two calls that race for
    // one block leave one event.
    private async Task Completed(BlockExecution execution, string port, JsonElement output, Action<FactoryDb>? happened, bool requireWaiting = false)
    {
        if (!execution.IsRoot || await IsScopedRun(execution.RunId))
        {
            await CompleteInvocationGraph(execution, port, output, happened, requireWaiting);
            return;
        }
        var started = new List<BlockExecution>();
        RunRow? finishedRun = null;
        var waits = false;
        List<(RunRow, string, Message)> attention = [];
        var gate = gates.GetOrAdd(execution.RunId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(execution.RunId);
            if (run == null || run.Status is RunStatus.Finished or RunStatus.Cancelled)
            {
                if (requireWaiting) throw DecisionNoLongerOpen();
                return;
            }
            var local = db.FlatFlow(execution.RunId);
            var rows = await local.Rounds.ToListAsync();
            var row = rows.SingleOrDefault(r => r.BlockId == execution.BlockId && r.Round == execution.Round);
            if (requireWaiting && (row is not { Status: BlockStatus.Waiting } || !execution.Matches(row))) throw DecisionNoLongerOpen();
            if (row == null || !execution.Matches(row) || row.Status == BlockStatus.Done) return;
            var worked = Working(rows);
            var definition = Definition(run);
            var state = (await local.LoadState())!;
            var position = new FlowPosition(state.State, rows.Where(r => r.Status != BlockStatus.Done).Select(r => r.BlockId).ToArray(), false, null);
            var type = definition.Block(execution.BlockId).Type;
            // A port without a connection stops the run, or follows the error port when the block has one. An end block
            // has none: Elsa ends its branch.
            if (!definition.Connects(execution.BlockId, port) && type != "end" && port != WorkflowDefinition.ErrorPort
                && definition.Connects(execution.BlockId, WorkflowDefinition.ErrorPort))
            {
                var said = M($"Der Baustein hat den Port '{port}' gewählt, der keine Verbindung hat.", $"The block chose the port '{port}', which has no connection.").In(run.Language);
                output = JsonSerializer.SerializeToElement(new { summary = said, port, output }, WorkflowDefinition.Json);
                port = WorkflowDefinition.ErrorPort;
            }
            if (!definition.Connects(execution.BlockId, port) && type != "end")
            {
                // Elsa would end this branch without a word; a missing connection is a fault of the workflow. What the
                // block found is kept, and its summary goes with the reason: a command or check that failed says why.
                var summary = output.ValueKind == JsonValueKind.Object && output.TryGetProperty("summary", out var said) && said.ValueKind == JsonValueKind.String
                    ? " " + said.GetString() : "";
                row.Status = BlockStatus.Failed;
                row.Output = output.GetRawText();
                row.Reason = M($"Der Baustein hat den Port '{port}' gewählt, der keine Verbindung hat.{summary}", $"The block chose the port '{port}', which has no connection.{summary}").ToWire();
                row.EndedAt = DateTime.UtcNow;
                Record(db, run.Id, "failed", row.BlockId, row.Round, detail: row.Reason);
            }
            else
            {
                position = await ResumePosition(execution, definition, state.State, port);
                row.Status = BlockStatus.Done;
                row.Port = port;
                row.Output = output.GetRawText();
                row.Reason = null;
                row.Question = null;
                row.QuestionUrl = null;
                row.EndedAt = DateTime.UtcNow;
                state.State = position.State;
            }
            happened?.Invoke(db);
            // The output and the new state are saved together or not at all.
            var before = run.Status;
            started = Apply(db, run, definition, position, rows, await WaysOf(db, run), row.Status == BlockStatus.Done ? new BlockCause(execution.BlockId, port, execution.Round) : null);
            waits = Owns(run) && started.Any(next => definition.Block(next.BlockId).ManualDecision);
            if (run.Status == RunStatus.Finished) finishedRun = run;
            await db.SaveChangesAsync();
            changed?.Invoke(run.Connection, run.Id, run.Project);
            attention = Attention(run, definition, started, before);
            TookHold(run, worked, rows, attention);
        }
        finally { gate.Release(); }
        foreach (var next in started) Runner.Start(next);
        // The files a person is asked to decide on are kept, beside the run and without holding it up.
        if (waits) Background(async () => await Checkpoint(execution.RunId, "wait"));
        Tell(attention);
        if (finishedRun != null && OnFinished != null)
        {
            try { await OnFinished(finishedRun); }
            catch (Exception) { }
        }
        if (finishedRun != null) await StartNext(finishedRun.Project);
    }

    public async Task Failed(BlockExecution execution, Message reason, bool orError = true)
    {
        if (!execution.IsRoot || await IsScopedRun(execution.RunId))
        {
            await BlockInvocationGraph(execution, reason, orError);
            return;
        }
        if (orError)
        {
            await using var read = store.Open();
            if (await read.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == execution.RunId) is { } of
                && Definition(of).Connects(execution.BlockId, WorkflowDefinition.ErrorPort))
            {
                // The failure goes on through the error port; that it happened is kept with what it led to.
                await Completed(execution, WorkflowDefinition.ErrorPort, JsonSerializer.SerializeToElement(new { summary = reason.In(of.Language) }, WorkflowDefinition.Json),
                    db => Record(db, execution.RunId, "failed", execution.BlockId, execution.Round, detail: reason.ToWire()));
                return;
            }
        }
        List<(RunRow, string, Message)> attention = [];
        var gate = gates.GetOrAdd(execution.RunId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(execution.RunId);
            var rows = await db.FlatFlow(execution.RunId).Rounds.ToListAsync();
            var row = rows.SingleOrDefault(r => r.BlockId == execution.BlockId && r.Round == execution.Round);
            if (run == null || run.Status is RunStatus.Finished or RunStatus.Cancelled
                || row == null || !execution.Matches(row) || row.Status is BlockStatus.Done or BlockStatus.Cancelled) return;
            var worked = Working(rows);
            row.Status = BlockStatus.Failed;
            row.Reason = reason.ToWire();
            row.Question = null;
            row.QuestionUrl = null;
            row.EndedAt = DateTime.UtcNow;
            Record(db, run.Id, "failed", row.BlockId, row.Round, detail: row.Reason);
            var before = run.Status;
            SetStatus(run, rows, false, null);
            await db.SaveChangesAsync();
            changed?.Invoke(run.Connection, run.Id, run.Project);
            attention = Attention(run, Definition(run), [], before);
            TookHold(run, worked, rows, attention);
        }
        finally { gate.Release(); }
        Tell(attention);
    }

    // What a person is to hear of: each wait block that starts to wait, and a run that has just stopped on a failed
    // block. Once per change, after it is saved.
    private static List<(RunRow Run, string Block, Message Body)> Attention(RunRow run, WorkflowDefinition definition, List<BlockExecution> started, string before)
    {
        var told = started.Where(s => definition.Block(s.BlockId).ManualDecision)
            .Select(s => (run, s.BlockId, M("Wartet auf deine Entscheidung.", "Waits for your decision."))).ToList();
        if (before != RunStatus.Blocked && run.Status == RunStatus.Blocked && run.Error is { } error)
        {
            var said = Message.FromWire(error);
            told.Add((run, "", M("Angehalten: " + said.De, "Stopped: " + said.En)));
        }
        // A run that ended as failed is a problem as one that stopped.
        if (before != RunStatus.Finished && run.Status == RunStatus.Finished && run.Outcome == "failed")
            told.Add((run, "", M("Beendet als gescheitert.", "Ended as failed.")));
        return told;
    }

    private void Tell(List<(RunRow Run, string Block, Message Body)> attention)
    {
        foreach (var (run, block, body) in attention)
        {
            try { OnAttention?.Invoke(run, block, body); }
            catch (Exception) { }
        }
    }

    // Changes the row of a block that has not ended, and what the change means for its run.
    private Task Change(BlockExecution execution, Action<RunRow, BlockRow> change) =>
        Change(execution, (_, run, row) => change(run, row));

    private async Task Change(BlockExecution execution, Action<FactoryDb, RunRow, BlockRow> change)
    {
        var gate = gates.GetOrAdd(execution.RunId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(execution.RunId);
            var row = await db.RoundsIn(execution.RunId, execution.InvocationId)
                .SingleOrDefaultAsync(b => b.BlockId == execution.BlockId && b.Round == execution.Round);
            if (run == null || run.Status is RunStatus.Finished or RunStatus.Cancelled || row == null || !execution.Matches(row)
                || row.Status is BlockStatus.Done or BlockStatus.Failed or BlockStatus.Cancelled) return;
            if (!execution.IsRoot && (!FrozenInvocations(Definition(run)) ||
                await ActiveInvocation(db, execution.RunId, execution.InvocationId) == null)) return;
            change(db, run, row);
            if (await db.SaveChangesAsync() > 0) changed?.Invoke(run.Connection, run.Id, run.Project);
        }
        finally { gate.Release(); }
    }

    public async Task Session(BlockExecution execution, AgentSession session)
    {
        var made = false;
        await Change(execution, (run, row) =>
        {
            row.Session = session.Session;
            if (run.Worktree != null || run.WorktreeOwner != session.Id || string.IsNullOrEmpty(session.Worktree)) return;
            run.Worktree = session.Worktree;
            made = true;
        });
        // The branch the worktree was made with, read once now: a clean-up deletes that branch and no other.
        if (made && await Git.BranchOf(session.Worktree!) is { } branch)
        {
            await using var db = store.Open();
            if (await db.Runs.FindAsync(execution.RunId) is { } run && run.Worktree == session.Worktree)
            {
                run.WorktreeBranch = branch;
                await db.SaveChangesAsync();
            }
        }
    }

    public Task Asking(BlockExecution execution, string? question, Message? hint, string? questionUrl = null, bool card = false) => Change(execution, (_, row) =>
    {
        row.Status = question == null ? BlockStatus.Running : BlockStatus.Asking;
        row.Question = question;
        row.QuestionUrl = question == null ? null : questionUrl;
        row.Reason = hint?.ToWire();
        if (question == null) return;
        // A question that is told again, such as after a restart, is still the open one; a new one comes after the answered ones.
        var dialog = DialogOf(row);
        var asked = new DialogEntry(question, questionUrl, DateTime.UtcNow.ToString("O"), Card: card ? true : null);
        if (dialog.Count > 0 && dialog[^1].Answer == null) dialog[^1] = dialog[^1] with { Question = question, QuestionUrl = questionUrl ?? dialog[^1].QuestionUrl };
        else dialog.Add(asked);
        row.Dialog = JsonSerializer.Serialize(dialog, WorkflowDefinition.Json);
    });

    public async Task Answered(BlockExecution execution, string answer, string answeredIn)
    {
        string? reservation = null;
        await Change(execution, (_, row) =>
        {
            var dialog = DialogOf(row);
            if (dialog.Count == 0 || dialog[^1].Answer != null) return;
            if (!execution.IsRoot && answeredIn == "canvas") reservation = AnswerFingerprint(row);
            dialog[^1] = dialog[^1] with { Answer = answer, AnsweredIn = answeredIn, AnsweredAt = DateTime.UtcNow.ToString("O") };
            row.Dialog = JsonSerializer.Serialize(dialog, WorkflowDefinition.Json);
        });
        if (reservation != null) await ObserveInvocationAnswer(execution, reservation, answer);
    }

    public async Task Brief(BlockExecution execution, string brief)
    {
        await Change(execution, (_, row) => row.Brief = brief);
        if (!execution.IsRoot || await IsScopedRun(execution.RunId)) Background(async () => await Checkpoint(execution.RunId, "wait"));
    }

    public Task Usage(BlockExecution execution, string session, string? turn, SessionUsage? usage, long promptChars, IReadOnlyDictionary<string, SessionUsage>? subSessions = null) => Change(execution, (db, _, row) =>
    {
        var so = row.Usage == null ? new BlockUsage(0, [], 0, 0, 0, 0, null, null, 0, 0, 0) : JsonSerializer.Deserialize<BlockUsage>(row.Usage, WorkflowDefinition.Json)!;
        // After a restart of the service the last turn of a session is reported again: it was counted.
        var last = session + "/" + turn;
        if (last == so.LastTurn) return;
        var sessions = new Dictionary<string, SessionUsage>(so.Sessions ?? []);
        var counted = db.RoundsIn(execution.RunId, execution.InvocationId).Where(b => b.BlockId == execution.BlockId && b.Usage != null)
            .OrderByDescending(b => b.Id).Select(b => b.Usage!).AsEnumerable()
            .Select(kept => JsonSerializer.Deserialize<BlockUsage>(kept, WorkflowDefinition.Json)!.Sessions).OfType<Dictionary<string, SessionUsage>>().ToList();
        // Each session counts for itself, so that one that was deleted since takes nothing from the others.
        SessionUsage Added(string id, SessionUsage soFar)
        {
            if (soFar.Cost is { } reported && !double.IsFinite(reported)) soFar = soFar with { Cost = null };
            var before = counted.Select(round => round.GetValueOrDefault(id)).FirstOrDefault(known => known != null);
            if (soFar != before) sessions[id] = soFar;
            return soFar.Since(before);
        }
        var own = usage == null ? null : Added(session, usage);
        SessionUsage[] added = [.. own == null ? [] : new[] { own }, .. (subSessions ?? new Dictionary<string, SessionUsage>()).Select(sub => Added(sub.Key, sub.Value))];
        string[] models = [.. so.Models.Concat(added.Select(a => a.Model).OfType<string>().Where(model => model.Length > 0)).Distinct()];
        var costs = InvocationMeasurements.Costs([so]);
        foreach (var part in added)
            if (part.Cost is { } cost && InvocationMeasurements.CostUnit(part.CostUnit) is { } unit && costs.GetValueOrDefault(unit) + cost is var total && double.IsFinite(total))
                costs[unit] = total;
        row.Usage = JsonSerializer.Serialize(new BlockUsage(so.Turns + Math.Max(1, own?.Turns ?? 1), models, so.InputTokens + added.Sum(a => a.InputTokens), so.OutputTokens + added.Sum(a => a.OutputTokens),
            so.CachedInputTokens + added.Sum(a => a.CachedInputTokens), so.ReasoningTokens + added.Sum(a => a.ReasoningTokens),
            costs.Count == 1 ? costs.Values.Single() : null, costs.Count == 1 ? costs.Keys.Single() : null,
            so.ToolCalls + added.Sum(a => a.ToolCalls), so.DurationMs + (own?.DurationMs ?? 0), so.PromptChars + promptChars, last,
            costs.Count > 1 ? costs : null, sessions), WorkflowDefinition.Json);
    });

    private static List<DialogEntry> DialogOf(BlockRow row) =>
        row.Dialog == null ? [] : JsonSerializer.Deserialize<List<DialogEntry>>(row.Dialog, WorkflowDefinition.Json) ?? [];

    public Task Note(BlockExecution execution, Message? note) => Change(execution, (_, row) => row.Reason = note?.ToWire());

    private static readonly string WaitsForCodeAlta = M("Wartet auf das CodeAlta, das den Lauf gestartet hat: Es ist nicht mit dem Factory-Service verbunden. Der Baustein geht weiter, sobald es das ist.",
        "Waits for the CodeAlta that started the run: it is not connected to the Factory service. The block goes on when it is.").ToWire();

    // Whether that CodeAlta is there is read as the remark is written: two calls that pass each other leave what is true.
    public Task CodeAlta(BlockExecution execution) => Change(execution, (run, row) =>
    {
        if (connected?.Invoke(run.Connection) == false && row.Status != BlockStatus.Waiting) row.Reason ??= WaitsForCodeAlta;
        else if (row.Reason == WaitsForCodeAlta) row.Reason = null;
    });

    public async Task Source(string runId, RunSource source)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            if (await db.Runs.FindAsync(runId) is not { } run) return;
            run.Source = JsonSerializer.Serialize(source, WorkflowDefinition.Json);
            if (await db.SaveChangesAsync() > 0) changed?.Invoke(run.Connection, run.Id, run.Project);
        }
        finally { gate.Release(); }
    }

    // The worktree of a further repository of a run is claimed in its row as that of the run is in the run.
    private static async Task<RunRepoRow> RepoRow(FactoryDb db, string runId, string repo, CancellationToken cancellation = default) =>
        await db.RunRepos.SingleOrDefaultAsync(r => r.RunId == runId && r.Name == repo, cancellation)
        ?? throw new FactoryException(M($"Der Lauf hat kein Repository '{repo}'.", $"The run has no repository '{repo}'."));

    public async Task<string> Worktree(string runId, string request, CancellationToken cancellation, string? repo = null)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        while (true)
        {
            await gate.WaitAsync(cancellation);
            try
            {
                await using var db = store.Open();
                var run = await db.Runs.FindAsync([runId], cancellation) ?? throw NoRun(runId);
                cancellation.ThrowIfCancellationRequested();
                var definition = Definition(run);
                if (FrozenInvocations(definition) && !IsOpen(run)) throw DecisionNoLongerOpen();
                string? worktree, owner;
                if (repo == null)
                {
                    if (definition.Worktree != true) return "";
                    if (run.Worktree == null && run.WorktreeOwner == null) run.WorktreeOwner = request;
                    (worktree, owner) = (run.Worktree, run.WorktreeOwner);
                }
                else
                {
                    var row = await RepoRow(db, runId, repo, cancellation);
                    if (row.Worktree == null && row.WorktreeOwner == null) row.WorktreeOwner = request;
                    (worktree, owner) = (row.Worktree, row.WorktreeOwner);
                }
                if (worktree != null) return worktree;
                await db.SaveChangesAsync(cancellation);
                if (owner == request) return "new";
            }
            finally { gate.Release(); }
            await Task.Delay(200, cancellation);
        }
    }

    public async Task ReleaseWorktree(string runId, string request, string? repo = null)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            if (repo == null)
            {
                var run = await db.Runs.FindAsync(runId);
                if (run == null || run.Worktree != null || run.WorktreeOwner != request) return;
                run.WorktreeOwner = null;
            }
            else
            {
                var row = await db.RunRepos.SingleOrDefaultAsync(r => r.RunId == runId && r.Name == repo);
                if (row == null || row.Worktree != null || row.WorktreeOwner != request) return;
                row.WorktreeOwner = null;
            }
            await db.SaveChangesAsync();
        }
        finally { gate.Release(); }
    }

    public async Task WorktreeMade(string runId, string request, string path, string branch, string? repo = null)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(runId);
            if (run == null) return;
            if (repo == null)
            {
                if (run.Worktree != null || run.WorktreeOwner != request) return;
                (run.Worktree, run.WorktreeBranch) = (path, branch);
            }
            else
            {
                var row = await db.RunRepos.SingleOrDefaultAsync(r => r.RunId == runId && r.Name == repo);
                if (row == null || row.Worktree != null || row.WorktreeOwner != request) return;
                (row.Worktree, row.WorktreeBranch) = (path, branch);
            }
            await db.SaveChangesAsync();
            changed?.Invoke(run.Connection, run.Id, run.Project);
        }
        finally { gate.Release(); }
    }

    // Every decision takes the same path through the flow and records the actor with the note.
    public Task Decision(BlockExecution execution, string port, string? note, RunOrigin? by) =>
        Decision(execution, port, note, by, requireWaiting: false);

    private Task Decision(BlockExecution execution, string port, string? note, RunOrigin? by, bool requireWaiting) =>
        Completed(execution, port, JsonSerializer.SerializeToElement(new { port, note, by }, WorkflowDefinition.Json),
            db => Record(db, execution.RunId, "decide", execution.BlockId, execution.Round, by, port, execution.InvocationId), requireWaiting);

    private static FactoryException DecisionNoLongerOpen() =>
        new(M("Diese Runde wartet nicht mehr auf eine Entscheidung. Den Lauf neu laden.",
            "This round is no longer waiting for a decision. Load the run again."));

    // Keep the reason with the event too: completing the manual decision clears the block's reason.
    public async Task Escalate(BlockExecution execution, Message reason)
    {
        RunRow? waiting = null;
        await Change(execution, (db, run, row) =>
        {
            if (row.Status != BlockStatus.Running) return;
            waiting = run;
            row.Status = BlockStatus.Waiting;
            row.Reason = reason.ToWire();
            Record(db, execution.RunId, "escalate", execution.BlockId, execution.Round,
                new RunOrigin("delegated", row.Session), reason.In(run.Language), execution.InvocationId);
        });
        if (waiting == null) return;
        if (Owns(waiting)) Background(async () => await Checkpoint(execution.RunId, "wait"));
        Tell(execution.IsRoot
            ? [(waiting, execution.BlockId, reason)]
            : [(waiting, "", M("Ein Subflow wartet auf deine Entscheidung.", "A subflow needs your decision."))]);
    }

    // round: the round the person decides on, as they saw it; null takes the round that waits longest.
    // by: who decides. A wait block is where a person decides: it takes no decision from the session of an agent, unless
    // it says that an agent may decide there (agentDecides).
    public async Task<RunInfo> Decide(string runId, string block, string port, string? note, int? round = null, RunOrigin? by = null)
    {
        BlockExecution execution;
        await using (var db = store.Open())
        {
            var run = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            if (Definition(run).Blocks.FirstOrDefault(b => b.Id == block) is { } wait && !Decides(wait, by))
                throw new FactoryException(M($"Bei '{block}' entscheidet eine Person: im Canvas der Factory oder mit `alta factory decide` in einem Terminal. Die Session eines Agenten entscheidet hier nicht, solange der Baustein es nicht erlaubt (agentDecides).",
                    $"A person decides at '{block}': in the Factory canvas, or with `alta factory decide` in a terminal. The session of an agent does not decide here unless the block allows it (agentDecides)."));
            var rounds = await db.FlatFlow(runId).Rounds.Where(b => b.BlockId == block && (round == null || b.Round == round)).ToListAsync();
            var row = rounds.Where(b => b.Status == BlockStatus.Waiting).MinBy(b => b.Round)
                ?? throw new FactoryException(HeldByPause(rounds, block) ?? (round == null
                    ? M($"'{block}' wartet nicht auf eine Entscheidung.", $"'{block}' does not wait for a decision.")
                    : M($"Runde {round + 1} von '{block}' wartet nicht mehr auf eine Entscheidung. Den Lauf neu laden.",
                        $"Round {round + 1} of '{block}' no longer waits for a decision. Load the run again.")));
            var ports = Definition(run).Block(block).Ports!;
            if (!ports.Contains(port)) throw new FactoryException(M($"'{block}' bietet {string.Join(", ", ports)}.", $"'{block}' offers {string.Join(", ", ports)}."));
            execution = BlockExecution.Of(row);
        }
        await Decision(execution, port, note, by, requireWaiting: true);
        // The summary has nothing more to say once the person decided.
        Runner.Stop(execution);
        return await Get(runId, true);
    }

    // Runs a block again that failed or was interrupted. Calls that have a result keep it, so that what a block did
    // before it failed, such as a comment it posted, is not done twice. fromStart: every call runs again, for a block that
    // would fail the same way with the results it recorded. A round its limit stopped (NotRun) goes round once more for a
    // person only (IsPerson), as a counter is reset by one: the session of an agent that lets itself past its limit one
    // round at a time would have none. A block that failed while it ran, or was interrupted, anyone retries, and it is
    // the round retried where the block also has one its limit stopped. round: the round to run again, as the one that
    // asked whose session is gone; null for the one chosen so.
    public async Task<RunInfo> Retry(string runId, string block, bool fromStart = false, RunOrigin? by = null, int? round = null)
    {
        BlockExecution execution;
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            async Task<RunRow> ActiveRun()
            {
                var current = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
                if (current.Status == RunStatus.Cancelled) throw new FactoryException(M("Der Lauf wurde abgebrochen.", "The run was cancelled."));
                if (current.Status == RunStatus.Finished) throw new FactoryException(M("Der Lauf ist schon beendet.", "The run has ended already."));
                return current;
            }
            var run = await ActiveRun();
            if (retrySnapshots.ContainsKey((runId, block)))
                throw new FactoryException(M("Die Wiederholung wird bereits geprüft.", "Retry is already checking the Git snapshot."));
            var local = db.FlatFlow(runId);
            var rows = await local.Rounds.ToListAsync();
            // A block that failed, or one that asks and whose session is gone, such as one a person deleted.
            var rounds = rows.Where(r => r.BlockId == block && (round == null || r.Round == round)).ToList();
            var row = rounds.Where(r => r.Status == BlockStatus.Failed).OrderBy(r => r.NotRun).ThenBy(r => r.Round).FirstOrDefault()
                ?? rounds.Where(r => r.Status == BlockStatus.Asking).MaxBy(r => r.Round)
                ?? throw new FactoryException(HeldByPause(rounds, block) ?? M($"'{block}' ist nicht gescheitert.", $"'{block}' has not failed."));
            var asking = row.Status == BlockStatus.Asking;
            var definition = Definition(run);
            if (row.NotRun && !IsPerson(by)) throw new FactoryException(RetryByPerson(runId, block, definition));
            execution = BlockExecution.Of(row);
            var prefix = execution.Key + "/";
            // Only the calls that did not succeed run again: the one that was cut off or failed, and a command that ended
            // with an error. A block that asked starts anew in a new session.
            var roundCalls = local.Calls.Where(c => c.Key.StartsWith(prefix));
            var calls = await roundCalls.ToListAsync();
            if (calls.Any(MergeModule.BlocksAnotherMerge)) throw MergeModule.EarlierMerge();
            if (definition.Block(block).Type == "flow" &&
                (!FrozenInvocations(definition) || !await IsUnstartedInvocationRound(db, row)))
                throw new FactoryException(M("Den fehlgeschlagenen Aufruf direkt zum Wiederholen wählen.", "Select the failed invocation directly to retry it."));
            if (definition.Block(block).Type == "merge" && calls.Any(MergeModule.IsMergeIntent)) fromStart = true;
            // A retry can follow a manual edit. A previous success is reusable only for the same files.
            if (!fromStart && definition.Block(block) is { Type: "checks" } checks && calls.Any(Succeeded))
            {
                var directory = checks.Repo == null ? run.Worktree ?? run.ProjectDirectory
                    : (await RepoRow(db, runId, checks.Repo)).Worktree;
                if (directory == null) fromStart = true;
                else
                {
                    using var stop = new CancellationTokenSource();
                    retrySnapshots[(runId, block)] = stop;
                    CheckedRevision? current;
                    gate.Release();
                    try { current = await Git.Snapshot(directory, stop.Token, checks.TimeLimit); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                        throw new FactoryException(M("Der Lauf wurde abgebrochen.", "The run was cancelled."));
                    }
                    finally
                    {
                        await gate.WaitAsync();
                        retrySnapshots.TryRemove((runId, block), out _);
                    }

                    // Parallel branches may have advanced. Use fresh rows for SetStatus and never restart a cancelled run.
                    var failedId = row.Id;
                    db.ChangeTracker.Clear();
                    run = await ActiveRun();
                    rows = await local.Rounds.ToListAsync();
                    row = rows.SingleOrDefault(r => r.Id == failedId && r.Status == BlockStatus.Failed)
                        ?? throw new FactoryException(M($"'{block}' ist nicht gescheitert.", $"'{block}' has not failed."));
                    calls = await roundCalls.ToListAsync();
                    fromStart = current == null || calls.Where(Succeeded).Any(c => !SameRevision(c, current));
                }
            }
            db.Calls.RemoveRange(fromStart || asking ? calls : calls.Where(c => !Succeeded(c)));
            // What the retry clears of the block stays as an event: why it had failed, and when that attempt ran.
            Record(db, runId, "retry", block, row.Round, by, JsonSerializer.Serialize(new
            {
                reason = row.Reason == null ? null : Message.FromWire(row.Reason).En, was = row.Status, row.StartedAt, row.EndedAt, fromStart, roundLimit = row.NotRun
            }, WorkflowDefinition.Json));
            row.Status = Idle(definition, block);
            row.StartedAt = DateTime.UtcNow;
            row.EndedAt = null;
            row.NotRun = false;
            row.Reason = null;
            row.Question = null;
            row.QuestionUrl = null;
            if (asking) Runner.Stop(execution);
            if (FrozenInvocations(definition)) await RefreshInvocationStatus(db, run);
            else SetStatus(run, rows, false, null);
            await db.SaveChangesAsync();
            changed?.Invoke(run.Connection, run.Id, run.Project);
        }
        finally { gate.Release(); }
        Runner.Start(execution);
        return await Get(runId, true);
    }

    private static bool SameRevision(CallRow call, CheckedRevision current)
    {
        using var result = JsonDocument.Parse(call.Result!);
        return CheckedRevision.From(result.RootElement) == current;
    }

    // A call that a retry keeps: one with a result, and for a command one that ended with 0.
    private static bool Succeeded(CallRow call)
    {
        if (call.Result == null) return false;
        if (call.Name != "cli.run") return true;
        using var result = JsonDocument.Parse(call.Result);
        return result.RootElement.ValueKind == JsonValueKind.Object && result.RootElement.TryGetProperty("exitCode", out var code)
            && code.ValueKind == JsonValueKind.Number && code.GetInt32() == 0;
    }

    // A person ends a run that is on its way: what works is stopped, and nothing more starts, also not what a pause held.
    // The sessions of its agents and its worktree stay as they are. The pause of a person ends with the cancel of a
    // person; cancelled by anyone else, the run keeps it, and only a person continues it (NotContinued).
    // note: why, for whoever reads the record of the run later; by: who cancels.
    public Task<RunInfo> Cancel(string runId, string? note = null, RunOrigin? by = null) =>
        StopRun(runId, note, by, null);

    public Task<RunInfo> Restart(string runId, WorkflowDefinition definition, StartRunRequest replacement, string connection)
    {
        WorkflowFormatsPolicy.RequireStartable(definition);
        return StopRun(runId, null, replacement.Origin, (definition, replacement, connection));
    }

    private async Task<RunInfo> StopRun(string runId, string? note, RunOrigin? by,
        (WorkflowDefinition Definition, StartRunRequest Request, string Connection)? restart)
    {
        await PrepareRecovery();
        string project;
        bool scoped;
        RunRow? queuedSuccessor = null;
        List<RunRepoRow> successorRepos = [];
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            if (run.Status is RunStatus.Finished or RunStatus.Cancelled)
                throw new FactoryException(M("Der Lauf ist schon beendet.", "The run has ended already."));
            if (restart != null && PausedByPerson(run) && !IsPerson(by))
                throw new FactoryException(M("Nur eine Person startet einen von einer Person pausierten Lauf neu.",
                    "Only a person can restart a run paused by a person."));
            project = run.Project;
            scoped = HasInvocationGraph(Definition(run)) || await db.Invocations.AnyAsync(i => i.RunId == runId) ||
                await HasUncertainMerge(db.Calls.Where(c => c.RunId == runId));
            if (restart?.Request is { } replacement && (replacement.RestartOf != runId || replacement.Project != project ||
                replacement.Workflow != run.Workflow || SourceKeyOf(replacement.Source) != run.SourceKey ||
                replacement.Source?.Id != SourceOf(run)?.Id))
                throw new FactoryException(M("Der Neustart gehört nicht zu diesem Lauf.", "The restart does not belong to this run."));
            if (scoped && restart is { } planned)
            {
                var request = planned.Request;
                var definition = planned.Definition;
                var key = request.ConcurrencyKey ?? definition.ConcurrencyKey;
                if (WorkflowDefinition.ConcurrencyKeyError(key) is { } keyError) throw new FactoryException(keyError);
                if (string.IsNullOrWhiteSpace(request.Task) || definition.Sources is { Length: > 0 } sources
                    && !sources.Contains(request.Source?.Kind ?? "text"))
                    throw new FactoryException(M("Auftrag oder Quelle passen nicht zum Neustart.", "The task or source is not valid for the restart."));
                var inputs = definition.InputsOf(request.Inputs);
                var folders = await RepoFolders(request.ProjectDirectory, definition.ReposOf(request.Repos));
                var id = Guid.NewGuid().ToString("N")[..12];
                queuedSuccessor = NewRun(id, definition, request, planned.Connection, request.Language == "de" ? "de" : "en",
                    ConcurrencyKeyOf(key, run.SourceKey), run.SourceKey,
                    string.IsNullOrWhiteSpace(request.TargetBranch) ? null : request.TargetBranch.Trim(), null,
                    inputs.Count == 0 ? null : JsonSerializer.Serialize(inputs, WorkflowDefinition.Json));
                queuedSuccessor.Status = RunStatus.Queued;
                successorRepos.AddRange((definition.Repos ?? []).Select(repo => new RunRepoRow
                    { RunId = id, Name = repo.Name, Directory = folders[repo.Name], TargetBranch = repo.Branch?.Trim() }));
            }
            var now = DateTime.UtcNow;
            foreach (var row in await db.FlatFlow(runId).Rounds.Where(b => b.Status != BlockStatus.Done && b.Status != BlockStatus.Failed).ToListAsync())
                CancelRound(row, now);
            run.Status = RunStatus.Cancelled;
            run.Cancellation = "pending";
            run.ScopedStop = scoped;
            run.EndedAt = now;
            if (scoped) await MarkRootInvocationsStopping(db, runId, dispatchedInvocations.ContainsKey(runId));
            if (!PausedByPerson(run) || IsPerson(by)) run.Pause = null;
            Record(db, runId, "cancel", by: by, detail: string.IsNullOrWhiteSpace(note) ? null : note.Trim(), restart: restart != null);
            rootStopsInFlight.TryAdd(runId, 0);
            try { await db.SaveChangesAsync(); }
            catch { rootStopsInFlight.TryRemove(runId, out _); throw; }
            foreach (var (key, snapshot) in retrySnapshots)
                if (key.Run == runId) snapshot.Cancel();
            changed?.Invoke(run.Connection, run.Id, run.Project);
        }
        finally { gate.Release(); }
        if (scoped) CloseRunDeadlines(runId);
        // A cancelled row stops further blocks. It does not yet prove the current ones have stopped.
        var state = "uncertain";
        RunInfo? successor = null;
        try
        {
            var stopped = Runner.Stop(runId);
            stopping[runId] = stopped;
            var drained = false;
            try
            {
                await stopped.WaitAsync(StopWait);
                // Stopping the watch of an agent is not stopping its session. An interrupted or
                // otherwise unanswered call may still be working outside the service.
                await using var db = store.Open();
                drained = !await db.Calls.AnyAsync(c => c.RunId == runId && c.EndedAt == null)
                    && (!scoped || !await HasUncertainMerge(db.Calls.Where(c => c.RunId == runId)))
                    && !await db.Invocations.AnyAsync(i => i.RunId == runId && i.StopState == StopUncertain)
                    && (!scoped || !await db.Events.AnyAsync(e => e.RunId == runId && e.Kind == ManualScopeStopEvent));
            }
            catch (TimeoutException) { }
            finally { stopping.TryRemove(runId, out _); }

            if (!scoped) await StartNext(project);
            if (!scoped && restart is { } next) successor = await Start(next.Definition, next.Request, next.Connection);
            if (drained) state = successor != null || queuedSuccessor != null ? "restarted" : "confirmed";
        }
        finally
        {
            try
            {
                await using var db = store.Open();
                if (await db.Runs.FindAsync(runId) is { } run)
                {
                    run.Cancellation = state;
                    run.RestartedBy = state == "restarted" ? (queuedSuccessor?.Id ?? successor?.Id) : null;
                    var pending = await db.Invocations.Where(i => i.RunId == runId && i.StopState == StopPending).ToListAsync();
                    SetScopeStop(pending, confirmed: state is "confirmed" or "restarted");
                    if (state == "restarted" && queuedSuccessor != null)
                    {
                        // Publish the link with the queued root in the same commit, never a transient cancelled
                        // outcome that lets the worker settle before it can follow its replacement.
                        db.Runs.Add(queuedSuccessor);
                        db.RunRepos.AddRange(successorRepos);
                        Record(db, queuedSuccessor.Id, "restart", by: by, detail: runId);
                    }
                    await db.SaveChangesAsync();
                    changed?.Invoke(run.Connection, run.Id, run.Project);
                }
            }
            finally { rootStopsInFlight.TryRemove(runId, out _); }
        }
        if (scoped)
        {
            WakeLockWaiters();
            if (state is "confirmed" or "restarted") await StartNext(project);
        }
        if (state == "restarted" && queuedSuccessor != null) return await Get(queuedSuccessor.Id, true);
        if (scoped && restart != null)
            throw new FactoryException(M("Das Arbeitsende des alten Laufs ist nicht bestätigt. Kein Ersatzlauf wurde gestartet.",
                "The old run's work has not been confirmed stopped. No replacement was started."));
        return successor ?? await Get(runId, true);
    }

    // Ends a round that has not ended, as the run it belongs to ends: one a pause held never ran.
    private static void CancelRound(BlockRow row, DateTime now)
    {
        if (row.Status == BlockStatus.Paused) row.NeverBegan = true;
        row.Status = BlockStatus.Cancelled;
        row.Question = null;
        row.QuestionUrl = null;
        row.EndedAt = now;
    }

    // Whether a run has a worktree of its own: its own, or one of its further repositories. A run that was continued
    // has only those of its further repositories it did not hand over: the others are the worktrees of the run that
    // took them over, as their rows say, whichever of the runs is still there.
    public async Task<bool> HasWorktree(RunRow run)
    {
        if (Owns(run)) return true;
        await using var db = store.Open();
        return await db.RunRepos.AnyAsync(r => r.RunId == run.Id && r.Worktree != null && r.HandedTo == null);
    }

    // Removes the git worktrees of a finished or cancelled run, its own and those of its further repositories, each only
    // when clean, with the branch recorded for it, and clears the recorded paths of those that went. One that git keeps
    // does not keep the others: what went is saved, and the message names each repository that kept its worktree.
    // A worktree the run handed over to the run that continued it is never removed (HasWorktree).
    public async Task<RunInfo> CleanupWorktree(string runId)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        var kept = new List<Message>();
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            if (run.Status is not (RunStatus.Finished or RunStatus.Cancelled))
                throw new FactoryException(M("Der Worktree kann erst nach Abschluss oder Abbruch entfernt werden.", "The worktree can only be removed once the run has finished or been cancelled."));
            await KeepUnconfirmedInvocationWork(db, run);
            var repos = await db.RunRepos.Where(r => r.RunId == runId && r.Worktree != null && r.HandedTo == null).OrderBy(r => r.Name).ToListAsync();
            if (!Owns(run) && repos.Count == 0)
                throw run.ContinuedBy != null ? NotOwner(run) : new FactoryException(M("Dieser Lauf hat keinen Worktree.", "This run has no worktree."));
            if (Owns(run))
            {
                try
                {
                    await Git.RemoveWorktree(run.ProjectDirectory, run.Worktree!, run.TargetBranch, run.WorktreeBranch);
                    // The claim of who makes a worktree goes with it, so that a run that has the row later makes a new one.
                    (run.Worktree, run.WorktreeOwner) = (null, null);
                }
                // Without further repositories the reason is git's alone, as it always was.
                catch (Exception error) when (error is not OperationCanceledException && repos.Count > 0)
                {
                    var reason = TextOf(error);
                    kept.Add(M($"Der Worktree des Laufs bleibt: {reason.De}", $"The worktree of the run stays: {reason.En}"));
                }
            }
            foreach (var repo in repos)
            {
                try
                {
                    await Git.RemoveWorktree(repo.Directory, repo.Worktree!, repo.TargetBranch, repo.WorktreeBranch);
                    (repo.Worktree, repo.WorktreeOwner) = (null, null);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    var reason = TextOf(error);
                    kept.Add(M($"Der Worktree des Repositorys '{repo.Name}' bleibt: {reason.De}", $"The worktree of the repository '{repo.Name}' stays: {reason.En}"));
                }
            }
            await db.SaveChangesAsync();
            changed?.Invoke(run.Connection, run.Id, run.Project);
        }
        finally { gate.Release(); }
        if (kept.Count > 0) throw new FactoryException(new(string.Join("\n", kept.Select(k => k.De)), string.Join("\n", kept.Select(k => k.En))));
        return await Get(runId, true);
    }

    // How the result of a run was judged afterwards, by a person or by a workflow that looks at what became of it.
    public async Task<RunInfo> SetVerdict(string runId, string verdict, string? note = null, RunOrigin? by = null)
    {
        if (!RunVerdict.Values.Contains(verdict))
            throw new FactoryException(M($"Ein Urteil ist {string.Join(", ", RunVerdict.Values)}.", $"A verdict is {string.Join(", ", RunVerdict.Values)}."));
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            run.Verdict = JsonSerializer.Serialize(new RunVerdict(verdict, string.IsNullOrWhiteSpace(note) ? null : note.Trim(), by, DateTime.UtcNow.ToString("O")), WorkflowDefinition.Json);
            Record(db, runId, "verdict", by: by, detail: verdict);
            await db.SaveChangesAsync();
            changed?.Invoke(run.Connection, run.Id, run.Project);
        }
        finally { gate.Release(); }
        return await Get(runId, true);
    }

    // The counts of the runs of a project (Stats.cs), from the runs that are kept and from the facts of those a
    // clean-up removed.
    public async Task<string> Stats(string project, string? workflow = null, int days = 0, string? group = null, string? from = null, string? to = null, string? run = null)
    {
        var between = Service.Stats.Between(from, to);
        await using var db = store.Open();
        // One snapshot of the database: a clean-up that removes a run meanwhile moves it from the runs to the facts, and
        // it must be counted once, in one of them.
        await using var snapshot = await db.Database.BeginTransactionAsync();
        var runs = await db.Runs.AsNoTracking().Where(r => r.Project == project).ToListAsync();
        var ids = runs.Select(r => r.Id).ToHashSet();
        var blocks = (await db.Blocks.AsNoTracking().Where(b => ids.Contains(b.RunId)).ToListAsync()).ToLookup(b => b.RunId);
        var events = (await db.Events.AsNoTracking().Where(e => ids.Contains(e.RunId)).ToListAsync()).ToLookup(e => e.RunId);
        var invocations = (await db.Invocations.AsNoTracking().Where(i => ids.Contains(i.RunId)).ToListAsync()).ToLookup(i => i.RunId);
        var facts = runs.Select(run => Facts.Of(run, blocks[run.Id].ToList(), events[run.Id].ToList(), invocations[run.Id].ToArray())).ToList();
        // What the agents said the problem was, from the runs that are still kept; the facts of the others hold none.
        var said = runs.SelectMany(run => blocks[run.Id].Where(b => b.InvocationId == "")).Select(row => (Key: (row.RunId, row.BlockId, row.Round), Text: Facts.Problem(row.Output)))
            .Where(p => p.Text != null).ToDictionary(p => p.Key, p => p.Text!);
        foreach (var kept in await db.Facts.AsNoTracking().Where(f => f.Project == project).ToListAsync())
            if (!ids.Contains(kept.RunId) && JsonSerializer.Deserialize<RunFact>(kept.Facts, Facts.Json) is { } fact) facts.Add(fact);
        return Service.Stats.Of(facts, string.IsNullOrWhiteSpace(workflow) ? null : workflow.Trim(), days, DateTime.UtcNow, said, string.IsNullOrWhiteSpace(group) ? null : group.Trim(),
            between.From, between.To, string.IsNullOrWhiteSpace(run) ? null : run.Trim());
    }

    // Removes a finished or cancelled run and its recorded rows from the database. keepFacts: its facts stay (Facts.cs),
    // as when a clean-up removes a run that is past its days; a run a person deletes goes with them.
    public async Task DeleteRun(string runId, bool keepFacts = false)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(runId) ?? throw NoRun(runId);
            if (run.Status is not (RunStatus.Finished or RunStatus.Cancelled))
                throw new FactoryException(M("Ein laufender Lauf kann nicht gelöscht werden. Zuerst abbrechen.", "An active run cannot be deleted. Cancel it first."));
            await KeepUnconfirmedInvocationWork(db, run);
            var conn = run.Connection;
            var project = run.Project;
            var local = db.FlatFlow(runId);
            var blocks = await db.Blocks.Where(b => b.RunId == runId).ToListAsync();
            var events = await db.Events.Where(e => e.RunId == runId).ToListAsync();
            var invocations = await db.Invocations.Where(i => i.RunId == runId).ToArrayAsync();
            var known = await db.Facts.FindAsync(runId);
            if (known != null) db.Facts.Remove(known);
            if (keepFacts)
                db.Facts.Add(new FactRow
                {
                    RunId = runId, Project = project, Workflow = run.Workflow, CreatedAt = run.CreatedAt,
                    Facts = JsonSerializer.Serialize(Facts.Of(run, blocks, events, invocations), Facts.Json)
                });
            db.Calls.RemoveRange(await db.Calls.Where(c => c.RunId == runId).ToListAsync());
            db.Blocks.RemoveRange(blocks);
            db.Events.RemoveRange(events);
            db.Invocations.RemoveRange(invocations);
            await DropCheckpoints(db, run);
            db.RunRepos.RemoveRange(await db.RunRepos.Where(r => r.RunId == runId).ToListAsync());
            if (await local.LoadState() is { } state) db.States.Remove(state);
            db.Runs.Remove(run);
            await db.SaveChangesAsync();
            dispatchedInvocations.TryRemove(runId, out _);
            changed?.Invoke(conn, runId, project);
        }
        finally { gate.Release(); }
    }

    private readonly Lock recoveryGate = new();
    private Task? recovery;

    internal Task PrepareRecovery()
    {
        lock (recoveryGate)
        {
            // Share an in-flight attempt and keep a successful one. A failed attempt can
            // be retried by the next caller; the durable protection steps are idempotent.
            if (recovery == null || recovery.IsFaulted || recovery.IsCanceled) recovery = RestoreRunProtection();
            return recovery;
        }
    }

    private async Task RestoreRunProtection()
    {
        await SettleCheckpoints();
        List<FlowInvocationRow> deadlines;
        await using (var db = store.Open())
        {
            // The previous process cannot confirm a stop or a handover it did not finish.
            await db.Runs.Where(r => r.Cancellation == StopPending)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Cancellation, "uncertain"));
            var orphanStops = await db.Invocations.Where(i => i.StopState == StopPending).Select(i => i.RunId).Distinct().ToListAsync();
            foreach (var runId in orphanStops) await RecoverInvocationStops(db, runId);
            // Lock owners and waiters remain in SQLite. Restore deadlines for their saved attempts
            // before a start or a resumed dispatcher may try to acquire their resources.
            deadlines = await db.Invocations.AsNoTracking().Where(i => i.Deadline != null && i.Status == RunStatus.Running &&
                db.Runs.Any(r => r.Id == i.RunId && (r.Status == RunStatus.Running || r.Status == RunStatus.Blocked))).ToListAsync();
        }
        foreach (var attempt in deadlines.OrderBy(i => i.Deadline))
            if (DeadlinePassed(attempt)) await EnforceDeadline(attempt.RunId, attempt.Id);
            else ScheduleDeadline(attempt);
    }

    // After a start of the service: the work that was running goes on.
    public async Task ResumeAll()
    {
        await PrepareRecovery();
        await ResumeOpenBlocks();
        // A run that waited in line while the service was away starts now when its project has none on its way.
        List<string> lines;
        await using (var db = store.Open())
            lines = await db.Runs.Where(r => r.Status == RunStatus.Queued).Select(r => r.Project).Distinct().ToListAsync();
        foreach (var project in lines) await StartNext(project);
    }

    private async Task ResumeOpenBlocks()
    {
        List<BlockExecution> running = [];
        await using (var db = store.Open())
        {
            var resumable = (await db.Runs.AsNoTracking().Where(r => r.Status == RunStatus.Running || r.Status == RunStatus.Blocked).ToListAsync())
                .Select(r => (Run: r, Definition: Definition(r))).Where(x => CanDispatch(x.Run, x.Definition)).ToArray();
            var runs = resumable.Select(x => x.Run.Id).ToArray();
            var scoped = resumable.Where(x => FrozenInvocations(x.Definition)).Select(x => x.Run.Id).ToHashSet();
            var scopes = (await db.Invocations.AsNoTracking().Where(i => runs.Contains(i.RunId) && i.Status == RunStatus.Running)
                .ToListAsync()).ToDictionary(i => (i.RunId, i.Id));
            var rows = await db.Blocks.Where(b => runs.Contains(b.RunId) &&
                (b.Status == BlockStatus.Running || b.Status == BlockStatus.Asking || b.Status == BlockStatus.Waiting)).ToListAsync();
            foreach (var row in rows)
            {
                if (row.InvocationId.Length != 0 && (!scoped.Contains(row.RunId) || !InOpenScope(row.RunId, row.InvocationId))) continue;
                // A disconnection note belonged to the previous process. The watcher will set it again if needed.
                if (row.Reason == WaitsForCodeAlta) row.Reason = null;
                if (row.Status != BlockStatus.Waiting || row.Brief == null && row.Reason == null)
                    running.Add(BlockExecution.Of(row));
            }
            await db.SaveChangesAsync();
            foreach (var (run, definition) in resumable) OwnDispatch(run, definition);
            bool InOpenScope(string run, string id)
            {
                for (var depth = 0; depth < Subflows.Depth && scopes.TryGetValue((run, id), out var scope); depth++)
                {
                    if (scope.ParentId.Length == 0) return true;
                    id = scope.ParentId;
                }
                return false;
            }
        }
        foreach (var execution in running) Runner.Resume(execution);
    }

    public async Task<RunInfo> Get(string runId, bool includeOutputs)
    {
        await using var db = store.Open();
        // The run, its blocks and its events as they are at one moment: an event never shows without the round it belongs to.
        await using var snapshot = await db.Database.BeginTransactionAsync();
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId) ?? throw NoRun(runId);
        var definition = Definition(run);
        var shown = Shown(definition);
        var presentation = HasInvocationGraph(definition) ? await InvocationPresentation(db, run, definition) : null;
        var result = Describe(run, await db.FlatFlow(runId).Rounds.AsNoTracking().ToListAsync(), includeOutputs, shown,
            await db.RunRepos.AsNoTracking().Where(r => r.RunId == runId).ToListAsync(),
            await db.Events.AsNoTracking().Where(e => e.RunId == runId && e.InvocationId == "").OrderBy(e => e.Id).ToListAsync(), said: true,
            checkpoints: await db.Checkpoints.AsNoTracking().Where(c => c.RunId == runId).OrderBy(c => c.Number).ToListAsync(),
            measurements: presentation?.Measurements,
            engine: EngineTokens(run, (await db.States.AsNoTracking().SingleOrDefaultAsync(s => s.RunId == runId))?.State));
        return WithInvocationView(result, presentation);
    }

    // What a run on its way started with, to compare with its workflow now; null for a run that has ended.
    public async Task<(string Workflow, string ProjectDirectory, string Definition)?> StartedWith(string runId)
    {
        await using var db = store.Open();
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId) ?? throw NoRun(runId);
        return run.Status is RunStatus.Running or RunStatus.Blocked ? (run.Workflow, run.ProjectDirectory, run.Definition) : null;
    }

    public async Task<string?> GetBlockOutput(string runId, string block, int round)
    {
        await using var db = store.Open();
        return (await db.FlatFlow(runId).Round(block, round).AsNoTracking().SingleOrDefaultAsync())?.Output;
    }

    public async Task<RunInfo[]> List(string project)
    {
        await using var db = store.Open();
        await using var snapshot = await db.Database.BeginTransactionAsync();
        var runs = await db.Runs.AsNoTracking().Where(r => r.Project == project).OrderByDescending(r => r.CreatedAt).Take(50).ToListAsync();
        var ids = runs.Select(r => r.Id).ToList();
        var blocks = (await db.Blocks.AsNoTracking().Where(b => b.InvocationId == "" && ids.Contains(b.RunId)).ToListAsync()).ToLookup(b => b.RunId);
        var events = (await db.Events.AsNoTracking().Where(e => e.InvocationId == "" && ids.Contains(e.RunId)).OrderBy(e => e.Id).ToListAsync()).ToLookup(e => e.RunId);
        var repos = (await db.RunRepos.AsNoTracking().Where(r => ids.Contains(r.RunId)).ToListAsync()).ToLookup(r => r.RunId);
        // The engine is asked where tokens lie only for the runs that have any.
        var going = runs.Where(r => r.Status != RunStatus.Finished && r.ContinuedBy == null).Select(r => r.Id).ToList();
        var states = await db.States.AsNoTracking().Where(s => going.Contains(s.RunId)).ToDictionaryAsync(s => s.RunId, s => s.State);
        var scopes = (await db.Invocations.AsNoTracking().Where(i => ids.Contains(i.RunId)).ToListAsync()).ToLookup(i => i.RunId);
        var scopedIds = scopes.Select(g => g.Key).ToArray();
        var children = (await MeasuredRows(db.Blocks.AsNoTracking().Where(b => b.InvocationId != "" && scopedIds.Contains(b.RunId)))
            .ToListAsync()).ToLookup(b => b.RunId);
        var childEvents = (await MeasuredEvents(db.Events.AsNoTracking().Where(e => e.InvocationId != "" && scopedIds.Contains(e.RunId)))
            .ToListAsync()).ToLookup(e => e.RunId);
        return runs.Select(run =>
        {
            var rootBlocks = blocks[run.Id].ToList();
            var rootEvents = events[run.Id].ToList();
            var view = !scopes.Contains(run.Id) ? null : InvocationPresentation(run, Definition(run), scopes[run.Id].ToArray(),
                [.. rootBlocks, .. children[run.Id]], [.. rootEvents, .. childEvents[run.Id]]);
            var shown = Describe(run, rootBlocks, false, null, repos[run.Id].ToList(), rootEvents, measurements: view?.Measurements, engine: EngineTokens(run, states.GetValueOrDefault(run.Id)));
            return WithInvocationView(shown, view) with { Subflows = view == null ? null : SubflowsOf(Definition(run), scopes[run.Id].ToArray(), [.. rootBlocks, .. children[run.Id]], view) };
        }).ToArray();
    }

    internal static RunRepo[] RunReposOf(IEnumerable<RunRepoRow> rows) =>
        rows.OrderBy(r => r.Name, StringComparer.Ordinal).Select(r => new RunRepo(r.Name, r.Directory, r.TargetBranch, r.TargetCommit, r.Worktree, r.HandedTo)).ToArray();

    // The tokens the engine holds for a run that has tokens; null for one that has none, or whose state cannot be read.
    private EngineToken[]? EngineTokens(RunRow run, string? state) =>
        state == null || run.Status == RunStatus.Finished || run.ContinuedBy != null ? null : flow.Tokens(state);

    // said: with what the blocks said was wrong, read from their outputs. engine: the tokens the engine holds (EngineTokens).
    private static RunInfo Describe(RunRow run, List<BlockRow> blocks, bool outputs, string? definition, List<RunRepoRow> repos, List<EventRow> events, bool said = false,
        List<CheckpointRow>? checkpoints = null, InvocationMeasurements? measurements = null, EngineToken[]? engine = null)
    {
        // What led to each round the run ran, and whether work was sent back there, from one place: the facts of the run,
        // which are its own rounds by the order of their rows. They infer the cause of a round kept before causes were
        // recorded, and say which rounds came back as their prompts were told it (SentBackRounds).
        var fact = Facts.Of(run, blocks, events);
        var back = SentBackRounds(run, blocks, fact);
        var ran = blocks.Where(b => b.CarriedFrom == null).OrderBy(b => b.Id)
            .Select((b, index) => (b.Id, Fact: fact.Blocks[index])).ToDictionary(x => x.Id, x => (Back: back.Contains(x.Id),
                Cause: x.Fact is { CauseBlock: { } block, CausePort: { } port, CauseRound: { } round } ? new BlockCause(block, port, round, x.Fact.Crossed) : null));
        return Described(run, blocks, outputs, definition, repos, events, said, checkpoints, ran, engine, measurements);
    }

    private static RunInfo Described(RunRow run, List<BlockRow> blocks, bool outputs, string? definition, List<RunRepoRow> repos, List<EventRow> events, bool said,
        List<CheckpointRow>? checkpoints, Dictionary<long, (bool Back, BlockCause? Cause)> ran, EngineToken[]? engine, InvocationMeasurements? measurements) => new(run.Id, run.Workflow, run.Project, run.Status,
        run.Error == null ? null : Message.FromWire(run.Error),
        blocks.Where(b => b.Status != BlockStatus.Done).Select(b => b.BlockId).Distinct().Order().ToArray(),
        blocks.OrderBy(b => b.Id).Select(b =>
        {
            var info = DescribeBlock(b, outputs, said, measurements);
            var made = b.CarriedFrom == null ? null : MadeOf(b);
            return info with { Cause = ran.TryGetValue(b.Id, out var here) ? here.Cause : info.Cause, CarriedFrom = b.CarriedFrom,
                CarriedChanged = made?.Changed == true, CarriedUnconfirmed = made?.Unconfirmed == true, CarriedType = made?.Type,
                SentBack = here.Back, CarriedWas = made?.Was, NeverBegan = b.NeverBegan };
        }).ToArray(),
        run.CreatedAt.ToString("O"), run.Task, definition, SourceOf(run), run.Worktree, run.TargetBranch, run.TargetCommit, run.EndedAt?.ToString("O"), run.ConcurrencyKey, run.QuestionTag,
        run.Origin == null ? null : JsonSerializer.Deserialize<RunOrigin>(run.Origin, WorkflowDefinition.Json), run.Outcome, InputsOf(run), Repos: RunReposOf(repos),
        RestartOf: run.RestartOf, Verdict: run.Verdict == null ? null : JsonSerializer.Deserialize<RunVerdict>(run.Verdict, WorkflowDefinition.Json),
        Events: events.Select(DescribeEvent).ToArray(),
        Continues: run.Continues, ContinuedBy: run.ContinuedBy, Checkpoints: checkpoints?.Select(Describe).ToArray(),
        Cancellation: run.Cancellation, RestartedBy: run.RestartedBy,
        StopReviewPending: run.ScopedStop ? run.Status == RunStatus.Cancelled && run.Cancellation == StopUncertain && run.StopReviewedAt == null : null,
        InvocationMeasure: measurements == null ? null : measurements.ForRoot() with { Usage = null }, Walk: WalkOf(run),
        Tokens: TokensOf(run, blocks, ran.ToDictionary(r => r.Key, r => r.Value.Cause), engine), Returns: ReturnsOf(Definition(run), blocks, Ways.Of(run, events)),
        Pause: PauseOf(run, blocks));

    private static BlockInfo DescribeBlock(BlockRow b, bool outputs, bool said, InvocationMeasurements? measurements = null)
    {
        var (problem, fault, reasons) = said ? Facts.Said(b.Output) : default;
        var invocation = measurements?.ForCaller(b);
        return new(b.BlockId, b.Round, b.Status, b.Port, outputs ? b.Output : null,
            b.Reason == null ? null : Message.FromWire(b.Reason), b.Session, b.Question, b.StartedAt.ToString("O"), b.EndedAt?.ToString("O"), b.QuestionUrl,
            b.Dialog == null ? null : DialogOf(b).ToArray(), b.Brief, Facts.Cause(b),
            invocation?.Usage ?? (b.Usage == null ? null : JsonSerializer.Deserialize<BlockUsage>(b.Usage, WorkflowDefinition.Json)! with { Sessions = null }),
            b.NotRun, problem, fault, invocation == null ? null : invocation with { Usage = null }, Reasons: reasons);
    }

    private static RunEvent DescribeEvent(EventRow e) => new(e.At.ToString("O"), e.Kind, e.BlockId, e.Round,
        e.By == null ? null : JsonSerializer.Deserialize<RunOrigin>(e.By, WorkflowDefinition.Json), e.Detail,
        e.Restart ? true : null);

    // The rounds of a run that ran because work was sent back to them, by the id of their rows, as a prompt is told it:
    // those of the one rule of the limits and Insights (Stats.SentBack), the round at each entry whose open round in the
    // run before had been, as that run said it when this one continued it (RunWalk.SentBack), and the first round of each
    // block behind a connection a person put the token on that sends work back (RunWalk.Crossed).
    // fact: the facts of the run, of these rows.
    internal static HashSet<long> SentBackRounds(RunRow run, List<BlockRow> rows, RunFact fact)
    {
        var own = rows.Where(r => r.CarriedFrom == null).OrderBy(r => r.Id).ToList();
        var back = Service.Stats.SentBack(fact).ToHashSet(ReferenceEqualityComparer.Instance);
        var ids = own.Where((_, index) => back.Contains(fact.Blocks[index])).Select(r => r.Id).ToHashSet();
        var walk = WalkOf(run);
        foreach (var block in (walk?.SentBack ?? []).Concat((walk?.Crossed ?? []).Where(c => c.Back).Select(c => c.To)))
            if (own.FirstOrDefault(r => r.BlockId == block && !r.NotRun) is { } entry) ids.Add(entry.Id);
        return ids;
    }

    internal static RunWalk? WalkOf(RunRow run) => run.Walk == null ? null : JsonSerializer.Deserialize<RunWalk>(run.Walk, WorkflowDefinition.Json);

    internal static Dictionary<string, string> InputsOf(RunRow run) =>
        run.Inputs == null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(run.Inputs, WorkflowDefinition.Json) ?? [];

    internal static RunSource? SourceOf(RunRow run) =>
        run.Source == null ? null : JsonSerializer.Deserialize<RunSource>(run.Source, WorkflowDefinition.Json);

    // What a finished run did, from what is saved of it: its source and base, and for every block its latest result.
    public async Task<RunReport> Report(string runId)
    {
        await using var db = store.Open();
        await using var snapshot = await db.Database.BeginTransactionAsync();
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId) ?? throw NoRun(runId);
        if (run.Status != RunStatus.Finished)
            throw new FactoryException(M("Den Abschlussbericht gibt es, wenn der Lauf beendet ist.", "The completion report is there once the run has finished."));
        var rows = await db.FlatFlow(runId).Rounds.AsNoTracking().Where(b => b.Status == BlockStatus.Done).OrderBy(b => b.Id).ToListAsync();
        var definition = Definition(run);
        var presentation = HasInvocationGraph(definition) ? await InvocationPresentation(db, run, definition) : null;
        return CompletionReport.Of(run, definition, rows.GroupBy(b => b.BlockId).Select(g => g.Last()).OrderBy(b => b.Id).ToList(),
            RunReposOf(await db.RunRepos.AsNoTracking().Where(r => r.RunId == runId).ToListAsync()),
            invocation: presentation == null ? null : presentation.Measurements.ForCaller);
    }
}
