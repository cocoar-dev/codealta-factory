using System.Text.Json;
using System.Text.Json.Nodes;
using CodeAlta.CodeMode;
using Factory.Contracts;
using Factory.Service;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;

namespace Factory.Plugin.Tests;

// The actual provider, Code Mode scripts, plugin commands, SignalR service and workflow.
// Only the tracker and the host's current/complete/fail calls are stand-ins. No GitHub writes.
public class WorkerTrialTests
{
    private static readonly CodeModeHost Host = new(new CodeModeApi([
        new("alta.automation.current"), new("alta.factory.start"), new("tools.factory_wait"),
        new("alta.automation.work.complete"), new("alta.automation.work.fail")]), new CodeModeScriptCache());

    private sealed class Issue(Bridge bridge, int number, string port, bool scoped = false) : ICodeModeCallHandler
    {
        private string session = "";
        private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string Worker => $"worker-{number}";
        public string Workflow => $"trial-{number}";
        private string Url => $"https://github.com/acme/shop/issues/{number}";
        private string ReleaseFile => Path.Combine(bridge.Here.Path, $"release-{number}");
        public string? RunId { get; private set; }
        public string? WaitedFor { get; private set; }
        public string? Settlement { get; private set; }
        public Task<CodeModeRunResult>? Script { get; private set; }
        public bool Ready { get; set; } = true;
        public bool Claimed => Script != null && Settlement == null;

        public void Prepare(bool withAgent = false)
        {
            bridge.Alta.Issues[number] = new JsonObject { ["url"] = Url, ["title"] = $"Trial {number}" };
            if (scoped)
            {
                var workflows = Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows");
                Write("child", """
                    {"version":4,"blocks":[{"id":"prepare","type":"command","command":"echo fixture"},{"id":"review","type":"wait","ports":["approve"]},{"id":"ok","type":"exit"}],
                     "connections":[{"from":"start","port":"next","to":"prepare"},{"from":"prepare","port":"pass","to":"review"},{"from":"review","port":"approve","to":"ok"}]}
                    """);
                Write(Workflow, """
                    {"version":4,"worktree":true,"keepWorktree":true,"blocks":[{"id":"one","type":"flow","flow":"child","ports":["ok"]},{"id":"two","type":"flow","flow":"child","ports":["ok"]}],
                     "connections":[{"from":"start","port":"next","to":"one"},{"from":"start","port":"next","to":"two"},{"from":"one","port":"ok","to":"end"},{"from":"two","port":"ok","to":"end"}]}
                    """);
                return;

                void Write(string name, string json) =>
                    File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(workflows, name)).FullName, "workflow.json"), json);
            }
            // Give each copy of the trial its own gate. Only the test can let work finish;
            // no time estimate and no manual decision determines which run finishes first.
            var flow = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "worker-trial.json")))!;
            var decision = flow["blocks"]![0]!;
            decision["decisionMode"] = "skip";
            decision["skipPort"] = port;
            var command = TestShell.Of($"echo ran >> attempts-{number}; touch started-{number}; until test -f release-{number}; do sleep 0.1; done",
                $"powershell -NoProfile -Command \"Add-Content attempts-{number} ran; Set-Content started-{number} ready; while (!(Test-Path release-{number})) {{Start-Sleep -Milliseconds 100}}\"");
            flow["blocks"]!.AsArray().Add(new JsonObject { ["id"] = "work", ["type"] = "command", ["command"] = command, ["timeout"] = "45" });
            flow["connections"]![0]!["to"] = "work";
            flow["connections"]!.AsArray().Add(new JsonObject { ["from"] = "work", ["port"] = "pass", ["to"] = "decision" });
            if (withAgent)
            {
                flow["blocks"]!.AsArray().Add(JsonSerializer.SerializeToNode(Bridge.Agent("agent", "Test.")));
                flow["connections"]!.AsArray().Add(new JsonObject { ["from"] = "start", ["port"] = "next", ["to"] = "agent" });
                flow["connections"]!.AsArray().Add(new JsonObject { ["from"] = "agent", ["port"] = "next", ["to"] = "end" });
            }
            var folder = Directory.CreateDirectory(Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows", Workflow));
            File.WriteAllText(Path.Combine(folder.FullName, "workflow.json"), flow.ToJsonString());
        }

        public async Task Take(CancellationToken token)
        {
            Assert.True(Ready);
            Assert.Null(Script);
            Ready = false;
            session = bridge.Alta.Add(bridge.Here.Id, $"Worker #{number}").Id;
            var args = JsonSerializer.Serialize(new { workflow = Workflow, @event = new { kind = "issue", @event = "ready", number, repository = "acme/shop", url = Url } });
            var code = Assert.Single(await WorkerProviderTests.Calls(WorkerProviderTests.Prompt(args, Worker)));
            var scripts = bridge.Plugin.GetScripts().ToDictionary(s => s.Name, s => CodeModeSource.Prepare(s.Content, "lib:" + s.Name));
            Script = Host.RunAsync(CodeModeSource.Prepare(code), this,
                new CodeModeRunOptions { ResolveScript = (reference, _) => ValueTask.FromResult(scripts[reference.Name!]) }, cancellationToken: token);
            await Bridge.Until(() => Script.IsCompleted || waiting.Task.IsCompleted && (scoped || File.Exists(Path.Combine(bridge.Here.Path, $"started-{number}"))),
                $"controlled step and worker wait start for issue #{number}");
            Assert.False(Script.IsCompleted, Script.IsCompleted ? (await Script).Error?.Message : null);
            Assert.NotNull(RunId);
        }

        public async Task Finish(string expected, CancellationToken token, string? successor = null)
        {
            File.WriteAllText(ReleaseFile, "go");
            var result = await Script!.WaitAsync(token);
            Assert.True(result.Status == CodeModeRunStatus.Completed, result.Error?.Message);
            Assert.Equal(expected, Settlement);
            var run = await bridge.Show(successor ?? RunId!);
            Assert.Equal("finished", run["status"]!.GetValue<string>());
            var choice = run["events"]!.AsArray().Single(e => e!["kind"]!.GetValue<string>() == "decide")!;
            Assert.Equal("skip", choice["by"]!["kind"]!.GetValue<string>());
            Assert.Equal(port, choice["detail"]!.GetValue<string>());
        }

        public async ValueTask<CodeModeCallResult> InvokeAsync(CodeModeCall call, CancellationToken token)
        {
            var args = JsonNode.Parse(call.ArgumentsJson)!;
            switch (call.Path)
            {
                case "alta.automation.current":
                    return CodeModeCallResult.Success(JsonSerializer.Serialize(new object[] {
                        new { type = "alta.automation", script = "factory/worker", triggers = new[] { "issue@ready:factory-trial" } },
                        new { type = "alta.automation.run", id = Worker, projectId = bridge.Here.Id, sessionId = session,
                            status = "running", trigger = "issue", detail = $"#{number} Trial" }
                    }));
                case "alta.factory.start":
                    Assert.Null(RunId);
                    Assert.Equal(number.ToString(), args["issue"]!.GetValue<string>());
                    var start = await bridge.Session(bridge.Here.Id, null, session, "start", "--workflow", args["workflow"]!.GetValue<string>(), "--issue", number.ToString());
                    Assert.True(start.ExitCode == 0, start.Stderr);
                    RunId = start.Result["id"]!.GetValue<string>();
                    return CodeModeCallResult.Success(start.Stdout);
                case "tools.factory_wait":
                    Assert.Equal(RunId, args["runId"]!.GetValue<string>());
                    var pending = WorkerProviderTests.Wait(bridge.Plugin, session, RunId!, token);
                    waiting.SetResult();
                    var end = await pending;
                    Assert.True(end.Success, end.Error);
                    WaitedFor = end.Structured!.Value.GetProperty("id").GetString();
                    return CodeModeCallResult.Success(end.Structured!.Value.GetRawText());
                case "alta.automation.work.complete" or "alta.automation.work.fail":
                    Assert.Null(Settlement);
                    Assert.Equal(Worker, args["runId"]!.GetValue<string>());
                    Settlement = call.Path.EndsWith(".complete") ? "completed" : "failed";
                    return CodeModeCallResult.Success(JsonSerializer.Serialize(new { type = "alta.automation.work.ended", runId = Worker, status = Settlement }));
                default: throw new InvalidOperationException(call.Path);
            }
        }
    }

    [Theory]
    [InlineData("finish")]
    [InlineData("cancel")]
    [InlineData("restart")]
    [InlineData("continue")]
    [InlineData("restart-scoped")]
    [InlineData("continue-scoped")]
    public async Task Parallel_subflows_keep_one_worker_claim_until_the_root_or_its_linked_successor_ends(string transition)
    {
        await using var bridge = await Bridge.Start();
        bridge.IssueRepository("main");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var issue = new Issue(bridge, 31, "approve", scoped: true);
        issue.Prepare();
        await issue.Take(limit.Token);
        var engine = bridge.Core.Engine;
        var original = issue.RunId!;
        List<BlockRow> waiting = [];
        await Bridge.Until(async () =>
        {
            await using var db = bridge.Core.Store.Open();
            waiting = await db.Blocks.Where(b => b.RunId == original && b.BlockId == "review" && b.Status == BlockStatus.Waiting).ToListAsync();
            return waiting.Count == 2;
        }, "both private decisions wait on the same root");
        await engine.DecideInvocation(BlockExecution.Of(waiting[0]), "approve");
        await Bridge.Until(async () => (await engine.Get(original, false)).Blocks.Any(b => b.Status == BlockStatus.Done),
            "one subflow returns but the remaining decision still holds the root");
        Assert.False(issue.Script!.IsCompleted);
        Assert.Null(issue.Settlement);
        Assert.Single(await engine.List(bridge.Here.Id));
        var terminal = original;

        if (transition == "finish") await engine.DecideInvocation(BlockExecution.Of(waiting[1]), "approve");
        else if (transition == "cancel")
            Assert.Equal("confirmed", (await engine.Cancel(original)).Cancellation);
        else
        {
            var restart = transition.StartsWith("restart", StringComparison.Ordinal);
            var scopedSuccessor = transition.EndsWith("-scoped", StringComparison.Ordinal);
            var workflow = restart || scopedSuccessor ? issue.Workflow : "successor";
            if (!scopedSuccessor)
                bridge.Workflow(bridge.Here, workflow, true, [Bridge.Wait("owner", "approve")], ["start.next -> owner", "owner.approve -> end"]);
            var root = await engine.Get(original, true);
            var address = $"projects/{bridge.Here.Slug}/{workflow}";
            var definition = await bridge.Core.LoadWorkflow(address, bridge.Here.Path);
            RunInfo next;
            if (restart)
            {
                bridge.Workflow(bridge.Here, "independent", false, [Bridge.Wait("owner", "approve")], ["start.next -> owner", "owner.approve -> end"]);
                var otherAddress = $"projects/{bridge.Here.Slug}/independent";
                var other = await engine.Start(await bridge.Core.LoadWorkflow(otherAddress, bridge.Here.Path),
                    new(otherAddress, bridge.Here.Id, bridge.Here.Path, "Independent"), await Connection(original));
                var request = new StartRunRequest(address, bridge.Here.Id, bridge.Here.Path, "Replacement", Source: root.Source, RestartOf: original);
                var connection = await Connection(original);
                next = await engine.Restart(original, definition, request, connection);
                Assert.Equal(next.Id, (await engine.Get(original, false)).RestartedBy);
                Assert.Equal(RunStatus.Running, (await engine.Get(other.Id, false)).Status);
            }
            else
            {
                var folder = WorkflowFiles.FolderOf(bridge.Here.Path, workflow);
                var preview = await engine.ContinuePreview(original, address, folder, definition, [], by: new("canvas"), migrate: true);
                Assert.Null(preview.Refused);
                Assert.Empty(preview.Faults);
                next = await engine.Continue(new(original, address, "Take over", preview.Confirmation, preview.NeedsEffects, Origin: new("canvas"), Migrate: true),
                    definition, folder, await Connection(original));
                Assert.Equal(root.Worktree, next.Worktree);
                Assert.Equal(next.Id, (await engine.Get(original, false)).ContinuedBy);
            }
            Assert.False(issue.Script!.IsCompleted);
            Assert.Null(issue.Settlement);
            terminal = next.Id;
            if (!scopedSuccessor) await engine.Decide(next.Id, "owner", "approve", null, by: new("canvas"));
            else
            {
                List<BlockRow> successors = [];
                await Bridge.Until(async () =>
                {
                    await using var db = bridge.Core.Store.Open();
                    successors = await db.Blocks.Where(b => b.RunId == next.Id && b.BlockId == "review" && b.Status == BlockStatus.Waiting).ToListAsync();
                    return successors.Count == 2;
                }, "the replacement runs its frozen subflows");
                foreach (var wait in successors) await engine.DecideInvocation(BlockExecution.Of(wait), "approve");
            }
        }
        var settled = await issue.Script!.WaitAsync(limit.Token);
        Assert.True(settled.Status == CodeModeRunStatus.Completed, settled.Error?.Message);
        Assert.Equal(transition == "cancel" ? "failed" : "completed", issue.Settlement);
        Assert.Equal(terminal, issue.WaitedFor);
        if (transition == "finish")
        {
            await Bridge.Until(async () => (await engine.Get(original, false)).Checkpoints is { Length: > 0 },
                "the root keeps a checkpoint after the private leaves finish");
            Assert.All((await engine.Get(original, false)).Checkpoints!,
                checkpoint => Assert.True(checkpoint.AfterBlock is null or "one" or "two"));
        }

        async Task<string> Connection(string id)
        {
            await using var db = bridge.Core.Store.Open();
            return (await db.Runs.SingleAsync(r => r.Id == id)).Connection;
        }
    }

    [Fact]
    public async Task Two_places_hold_independent_runs_and_only_released_places_take_more_eligible_work()
    {
        await using var bridge = await Bridge.Start();
        bridge.IssueRepository("main");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = limit.Token;
        Issue[] issues = [new(bridge, 1, "pass"), new(bridge, 2, "fail"), new(bridge, 3, "pass"), new(bridge, 4, "stop"), new(bridge, 5, "pass")];
        foreach (var issue in issues) issue.Prepare();
        // Model the two places at the automation boundary. A script return alone is not a release.
        async Task Look()
        {
            foreach (var issue in issues.Where(i => i.Ready).Take(2 - issues.Count(i => i.Claimed))) await issue.Take(token);
        }
        await Look();
        Assert.Equal(2, (await bridge.Flow(bridge.Here.Id, "list")).Result.AsArray().Count);
        Assert.True(issues[0].Claimed && issues[1].Claimed);
        Assert.Equal(2, bridge.Alta.Sessions.Count);
        issues[2].Ready = false;
        await issues[1].Finish("failed", token);
        await Look();
        Assert.True(issues[0].Claimed && issues[3].Claimed);
        Assert.Null(issues[2].Script);
        Assert.Null(issues[4].Script);
        await issues[0].Finish("completed", token);
        await Look();
        Assert.True(issues[3].Claimed && issues[4].Claimed);
        await issues[3].Finish("failed", token);
        await issues[4].Finish("completed", token);
        Assert.DoesNotContain(issues, issue => issue.Claimed);
        Assert.Equal(4, bridge.Alta.Sessions.Count);
        Assert.DoesNotContain(bridge.Alta.Calls, c => c.Args is ["issue", "show", "3", ..]);
        Assert.Equal(4, (await bridge.Flow(bridge.Here.Id, "list")).Result.AsArray().Count);
    }

    [Fact]
    public async Task A_service_restart_holds_the_issue_and_does_not_repeat_an_interrupted_command()
    {
        await using var bridge = await Bridge.Start();
        bridge.IssueRepository("main");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var issue = new Issue(bridge, 8, "pass");
        issue.Prepare();
        await issue.Take(limit.Token);
        var id = issue.RunId!;
        await bridge.RestartService(_ => Task.CompletedTask);
        await Bridge.Until(async () => (await bridge.Show(id))["status"]!.GetValue<string>() == "blocked",
            "the interrupted command needs a deliberate retry");
        Assert.True(issue.Claimed);
        Assert.False(issue.Script!.IsCompleted);
        Assert.Single(File.ReadAllLines(Path.Combine(bridge.Here.Path, "attempts-8")));

        var retry = await bridge.Flow(bridge.Here.Id, "retry", id, "--block", "work");
        Assert.True(retry.ExitCode == 0, retry.Stderr);
        await issue.Finish("completed", limit.Token);
        Assert.Equal(2, File.ReadAllLines(Path.Combine(bridge.Here.Path, "attempts-8")).Length);
        Assert.Single(bridge.Alta.Sessions);
        Assert.Single((await bridge.Flow(bridge.Here.Id, "list")).Result.AsArray());
    }

    [Fact]
    public async Task A_cancel_confirmed_while_disconnected_is_settled_on_reconnect()
    {
        await using var bridge = await Bridge.Start();
        bridge.IssueRepository("main");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var issue = new Issue(bridge, 9, "pass");
        issue.Prepare();
        await issue.Take(limit.Token);
        await bridge.RestartService(async engine =>
        {
            var cancelled = await engine.Cancel(issue.RunId!);
            Assert.Equal("confirmed", cancelled.Cancellation);
            Assert.True(issue.Claimed);
            Assert.False(issue.Script!.IsCompleted);
        });
        var result = await issue.Script!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(result.Status == CodeModeRunStatus.Completed, result.Error?.Message);
        Assert.Equal("failed", issue.Settlement);
        Assert.Single(bridge.Alta.Sessions);
    }

    [Fact]
    public async Task A_confirmed_cancel_fails_the_worker_once_even_when_the_note_says_restart()
    {
        await using var bridge = await Bridge.Start();
        bridge.IssueRepository("main");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var issue = new Issue(bridge, 6, "pass");
        issue.Prepare();
        await issue.Take(limit.Token);
        var cancelled = await bridge.Flow(bridge.Here.Id, "cancel", issue.RunId!, "--note", "restart");
        Assert.Equal("confirmed", cancelled.Result["cancellation"]!.GetValue<string>());
        var result = await issue.Script!.WaitAsync(limit.Token);
        Assert.True(result.Status == CodeModeRunStatus.Completed, result.Error?.Message);
        Assert.Equal("failed", issue.Settlement);
        Assert.False(issue.Claimed);
        Assert.DoesNotContain(cancelled.Result["events"]!.AsArray(), e => e!["kind"]!.GetValue<string>() == "decide");
    }

    [Fact]
    public async Task Restart_keeps_the_claim_and_only_the_linked_replacement_settles_it()
    {
        await using var bridge = await Bridge.Start();
        bridge.IssueRepository("main");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var issue = new Issue(bridge, 7, "pass");
        issue.Prepare();
        await issue.Take(limit.Token);
        var restart = await bridge.Flow(bridge.Here.Id, "restart", issue.RunId!);
        Assert.True(restart.ExitCode == 0, restart.Stderr);
        var next = restart.Result["id"]!.GetValue<string>();
        var old = await bridge.Show(issue.RunId!);
        Assert.Equal("restarted", old["cancellation"]!.GetValue<string>());
        Assert.Equal(next, old["restartedBy"]!.GetValue<string>());
        Assert.Equal(issue.RunId, restart.Result["restartOf"]!.GetValue<string>());
        Assert.True(issue.Claimed);
        Assert.False(issue.Script!.IsCompleted);
        await issue.Finish("completed", limit.Token, next);
    }

    [Fact]
    public async Task Stopping_the_watch_of_an_agent_does_not_release_an_uncertain_claim()
    {
        await using var bridge = await Bridge.Start();
        bridge.IssueRepository("main");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var issue = new Issue(bridge, 6, "pass");
        bridge.Alta.Answer = _ => null;
        issue.Prepare(withAgent: true);
        await issue.Take(limit.Token);
        await Bridge.Until(() => bridge.Alta.Calls.Any(c => c.Args is ["session", "send", ..]), "agent starts");
        var cancelled = await bridge.Flow(bridge.Here.Id, "cancel", issue.RunId!, "--note", "Trial");
        Assert.Equal("uncertain", cancelled.Result["cancellation"]!.GetValue<string>());
        Assert.Equal("cancelled", cancelled.Result["status"]!.GetValue<string>());
        var result = await issue.Script!.WaitAsync(limit.Token);
        Assert.Equal(CodeModeRunStatus.Failed, result.Status);
        Assert.Contains("cancelled", result.Error!.Message);
        Assert.True(issue.Claimed);
        Assert.DoesNotContain(cancelled.Result["events"]!.AsArray(), e => e!["kind"]!.GetValue<string>() == "decide");
    }
}
