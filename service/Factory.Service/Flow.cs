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

// Where a run stands after Elsa took a step: its state to keep, the blocks that wait (one entry per
// waiting execution), and whether it reached its end.
public sealed record FlowPosition(string State, string[] Waiting, bool Finished, string? Incident);

// Elsa decides the course of a run: which blocks come next, what runs in parallel, where branches join.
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

    private async Task<FlowPosition> Step(string runId, WorkflowDefinition definition, string? state, string? block, string? port)
    {
        await registered;
        await using var scope = services.CreateAsyncScope();
        var workflow = Build(definition);
        var graph = await scope.ServiceProvider.GetRequiredService<IWorkflowGraphBuilder>().BuildAsync(workflow);
        var runner = scope.ServiceProvider.GetRequiredService<IWorkflowRunner>();
        var serializer = scope.ServiceProvider.GetRequiredService<IWorkflowStateSerializer>();
        var options = new RunWorkflowOptions { WorkflowInstanceId = runId };
        // The default of Elsa 3.10 refuses a loop whose target can be bypassed, and joins differently.
        options.WithTokenBasedFlowchart();
        WorkflowState after;
        if (state == null) after = (await runner.RunAsync(graph, options)).WorkflowState;
        else
        {
            var loaded = serializer.Deserialize(state);
            if (loaded.DefinitionId != workflow.Identity.DefinitionId)
                throw new InvalidOperationException("The saved state belongs to another workflow definition.");
            var bookmark = loaded.Bookmarks.FirstOrDefault(b => b.ActivityId == block)
                ?? throw new InvalidOperationException($"'{block}' is not waiting.");
            options.BookmarkId = bookmark.Id;
            options.Input = new Dictionary<string, object> { [PortKey] = port! };
            after = (await runner.RunAsync(graph, loaded, options)).WorkflowState;
        }
        var incident = after.Incidents.FirstOrDefault();
        return new FlowPosition(serializer.Serialize(after), after.Bookmarks.Select(b => b.ActivityId).ToArray(),
            after.SubStatus == WorkflowSubStatus.Finished, incident == null ? null : $"{incident.ActivityId}: {incident.Message}");
    }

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
