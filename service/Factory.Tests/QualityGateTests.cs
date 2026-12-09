using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// The Quality gates block, and what the Factory tells the agents before it.
public class QualityGateTests
{
    private static object Gates(string id, bool? runAll, params (string Name, string Command)[] checks) =>
        new { id, type = "checks", runAll, checks = checks.Select(c => new { name = c.Name, command = c.Command }).ToArray() };

    [Fact]
    public async Task The_checks_run_in_order_and_the_first_that_fails_stops_the_others()
    {
        await using var factory = new TestFactory();
        factory.Workflow("gates", [Gates("gates", null, ("format", "echo formatted"), ("build", "echo 'error CS1061' && exit 3"), ("tests", "echo never"))],
            ["start.next -> gates", "gates.pass -> end"]);
        var run = await factory.Start("gates");
        run = await factory.Until(run.Id, r => r.Status != RunStatus.Running, "the gates end");
        // fail leads nowhere: the run stops with the reason, and the block keeps what its checks found.
        var block = run.Blocks.Single(b => b.Block == "gates");
        Assert.Equal(BlockStatus.Failed, block.Status);
        Assert.Contains("1 of 3 checks passed; build failed.", block.Reason!.En);
        Assert.Contains("\"failed\":\"build\"", block.Output);
        Assert.Contains("1 of 3 checks passed; build failed.", block.Output);
        Assert.Contains("error CS1061", block.Output);
        Assert.Contains("{\"name\":\"tests\",\"status\":\"skip\"}", block.Output);
        Assert.DoesNotContain("never", block.Output);
    }

    [Fact]
    public async Task With_run_all_every_check_runs_and_passing_ones_keep_no_output()
    {
        await using var factory = new TestFactory();
        factory.Workflow("all", [Gates("gates", true, ("lint", "exit 1"), ("tests", "echo all good"))], ["start.next -> gates", "gates.pass -> end", "gates.fail -> end"]);
        var run = await factory.Start("all");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        var output = run.Blocks.Single(b => b.Block == "gates").Output!;
        Assert.Contains("1 of 2 checks passed; lint failed.", output);
        Assert.Contains("{\"name\":\"tests\",\"status\":\"pass\"", output);
        Assert.DoesNotContain("all good", output);
    }

    [Fact]
    public async Task Faults_of_a_gates_block_are_named()
    {
        await using var factory = new TestFactory();
        factory.Workflow("bad", [Gates("none", null), Gates("twice", null, ("a", "true"), ("a", "true"), ("2x", ""))], ["start.next -> none", "none.pass -> twice", "twice.pass -> end"]);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("bad")).Message;
        Assert.Contains("none: name at least one check", errors);
        Assert.Contains("twice: name every check once", errors);
        Assert.Contains("the check '2x' needs a name", errors);
        Assert.Contains("twice.2x: enter a command", errors);
    }

    [Fact]
    public async Task The_agents_before_the_gates_are_told_that_their_work_is_checked()
    {
        await using var factory = new TestFactory();
        factory.Workflow("feature", new { displayName = "Feature", worktree = false },
            [Agent("triage", "Triage."), Agent("implement", "Implement."), Gates("gates", null, ("build", "true"), ("tests", "true")), Agent("review", "Review.", "pass", "rework")],
            ["start.next -> triage", "triage.next -> implement", "implement.next -> gates", "gates.fail -> implement", "gates.pass -> review",
                "review.rework -> implement", "review.pass -> end"]);
        var definition = factory.Load("feature");
        var implement = Briefing.Of(definition, "feature", "run-1", "implement", 1, "en");
        Assert.StartsWith("You work in a workflow of the CodeAlta Factory: “Feature” (feature), run run-1, block implement, round 2.", implement);
        Assert.EndsWith("After you, the block gates checks the work in the project: build, tests. Do not run these checks yourself; run only the tests you need while you work. "
            + "If a check fails, you come back with its output.", implement);
        // triage is told too, but does not come back on a fail; review comes after the gates, and a loop back does not count.
        var triage = Briefing.Of(definition, "feature", "run-1", "triage", 0, "en");
        Assert.Contains("the block gates checks the work", triage);
        Assert.DoesNotContain("come back", triage);
        Assert.DoesNotContain("After you", Briefing.Of(definition, "feature", "run-1", "review", 0, "en"));
        Assert.Contains("Nach dir prüft der Baustein gates die Arbeit im Projekt: build, tests.", Briefing.Of(definition, "feature", "run-1", "implement", 0, "de"));
    }
}
