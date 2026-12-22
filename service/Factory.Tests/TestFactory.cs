using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Factory.Contracts;
using Factory.Service;

namespace Factory.Tests;

// Stands in for CodeAlta and its plugin: keeps a session per title, sends a prompt into it once, and reports
// the turns that end there after the one a request has seen. Its issue channel keeps what was asked and answered.
internal sealed class FakeCodeAlta : IClientTransport
{
    // Prompt: what began the turn; Request: the request whose prompt it was, if it was one.
    private sealed record Turn(string Id, string? Request, bool Ok, string Text, string? Prompt, string? PromptFrom = null);
    private sealed class Session(string id, string? worktree)
    {
        public string Id => id;
        public string? Worktree => worktree;
        public List<Turn> Turns { get; } = [];
    }

    public readonly ConcurrentQueue<(string Connection, AgentRequest Request)> Sent = new();
    public readonly ConcurrentQueue<(string Connection, string Run, string Project)> Changes = new();
    public readonly ConcurrentQueue<string> Stopped = new();
    public readonly ConcurrentQueue<AgentNotice> Notices = new();
    public readonly HashSet<string> Connected = ["alta-1"];
    // What the agent answers to a prompt, or to a reply (request.Reply). null: it is still working, and a test lets it speak with Say.
    public Func<AgentRequest, string?>? Answer;
    // What every turn is said to have cost; null when CodeAlta reports no usage.
    public SessionUsage? Usage;
    public AgentGateway Gateway = null!;
    public string WorktreeRoot = TestFolders.New("worktrees");
    // The git repository whose worktrees the sessions get, and the worktree made last.
    public string? Repository;
    public volatile string? Made;
    private readonly Dictionary<string, Session> sessions = new();
    private readonly Dictionary<string, AgentRequest> requests = new();
    private int counter, created;

    // The issue channel: the issue as it is now (null: it cannot be read), whether a question can be put there,
    // the answer a check of a question finds, and what was asked and settled.
    public RunSource? Issue;
    public bool CanPost = true;
    // False: the issue or pull request cannot be reached, so its labels and comments fail.
    public bool SourceReachable = true;
    public SourceAnswer? Answered;
    public readonly ConcurrentQueue<RunSource> SourceReads = new();
    public readonly ConcurrentQueue<(string Run, string Block, string Question, string Language)> Posted = new();
    public readonly ConcurrentQueue<string?> PostedQuestionTags = new();
    public readonly ConcurrentQueue<SourceQuestion> AnswerChecks = new();
    public readonly ConcurrentQueue<(SourceQuestion Question, string? Answer)> Settled = new();
    public readonly ConcurrentQueue<(RunSource Source, string[] Add, string[] Remove)> TagUpdates = new();
    public readonly ConcurrentQueue<(RunSource Source, string? Marker, string Body)> Comments = new();

    public bool IsConnected(string connection)
    {
        lock (Connected) return Connected.Contains(connection);
    }

    public bool TrySend(string connection, AgentRequest request)
    {
        if (!IsConnected(connection)) return false;
        Sent.Enqueue((connection, request));
        Task.Run(() => Handle(request));
        return true;
    }

    // Like the plugin: a session that is gone while its request waits for an answer is created only for the reply,
    // and then gets the prompt. A session that is there gets a reply once.
    private void Handle(AgentRequest request)
    {
        Session session;
        Turn? next;
        lock (sessions)
        {
            requests[request.Id] = request;
            if (!sessions.TryGetValue(request.Title, out session!))
            {
                if (request.After != null && request.Reply == null) return;
                var worktree = request.Worktree == "new" ? Path.Combine(WorktreeRoot, "worktree-" + ++counter) : request.Worktree == "" ? null : request.Worktree;
                // As CodeAlta does for a session with a worktree of its own: a git worktree of the project on a new branch,
                // when the test names the repository; else a folder.
                if (request.Worktree == "new" && Repository != null) RepoTests.Git(Repository, "worktree", "add", "--quiet", "-b", "alta/test-" + counter, worktree!);
                else if (request.Worktree == "new") Directory.CreateDirectory(worktree!);
                if (request.Worktree == "new") Made = worktree;
                sessions[request.Title] = session = new Session("session-" + ++created, worktree);
            }
            if (!session.Turns.Any(t => t.Request == request.Id))
            {
                if (Answer?.Invoke(request with { Reply = null }) is { } text) session.Turns.Add(new Turn("turn-" + ++counter, request.Id, true, text, request.Prompt));
            }
            else if (request.Reply != null && !session.Turns.Any(t => t.Prompt == request.Reply) && Answer?.Invoke(request) is { } text)
                session.Turns.Add(new Turn("turn-" + ++counter, null, true, text, request.Reply));
            next = Next(session, request);
        }
        if (!LoseStarted) Gateway.Started(new AgentSession(request.Id, session.Id, session.Worktree));
        if (next != null) Gateway.Deliver(new AgentTurn(request.Id, session.Id, next.Id, next.Ok, next.Ok ? next.Text : null, next.Ok ? null : next.Text, next.Prompt, next.PromptFrom, session.Worktree, SoFar(session, next)));
    }

    // A person deletes the session of a request.
    public void Delete(string request)
    {
        var title = Known(request).Title;
        lock (sessions) sessions.Remove(title);
    }

    // A request that was sent, once its session is there: a test sees it in Sent a moment before that.
    private AgentRequest Known(string request)
    {
        AgentRequest? known = null;
        SpinWait.SpinUntil(() => { lock (sessions) return requests.TryGetValue(request, out known); }, TimeSpan.FromSeconds(10));
        return known ?? throw new KeyNotFoundException("The request " + request + " was not sent.");
    }

    // The prompts the sessions were sent, by session.
    public (string Session, string Prompt)[] Prompts
    {
        get { lock (sessions) return sessions.Values.SelectMany(s => s.Turns.Where(t => t.Prompt != null).Select(t => (s.Id, t.Prompt!))).ToArray(); }
    }

    public Task<RunSource?> ReadSource(string connection, RunSource source)
    {
        SourceReads.Enqueue(source);
        return Task.FromResult(Issue);
    }

    public Task<SourceQuestion?> PostQuestion(string connection, RunSource source, string runId, string block, string question, string language, string? questionTag = null)
    {
        if (!CanPost) return Task.FromResult<SourceQuestion?>(null);
        Posted.Enqueue((runId, block, question, language));
        PostedQuestionTags.Enqueue(questionTag);
        var id = (1000 + Posted.Count).ToString();
        return Task.FromResult<SourceQuestion?>(new SourceQuestion(source.Kind, source.Url + "#issuecomment-" + id, id, DateTime.UtcNow.ToString("O")));
    }

    // Whether each check of an answer, and each settled question, kept the label: another question was open.
    public readonly ConcurrentQueue<bool> KeptTags = new();

    public Task<SourceAnswer?> ReadAnswer(string connection, RunSource source, SourceQuestion question, string? questionTag = null, bool keepTag = false)
    {
        AnswerChecks.Enqueue(question);
        KeptTags.Enqueue(keepTag);
        return Task.FromResult(Answered);
    }

    public readonly ConcurrentQueue<bool> SettleKeptTags = new();

    public Task<bool> SettleQuestion(string connection, RunSource source, SourceQuestion question, string? answeredInSession, string? questionTag = null, bool keepTag = false)
    {
        SettleKeptTags.Enqueue(keepTag);
        Settled.Enqueue((question, answeredInSession));
        return Task.FromResult(true);
    }

    public Task<bool> UpdateSourceTags(string connection, RunSource source, string[] add, string[] remove)
    {
        if (!SourceReachable) return Task.FromResult(false);
        TagUpdates.Enqueue((source, add, remove));
        return Task.FromResult(true);
    }

    public Task<string?> PostSourceComment(string connection, RunSource source, string? marker, string body)
    {
        if (!SourceReachable) return Task.FromResult<string?>(null);
        Comments.Enqueue((source, marker, body));
        return Task.FromResult<string?>(source.Url + "#comment-" + Comments.Count);
    }

    // The secrets of this computer, by name, as CodeAlta would put them into ${secret:NAME}; what each resolve was asked.
    public readonly Dictionary<string, string> Secrets = new();
    public readonly ConcurrentQueue<(string Project, string Use)> Resolved = new();

    public Task<EnvironmentValues?> ResolveEnvironment(string connection, string project, string? space, Dictionary<string, string> environment, string use)
    {
        Resolved.Enqueue((project, use));
        var given = new List<string>();
        var values = new Dictionary<string, string>();
        foreach (var (name, text) in environment)
        {
            string? missing = null;
            values[name] = System.Text.RegularExpressions.Regex.Replace(text, @"\$\{secret:([^}]+)\}", match =>
            {
                if (!Secrets.TryGetValue(match.Groups[1].Value, out var secret)) { missing = match.Groups[1].Value; return ""; }
                given.Add(secret);
                return secret;
            });
            if (missing != null) return Task.FromResult<EnvironmentValues?>(new EnvironmentValues(null, [], $"The secret {missing} is not set on this computer."));
        }
        return Task.FromResult<EnvironmentValues?>(new EnvironmentValues(values, given.ToArray()));
    }

    public readonly ConcurrentQueue<string> Archived = new();

    // Away: CodeAlta is not connected, and archiving does not reach it.
    public bool Away;
    // The message that a session started is lost on its way.
    public bool LoseStarted;

    public Task<bool> ArchiveSessions(string connection, string project, string[] sessions)
    {
        if (Away) return Task.FromResult(false);
        foreach (var session in sessions) Archived.Enqueue(session);
        return Task.FromResult(true);
    }

    // The turn to report: the one of the prompt, or the first one after the turn the request has seen.
    private static Turn? Next(Session session, AgentRequest request)
    {
        var from = session.Turns.FindIndex(t => t.Request == request.Id);
        if (from < 0) return null;
        if (request.After != null) from = Math.Max(from, session.Turns.FindIndex(t => t.Id == request.After) + 1);
        return from < session.Turns.Count ? session.Turns[from] : null;
    }

    // A turn ends in the session of a request: the answer to its prompt, or what the agent says after the person
    // wrote there (prompt; from "canvas" when the plugin sent it from the canvas). card: the questions of a card it left.
    public void Say(string request, string text, bool ok = true, string? prompt = null, string? from = null, string? card = null)
    {
        Session session;
        Turn turn;
        var asked = Known(request);
        lock (sessions)
        {
            session = sessions[asked.Title];
            var first = !session.Turns.Any(t => t.Request == request);
            turn = new Turn("turn-" + ++counter, first ? request : null, ok, text, first ? asked.Prompt : prompt, first ? null : from);
            session.Turns.Add(turn);
        }
        Gateway.Deliver(new AgentTurn(request, session.Id, turn.Id, ok, ok ? text : null, ok ? null : text, turn.Prompt, turn.PromptFrom, session.Worktree, SoFar(session, turn), Card: card));
    }

    // As CodeAlta reports it: what the session cost with all its turns up to this one.
    private SessionUsage? SoFar(Session session, Turn turn)
    {
        lock (sessions)
        {
            var turns = session.Turns.IndexOf(turn) + 1;
            return Usage is not { } each ? null : each with
            {
                InputTokens = turns * each.InputTokens, OutputTokens = turns * each.OutputTokens, CachedInputTokens = turns * each.CachedInputTokens,
                ReasoningTokens = turns * each.ReasoningTokens, Cost = turns * each.Cost, ToolCalls = turns * each.ToolCalls, DurationMs = turns * each.DurationMs, Turns = turns
            };
        }
    }

    public void Stop(string connection, string id) => Stopped.Enqueue(id);
    public void Notify(string connection, AgentNotice notice) => Notices.Enqueue(notice);
    public void RunChanged(string connection, string runId, string project) => Changes.Enqueue((connection, runId, project));

    public string[] Ids => Sent.Select(s => s.Request.Id).Distinct().ToArray();
    // The sessions that were created, also those deleted since.
    public int SessionCount { get { lock (sessions) return created; } }
}

internal sealed class TestFactory : IAsyncDisposable
{
    private readonly string folder = TestFolders.New("tests");
    public readonly FakeCodeAlta Alta = new();
    public FactoryCore Core { get; private set; }
    public string Project => Path.Combine(folder, "project");

    private readonly TimeProvider? clock;
    private readonly string gitHubExecutable;

    // The first TypeScript a process transpiles loads the compiler JsEval embeds into Jint; every later one, also of
    // another ScriptHost, is quick. Measured on 2026-12-15 on 11 cores: 1.7 s at a load of 6, 8.7 s under 33 busy loops
    // (load climbing to 36), against 80–650 ms for each later script and 14–260 ms for factory.Stats through the
    // transport. At the loads of 20–140 seen in verify.sh, that one-off cost passed the 20 seconds of Until in the
    // first test to run a script block (RetrospectiveTests). It is paid here, once, before the clock of any test runs.
    private static readonly Lazy<string> Transpiler = new(() =>
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        Cocoar.JsEval.TypeScript.ServiceCollectionExtensions.AddTsTranspiler(services);
        using var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(services);
        return Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<Cocoar.JsEval.TypeScript.TsTranspiler>(provider)
            .Transpile("export const warm: number = 1;");
    });

    public TestFactory(TimeProvider? clock = null, string? ghExecutable = null)
    {
        _ = Transpiler.Value;
        this.clock = clock;
        Directory.CreateDirectory(Project);
        Alta.WorktreeRoot = folder;
        // A test that forgets its fake must never run the developer's authenticated gh.
        gitHubExecutable = ghExecutable ?? Path.Combine(folder, "missing-fixture-gh");
        Core = Open();
    }

    private FactoryCore Open()
    {
        var core = new FactoryCore(Path.Combine(folder, "factory.db"), Alta,
            new FactoryOptions(QuestionPoll: TimeSpan.FromMilliseconds(50)) { GitHubExecutable = gitHubExecutable }, clock);
        Alta.Gateway = core.Agents;
        return core;
    }

    // The service ends and starts again: what it had in memory is gone, the database stays.
    public async Task Restart(Action<FactoryCore>? beforeResume = null)
    {
        await Core.DisposeAsync();
        Core = Open();
        beforeResume?.Invoke(Core);
        await Core.Engine.ResumeAll();
    }

    public string File(string name) => Path.Combine(Project, name);

    // settings: what the workflow says besides its blocks, such as new { worktree = true }; version = 2 for the format before.
    // connections: "from.port -> to", and "from.port -> to max=1" for a connection with a limit of its own (maxReturns).
    public void Workflow(string name, object? settings, object[] blocks, string[] connections, params (string File, string Code)[] scripts)
    {
        var target = Path.Combine(Project, ".alta", "factory", "workflows", name);
        Directory.CreateDirectory(target);
        var definition = new JsonObject
        {
            ["version"] = WorkflowFormatsPolicy.Current,
            ["blocks"] = JsonSerializer.SerializeToNode(blocks),
            ["connections"] = new JsonArray(connections.Select(c => c.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Select(p =>
            {
                var connection = new JsonObject { ["from"] = p[0].Split('.')[0], ["port"] = p[0].Split('.')[1], ["to"] = p[2] };
                if (p.Length > 3) connection["maxReturns"] = int.Parse(p[3]["max=".Length..]);
                return (JsonNode)connection;
            }).ToArray())
        };
        foreach (var (key, value) in JsonSerializer.SerializeToNode(settings)?.AsObject().ToArray() ?? []) definition[key] = value?.DeepClone();
        System.IO.File.WriteAllText(Path.Combine(target, "workflow.json"), definition.ToJsonString());
        foreach (var script in scripts) System.IO.File.WriteAllText(Path.Combine(target, script.File), script.Code);
    }

    public void Workflow(string name, object[] blocks, string[] connections, params (string File, string Code)[] scripts) =>
        Workflow(name, null, blocks, connections, scripts);

    // As a run starts it, with the shared workflows and presets of this test, never those of the machine.
    public WorkflowDefinition Load(string name) => WorkflowFiles.Load(WorkflowFiles.Folder("projects/test/" + name, Project, Core.SharedWorkflowsRoot), null, Core.SharedWorkflowsRoot);

    public StartRunRequest Request(string name, string task = "Der Kaufen-Button reagiert nicht") => new("projects/test/" + name, "project-1", Project, task);

    public Task<RunInfo> Start(string name, string task = "Der Kaufen-Button reagiert nicht", string connection = "alta-1") =>
        Core.Engine.Start(Load(name), Request(name, task), connection);

    public async Task<RunInfo> Until(string runId, Func<RunInfo, bool> reached, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var run = await Core.Engine.Get(runId, true);
            if (reached(run)) return run;
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Waited for: {what}. The run is {run.Status} ({run.Error?.En}), blocks: {string.Join(", ", run.Blocks.Select(b => $"{b.Block}#{b.Round}={b.Status}"))}");
            await Task.Delay(50);
        }
    }

    public async Task Until(Func<bool> reached, string what, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!reached())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Waited for: " + what);
            await Task.Delay(50);
        }
    }

    public static object Script(string id, string? join = null) => new { id, type = "script", file = id + ".ts", join };
    // Who acts in a test unless it says otherwise: a person, with alta in a terminal. A caller that says nothing is none.
    public static readonly RunOrigin Person = new("alta");

    public static object Command(string id, string command, string? join = null) => new { id, type = "command", command, join };
    public static object Wait(string id, params string[] ports) => new { id, type = "wait", ports };
    public static object Agent(string id, string prompt, params string[] ports) => new { id, type = "agent", prompt, ports = ports.Length == 0 ? null : ports };

    // What an agent ends its answer with to choose a port.
    public static string Result(string port, string summary = "erledigt") => $"Fertig.\n```json\n{{\"port\": \"{port}\", \"summary\": \"{summary}\"}}\n```";

    public async ValueTask DisposeAsync()
    {
        await Core.DisposeAsync();
        TestFolders.Delete(folder);
    }
}
