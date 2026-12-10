using Factory.Contracts;

namespace Factory.Service;

// How the service works, from its configuration (Factory:QuestionPoll).
public sealed record FactoryOptions(TimeSpan QuestionPoll)
{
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
        Options = options ?? FactoryOptions.Default;
        Store = new FactoryStore(databasePath);
        Agents = new AgentGateway(transport);
        Models = new ModelProfiles(Store);
        Engine = new RunEngine(Store, Flow, transport.RunChanged);
        Runner = new BlockRunner(Store, Scripts, Agents, Models, Engine, Options);
        Engine.Runner = Runner;
        Retention = new Retention(Store, Engine, transport, SharedWorkflowsRoot, clock ?? TimeProvider.System);
        Engine.OnFinished = Retention.Finished;
        // A decision that waits and a run that stopped come to the person as a notification, as a question does.
        Engine.OnAttention = (run, block, body) => Agents.Notify(run.Connection, new AgentNotice(null, NoticeTitle(run.Task, block), body));
    }

    // What the run is about and the block, short enough for every notification of a system (63 characters).
    internal static string NoticeTitle(string task, string block)
    {
        var what = string.Join(' ', task.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var room = 60 - (block.Length > 0 ? block.Length + 3 : 0);
        if (what.Length > room) what = what[..Math.Max(1, room - 1)] + "…";
        return block.Length > 0 ? $"{what} · {block}" : what;
    }

    public async ValueTask DisposeAsync()
    {
        await Runner.DisposeAsync();
        await Scripts.DisposeAsync();
        await Flow.DisposeAsync();
    }
}
