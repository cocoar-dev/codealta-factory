using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

// How the service works, from its configuration (Factory:QuestionPoll). WorktreesRoot: where the Factory makes the
// worktree of a run whose first block that needs one is no agent.
// KeepFacts: how many days the facts of a run that a clean-up removed are kept for the counts of its workflow; 0 for good.
public sealed record FactoryOptions(TimeSpan QuestionPoll)
{
    public string? WorktreesRoot { get; init; }
    // The shared workflows of the computer, which a script checks a workflow against.
    public string? SharedWorkflowsRoot { get; init; }
    public int KeepFacts { get; init; } = 365;
    internal string GitHubExecutable { get; init; } = "gh";

    public static readonly FactoryOptions Default = new(TimeSpan.FromMinutes(3));
}

// The service without its web host: what runs workflows. Tests build it with a transport of their own.
public sealed class FactoryCore : IAsyncDisposable
{
    public string Home { get; }
    public DateTime StartedAt { get; } = DateTime.UtcNow;
    public string SharedWorkflowsRoot => Path.Combine(Home, "workflows");
    public FactoryStore Store { get; }
    public FlowRunner Flow { get; } = new();
    public ScriptHost Scripts { get; } = new();
    public AgentGateway Agents { get; }
    public ModelProfiles Models { get; }
    public RunEngine Engine { get; }
    public BlockRunner Runner { get; }
    public FactoryOptions Options { get; }
    public Retention Retention { get; }

    public FactoryCore(string databasePath, IClientTransport transport, FactoryOptions? options = null, TimeProvider? clock = null)
    {
        Home = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
        var given = options ?? FactoryOptions.Default;
        Options = (given.WorktreesRoot == null ? given with { WorktreesRoot = Path.Combine(Home, "worktrees") } : given) with { SharedWorkflowsRoot = Path.Combine(Home, "workflows") };
        Store = new FactoryStore(databasePath);
        Agents = new AgentGateway(transport);
        Models = new ModelProfiles(Store);
        Engine = new RunEngine(Store, Flow, transport.RunChanged, transport.IsConnected, clock);
        Runner = new BlockRunner(Store, Scripts, Agents, Models, Engine, Options);
        Engine.Runner = Runner;
        Retention = new Retention(Store, Engine, transport, SharedWorkflowsRoot, clock ?? TimeProvider.System, Options.KeepFacts);
        Engine.OnFinished = Retention.Finished;
        // A decision that waits and a run that stopped come to the person as a notification, as a question does.
        Engine.OnAttention = (run, block, body) => Agents.Notify(run.Connection, new AgentNotice(null, NoticeTitle(run.Task, block), body));
    }

    // A workflow as a run of it starts: read from its files, with its subflows, presets and scripts.
    public async Task<WorkflowDefinition> LoadWorkflow(string address, string projectDirectory) =>
        WorkflowFiles.Load(WorkflowFiles.Folder(address, projectDirectory, SharedWorkflowsRoot), await Models.Names(), SharedWorkflowsRoot,
            WorkflowFiles.Root(projectDirectory));

    // Whether the workflow of a run on its way reads otherwise now than when the run started: the run keeps what it
    // started with, so only a new run has the change. Changed is what the preview of continuing names as a change, so
    // that the notice of a run and that preview say the same. A workflow that no longer loads has changed too.
    public async Task<bool> WorkflowChanged(string runId)
    {
        if (await Engine.StartedWith(runId) is not { } started) return false;
        try
        {
            var then = JsonSerializer.Deserialize<WorkflowDefinition>(started.Definition, WorkflowDefinition.Json);
            var current = await LoadWorkflow(started.Workflow, started.ProjectDirectory);
            return then == null || WorkflowDefinition.Changes(then, current).Any();
        }
        catch (Exception error) when (error is WorkflowException or IOException or JsonException) { return true; }
    }

    // What the run is about and the block, short enough for every notification of a system (63 characters).
    internal static string NoticeTitle(string task, string block)
    {
        var what = string.Join(' ', task.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (block.Length > 54) block = "…" + block[^53..];
        var room = 60 - (block.Length > 0 ? block.Length + 3 : 0);
        if (what.Length > room) what = what[..Math.Max(1, room - 1)] + "…";
        return block.Length > 0 ? $"{what} · {block}" : what;
    }

    public async ValueTask DisposeAsync()
    {
        Engine.CloseDeadlines();
        await Engine.Settled();
        await Runner.DisposeAsync();
        await Scripts.DisposeAsync();
        await Flow.DisposeAsync();
        Store.Release();
    }
}
