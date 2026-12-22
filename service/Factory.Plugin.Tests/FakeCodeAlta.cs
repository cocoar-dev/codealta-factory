using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodeAlta.Plugins.Abstractions;
using Factory.Tests;

namespace Factory.Plugin.Tests;

// Stands in for the alta commands of CodeAlta that the plugin calls, with their JSONL records: projects, sessions
// with their turns, tasks and issues. A prompt sent into a session starts a turn; Answer says how it ends.
internal sealed class FakeCodeAlta : IPluginAltaService
{
    public sealed record Project(string Id, string Slug, string Path, string? DefaultBranch = "main");
    public sealed record Call(string[] Args, string? Stdin, string? SourceProject);

    public sealed class Session(string id, string project, string title, string? worktree, string[] createdWith)
    {
        public string Id => id;
        public string Project => project;
        public string Title => title;
        public string? Worktree => worktree;
        public string[] CreatedWith => createdWith;
        public bool SubSessions { get; set; } = true;
        public bool Busy { get; set; }
        public bool Archived { get; set; }
        // The session that started it.
        public string? Parent { get; set; }
        // runId, prompt, status, final answer
        public List<(string Run, string Prompt, string Status, string? Answer)> Turns { get; } = [];
        // The calls of alta its agent made: the turn, what it ran, and what it gave the command to read.
        public List<(string Run, string[] Args, string? Stdin)> Made { get; } = [];
    }

    private readonly object gate = new();
    private int turns;
    public readonly List<Project> Projects = [];
    public readonly List<Session> Sessions = [];
    public readonly ConcurrentQueue<Call> Calls = new();
    public readonly Dictionary<string, JsonObject> Tasks = [];
    public readonly Dictionary<int, JsonObject> Issues = [];
    // The sessions with a command of their own that still runs in the background.
    public readonly ConcurrentDictionary<string, bool> Jobs = new();
    // The final answer of the turn a prompt starts; null: the turn goes on until a test ends it with Finish.
    public Func<string, string?> Answer = _ => null;
    public Func<Call, Task<PluginAltaCommandResult?>>? BeforeCall;

    public string[][] Sent(string session) => Calls.Where(c => c.Args is ["session", "send", var s, ..] && s == session).Select(c => c.Args).ToArray();

    public Session Add(string project, string title, string? worktree = null)
    {
        lock (gate)
        {
            var session = new Session("session-" + (Sessions.Count + 1), project, title, worktree, []);
            Sessions.Add(session);
            return session;
        }
    }

    // A person writes in the session, and the agent answers in a turn of its own.
    public void Say(Session session, string prompt, string answer)
    {
        lock (gate) session.Turns.Add(("turn-" + ++turns, prompt, "completed", answer));
    }

    // The agent runs a command of alta in the last turn of its session.
    public void Runs(Session session, string[] args, string? stdin = null)
    {
        lock (gate) session.Made.Add((session.Turns[^1].Run, args, stdin));
    }

    // A turn of the session that has not ended, ends with this answer.
    public void Finish(Session session, string? answer, string status = "completed")
    {
        lock (gate)
        {
            var open = session.Turns.FindLastIndex(t => t.Status == "running");
            session.Turns[open] = session.Turns[open] with { Status = status, Answer = answer };
        }
    }

    public async ValueTask<PluginAltaCommandResult> InvokeAsync(IReadOnlyList<string> args, string? stdin, PluginAltaInvocationOptions? options, CancellationToken cancellationToken)
    {
        var call = new Call(args.ToArray(), stdin, options?.SourceProjectId);
        Calls.Enqueue(call);
        try
        {
            if (BeforeCall is { } before && await before(call) is { } result) return result;
            lock (gate) return Ok(Handle(call.Args, stdin));
        }
        catch (AltaError error)
        {
            return new PluginAltaCommandResult
            {
                ExitCode = 1, TranscriptJsonl = Row("alta.error", new { code = error.Code, message = error.Message })
            };
        }
    }

    private sealed class AltaError(string code, string message) : Exception(message)
    {
        public string Code => code;
    }

    private static PluginAltaCommandResult Ok(IEnumerable<string> rows) =>
        new() { ExitCode = 0, TranscriptJsonl = string.Join('\n', rows.Prepend(Row("alta.result", new { exitCode = 0 }))) };

    private static string Row(string type, object fields)
    {
        var row = JsonSerializer.SerializeToNode(fields, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();
        row["type"] = type;
        return row.ToJsonString();
    }

    private static string? Option(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    private Session SessionOf(string id) =>
        Sessions.FirstOrDefault(s => s.Id == id) ?? throw new AltaError("session.notFound", "Session '" + id + "' was not found.");

    private IEnumerable<string> Handle(string[] args, string? stdin)
    {
        switch (args)
        {
            case ["project", "show", var reference]:
                var project = Projects.FirstOrDefault(p => p.Id == reference || p.Slug == reference || p.Path == reference)
                    ?? throw new AltaError("project.notFound", $"Project '{reference}' was not found.");
                return [Row("alta.project.detail", new { projectId = project.Id, slug = project.Slug, projectPath = project.Path, project.DefaultBranch })];

            case ["session", "list", ..]:
                var listed = Option(args, "--project");
                return Sessions.Where(s => s.Project == listed).Select(s => Row("alta.session.item", new { sessionId = s.Id, title = s.Title }));

            case ["session", "create", ..]:
                var worktree = args.Contains("--worktree") ? TestFolders.New("worktree")
                    : Option(args, "--worktree-path");
                if (worktree != null) Directory.CreateDirectory(worktree);
                var created = new Session("session-" + (Sessions.Count + 1), Option(args, "--project")!, Option(args, "--title")!, worktree, args);
                Sessions.Add(created);
                return [Row("alta.session.created", new { sessionId = created.Id, worktreeDirectory = created.Worktree })];

            case ["session", "status", var id]:
                var status = SessionOf(id);
                return [Row("alta.session.status", new
                {
                    sessionId = id, isRunning = status.Busy || status.Turns.Any(t => t.Status == "running"), queuedPromptCount = 0,
                    options = new { subSessions = status.SubSessions }
                })];

            case ["session", "archive", var archived]:
                SessionOf(archived).Archived = true;
                return [Row("alta.session.archived", new { sessionId = archived })];

            case ["session", "send", var id, ..]:
                var into = SessionOf(id);
                var run = "turn-" + ++turns;
                var answer = Answer(stdin ?? "");
                into.Turns.Add((run, stdin ?? "", answer == null ? "running" : "completed", answer));
                return [Row("alta.session.submitted", new { sessionId = id, runId = run })];

            case ["session", "turns", var id, ..]:
                return SessionOf(id).Turns.Select((t, i) => Row("alta.session.turn", new
                {
                    turn = i + 1, runId = t.Run, prompt = t.Prompt, status = t.Status,
                    // Each turn takes a second and a half, and an hour passes until the next one.
                    startedAt = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero).AddHours(i),
                    endedAt = t.Status == "running" ? (DateTimeOffset?)null : new DateTimeOffset(2026, 12, 1, 8, 0, 1, 500, TimeSpan.Zero).AddHours(i)
                }));

            case ["session", "tail", var id, ..]:
                return SessionOf(id).Made.Select((call, i) => Row("alta.session.event", new
                {
                    source = new { kind = "backend", runId = call.Run }, metadata = new { activityId = "call-" + i, subject = "alta " + string.Join(' ', call.Args) }
                })).ToArray();

            case ["session", "tool", var id, var activity, ..]:
                var made = SessionOf(id).Made[int.Parse(activity["call-".Length..])];
                return [Row("alta.session.tool", new { sessionId = id, activityId = activity, arguments = JsonSerializer.Serialize(new { args = made.Args, stdin = made.Stdin }) })];

            case ["session", "children", var id, "--recursive"]:
                SessionOf(id);
                IEnumerable<Session> Below(string parent) => Sessions.Where(s => s.Parent == parent).SelectMany(s => Below(s.Id).Prepend(s));
                return Below(id).Select(s => Row("alta.session.item", new { sessionId = s.Id, title = s.Title, parentSessionId = s.Parent, isRunning = s.Busy || s.Turns.Any(t => t.Status == "running") })).Append(Row("alta.session.children.summary", new { })).ToArray();

            case ["session", "report", _, var second, ..] when !second.StartsWith("--", StringComparison.Ordinal):
                // Several sessions: one that is gone has a row that says so.
                var ids = args.Skip(2).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
                return ids.SelectMany(each => Sessions.Any(s => s.Id == each) ? Handle(["session", "report", each, .. args.Skip(2 + ids.Length)], null)
                    : [Row("alta.session.report.item", new { sessionId = each, status = "not_found" })]).ToArray();

            case ["session", "report", var id, ..]:
                var last = SessionOf(id).Turns.LastOrDefault(t => t.Status == "completed");
                // As CodeAlta reports the last turn, or with --scope session all of them: the last answer, and with
                // metrics what the turns cost.
                var of = Option(args, "--scope") == "session" ? SessionOf(id).Turns.Count(t => t.Status != "running") : 1;
                return [Row("alta.session.report.item", new
                {
                    sessionId = id, finalAnswer = new { text = last.Answer }, modelSelection = new { modelRef = "fake:chosen@low" },
                    metrics = Option(args, "--include")!.Contains("metrics") ? new
                    {
                        toolCallCount = 4 * of, durationMs = 3600000.5 * of,
                        currentUsage = new { lastOperation = new { model = "fake-answered" } },
                        providerOperations = new { operationCount = 2 * of, inputTokens = 1200 * of, outputTokens = 300 * of, cachedInputTokens = 1000 * of, reasoningTokens = 40 * of, cost = 0.02 * of, costUnit = "USD" }
                    } : null
                })];

            case ["job", "list", "--all"]:
                return Jobs.Keys.Select(of => Row("alta.job", new { id = "job-1", state = "running", sessionId = of })).ToArray();

            case ["job", "list", ..]:
                return Jobs.ContainsKey(Option(args, "--session")!) ? [Row("alta.job", new { id = "job-1", state = "running" })] : [];

            case ["task", "show", var task, ..]:
                return Tasks.TryGetValue(task, out var row) ? [Row("alta.task", row)] : throw new AltaError("task.notFound", "Task '" + task + "' was not found.");

            case ["issue", "show", var number, ..]:
                return Issues.TryGetValue(int.Parse(number), out var issue) ? [Row("alta.issue", issue)] : throw new AltaError("issue.notFound", "Issue " + number + " was not found.");

            default:
                throw new AltaError("command.unknown", "The fake does not know: " + string.Join(' ', args));
        }
    }
}
