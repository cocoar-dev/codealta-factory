namespace Factory.Service;

// The service without its web host: what runs workflows. Tests build it with a transport of their own.
public sealed class FactoryCore : IAsyncDisposable
{
    public FactoryStore Store { get; }
    public FlowRunner Flow { get; } = new();
    public ScriptHost Scripts { get; } = new();
    public AgentGateway Agents { get; }
    public ModelProfiles Models { get; }
    public RunEngine Engine { get; }
    public BlockRunner Runner { get; }

    public FactoryCore(string databasePath, IClientTransport transport)
    {
        Store = new FactoryStore(databasePath);
        Agents = new AgentGateway(transport);
        Models = new ModelProfiles(Store);
        Engine = new RunEngine(Store, Flow, transport.RunChanged);
        Runner = new BlockRunner(Store, Scripts, Agents, Models, Engine);
        Engine.Runner = Runner;
    }

    public async ValueTask DisposeAsync()
    {
        await Runner.DisposeAsync();
        await Scripts.DisposeAsync();
        await Flow.DisposeAsync();
    }
}
