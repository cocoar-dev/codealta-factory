#:package Cocoar.SignalARRR.Client@6.0.0-beta.2
#:include "Contracts.cs"
#:include "Canvas.cs"
using System.Collections.Concurrent;
using System.Text.Json;
using Cocoar.SignalARRR.Client;
using CodeAlta.Plugins.Abstractions;
using Factory.Contracts;
using Microsoft.AspNetCore.SignalR.Client;
using XenoAtom.CommandLine;
using AltaCommand = XenoAtom.CommandLine.Command;

// The bridge between CodeAlta and the Factory service, which runs in a process of its own.
// The service runs the workflows. This plugin gives it agent sessions, lets sessions start and steer runs
// with the alta flow commands, and shows the editor and the runs in a canvas (Canvas.cs).
[Plugin("factory-bridge", DisplayName = "Factory Bridge", Description = "Connects CodeAlta to the local Factory service: agent sessions for its workflows, the Factory Flow canvas and the alta flow commands.")]
public sealed partial class FactoryBridge : PluginBase
{
    // The relaxed encoder keeps quotes and umlauts readable in what the commands print.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly ConcurrentDictionary<string, byte> working = new();
    private volatile IFactoryService? service;
    private volatile string state = "not connected";

    private sealed record ServiceFile(string Url, string Token);

    private static string Home => Environment.GetEnvironmentVariable("FACTORY_HOME") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".alta", "factory");

    public override ValueTask OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        _ = Tasks.Run("factory-bridge", Connect);
        return ValueTask.CompletedTask;
    }

    // Stays connected: when the service is not there or goes away, it tries again every few seconds.
    private async ValueTask Connect(CancellationToken token)
    {
        // The name of this CodeAlta for the service. It stays the same over reloads and restarts,
        // so the runs it started find it again.
        var instance = await Services.State.ReadJsonAsync<string>(PluginStateScope.User, "instance", token);
        if (string.IsNullOrEmpty(instance))
        {
            instance = Guid.NewGuid().ToString("N");
            await Services.State.WriteJsonAsync(PluginStateScope.User, "instance", instance, token);
        }
        while (!token.IsCancellationRequested)
        {
            try
            {
                var path = Path.Combine(Home, "service.json");
                if (!File.Exists(path)) throw new IOException("the service is not running (no " + path + ")");
                var file = JsonSerializer.Deserialize<ServiceFile>(await File.ReadAllTextAsync(path, token), Web)!;
                await using var connection = HARRRConnection.Create(builder => builder.WithUrl(file.Url + "/hub",
                    options => options.AccessTokenProvider = () => Task.FromResult<string?>(file.Token)));
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
                connection.RegisterInterface<IFactoryClient, Client>(new Client(this));
                await connection.StartAsync(token);
                var methods = connection.GetTypedMethods<IFactoryService>();
                await methods.Register(instance);
                service = methods;
                state = "connected to " + file.Url;
                Announce("state.changed", null, new { });
                await closed.Task.WaitAsync(token);
                state = "not connected (the service closed the connection)";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) { state = "not connected (" + error.Message + ")"; }
            finally
            {
                var was = service;
                service = null;
                if (was != null) Announce("state.changed", null, new { });
            }
            await Task.Delay(TimeSpan.FromSeconds(3), token);
        }
    }

    private sealed class Client(FactoryBridge bridge) : IFactoryClient
    {
        public Task RunChanged(string runId, string project)
        {
            bridge.Announce("run.changed", project, new { runId });
            return Task.CompletedTask;
        }

        public Task StartAgent(AgentRequest request)
        {
            // The service sends a request again after a reconnect. The one that is being worked on goes on.
            if (bridge.working.TryAdd(request.Id, 0)) _ = bridge.Tasks.Run("factory-agent-" + request.Id, token => bridge.RunAgent(request, token));
            return Task.CompletedTask;
        }
    }

    private async Task<JsonElement[]> Alta(string project, string type, string[] args, string? stdin, CancellationToken token)
    {
        var result = await Services.Alta.InvokeAsync(args, stdin, new PluginAltaInvocationOptions
        {
            SourceProjectId = project, Timeout = TimeSpan.FromSeconds(45), MaxOutputBytes = 1024 * 1024, MaxOutputRecords = 2048
        }, token);
        var rows = result.TranscriptJsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => JsonSerializer.Deserialize<JsonElement>(r)).ToArray();
        if (result.ExitCode != 0)
        {
            var problem = rows.FirstOrDefault(r => Field(r, "type") == "alta.error");
            throw new IOException(problem.ValueKind == JsonValueKind.Object
                ? Field(problem, "code") + ": " + Field(problem, "message")
                : result.Error ?? string.Join(' ', args.Take(2)) + " failed");
        }
        return rows.Where(r => Field(r, "type") == type).ToArray();
    }

    private static string? Field(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // One request is one session with one turn. The title of the session carries the id of the request:
    // after a reload, or when the service asks again, the session is found and neither created nor prompted twice.
    private async ValueTask RunAgent(AgentRequest request, CancellationToken token)
    {
        AgentResult result;
        string? session = null;
        try
        {
            var known = await Alta(request.Project, "alta.session.item", ["session", "list", "--project", request.Project, "--state", "all", "--limit", "1000"], null, token);
            session = known.Where(r => Field(r, "title") == request.Title).Select(r => Field(r, "sessionId")).FirstOrDefault();
            if (session == null)
            {
                var create = new List<string> { "session", "create", "--project", request.Project, "--title", request.Title, "--no-sub-sessions" };
                if (!string.IsNullOrEmpty(request.Profile)) create.AddRange(["--prompt-id", request.Profile]);
                if (!string.IsNullOrEmpty(request.Tier)) create.AddRange(["--tier", request.Tier]);
                session = Field((await Alta(request.Project, "alta.session.created", create.ToArray(), null, token)).Single(), "sessionId")!;
            }
            var turn = await LastTurn(request.Project, session, token);
            if (turn.ValueKind != JsonValueKind.Object)
                await Alta(request.Project, "alta.session.submitted", ["session", "send", session, "--stdin", "--no-wait"], request.Prompt, token);
            string? status = Field(turn, "status");
            while (status is not ("completed" or "failed" or "cancelled"))
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                status = Field(await LastTurn(request.Project, session, token), "status");
            }
            if (status != "completed") throw new IOException("the turn ended as " + status);
            var report = (await Alta(request.Project, "alta.session.report.item", ["session", "report", session, "--include", "result"], null, token)).Single();
            result = new AgentResult(request.Id, true, report.TryGetProperty("finalAnswer", out var answer) ? Field(answer, "text") : null, session, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The plugin is being unloaded. The service asks again when the next one connects.
            working.TryRemove(request.Id, out _);
            return;
        }
        catch (Exception error) { result = new AgentResult(request.Id, false, null, session, error.Message); }

        try { if (service is { } connected) await connected.AgentCompleted(result); }
        catch (Exception) { /* The connection is gone: the request stays open in the service and comes again. */ }
        finally { working.TryRemove(request.Id, out _); }
    }

    private async Task<JsonElement> LastTurn(string project, string session, CancellationToken token) =>
        (await Alta(project, "alta.session.turn", ["session", "turns", session, "--last", "1"], null, token)).FirstOrDefault();

    public override IEnumerable<PluginCommandContribution> GetCommands()
    {
        yield return CodeAlta.Plugins.Abstractions.Command.Prompt("factory-bridge-status", "Shows the connection to the Factory service.", (_, _) =>
            ValueTask.FromResult(PluginCommandResult.Message($"Factory service: {state}. Agent requests in work: {working.Count}.")));
    }

    public override IEnumerable<PluginAltaCommandContribution> GetAltaCommands()
    {
        yield return new PluginAltaCommandContribution
        {
            Path = "flow",
            Description = "Start a workflow of the Factory service for this project, read its runs, decide at a block that waits for a person, or retry a block.",
            Policy = new PluginAltaCommandPolicy { IsMutating = true },
            CreateCommandNode = CreateCommands
        };
    }

    private AltaCommand CreateCommands(PluginAltaCommandContext context)
    {
        var root = new AltaCommand("flow", "Workflows of the Factory service for the project of the calling session.") { new CommandUsage(), new HelpOption() };

        string? workflow = null; var stdin = false;
        var start = new AltaCommand("start", "Start a workflow of the project. The task is read from stdin.") { new CommandUsage(), new HelpOption() };
        start.Add("workflow=", "The address of the workflow: projects/<project>/<name>, or only <name>.", value => workflow = value);
        start.Add("stdin", "Read the task from standard input.", _ => stdin = true);
        start.Add((_, _) => Run(context, "start", async (factory, project, token) =>
        {
            if (string.IsNullOrWhiteSpace(workflow)) throw new InvalidOperationException("Name the workflow with --workflow.");
            if (!stdin) throw new InvalidOperationException("Give the task with --stdin.");
            var task = (await context.Stdin.ReadToEndAsync(token)).Trim();
            var directory = await ProjectDirectory(project, token);
            var address = workflow.Contains('/') ? workflow : $"projects/{Path.GetFileName(directory)}/{workflow}";
            return Shown(await factory.StartRun(new StartRunRequest(address, project, directory, task)));
        }));
        root.Add(start);

        var list = new AltaCommand("list", "List the runs of the project, the newest first.") { new CommandUsage(), new HelpOption() };
        list.Add((_, _) => Run(context, "list", async (factory, project, _) => (await factory.ListRuns(project)).Select(Summary).ToArray()));
        root.Add(list);

        string? runId = null;
        var show = new AltaCommand("show", "Show a run: where it stands and the output of every block.") { new CommandUsage(), new HelpOption() };
        show.Add("<run-id>", "The id of the run.", value => runId = value);
        show.Add((_, _) => Run(context, "show", async (factory, _, _) => Shown(await factory.GetRun(Required(runId, "the id of the run"), true))));
        root.Add(show);

        string? block = null, port = null, note = null;
        var decide = new AltaCommand("decide", "Choose the port of a block that waits for a person.") { new CommandUsage(), new HelpOption() };
        decide.Add("<run-id>", "The id of the run.", value => runId = value);
        decide.Add("block=", "The block that waits.", value => block = value);
        decide.Add("port=", "The port to follow.", value => port = value);
        decide.Add("note=", "A note for the blocks that come after.", value => note = value);
        decide.Add((_, _) => Run(context, "decide", async (factory, _, _) =>
            Shown(await factory.Decide(Required(runId, "the id of the run"), Required(block, "the block with --block"), Required(port, "the port with --port"), note))));
        root.Add(decide);

        string? failed = null;
        var retry = new AltaCommand("retry", "Run a block again that failed or was interrupted.") { new CommandUsage(), new HelpOption() };
        retry.Add("<run-id>", "The id of the run.", value => runId = value);
        retry.Add("block=", "The block to run again.", value => failed = value);
        retry.Add((_, _) => Run(context, "retry", async (factory, _, _) =>
            Shown(await factory.Retry(Required(runId, "the id of the run"), Required(failed, "the block with --block")))));
        root.Add(retry);
        return root;
    }

    private static string Required(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException("Give " + what + ".") : value;

    // The commands answer in the language of the host. The canvas chooses the language of its window itself.
    private static string HostLanguage => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en";

    private static object Summary(RunInfo run) => new { run.Id, run.Workflow, run.Status, run.Waiting, Error = run.Error?.In(HostLanguage), run.CreatedAt };

    private static object Shown(RunInfo run) => new
    {
        run.Id, run.Workflow, run.Project, run.Status, Error = run.Error?.In(HostLanguage), run.Waiting, run.Task, run.CreatedAt,
        Blocks = run.Blocks.Select(b => new { b.Block, b.Round, b.Status, b.Port, b.Output, Reason = b.Reason?.In(HostLanguage) })
    };

    private readonly ConcurrentDictionary<string, string> directories = new();

    private async Task<string> ProjectDirectory(string project, CancellationToken token)
    {
        if (directories.TryGetValue(project, out var known)) return known;
        var detail = (await Alta(project, "alta.project.detail", ["project", "show", project], null, token)).Single();
        return directories[project] = Path.GetFullPath(detail.GetProperty("projectPath").GetString()!);
    }

    private async ValueTask<int> Run(PluginAltaCommandContext context, string name, Func<IFactoryService, string, CancellationToken, Task<object>> action)
    {
        try
        {
            if (context.SourceProjectId is not string project) throw new InvalidOperationException("Run this command from a session of a project.");
            var factory = service ?? throw new InvalidOperationException("The Factory service is not connected: " + state + ".");
            var result = await action(factory, project, context.CancellationToken);
            context.Stdout.WriteLine(JsonSerializer.Serialize(new { type = "factory.flow." + name, result }, Web));
            return 0;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            context.Stderr.WriteLine(JsonSerializer.Serialize(new { type = "factory.flow." + name + ".error", message = Message.FromWire(error.Message).In(HostLanguage) }, Web));
            return 1;
        }
    }
}
