using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// A project with one run at a time: a run waits in line while another of the project is on its way, also one that
// waits for a person, and starts when that one ends.
public class QueueTests
{
    private static async Task<TestFactory> WithTwoWorkflows(bool oneAtATime)
    {
        var factory = new TestFactory();
        factory.Workflow("release", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        factory.Workflow("tests", [Command("check", "exit 0")], ["start.next -> check", "check.pass -> end"]);
        if (oneAtATime) ProjectSettings.Write(factory.Project, new ProjectSettings(OneRunAtATime: true));
        return factory;
    }

    private static Task<RunInfo> Holding(TestFactory factory, RunInfo run) =>
        factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "hold" && b.Status == BlockStatus.Waiting), "the first run waits for the person");

    [Fact]
    public async Task A_second_run_waits_in_line_and_starts_when_the_first_ends()
    {
        await using var factory = await WithTwoWorkflows(oneAtATime: true);
        var first = await Holding(factory, await factory.Start("release"));

        var second = await factory.Start("tests");
        Assert.Equal(RunStatus.Queued, second.Status);
        Assert.Empty(second.Blocks);

        await factory.Core.Engine.Decide(first.Id, "hold", "go", null, by: Person);
        await factory.Until(first.Id, r => r.Status == RunStatus.Finished, "the first finishes");
        second = await factory.Until(second.Id, r => r.Status == RunStatus.Finished, "the second starts and finishes");
        Assert.Equal("pass", second.Blocks.Single().Port);
    }

    [Fact]
    public async Task Without_the_setting_runs_of_a_project_run_side_by_side()
    {
        await using var factory = await WithTwoWorkflows(oneAtATime: false);
        await Holding(factory, await factory.Start("release"));
        var second = await factory.Until((await factory.Start("tests")).Id, r => r.Status == RunStatus.Finished, "the second runs at once");
        Assert.Equal("pass", second.Blocks.Single().Port);
    }

    [Fact]
    public async Task Cancelling_the_run_on_its_way_starts_the_next_and_a_waiting_one_can_be_cancelled()
    {
        await using var factory = await WithTwoWorkflows(oneAtATime: true);
        var first = await Holding(factory, await factory.Start("release"));
        var second = await factory.Start("tests");
        var third = await factory.Start("tests", task: "Noch einmal prüfen");
        Assert.Equal([RunStatus.Queued, RunStatus.Queued], new[] { second.Status, third.Status });

        Assert.Equal(RunStatus.Cancelled, (await factory.Core.Engine.Cancel(second.Id)).Status);
        await factory.Core.Engine.Cancel(first.Id);
        third = await factory.Until(third.Id, r => r.Status == RunStatus.Finished, "the third moves up and finishes");
        Assert.Equal(RunStatus.Cancelled, (await factory.Core.Engine.Get(second.Id, false)).Status);
    }

    [Fact]
    public async Task The_line_survives_a_restart_of_the_service()
    {
        await using var factory = await WithTwoWorkflows(oneAtATime: true);
        var first = await Holding(factory, await factory.Start("release"));
        var second = await factory.Start("tests");

        await factory.Restart();
        Assert.Equal(RunStatus.Queued, (await factory.Core.Engine.Get(second.Id, false)).Status);
        await factory.Core.Engine.Decide(first.Id, "hold", "go", null, by: Person);
        await factory.Until(second.Id, r => r.Status == RunStatus.Finished, "the second starts after the restart");
    }

    [Fact]
    public async Task A_run_that_cannot_start_when_its_turn_comes_ends_as_failed_and_the_next_one_starts()
    {
        await using var factory = await WithTwoWorkflows(oneAtATime: true);
        var first = await Holding(factory, await factory.Start("release"));
        // The project folder is no git repository: the target branch of this run cannot be fetched when its turn comes.
        var broken = await factory.Core.Engine.Start(factory.Load("tests"), factory.Request("tests") with { TargetBranch = "main" }, "alta-1");
        var next = await factory.Start("tests", task: "Danach");

        await factory.Core.Engine.Decide(first.Id, "hold", "go", null, by: Person);
        broken = await factory.Until(broken.Id, r => r.Status == RunStatus.Finished, "the broken run ends");
        Assert.Equal("failed", broken.Outcome);
        Assert.NotNull(broken.Error);
        await factory.Until(next.Id, r => r.Status == RunStatus.Finished, "the next run starts and finishes");
    }
}
