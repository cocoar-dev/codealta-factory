using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Factory.Contracts;
using Factory.Service;

namespace Factory.Tests;

// Stands in for CodeAlta and its plugin: keeps a session per title, sends a prompt into it once, and reports
// the turns that end there after the one a request has seen.
internal sealed class FakeCodeAlta : IClientTransport
{
    private sealed record Turn(string Id, string? Request, bool Ok, string Text);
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
    // What the agent answers to a prompt. null: it is still working, and a test lets it speak with Say.
    public Func<AgentRequest, string?>? Answer;
    public AgentGateway Gateway = null!;
    public string WorktreeRoot = Path.GetTempPath();
    private readonly Dictionary<string, Session> sessions = new();
    private readonly Dictionary<string, AgentRequest> requests = new();
    private int counter;

    public bool TrySend(string connection, AgentRequest request)
    {
        lock (Connected) if (!Connected.Contains(connection)) return false;
        Sent.Enqueue((connection, request));
        Task.Run(() => Handle(request));
        return true;
    }

    private void Handle(AgentRequest request)
    {
        Session session;
        Turn? next;
        lock (sessions)
        {
            requests[request.Id] = request;
            if (!sessions.TryGetValue(request.Title, out session!))
            {
                var worktree = request.Worktree == "new" ? Path.Combine(WorktreeRoot, "worktree-" + ++counter) : request.Worktree == "" ? null : request.Worktree;
                if (request.Worktree == "new") Directory.CreateDirectory(worktree!);
                sessions[request.Title] = session = new Session("session-" + (sessions.Count + 1), worktree);
            }
            if (!session.Turns.Any(t => t.Request == request.Id) && Answer?.Invoke(request) is { } text)
                session.Turns.Add(new Turn("turn-" + ++counter, request.Id, true, text));
            next = Next(session, request);
        }
        Gateway.Started(new AgentSession(request.Id, session.Id, session.Worktree));
        if (next != null) Gateway.Deliver(new AgentTurn(request.Id, session.Id, next.Id, next.Ok, next.Ok ? next.Text : null, next.Ok ? null : next.Text));
    }

    // The turn to report: the one of the prompt, or the first one after the turn the request has seen.
    private static Turn? Next(Session session, AgentRequest request)
    {
        var from = session.Turns.FindIndex(t => t.Request == request.Id);
        if (from < 0) return null;
        if (request.After != null) from = Math.Max(from, session.Turns.FindIndex(t => t.Id == request.After) + 1);
        return from < session.Turns.Count ? session.Turns[from] : null;
    }

    // A turn ends in the session of a request: the answer to its prompt, or what the agent says after the person wrote there.
    public void Say(string request, string text, bool ok = true)
    {
        Session session;
        Turn turn;
        AgentRequest asked;
        lock (sessions)
        {
            asked = requests[request];
            session = sessions[asked.Title];
            turn = new Turn("turn-" + ++counter, session.Turns.Any(t => t.Request == request) ? null : request, ok, text);
            session.Turns.Add(turn);
        }
        Gateway.Deliver(new AgentTurn(request, session.Id, turn.Id, ok, ok ? text : null, ok ? null : text));
    }

    public void Stop(string connection, string id) => Stopped.Enqueue(id);
    public void Notify(string connection, AgentNotice notice) => Notices.Enqueue(notice);
    public void RunChanged(string connection, string runId, string project) => Changes.Enqueue((connection, runId, project));

    public string[] Ids => Sent.Select(s => s.Request.Id).Distinct().ToArray();
    public int SessionCount { get { lock (sessions) return sessions.Count; } }
}

internal sealed class TestFactory : IAsyncDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "factory-tests-" + Guid.NewGuid().ToString("N"));
    public readonly FakeCodeAlta Alta = new();
    public FactoryCore Core { get; private set; }
    public string Project => Path.Combine(folder, "project");

    public TestFactory()
    {
        Directory.CreateDirectory(Project);
        Alta.WorktreeRoot = folder;
        Core = Open();
    }

    private FactoryCore Open()
    {
        var core = new FactoryCore(Path.Combine(folder, "factory.db"), Alta);
        Alta.Gateway = core.Agents;
        return core;
    }

    // The service ends and starts again: what it had in memory is gone, the database stays.
    public async Task Restart()
    {
        await Core.DisposeAsync();
        Core = Open();
        await Core.Engine.ResumeAll();
    }

    public string File(string name) => Path.Combine(Project, name);

    // settings: what the workflow says besides its blocks, such as new { worktree = true }.
    public void Workflow(string name, object? settings, object[] blocks, string[] connections, params (string File, string Code)[] scripts)
    {
        var target = Path.Combine(Project, ".alta", "factory", "workflows", name);
        Directory.CreateDirectory(target);
        var definition = new JsonObject
        {
            ["version"] = 2,
            ["blocks"] = JsonSerializer.SerializeToNode(blocks),
            ["connections"] = JsonSerializer.SerializeToNode(connections.Select(c => c.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Select(p => new { from = p[0].Split('.')[0], port = p[0].Split('.')[1], to = p[2] }))
        };
        foreach (var (key, value) in JsonSerializer.SerializeToNode(settings)?.AsObject().ToArray() ?? []) definition[key] = value?.DeepClone();
        System.IO.File.WriteAllText(Path.Combine(target, "workflow.json"), definition.ToJsonString());
        foreach (var script in scripts) System.IO.File.WriteAllText(Path.Combine(target, script.File), script.Code);
    }

    public void Workflow(string name, object[] blocks, string[] connections, params (string File, string Code)[] scripts) =>
        Workflow(name, null, blocks, connections, scripts);

    public WorkflowDefinition Load(string name) => WorkflowFiles.Load(WorkflowFiles.Folder("projects/test/" + name, Project));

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

    public async Task Until(Func<bool> reached, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!reached())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Waited for: " + what);
            await Task.Delay(50);
        }
    }

    public static object Script(string id, string? join = null) => new { id, type = "script", file = id + ".ts", join };
    public static object Command(string id, string command, string? join = null) => new { id, type = "command", command, join };
    public static object Wait(string id, params string[] ports) => new { id, type = "wait", ports };
    public static object Agent(string id, string prompt, params string[] ports) => new { id, type = "agent", prompt, ports = ports.Length == 0 ? null : ports };

    // What an agent ends its answer with to choose a port.
    public static string Result(string port, string summary = "erledigt") => $"Fertig.\n```json\n{{\"port\": \"{port}\", \"summary\": \"{summary}\"}}\n```";

    public async ValueTask DisposeAsync()
    {
        await Core.DisposeAsync();
        try { Directory.Delete(folder, true); } catch (IOException) { }
    }
}
