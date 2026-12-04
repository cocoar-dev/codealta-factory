using System.Collections.Concurrent;
using Cocoar.SignalARRR.Server;
using Cocoar.SignalARRR.Server.ExtensionMethods;
using Factory.Contracts;

namespace Factory.Service;

// What the service sends to one connected CodeAlta.
public interface IClientTransport
{
    // False when that CodeAlta is not connected now.
    bool TrySend(string connection, AgentRequest request);
    // Says that what is saved of a run changed. Nothing is kept for a CodeAlta that is not connected.
    void RunChanged(string connection, string runId, string project);
}

// The agent turns the service waits for. A request goes to the CodeAlta that started its run, and to no other.
// It stays open until its result arrives: a CodeAlta that connects again is sent what is still open for it.
public sealed class AgentGateway(IClientTransport transport)
{
    private sealed record Open(AgentRequest Request, string Connection, TaskCompletionSource<AgentResult> Completion);
    private readonly ConcurrentDictionary<string, Open> open = new();

    public int Count => open.Count;

    public Task<AgentResult> Ask(AgentRequest request, string connection)
    {
        var entry = open.GetOrAdd(request.Id, _ => new Open(request, connection, new(TaskCreationOptions.RunContinuationsAsynchronously)));
        transport.TrySend(entry.Connection, entry.Request);
        return entry.Completion.Task;
    }

    public void Connected(string connection)
    {
        foreach (var entry in open.Values.Where(e => e.Connection == connection)) transport.TrySend(connection, entry.Request);
    }

    public bool Complete(AgentResult result)
    {
        if (!open.TryRemove(result.Id, out var entry)) return false;
        entry.Completion.SetResult(result);
        return true;
    }
}

// Which CodeAlta is behind which connection. A CodeAlta keeps its name over reloads and restarts.
public sealed class ConnectionRegistry
{
    private readonly ConcurrentDictionary<string, string> byInstance = new();
    private readonly ConcurrentDictionary<string, string> byConnection = new();

    public int Count => byInstance.Count;

    public void Add(string instance, string connectionId)
    {
        byInstance[instance] = connectionId;
        byConnection[connectionId] = instance;
    }

    public void Remove(string connectionId)
    {
        if (byConnection.TryRemove(connectionId, out var instance)) byInstance.TryRemove(new KeyValuePair<string, string>(instance, connectionId));
    }

    public string? ConnectionOf(string instance) => byInstance.GetValueOrDefault(instance);
    public string? InstanceOf(string connectionId) => byConnection.GetValueOrDefault(connectionId);
}

public sealed class SignalRClientTransport(ClientManager clients, ConnectionRegistry registry, ILogger<SignalRClientTransport> logger) : IClientTransport
{
    public bool TrySend(string connection, AgentRequest request)
    {
        if (registry.ConnectionOf(connection) is not { } connectionId) return false;
        _ = Send(connectionId, request);
        return true;
    }

    private async Task Send(string connectionId, AgentRequest request)
    {
        // A request that is lost on the way stays open and is sent again when its CodeAlta connects.
        try { await clients.GetTypedMethods<IFactoryClient>(connectionId).StartAgent(request); }
        catch (Exception error) { logger.LogWarning("Agent request {Id} was not delivered: {Reason}", request.Id, error.Message); }
    }

    public void RunChanged(string connection, string runId, string project)
    {
        if (registry.ConnectionOf(connection) is { } connectionId) _ = Tell(connectionId, runId, project);
    }

    private async Task Tell(string connectionId, string runId, string project)
    {
        // A canvas reads a run again when it is shown or reconnects, so a lost notice is not sent again.
        try { await clients.GetTypedMethods<IFactoryClient>(connectionId).RunChanged(runId, project); }
        catch (Exception error) { logger.LogDebug("Run {Id}: the change was not announced: {Reason}", runId, error.Message); }
    }
}

public sealed class FactoryHub(IServiceProvider services, ConnectionRegistry registry) : HARRR(services)
{
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Remove(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}

public sealed class FactoryMethods(FactoryCore core, ConnectionRegistry registry) : ServerMethods<FactoryHub>, IFactoryService
{
    private string Instance => registry.InstanceOf(ClientContext.Id)
        ?? throw new FactoryException(new("Die Verbindung zuerst anmelden.", "Register the connection first."));

    public Task Register(string instance)
    {
        if (string.IsNullOrWhiteSpace(instance)) throw new InvalidOperationException("Name the instance.");
        registry.Add(instance, ClientContext.Id);
        core.Agents.Connected(instance);
        return Task.CompletedTask;
    }

    public Task AgentCompleted(AgentResult result)
    {
        core.Agents.Complete(result);
        return Task.CompletedTask;
    }

    public Task<RunInfo> StartRun(StartRunRequest request) => Answer(() =>
        core.Engine.Start(WorkflowFiles.Load(WorkflowFiles.Folder(request.Workflow, request.ProjectDirectory)), request, Instance));

    public Task<RunInfo[]> ListRuns(string project) => Answer(() => core.Engine.List(project));
    public Task<RunInfo> GetRun(string runId, bool includeOutputs) => Answer(() => core.Engine.Get(runId, includeOutputs));
    public Task<string?> GetBlockOutput(string runId, string block, int round) => Answer(() => core.Engine.GetBlockOutput(runId, block, round));

    public Task<WorkflowSummary[]> ListWorkflows(string projectDirectory) => Answer(() => Task.FromResult(WorkflowFiles.Names(projectDirectory).Select(name =>
    {
        var (definition, errors, _, _) = WorkflowFiles.Read(WorkflowFiles.FolderOf(projectDirectory, name));
        return new WorkflowSummary(name, definition.DisplayName, errors.Length);
    }).ToArray()));

    public Task<WorkflowDocument> ReadWorkflow(string projectDirectory, string name) => Answer(() =>
    {
        var (_, errors, version, text) = WorkflowFiles.Read(WorkflowFiles.FolderOf(projectDirectory, name));
        return Task.FromResult(new WorkflowDocument(name, version, text, errors, ModuleTypes.Declarations));
    });

    public Task<SaveResult> SaveWorkflow(string projectDirectory, string name, string definition, string? expectedVersion) =>
        Answer(() => Task.FromResult(WorkflowFiles.Save(projectDirectory, name, definition, expectedVersion)));
    public Task<RunInfo> Decide(string runId, string block, string port, string? note) => Answer(() => core.Engine.Decide(runId, block, port, note));
    public Task<RunInfo> Retry(string runId, string block) => Answer(() => core.Engine.Retry(runId, block));

    // SignalARRR withholds the message of an exception it does not know. What a caller can act on is
    // sent as an error of the application, which reaches them word for word.
    private static async Task<T> Answer<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (WorkflowException error) { throw new HARRRException("workflow_invalid", error.Text.ToWire()); }
        catch (FactoryException error) { throw new HARRRException("not_possible", error.Text.ToWire()); }
    }
}
