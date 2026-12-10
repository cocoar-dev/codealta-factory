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
        factory.Workflow("bad", [Gates("none", null), Gates("twice", null, ("a", "exit 0"), ("a", "exit 0"), ("2x", ""))], ["start.next -> none", "none.pass -> twice", "twice.pass -> end"]);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("bad")).Message;
        Assert.Contains("none: name at least one check", errors);
        Assert.Contains("twice: name every check once", errors);
        Assert.Contains("the check '2x' needs a name", errors);
        Assert.Contains("twice.2x: enter a command", errors);
    }

    [Fact]
    public async Task Every_agent_is_told_when_the_workflow_runs_the_checks_whichever_way_a_run_takes()
    {
        await using var factory = new TestFactory();
        // The gates lie on one way only: whether a run takes it is decided after implement, by size.
        factory.Workflow("feature", new { displayName = "Feature", runsChecks = true },
            [Agent("implement", "Implement."), Agent("size", "Size.", "small", "large"), Gates("gates", null, ("build", "dotnet build"), ("tests", "dotnet test")),
                Agent("review", "Review.")],
            ["start.next -> implement", "implement.next -> size", "size.small -> review", "size.large -> gates", "gates.fail -> implement", "gates.pass -> review",
                "review.next -> end"]);
        var definition = factory.Load("feature");
        var implement = Briefing.Of(definition, "feature", "run-1", "implement", 1, "en");
        Assert.StartsWith("You work in a workflow of the CodeAlta Factory: “Feature” (feature), run run-1, block implement, round 2.", implement);
        Assert.EndsWith("This workflow runs the checks of the work itself: build (`dotnet build`), tests (`dotnet test`). "
            + "Do not run them yourself, not even at the end to confirm; while you work, run only the tests you write or change. "
            + "If a check fails, you come back with its output.", implement);
        // review comes after the gates and is told as well; only the block a failed check leads to comes back.
        var review = Briefing.Of(definition, "feature", "run-1", "review", 0, "en");
        Assert.Contains("This workflow runs the checks of the work itself", review);
        Assert.DoesNotContain("come back", review);
        Assert.Contains("Dieser Workflow führt die Prüfungen der Arbeit selbst aus: build (`dotnet build`), tests (`dotnet test`).",
            Briefing.Of(definition, "feature", "run-1", "implement", 0, "de"));
    }

    [Fact]
    public async Task Agents_are_not_told_about_checks_unless_the_workflow_says_it_runs_them()
    {
        await using var factory = new TestFactory();
        factory.Workflow("gated", [Agent("implement", "Implement."), Gates("gates", null, ("build", "exit 0"))],
            ["start.next -> implement", "implement.next -> gates", "gates.pass -> end"]);
        Assert.DoesNotContain("checks", Briefing.Of(factory.Load("gated"), "gated", "run-1", "implement", 0, "en"));
        // Checks of its own, such as a subflow's or a script's, are said in general.
        factory.Workflow("own", new { runsChecks = true }, [Agent("implement", "Implement.")], ["start.next -> implement", "implement.next -> end"]);
        Assert.EndsWith("This workflow runs the checks of the work itself, such as its build, lint and test suites. "
            + "Do not run them yourself, not even at the end to confirm; while you work, run only the tests you write or change.",
            Briefing.Of(factory.Load("own"), "own", "run-1", "implement", 0, "en"));
    }

    [Fact]
    public async Task The_workflow_a_run_starts_says_whether_it_runs_the_checks_for_the_agents_of_its_subflows_too()
    {
        await using var factory = new TestFactory();
        // The subflow checks and has an agent of its own; it says nothing about the checks: the workflow around it does.
        factory.Workflow("gates", [Agent("fix", "Fix."), Gates("checks", null, ("build", "make")), new { id = "pass", type = "exit" }],
            ["start.next -> checks", "checks.fail -> fix", "fix.next -> checks", "checks.pass -> pass"]);
        factory.Workflow("feature", new { runsChecks = true }, [Agent("implement", "Implement."), new { id = "gates", type = "flow", flow = "gates", ports = new[] { "pass" } }],
            ["start.next -> implement", "implement.next -> gates", "gates.pass -> end"]);
        var definition = factory.Load("feature");
        Assert.Contains("This workflow runs the checks of the work itself: build (`make`).", Briefing.Of(definition, "feature", "run-1", "implement", 0, "en"));
        Assert.EndsWith("If a check fails, you come back with its output.", Briefing.Of(definition, "feature", "run-1", "gates.fix", 0, "en"));
        // Around a subflow that says it runs the checks, a workflow that does not say so tells no agent.
        factory.Workflow("gates-said", new { runsChecks = true }, [Gates("checks", null, ("build", "make")), new { id = "pass", type = "exit" }],
            ["start.next -> checks", "checks.pass -> pass"]);
        factory.Workflow("quiet", [Agent("implement", "Implement."), new { id = "gates", type = "flow", flow = "gates-said", ports = new[] { "pass" } }],
            ["start.next -> implement", "implement.next -> gates", "gates.pass -> end"]);
        Assert.DoesNotContain("checks", Briefing.Of(factory.Load("quiet"), "quiet", "run-1", "implement", 0, "en"));
    }
}
