using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Factory.Contracts;
using Factory.Service;

namespace Factory.Tests;

public class BridgeTests
{
    [Fact]
    public async Task Service_status_counts_a_paused_leaf_but_not_a_superseded_failure()
    {
        await using var factory = new TestFactory();
        await using (var db = factory.Core.Store.Open())
        {
            db.Runs.AddRange(new RunRow { Id = "paused", Project = "test", Status = RunStatus.Running, Pause = "{}" },
                new RunRow { Id = "working", Project = "test", Status = RunStatus.Running });
            db.Invocations.AddRange(
                new FlowInvocationRow { RunId = "paused", Id = "held", BlockId = "call", Status = RunStatus.Running },
                new FlowInvocationRow { RunId = "working", Id = "old", BlockId = "call", Status = RunStatus.Blocked },
                new FlowInvocationRow { RunId = "working", Id = "latest", BlockId = "call", Attempt = 1, Status = RunStatus.Running });
            db.Blocks.AddRange(
                new BlockRow { RunId = "paused", BlockId = "call", Status = BlockStatus.Running },
                new BlockRow { RunId = "paused", InvocationId = "held", BlockId = "child", Status = BlockStatus.Paused },
                new BlockRow { RunId = "working", BlockId = "call", CallAttempt = 1, Status = BlockStatus.Running },
                new BlockRow { RunId = "working", InvocationId = "old", BlockId = "child", Status = BlockStatus.Failed },
                new BlockRow { RunId = "working", InvocationId = "latest", BlockId = "child", Status = BlockStatus.Running });
            await db.SaveChangesAsync();
        }
        IFactoryService api = new FactoryMethods(factory.Core, new ConnectionRegistry());
        var result = Assert.Single((await api.Status()).Projects);
        Assert.Equal(1, result.NeedsYou);
        Assert.Equal(1, result.Running);
    }

    private static AgentRequest Request(string id, string? after = null) =>
        new(id, "project-1", null, "Factory " + id, $"Factory {id}\nprompt", null, null, null, null, "", null, false, after);

    [Fact]
    public async Task Schema_commands_and_release_metadata_use_the_same_data()
    {
        await using var factory = new TestFactory();
        IFactoryService api = new FactoryMethods(factory.Core, new ConnectionRegistry());
        var manifest = WorkflowFormatsPolicy.Describe();
        Assert.Equal(JsonSerializer.Serialize(manifest), JsonSerializer.Serialize(await api.GetWorkflowFormats("", null)));
        Assert.Equal(FactoryVersion.Value, manifest.FactoryVersion);
        Assert.Equal(WorkflowFormatsPolicy.Schema(manifest.Current), await api.GetWorkflowSchema(manifest.Current));
    }

    [Fact]
    public async Task Update_inventory_reads_only_format_envelopes_and_keeps_shared_and_local_files_separate()
    {
        await using var factory = new TestFactory();
        IFactoryService api = new FactoryMethods(factory.Core, new ConnectionRegistry());
        Assert.Empty(await api.ListWorkflowFormats(factory.Project));
        var local = WorkflowFiles.Root(factory.Project);
        var shared = factory.Core.SharedWorkflowsRoot;
        static string Write(string root, string name, string json)
        {
            var path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, name)).FullName, "workflow.json");
            File.WriteAllText(path, json);
            return path;
        }
        var original = Write(local, "child", """{"version":1,"oldBlocks":{}}""");
        Write(local, "broken", "{");
        Write(local, "ambiguous", """{"version":2,"version":3}""");
        Write(shared, "child", """{"version":2}""");
        var files = await api.ListWorkflowFormats(factory.Project);
        Assert.Equal(3, files.Length);
        Assert.Equal(1, files.Single(f => f.Name == "child").Version);
        Assert.All(files.Where(f => f.Name != "child"), f => Assert.Null(f.Version));
        var common = Assert.Single(await api.ListWorkflowFormats(null));
        Assert.Equal("shared/child", common.Name);
        Assert.Equal(2, common.Version);
        Assert.Equal("""{"version":1,"oldBlocks":{}}""", File.ReadAllText(original));
    }

    [Fact]
    public void The_service_file_is_the_users_alone_and_written_in_one_piece()
    {
        var home = TestFolders.New("home");
        try
        {
            ServiceFile.Write(home, new ServiceFile.Content("http://127.0.0.1:1", "first", 1));
            ServiceFile.Write(home, new ServiceFile.Content("http://127.0.0.1:2", "second", 2));

            var path = ServiceFile.PathIn(home);
            Assert.Contains("\"second\"", File.ReadAllText(path));
            Assert.Equal([path], Directory.GetFiles(home));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(home));
            }
        }
        finally { TestFolders.Delete(home); }
    }

    [Fact]
    public void A_request_goes_only_to_the_connection_of_its_run()
    {
        var alta = new FakeCodeAlta();
        lock (alta.Connected) alta.Connected.Add("alta-2");
        var gateway = alta.Gateway = new AgentGateway(alta);
        _ = gateway.Turn(Request("a"), "alta-2");
        Assert.Equal([("alta-2", "a")], alta.Sent.Select(s => (s.Connection, s.Request.Id)));
    }

    [Fact]
    public void A_name_with_several_connections_is_the_one_that_registered_last_and_falls_back_when_that_one_goes()
    {
        var registry = new ConnectionRegistry();
        registry.Add("alta", "window");
        registry.Add("alta", "terminal");
        registry.Add("other", "elsewhere");
        Assert.Equal(("terminal", 3), (registry.ConnectionOf("alta"), registry.Count));

        // The one that stood for the name goes: the one before it does again, and is to be sent what is open.
        Assert.Equal("alta", registry.Remove("terminal"));
        Assert.Equal(("window", "alta", null), (registry.ConnectionOf("alta"), registry.InstanceOf("window"), registry.InstanceOf("terminal")));

        // One that did not stand for the name goes without a change. With the last one the name has no connection.
        registry.Add("alta", "terminal-2");
        Assert.Null(registry.Remove("window"));
        Assert.Equal("terminal-2", registry.ConnectionOf("alta"));
        Assert.Equal("alta", registry.Remove("terminal-2"));
        Assert.Null(registry.Remove("terminal-2"));
        Assert.Equal((null, 1), (registry.ConnectionOf("alta"), registry.Count));
    }

    [Fact]
    public async Task A_request_stays_open_until_its_connection_is_there_and_is_sent_again_after_a_reconnect()
    {
        var alta = new FakeCodeAlta();
        lock (alta.Connected) alta.Connected.Clear();
        var gateway = alta.Gateway = new AgentGateway(alta);
        var answer = gateway.Turn(Request("a"), "alta-1");
        Assert.Empty(alta.Sent);
        Assert.Equal(1, gateway.Count);

        lock (alta.Connected) alta.Connected.Add("alta-1");
        gateway.Changed("alta-2");
        Assert.Empty(alta.Sent);
        gateway.Changed("alta-1");
        gateway.Changed("alta-1");
        Assert.Equal(2, alta.Sent.Count);

        Assert.True(gateway.Deliver(new AgentTurn("a", "s", "t1", true, "done", null)));
        Assert.False(gateway.Deliver(new AgentTurn("a", "s", "t2", true, "nobody waits", null)));
        Assert.Equal("done", (await answer).Text);
        Assert.Equal(0, gateway.Count);
    }

    [Fact]
    public async Task A_request_hears_of_its_session_and_only_of_turns_after_the_one_it_has_seen()
    {
        var alta = new FakeCodeAlta();
        var gateway = alta.Gateway = new AgentGateway(alta);
        AgentSession? session = null;
        var next = gateway.Turn(Request("a", after: "t1"), "alta-1", started => session = started);
        gateway.Started(new AgentSession("a", "s", "/tmp/worktree"));
        Assert.Equal("/tmp/worktree", session!.Worktree);
        Assert.False(gateway.Deliver(new AgentTurn("a", "s", "t1", true, "seen already", null)));
        Assert.True(gateway.Deliver(new AgentTurn("a", "s", "t2", true, "new", null)));
        Assert.Equal("new", (await next).Text);

        gateway.Stop("a", "alta-1");
        Assert.Equal(["a"], alta.Stopped);
    }

    [Fact]
    public async Task A_call_without_the_token_is_refused()
    {
        var home = TestFolders.New("app");
        await using var app = FactoryApp.Create(home, 0);
        await app.StartAsync();
        try
        {
            var service = JsonSerializer.Deserialize<ServiceFile.Content>(File.ReadAllText(ServiceFile.PathIn(home)), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.StartsWith("http://127.0.0.1:", service.Url);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ServiceFile.PathIn(home)));
            using var http = new HttpClient { BaseAddress = new Uri(service.Url) };

            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/hub/negotiate?negotiateVersion=1", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/stop", null)).StatusCode);

            // Without the token, the service only proves who it is: the answer to a challenge needs the proof of service.json.
            var challenge = new string('7', 48);
            var hello = JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync("/hello?challenge=" + challenge));
            Assert.Equal(ServiceProof.Answer(service.Proof!, challenge), hello.GetProperty("answer").GetString());
            Assert.NotEqual(ServiceProof.Answer("not the proof", challenge), hello.GetProperty("answer").GetString());
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/hello?challenge=short")).StatusCode);

            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", service.Token);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health")).StatusCode);

            using var fromBrowser = new HttpRequestMessage(HttpMethod.Get, "/health");
            fromBrowser.Headers.Add("Origin", "https://example.org");
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(fromBrowser)).StatusCode);

            // With the token, /stop ends the service.
            Assert.Equal(HttpStatusCode.Accepted, (await http.PostAsync("/stop", null)).StatusCode);
            var stopping = app.Lifetime.ApplicationStopping;
            await Task.Delay(Timeout.Infinite, stopping).ContinueWith(_ => { }).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(stopping.IsCancellationRequested);
        }
        finally
        {
            await app.StopAsync();
            TestFolders.Delete(home);
        }
        Assert.False(File.Exists(ServiceFile.PathIn(home)));
    }
}
