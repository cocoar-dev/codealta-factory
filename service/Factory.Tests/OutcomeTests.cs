using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// How a run ends: end blocks with their outcome, and the error port a failure follows instead of stopping the run.
public class OutcomeTests
{
    private static object End(string id, string? outcome = null) => new { id, type = "end", outcome };
    private static object Flow(string id, string flow, params string[] ports) => new { id, type = "flow", flow, ports };
    private static object Exit(string id) => new { id, type = "exit" };

    [Fact]
    public async Task An_end_block_says_how_the_run_ended()
    {
        await using var factory = new TestFactory();
        factory.Workflow("gate", [Wait("approval", "approve", "stop"), End("stopped", "stopped")],
            ["start.next -> approval", "approval.approve -> end", "approval.stop -> stopped"]);

        var stopped = await factory.Start("gate", "erstens");
        await factory.Core.Engine.Decide(stopped.Id, "approval", "stop", null, by: Person);
        stopped = await factory.Until(stopped.Id, r => r.Status == RunStatus.Finished, "the run ends at the end block");
        Assert.Equal(("stopped", null), (stopped.Outcome, stopped.Error));
        Assert.Contains((await factory.Core.Engine.Report(stopped.Id)).Sections, s => s.Heading.En == "Outcome" && s.Lines.SequenceEqual(["stopped"]));
        Assert.Equal("""{"outcome":"stopped"}""", stopped.Blocks.Single(b => b.Block == "stopped").Output);

        var approved = await factory.Start("gate", "zweitens");
        await factory.Core.Engine.Decide(approved.Id, "approval", "approve", null, by: Person);
        approved = await factory.Until(approved.Id, r => r.Status == RunStatus.Finished, "the run ends at the end");
        Assert.Equal("success", approved.Outcome);
        Assert.Null((await factory.Core.Engine.List("project-1")).Single(r => r.Id == stopped.Id).Error);
    }

    [Fact]
    public async Task Branches_that_end_differently_end_the_run_as_the_worst_of_them_and_a_failed_end_is_told()
    {
        await using var factory = new TestFactory();
        factory.Workflow("both", [Command("good", "exit 0"), Command("bad", "exit 0"), End("ok"), End("broken", "failed")],
            ["start.next -> good", "start.next -> bad", "good.pass -> ok", "bad.pass -> broken"]);
        var run = await factory.Start("both");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "both branches end");
        Assert.Equal("failed", run.Outcome);
        Assert.Contains(factory.Alta.Notices, n => n.Body.En == "Ended as failed.");
    }

    [Fact]
    public async Task A_failure_follows_the_error_port_and_the_next_agent_is_told_why_it_runs()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("recover", [Script("deploy"), Agent("rollback", "Roll back."), End("failed", "failed")],
            ["start.next -> deploy", "deploy.next -> end", "deploy.error -> rollback", "rollback.next -> failed"],
            ("deploy.ts", "throw new Error('the registry refused the image');"));
        var run = await factory.Start("recover");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run goes round the failure");

        var deploy = run.Blocks.Single(b => b.Block == "deploy");
        Assert.Equal(("done", "error"), (deploy.Status, deploy.Port));
        Assert.Contains("the registry refused the image", deploy.Output);
        Assert.Equal("failed", run.Outcome);
        Assert.Contains("'deploy' failed, and its error path leads to you", factory.Alta.Sent.Single().Request.Prompt);
    }

    [Fact]
    public async Task A_port_without_a_connection_follows_the_error_port_with_what_the_block_gave()
    {
        await using var factory = new TestFactory();
        factory.Workflow("strict", [Command("build", "echo broken >&2 && exit 2"), Command("report", "exit 0")],
            ["start.next -> build", "build.pass -> end", "build.error -> report", "report.pass -> end"]);
        var run = await factory.Start("strict");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run reports the failure");
        var build = run.Blocks.Single(b => b.Block == "build");
        Assert.Equal("error", build.Port);
        Assert.Contains("\"port\":\"fail\"", build.Output);
        Assert.Contains("\"exitCode\":2", build.Output);
    }

    [Fact]
    public async Task The_error_connection_belongs_to_the_call_not_to_each_of_its_child_blocks()
    {
        await using var factory = new TestFactory();
        factory.Workflow("steps", [Script("fragile"), Exit("done")], ["start.next -> fragile", "fragile.next -> done"],
            ("fragile.ts", "throw new Error('broken');"));
        factory.Workflow("outer", [Flow("check", "steps", "done"), Command("cleanup", "exit 0")],
            ["start.next -> check", "check.done -> end", "check.error -> cleanup", "cleanup.pass -> end"]);
        var snapshot = factory.Load("outer");
        Assert.Contains(snapshot.Connections, c => c is { From: "check", Port: "error", To: "cleanup" });
        Assert.DoesNotContain(snapshot.ResolvedFlows!["check"].Definition.Connections, c => c.Port == "error" || c.To == "cleanup");
        var started = await factory.Start("outer");
        var run = await factory.Until(started.Id, r => r.Status == RunStatus.Finished, "the failed invocation reaches the caller's cleanup");
        var call = run.Blocks.Single(b => b.Block == "check");
        Assert.Equal("error", call.Port);
        Assert.DoesNotContain("broken", call.Output);
        Assert.Equal(BlockStatus.Done, run.Blocks.Single(b => b.Block == "cleanup").Status);
    }

    [Fact]
    public async Task Faults_of_end_blocks_and_error_ports_are_named()
    {
        await using var factory = new TestFactory();
        factory.Workflow("faults", [End("over", "maybe"), new { id = "work", type = "command", command = "exit 0", outcome = "failed" }],
            ["start.next -> work", "work.pass -> over"]);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("faults")).Message;
        Assert.Contains("over: the outcome is success, stopped or failed", errors);
        Assert.Contains("work: 'outcome' is only for an end block", errors);

        // A wait block cannot fail, and an end block leads nowhere.
        factory.Workflow("lines", [Wait("approval", "go"), End("over")], ["start.next -> approval", "approval.go -> over", "approval.error -> over", "over.next -> end"]);
        errors = Assert.Throws<WorkflowException>(() => factory.Load("lines")).Message;
        Assert.Contains("'approval' has no port 'error'", errors);
        Assert.Contains("'over' has no port 'next'", errors);
    }
}
