using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public class SubflowTests
{
    private static object Flow(string id, string flow, params string[] ports) => new { id, type = "flow", flow, ports };
    private static object Exit(string id) => new { id, type = "exit" };

    // format, then build; either ends at the exit "fail" when it fails, and build ends at "pass".
    private static void Gates(TestFactory factory, string build = "echo built")
    {
        factory.Workflow("quality-gates", new { displayName = "Quality gates" }, [Command("format", "echo formatted"), Command("build", build), Exit("pass"), Exit("fail")],
            ["start.next -> format", "format.pass -> build", "format.fail -> fail", "build.pass -> pass", "build.fail -> fail"]);
    }

    [Fact]
    public async Task A_subflow_names_repositories_owned_by_the_root_workflow()
    {
        await using var factory = new TestFactory();
        var svc = RepoTests.Repo(factory, "svc");
        // The subflow declares the repository for its own check; the workflow that uses it must have it too.
        factory.Workflow("build", new { repos = new object[] { new { name = "svc" } } },
            [new { id = "build", type = "git", repo = "svc", args = "rev-parse {repos.svc.target}" }, Exit("pass")], ["start.next -> build", "build.pass -> pass"]);
        factory.Workflow("lacking", [Flow("gates", "build", "pass")], ["start.next -> gates", "gates.pass -> end"]);
        factory.Workflow("having", new { repos = new object[] { new { name = "svc" } } }, [Flow("gates", "build", "pass")], ["start.next -> gates", "gates.pass -> end"]);

        // A subflow without repositories reads {repos.<a>.<b>} as a field of its block repos: a workflow without them runs it.
        factory.Workflow("found", [Agent("repos", "Find them."), new { id = "log", type = "git", args = "log {repos.first.path}" }, Exit("pass")],
            ["start.next -> repos", "repos.next -> log", "log.pass -> pass"]);
        factory.Workflow("uses-found", [Flow("gates", "found", "pass")], ["start.next -> gates", "gates.pass -> end"]);
        factory.Load("uses-found");

        var errors = Assert.Throws<WorkflowException>(() => factory.Load("lacking")).Message;
        Assert.Contains("gates: the subflow 'build' works in the repository 'svc', which this workflow does not have.", errors);

        var snapshot = factory.Load("having");
        Assert.Equal("svc", Assert.Single(snapshot.Repos!).Name);
        Assert.Equal("svc", snapshot.ResolvedFlows!["gates"].Definition.Block("build").Repo);
        Assert.Equal("rev-parse {repos.svc.target}", snapshot.ResolvedFlows["gates"].Definition.Block("build").Args);
        var run = await factory.Core.Engine.Start(snapshot,
            factory.Request("having") with { Repos = new() { ["svc"] = svc } }, "alta-1");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the child uses the root's pinned repository");
        var repo = Assert.Single(run.Repos!);
        Assert.Equal("svc", repo.Name);
        await using var db = factory.Core.Store.Open();
        var block = await db.Blocks.SingleAsync(b => b.RunId == run.Id && b.InvocationId != "" && b.BlockId == "build");
        Assert.Contains(RepoTests.Output(svc, "rev-parse", "main"), block.Output);
    }

    [Fact]
    public async Task Faults_of_subflows_are_named()
    {
        await using var factory = new TestFactory();
        Gates(factory);
        factory.Workflow("missing", [Flow("gates", "nowhere", "pass")], ["start.next -> gates", "gates.pass -> end"]);
        factory.Workflow("wrong-ports", [Flow("gates", "quality-gates", "pass")], ["start.next -> gates", "gates.pass -> end"]);
        factory.Workflow("plain", [Command("lint", "echo ok")], ["start.next -> lint", "lint.pass -> end"]);
        factory.Workflow("no-exit", [Flow("gates", "plain", "pass")], ["start.next -> gates", "gates.pass -> end"]);
        factory.Workflow("loop-a", [Flow("b", "loop-b", "out"), Exit("out")], ["start.next -> b", "b.out -> out"]);
        factory.Workflow("loop-b", [Flow("a", "loop-a", "out"), Exit("out")], ["start.next -> a", "a.out -> out"]);
        factory.Workflow("unnamed", [new { id = "gates", type = "flow" }], ["start.next -> gates"]);
        factory.Workflow("joined", [Command("a", "exit 0"), Command("b", "exit 0"), new { id = "gates", type = "flow", flow = "quality-gates", ports = new[] { "pass", "fail" }, join = "all" }],
            ["start.next -> a", "start.next -> b", "a.pass -> gates", "b.pass -> gates", "gates.pass -> end", "gates.fail -> end"]);
        factory.Workflow("self", [Flow("gates", "quality-gates", "pass", "fail")], ["start.next -> gates", "gates.pass -> end", "gates.fail -> gates"]);

        Assert.Contains("gates: there is no workflow 'nowhere'", Errors("missing"));
        Assert.Contains("gates: the ports are the exits of 'quality-gates': pass, fail", Errors("wrong-ports"));
        Assert.Contains("gates: the workflow 'plain' has no exit and cannot be a subflow", Errors("no-exit"));
        Assert.Contains("the subflows come back to themselves: loop-a → loop-b → loop-a", Errors("loop-a"));
        Assert.Contains("gates: choose the workflow that runs as the subflow", Errors("unnamed"));
        Assert.Equal("all", factory.Load("joined").Block("gates").Join);
        Assert.Contains(factory.Load("self").Connections, c => c is { From: "gates", Port: "fail", To: "gates" });

        string Errors(string name) => Assert.Throws<WorkflowException>(() => factory.Load(name)).Message;
    }

    [Fact]
    public void A_legacy_placeholder_can_still_read_a_flat_block_id()
    {
        var outputs = new Dictionary<string, string> { ["child.plan"] = """{"stdout":"inner"}""", ["plan"] = """{"stdout":"outer"}""" };
        Assert.Equal("inner", Placeholders.OfOutput("child.plan.stdout", outputs));
        Assert.Equal("outer", Placeholders.OfOutput("plan.stdout", outputs));
        Assert.Null(Placeholders.OfOutput("child.nothing.stdout", outputs));
    }

    [Fact]
    public async Task A_subflow_keeps_its_comments_on_its_own_blocks()
    {
        await using var factory = new TestFactory();
        factory.Workflow("inner", [Command("plan", "echo inner"), new { id = "post", type = "comment", body = "{plan.stdout}" }, Exit("done")],
            ["start.next -> plan", "plan.pass -> post", "post.next -> done"]);
        factory.Workflow("outer", [Command("plan", "echo outer"), Flow("child", "inner", "done")], ["start.next -> plan", "plan.pass -> child", "child.done -> end"]);

        var snapshot = factory.Load("outer");
        Assert.Equal("{plan.stdout}", snapshot.ResolvedFlows!["child"].Definition.Block("post").Body);
        Assert.DoesNotContain(snapshot.Blocks, b => b.Id == "child.post");
        var source = new RunSource("issue", "11", "Fixture", "https://example.invalid/issues/11", null, [], []);
        var run = await factory.Core.Engine.Start(snapshot, factory.Request("outer") with { Source = source }, "alta-1");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the scoped comment reaches the fake source");
        var comment = Assert.Single(factory.Alta.Comments);
        Assert.Equal("inner", comment.Body.Trim());
        Assert.DoesNotContain("outer", comment.Body);
    }

    [Fact]
    public async Task A_nested_merge_uses_the_pull_request_and_head_published_in_its_own_subflow()
    {
        await using var factory = new TestFactory();
        factory.Workflow("inner", [Agent("publish", "Publish from the child."), new { id = "land", type = "merge",
            pullRequest = "{publish.pullRequest}", head = "{publish.head}" }, Exit("done")],
            ["start.next -> publish", "publish.next -> land", "land.merged -> done"]);
        factory.Workflow("middle", [Flow("child", "inner", "done"), Exit("done")],
            ["start.next -> child", "child.done -> done"]);
        factory.Workflow("outer", [Agent("publish", "Publish from the root."), Flow("ship", "middle", "done")],
            ["start.next -> publish", "publish.next -> ship", "ship.done -> end"]);

        var merge = factory.Load("outer").ResolvedFlows!["ship"].Definition.ResolvedFlows!["child"].Definition.Block("land");
        Assert.Equal("{publish.pullRequest}", merge.PullRequest);
        Assert.Equal("{publish.head}", merge.Head);
        const string innerPr = "https://example.invalid/pull/22", outerPr = "https://example.invalid/pull/44";
        var innerHead = new string('b', 40);
        factory.Alta.Answer = r =>
        {
            var inner = r.Prompt.Contains("Publish from the child.", StringComparison.Ordinal);
            return "```json\n" + System.Text.Json.JsonSerializer.Serialize(new
                { port = "next", pullRequest = inner ? innerPr : outerPr, head = inner ? innerHead : new string('a', 40) }) + "\n```";
        };
        var calls = new System.Collections.Concurrent.ConcurrentQueue<string[]>();
        factory.Core.Runner.MergeCli = (_, args) =>
        {
            calls.Enqueue(args);
            return Task.FromResult(new CliResult(0, """{"state":"MERGED","mergeCommit":{"oid":"fixture"}}""", ""));
        };
        var run = await factory.Start("outer");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "only the child's pull request lands via fake gh");
        Assert.Equal(["pr", "merge", innerPr, "--merge", "--match-head-commit", innerHead],
            Assert.Single(calls, args => args is ["pr", "merge", ..]));
        Assert.DoesNotContain(calls.SelectMany(args => args), word => word == outerPr);
    }

    [Fact]
    public async Task The_parent_retains_its_call_block_and_graph_metadata()
    {
        await using var factory = new TestFactory();
        Gates(factory);
        factory.Workflow("fix", new { layout = new { gates = new[] { 300, 0 } } }, [Command("implement", "echo done"), Flow("gates", "quality-gates", "pass", "fail")],
            ["start.next -> implement", "implement.pass -> gates", "gates.pass -> end", "gates.fail -> implement"]);

        var file = Path.Combine(factory.Project, ".alta", "factory", "workflows", "fix", "workflow.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
        var original = Facts.Fingerprint(factory.Load("fix"));
        json["blocks"]![1]!["label"] = "Verify";
        json["blocks"]![1]!["description"] = "Check formatting and build.";
        json["blocks"]![1]!["appearance"] = System.Text.Json.Nodes.JsonNode.Parse("""{"width":310,"height":120}""");
        json["connections"]![3]!["waypoints"] = System.Text.Json.Nodes.JsonNode.Parse("[[100,35],[100,80]]");
        File.WriteAllText(file, json.ToJsonString());
        var definition = factory.Load("fix");
        Assert.All(definition.Connections.Where(c => c.Port == "fail"), c => Assert.Equal(35, c.Waypoints![0][1]));

        Assert.Equal(["implement", "gates"], definition.Blocks.Select(b => b.Id));
        Assert.Equal(
            ["start.next -> implement", "implement.pass -> gates", "gates.pass -> end", "gates.fail -> implement"],
            definition.Connections.Select(c => $"{c.From}.{c.Port} -> {c.To}"));
        var group = Assert.Single(definition.ResolvedFlows!).Value;
        var call = definition.Block("gates");
        Assert.Equal(original, Facts.Fingerprint(definition));
        Assert.Equal("Verify", call.Label);
        Assert.Equal("Check formatting and build.", call.Description);
        Assert.Equal(new BlockAppearance(310, 120), call.Appearance);
        Assert.Equal(("Quality gates", "quality-gates"), (group.Definition.DisplayName, group.Source));
        Assert.Equal(["format", "build", "pass", "fail"], group.Definition.Blocks.Select(b => b.Id));
        // The editor reads the file as it is.
        Assert.Equal(["implement", "gates"], WorkflowFiles.Read(WorkflowFiles.Folder("projects/test/fix", factory.Project)).Definition.Blocks.Select(b => b.Id));
    }

    [Fact]
    public async Task Subflows_nest_and_one_can_lead_straight_to_an_exit()
    {
        await using var factory = new TestFactory();
        Gates(factory);
        factory.Workflow("checks", new { context = "Keep the checks quick.", defaultModelProfile = "fast" },
            [Agent("judge", "Judge the result."), Flow("gates", "quality-gates", "pass", "fail"), Exit("ok"), Exit("bad")],
            ["start.next -> judge", "judge.next -> gates", "gates.pass -> ok", "gates.fail -> bad"]);
        factory.Workflow("through", [Exit("ok")], ["start.next -> ok"]);
        factory.Workflow("outer", [Flow("skip", "through", "ok"), Flow("all", "checks", "ok", "bad"), Command("fix", "echo fixed")],
            ["start.next -> skip", "skip.ok -> all", "all.ok -> end", "all.bad -> fix", "fix.pass -> all"]);

        var definition = factory.Load("outer");

        Assert.Equal(["skip", "all", "fix"], definition.Blocks.Select(b => b.Id));
        Assert.Contains("skip.ok -> all", Text(definition));
        Assert.Contains("fix.pass -> all", Text(definition));
        Assert.Contains("all.ok -> end", Text(definition));
        Assert.Contains("all.bad -> fix", Text(definition));
        Assert.Equal(["start.next -> ok"], Text(definition.ResolvedFlows!["skip"].Definition));
        // What the subflow tells its agents, and its model, stay with its agents.
        var checks = definition.ResolvedFlows["all"].Definition;
        Assert.Equal("Judge the result.", checks.Block("judge").Prompt);
        Assert.Equal("Keep the checks quick.", checks.Context);
        Assert.Equal("fast", checks.DefaultModelProfile);
        Assert.Equal(["gates"], checks.ResolvedFlows!.Keys);
        await factory.Core.Models.Save(new("fast", "fake:model", null, null), null);
        factory.Alta.Answer = _ => Result("next");
        var run = await factory.Start("outer");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the direct exit and the nested checks both return");
        Assert.Equal(["ok", "ok"], run.Blocks.Select(b => b.Port));
        Assert.DoesNotContain(run.Blocks, b => b.Block == "fix");
        await using var saved = factory.Core.Store.Open();
        Assert.Equal(3, await saved.Invocations.CountAsync(i => i.RunId == run.Id && i.Status == RunStatus.Finished));

        static string[] Text(WorkflowDefinition d) => d.Connections.Select(c => $"{c.From}.{c.Port} -> {c.To}").ToArray();
    }

    [Fact]
    public async Task A_workflow_with_its_own_calls_gets_terminal_edges_only_when_loaded_as_the_root()
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [Exit("out")], ["start.next -> out"]);
        factory.Workflow("middle", [Flow("child", "leaf", "out"), Exit("done")], ["start.next -> child", "child.out -> done"]);
        factory.Workflow("outer", [Flow("call", "middle", "done")], ["start.next -> call", "call.done -> end"]);

        var standalone = factory.Load("middle");
        Assert.Single(standalone.Connections, c => c is { From: "done", Port: "next", To: WorkflowDefinition.End });
        var called = factory.Load("outer").ResolvedFlows!["call"].Definition;
        Assert.Equal(["start.next -> child", "child.out -> done"], called.Connections.Select(c => $"{c.From}.{c.Port} -> {c.To}"));
        Assert.DoesNotContain(standalone.ResolvedFlows!["child"].Definition.Connections, c => c.To == WorkflowDefinition.End);
    }

    [Fact]
    public async Task Case_aliases_are_cycles_only_when_they_name_the_same_directory()
    {
        await using var factory = new TestFactory();
        factory.Workflow("Audit", [Flow("again", "audit", "done"), Exit("done")], ["start.next -> again", "again.done -> done"]);
        if (Directory.Exists(WorkflowFiles.FolderOf(factory.Project, "audit")))
        {
            var fault = Assert.Throws<WorkflowException>(() => factory.Load("Audit")).Message;
            Assert.Contains("again: the subflows come back to themselves: Audit → audit", fault);
        }
        else
        {
            factory.Workflow("audit", [Exit("done")], ["start.next -> done"]);
            Assert.Equal(["done"], factory.Load("Audit").ResolvedFlows!["again"].Definition.Blocks.Select(b => b.Id));
        }
    }

    [Fact]
    public async Task An_ancestor_alias_is_a_cycle_but_a_link_in_the_workflows_folder_is_rejected()
    {
        if (OperatingSystem.IsWindows()) return; // Windows developer mode or elevated privileges can be required to create symlinks.
        await using var factory = new TestFactory();
        factory.Workflow("cycle", [Flow("again", "cycle", "done"), Exit("done")], ["start.next -> again", "again.done -> done"]);
        // An alias above the protected folders is permitted (like macOS /var). It must not hide an immediate cycle.
        var alias = TestFolders.New("workflow-ancestor-alias");
        Directory.CreateSymbolicLink(alias, factory.Project);
        var source = WorkflowFiles.FolderOf(factory.Project, "cycle");
        try
        {
            var error = Assert.Throws<WorkflowException>(() => WorkflowFiles.Load(source, sharedRoot: factory.Core.SharedWorkflowsRoot, localRoot: WorkflowFiles.Root(alias)));
            Assert.Contains("again: the subflows come back to themselves: cycle → cycle", error.Message);
            Assert.DoesNotContain("again/again", error.Message);
            if (OperatingSystem.IsMacOS() && (source.StartsWith("/var/", StringComparison.Ordinal) || source.StartsWith("/private/var/", StringComparison.Ordinal)))
            {
                var otherSpelling = source.StartsWith("/var/", StringComparison.Ordinal) ? "/private" + source : source["/private".Length..];
                var mac = Assert.Throws<WorkflowException>(() => WorkflowFiles.Load(otherSpelling, sharedRoot: factory.Core.SharedWorkflowsRoot, localRoot: WorkflowFiles.Root(factory.Project)));
                Assert.Contains("again: the subflows come back to themselves: cycle → cycle", mac.Message);
            }
        }
        finally { Directory.Delete(alias); }

        var linked = WorkflowFiles.FolderOf(factory.Project, "linked");
        Directory.CreateSymbolicLink(linked, source);
        try
        {
            factory.Workflow("caller", [Flow("call", "linked", "done")], ["start.next -> call", "call.done -> end"]);
            Assert.Contains("is a link; the Factory does not follow it", Assert.Throws<WorkflowException>(() => factory.Load("caller")).Message);
        }
        finally { Directory.Delete(linked); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Gate_rework_uses_the_public_call_result_as_the_parent_agents_trigger(bool hasOutput)
    {
        await using var factory = new TestFactory();
        const string stderr = "stderr-diagnostic";
        var stdout = "stdout-start-" + new string('x', 1800) + "-stdout-end";
        var command = hasOutput
            ? TestShell.Of($"if test -f fixed.txt; then exit 0; fi; echo {stdout}; echo {stderr} >&2; exit 1",
                $"if exist fixed.txt (exit /b 0) else (echo {stdout}&echo {stderr} 1>&2&exit /b 1)")
            : TestShell.Exists("fixed.txt");
        factory.Workflow("quality-gates",
            [new { id = "build", type = "checks", checks = new[] { new { name = "build-check", command } } },
                Exit("pass"), new { id = "fail", type = "exit", returns = new { summary = "Needs rework", detail = "{build.failureDetail}" } }],
            ["start.next -> build", "build.pass -> pass", "build.fail -> fail"]);
        factory.Workflow("fix", [Agent("implement", "Implement.", "next"), Flow("gates", "quality-gates", "pass", "fail")],
            ["start.next -> implement", "implement.next -> gates", "gates.pass -> end", "gates.fail -> implement max=1"]);
        factory.Alta.Answer = request =>
        {
            if (request.Prompt.Contains("You run in round 2")) File.WriteAllText(factory.File("fixed.txt"), "fixed");
            return Result("next");
        };
        var started = await factory.Core.Engine.Start(factory.Load("fix"), factory.Request("fix"), "alta-1");
        var run = await factory.Until(started.Id, r => r.Status == RunStatus.Finished, "the parent reworks and calls the gate again");
        Assert.Equal(["fail", "pass"], run.Blocks.Where(b => b.Block == "gates").Select(b => b.Port));
        var failed = Assert.Single(run.Blocks, b => b is { Block: "gates", Port: "fail" });
        using var published = JsonDocument.Parse(failed.Output!);
        var callerDetail = published.RootElement.GetProperty("detail").GetString();
        var attempt = Assert.Single(run.Invocations!, i => i.Block == "gates" && i.Round == failed.Round);
        var child = await factory.Core.Engine.InvocationDetails(run.Id, attempt.Id, "alta-1");
        using var gate = JsonDocument.Parse(Assert.Single(child.Steps, step => step.Block.Block == "build").Block.Output!);
        var checkOutput = gate.RootElement.GetProperty("checks")[0].GetProperty("output").GetString();
        if (hasOutput)
        {
            Assert.Equal($"stderr:\n{stderr}\n\nstdout:\n{stdout}", checkOutput);
            Assert.Equal(checkOutput, callerDetail);
        }
        else
        {
            Assert.Equal("", checkOutput);
            Assert.Equal("0 of 1 checks passed; build-check failed.", callerDetail);
        }
        var rework = Assert.Single(factory.Alta.Sent, s => s.Request.Prompt.Contains("You run in round 2")).Request.Prompt;
        Assert.Contains("'gates' chose 'fail'", rework);
        Assert.Contains("Needs rework", rework);
        if (hasOutput)
        {
            Assert.Contains(stderr, rework);
            Assert.Contains(stdout, rework);
            Assert.DoesNotContain("build-check", rework); // Only the explicit return, not the check's private metadata.
        }
        else Assert.Contains("0 of 1 checks passed; build-check failed.", rework);
        await using var db = factory.Core.Store.Open();
        Assert.Equal(2, await db.Invocations.CountAsync(i => i.RunId == run.Id && i.Status == RunStatus.Finished));
    }

    [Fact]
    public async Task A_frozen_subflow_keeps_its_script_and_its_wait_after_the_source_changes()
    {
        await using var factory = new TestFactory();
        factory.Workflow("approved", [Script("fragile"), Wait("approval", "approve"), Exit("done")],
            ["start.next -> fragile", "fragile.next -> approval", "approval.approve -> done"], ("fragile.ts", $$"""
                import * as cli from 'cli';
                const r = await cli.Run("{{TestShell.Exists("ready.txt")}}");
                if (r.ExitCode !== 0) throw new Error("not ready");
                export const result = { port: "next", output: "ready" };
                """));
        factory.Workflow("release", [Flow("check", "approved", "done")], ["start.next -> check", "check.done -> end"]);

        var frozen = System.Text.Json.JsonSerializer.Serialize(factory.Load("release"), WorkflowDefinition.Json);
        factory.Workflow("approved", [Exit("done")], ["start.next -> done"]);
        File.Delete(Path.Combine(WorkflowFiles.FolderOf(factory.Project, "approved"), "fragile.ts"));
        var saved = System.Text.Json.JsonSerializer.Deserialize<WorkflowDefinition>(frozen, WorkflowDefinition.Json)!.ResolvedFlows!["check"].Definition;
        Assert.Contains("not ready", saved.Block("fragile").Script);
        Assert.Equal("wait", saved.Block("approval").Type);
        Assert.Single(factory.Load("release").ResolvedFlows!["check"].Definition.Blocks);
        File.WriteAllText(factory.File("ready.txt"), "fixture");
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<WorkflowDefinition>(frozen, WorkflowDefinition.Json)!;
        var started = await factory.Core.Engine.Start(snapshot, factory.Request("release"), "alta-1");
        await factory.Until(started.Id, r => r.Invocations is [{ InputStatus: "waiting" }], "the captured script still runs and reaches the captured wait");
        await using var db = factory.Core.Store.Open();
        var approval = await db.Blocks.AsNoTracking().SingleAsync(b => b.RunId == started.Id && b.InvocationId != "" && b.BlockId == "approval");
        await factory.Core.Engine.DecideInvocation(BlockExecution.Of(approval), "approve");
        await factory.Until(started.Id, r => r.Status == RunStatus.Finished, "the saved wait advances the caller");
    }

    [Fact]
    public async Task A_subflow_run_on_its_own_ends_at_its_exit()
    {
        await using var factory = new TestFactory();
        Gates(factory);

        var run = await factory.Start("quality-gates");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes at an exit");

        Assert.Equal(["format", "build", "pass"], run.Blocks.Select(b => b.Block));
        var report = await factory.Core.Engine.Report(run.Id);
        Assert.Contains(report.Sections, s => s.Heading.En == "Exit" && s.Lines.SequenceEqual(["pass"]));
    }

    private static object Reader(string id, params string[] reads) => new { id, type = "agent", prompt = "Review.", reads };

    [Fact]
    public async Task A_block_of_a_subflow_reads_the_blocks_of_its_subflow_before_an_outer_one_of_the_same_name()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("quality", [Command("gate", "echo gate-inside"), Command("prepare", "echo ready"), Reader("review", "gate"), Exit("pass")],
            ["start.next -> gate", "gate.pass -> prepare", "prepare.pass -> review", "review.next -> pass"]);
        factory.Workflow("outer", [Command("gate", "echo gate-outside"), Flow("quality", "quality", "pass")],
            ["start.next -> gate", "gate.pass -> quality", "quality.pass -> end"]);
        var graph = factory.Load("outer");
        Assert.Equal(["gate", "quality"], graph.Blocks.Select(b => b.Id));
        Assert.Equal(["gate"], graph.ResolvedFlows!["quality"].Definition.Block("review").Reads);

        var run = await factory.Start("outer");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal(["gate", "quality"], run.Blocks.Select(b => b.Block));
        var scope = Assert.Single(run.Invocations!);
        var detail = await factory.Core.Engine.InvocationDetails(run.Id, scope.Id, "alta-1");
        Assert.Contains(detail.Steps, step => step.Block is { Block: "gate", Port: "pass" } && step.Block.Output!.Contains("gate-inside"));
        var prompt = Assert.Single(factory.Alta.Sent).Request.Prompt;
        Assert.Contains("- gate (round 1, pass): ", prompt);
        Assert.Contains("gate-inside", prompt);
        Assert.DoesNotContain("gate-outside", prompt);
    }

    [Fact]
    public async Task A_block_of_a_subflow_cannot_read_a_block_outside_it()
    {
        await using var factory = new TestFactory();
        // The subflow is checked as a workflow of its own, where the outer block is not.
        factory.Workflow("quality", [Reader("review", "build"), Exit("pass")], ["start.next -> review", "review.next -> pass"]);
        factory.Workflow("outer", [Command("build", "echo built"), Flow("quality", "quality", "pass")],
            ["start.next -> build", "build.pass -> quality", "quality.pass -> end"]);

        Assert.Contains("review: 'reads' names 'build', which there is not.", Assert.Throws<WorkflowException>(() => factory.Load("quality")).Message);
        Assert.Contains("quality (quality): review: 'reads' names 'build', which there is not.",
            Assert.Throws<WorkflowException>(() => factory.Load("outer")).Message);
    }

    [Fact]
    public async Task A_subflow_in_a_subflow_reads_its_own_blocks_at_every_level()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("inner", [Command("gate", "echo PRIVATE-INNER-GATE"), Command("ready", "echo ready"), Reader("review", "gate"),
                new { id = "pass", type = "exit", returns = new { summary = "PUBLIC-INNER-RETURN" } }],
            ["start.next -> gate", "gate.pass -> ready", "ready.pass -> review", "review.next -> pass"]);
        factory.Workflow("middle", [Command("gate", "echo PRIVATE-MIDDLE-GATE"), Flow("sub", "inner", "pass"), Command("ready", "echo ready"),
                Reader("check", "sub", "gate"), new { id = "pass", type = "exit", returns = new { summary = "PUBLIC-MIDDLE-RETURN" } }],
            ["start.next -> gate", "gate.pass -> sub", "sub.pass -> ready", "ready.pass -> check", "check.next -> pass"]);
        factory.Workflow("outer", [Command("gate", "echo ROOT-GATE"), Flow("q", "middle", "pass"), Command("ready", "echo ready"), Reader("last", "gate", "q")],
            ["start.next -> gate", "gate.pass -> q", "q.pass -> ready", "ready.pass -> last", "last.next -> end"]);

        var root = factory.Load("outer");
        var middle = root.ResolvedFlows!["q"].Definition;
        var inner = middle.ResolvedFlows!["sub"].Definition;
        Assert.Equal(["gate"], inner.Block("review").Reads);
        Assert.Equal(["sub", "gate"], middle.Block("check").Reads);
        Assert.Equal(["gate", "q"], root.Block("last").Reads);

        var run = await factory.Start("outer");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "nested reads finish in their own scopes");
        Assert.Equal(["gate", "q", "ready", "last"], run.Blocks.Select(b => b.Block));
        var prompts = factory.Alta.Sent.Select(s => s.Request.Prompt).ToArray();
        Assert.Equal(3, prompts.Length);
        Assert.Contains("- gate (round 1, pass): ", prompts[0]);
        Assert.Contains("PRIVATE-INNER-GATE", prompts[0]);
        Assert.DoesNotContain("PRIVATE-MIDDLE-GATE", prompts[0]);
        Assert.DoesNotContain("ROOT-GATE", prompts[0]);
        Assert.Contains("- sub (round 1, pass): ", prompts[1]);
        Assert.Contains("PUBLIC-INNER-RETURN", prompts[1]);
        Assert.Contains("PRIVATE-MIDDLE-GATE", prompts[1]);
        Assert.DoesNotContain("PRIVATE-INNER-GATE", prompts[1]);
        Assert.DoesNotContain("ROOT-GATE", prompts[1]);
        Assert.Contains("- q (round 1, pass): ", prompts[2]);
        Assert.Contains("PUBLIC-MIDDLE-RETURN", prompts[2]);
        Assert.Contains("ROOT-GATE", prompts[2]);
        Assert.DoesNotContain("PUBLIC-INNER-RETURN", prompts[2]);
        Assert.DoesNotContain("PRIVATE-INNER-GATE", prompts[2]);
        Assert.DoesNotContain("PRIVATE-MIDDLE-GATE", prompts[2]);
    }

    [Fact]
    public async Task A_subflow_inside_a_subflow_that_leaves_no_block_is_still_its_own()
    {
        await using var factory = new TestFactory();
        factory.Workflow("empty", [Exit("out")], ["start.next -> out"]);
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("quality", [Flow("skip", "empty", "out"), Command("ready", "echo ready"), Reader("review", "skip"), Exit("pass")],
            ["start.next -> skip", "skip.out -> ready", "ready.pass -> review", "review.next -> pass"]);
        factory.Workflow("outer", [Command("skip", "echo outside"), Flow("quality", "quality", "pass")],
            ["start.next -> skip", "skip.pass -> quality", "quality.pass -> end"]);

        var quality = factory.Load("outer").ResolvedFlows!["quality"].Definition;
        Assert.Equal(["skip"], quality.Block("review").Reads);
        Assert.Equal("out", Assert.Single(quality.ResolvedFlows!["skip"].Definition.Blocks).Id);
        var run = await factory.Start("outer");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the empty child returns its public empty result");
        var outer = Assert.Single(run.Invocations!);
        var details = await factory.Core.Engine.InvocationDetails(run.Id, outer.Id, "alta-1");
        Assert.Contains(details.Steps, step => step.Block is { Block: "skip", Port: "out", Output: "{}" });
        var empty = Assert.Single(details.Children);
        Assert.Equal("skip", empty.Block);
        var emptyDetail = await factory.Core.Engine.InvocationDetails(run.Id, empty.Id, "alta-1");
        Assert.Equal("out", Assert.Single(emptyDetail.Steps).Block.Block);
        var prompt = Assert.Single(factory.Alta.Sent).Request.Prompt;
        Assert.Contains("- skip (round 1, out): {}", prompt);
        Assert.DoesNotContain("outside", prompt);
    }

    [Fact]
    public async Task Nothing_can_be_read_of_an_exit()
    {
        await using var factory = new TestFactory();
        factory.Workflow("quality", [Command("pass", "echo inside"), Reader("review", "out"), new { id = "log", type = "git", args = "log {out.exit}" }, Exit("out")],
            ["start.next -> pass", "pass.pass -> review", "review.next -> log", "log.pass -> out"]);

        var errors = Assert.Throws<WorkflowException>(() => factory.Load("quality")).Message;
        Assert.Contains("review: 'reads': there is nothing to read of the exit 'out'.", errors);
        Assert.Contains("log: {out.exit}: there is nothing to read of the exit 'out'.", errors);
    }
}
