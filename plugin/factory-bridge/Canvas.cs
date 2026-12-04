using System.Collections.Concurrent;
using System.Text.Json;
using CodeAlta.Plugins.Abstractions;
using Factory.Contracts;

// The Factory Flow canvas: the editor of the workflows of a project and the view of their runs.
// Its script (ui/flow.js) asks the plugin, and the plugin asks the service: the plugin knows neither the
// format of a workflow nor how a run is kept.
public sealed partial class FactoryBridge
{
    private const int ShownOutput = 200 * 1024;
    private static readonly TimeSpan AnswerKept = TimeSpan.FromMinutes(10);
    private readonly ConcurrentDictionary<string, PluginCanvasContext> canvases = new();

    // The window can drop the connection to a canvas before the answer of a call arrived. The script then sends
    // the call again with the same request id, and gets the answer of the first one: nothing is done twice.
    private readonly ConcurrentDictionary<string, (Task Answer, DateTime At)> answers = new();

    private Task<T> Once<T>(string? requestId, Func<CancellationToken, Task<T>> call, CancellationToken token)
    {
        if (string.IsNullOrEmpty(requestId)) return call(token);
        var now = DateTime.UtcNow;
        foreach (var old in answers.Where(a => now - a.Value.At > AnswerKept)) answers.TryRemove(old.Key, out _);
        // The first call goes on when its connection is gone, so it does not take the token of that connection.
        return (Task<T>)answers.GetOrAdd(requestId, _ => (call(CancellationToken.None), now)).Answer;
    }

    private sealed record FlowRequest(string? Name = null, string? Definition = null, string? ExpectedVersion = null, bool Force = false,
        string? RunId = null, string? Block = null, int Round = 0, string? Port = null, string? Note = null, string? Task = null, string? RequestId = null);

    private sealed record FlowState(bool Connected, string State, WorkflowSummary[] Workflows);

    private sealed record OutputText(string? Text, bool Shortened);

    // Tells the open canvases of a project (or all of them) that something changed. A canvas that is not
    // listening misses it and reads again when it is shown.
    private void Announce(string name, string? project, object value)
    {
        foreach (var canvas in canvases.Values.Where(c => c.IsOpen && (project == null || c.ProjectId == project)))
            _ = canvas.Rpc.PublishAsync(name, value).AsTask().ContinueWith(_ => { }, TaskContinuationOptions.OnlyOnFaulted);
    }

    public override IEnumerable<PluginCanvasContribution> GetCanvases()
    {
        yield return new PluginCanvasContribution
        {
            Id = "flow",
            Scope = PluginCanvasScope.Project,
            Title = "Factory Flow",
            Icon = "workflow",
            Description = "Builds the workflows of the project for the Factory service, starts them and shows their runs.",
            Open = (canvas, _) =>
            {
                var project = canvas.ProjectId ?? throw new InvalidOperationException("Factory Flow is a canvas of a project.");
                canvases[canvas.InstanceId] = canvas;
                canvas.Closed.Register(() => canvases.TryRemove(new KeyValuePair<string, PluginCanvasContext>(canvas.InstanceId, canvas)));

                void Handle<T>(string name, Func<IFactoryService, string, FlowRequest, CancellationToken, Task<T>> call) =>
                    canvas.Rpc.Handle<FlowRequest, T>(name, async (request, token) =>
                    {
                        var factory = service ?? throw new PluginRpcException("not_connected",
                            new Message("Der Factory-Service ist nicht verbunden.", "The Factory service is not connected.").ToWire(), true);
                        request ??= new FlowRequest();
                        try { return await Once(request.RequestId, async once => await call(factory, await ProjectDirectory(project, once), request, once), token); }
                        catch (Exception error) when (error is not (OperationCanceledException or PluginRpcException))
                        {
                            // The message of the service has both languages in it; the script shows the one of its window.
                            throw new PluginRpcException("refused", error.Message);
                        }
                    });

                canvas.Rpc.Handle<FlowRequest, FlowState>("state", async (_, token) =>
                {
                    if (service is not { } factory) return new FlowState(false, state, []);
                    try { return new FlowState(true, state, await factory.ListWorkflows(await ProjectDirectory(project, token))); }
                    catch (Exception error) when (error is not OperationCanceledException) { return new FlowState(false, error.Message, []); }
                });
                Handle("workflow.read", async (factory, directory, request, _) =>
                    request.Name == null ? null : await factory.ReadWorkflow(directory, request.Name));
                Handle("workflow.save", (factory, directory, request, _) =>
                    factory.SaveWorkflow(directory, request.Name ?? "", request.Definition ?? "", request.Force ? null : request.ExpectedVersion ?? ""));
                Handle("runs.list", (factory, _, _, _) => factory.ListRuns(project));
                Handle("runs.get", async (factory, _, request, _) => request.RunId == null ? null : await factory.GetRun(request.RunId, false));
                Handle("runs.output", async (factory, _, request, _) =>
                {
                    // A message to a canvas has a size limit, and nobody reads a megabyte in a side panel.
                    var text = await factory.GetBlockOutput(request.RunId ?? "", request.Block ?? "", request.Round);
                    return text is { Length: > ShownOutput } ? new OutputText(text[..ShownOutput], true) : new OutputText(text, false);
                });
                Handle("runs.start", (factory, directory, request, _) => factory.StartRun(
                    new StartRunRequest($"projects/{Path.GetFileName(directory)}/{request.Name}", project, directory, request.Task ?? "")));
                Handle("runs.decide", (factory, _, request, _) => factory.Decide(request.RunId ?? "", request.Block ?? "", request.Port ?? "", request.Note));
                Handle("runs.retry", (factory, _, request, _) => factory.Retry(request.RunId ?? "", request.Block ?? ""));

                return ValueTask.FromResult(PluginCanvasView.Html("<p>Factory Flow …</p>") with { Script = PluginScript.File("ui/flow.js") });
            }
        };
    }
}
