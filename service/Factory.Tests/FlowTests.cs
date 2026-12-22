using Factory.Service;
using System.Text.Json.Nodes;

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

    // A product line with ways back, and a fork whose branches join: the graphs a run that continues another walks.
    private static readonly WorkflowDefinition Line = Definition(["lead", "unity", "visual", "record", "owner"], "start.next -> lead", "lead.verify -> unity", "unity.fail -> lead",
        "unity.pass -> visual", "visual.rework -> lead", "visual.pass -> record", "record.ready -> owner", "owner.rework -> lead", "owner.approve -> end");

    private static WorkflowDefinition Fork(string start = "lead") => Definition(["lead", "a", "b", "j*", "owner"], $"start.next -> {start}", "lead.next -> a", "lead.next -> b",
        "a.pass -> j", "b.pass -> j", "a.fail -> lead", "b.fail -> lead", "j.pass -> owner", "j.rework -> lead", "owner.approve -> end");

    private static async Task<FlowPosition> Steps(FlowRunner flow, WorkflowDefinition definition, FlowPosition position, params string[] steps)
    {
        foreach (var step in steps) position = await flow.Resume("run", definition, position.State, step.Split('.')[0], step.Split('.')[1]);
        return position;
    }

    // Why a run that continues another walks its token forward and is not started at its entries: Elsa takes what is
    // forward from the start of the flowchart, and a join of one started in the middle waits for the wrong branches.
    // Should this fail, Elsa joins otherwise now, and starting in the middle may do.
    [Fact]
    public async Task A_flowchart_started_in_the_middle_starts_its_join_once_per_branch_in_a_later_round()
    {
        await using var flow = new FlowRunner();
        var middle = Fork(start: "b");
        var position = await Steps(flow, middle, await flow.Start("run", middle), "b.fail", "lead.next", "a.pass", "b.pass");
        Assert.Equal(["j", "j"], position.Waiting);
    }

    [Fact]
    public async Task Walked_forward_on_the_real_graph_the_token_stands_at_the_owner_of_a_line_and_the_run_goes_round_again()
    {
        await using var flow = new FlowRunner();
        var position = await Steps(flow, Line, await flow.Start("run", Line), "lead.verify", "unity.pass", "visual.pass", "record.ready");
        Assert.Equal(["owner"], position.Waiting);
        position = await Steps(flow, Line, position, "owner.rework", "lead.verify", "unity.fail");
        Assert.Equal(["lead"], position.Waiting);
        position = await Steps(flow, Line, position, "lead.verify", "unity.pass", "visual.pass", "record.ready", "owner.approve");
        Assert.True(position.Finished);
    }

    // The branch beside the token delivered: walked with its port, the join waits only for the branch with the token.
    [Fact]
    public async Task Walked_forward_past_a_branch_that_delivered_the_join_waits_for_the_token_and_then_for_both_branches()
    {
        await using var flow = new FlowRunner();
        var fork = Fork();
        var position = await Steps(flow, fork, await flow.Start("run", fork), "lead.next", "a.pass");
        Assert.Equal(["b"], position.Waiting);
        position = await Steps(flow, fork, position, "b.fail", "lead.next", "a.pass");
        Assert.Equal(["b"], position.Waiting);
        position = await Steps(flow, fork, position, "b.pass");
        Assert.Equal(["j"], position.Waiting);
        Assert.True((await Steps(flow, fork, position, "j.pass", "owner.approve")).Finished);
    }

    // Neither branch delivered, or both are entries: two tokens, and the join waits for both, in every round.
    [Fact]
    public async Task Walked_forward_to_two_branches_the_join_waits_for_both_in_every_round()
    {
        await using var flow = new FlowRunner();
        var fork = Fork();
        var position = await Steps(flow, fork, await flow.Start("run", fork), "lead.next");
        Assert.Equal(["a", "b"], position.Waiting.Order());
        position = await Steps(flow, fork, position, "b.pass");
        Assert.Equal(["a"], position.Waiting);
        position = await Steps(flow, fork, position, "a.pass", "j.rework", "lead.next", "b.pass");
        Assert.Equal(["a"], position.Waiting);
        position = await Steps(flow, fork, position, "a.pass");
        Assert.Equal(["j"], position.Waiting);
        Assert.True((await Steps(flow, fork, position, "j.pass", "owner.approve")).Finished);
    }

    [Fact]
    public async Task Walked_forward_to_the_join_itself_the_token_stands_there_once_and_the_run_goes_round_again()
    {
        await using var flow = new FlowRunner();
        var fork = Fork();
        var position = await Steps(flow, fork, await flow.Start("run", fork), "lead.next", "a.pass", "b.pass");
        Assert.Equal(["j"], position.Waiting);
        position = await Steps(flow, fork, position, "j.rework", "lead.next", "a.pass", "b.pass");
        Assert.Equal(["j"], position.Waiting);
        Assert.True((await Steps(flow, fork, position, "j.pass", "owner.approve")).Finished);
    }

    private static Dictionary<string, string?> Carried(params string[] ports) => ports.ToDictionary(p => p.Split('.')[0], p => (string?)p.Split('.')[1]);

    private static string[] Passed(RunEngine.Walk walk) => walk.Passed.Select(p => p.Block + "." + p.Port).ToArray();

    // The walk takes the shortest way to the entries, whatever port the result it carries took: a reviewer that sent the
    // work back is passed towards the owner.
    [Fact]
    public async Task The_walk_passes_each_block_on_the_shortest_way_to_the_entries()
    {
        await using var flow = new FlowRunner();
        var walk = await RunEngine.WalkTo(flow, "run", Line, ["owner"], Carried("lead.verify", "unity.pass", "visual.rework", "record.ready"));
        Assert.Equal(["lead.verify", "unity.pass", "visual.pass", "record.ready"], Passed(walk));
        Assert.Equal(["owner"], walk.Position.Waiting);
        Assert.Equal((0, 0), (walk.Beside.Length, walk.Unreached.Length));
        // A block without a result is passed all the same, and the round after goes on as any.
        walk = await RunEngine.WalkTo(flow, "run", Line, ["record"], Carried("lead.verify"));
        Assert.Equal(["lead.verify", "unity.pass", "visual.pass"], Passed(walk));
        Assert.True((await Steps(flow, Line, walk.Position, "record.ready", "owner.approve")).Finished);
    }

    [Fact]
    public async Task The_walk_hands_a_branch_that_delivered_on_to_the_join_and_leaves_a_token_on_one_that_did_not()
    {
        await using var flow = new FlowRunner();
        var fork = Fork();
        var delivered = await RunEngine.WalkTo(flow, "run", fork, ["b"], Carried("lead.next", "a.pass"));
        Assert.Equal(["lead.next", "a.pass"], Passed(delivered));
        Assert.Equal(["b"], delivered.Position.Waiting);
        Assert.Empty(delivered.Beside);
        Assert.True((await Steps(flow, fork, delivered.Position, "b.pass", "j.pass", "owner.approve")).Finished);

        var not = await RunEngine.WalkTo(flow, "run", fork, ["b"], Carried("lead.next"));
        Assert.Equal(["lead.next"], Passed(not));
        Assert.Equal(["a"], not.Beside);
        Assert.Equal(["a", "b"], not.Position.Waiting.Order());
        Assert.True((await Steps(flow, fork, not.Position, "a.pass", "b.pass", "j.pass", "owner.approve")).Finished);

        var join = await RunEngine.WalkTo(flow, "run", fork, ["j"], Carried("lead.next", "a.pass", "b.fail"));
        Assert.Equal(["lead.next", "a.pass", "b.pass"], Passed(join));
        Assert.Equal(["j"], join.Position.Waiting);
        var two = await RunEngine.WalkTo(flow, "run", fork, ["a", "b"], Carried("lead.next"));
        Assert.Equal(["a", "b"], two.Position.Waiting.Order());
        Assert.Empty(two.Beside);
    }

    // The walk follows what happened first: a branch that ended by its port is passed by it, though another of its
    // ports leads to the entry, and the other branch brings the token there. A way is taken only where nothing happened,
    // or where what happened leads to no entry; the walk says which blocks it passed otherwise than they went.
    [Fact]
    public async Task The_walk_passes_a_block_that_carries_a_result_by_its_port_before_it_looks_for_a_way()
    {
        await using var flow = new FlowRunner();
        var ended = Definition(["lead", "a", "b", "owner"], "start.next -> lead", "lead.next -> a", "lead.next -> b", "a.pass -> end", "a.fail -> owner", "b.pass -> owner",
            "owner.approve -> end");
        var walk = await RunEngine.WalkTo(flow, "run", ended, ["owner"], Carried("lead.next", "a.pass", "b.pass"));
        Assert.Equal(["lead.next", "a.pass", "b.pass"], Passed(walk));
        Assert.Equal(["owner"], walk.Position.Waiting);
        Assert.DoesNotContain(walk.Passed, p => p.Rerouted);
        // Only when the entry stays unreached so is a block that carries a result sent the way, and named for it.
        var back = await RunEngine.WalkTo(flow, "run", Line, ["owner"], Carried("lead.verify", "unity.pass", "visual.rework", "record.ready"));
        Assert.Equal(["visual"], back.Passed.Where(p => p.Rerouted).Select(p => p.Block));
        // Of the ways, the one that reaches the most entries.
        var two = Definition(["lead", "x", "y", "z"], "start.next -> lead", "lead.one -> x", "lead.both -> y", "lead.both -> z", "x.pass -> end", "y.pass -> end", "z.pass -> end");
        Assert.Equal(["lead.both"], Passed(await RunEngine.WalkTo(flow, "run", two, ["y", "z"], Carried())));
    }

    // Two branches that lead to one block without a join: while the block waits, the second token goes into the one that
    // waits, so that it holds one; the walk counts what it holds all the same. Should this fail, Elsa gives such a block
    // two tokens, and continuing refuses there (RunEngine.Twice).
    [Fact]
    public async Task A_block_two_branches_lead_to_without_a_join_holds_one_token_while_it_waits()
    {
        await using var flow = new FlowRunner();
        var fork = Definition(["lead", "a", "b", "c"], "start.next -> lead", "lead.next -> a", "lead.next -> b", "a.pass -> c", "b.pass -> c", "c.pass -> end");
        var walk = await RunEngine.WalkTo(flow, "run", fork, ["c"], Carried("lead.next", "a.pass", "b.pass"));
        Assert.Equal(["lead.next", "a.pass", "b.pass"], Passed(walk));
        Assert.Equal(["c"], walk.Position.Waiting);
        Assert.Empty(walk.Twice);
    }

    // An entry behind another, or one only a way back leads to once its way is passed, is not reached: the walk passes
    // no block twice, and none of the entries.
    [Fact]
    public async Task An_entry_the_walk_cannot_reach_is_named()
    {
        await using var flow = new FlowRunner();
        var behind = await RunEngine.WalkTo(flow, "run", Line, ["unity", "owner"], Carried("lead.verify", "unity.pass", "visual.pass", "record.ready"));
        Assert.Equal(["unity"], behind.Position.Waiting);
        Assert.Equal(["owner"], behind.Unreached);
        var fix = Definition(["work", "review", "fix"], "start.next -> work", "work.pass -> review", "review.rework -> fix", "fix.pass -> work", "review.pass -> end");
        var back = await RunEngine.WalkTo(flow, "run", fix, ["fix"], Carried("work.pass", "review.pass"));
        Assert.Equal(["work.pass", "review.rework"], Passed(back));
        Assert.Equal(["fix"], back.Position.Waiting);
    }

    // A block named with a port is left by it, whatever its result took and without one, and the walk stops behind it, at
    // every block a connection of that port leads to; an exit behind an entry is not reached, as an entry behind one is not.
    [Fact]
    public async Task The_walk_leaves_a_block_named_with_a_port_by_it_and_stops_at_each_block_behind_it()
    {
        await using var flow = new FlowRunner();
        var back = await RunEngine.WalkTo(flow, "run", Line, [], Carried("lead.verify", "unity.pass", "visual.pass", "record.ready", "owner.approve"), [new RunEngine.Exit("owner", "rework")]);
        Assert.Equal(["lead.verify", "unity.pass", "visual.pass", "record.ready", "owner.rework"], Passed(back));
        Assert.Equal(["owner"], back.Passed.Where(p => p.Rerouted).Select(p => p.Block));
        Assert.Equal(["lead"], back.Position.Waiting);
        Assert.Equal([("owner", "rework", "lead")], back.Lines);
        Assert.Equal((0, 0), (back.Beside.Length, back.Unreached.Length));

        var forward = await RunEngine.WalkTo(flow, "run", Line, [], Carried("lead.verify"), [new RunEngine.Exit("unity", "pass")]);
        Assert.Equal(["lead.verify", "unity.pass"], Passed(forward));
        Assert.Equal(["visual"], forward.Position.Waiting);
        Assert.Equal([("unity", "pass", "visual")], forward.Lines);

        var two = Definition(["lead", "owner", "notes"], "start.next -> lead", "lead.next -> owner", "owner.rework -> lead", "owner.rework -> notes", "owner.approve -> end", "notes.pass -> end");
        var both = await RunEngine.WalkTo(flow, "run", two, [], Carried("lead.next"), [new RunEngine.Exit("owner", "rework")]);
        Assert.Equal(["lead", "notes"], both.Position.Waiting.Order());
        Assert.Equal([("owner", "rework", "lead"), ("owner", "rework", "notes")], both.Lines);
        Assert.Empty(both.Beside);

        // Into a join, the token waits there for the other branch, which brings its own.
        var join = await RunEngine.WalkTo(flow, "run", Fork(), [], Carried("lead.next", "a.pass"), [new RunEngine.Exit("b", "pass")]);
        Assert.Equal(["lead.next", "a.pass", "b.pass"], Passed(join));
        Assert.Equal(["j"], join.Position.Waiting);

        var behind = await RunEngine.WalkTo(flow, "run", Line, ["unity"], Carried("lead.verify", "unity.pass", "visual.pass", "record.ready"), [new RunEngine.Exit("owner", "rework")]);
        Assert.Equal(["unity"], behind.Position.Waiting);
        Assert.Equal(["owner"], behind.Unreached);
        Assert.Empty(behind.Lines);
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

    [Fact]
    public async Task Exact_bookmarks_address_only_their_instance_and_round_after_restart()
    {
        var graph = Definition(["hold"], "start.next -> hold", "hold.next -> hold", "hold.done -> end");
        FlowPosition left, right;
        await using (var flow = new FlowRunner())
        {
            left = await flow.Start("run/left", graph);
            right = await flow.Start("run/right", graph);
        }
        var original = Assert.Single(left.Bookmarks);
        var other = Assert.Single(right.Bookmarks);
        Assert.Equal("hold", original.BlockId);
        Assert.Equal(original.BlockId, other.BlockId);

        await using var reloaded = new FlowRunner();
        await Assert.ThrowsAsync<InvalidOperationException>(() => reloaded.ResumeBookmark("run/left", graph, right.State, original, "done"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reloaded.ResumeBookmark("run/left", graph, left.State, other, "done"));
        var loop = await reloaded.ResumeBookmark("run/left", graph, left.State, original, "next");
        Assert.False(loop.Finished);
        var next = Assert.Single(loop.Bookmarks);
        Assert.NotEqual(original.Id, next.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => reloaded.ResumeBookmark("run/left", graph, loop.State, original, "done"));
        Assert.True((await reloaded.ResumeBookmark("run/left", graph, loop.State, next, "done")).Finished);
        Assert.True((await reloaded.ResumeBookmark("run/right", graph, right.State, other, "done")).Finished);
    }

    [Fact]
    public async Task Precise_bookmarks_can_resume_a_parallel_join_in_either_order()
    {
        await using var flow = new FlowRunner();
        var graph = Definition(["left", "right", "join*"], "start.next -> left", "start.next -> right",
            "left.pass -> join", "right.pass -> join", "join.pass -> end");
        foreach (var first in new[] { "left", "right" })
        {
            var instance = $"run/{first}";
            var position = await flow.Start(instance, graph);
            var chosen = Assert.Single(position.Bookmarks, b => b.BlockId == first);
            var other = Assert.Single(position.Bookmarks, b => b.BlockId != first);
            var pending = await flow.ResumeBookmark(instance, graph, position.State, chosen, "pass");
            Assert.Equal(other, Assert.Single(pending.Bookmarks));
            var joined = await flow.ResumeBookmark(instance, graph, pending.State, other, "pass");
            var join = Assert.Single(joined.Bookmarks);
            Assert.Equal("join", join.BlockId);
            Assert.True((await flow.ResumeBookmark(instance, graph, joined.State, join, "pass")).Finished);
        }
    }

    [Fact]
    public async Task Parallel_graph_instances_can_resume_a_namesake_block_in_either_scope()
    {
        await using var flow = new FlowRunner();
        var graph = Definition(["hold"], "start.next -> hold", "hold.next -> hold", "hold.done -> end");
        var positions = await Task.WhenAll(flow.Start("run/first", graph), flow.Start("run/second", graph));
        var first = Assert.Single(positions[0].Bookmarks);
        var second = Assert.Single(positions[1].Bookmarks);
        Assert.Equal(first.BlockId, second.BlockId);
        var advanced = await Task.WhenAll(
            flow.ResumeBookmark(first.InstanceId, graph, positions[0].State, first, "done"),
            flow.ResumeBookmark(second.InstanceId, graph, positions[1].State, second, "next"));
        Assert.True(advanced[0].Finished);
        Assert.False(advanced[1].Finished);
        var next = Assert.Single(advanced[1].Bookmarks);
        Assert.Equal(second.InstanceId, next.InstanceId);
        Assert.NotEqual(second.Id, next.Id);
    }

    [Fact]
    public async Task A_saved_state_with_two_namesake_bookmarks_can_resume_the_second_before_the_first()
    {
        await using var runner = new FlowRunner();
        const string instance = "run/child";
        var graph = Definition(["first", "second"], "start.next -> first", "start.next -> second",
            "first.done -> end", "second.done -> end");
        var initial = await runner.Start(instance, graph);
        var first = Assert.Single(initial.Bookmarks, b => b.BlockId == "first");
        var second = Assert.Single(initial.Bookmarks, b => b.BlockId == "second");
        // This Elsa version coalesces convergence on one node. Give two genuinely pending contexts the same
        // logical block ID in the saved state to exercise Factory's selector without a join or a mocked resume.
        var state = JsonNode.Parse(initial.State)!;
        var bookmarks = state["bookmarks"]!["$values"]!.AsArray();
        bookmarks.Single(b => b!["id"]!.GetValue<string>() == second.Id)!["activityId"] = first.BlockId;
        var saved = state.ToJsonString();
        var later = await runner.ResumeBookmark(instance, graph, saved, second with { BlockId = first.BlockId }, "done");
        Assert.False(later.Finished);
        Assert.Equal(first, Assert.Single(later.Bookmarks));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.ResumeBookmark(instance, graph, later.State, second with { BlockId = first.BlockId }, "done"));
        Assert.True((await runner.ResumeBookmark(instance, graph, later.State, first, "done")).Finished);
    }
}
