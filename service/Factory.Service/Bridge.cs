using System.Collections.Concurrent;
using Cocoar.SignalARRR.Server;
using Cocoar.SignalARRR.Server.ExtensionMethods;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// What the service sends to one connected CodeAlta.
public interface IClientTransport
{
    bool IsConnected(string connection);
    // False when that CodeAlta is not connected now.
    bool TrySend(string connection, AgentRequest request);
    // The three below are told once. Nothing is kept for a CodeAlta that is not connected: a session that is
    // still watched reports turns nobody waits for, a notice is also a question in the canvas, and a canvas
    // reads a run again when it is shown.
    void Stop(string connection, string id);
    void Notify(string connection, AgentNotice notice);
    void RunChanged(string connection, string runId, string project);
    // The channel of the source of a run (IFactoryClient), at the CodeAlta of the run. Each gives null, or false,
    // when that CodeAlta is not connected or the call failed.
    Task<RunSource?> ReadSource(string connection, RunSource source);
    Task<SourceQuestion?> PostQuestion(string connection, RunSource source, string runId, string block, string question, string language, string? questionTag = null);
    Task<SourceAnswer?> ReadAnswer(string connection, RunSource source, SourceQuestion question, string? questionTag = null, bool keepTag = false);
    Task<bool> SettleQuestion(string connection, RunSource source, SourceQuestion question, string? answeredInSession, string? questionTag = null, bool keepTag = false);
    Task<bool> UpdateSourceTags(string connection, RunSource source, string[] add, string[] remove);
    Task<string?> PostSourceComment(string connection, RunSource source, string? marker, string body);
    Task<bool> ArchiveSessions(string connection, string project, string[] sessions);
    Task<EnvironmentValues?> ResolveEnvironment(string connection, string project, string? space, Dictionary<string, string> environment, string use);
}

// The agent sessions the service waits for. A request goes to the CodeAlta that started its run, and to no
// other. It stays open until the next turn of its session arrives: a CodeAlta that connects again is sent
// what is still open for it, and reports from the turn the request names.
// waits, where a block gives it: told when the block has to wait for its CodeAlta, and again when that CodeAlta
// came or went, so that the block says so while it waits (IBlockResults.CodeAlta).
public sealed class AgentGateway(IClientTransport transport)
{
    private sealed record Open(AgentRequest Request, string Connection, Action<AgentSession>? Started, Action? Waits, TaskCompletionSource<AgentTurn> Turn);
    private readonly ConcurrentDictionary<string, Open> open = new();

    public int Count => open.Count;

    // Sends the request and waits for the turn of its session that ends next, after request.After.
    // started is told the session as soon as it is there, and again whenever the request is sent again.
    public Task<AgentTurn> Turn(AgentRequest request, string connection, Action<AgentSession>? started = null, Action? waits = null)
    {
        var entry = new Open(request, connection, started, waits, new(TaskCreationOptions.RunContinuationsAsynchronously));
        open[request.Id] = entry;
        if (!transport.TrySend(connection, request)) waits?.Invoke();
        return entry.Turn.Task;
    }

    // Replaces the open request of the same id, such as with the answer to a question, and sends it. Who waits
    // for its turn goes on waiting, for the same turn.
    public void Resend(AgentRequest request)
    {
        if (!open.TryGetValue(request.Id, out var entry) || !open.TryUpdate(request.Id, entry with { Request = request }, entry)) return;
        transport.TrySend(entry.Connection, request);
    }

    // The connection of a CodeAlta changed: it connected, another one stands for its name now, or it is gone. What
    // is open for it is sent to the connection that is there.
    public void Changed(string connection)
    {
        foreach (var entry in open.Values.Where(e => e.Connection == connection))
        {
            transport.TrySend(connection, entry.Request);
            entry.Waits?.Invoke();
        }
    }

    public void Started(AgentSession session)
    {
        if (open.TryGetValue(session.Id, out var entry)) entry.Started?.Invoke(session);
    }

    // False for a turn nobody waits for, and for the one the request has seen already.
    public bool Deliver(AgentTurn turn)
    {
        if (!open.TryGetValue(turn.Id, out var entry) || turn.Turn != null && turn.Turn == entry.Request.After) return false;
        if (!open.TryRemove(new KeyValuePair<string, Open>(turn.Id, entry))) return false;
        entry.Turn.SetResult(turn);
        return true;
    }

    // The conversation is over: its CodeAlta need not watch the session any longer.
    public void Stop(string id, string connection)
    {
        open.TryRemove(id, out _);
        transport.Stop(connection, id);
    }

    public void Notify(string connection, AgentNotice notice) => transport.Notify(connection, notice);

    // The source is read and a question put there once the CodeAlta of the run is connected, as after a restart of the service.
    public async Task<RunSource?> ReadSource(string connection, RunSource source, CancellationToken cancellation, Action? waits = null)
    {
        await Reachable(connection, cancellation, waits);
        return await transport.ReadSource(connection, source);
    }

    public async Task<SourceQuestion?> PostQuestion(string connection, RunSource source, string runId, string block, string question, string language, string? questionTag,
        CancellationToken cancellation, Action? waits = null)
    {
        await Reachable(connection, cancellation, waits);
        return await transport.PostQuestion(connection, source, runId, block, question, language, questionTag);
    }

    public async Task<string?> PostSourceComment(string connection, RunSource source, string? marker, string body, CancellationToken cancellation, Action? waits = null)
    {
        await Reachable(connection, cancellation, waits);
        return await transport.PostSourceComment(connection, source, marker, body);
    }

    public async Task<bool> UpdateSourceTags(string connection, RunSource source, string[] add, string[] remove, CancellationToken cancellation, Action? waits = null)
    {
        await Reachable(connection, cancellation, waits);
        return await transport.UpdateSourceTags(connection, source, add, remove);
    }

    // Null when that CodeAlta did not answer.
    public async Task<EnvironmentValues?> ResolveEnvironment(string connection, string project, string? space, Dictionary<string, string> environment, string use,
        CancellationToken cancellation, Action? waits = null)
    {
        await Reachable(connection, cancellation, waits);
        return await transport.ResolveEnvironment(connection, project, space, environment, use);
    }

    private async Task Reachable(string connection, CancellationToken cancellation, Action? waits)
    {
        if (transport.IsConnected(connection)) return;
        waits?.Invoke();
        while (!transport.IsConnected(connection)) await Task.Delay(250, cancellation);
        waits?.Invoke();
    }

    // Null also while the CodeAlta of the run is not connected: the next check asks again.
    public Task<SourceAnswer?> ReadAnswer(string connection, RunSource source, SourceQuestion question, string? questionTag = null, bool keepTag = false) =>
        transport.ReadAnswer(connection, source, question, questionTag, keepTag);
    public Task<bool> SettleQuestion(string connection, RunSource source, SourceQuestion question, string? answeredInSession, string? questionTag = null, bool keepTag = false) =>
        transport.SettleQuestion(connection, source, question, answeredInSession, questionTag, keepTag);
}

// Which CodeAlta is behind which connection. A CodeAlta keeps its name over reloads and restarts. Several
// connections can bear one name, as when a second CodeAlta runs on the same profile: the one that registered last
// stands for the name, and when it goes, the one before it does again.
public sealed class ConnectionRegistry
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, List<string>> byInstance = [];
    private readonly Dictionary<string, string> byConnection = [];

    public int Count
    {
        get { lock (gate) return byConnection.Count; }
    }

    public void Add(string instance, string connectionId)
    {
        lock (gate)
        {
            Forget(connectionId);
            if (!byInstance.TryGetValue(instance, out var connections)) byInstance[instance] = connections = [];
            connections.Add(connectionId);
            byConnection[connectionId] = instance;
        }
    }

    // The name this connection stood for: another one stands for it now, or none does. Null when it stood for none.
    public string? Remove(string connectionId)
    {
        lock (gate) return Forget(connectionId);
    }

    private string? Forget(string connectionId)
    {
        if (!byConnection.Remove(connectionId, out var instance)) return null;
        var connections = byInstance[instance];
        var stood = connections[^1] == connectionId;
        connections.Remove(connectionId);
        if (connections.Count == 0) byInstance.Remove(instance);
        return stood ? instance : null;
    }

    public string? ConnectionOf(string instance)
    {
        lock (gate) return byInstance.TryGetValue(instance, out var connections) ? connections[^1] : null;
    }

    public string? InstanceOf(string connectionId)
    {
        lock (gate) return byConnection.GetValueOrDefault(connectionId);
    }
}

public sealed class SignalRClientTransport(ClientManager clients, ConnectionRegistry registry, ILogger<SignalRClientTransport> logger) : IClientTransport
{
    public bool IsConnected(string connection) => registry.ConnectionOf(connection) != null;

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

    public void Stop(string connection, string id) => Tell(connection, client => client.StopAgent(id));
    public void Notify(string connection, AgentNotice notice) => Tell(connection, client => client.Notify(notice));
    public void RunChanged(string connection, string runId, string project) => Tell(connection, client => client.RunChanged(runId, project));

    public Task<RunSource?> ReadSource(string connection, RunSource source) => Ask(connection, client => client.ReadSource(source));
    public Task<SourceQuestion?> PostQuestion(string connection, RunSource source, string runId, string block, string question, string language, string? questionTag = null) =>
        Ask(connection, client => client.PostQuestion(source, runId, block, question, language, questionTag));
    public Task<SourceAnswer?> ReadAnswer(string connection, RunSource source, SourceQuestion question, string? questionTag = null, bool keepTag = false) =>
        Ask(connection, client => client.ReadAnswer(source, question, questionTag, keepTag));

    public async Task<bool> SettleQuestion(string connection, RunSource source, SourceQuestion question, string? answeredInSession, string? questionTag = null, bool keepTag = false) =>
        await Ask<object>(connection, async client =>
        {
            await client.SettleQuestion(source, question, answeredInSession, questionTag, keepTag);
            return true;
        }) != null;


    public async Task<bool> UpdateSourceTags(string connection, RunSource source, string[] add, string[] remove) =>
        await Ask<object>(connection, async client => await client.UpdateSourceTags(source, add, remove) ? true : null) != null;

    public Task<string?> PostSourceComment(string connection, RunSource source, string? marker, string body) =>
        Ask(connection, client => client.PostSourceComment(source, marker, body));

    public async Task<bool> ArchiveSessions(string connection, string project, string[] sessions) =>
        await Ask<object>(connection, async client =>
        {
            await client.ArchiveSessions(project, sessions);
            return true;
        }) != null;

    public Task<EnvironmentValues?> ResolveEnvironment(string connection, string project, string? space, Dictionary<string, string> environment, string use) =>
        Ask<EnvironmentValues>(connection, async client => await client.ResolveEnvironment(project, space, environment, use));

    private async Task<T?> Ask<T>(string connection, Func<IFactoryClient, Task<T?>> ask) where T : class
    {
        if (registry.ConnectionOf(connection) is not { } connectionId) return null;
        try { return await ask(clients.GetTypedMethods<IFactoryClient>(connectionId)); }
        catch (Exception error)
        {
            logger.LogWarning("The source of a run could not be reached through {Connection}: {Reason}", connection, error.Message);
            return null;
        }
    }

    private void Tell(string connection, Func<IFactoryClient, Task> say)
    {
        if (registry.ConnectionOf(connection) is { } connectionId) _ = Send();

        async Task Send()
        {
            try { await say(clients.GetTypedMethods<IFactoryClient>(connectionId)); }
            catch (Exception error) { logger.LogDebug("A message to {Connection} was not delivered: {Reason}", connection, error.Message); }
        }
    }
}

public sealed class FactoryHub(IServiceProvider services, ConnectionRegistry registry, FactoryCore core) : HARRR(services)
{
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        // What was sent to the connection that is gone may be lost with it: the one that stands for its CodeAlta now
        // gets it, and with none left the blocks that wait for that CodeAlta say so.
        if (registry.Remove(Context.ConnectionId) is { } instance) core.Agents.Changed(instance);
        await base.OnDisconnectedAsync(exception);
    }
}

public sealed class FactoryMethods(FactoryCore core, ConnectionRegistry registry, ClientManager? clients = null) : ServerMethods<FactoryHub>, IFactoryService
{
    private string Instance => registry.InstanceOf(ClientContext.Id)
        ?? throw new FactoryException(new("Die Verbindung zuerst anmelden.", "Register the connection first."));

    public Task Register(string instance)
    {
        if (string.IsNullOrWhiteSpace(instance)) throw new InvalidOperationException("Name the instance.");
        registry.Add(instance, ClientContext.Id);
        core.Agents.Changed(instance);
        _ = core.Retention.Reconnected(instance);
        return Task.CompletedTask;
    }


    public Task AgentStarted(AgentSession session)
    {
        core.Agents.Started(session);
        return Task.CompletedTask;
    }

    public Task AgentTurnEnded(AgentTurn turn)
    {
        core.Agents.Deliver(turn);
        return Task.CompletedTask;
    }

    public Task<RunInfo> StartRun(StartRunRequest request) => Answer(async () =>
        await core.Engine.Start(await core.LoadWorkflow(request.Workflow, request.ProjectDirectory), request, Instance));

    public Task<RunInfo[]> ListRuns(string project) => Answer(() => core.Engine.List(project));
    public Task<RunInfo> GetRun(string runId, bool includeOutputs) => Answer(async () =>
        await core.Engine.Get(runId, includeOutputs) with { WorkflowChanged = await core.WorkflowChanged(runId) });

    public Task<InvocationDetail> GetInvocation(string runId, string invocation) =>
        Answer(() => core.Engine.InvocationDetails(runId, invocation, Instance));

    public Task<RunInfo> DecideInInvocation(string runId, InvocationBlockRef step, string port, string? note, string? ticket = null) =>
        Answer(() => core.Engine.DecideInInvocation(runId, step, port, note, Instance, prompt => ReviewInHost(prompt, ticket)));

    public Task<RunInfo> AnswerInInvocation(string runId, InvocationBlockRef step, string answer) =>
        Answer(() => core.Engine.AnswerInInvocation(runId, step, answer, Instance,
            (target, text) => CallingHost().SubmitInvocationAnswer(target, text)));

    public Task<RunInfo> ReviewInvocationAnswer(string runId, InvocationBlockRef step, string ticket) =>
        Answer(() => core.Engine.ReviewInvocationAnswer(runId, step, Instance, prompt => ReviewInHost(prompt, ticket)));

    public Task<InvocationRetryPreview> PreviewRetryInInvocation(string runId, string invocation, InvocationBlockRef? step) =>
        Answer(() => core.Engine.ReviewInvocationRetry(runId, invocation, step, Instance));

    public Task<RunInfo> RetryInInvocation(string runId, string invocation, InvocationBlockRef? step, string confirmation, RunOrigin? by = null) => Answer(async () =>
    {
        if (string.IsNullOrWhiteSpace(confirmation)) throw RunEngine.ReviewDenied();
        await core.Engine.ReviewInvocationRetry(runId, invocation, step, Instance, confirmation, by ?? new RunOrigin("agent"));
        return await core.Engine.Get(runId, false);
    });

    public Task<StopReviewPreview> PreviewStopReview(string runId, string? invocation) =>
        Answer(() => core.Engine.PreviewStopReview(runId, invocation, Instance));

    public Task<RunInfo> ReviewStop(string runId, string? invocation, string ticket) => Answer(async () =>
    {
        var instance = Instance;
        var preview = await core.Engine.PreviewStopReview(runId, invocation, instance);
        if (preview.UnsettledChildren.Length > 0) throw new InvalidOperationException("Review each unsettled invocation before reviewing its parent stop.");
        var reason = await ReviewInHost(new("stop-work", runId, invocation, $"Stopped at {preview.EndedAt:O}", preview.OpenCalls, true), ticket);
        if (string.IsNullOrWhiteSpace(reason)) throw RunEngine.ReviewDenied();
        var review = new StopReview("host-ui:" + instance, reason, preview.OpenCalls, preview.EndedAt);
        if (invocation == null) await core.Engine.ConfirmRootStopped(runId, review);
        else await core.Engine.ConfirmInvocationStopped(runId, invocation, review);
        return await core.Engine.Get(runId, false);
    });

    public Task<MergeReviewItem[]> ListMergeReviews(string runId) => Answer(() => core.Engine.MergeReviews(runId, Instance));
    public Task<RunInfo> ReviewMerge(string runId, string call, bool applied, string ticket) =>
        Answer(() => core.Engine.ReviewMerge(runId, call, applied, Instance, prompt => ReviewInHost(prompt, ticket)));

    // The request does not carry a person, reason or receipt. Ask the authenticated calling
    // plugin over its live transport; the only positive path comes from its native UI.
    private IFactoryClient CallingHost() => clients?.GetTypedMethods<IFactoryClient>(ClientContext.Id) ?? throw RunEngine.ReviewDenied();

    private async Task<string?> ReviewInHost(HumanReviewPrompt prompt, string? ticket)
    {
        if (string.IsNullOrEmpty(ticket)) return null;
        var connection = ClientContext.Id;
        var instance = Instance;
        var review = await CallingHost().ReviewInHost(prompt with { Ticket = ticket }).WaitAsync(TimeSpan.FromMinutes(3));
        return registry.InstanceOf(connection) == instance ? review : null;
    }

    public Task<string?> GetBlockOutput(string runId, string block, int round) => Answer(() => core.Engine.GetBlockOutput(runId, block, round));

    public Task<PresetSummary[]> ListAgentPresets(string projectDirectory) => Answer(() => Task.FromResult(
        Presets.List(Presets.ForProject(projectDirectory, core.SharedWorkflowsRoot))
            .Select(p => new PresetSummary(p.Name, p.Origin, p.Path, p.Version, p.Prompt, p.DisplayName, p.Description, p.Ports, p.Outputs, p.Profile,
                p.ModelProfile, p.Model, p.Tier, p.Reasoning, p.Report, p.Source)).ToArray()));

    public Task<WorkflowSummary[]> ListWorkflows(string projectDirectory) => Answer(async () =>
    {
        var profiles = await core.Models.Names();
        return WorkflowFiles.AllNames(projectDirectory, core.SharedWorkflowsRoot).Select(name =>
        {
            var (definition, errors, _, _) = WorkflowFiles.Read(WorkflowFiles.FolderOf(projectDirectory, name, core.SharedWorkflowsRoot), profiles, core.SharedWorkflowsRoot,
                WorkflowFiles.Root(projectDirectory));
            return new WorkflowSummary(name, definition.DisplayName, errors.Length, Subflows.ExitsOf(definition), definition.Sources, definition.Inputs, definition.Repos);
        }).ToArray();
    });

    // Inspect shared files once, separately from the projects. Subflows are workflows in the same roots.
    public Task<WorkflowFormat[]> ListWorkflowFormats(string? projectDirectory) => Answer(() =>
        Task.FromResult(WorkflowFormatsPolicy.Inventory(projectDirectory, core.SharedWorkflowsRoot)));

    public Task<WorkflowMigrationInventory> ListWorkflowMigrationNeeds(string projectDirectory) => Answer(() =>
        Task.FromResult(WorkflowFormatsPolicy.Needed(projectDirectory, core.SharedWorkflowsRoot)));

    public Task<WorkflowFormats> GetWorkflowFormats(string projectDirectory, string? name) =>
        Answer(() => Task.FromResult(WorkflowFormatsPolicy.Describe(projectDirectory, name, core.SharedWorkflowsRoot)));

    public Task<string> GetWorkflowSchema(int version) => Answer(() => Task.FromResult(WorkflowFormatsPolicy.Schema(version)));

    public Task<MigrationResult[]> MigrateWorkflows(string projectDirectory, string? name, string? confirmation, int? target) =>
        Answer(async () => WorkflowMigrations.Production.Run(projectDirectory, core.Home, await core.Models.Names(), name, confirmation, target));

    public Task<MigrationResult[]> MigrateWorkflowDraft(string projectDirectory, string name, string draft, string? confirmation, int? target, string[] reviewed) =>
        Answer(async () => WorkflowMigrations.Production.Run(projectDirectory, core.Home, await core.Models.Names(), name, confirmation, target, draft, reviewed));

    public Task<WorkflowDocument> ReadWorkflow(string projectDirectory, string name) => Answer(async () =>
    {
        var folder = WorkflowFiles.FolderOf(projectDirectory, name, core.SharedWorkflowsRoot);
        // Checked as a run of this project would start it: a shared workflow takes the project's presets and subflows first.
        var (definition, errors, version, text) = WorkflowFiles.Read(folder, await core.Models.Names(), core.SharedWorkflowsRoot, WorkflowFiles.Root(projectDirectory));
        return new WorkflowDocument(name, version, text, errors, ModuleTypes.Declarations, Path.GetFullPath(folder),
            !WorkflowFormatsPolicy.CanWrite(definition.Version));
    });

    public Task<SaveResult> SaveWorkflow(string projectDirectory, string name, string definition, string? expectedVersion) =>
        Answer(async () => WorkflowFiles.Save(projectDirectory, name, definition, expectedVersion, await core.Models.Names(), core.SharedWorkflowsRoot));

    public Task<SaveResult> ExtractWorkflow(string projectDirectory, string parent, string child, string expectedVersion, string parentDraft, string childDraft) =>
        Answer(async () => WorkflowFiles.Extract(projectDirectory, parent, child, expectedVersion, parentDraft, childDraft,
            await core.Models.Names(), core.SharedWorkflowsRoot));

    public Task DeleteWorkflow(string projectDirectory, string name) => Answer(() =>
    {
        WorkflowFiles.Delete(projectDirectory, name, core.SharedWorkflowsRoot);
        return Task.FromResult(true);
    });

    public Task RenameWorkflow(string projectDirectory, string name, string newName) => Answer(() =>
    {
        WorkflowFiles.Rename(projectDirectory, name, newName, core.SharedWorkflowsRoot);
        return Task.FromResult(true);
    });

    public Task<string> DuplicateWorkflow(string projectDirectory, string name) =>
        Answer(() => Task.FromResult(WorkflowFiles.Duplicate(projectDirectory, name, core.SharedWorkflowsRoot)));




    public Task<ModelProfile[]> ListModelProfiles() => Answer(() => core.Models.List());
    public Task<ModelProfile[]> SaveModelProfile(ModelProfile profile, string? previous) => Answer(() => core.Models.Save(profile, previous));
    public Task<ModelProfile[]> DeleteModelProfile(string name) => Answer(() => core.Models.Delete(name));
    public Task<RunReport> GetReport(string runId) => Answer(() => core.Engine.Report(runId));
    // A decision says who makes it: a caller that does not is taken for the session of an agent, which a wait block refuses.
    public Task<RunInfo> Decide(string runId, string block, string port, string? note, int? round = null, RunOrigin? by = null) =>
        Answer(() => core.Engine.Decide(runId, block, port, note, round, by ?? new RunOrigin("agent")));
    public Task<RunInfo> Retry(string runId, string block, bool fromStart = false, RunOrigin? by = null, int? round = null) =>
        Answer(() => core.Engine.Retry(runId, block, fromStart, by, round));
    public Task<RunInfo> Cancel(string runId, string? note = null, RunOrigin? by = null, StartRunRequest? replacement = null) =>
        Answer(async () => replacement == null ? await core.Engine.Cancel(runId, note, by)
            : await core.Engine.Restart(runId, await core.LoadWorkflow(replacement.Workflow, replacement.ProjectDirectory), replacement, Instance));
    // A caller that does not say who it is is taken for the session of an agent, which does not lift the pause of a person.
    public Task<RunInfo> Pause(string runId, string? note = null, RunOrigin? by = null) => Answer(() => core.Engine.Pause(runId, note, by ?? new RunOrigin("agent")));
    public Task<RunInfo> Unpause(string runId, RunOrigin? by = null) => Answer(() => core.Engine.Unpause(runId, by ?? new RunOrigin("agent")));
    public Task<RunInfo> SetVerdict(string runId, string verdict, string? note = null, RunOrigin? by = null) => Answer(() => core.Engine.SetVerdict(runId, verdict, note, by));
    public Task<string> GetStats(string project, string? workflow = null, int days = 0, string? group = null, string? from = null, string? to = null, string? run = null) =>
        Answer(() => core.Engine.Stats(project, workflow, days, group, from, to, run));
    public Task<RunInfo> CleanupWorktree(string runId) => Answer(() => core.Engine.CleanupWorktree(runId));
    public Task<Checkpoint> CreateCheckpoint(string runId, string? label = null, RunOrigin? by = null) =>
        Answer(async () => (await core.Engine.Checkpoint(runId, "manual", label, by ?? new RunOrigin("agent")))!);

    // The workflow is read from the folder of the project of the run, never from a folder a caller names. The preview
    // reads it also when it does not migrate, to say how it differs from the version of the run; continuing reads it
    // only to migrate, so that a run goes on with its own version whether the file loads or not. Without migrating, a
    // file that cannot be read is why migrating would not do, as one that does not load; migrating, it fails the preview.
    public Task<ContinuePreview> PreviewContinue(string runId, string workflow, Dictionary<string, string>? inputs = null, RunOrigin? by = null, string[]? from = null,
        bool fresh = false, BlockMap[]? map = null, string[]? reset = null, bool migrate = false) => Answer(async () =>
    {
        var directory = await core.Engine.ProjectDirectory(runId);
        var folder = Path.GetFullPath(WorkflowFiles.Folder(workflow, directory, core.SharedWorkflowsRoot));
        WorkflowDefinition? now = null;
        Message[] faults = [];
        try { now = await core.LoadWorkflow(workflow, directory); }
        catch (WorkflowException error) { faults = error.Errors.ToArray(); }
        catch (Exception error) when (!migrate && error is IOException or UnauthorizedAccessException)
        {
            faults = [new Message($"Der Workflow lässt sich nicht lesen: {error.Message}", $"The workflow cannot be read: {error.Message}")];
        }
        return await core.Engine.ContinuePreview(runId, workflow, folder, now, faults, inputs, by ?? new RunOrigin("agent"), from, fresh, map, reset, migrate);
    });

    public Task<RunInfo> ContinueRun(ContinueRunRequest request) => Answer(async () =>
    {
        var directory = await core.Engine.ProjectDirectory(request.RunId);
        return await core.Engine.Continue(request with { Origin = request.Origin ?? new RunOrigin("agent") },
            request.Migrate ? await core.LoadWorkflow(request.Workflow, directory) : null,
            Path.GetFullPath(WorkflowFiles.Folder(request.Workflow, directory, core.SharedWorkflowsRoot)), Instance);
    });
    // A caller that does not say who it is is taken for the session of an agent, which resets no counter.
    public Task<ReturnsReset> ResetReturns(string runId, string port, RunOrigin? by = null) => Answer(() => core.Engine.ResetReturns(runId, port, by ?? new RunOrigin("agent")));
    public Task DeleteRun(string runId) => Answer(async () => { await core.Engine.DeleteRun(runId); return true; });
    public Task<RunCleanup> CleanupRuns(string project, int days) => Answer(() => core.Retention.Sweep(string.IsNullOrEmpty(project) ? null : project, Math.Max(0, days)));

    public Task<ServiceStatus> Status() => Answer(async () =>
    {
        await using var db = core.Store.Open();
        var runs = await db.Runs.AsNoTracking().Select(r => new { r.Id, r.Project, r.ProjectDirectory, r.Status, r.CreatedAt, Paused = r.Pause != null }).ToListAsync();
        var active = runs.Where(r => r.Status is RunStatus.Running or RunStatus.Blocked).Select(r => r.Id).ToList();
        var rounds = (await db.Blocks.AsNoTracking().Where(b => active.Contains(b.RunId))
            .Select(b => new BlockRow { RunId = b.RunId, InvocationId = b.InvocationId, BlockId = b.BlockId,
                Round = b.Round, CallAttempt = b.CallAttempt, Status = b.Status }).ToListAsync()).ToLookup(r => r.RunId);
        var scopes = (await db.Invocations.AsNoTracking().Where(i => active.Contains(i.RunId))
            .Select(i => new FlowInvocationRow { RunId = i.RunId, Id = i.Id, ParentId = i.ParentId, BlockId = i.BlockId,
                Round = i.Round, Attempt = i.Attempt, Status = i.Status }).ToListAsync()).ToLookup(i => i.RunId);
        var stuck = new HashSet<string>();
        foreach (var run in runs.Where(r => r.Status is RunStatus.Running or RunStatus.Blocked))
        {
            var live = RunEngine.ActiveInvocationAttempts(scopes[run.Id], rounds[run.Id]);
            // Count all current rounds (including simultaneous rounds of the same block), not an old child attempt.
            if (rounds[run.Id].Any(row => (row.InvocationId == "" || live.ContainsKey(row.InvocationId)) &&
                    row.Status is BlockStatus.Asking or BlockStatus.Waiting or BlockStatus.Failed) ||
                run.Paused && RunEngine.InvocationWork(live, rounds[run.Id]).Length == 0) stuck.Add(run.Id);
        }
        var projects = runs.GroupBy(r => r.Project).Select(g => new ProjectRuns(g.Key, g.First().ProjectDirectory,
            g.Count(r => r.Status is RunStatus.Running or RunStatus.Blocked && !stuck.Contains(r.Id)), g.Count(r => stuck.Contains(r.Id)),
            g.Count(r => r.Status == RunStatus.Finished), g.Count(r => r.Status == RunStatus.Cancelled),
            DateTime.SpecifyKind(g.Min(r => r.CreatedAt), DateTimeKind.Utc).ToString("O"))).OrderBy(p => p.Directory).ToArray();
        var database = new FileInfo(Path.Combine(core.Home, "factory.db"));
        return new ServiceStatus(FactoryVersion.Value, DateTime.SpecifyKind(core.StartedAt, DateTimeKind.Utc).ToString("O"), registry.Count, core.Agents.Count,
            core.Home, database.Exists ? database.Length : 0, projects);
    });

    // SignalARRR withholds the message of an exception it does not know. What a caller can act on is
    // sent as an error of the application, which reaches them word for word.
    private static async Task<T> Answer<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (WorkflowException error) { throw new HARRRException("workflow_invalid", error.Text.ToWire()); }
        catch (FactoryException error) { throw new HARRRException("not_possible", error.Text.ToWire()); }
    }
}
