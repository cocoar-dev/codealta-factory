namespace Factory.Service;

// How the service works, from its configuration (Factory:QuestionPoll, Factory:TriggerPoll).
public sealed record FactoryOptions(TimeSpan QuestionPoll, TimeSpan? TriggerPoll = null)
{
    public static readonly FactoryOptions Default = new(TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(2));
    public TimeSpan EffectiveTriggerPoll => TriggerPoll ?? TimeSpan.FromMinutes(2);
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
    public TriggerEngine Triggers { get; }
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
        Triggers = new TriggerEngine(Store, Engine, Models, transport, SharedWorkflowsRoot, clock);
        Retention = new Retention(Store, Engine, transport, SharedWorkflowsRoot, clock ?? TimeProvider.System);
        Engine.OnFinished = async run =>
        {
            await Triggers.OnRunFinished(run);
            await Retention.Finished(run);
        };
    }

    public async ValueTask DisposeAsync()
    {
        await Runner.DisposeAsync();
        await Scripts.DisposeAsync();
        await Flow.DisposeAsync();
    }
}
