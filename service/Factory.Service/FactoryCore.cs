namespace Factory.Service;

// How the service works, from its configuration (Factory:QuestionPoll). QuestionPoll: how often a question that was
// put to the source of a run is checked for an answer.
public sealed record FactoryOptions(TimeSpan QuestionPoll)
{
    public static readonly FactoryOptions Default = new(TimeSpan.FromMinutes(3));
}

// The service without its web host: what runs workflows. Tests build it with a transport of their own.
public sealed class FactoryCore : IAsyncDisposable
{
    public string Home { get; }
    public string SharedWorkflowsRoot => Path.Combine(Home, "workflows");
    public FactoryStore Store { get; }
    public FlowRunner Flow { get; } = new();
    public ScriptHost Scripts { get; } = new();
    public AgentGateway Agents { get; }
    public ModelProfiles Models { get; }
    public RunEngine Engine { get; }
    public BlockRunner Runner { get; }

    public FactoryCore(string databasePath, IClientTransport transport, FactoryOptions? options = null)
    {
        Home = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
        Store = new FactoryStore(databasePath);
        Agents = new AgentGateway(transport);
        Models = new ModelProfiles(Store);
        Engine = new RunEngine(Store, Flow, transport.RunChanged);
        Runner = new BlockRunner(Store, Scripts, Agents, Models, Engine, options ?? FactoryOptions.Default);
        Engine.Runner = Runner;
    }

    public async ValueTask DisposeAsync()
    {
        await Runner.DisposeAsync();
        await Scripts.DisposeAsync();
        await Flow.DisposeAsync();
    }
}
