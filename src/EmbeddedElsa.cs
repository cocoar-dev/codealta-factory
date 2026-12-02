using System.Security.Cryptography;
using System.Text.Json;
using Elsa.Extensions;
using Elsa.Workflows;
using Elsa.Workflows.Activities;
using Elsa.Workflows.Models;
using Elsa.Workflows.Options;
using Elsa.Workflows.State;
using Microsoft.Extensions.DependencyInjection;

internal sealed record ElsaCheckpoint(string State, string? Bookmark, string? Step, bool Done);

internal sealed class EmbeddedElsa : IAsyncDisposable
{
    private readonly ServiceProvider services;

    private EmbeddedElsa(ServiceProvider services) => this.services = services;

    public static EmbeddedElsa Create()
    {
        using var binding = System.Runtime.Loader.AssemblyLoadContext.EnterContextualReflection(typeof(EmbeddedElsa).Assembly);
        var collection = new ServiceCollection();
        collection.CreateModule().UseWorkflows().Apply();
        return new EmbeddedElsa(collection.BuildServiceProvider());
    }

    public async Task<ElsaCheckpoint> Advance(string runId, string[] orderedNodeIds, string? serializedState,
        string? bookmarkId, string? answer, CancellationToken token)
    {
        using var binding = System.Runtime.Loader.AssemblyLoadContext.EnterContextualReflection(typeof(EmbeddedElsa).Assembly);
        token.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(orderedNodeIds);
        var steps = orderedNodeIds.ToArray();
        if (steps.Any(string.IsNullOrWhiteSpace) || steps.Distinct(StringComparer.Ordinal).Count() != steps.Length)
            throw new ArgumentException(FactoryLanguage.Text("Prompt-Block-IDs müssen eindeutig sein und dürfen nicht leer sein.", "Prompt node IDs must be nonempty and unique."), nameof(orderedNodeIds));

        // The sequence and its activity identities must be reproducible from the parent's definition.
        var digest = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(steps));
        var definition = "factory-prompts-v1-" + Convert.ToHexString(digest);
        var prompts = steps.Select((node, index) => new CodeAltaPrompt
        {
            Id = FormattableString.Invariant($"prompt-{index}"),
            Node = node
        }).ToArray();
        var workflow = new Workflow(new Sequence { Id = "sequence", Activities = prompts.Cast<IActivity>().ToList() })
        {
            Id = "workflow",
            Identity = new WorkflowIdentity(definition, 1, definition)
        };

        await using var scope = services.CreateAsyncScope();
        var graphBuilder = scope.ServiceProvider.GetRequiredService<IWorkflowGraphBuilder>();
        var graph = await graphBuilder.BuildAsync(workflow, token);
        var runner = scope.ServiceProvider.GetRequiredService<IWorkflowRunner>();
        var serializer = scope.ServiceProvider.GetRequiredService<IWorkflowStateSerializer>();
        var options = new RunWorkflowOptions { WorkflowInstanceId = runId };
        WorkflowState state;
        if (serializedState == null)
        {
            if (bookmarkId != null || answer != null)
                throw FactoryLanguage.InvalidOperation("Zum Starten eines Workflows müssen Bookmark und Antwort leer sein.", "Starting a workflow requires an empty bookmark and answer.");
            state = (await runner.RunAsync(graph, options, token)).WorkflowState;
        }
        else
        {
            state = serializer.Deserialize(serializedState);
            if (state.Id != runId || state.DefinitionId != definition ||
                state.DefinitionVersionId != definition || state.DefinitionVersion != 1)
                throw FactoryLanguage.InvalidOperation("Der gespeicherte Workflow gehört zu einem anderen Lauf oder einer anderen Promptdefinition.", "The saved workflow belongs to another run or prompt definition.");
            var (pending, prompt) = PendingPrompt(state, prompts);
            if (string.IsNullOrEmpty(bookmarkId) || bookmarkId != pending.Id || answer == null)
                throw FactoryLanguage.InvalidOperation("Zur Fortsetzung sind die aktuelle Bookmark-ID und eine Promptantwort erforderlich.", "Resuming requires the current bookmark ID and a prompt answer.");
            options.BookmarkId = bookmarkId;
            options.Input = new Dictionary<string, object> { [CodeAltaPrompt.AnswerKey] = answer };
            state = (await runner.RunAsync(graph, state, options, token)).WorkflowState;
            if (state.Incidents.Count == 0 &&
                (!state.Output.TryGetValue(prompt.Node, out var output) || !Equals(output, answer)))
                throw FactoryLanguage.InvalidOperation($"Elsa hat die Antwort für {prompt.Node} nicht gespeichert.", $"Elsa did not record the answer for {prompt.Node}.");
        }

        token.ThrowIfCancellationRequested();
        if (state.Incidents.FirstOrDefault() is { } incident)
            throw FactoryLanguage.InvalidOperation($"Elsa-Aktivität {incident.ActivityId} fehlgeschlagen: {incident.Message}", $"Elsa activity {incident.ActivityId} failed: {incident.Message}");
        if (state.SubStatus == WorkflowSubStatus.Finished && state.Bookmarks.Count == 0)
            return new ElsaCheckpoint(serializer.Serialize(state), null, null, true);

        var (bookmark, nextPrompt) = PendingPrompt(state, prompts);
        return new ElsaCheckpoint(serializer.Serialize(state), bookmark.Id, nextPrompt.Node, false);
    }

    private static (Bookmark, CodeAltaPrompt) PendingPrompt(WorkflowState state, CodeAltaPrompt[] prompts)
    {
        if (state.SubStatus != WorkflowSubStatus.Suspended || state.Bookmarks.Count != 1)
            throw FactoryLanguage.InvalidOperation($"Ein ausstehendes Elsa-Bookmark erwartet, {state.Bookmarks.Count} in {state.SubStatus} gefunden.", $"Expected one pending Elsa bookmark, found {state.Bookmarks.Count} in {state.SubStatus}.");
        var bookmark = state.Bookmarks.Single();
        var prompt = prompts.SingleOrDefault(activity => activity.Id == bookmark.ActivityId);
        if (prompt == null || prompt.NodeId != bookmark.ActivityNodeId || string.IsNullOrEmpty(bookmark.Id) ||
            !state.ActivityExecutionContexts.Any(activity => activity.Id == bookmark.ActivityInstanceId &&
                activity.ScheduledActivityNodeId == bookmark.ActivityNodeId && activity.Status == ActivityStatus.Running))
            throw FactoryLanguage.InvalidOperation("Das gespeicherte Bookmark gehört zu keiner ausstehenden Promptaktivität.", "The saved bookmark does not identify a pending prompt activity.");
        return (bookmark, prompt);
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();

    private sealed class CodeAltaPrompt : Elsa.Workflows.Activity
    {
        public const string AnswerKey = "CodeAltaAnswer";
        public string Node { get; init; } = "";

        protected override void Execute(ActivityExecutionContext context) => context.CreateBookmark(OnAnswer);

        private ValueTask OnAnswer(ActivityExecutionContext context)
        {
            if (!context.TryGetWorkflowInput<string>(AnswerKey, out var answer))
                throw FactoryLanguage.InvalidOperation($"Antwort für {Node} fehlt.", $"Missing answer for {Node}.");
            context.WorkflowExecutionContext.Output.Add(Node, answer);
            return context.CompleteActivityAsync();
        }
    }
}
