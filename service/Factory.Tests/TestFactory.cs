using System.Collections.Concurrent;
using System.Text.Json;
using Factory.Contracts;
using Factory.Service;

namespace Factory.Tests;

// Stands in for CodeAlta: receives the agent requests and answers them when a test says so.
internal sealed class FakeCodeAlta : IClientTransport
{
    public readonly ConcurrentQueue<(string Connection, AgentRequest Request)> Sent = new();
    public readonly ConcurrentQueue<(string Connection, string Run, string Project)> Changes = new();
    public readonly HashSet<string> Connected = ["alta-1"];
    public Func<AgentRequest, string?>? Answer;
    public AgentGateway Gateway = null!;

    public bool TrySend(string connection, AgentRequest request)
    {
        lock (Connected) if (!Connected.Contains(connection)) return false;
        Sent.Enqueue((connection, request));
        if (Answer?.Invoke(request) is { } text) Task.Run(() => Gateway.Complete(new AgentResult(request.Id, true, text, "session-" + request.Id, null)));
        return true;
    }

    public void RunChanged(string connection, string runId, string project) => Changes.Enqueue((connection, runId, project));

    public string[] Ids => Sent.Select(s => s.Request.Id).Distinct().ToArray();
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

    public void Workflow(string name, object[] blocks, string[] connections, params (string File, string Code)[] scripts)
    {
        var target = Path.Combine(Project, ".alta", "factory", "workflows", name);
        Directory.CreateDirectory(target);
        var definition = new
        {
            version = 2,
            blocks,
            connections = connections.Select(c => c.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Select(p => new { from = p[0].Split('.')[0], port = p[0].Split('.')[1], to = p[2] })
        };
        System.IO.File.WriteAllText(Path.Combine(target, "workflow.json"), JsonSerializer.Serialize(definition));
        foreach (var script in scripts) System.IO.File.WriteAllText(Path.Combine(target, script.File), script.Code);
    }

    public WorkflowDefinition Load(string name) => WorkflowFiles.Load(WorkflowFiles.Folder("projects/test/" + name, Project));

    public Task<RunInfo> Start(string name, string task = "Der Kaufen-Button reagiert nicht", string connection = "alta-1") =>
        Core.Engine.Start(Load(name), new StartRunRequest("projects/test/" + name, "project-1", Project, task), connection);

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

    public async ValueTask DisposeAsync()
    {
        await Core.DisposeAsync();
        try { Directory.Delete(folder, true); } catch (IOException) { }
    }
}
