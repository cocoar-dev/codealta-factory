using System.Collections.Concurrent;
using System.Text.Json;
using Cocoar.JsEval.Engine;
using Cocoar.JsEval.TypeScript;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

// A call was started before the service ended and has no result. It is not repeated without a person.
public sealed class InterruptedException(Message text) : Exception(text.En), IHasText
{
    public Message Text { get; } = text;
}

// What a block works with: its run, the outputs so far, and the record of the calls its modules make.
public sealed class BlockContext(FactoryStore store, AgentGateway agents, BlockExecution execution, RunRow run, IReadOnlyDictionary<string, string> outputs, CancellationToken cancellation)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private int calls;

    public BlockExecution Execution => execution;
    public AgentGateway Agents => agents;
    public string Task => run.Task;
    public string Project => run.Project;
    public string Directory => run.ProjectDirectory;
    public string Connection => run.Connection;
    public IReadOnlyDictionary<string, string> Outputs => outputs;
    public CancellationToken Cancellation => cancellation;

    // Makes a call with an effect outside the service exactly once for this block.
    // The intent is saved before the call and the result after it. When the block runs again after a
    // restart, a call that has a result returns it; one without a result is taken up again when that is
    // safe (resumable), and stops the block otherwise.
    public async Task<T> Recorded<T>(string name, string argument, Func<string, Task<T>> action, bool resumable = false)
    {
        var index = Interlocked.Increment(ref calls) - 1;
        var key = $"{execution.Key}/{index}";
        await using (var db = store.Open())
        {
            var known = await db.Calls.FindAsync(key);
            if (known == null)
            {
                db.Calls.Add(new CallRow { Key = key, RunId = execution.RunId, Name = name, Argument = argument, StartedAt = DateTime.UtcNow });
                await db.SaveChangesAsync();
            }
            else if (known.Name != name || known.Argument != argument)
                throw new FactoryException(new($"Der Baustein lief nach einem Neustart erneut, und sein Aufruf Nummer {index + 1} weicht vom aufgezeichneten ab ({known.Name}). Ein Skript muss dieselben Aufrufe in derselben Reihenfolge machen.",
                    $"The block ran again after a restart and its call number {index + 1} differs from the recorded one ({known.Name}). A script must make the same calls in the same order."));
            else if (known.Result != null)
                return JsonSerializer.Deserialize<T>(known.Result, Json)!;
            else if (!resumable)
                throw new InterruptedException(new($"Der Service endete, während '{name}' lief, und es gibt kein Ergebnis. Prüfen, was der Aufruf hinterlassen hat, dann den Baustein erneut ausführen.",
                    $"The service ended while '{name}' was running, and there is no result. Check what it left behind, then retry the block."));
        }
        var result = await action(key);
        await using (var db = store.Open())
        {
            var row = (await db.Calls.FindAsync(key))!;
            row.Result = JsonSerializer.Serialize(result, Json);
            row.EndedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }
        return result;
    }
}

// Runs scripts with JsEval. The modules are C# classes; a script imports them by name.
public sealed class ScriptHost : IAsyncDisposable
{
    private readonly ServiceProvider services;

    public ScriptHost()
    {
        var collection = new ServiceCollection();
        collection.AddLogging();
        AddModules(collection);
        collection.AddTsTranspiler();
        services = collection.BuildServiceProvider();
    }

    // The modules a script can import. The type declarations for editors are made from the same list.
    public static void AddModules(IServiceCollection collection) =>
        collection.AddJsEval(b => b.AddModule<CliModule>().AddModule<AgentModule>().AddModule<RunModule>());

    // Returns the JSON of what the script exports as `result`.
    public async Task<string> Run(string code, bool typeScript, BlockContext block)
    {
        await using var scope = services.CreateAsyncScope();
        if (typeScript) code = scope.ServiceProvider.GetRequiredService<TsTranspiler>().Transpile(code);
        var engine = scope.ServiceProvider.GetRequiredService<JsEngine>();
        engine.AddModuleParameterInstance(typeof(BlockContext), () => block);
        await engine.ExecuteAsync(code);
        return engine.GetValueAsJson("result");
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();
}

// Does the work of a block beside Elsa and reports its port and output when it is done.
public sealed class BlockRunner(FactoryStore store, ScriptHost scripts, AgentGateway agents, IBlockResults results) : IBlockRunner, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, Task> active = new();
    private readonly CancellationTokenSource stopping = new();

    public void Start(BlockExecution execution)
    {
        var work = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!active.TryAdd(execution.Key, work.Task)) return;
        _ = Task.Run(async () =>
        {
            try { await Run(execution); }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { /* The service ends: the block goes on after its next start. */ }
            catch (Exception error) when (!stopping.IsCancellationRequested)
            {
                // What the service says itself has both languages; what a script or a tool threw is passed on as it is.
                await results.Failed(execution, error is IHasText own ? own.Text : Message.Same(error.Message));
            }
            finally
            {
                active.TryRemove(execution.Key, out _);
                work.SetResult();
            }
        });
    }

    private async Task Run(BlockExecution execution)
    {
        RunRow run;
        Dictionary<string, string> outputs;
        await using (var db = store.Open())
        {
            run = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == execution.RunId);
            outputs = (await db.Blocks.AsNoTracking().Where(b => b.RunId == execution.RunId && b.Status == BlockStatus.Done && b.Output != null).OrderBy(b => b.Id).ToListAsync())
                .GroupBy(b => b.BlockId).ToDictionary(g => g.Key, g => g.Last().Output!);
        }
        var block = JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition, WorkflowDefinition.Json)!.Block(execution.BlockId);
        var context = new BlockContext(store, agents, execution, run, outputs, stopping.Token);
        switch (block.Type)
        {
            case "wait":
                return;
            case "command":
                var tool = await context.Recorded("cli.run", block.Command!, _ => Cli.RunAsync(context.Directory, block.Command!, context.Cancellation));
                await results.Completed(execution, tool.ExitCode == 0 ? "pass" : "fail", JsonSerializer.SerializeToElement(tool, WorkflowDefinition.Json));
                return;
            default:
                var json = await scripts.Run(block.Script!, block.File!.EndsWith(".ts", StringComparison.OrdinalIgnoreCase), context);
                using (var result = JsonDocument.Parse(json))
                {
                    if (result.RootElement.ValueKind != JsonValueKind.Object || !result.RootElement.TryGetProperty("port", out var port) || port.ValueKind != JsonValueKind.String)
                        throw new FactoryException(new("Das Skript muss `result` mit einem `port` exportieren, etwa { port: \"next\", output: ... }.",
                            "The script must export `result` with a `port`, such as { port: \"next\", output: ... }."));
                    var output = result.RootElement.TryGetProperty("output", out var value) ? value.Clone() : JsonSerializer.SerializeToElement<object?>(null);
                    await results.Completed(execution, port.GetString()!, output);
                }
                return;
        }
    }

    // Ends the work in progress and waits until its tools are stopped: a tool must not outlive the
    // service and run beside the retry that follows.
    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        try { await Task.WhenAll(active.Values).WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { }
    }
}
