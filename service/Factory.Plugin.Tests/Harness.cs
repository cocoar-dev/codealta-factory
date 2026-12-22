using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodeAlta.Plugins.Abstractions;
using Factory.Contracts;
using Factory.Service;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Factory.Tests;

// The plugin finds the service through FACTORY_HOME, which is one for the whole process.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Factory.Plugin.Tests;

// The host services CodeAlta gives a plugin, as far as the bridge uses them. Everything else stays a no-op.
// state: what the plugin keeps; it outlasts a reload, as in CodeAlta.
internal sealed class TestServices(FakeCodeAlta alta, TestState? state = null) : IPluginServices
{
    private readonly NoopPluginServices none = NoopPluginServices.Create();
    public readonly TestTasks TaskService = new();
    public readonly TestUi UiService = new();
    public readonly TestState StateStore = state ?? new();

    public XenoAtom.Logging.Logger Logger => none.Logger;
    public IPluginUiService Ui => UiService;
    public IPluginStateStore State => StateStore;
    public IPluginDatabase Database => none.Database;
    public IPluginWorkspaceService Workspace => none.Workspace;
    public IPluginSessionService Sessions => none.Sessions;
    public IPluginPromptService Prompts => none.Prompts;
    public IPluginAgentService Agents => none.Agents;
    public IPluginTaskService Tasks => TaskService;
    public IPluginAltaService Alta => alta;
    public IPluginCanvasService Canvases => none.Canvases;
}

// Runs the background work of the plugin and stops it when the plugin is unloaded.
internal sealed class TestTasks : IPluginTaskService
{
    private readonly CancellationTokenSource unloaded = new();
    private readonly ConcurrentBag<Task> running = [];
    public bool HasRunningTasks => running.Any(t => !t.IsCompleted);
    public int RunningTaskCount => running.Count(t => !t.IsCompleted);

    public PluginTaskHandle Run(string name, Func<CancellationToken, ValueTask> work, PluginTaskOptions? options = null)
    {
        var task = Task.Run(async () =>
        {
            try { await work(unloaded.Token); }
            catch (OperationCanceledException) when (unloaded.IsCancellationRequested) { }
        });
        running.Add(task);
        return new PluginTaskHandle(name, name, false, DateTimeOffset.UtcNow, task, unloaded.Cancel);
    }

    public async ValueTask WhenIdleAsync(CancellationToken cancellationToken = default) => await Task.WhenAll(running).WaitAsync(cancellationToken);

    public async Task Unload()
    {
        await unloaded.CancelAsync();
        await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(10));
    }
}

internal sealed class TestState : IPluginStateStore
{
    private readonly ConcurrentDictionary<string, string> values = new();
    public string GetDirectory(PluginStateScope scope) => Path.GetTempPath();
    public ValueTask<T?> ReadJsonAsync<T>(PluginStateScope scope, string name, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(values.TryGetValue(scope + "/" + name, out var json) ? JsonSerializer.Deserialize<T>(json) : default);
    public ValueTask WriteJsonAsync<T>(PluginStateScope scope, string name, T value, CancellationToken cancellationToken = default)
    {
        values[scope + "/" + name] = JsonSerializer.Serialize(value);
        return ValueTask.CompletedTask;
    }
    public ValueTask DeleteAsync(PluginStateScope scope, string name, CancellationToken cancellationToken = default)
    {
        values.TryRemove(scope + "/" + name, out _);
        return ValueTask.CompletedTask;
    }
}

internal sealed class TestUi : IPluginUiService
{
    public readonly ConcurrentQueue<PluginNotification> Notifications = new();
    public Func<string, Task<bool>>? Confirm { get; set; }
    public string? ReviewReason { get; set; }
    public bool HasInteractiveUi => Confirm != null;
    public ValueTask NotifyAsync(string message, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    public ValueTask NotifyAsync(PluginNotification notification, CancellationToken cancellationToken = default)
    {
        Notifications.Enqueue(notification);
        return ValueTask.CompletedTask;
    }
    public ValueTask<bool> ConfirmAsync(string title, string message, CancellationToken cancellationToken = default) =>
        new(Confirm?.Invoke(message) ?? throw new NotSupportedException());
    public ValueTask<string?> InputAsync(string title, string? initialText = null, CancellationToken cancellationToken = default) =>
        HasInteractiveUi ? ValueTask.FromResult(ReviewReason) : throw new NotSupportedException();
    public ValueTask<string?> EditTextAsync(string title, string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public ValueTask<T?> SelectAsync<T>(string title, IReadOnlyList<PluginSelectItem<T>> items, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public ValueTask ShowDialogAsync(PluginDialogRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public ValueTask<PluginDialogResponse?> ShowDialogForResultAsync(PluginDialogRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public void InvalidateButtons() { }
    public void InvalidateLandingCards() { }
    public void InvalidateContent() { }
}

// What an alta factory command printed, and how it ended.
internal sealed record Output(int ExitCode, string Stdout, string Stderr)
{
    public JsonNode Result => JsonNode.Parse(Stdout)!["result"]!;
    public string Error => JsonNode.Parse(Stderr)!["message"]!.GetValue<string>();
}

// A Factory service on a port of its own, its folder, and the CodeAlta the plugin talks to. The plugin is loaded as
// CodeAlta loads it; Reload unloads it and loads a new one, as alta plugin reload does.
internal sealed class Bridge : IAsyncDisposable
{
    private readonly string home;
    private WebApplication app;
    private TestServices services;
    public readonly FakeCodeAlta Alta = new();
    private readonly TestState state = new();
    private readonly List<TestServices> beside = [];
    public FactoryPlugin Plugin { get; private set; }
    public TestUi Ui => services.UiService;

    // The project of the calling session, and a second one.
    public readonly FakeCodeAlta.Project Here, Other;

    private Bridge(string home, WebApplication app)
    {
        (this.home, this.app) = (home, app);
        Here = Project("p-here", "here");
        Other = Project("p-other", "other");
        (services, Plugin) = Load();
    }

    public static async Task<Bridge> Start()
    {
        var home = TestFolders.New("plugin");
        Environment.SetEnvironmentVariable("FACTORY_HOME", home);
        // The commands answer in the language of the host; the tests read them in English, whatever this computer speaks.
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.CurrentUICulture =
            System.Globalization.CultureInfo.GetCultureInfo("en");
        var app = FactoryApp.Create(home, 0, Path.Combine(home, "missing-fixture-gh"));
        await app.StartAsync();
        var bridge = new Bridge(home, app);
        await bridge.Connected();
        return bridge;
    }

    public FakeCodeAlta.Project Project(string id, string slug)
    {
        var path = Path.Combine(home, "projects", slug);
        Directory.CreateDirectory(path);
        var project = new FakeCodeAlta.Project(id, slug, path);
        Alta.Projects.Add(project);
        return project;
    }

    // Only the test process sees this SSH command. git remote get-url must report a GitHub
    // URL, but no fetch, even with a custom SSH command in the environment, may reach GitHub.
    private readonly string? originalSsh = Environment.GetEnvironmentVariable("GIT_SSH_COMMAND");

    public void IssueRepository(string branch)
    {
        Git(Here.Path, "init", "-q", "-b", branch);
        Git(Here.Path, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "-q", "--allow-empty", "-m", "first");
        Git(Here.Path, "clone", "-q", "--bare", ".", Path.Combine(Here.Path, ".git", "remote"));
        Git(Here.Path, "remote", "add", "origin", "git@github.com:acme/shop.git");
        File.WriteAllText(Path.Combine(Here.Path, ".git", "ssh.sh"), "#!/bin/sh\nexec git-upload-pack .git/remote\n");
        Environment.SetEnvironmentVariable("GIT_SSH_COMMAND", "sh .git/ssh.sh");
    }

    public static void Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var git = Process.Start(start)!;
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, "git " + string.Join(' ', args) + ": " + git.StandardError.ReadToEnd());
    }

    private (TestServices, FactoryPlugin) Load()
    {
        var loaded = new TestServices(Alta, state);
        var plugin = Attached(loaded, home);
        plugin.OnActivatedAsync().AsTask().GetAwaiter().GetResult();
        return (loaded, plugin);
    }

    // A plugin with its host services, not activated: it does not connect to a service.
    public static FactoryPlugin Unconnected() => Attached(new TestServices(new FakeCodeAlta()), TestFolders.New("unconnected"));

    private static FactoryPlugin Attached(TestServices services, string home, bool developer = false)
    {
        var plugin = new FactoryPlugin();
        plugin.AttachRuntimeContext(new PluginRuntimeContext
        {
            Services = services, Logger = services.Logger, Plugin = plugin.Describe()!, PackageDirectory = home,
            Host = new PluginHostInfo
            {
                ApplicationName = "CodeAlta", Version = "test", HostApiVersion = "test", UserDataDirectory = home, CurrentWorkingDirectory = home, IsDeveloper = developer
            }
        });
        return plugin;
    }

    // The turn the service gets for a request it sends to the plugin.
    public async Task<AgentTurn> Ask(AgentRequest request) =>
        await app.Services.GetRequiredService<FactoryCore>().Agents.Turn(request, (await state.ReadJsonAsync<string>(PluginStateScope.User, "instance"))!).WaitAsync(TimeSpan.FromSeconds(20));

    // A second CodeAlta beside this one on the same profile: it shares what the plugin keeps, and has sessions of its
    // own. developer: the developer instance (alta --dev). It is connected when this returns; Close ends it, and
    // returns when the service knows.
    public async Task<(FakeCodeAlta Alta, Func<Task> Close)> Beside(bool developer)
    {
        var alta = new FakeCodeAlta();
        alta.Projects.AddRange(Alta.Projects);
        var loaded = new TestServices(alta, state);
        beside.Add(loaded);
        var connections = app.Services.GetRequiredService<ConnectionRegistry>();
        var before = connections.Count;
        await Attached(loaded, home, developer).OnActivatedAsync();
        await Until(() => connections.Count == before + 1, "the second CodeAlta connects to the service");
        return (alta, async () =>
        {
            await loaded.TaskService.Unload();
            await Until(() => connections.Count == before, "the service knows that the second CodeAlta is gone");
        });
    }

    // Keep the plugin and its pending calls alive, but let a run end while nobody
    // can deliver its RunChanged. The next registration must recover that state.
    public async Task RestartService(Func<RunEngine, Task> offline)
    {
        Plugin.AutoStartEnabled = false;
        await app.StopAsync();
        await app.DisposeAsync();
        app = FactoryApp.Create(home, 0, Path.Combine(home, "missing-fixture-gh"));
        await offline(app.Services.GetRequiredService<FactoryCore>().Engine);
        await app.StartAsync();
        await Connected();
    }

    public async Task Reload()
    {
        await services.TaskService.Unload();
        (services, Plugin) = Load();
        await Connected();
    }

    private async Task Connected() => await Until(async () => (await Flow(Here.Id, "list")).ExitCode == 0, "the plugin connects to the service");

    internal FactoryCore Core => app.Services.GetRequiredService<FactoryCore>();

    internal async Task<RunInfo> StartInvocationTrial(string name)
    {
        var started = await Session(Here.Id, "Trial", null, "start", "--workflow", name, "--stdin");
        Assert.True(started.ExitCode == 0, started.Stderr);
        return await Core.Engine.Get(started.Result["id"]!.ToString(), false);
    }

    // connections: "from.port -> to", with start and end as the ends of the workflow.
    public void Workflow(FakeCodeAlta.Project project, string name, object[] blocks, string[] connections) => Workflow(project, name, null, blocks, connections);

    // worktree: the run works in a worktree of its own.
    public void Workflow(FakeCodeAlta.Project project, string name, bool? worktree, object[] blocks, string[] connections) =>
        Write(Path.Combine(project.Path, ".alta", "factory", "workflows", name), worktree, blocks, connections);

    // A shared workflow, for every project: shared/<name>.
    public void SharedWorkflow(string name, object[] blocks, string[] connections) => Write(Path.Combine(home, "workflows", name), null, blocks, connections);

    private static void Write(string folder, bool? worktree, object[] blocks, string[] connections)
    {
        Directory.CreateDirectory(folder);
        var definition = new
        {
            version = 3, worktree, blocks,
            connections = connections.Select(c => c.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Select(p => new { from = p[0].Split('.')[0], port = p[0].Split('.')[1], to = p[2] })
        };
        File.WriteAllText(Path.Combine(folder, "workflow.json"), JsonSerializer.Serialize(definition));
    }

    public static object Wait(string id, params string[] ports) => new { id, type = "wait", ports };
    public static object Agent(string id, string prompt, params string[] ports) => new { id, type = "agent", prompt, ports = ports.Length == 0 ? null : ports };
    public static object Agent(string id, string prompt, string? profile, string? model, string? tier, string? reasoning) =>
        new { id, type = "agent", prompt, profile, model, tier, reasoning };
    public static string Result(string port, string summary = "erledigt") => $"Fertig.\n```json\n{{\"port\": \"{port}\", \"summary\": \"{summary}\"}}\n```";

    // Runs alta factory <args> as a session of the project caller would, or, with no caller, as a terminal or a client
    // of the MCP server of CodeAlta would; Session also with standard input and the id of that session.
    public async Task<Output> Flow(string? caller, params string[] args) => await Session(caller, null, null, args);

    public Task<Output> Session(string? caller, string? stdin, string? session, params string[] args) =>
        Command(caller, stdin, session, null, args);

    public async Task<Output> Command(string? caller, string? stdin, string? session, string? agent, params string[] args)
    {
        using StringWriter stdout = new(), stderr = new();
        var contribution = Plugin.GetAltaCommands().Single();
        var context = new PluginAltaCommandContext
        {
            Plugin = Plugin.Describe()!, CorrelationId = Guid.NewGuid().ToString("N"), Services = services, SourceProjectId = caller, SourceSessionId = session, SourceAgentId = agent,
            Stdin = new StringReader(stdin ?? ""), Stdout = stdout, Stderr = stderr, CancellationToken = CancellationToken.None
        };
        var command = (XenoAtom.CommandLine.Command)contribution.CreateCommandNode(context);
        var exit = await command.RunAsync(args, new XenoAtom.CommandLine.CommandRunConfig(120, 30) { Out = stdout, Error = stderr });
        return new Output(exit, stdout.ToString().Trim(), stderr.ToString().Trim());
    }

    public static async Task Until(Func<Task<bool>> reached, string what, int seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (!await reached())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Waited for: " + what);
            await Task.Delay(50);
        }
    }

    public static Task Until(Func<bool> reached, string what, int seconds = 20) => Until(() => Task.FromResult(reached()), what, seconds);

    // The run as alta factory show prints it.
    public async Task<JsonNode> Show(string runId) => (await Flow(Here.Id, "show", runId)).Result;

    public async ValueTask DisposeAsync()
    {
        Environment.SetEnvironmentVariable("GIT_SSH_COMMAND", originalSsh);
        foreach (var second in beside) await second.TaskService.Unload();
        await services.TaskService.Unload();
        await app.StopAsync();
        await app.DisposeAsync();
        TestFolders.Delete(home);
    }
}
