using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Elsa.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Activities.Flowchart.Activities;
using Elsa.Workflows.Activities.Flowchart.Extensions;
using Elsa.Workflows.Activities.Flowchart.Models;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.State;
using Activity = Elsa.Workflows.Activity;
using Endpoint = Elsa.Workflows.Activities.Flowchart.Models.Endpoint;

namespace Factory.Service;

// Where a graph execution stands after Elsa took a step: its state to keep, the blocks that wait (one entry per
// waiting execution), and whether it reached its end.
public sealed record FlowPosition(string State, string[] Waiting, bool Finished, string? Incident)
{
    internal FlowBookmark[] Bookmarks { get; init; } = [];
}

internal sealed record FlowBookmark(string InstanceId, string Id, string BlockId);

// A token the engine holds: laid on the connection From.Port -> To by the result of From.
public sealed record EngineToken(string From, string Port, string To);


// Elsa steps one graph execution. Its instance ID is the run ID for a flat graph; the runner owns no run resources.
// The blocks do no work inside Elsa. Each one waits with a bookmark until its port is reported.
public sealed class FlowRunner : IAsyncDisposable
{
    private const string PortKey = "port";
    private readonly ServiceProvider services;
    private readonly Task registered;

    public FlowRunner()
    {
        var collection = new ServiceCollection();
        collection.CreateModule().UseWorkflows().Apply();
        services = collection.BuildServiceProvider();
        // Elsa registers the activity types of a graph when it first runs one, in a set without a lock (Elsa 3.10,
        // ActivityRegistry.RegisterAsync): two runs that start at once can break it. Registered here once, before
        // any run, every type of a graph is known and a run registers nothing.
        registered = services.GetRequiredService<IActivityRegistry>()
            .RegisterAsync([typeof(Workflow), typeof(Flowchart), typeof(StartBlock), typeof(EndBlock), typeof(WorkBlock)]);
    }

    public Task<FlowPosition> Start(string runId, WorkflowDefinition definition) => Step(runId, definition, null, null, null);

    public Task<FlowPosition> Resume(string runId, WorkflowDefinition definition, string state, string block, string port) =>
        Step(runId, definition, state, block, port);

    internal async Task<FlowPosition> ResumeBookmark(string instanceId, WorkflowDefinition definition, string state, FlowBookmark bookmark, string port)
    {
        if (bookmark.InstanceId != instanceId) throw new InvalidOperationException("The bookmark belongs to another execution.");
        return await Step(instanceId, definition, state, bookmark.BlockId, port, bookmark.Id);
    }

    private async Task<FlowPosition> Step(string instanceId, WorkflowDefinition definition, string? state, string? block, string? port, string? bookmarkId = null)
    {
        await registered;
        await using var scope = services.CreateAsyncScope();
        var workflow = Build(definition);
        var graph = await scope.ServiceProvider.GetRequiredService<IWorkflowGraphBuilder>().BuildAsync(workflow);
        var runner = scope.ServiceProvider.GetRequiredService<IWorkflowRunner>();
        var serializer = scope.ServiceProvider.GetRequiredService<IWorkflowStateSerializer>();
        var options = new RunWorkflowOptions { WorkflowInstanceId = instanceId };
        // The default of Elsa 3.10 refuses a loop whose target can be bypassed, and joins differently.
        options.WithTokenBasedFlowchart();
        WorkflowState after;
        if (state == null) after = (await runner.RunAsync(graph, options)).WorkflowState;
        else
        {
            var loaded = serializer.Deserialize(state);
            if (loaded.DefinitionId != workflow.Identity.DefinitionId)
                throw new InvalidOperationException("The saved state belongs to another workflow definition.");
            if (bookmarkId != null && loaded.Id != instanceId)
                throw new InvalidOperationException("The saved state belongs to another execution.");
            var bookmark = loaded.Bookmarks.FirstOrDefault(b => b.ActivityId == block && (bookmarkId == null || b.Id == bookmarkId))
                ?? throw new InvalidOperationException($"'{block}' is not waiting.");
            options.BookmarkId = bookmark.Id;
            options.Input = new Dictionary<string, object> { [PortKey] = port! };
            after = (await runner.RunAsync(graph, loaded, options)).WorkflowState;
        }
        var incident = after.Incidents.FirstOrDefault();
        return new FlowPosition(serializer.Serialize(after), after.Bookmarks.Select(b => b.ActivityId).ToArray(),
            after.SubStatus == WorkflowSubStatus.Finished, incident == null ? null : $"{incident.ActivityId}: {incident.Message}")
        { Bookmarks = after.Bookmarks.Select(b => new FlowBookmark(after.Id, b.Id, b.ActivityId)).ToArray() };
    }

    // The blocks that wait in a saved state, as Elsa holds them: one entry per waiting execution.
    internal string[] Waiting(string state)
    {
        using var scope = services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IWorkflowStateSerializer>().Deserialize(state).Bookmarks.Select(b => b.ActivityId).ToArray();
    }

    // Where the flowchart keeps its tokens in its properties (Elsa 3.10.3, Flowchart.GetTokenList).
    private const string TokensKey = "Flowchart.Tokens";

    // The tokens the engine holds in a saved state that are neither consumed nor blocked, in the order it laid them: a
    // block that ends lays one on each connection of the port it left by, and those on the connections into a block
    // go when the block ends. Null when the state holds no list of them as Elsa 3.10.3 keeps it, or cannot be read at
    // all, as a state of another version of Elsa or a broken one: then nobody knows, and no token is said to lie anywhere.
    // Any fault of reading is caught, as this only says what the canvas shows: a run whose state cannot be read is
    // shown without held tokens, and the list of the runs with it.
    internal EngineToken[]? Tokens(string state)
    {
        try
        {
            using var scope = services.CreateScope();
            var lists = scope.ServiceProvider.GetRequiredService<IWorkflowStateSerializer>().Deserialize(state).ActivityExecutionContexts
                .Select(c => c.Properties.TryGetValue(TokensKey, out var value) ? value : null).Where(value => value != null).ToList();
            // Elsa's Token is internal: the list is read by the public properties its type has, and only as that type.
            if (lists is not [{ } list] || list.GetType() is not { IsGenericType: true } type || type.GetGenericTypeDefinition() != typeof(List<>)
                || type.GetGenericArguments()[0].FullName != "Elsa.Workflows.Activities.Flowchart.Models.Token") return null;
            return JsonSerializer.Deserialize<SavedToken[]>(JsonSerializer.Serialize(list))?
                .Where(t => t is { FromActivityId: not null, Outcome: not null, ToActivityId: not null, Consumed: false, Blocked: false })
                .Select(t => new EngineToken(t.FromActivityId!, t.Outcome!, t.ToActivityId!)).ToArray();
        }
        catch (Exception) { return null; }
    }

    private sealed record SavedToken(string? FromActivityId, string? Outcome, string? ToActivityId, bool Consumed, bool Blocked);

    internal static Workflow Build(WorkflowDefinition definition)
    {
        var activities = new Dictionary<string, IActivity>
        {
            [WorkflowDefinition.Start] = new StartBlock { Id = WorkflowDefinition.Start },
            [WorkflowDefinition.End] = new EndBlock { Id = WorkflowDefinition.End }
        };
        foreach (var block in definition.Blocks)
        {
            var activity = new WorkBlock { Id = block.Id };
            if (block.Join == "all") activity.SetMergeMode(MergeMode.Merge);
            activities[block.Id] = activity;
        }
        var flowchart = new Flowchart
        {
            Id = "flow",
            Start = activities[WorkflowDefinition.Start],
            Activities = activities.Values.ToList(),
            Connections = definition.Connections
                .Select(c => new Connection(new Endpoint(activities[c.From], c.Port), new Endpoint(activities[c.To], null))).ToList()
        };
        // Preserve the v0.2.0 identity: only execution fields belong here, never canvas geometry.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new { blocks = definition.Blocks.Select(b => new { b.Id, b.Join }),
                Connections = definition.Connections.Select(c => new { c.From, c.Port, c.To }) }))));
        var id = "factory-" + hash[..32];
        return new Workflow(flowchart) { Id = "workflow", Identity = new WorkflowIdentity(id, 1, id) };
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();

    private sealed class StartBlock : Activity
    {
        protected override async ValueTask ExecuteAsync(ActivityExecutionContext context) => await context.CompleteActivityWithOutcomesAsync("next");
    }

    private sealed class EndBlock : Activity
    {
        protected override async ValueTask ExecuteAsync(ActivityExecutionContext context) => await context.CompleteActivityAsync();
    }

    private sealed class WorkBlock : Activity
    {
        protected override void Execute(ActivityExecutionContext context) => context.CreateBookmark(OnPort);

        private async ValueTask OnPort(ActivityExecutionContext context)
        {
            if (!context.TryGetWorkflowInput<string>(PortKey, out var port) || string.IsNullOrEmpty(port))
                throw new InvalidOperationException($"No port was reported for '{Id}'.");
            await context.CompleteActivityWithOutcomesAsync(port);
        }
    }
}
