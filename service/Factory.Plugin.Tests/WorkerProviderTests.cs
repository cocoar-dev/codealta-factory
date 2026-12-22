using System.Text.Json;
using CodeAlta.Agent;
using CodeAlta.Agent.Runtime;
using Factory.Tests;

namespace Factory.Plugin.Tests;

public class WorkerProviderTests
{
    // CodeAlta's script prompt with the instructions that issue@ready appends.
    internal static string Prompt(string args, string worker = "abc") => $$"""
        Run the script `factory/worker` of the library with `exec`, as written below. If it finishes now, answer with its result in a few lines. If it goes on in the background, end the turn: its result comes back as a prompt.

        ```js
        // @exec: {"title": "factory/worker"}
        return await workflow("factory/worker", {{args}});
        ```
        This run holds the issue until it ends: run `alta automation work complete {{worker}}` once the work is done, or `alta automation work fail {{worker}}` when it cannot be done.
        """;

    // The real CodeAlta agent loop, with a recording exec instead of a GitHub worker.
    internal static async Task<List<string>> Calls(string prompt, bool interactive = false)
    {
        var root = TestFolders.New("worker");
        var id = new ModelProviderId("trial");
        await using var provider = FactoryPlugin.WorkerRuntime(new ModelProviderDescriptor(id, "Trial"));
        Assert.Equal("worker", Assert.Single((await provider.ProbeAsync()).Models).Id);
        await using var runtime = new AgentRuntime(id, "Trial", new AgentRuntimeOptions
        {
            StateRootPath = root,
            Providers = [provider.CreateProviderRegistration()]
        });
        var calls = new List<string>();
        var exec = new AgentToolDefinition(new AgentToolSpec("exec", "Run code", JsonSerializer.SerializeToElement(new { type = "object" })),
            (invocation, _) =>
            {
                calls.Add(invocation.Arguments.GetProperty("code").GetString()!);
                return Task.FromResult(new AgentToolResult(true, [new AgentToolResultItem.Text("Script running in the background.")]));
            });
        await using var session = await runtime.CreateSessionAsync(new AgentSessionCreateOptions
        {
            ProviderKey = id.Value, Model = "worker", WorkingDirectory = root, Tools = [exec], HasInteractiveUser = true,
            OnPermissionRequest = (_, _) => Task.FromResult(new AgentPermissionDecision(AgentPermissionDecisionKind.AllowOnce))
        });
        await session.SendAsync(new AgentSendOptions { Input = AgentInput.Text(prompt), Provenance = interactive ? null : AgentPromptProvenance.Automation });
        await session.SendAsync(new AgentSendOptions { Input = AgentInput.Text("Script run-123 (factory/worker) ended:\n" + prompt) });
        return calls;
    }

    private static async Task<(string Session, string Run)> StartTrial(Bridge bridge)
    {
        var session = bridge.Alta.Add(bridge.Here.Id, "Worker");
        bridge.Workflow(bridge.Here, "trial", [Bridge.Wait("decision", "pass")],
            ["start.next -> decision", "decision.pass -> end"]);
        var started = await bridge.Session(bridge.Here.Id, "Test", session.Id, "start", "--workflow", "trial", "--stdin");
        var id = started.Result["id"]!.GetValue<string>();
        return (session.Id, id);
    }

    internal static Task<AgentToolResult> Wait(FactoryPlugin plugin, string session, string runId, CancellationToken token = default)
    {
        var tool = Assert.Single(plugin.GetAgentTools(), t => t.Definition.Spec.Name == "factory_wait").Definition;
        Assert.Equal(AgentToolExposure.Scripts, tool.Spec.Exposure);
        return tool.Handler(new AgentToolInvocation(new ModelProviderId("trial"), session, "call", "factory_wait",
            JsonSerializer.SerializeToElement(new { runId })), token);
    }

    [Fact]
    public async Task Only_the_owner_sees_the_end_whether_it_waits_before_or_after_it()
    {
        await using var bridge = await Bridge.Start();
        var (session, id) = await StartTrial(bridge);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pending = Wait(bridge.Plugin, session, id, limit.Token);
        Assert.False((await Wait(bridge.Plugin, "other", id, limit.Token)).Success);
        Assert.False(pending.IsCompleted);

        var decision = await bridge.Flow(bridge.Here.Id, "decide", id, "--block", "decision", "--port", "pass");
        Assert.Equal(0, decision.ExitCode);
        var finished = (await pending).Structured!.Value;
        Assert.Equal(id, finished.GetProperty("id").GetString());
        Assert.Equal("success", finished.GetProperty("outcome").GetString());
        Assert.True(finished.GetProperty("checks").GetInt32() >= 2);
        Assert.False(finished.TryGetProperty("blocks", out _));
        var late = (await Wait(bridge.Plugin, session, id, limit.Token)).Structured!.Value;
        Assert.Equal(1, late.GetProperty("checks").GetInt32());
    }

    [Fact]
    public async Task Reconnecting_recovers_an_end_whose_notification_could_not_be_delivered()
    {
        await using var bridge = await Bridge.Start();
        var (session, id) = await StartTrial(bridge);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var pending = Wait(bridge.Plugin, session, id, limit.Token);
        Assert.False((await Wait(bridge.Plugin, "other", id, limit.Token)).Success);
        await bridge.RestartService(async engine =>
        {
            await engine.Decide(id, "decision", "pass", null, by: new("canvas"));
            Assert.False(pending.IsCompleted);
        });
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("success", result.Structured!.Value.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task A_wait_without_a_connection_can_be_cancelled_by_the_script_or_plugin()
    {
        var plugin = new FactoryPlugin();
        using var stop = new CancellationTokenSource();
        var first = Wait(plugin, "s", "first", stop.Token);
        var second = Wait(plugin, "s", "second");
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(second.IsCompleted);
        await plugin.OnDeactivatingAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Only_the_plugin_worker_runs_once_and_issue_text_stays_data()
    {
        var plugin = new FactoryPlugin();
        Assert.Equal("factory-worker", Assert.Single(plugin.GetModelProviders()).ProviderType);
        Assert.Null(Assert.Single(plugin.GetScripts(), s => s.Name == "factory/worker").Validate());
        var json = JsonSerializer.Serialize(new { workflow = "trial", @event = new { kind = "issue", @event = "ready", title = "\"); other(); //", number = 3 } });
        var code = Assert.Single(await Calls(Prompt(json)));
        const string prefix = "// @exec: {\"title\": \"factory/worker\", \"yield_ms\": 1}\nreturn await workflow(\"factory/worker\", JSON.parse(";
        Assert.StartsWith(prefix, code);
        Assert.EndsWith("));", code);
        Assert.Equal(json, JsonSerializer.Deserialize<string>(code[prefix.Length..^3]));
    }

    [Fact]
    public async Task No_tool_for_interactive_prompts_other_scripts_or_javascript_in_place_of_arguments()
    {
        Assert.Empty(await Calls(Prompt("{}"), interactive: true));
        Assert.Empty(await Calls(Prompt("{}").Replace("factory/worker", "other/script")));
        Assert.Empty(await Calls(Prompt("{}); other(")));
    }
}
