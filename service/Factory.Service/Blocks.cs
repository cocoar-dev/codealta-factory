using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cocoar.JsEval.Engine;
using Cocoar.JsEval.TypeScript;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// A call was started before the service ended and has no result. It is not repeated without a person.
public sealed class InterruptedException(Message text) : Exception(text.En), IHasText
{
    public Message Text { get; } = text;
}

// A call a module makes for a block. Key is its place in the block (run/block/round/number). Id also says
// which attempt it is: it stays the same when the service restarts, and is new after a retry of the block.
public sealed record Call(string Key, string Id);

// What a block works with: its run, the outputs so far, and the record of the calls its modules make.
// The block whose port led here last, with what it gave: why a block runs, and in a later round why it runs again.
// CarriedFrom: the run it was given in, when the run carried it over from the run it continues. Type: what the block
// was when it gave it.
public sealed record BlockTrigger(string Block, string Port, int Round, string Output, string? CarriedFrom = null, string? Type = null);

// A token put behind Block by Port when the run, or the run it continues, began, which came to this round: by a person,
// or by Who as a kind of origin when another put it there. Output: what Block gave by that port, as the run carries it,
// and null when its result took another, or it has none; CarriedFrom and Type as of a trigger.
// Back: that connection sends work back, so that what Block gave is the work to do now.
public sealed record BlockCrossing(string Block, string Port, string? Output, string? CarriedFrom, string? Type, string? Who, bool Back);

// The latest result of a block that is done, as an agent reads it: who gave it, in which round, by which port.
// CarriedFrom: the run it was given in, when the run carried it over from the run it continues.
public sealed record BlockResult(string Block, int Round, string? Port, string Output, string? CarriedFrom = null);

public sealed partial class BlockContext(FactoryStore store, AgentGateway agents, IBlockResults results, ModelProfiles models, FactoryOptions options,
    BlockExecution execution, RunRow run, WorkflowDefinition definition, IReadOnlyDictionary<string, string> outputs, CancellationToken cancellation,
    BlockTrigger? trigger = null, IReadOnlyList<BlockResult>? done = null, IReadOnlyList<RunRepoRow>? repos = null, bool sentBack = false,
    IReadOnlyList<BlockCrossing>? crossings = null)
{
    public BlockTrigger? Trigger => trigger;
    // The tokens a person put behind a block that came to this round (BlockCrossing).
    public IReadOnlyList<BlockCrossing> Crossings => crossings ?? [];
    // The round runs because work was sent back to the block, by the rule of the limits and Insights (Stats.SentBack),
    // or it goes on with a round of the run it continues that work had been sent back to. Not so for a forward step in
    // a later round, such as the review after the reworked work.
    public bool SentBack => sentBack;
    // The latest result of every block that is done, in the order they ended.
    public IReadOnlyList<BlockResult> Done => done ?? outputs.Select(o => new BlockResult(o.Key, 0, null, o.Value)).ToList();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private int calls;

    public BlockExecution Execution => execution;
    public AgentGateway Agents => agents;
    public IBlockResults Results => results;
    public ModelProfiles Models => models;
    public FactoryOptions Options => options;
    public WorkflowDefinition Definition => definition;
    public string Task => run.Task;
    public string Project => run.Project;
    public string Directory => run.ProjectDirectory;
    public string Connection => run.Connection;
    // What the gateway is given to tell that the block has to wait for the CodeAlta of its run, or that this one came or went.
    public void WaitsForCodeAlta() => _ = results.CodeAlta(execution);
    public string? Space => run.Space;
    public string Language => run.Language;
    public string QuestionTag => string.IsNullOrWhiteSpace(run.QuestionTag) ? WorkflowDefinition.DefaultQuestionTag : run.QuestionTag;
    // Read again before an agent works, and when a question is answered there.
    public RunSource? Source { get; private set; } = RunEngine.SourceOf(run);
    // The name of the workflow, as the last part of its address: feature for projects/sandbox/feature.
    public string WorkflowName => run.Workflow.Split('/')[^1];
    public string? TargetBranch => run.TargetBranch;
    public string? TargetCommit => run.TargetCommit;
    // What the run this one continues handed over; null for a run that continues none.
    public Handover? Handover { get; } = run.Handover == null ? null : JsonSerializer.Deserialize<Handover>(run.Handover, WorkflowDefinition.Json);
    // The values of the inputs of the run, by name.
    public IReadOnlyDictionary<string, string> Inputs { get; } = RunEngine.InputsOf(run);
    public IReadOnlyDictionary<string, string> Outputs => inputs ?? outputs;
    public CancellationToken Cancellation => cancellation;

    // The outputs a script started from, kept with its first call: after a restart it reads them as they were, also
    // when a block beside it ended meanwhile, so that it makes the same calls again.
    private IReadOnlyDictionary<string, string>? inputs;

    public async Task KeepInputs() =>
        inputs = await Recorded("block.inputs", "", _ => System.Threading.Tasks.Task.FromResult(new Dictionary<string, string>(outputs)));

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static string Short(string text, int length)
    {
        text = Spaces().Replace(text, " ").Trim();
        return text.Length <= length ? text : text[..(length - 1)] + "…";
    }

    // What the run is about, in a few words: for the titles of its sessions and its notices.
    public string Label => Short(Source switch
    {
        { Kind: "issue", Title: { } title } issue => $"#{issue.Id} · {title}",
        { Kind: "workItem", Title: { } title } item => $"{item.Id} · {title}",
        _ => run.Task
    }, 44);

    // The title is how a session is found again, so it names the run and the block, whole enough that two blocks of a
    // run never share one (a shorter cut let long ids with the same start meet). One block, one session.
    public string SessionTitle(string name) =>
        $"{Label} · {Short(name.Length == 0 ? execution.BlockId : execution.BlockId + "/" + name, 64)} · {execution.RunId}";

    public async Task SetSource(RunSource source)
    {
        Source = source;
        await results.Source(execution.RunId, source);
    }

    // What the agent of the block asked last, while the block is asking.
    public async Task<string?> Question()
    {
        await using var db = store.Open();
        return await db.Blocks.AsNoTracking().Where(b => b.RunId == execution.RunId && b.BlockId == execution.BlockId && b.Round == execution.Round)
            .Select(b => b.Question).SingleOrDefaultAsync();
    }

    // Whether another block asks a question that was put to the same issue or pull request, in this run or another run
    // on its way: the label of questions stays until the last of them is answered.
    public async Task<bool> OtherQuestionsOpen()
    {
        if (run.SourceKey == null) return false;
        await using var db = store.Open();
        var runs = db.Runs.Where(r => r.Project == run.Project && r.SourceKey == run.SourceKey && (r.Status == RunStatus.Running || r.Status == RunStatus.Blocked)).Select(r => r.Id);
        return await db.Blocks.AnyAsync(b => runs.Contains(b.RunId) && b.Status == BlockStatus.Asking && b.QuestionUrl != null
            && !(b.RunId == execution.RunId && b.BlockId == execution.BlockId && b.Round == execution.Round));
    }

    // The report of the steps of the run that are done, as Markdown.
    public async Task<string> ReportMarkdown()
    {
        await using var db = store.Open();
        var rows = await db.Blocks.AsNoTracking().Where(b => b.RunId == execution.RunId && b.Status == BlockStatus.Done).OrderBy(b => b.Id).ToListAsync(cancellation);
        return CompletionReport.Markdown(CompletionReport.Of(run, definition, rows.GroupBy(b => b.BlockId).Select(g => g.Last()).OrderBy(b => b.Id).ToList(), Repos), run.Language);
    }

    // The worktree of the run once an agent has created it, or null.
    public string? Worktree()
    {
        using var db = store.Open();
        return db.Runs.AsNoTracking().Where(r => r.Id == execution.RunId).Select(r => r.Worktree).Single();
    }

    // The further repositories of the run, with the worktrees known to this block: those made before it started, and
    // those it made or found since.
    private readonly Dictionary<string, string> madeWorktrees = new();

    public IReadOnlyList<RunRepo> Repos
    {
        get
        {
            lock (madeWorktrees)
                return RunEngine.RunReposOf((repos ?? []).Select(r => madeWorktrees.TryGetValue(r.Name, out var made) ? new RunRepoRow
                    { Name = r.Name, Directory = r.Directory, TargetBranch = r.TargetBranch, TargetCommit = r.TargetCommit, Worktree = made } : r));
        }
    }

    // The branch the worktree of a further repository is on: the one its row records for a worktree there when the block
    // started, as one the run before handed over; factory/<run> for one this run makes.
    public string RepoBranch(string name) =>
        (repos ?? []).FirstOrDefault(r => r.Name == name) is { Worktree: not null, WorktreeBranch: { } branch } ? branch : "factory/" + execution.RunId;

    // The worktree of a further repository of the run, made by the first block that needs it: at the commit the run
    // pinned for that repository, on the branch factory/<run>, in the worktrees folder of the Factory. In the folder of
    // the repository only git worktree add runs.
    public async Task<string> RepoWorktree(string name)
    {
        var repo = (repos ?? []).FirstOrDefault(r => r.Name == name)
            ?? throw new FactoryException(new($"Der Lauf hat kein Repository '{name}'.", $"The run has no repository '{name}'."));
        var request = "factory-" + execution.Key.Replace('/', '-');
        var claim = await results.Worktree(execution.RunId, request, cancellation, name);
        if (claim == "new")
        {
            var branch = "factory/" + execution.RunId;
            claim = System.IO.Path.Combine(options.WorktreesRoot!, System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(repo.Directory)) + "-" + execution.RunId + "-" + name);
            try { await Git.AddWorktree(repo.Directory, claim, branch, repo.TargetCommit); }
            catch (Exception)
            {
                await results.ReleaseWorktree(execution.RunId, request, name);
                throw;
            }
            await results.WorktreeMade(execution.RunId, request, claim, branch, name);
        }
        lock (madeWorktrees) madeWorktrees[name] = claim;
        return claim;
    }

    // The worktrees of all further repositories of the run, made where they are missing: for a block that is given their
    // folders, in the environment of its commands or in the prompt of its agent.
    public async Task RepoWorktrees()
    {
        foreach (var repo in repos ?? []) await RepoWorktree(repo.Name);
    }

    // The value of a placeholder in a text of the block. The worktrees the texts name are made first, so that their
    // folders have a value. comment: for a comment, which names no folder of this computer.
    public async Task<Func<string, string?>> Values(bool comment, params string?[] texts)
    {
        foreach (var name in texts.SelectMany(Placeholders.Names).Select(WorkflowDefinition.RepoField).Where(f => f is (_, "worktree")).Select(f => f!.Value.Repo).Distinct())
            if (!comment && (repos ?? []).Any(r => r.Name == name)) await RepoWorktree(name);
        var known = Repos.ToDictionary(r => r.Name, r => comment ? r with { Worktree = null } : r);
        return name => Placeholders.Of(name, Inputs, Outputs, Source, TargetCommit, TargetBranch, known);
    }

    // Where the commands of the block run: in the worktree of the further repository it names, else in the worktree of a
    // run that works in one, else in the folder of the project. A run whose first block that needs the worktree is no
    // agent gets it from the Factory: at the commit the run is pinned to, else where the project stands, on the branch
    // factory/<run>. An agent that comes later works there too.
    public async Task<string> WorkDirectory(string? repo = null)
    {
        if (repo != null) return await RepoWorktree(repo);
        if (definition.Worktree != true) return run.ProjectDirectory;
        var request = "factory-" + execution.Key.Replace('/', '-');
        var claim = await results.Worktree(execution.RunId, request, cancellation);
        if (claim != "new") return claim;
        var branch = "factory/" + execution.RunId;
        var path = System.IO.Path.Combine(options.WorktreesRoot!, System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(run.ProjectDirectory)) + "-" + execution.RunId);
        try { await Git.AddWorktree(run.ProjectDirectory, path, branch, run.TargetCommit); }
        catch (Exception)
        {
            await results.ReleaseWorktree(execution.RunId, request);
            throw;
        }
        await results.WorktreeMade(execution.RunId, request, path, branch);
        return path;
    }

    // The environment of the commands of the block: INPUT_<NAME> of every input, REPO_<NAME>_WORKTREE, _TARGET and _BASE
    // of every further repository (whose worktrees are made for it), and the block's own env with the references of
    // CodeAlta put in by the CodeAlta of the run, once per block, only when a command runs. Secrets: the values to black
    // out of what is kept.
    private Task<(Dictionary<string, string> Values, string[] Secrets)>? environment;

    public Task<(Dictionary<string, string> Values, string[] Secrets)> Environment() => environment ??= MakeEnvironment();

    private async Task<(Dictionary<string, string> Values, string[] Secrets)> MakeEnvironment()
    {
        var values = (definition.Inputs ?? []).ToDictionary(WorkflowDefinition.VariableOf, input => Inputs.GetValueOrDefault(input.Name) ?? "");
        await RepoWorktrees();
        foreach (var repo in Repos)
            foreach (var field in WorkflowDefinition.RepoFields)
                values[WorkflowDefinition.RepoVariable(repo.Name, field)] = Placeholders.OfRepo(repo, field) ?? "";
        if (definition.Blocks.FirstOrDefault(b => b.Id == execution.BlockId)?.Env is not { Count: > 0 } own) return (values, []);
        if (!own.Values.Any(value => value.Contains("${", StringComparison.Ordinal)))
        {
            foreach (var (name, value) in own) values[name] = value;
            return (values, []);
        }
        var answer = await agents.ResolveEnvironment(run.Connection, run.Project, run.Space, own, $"Factory run {execution.RunId} · {execution.BlockId}", cancellation, WaitsForCodeAlta);
        if (answer?.Values == null)
            throw new FactoryException(new($"Die Umgebung von '{execution.BlockId}' ließ sich nicht auflösen: {answer?.Problem ?? "CodeAlta hat nicht geantwortet."}",
                $"The environment of '{execution.BlockId}' could not be resolved: {answer?.Problem ?? "CodeAlta did not answer."}"));
        foreach (var (name, value) in answer.Values) values[name] = value;
        return (values, answer.Secrets);
    }

    // Runs a command line of the block with its environment; what it prints keeps no secret.
    public async Task<CliResult> RunCommand(string directory, string command, TimeSpan? limit)
    {
        var (values, secrets) = await Environment();
        return Redacted(await Cli.RunAsync(directory, command, cancellation, limit, values), secrets);
    }

    // Runs git or gh with the environment of the block, without a shell.
    public async Task<CliResult> RunProgram(string directory, string program, IEnumerable<string> arguments, TimeSpan? limit)
    {
        var (values, secrets) = await Environment();
        return Redacted(await Cli.RunProgramAsync(directory, program, arguments, cancellation, limit, values), secrets);
    }

    private static CliResult Redacted(CliResult result, string[] secrets) =>
        secrets.Length == 0 ? result : result with { Stdout = Placeholders.Redact(result.Stdout, secrets), Stderr = Placeholders.Redact(result.Stderr, secrets) };

    // Makes a call with an effect outside the service exactly once for this block.
    // The intent is saved before the call and the result after it. When the block runs again after a
    // restart, a call that has a result returns it; one without a result is taken up again when that is
    // safe (resumable), and stops the block otherwise.
    public async Task<T> Recorded<T>(string name, string argument, Func<Call, Task<T>> action, bool resumable = false)
    {
        var index = Interlocked.Increment(ref calls) - 1;
        var key = $"{execution.Key}/{index}";
        DateTime started;
        await using (var db = store.Open())
        {
            var known = await db.Calls.FindAsync(key);
            if (known == null)
            {
                known = new CallRow { Key = key, RunId = execution.RunId, Name = name, Argument = argument, StartedAt = DateTime.UtcNow };
                db.Calls.Add(known);
                await db.SaveChangesAsync();
            }
            else if (known.Name != name || known.Argument != argument)
                throw new FactoryException(new($"Der Baustein lief nach einem Neustart erneut, und sein Aufruf Nummer {index + 1} weicht vom aufgezeichneten ab ({known.Name}). Ein Skript muss dieselben Aufrufe in derselben Reihenfolge machen.",
                    $"The block ran again after a restart and its call number {index + 1} differs from the recorded one ({known.Name}). A script must make the same calls in the same order."));
            else if (known.Result != null)
                return JsonSerializer.Deserialize<T>(known.Result, Json)!;
            else if (!resumable)
                throw new InterruptedException(new($"Der Service endete, während '{name}' lief, und es gibt kein Ergebnis. Prüfen, was der Aufruf hinterlassen hat, dann den Baustein erneut ausführen.",
                    $"The service ended while '{name}' was running, and there is no result. Check what it left behind, then retry the block."));
            started = known.StartedAt;
        }
        T result;
        try { result = await action(new Call(key, $"{key.Replace('/', '-')}-{started.Ticks:x}")); }
        catch (OperationCanceledException) when (name == "cli.run" && cancellation.IsCancellationRequested)
        {
            // Cli waits for process exit before propagating cancellation. Record the end,
            // not a result a retry could reuse. An agent watch gives no such guarantee.
            await using var db = store.Open();
            await db.Calls.Where(c => c.Key == key).ExecuteUpdateAsync(set => set.SetProperty(c => c.EndedAt, DateTime.UtcNow));
            throw;
        }
        await using (var db = store.Open())
        {
            var row = (await db.Calls.FindAsync(key))!;
            row.Result = JsonSerializer.Serialize(result, Json);
            row.EndedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        return result;
    }

    // How far a call that is still open has come.
    public async Task<string?> CallState(Call call)
    {
        await using var db = store.Open();
        return (await db.Calls.FindAsync(call.Key))?.State;
    }

    public async Task CallState(Call call, string? state)
    {
        await using var db = store.Open();
        if (await db.Calls.FindAsync(call.Key) is not { } row) return;
        row.State = state;
        await db.SaveChangesAsync();
    }
}

// Runs scripts with JsEval. The modules are C# classes; a script imports them by name.
public sealed class ScriptHost : IAsyncDisposable
{
    private readonly ServiceProvider services;

    public ScriptHost()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        AddModules(collection);
        collection.AddTsTranspiler();
        services = collection.BuildServiceProvider();
    }

    // The modules a script can import. The type declarations for editors are made from the same list.
    public static void AddModules(IServiceCollection collection) =>
        collection.AddJsEval(b => b.AddModule<CliModule>().AddModule<AgentModule>().AddModule<RunModule>().AddModule<SourceModule>().AddModule<FactoryModule>());

    // Returns the JSON of what the script exports as `result`.
    public async Task<string> Run(string code, bool typeScript, BlockContext block)
    {
        await using var scope = services.CreateAsyncScope();
        if (typeScript) code = scope.ServiceProvider.GetRequiredService<TsTranspiler>().Transpile(code);
        var engine = scope.ServiceProvider.GetRequiredService<JsEngine>();
        engine.AddModuleParameterInstance(typeof(BlockContext), () => block);
        await engine.ExecuteAsync(code);
        return engine.GetValueAsJson("result");
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();
}

// Does the work of a block beside Elsa and reports its port and output when it is done.
public sealed class BlockRunner(FactoryStore store, ScriptHost scripts, AgentGateway agents, ModelProfiles models, IBlockResults results, FactoryOptions options) : IBlockRunner, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, (Task Work, CancellationTokenSource Stop)> active = new();
    private readonly CancellationTokenSource stopping = new();

    public void Start(BlockExecution execution)
    {
        var work = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Ends with the service, or when the run of the block is cancelled.
        var stop = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
        if (!active.TryAdd(execution.Key, (work.Task, stop)))
        {
            // The block's last work is still ending, as after a quick Retry of a failure: this start follows it, and
            // the work checks then whether its block is still to be done.
            stop.Dispose();
            if (active.TryGetValue(execution.Key, out var ending)) _ = ending.Work.ContinueWith(_ => Start(execution), TaskScheduler.Default);
            return;
        }
        _ = Task.Run(async () =>
        {
            try { await Run(execution, stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { /* The service ends: the block goes on after its next start. Or its run was cancelled. */ }
            catch (Exception error) when (!stop.IsCancellationRequested)
            {
                // What the service says itself has both languages; what a script or a tool threw is passed on as it is.
                await results.Failed(execution, error is IHasText own ? own.Text : Message.Same(error.Message), orError: error is not InterruptedException);
            }
            catch (Exception) { /* What a block throws while it is being stopped says nothing about its work. */ }
            finally
            {
                active.TryRemove(execution.Key, out _);
                work.SetResult();
            }
        });
    }

    public void Stop(BlockExecution execution)
    {
        if (active.TryGetValue(execution.Key, out var entry)) entry.Stop.Cancel();
    }

    public Task Stop(string runId)
    {
        var ending = active.Where(a => a.Key.StartsWith(runId + "/", StringComparison.Ordinal)).Select(a => a.Value).ToList();
        foreach (var entry in ending) entry.Stop.Cancel();
        return Task.WhenAll(ending.Select(e => e.Work));
    }

    private async Task Run(BlockExecution execution, CancellationToken cancellation)
    {
        RunRow run;
        Dictionary<string, string> outputs;
        List<BlockResult> latest;
        WorkflowDefinition definition;
        BlockTrigger? trigger;
        List<BlockCrossing> crossings;
        bool sentBack;
        List<RunRepoRow> repos;
        List<BlockRow> history;
        await using (var db = store.Open())
        {
            run = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == execution.RunId);
            // A run cancelled, or a block ended, before this work came to it: there is nothing to do. The work is in the
            // list of active work by now, so a cancel that comes later stops it.
            history = await db.Blocks.AsNoTracking().Where(b => b.RunId == execution.RunId).OrderBy(b => b.Id).ToListAsync();
            var row = history.SingleOrDefault(b => b.BlockId == execution.BlockId && b.Round == execution.Round);
            if (run.Status is RunStatus.Cancelled or RunStatus.Finished || row?.Status is not (BlockStatus.Running or BlockStatus.Waiting or BlockStatus.Asking)) return;
            definition = JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition, WorkflowDefinition.Json)!;
            // An escalation is final for this round, including after a restart.
            if (row.Status == BlockStatus.Waiting && !definition.Block(execution.BlockId).ManualDecision) return;
            var done = history.Where(b => b.Status == BlockStatus.Done && b.Output != null).ToList();
            outputs = done.GroupBy(b => b.BlockId).ToDictionary(g => g.Key, g => g.Last().Output!);
            latest = done.GroupBy(b => b.BlockId).Select(g => g.Last()).OrderBy(b => b.EndedAt ?? b.StartedAt).ThenBy(b => b.Id)
                .Select(b => new BlockResult(b.BlockId, b.Round, b.Port, b.Output!, b.CarriedFrom)).ToList();
            repos = await db.RunRepos.AsNoTracking().Where(r => r.RunId == execution.RunId).ToListAsync();
            // Why the round runs is the round its cause names, as the facts of the run have it, which Insights count: the
            // cause the run recorded, or for a run kept before rounds said so the one they infer.
            var fact = Facts.Of(run, history, []);
            var here = fact.Blocks[history.Where(b => b.CarriedFrom == null).ToList().IndexOf(row!)];
            var came = here is { CauseBlock: { } by, CauseRound: { } round } ? done.SingleOrDefault(b => b.BlockId == by && b.Round == round) : null;
            // A carried one is told only to a block that may read its block, as what its block was when it gave it.
            var reads = definition.Blocks.FirstOrDefault(b => b.Id == execution.BlockId && b.Type is "agent" or "wait")?.Reads;
            if (came?.CarriedFrom != null && reads != null && !reads.Any(read => came.BlockId == read || came.BlockId.StartsWith(read + ".", StringComparison.Ordinal))) came = null;
            string? TypeOf(BlockRow? row, string block) => (row == null ? null : RunEngine.MadeOf(row)?.Type) ?? definition.Blocks.FirstOrDefault(b => b.Id == block)?.Type;
            // Behind a block a person named with a port, the crossing is why the round runs, with what that block gave by
            // that port, and nothing it gave by another.
            sentBack = RunEngine.SentBackRounds(run, history, fact).Contains(row!.Id);
            // The tokens put behind a block that came to this round, each told as what it is, all of them: those the walk
            // crossed into its block, for its first round in the run, whichever token the engine took first, and the one
            // its open round in the run before came by (its cause, as that round came back or not). What the block before
            // gave is the round the run carried of it, fixed when the run began, and told only when it took that port.
            var first = history.FirstOrDefault(b => b.BlockId == execution.BlockId && b.CarriedFrom == null)?.Id == row.Id;
            var origin = run.Origin == null ? null : JsonSerializer.Deserialize<RunOrigin>(run.Origin, WorkflowDefinition.Json);
            var was = sentBack;
            crossings = (first ? RunEngine.WalkOf(run)?.Crossed ?? [] : []).Where(c => c.To == execution.BlockId).Select(c => (c.From, c.Port, c.Back))
                .Concat(here is { Crossed: true, CauseBlock: { } from, CausePort: { } port } ? [(from, port, was)] : []).DistinctBy(c => (c.From, c.Port))
                .Select(c => (c.From, c.Port, c.Back, Gave: done.FirstOrDefault(b => b.BlockId == c.From && b.CarriedFrom != null) is { } gave && gave.Port == c.Port
                    && (reads == null || reads.Any(read => gave.BlockId == read || gave.BlockId.StartsWith(read + ".", StringComparison.Ordinal))) ? gave : null))
                .Select(c => new BlockCrossing(c.From, c.Port, c.Gave?.Output, c.Gave?.CarriedFrom, TypeOf(c.Gave, c.From), RunEngine.IsPerson(origin) ? null : origin?.Kind ?? "", c.Back))
                .ToList();
            trigger = here.Crossed == true || came == null ? null : new BlockTrigger(came.BlockId, came.Port!, came.Round, came.Output!, came.CarriedFrom, TypeOf(came, came.BlockId));
        }
        var block = definition.Block(execution.BlockId);
        var context = new BlockContext(store, agents, results, models, options, execution, run, definition, outputs, cancellation, trigger, latest, repos, sentBack, crossings);
        var held = block.Lock is { } name ? await Lock(run.Project, name, execution, cancellation) : null;
        try
        {
            switch (block.Type)
            {
                case "wait" when block.DecisionMode == "skip":
                    await results.Decision(execution, block.SkipPort!, null, new RunOrigin("skip"));
                    return;
                case "wait" when block.DecisionMode == "agent":
                    await DelegateDecision(context, block);
                    return;
                case "wait":
                    // The block waits for the person from the start; the brief comes while it waits. Without one the person
                    // still decides on the outputs before the block.
                    if (block.Summarize != true) return;
                    try { await results.Brief(execution, await AgentModule.Brief(context, block, definition.PortsOf(block))); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        await results.Note(execution, new Message("Die Zusammenfassung für die Entscheidung ist gescheitert: " + error.Message,
                            "The summary for the decision failed: " + error.Message));
                    }
                    return;
                case "end":
                    // Elsa ends the branch; the outcome is what the run will say it ended as.
                    await results.Completed(execution, "end", JsonSerializer.SerializeToElement(new { outcome = block.Outcome ?? "success" }, WorkflowDefinition.Json));
                    return;
                case "exit":
                    // A subflow run on its own ends at its exit as at the end, and says which exit it was.
                    await results.Completed(execution, "next", JsonSerializer.SerializeToElement(new { exit = block.Id }, WorkflowDefinition.Json));
                    return;
                case "command":
                    var tool = await context.Recorded("cli.run", block.Command!, async _ => await context.RunCommand(await context.WorkDirectory(block.Repo), block.Command!, block.TimeLimit));
                    await results.Completed(execution, tool.ExitCode == 0 ? "pass" : "fail", JsonSerializer.SerializeToElement(tool, WorkflowDefinition.Json));
                    return;
                case "git":
                case "github":
                    // git and gh run without a shell, with the values of the run in their words: a branch name cannot run anything.
                    var program = block.Type == "git" ? "git" : "gh";
                    var arguments = Placeholders.Arguments(block.Args!, await context.Values(false, block.Args));
                    var ran = await context.Recorded("cli.run", JsonSerializer.Serialize(arguments.Prepend(program)),
                        async _ => await context.RunProgram(await context.WorkDirectory(block.Repo), program, arguments, block.TimeLimit));
                    await results.Completed(execution, ran.ExitCode == 0 ? "pass" : "fail", JsonSerializer.SerializeToElement(ran, WorkflowDefinition.Json));
                    return;
                case "merge":
                    // gh runs without a shell, each call recorded; the checks are waited for up to the time limit, an hour by default.
                    // gh takes the repository from origin of the folder it runs in: the worktree of the block's repository.
                    var directory = await context.WorkDirectory(block.Repo);
                    var values = await context.Values(false, block.PullRequest, block.Head);
                    string? Value(string? text)
                    {
                        if (string.IsNullOrWhiteSpace(text)) return null;
                        var words = Placeholders.Arguments(text, values).ToList();
                        return words.Count == 1 ? words[0] : throw new FactoryException(new($"'{text}' ist kein einzelner Wert.", $"'{text}' is not one value."));
                    }
                    var limit = block.TimeLimit ?? TimeSpan.FromHours(1);
                    var head = Value(block.Head);
                    var (mergePort, landed) = await MergeModule.Land(Value(block.PullRequest)!, head, block.Method ?? "merge", block.DeleteBranch ?? true,
                        async arguments => await context.Recorded("cli.run", JsonSerializer.Serialize(arguments.Prepend("gh")),
                            async _ => await context.RunProgram(directory, "gh", arguments, arguments is ["pr", "checks", _, "--watch", ..] ? limit : null)),
                        span => Task.Delay(span, context.Cancellation),
                        verification: await MergeModule.Verify(directory, head, definition, execution, history, cancellation, RunEngine.WalkOf(run)?.SkippedGates));
                    await results.Completed(execution, mergePort, JsonSerializer.SerializeToElement(landed, landed.GetType(), WorkflowDefinition.Json));
                    return;
                case "labels":
                    await results.Completed(execution, "next", JsonSerializer.SerializeToElement(await Labels(context, block), WorkflowDefinition.Json));
                    return;
                case "checks":
                    var (passed, gate) = await Checks(context, block);
                    await results.Completed(execution, passed ? "pass" : "fail", JsonSerializer.SerializeToElement(gate, WorkflowDefinition.Json));
                    return;
                case "comment":
                    await results.Completed(execution, "next", JsonSerializer.SerializeToElement(await Comment(context, block), WorkflowDefinition.Json));
                    return;
                case "agent":
                    var outcome = await AgentModule.Work(context, new AgentSettings(block.Prompt!, definition.PortsOf(block), block.Profile, block.ModelProfile, block.Model, block.Tier,
                        block.Reasoning, block.Report == true, block.SubSessions == true, ""));
                    using (var result = JsonDocument.Parse(outcome.Output)) await results.Completed(execution, outcome.Port, result.RootElement.Clone());
                    return;
                default:
                    await context.KeepInputs();
                    // A script reads the folders of the further repositories (run.Repos), so their worktrees are there before it starts.
                    await context.RepoWorktrees();
                    var json = await scripts.Run(block.Script!, block.File!.EndsWith(".ts", StringComparison.OrdinalIgnoreCase), context);
                    using (var result = JsonDocument.Parse(json))
                    {
                        if (result.RootElement.ValueKind != JsonValueKind.Object || !result.RootElement.TryGetProperty("port", out var port) || port.ValueKind != JsonValueKind.String)
                            throw new FactoryException(new("Das Skript muss `result` mit einem `port` exportieren, etwa { port: \"next\", output: ... }.",
                                "The script must export `result` with a `port`, such as { port: \"next\", output: ... }."));
                        var output = result.RootElement.TryGetProperty("output", out var value) ? value.Clone() : JsonSerializer.SerializeToElement<object?>(null);
                        await results.Completed(execution, port.GetString()!, output);
                    }
                    return;
            }
        }
        finally { held?.Release(); }
    }

    private async Task DelegateDecision(BlockContext context, BlockDefinition block)
    {
        Acceptance decision;
        try { decision = await AgentModule.Decision(context, block); }
        catch (Exception error) when (!context.Cancellation.IsCancellationRequested)
        {
            var reason = error is IHasText known ? known.Text : Message.Same(error.Message);
            await results.Escalate(context.Execution, new Message(
                "Bitte selbst entscheiden. Die Abnahme durch den Agenten ist gescheitert: " + reason.De,
                "Please decide. The acceptance agent failed: " + reason.En));
            return;
        }
        context.Cancellation.ThrowIfCancellationRequested();
        if (decision.Port == null)
            await results.Escalate(context.Execution, new Message("Bitte selbst entscheiden: " + decision.Note, "Please decide: " + decision.Note));
        else
            await results.Decision(context.Execution, decision.Port, decision.Note, new RunOrigin("delegated", decision.Session));
    }

    // Blocks of one project that name the same lock run one after the other, such as tests that need a fixed port:
    // a block waits for the lock with a note that says so, and the note goes once it has it.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new();

    private async Task<SemaphoreSlim> Lock(string project, string name, BlockExecution execution, CancellationToken cancellation)
    {
        var gate = locks.GetOrAdd(project + "\n" + name, _ => new SemaphoreSlim(1, 1));
        if (await gate.WaitAsync(0, cancellation)) return gate;
        await results.Note(execution, new Message($"Wartet auf die Sperre '{name}': ein anderer Baustein des Projekts hält sie.",
            $"Waits for the lock '{name}': another block of the project holds it."));
        await gate.WaitAsync(cancellation);
        await results.Note(execution, null);
        return gate;
    }

    // A check that ran, as it is kept: its exit code, how long it took, and what it printed.
    private sealed record CheckRun(int? ExitCode, double Seconds, string Output, CheckedRevision? Revision = null, string? SnapshotError = null);

    // What a check that failed keeps of its output, for the block it leads to: the end of stderr and of stdout, each
    // in its share and named, together under what a prompt keeps of one text, so that nothing is cut twice.
    private const int FailedOutput = 7600;

    internal static string CheckOutput(CliResult result)
    {
        static string Tail(string text, int room) => text.Length <= room ? text : "…" + text[^room..];
        var (stdout, stderr) = (result.Stdout.TrimEnd(), result.Stderr.TrimEnd());
        if (stderr.Length == 0) return Tail(stdout, FailedOutput);
        if (stdout.Length == 0) return Tail(stderr, FailedOutput);
        // Each stream gets half, and what one does not need goes to the other.
        var errRoom = Math.Max(FailedOutput / 2, FailedOutput - stdout.Length);
        var outRoom = Math.Max(FailedOutput / 2, FailedOutput - stderr.Length);
        return "stderr:\n" + Tail(stderr, Math.Min(errRoom, stderr.Length)) + "\n\nstdout:\n" + Tail(stdout, Math.Min(outRoom, stdout.Length));
    }

    // What a check that passed keeps of its output, for the blocks that read the gate: its end, where a tool says what it
    // made, such as the folder of its evidence, from the start of a line. Little, since every prompt that reads the block has it.
    private const int PassedOutput = 1000;

    internal static string? PassedOutputOf(string output)
    {
        var text = output.TrimEnd();
        if (text.Length <= PassedOutput) return text.Length == 0 ? null : text;
        var end = text[^PassedOutput..];
        var line = end.IndexOf('\n');
        return "…" + (line >= 0 && line < end.Length - 1 ? end[(line + 1)..] : end);
    }

    // Runs the checks of a Quality gates block in order, in the worktree of the run or of the repository the block names.
    // Unless it runs all, the first that fails stops the others. Each check is recorded: after a restart a check that has
    // a result does not run again.
    private static async Task<(bool Passed, object Output)> Checks(BlockContext context, BlockDefinition block)
    {
        var directory = await context.WorkDirectory(block.Repo);
        var checks = new List<object>();
        string? failed = null;
        var passed = 0;
        CheckedRevision? revision = null;
        string? snapshotError = null;
        foreach (var check in block.Checks!)
        {
            if (snapshotError != null || failed != null && block.RunAll != true)
            {
                checks.Add(new { name = check.Name, status = "skip" });
                continue;
            }
            var run = await context.Recorded("cli.run", check.Command, async _ =>
            {
                // Keep the revision with the recorded call, not the replay after a service restart.
                CheckedRevision? before;
                try { before = await Git.Snapshot(directory, context.Cancellation, block.TimeLimit); }
                catch (FactoryException error) { return new CheckRun(null, 0, "", SnapshotError: error.Text.In(context.Language)); }
                var clock = System.Diagnostics.Stopwatch.StartNew();
                // The time limit of the block holds for each of its checks.
                var result = await context.RunCommand(directory, check.Command, block.TimeLimit);
                clock.Stop();
                var seconds = Math.Round(clock.Elapsed.TotalSeconds, 1);
                CheckedRevision? after;
                try { after = await Git.Snapshot(directory, context.Cancellation, block.TimeLimit); }
                catch (FactoryException error)
                {
                    var note = new Message("Der Befehl lief bereits. Vor dem Wiederholen seine Auswirkungen prüfen.",
                        "The command already ran. Check its effects before retrying.");
                    return new CheckRun(null, seconds, CheckOutput(result),
                        SnapshotError: error.Text.In(context.Language) + " " + note.In(context.Language));
                }
                return new CheckRun(result.ExitCode, seconds, CheckOutput(result), CheckedRevision.Combine(before, after));
            });
            snapshotError = run.SnapshotError;
            revision = checks.Count == 0 ? run.Revision : CheckedRevision.Combine(revision, run.Revision);
            if (run.ExitCode == 0 && snapshotError == null)
            {
                passed++;
                checks.Add(new { name = check.Name, status = "pass", seconds = run.Seconds, output = PassedOutputOf(run.Output) });
            }
            else
            {
                failed ??= check.Name;
                checks.Add(new { name = check.Name, status = "fail", seconds = run.Seconds, exitCode = run.ExitCode, output = run.Output });
            }
        }
        var total = block.Checks!.Length;
        var summary = failed == null
            ? new Message($"{passed} von {total} Prüfungen bestanden.", $"{passed} of {total} checks passed.")
            : new Message($"{passed} von {total} Prüfungen bestanden; {failed} ist gescheitert.", $"{passed} of {total} checks passed; {failed} failed.");
        if (snapshotError != null)
            return (false, new { summary = snapshotError, failed, checks });
        if (revision?.Changed == true)
        {
            var hint = new Message("Der Git-Stand hat sich während der Prüfungen geändert. Formatierer vorher ausführen und generierte Dateien über .gitignore ausschließen. Danach erneut prüfen.",
                "Git changed during checks. Run formatters before the gate and exclude generated files with .gitignore, then rerun the checks.");
            summary = failed == null ? hint : new Message(summary.De + " " + hint.De, summary.En + " " + hint.En);
        }
        return (failed == null && revision?.Changed != true, new { summary = summary.In(context.Language), failed, revision, checks });
    }

    private static readonly Message NoSource = new("Der Lauf hat kein Issue und keinen Pull Request: nichts geändert.",
        "The run has no issue or pull request: nothing changed.");

    // Changes the labels of the issue or pull request of the run. A run without one goes on unchanged; a source that
    // cannot be reached stops the block, which can then be retried.
    private static async Task<object> Labels(BlockContext context, BlockDefinition block)
    {
        if (context.Source is not { Kind: "issue" or "pr" } source) return new { summary = NoSource.In(context.Language) };
        var add = (block.Add ?? []).Select(l => l.Trim()).ToArray();
        var remove = (block.Remove ?? []).Select(l => l.Trim()).ToArray();
        // A change that failed keeps no result: a retry tries it again.
        await context.Recorded("source.tags", JsonSerializer.Serialize(new { add, remove }),
            async _ => await context.Agents.UpdateSourceTags(context.Connection, source, add, remove, context.Cancellation, context.WaitsForCodeAlta) ? true
                : throw new FactoryException(new($"Die Labels von {source.Url} ließen sich nicht ändern.", $"The labels of {source.Url} could not be changed.")));
        var summary = string.Join(" ", add.Select(l => "+" + l).Concat(remove.Select(l => "−" + l)));
        return new { summary, added = add, removed = remove };
    }

    // Posts the comment of the block on the issue or pull request of the run, with its marker.
    private static async Task<object> Comment(BlockContext context, BlockDefinition block)
    {
        if (context.Source is not { Kind: "issue" or "pr" } source) return new { summary = NoSource.In(context.Language) };
        var report = block.Body!.Contains("{" + Placeholders.Report + "}") ? await context.ReportMarkdown() : null;
        var values = await context.Values(true, block.Body);
        var body = Placeholders.Fill(block.Body!, name => name == Placeholders.Report ? report : values(name));
        var marker = string.IsNullOrWhiteSpace(block.Marker) ? null : $"{block.Marker.Trim()} run={context.Execution.RunId}";
        var url = await context.Recorded("source.comment", JsonSerializer.Serialize(new { marker, body }),
            async _ => await context.Agents.PostSourceComment(context.Connection, source, marker, body, context.Cancellation, context.WaitsForCodeAlta)
                ?? throw new FactoryException(new($"Der Kommentar auf {source.Url} ließ sich nicht schreiben.", $"The comment on {source.Url} could not be posted.")));
        return new { summary = url, url };
    }

    // Ends the work in progress and waits until its tools are stopped: a tool must not outlive the
    // service and run beside the retry that follows.
    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        try { await Task.WhenAll(active.Values.Select(a => a.Work)).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { }
    }
}
