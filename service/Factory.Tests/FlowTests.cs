using Factory.Service;

namespace Factory.Tests;

// The course of a run, with Elsa alone: no block does any work here.
public class FlowTests
{
    private static WorkflowDefinition Definition(string[] blocks, params string[] connections) => new()
    {
        Version = 2,
        Blocks = blocks.Select(b => new BlockDefinition { Id = b.TrimEnd('*'), Type = "command", Command = "exit 0", Join = b.EndsWith('*') ? "all" : null }).ToArray(),
        Connections = connections.Select(c => c.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(p => new ConnectionDefinition(p[0].Split('.')[0], p[0].Split('.')[1], p[2])).ToArray()
    };

    [Fact]
    public async Task A_saved_run_keeps_its_v020_identity_across_drawing_changes_but_not_graph_changes()
    {
        await using var flow = new FlowRunner();
        var original = Definition(["gate"], "start.next -> gate", "gate.pass -> end");
        Assert.Equal("factory-34EAB89417A4B45E2B14D5FFF5403525", FlowRunner.Build(original).Identity.DefinitionId);
        var saved = await flow.Start("run", original);
        var drawn = original with { Connections = [original.Connections[0] with
        {
            FromSide = "right", FromOffset = 0.3, ToSide = "left", ToOffset = 0.7, Waypoints = [[20, 40]]
        }, original.Connections[1]] };
        Assert.True((await flow.Resume("run", drawn, saved.State, "gate", "pass")).Finished);
        var changed = Definition(["gate"], "start.next -> gate", "gate.fail -> end");
        await Assert.ThrowsAsync<InvalidOperationException>(() => flow.Resume("run", changed, saved.State, "gate", "fail"));
    }

    [Fact]
    public async Task A_failing_test_goes_back_until_it_passes()
    {
        await using var flow = new FlowRunner();
        var definition = Definition(["implement", "test"], "start.next -> implement", "implement.pass -> test", "test.fail -> implement", "test.pass -> end");
        var position = await flow.Start("run", definition);
        foreach (var verdict in new[] { "fail", "fail", "pass" })
        {
            Assert.Equal(["implement"], position.Waiting);
            position = await flow.Resume("run", definition, position.State, "implement", "pass");
            Assert.Equal(["test"], position.Waiting);
            position = await flow.Resume("run", definition, position.State, "test", verdict);
        }
        Assert.True(position.Finished);
        Assert.Empty(position.Waiting);
    }

    [Fact]
    public async Task A_loop_can_lead_to_a_block_that_was_bypassed()
    {
        await using var flow = new FlowRunner();
        var definition = Definition(["gate", "implement", "test"], "start.next -> gate", "gate.pass -> implement", "gate.fail -> test",
            "implement.pass -> test", "test.fail -> implement", "test.pass -> end");
        var position = await flow.Start("run", definition);
        position = await flow.Resume("run", definition, position.State, "gate", "fail");
        Assert.Equal(["test"], position.Waiting);
        position = await flow.Resume("run", definition, position.State, "test", "fail");
        Assert.Equal(["implement"], position.Waiting);
        position = await flow.Resume("run", definition, position.State, "implement", "pass");
        position = await flow.Resume("run", definition, position.State, "test", "pass");
        Assert.True(position.Finished);
    }

    [Fact]
    public async Task Two_branches_run_at_once_and_a_join_waits_for_both()
    {
        await using var flow = new FlowRunner();
        var definition = Definition(["security", "usability", "lint*"], "start.next -> security", "start.next -> usability",
            "security.pass -> lint", "usability.pass -> lint", "lint.pass -> end");
        var position = await flow.Start("run", definition);
        Assert.Equal(["security", "usability"], position.Waiting.Order());
        position = await flow.Resume("run", definition, position.State, "usability", "pass");
        Assert.Equal(["security"], position.Waiting);
        position = await flow.Resume("run", definition, position.State, "security", "pass");
        Assert.Equal(["lint"], position.Waiting);
        position = await flow.Resume("run", definition, position.State, "lint", "pass");
        Assert.True(position.Finished);
    }

    [Fact]
    public async Task A_block_of_a_subflow_runs_under_its_dotted_id()
    {
        await using var flow = new FlowRunner();
        var definition = new WorkflowDefinition
        {
            Version = 2,
            Blocks = [new BlockDefinition { Id = "gates.build", Type = "command", Command = "exit 0" }, new BlockDefinition { Id = "gates.tests", Type = "command", Command = "exit 0" }],
            Connections = [new("start", "next", "gates.build"), new("gates.build", "pass", "gates.tests"), new("gates.tests", "fail", "gates.build"), new("gates.tests", "pass", "end")]
        };
        var position = await flow.Start("run", definition);
        Assert.Equal(["gates.build"], position.Waiting);
        position = await flow.Resume("run", definition, position.State, "gates.build", "pass");
        position = await flow.Resume("run", definition, position.State, "gates.tests", "fail");
        Assert.Equal(["gates.build"], position.Waiting);
        position = await flow.Resume("run", definition, position.State, "gates.build", "pass");
        position = await flow.Resume("run", definition, position.State, "gates.tests", "pass");
        Assert.True(position.Finished);
    }

    [Fact]
    public async Task A_saved_state_is_not_continued_on_another_workflow()
    {
        await using var flow = new FlowRunner();
        var first = Definition(["a"], "start.next -> a", "a.pass -> end");
        var other = Definition(["a", "b"], "start.next -> a", "a.pass -> b", "b.pass -> end");
        var position = await flow.Start("run", first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => flow.Resume("run", other, position.State, "a", "pass"));
    }
}
