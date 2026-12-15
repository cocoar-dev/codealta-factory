using Factory.Contracts;
using Factory.Service;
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
    public async Task A_subflow_works_in_the_repositories_of_the_workflow_that_uses_it()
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

        var run = await factory.Core.Engine.Start(factory.Load("having"), factory.Request("having") with { Repos = new() { ["svc"] = svc } }, "alta-1");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal(RepoTests.Output(svc, "rev-parse", "main"), System.Text.Json.JsonDocument.Parse(run.Blocks.Single(b => b.Block == "gates.build").Output!).RootElement.GetProperty("stdout").GetString()!.Trim());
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
        // The subflow is put in place of its block, so neither a join nor a line back to itself has a block to stay on.
        Assert.Contains("gates: a subflow cannot wait for all incoming branches", Errors("joined"));
        Assert.Contains("gates.fail → gates: a subflow cannot lead straight back to itself", Errors("self"));

        string Errors(string name) => Assert.Throws<WorkflowException>(() => factory.Load(name)).Message;
    }

    [Fact]
    public void A_comment_inside_a_subflow_names_the_outputs_of_its_own_blocks()
    {
        Assert.Equal("{child.plan.stdout} {url} {report} {other.x}", Placeholders.Rebase("{plan.stdout} {url} {report} {other.x}", "child.", ["plan", "post"]));
        var outputs = new Dictionary<string, string> { ["child.plan"] = """{"stdout":"inner"}""", ["plan"] = """{"stdout":"outer"}""" };
        Assert.Equal("inner", Placeholders.OfOutput("child.plan.stdout", outputs));
        Assert.Equal("outer", Placeholders.OfOutput("plan.stdout", outputs));
        Assert.Null(Placeholders.OfOutput("child.nothing.stdout", outputs));
    }

    [Fact]
    public async Task A_subflow_put_in_place_keeps_its_comments_on_its_own_blocks()
    {
        await using var factory = new TestFactory();
        factory.Workflow("inner", [Command("plan", "echo inner"), new { id = "post", type = "comment", body = "{plan.stdout}" }, Exit("done")],
            ["start.next -> plan", "plan.pass -> post", "post.next -> done"]);
        factory.Workflow("outer", [Command("plan", "echo outer"), Flow("child", "inner", "done")], ["start.next -> plan", "plan.pass -> child", "child.done -> end"]);

        var expanded = factory.Load("outer");
        Assert.Equal("{child.plan.stdout}", expanded.Block("child.post").Body);
    }

    [Fact]
    public async Task A_nested_merge_uses_the_pull_request_and_head_published_in_its_own_subflow()
    {
        await using var factory = new TestFactory();
        factory.Workflow("inner", [Agent("publish", "Publish"), new { id = "land", type = "merge",
            pullRequest = "{publish.pullRequest}", head = "{publish.head}" }, Exit("done")],
            ["start.next -> publish", "publish.next -> land", "land.merged -> done"]);
        factory.Workflow("middle", [Flow("child", "inner", "done"), Exit("done")],
            ["start.next -> child", "child.done -> done"]);
        factory.Workflow("outer", [Agent("publish", "Publish"), Flow("ship", "middle", "done")],
            ["start.next -> publish", "publish.next -> ship", "ship.done -> end"]);

        var merge = factory.Load("outer").Block("ship.child.land");
        Assert.Equal("{ship.child.publish.pullRequest}", merge.PullRequest);
        Assert.Equal("{ship.child.publish.head}", merge.Head);
    }

    [Fact]
    public async Task A_subflow_is_put_in_where_its_block_stands()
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

        Assert.Equal(["implement", "gates.format", "gates.build"], definition.Blocks.Select(b => b.Id));
        Assert.Equal(
            ["start.next -> implement", "implement.pass -> gates.format", "gates.format.pass -> gates.build", "gates.format.fail -> implement", "gates.build.pass -> end", "gates.build.fail -> implement"],
            definition.Connections.Select(c => $"{c.From}.{c.Port} -> {c.To}"));
        var group = Assert.Single(definition.Subflows!);
        Assert.Equal(original, Facts.Fingerprint(definition));
        Assert.Equal("Verify", group.DisplayLabel);
        Assert.Equal("Check formatting and build.", group.Description);
        Assert.Equal(new BlockAppearance(310, 120), group.Appearance);
        Assert.Equal(("gates", "Quality gates", "quality-gates"), (group.Id, group.Label, group.Flow));
        Assert.Equal(["gates.format", "gates.build"], group.Blocks);
        Assert.Equal(["format", "build", "pass", "fail"], group.Definition!.Blocks.Select(b => b.Id));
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

        Assert.Equal(["fix", "all.judge", "all.gates.format", "all.gates.build"], definition.Blocks.Select(b => b.Id));
        Assert.Contains("start.next -> all.judge", Text(definition));
        Assert.Contains("fix.pass -> all.judge", Text(definition));
        Assert.Contains("all.gates.build.pass -> end", Text(definition));
        Assert.Contains("all.gates.format.fail -> fix", Text(definition));
        // What the subflow tells its agents, and its model, stay with its agents.
        var judge = definition.Block("all.judge");
        Assert.Equal("Keep the checks quick.\n\nJudge the result.", judge.Prompt);
        Assert.Equal("fast", judge.ModelProfile);
        Assert.Equal(["all.gates", "all"], definition.Subflows!.Select(g => g.Id));

        static string[] Text(WorkflowDefinition d) => d.Connections.Select(c => $"{c.From}.{c.Port} -> {c.To}").ToArray();
    }

    [Fact]
    public async Task A_failing_gate_in_a_subflow_leads_back_to_the_block_outside()
    {
        await using var factory = new TestFactory();
        Gates(factory, build: TestShell.Exists("fixed.txt"));
        factory.Workflow("fix", [Command("implement", TestShell.Of("if [ -f tried.txt ]; then touch fixed.txt; else touch tried.txt; fi", "if exist tried.txt (type nul > fixed.txt) else (type nul > tried.txt)")), Flow("gates", "quality-gates", "pass", "fail")],
            ["start.next -> implement", "implement.pass -> gates", "gates.pass -> end", "gates.fail -> implement"]);

        var run = await factory.Start("fix");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        Assert.Equal(["implement#0", "gates.format#0", "gates.build#0=fail", "implement#1", "gates.format#1", "gates.build#1=pass"],
            run.Blocks.Select(b => $"{b.Block}#{b.Round}" + (b.Block == "gates.build" ? "=" + b.Port : "")));
        var report = await factory.Core.Engine.Report(run.Id);
        Assert.Contains(report.Sections, s => s.Heading.En == "Command · gates.build");
    }

    [Fact]
    public async Task A_block_of_a_subflow_is_retried_survives_a_restart_and_keeps_its_definition()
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

        var run = await factory.Start("release");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the script in the subflow fails");
        File.WriteAllText(factory.File("ready.txt"), "");
        await factory.Core.Engine.Retry(run.Id, "check.fragile");
        await factory.Until(run.Id, r => r.Waiting.Contains("check.approval"), "the subflow waits for a person");

        // A change of the subflow does not reach a run that started before it.
        factory.Workflow("approved", [Exit("done")], ["start.next -> done"]);
        await factory.Restart();
        await factory.Core.Engine.Decide(run.Id, "check.approval", "approve", null, by: Person);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal(["check.fragile", "check.approval"], run.Blocks.Where(b => b.Status == BlockStatus.Done).Select(b => b.Block).Distinct());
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
        factory.Workflow("quality", [Command("gate", "echo gate-inside"), Reader("review", "gate"), Exit("pass")],
            ["start.next -> gate", "gate.pass -> review", "review.next -> pass"]);
        factory.Workflow("outer", [Command("gate", "echo gate-outside"), Flow("quality", "quality", "pass")],
            ["start.next -> gate", "gate.pass -> quality", "quality.pass -> end"]);
        Assert.Equal(["quality.gate"], factory.Load("outer").Blocks.Single(b => b.Id == "quality.review").Reads);

        var run = await factory.Start("outer");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        var prompt = factory.Alta.Sent.Select(s => s.Request).First(r => r.Title.Contains(" · quality.review · ")).Prompt;
        Assert.Contains("- quality.gate (round 1, pass): ", prompt);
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
        Assert.Contains("quality: the subflow 'quality' has faults.", Assert.Throws<WorkflowException>(() => factory.Load("outer")).Message);
    }

    [Fact]
    public async Task A_subflow_in_a_subflow_reads_its_own_blocks_at_every_level()
    {
        await using var factory = new TestFactory();
        factory.Workflow("inner", [Command("gate", "echo inner"), Reader("review", "gate"), Exit("pass")],
            ["start.next -> gate", "gate.pass -> review", "review.next -> pass"]);
        // The middle one reads its own gate, and the subflow it puts in whole by the name of its block.
        factory.Workflow("middle", [Command("gate", "echo middle"), Flow("sub", "inner", "pass"), Reader("check", "sub", "gate"), Exit("pass")],
            ["start.next -> gate", "gate.pass -> sub", "sub.pass -> check", "check.next -> pass"]);
        factory.Workflow("outer", [Command("gate", "echo outer"), Flow("q", "middle", "pass"), Reader("last", "gate", "q")],
            ["start.next -> gate", "gate.pass -> q", "q.pass -> last", "last.next -> end"]);

        var blocks = factory.Load("outer").Blocks;
        Assert.Equal(["q.sub.gate"], blocks.Single(b => b.Id == "q.sub.review").Reads);
        Assert.Equal(["q.sub", "q.gate"], blocks.Single(b => b.Id == "q.check").Reads);
        Assert.Equal(["gate", "q"], blocks.Single(b => b.Id == "last").Reads);
    }

    [Fact]
    public async Task A_subflow_inside_a_subflow_that_leaves_no_block_is_still_its_own()
    {
        await using var factory = new TestFactory();
        factory.Workflow("empty", [Exit("out")], ["start.next -> out"]);
        factory.Workflow("quality", [Flow("skip", "empty", "out"), Reader("review", "skip"), Exit("pass")],
            ["start.next -> skip", "skip.out -> review", "review.next -> pass"]);
        factory.Workflow("outer", [Command("skip", "echo outside"), Flow("quality", "quality", "pass")],
            ["start.next -> skip", "skip.pass -> quality", "quality.pass -> end"]);

        Assert.Equal(["quality.skip"], factory.Load("outer").Blocks.Single(b => b.Id == "quality.review").Reads);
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
