using System.Collections.Concurrent;
using Cocoar.SignalARRR.Server;
using Cocoar.SignalARRR.Server.ExtensionMethods;
using Factory.Contracts;

namespace Factory.Service;

// Sends a request to one connected CodeAlta. False when that one is not connected now.
public interface IAgentTransport
{
    bool TrySend(string connection, AgentRequest request);
}

// The agent turns the service waits for. A request goes to the CodeAlta that started its run, and to no other.
// It stays open until its result arrives: a CodeAlta that connects again is sent what is still open for it.
public sealed class AgentGateway(IAgentTransport transport)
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

public sealed class SignalRAgentTransport(ClientManager clients, ConnectionRegistry registry, ILogger<SignalRAgentTransport> logger) : IAgentTransport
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
        try { await clients.GetTypedMethods<IAgentHost>(connectionId).StartAgent(request); }
        catch (Exception error) { logger.LogWarning("Agent request {Id} was not delivered: {Reason}", request.Id, error.Message); }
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
    private string Instance => registry.InstanceOf(ClientContext.Id) ?? throw new FactoryException("Register the connection first.");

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
    public Task<RunInfo> GetRun(string runId) => Answer(() => core.Engine.Get(runId));
    public Task<RunInfo> Decide(string runId, string block, string port, string? note) => Answer(() => core.Engine.Decide(runId, block, port, note));
    public Task<RunInfo> Retry(string runId, string block) => Answer(() => core.Engine.Retry(runId, block));

    // SignalARRR withholds the message of an exception it does not know. What a caller can act on is
    // sent as an error of the application, which reaches them word for word.
    private static async Task<T> Answer<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (WorkflowException error) { throw new HARRRException("workflow_invalid", error.Message); }
        catch (FactoryException error) { throw new HARRRException("not_possible", error.Message); }
    }
}
