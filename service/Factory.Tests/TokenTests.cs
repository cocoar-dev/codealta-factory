using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// Where the tokens of a run lie, as the canvas draws them, against what the engine says: the tokens at blocks are where
// Elsa waits, and a token held on a connection into a join is the one that starts the join when its other branch comes.
public class TokenTests
{

    private static object Join(string id, params string[] ports) => new { id, type = "wait", ports, join = "all" };
    private static object Flow(string id, string flow, params string[] ports) => new { id, type = "flow", flow, ports };
    private static object Exit(string id) => new { id, type = "exit" };

    private static string[] Shown(RunInfo run) =>
        run.Tokens!.Select(t => $"{(t.From == null ? "" : t.From + "." + t.Port + " -> ")}{t.At}#{t.Round}:{t.State}").ToArray();

    // The blocks Elsa waits at, as it saved the run.
    private static async Task<string[]> Elsa(TestFactory factory, string run)
    {
        await using var db = factory.Core.Store.Open();
        return factory.Core.Flow.Waiting((await db.States.FindAsync(run))!.State);
    }

    // The run as the canvas gets it, once its tokens at blocks were found where Elsa waits, and the tokens the engine
    // holds could be read from its state: should Elsa keep them otherwise, this fails here, not with tokens that are gone.
    // A held token is at a round of its block that has not started.
    private static async Task<RunInfo> Checked(TestFactory factory, string id)
    {
        var run = await factory.Core.Engine.Get(id, false);
        await using (var db = factory.Core.Store.Open())
            Assert.NotNull(factory.Core.Flow.Tokens((await db.States.FindAsync(id))!.State));
        var at = run.Tokens!.Where(t => run.Blocks.Any(b => b.Block == t.At && b.Round == t.Round)).ToArray();
        Assert.Equal((await Elsa(factory, id)).Order(), at.Select(t => t.At).Order());
        Assert.All(run.Tokens!.Except(at), t => Assert.Equal(run.Status == RunStatus.Cancelled ? RunToken.Stopped : RunToken.Held, t.State));
        return run;
    }

    private static async Task<RunInfo> Decide(TestFactory factory, string run, string block, string port)
    {
        await factory.Core.Engine.Decide(run, block, port, null, by: Person);
        return await Checked(factory, run);
    }

    // A state the engine cannot read, broken or of another version of Elsa, says no token lies anywhere: it does not
    // take the run, or the list of the runs, with it.
    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("not a state")]
    public async Task A_state_that_cannot_be_read_holds_no_token(string state)
    {
        await using var flow = new FlowRunner();
        Assert.Null(flow.Tokens(state));
    }

    [Fact]
    public async Task A_token_goes_along_a_line_and_a_finished_run_has_none()
    {
        await using var factory = new TestFactory();
        factory.Workflow("line", [Wait("a", "go"), Wait("b", "go")], ["start.next -> a", "a.go -> b", "b.go -> end"]);
        var run = await factory.Start("line");
        Assert.Equal(["a#0:waiting"], Shown(await Checked(factory, run.Id)));
        Assert.Equal(["a.go -> b#0:waiting"], Shown(await Decide(factory, run.Id, "a", "go")));
        await factory.Core.Engine.Decide(run.Id, "b", "go", null, by: Person);
        var finished = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((RunStatus.Finished, 0), (finished.Status, finished.Tokens!.Length));
        // The list of runs says it too.
        Assert.Empty((await factory.Core.Engine.List("project-1")).Single().Tokens!);
    }

    [Fact]
    public async Task A_token_that_came_back_belongs_to_the_next_round_and_stops_at_the_limit_of_the_way_back()
    {
        await using var factory = new TestFactory();
        factory.Workflow("loop", [Wait("a", "go"), Wait("b", "back", "done")], ["start.next -> a", "a.go -> b", "b.back -> a max=1", "b.done -> end"]);
        var run = await factory.Start("loop");
        await Decide(factory, run.Id, "a", "go");
        Assert.Equal(["b.back -> a#1:waiting"], Shown(await Decide(factory, run.Id, "b", "back")));
        await Decide(factory, run.Id, "a", "go");
        // The second way back is over its limit: the round does not start, and the run stands there.
        var stopped = await Decide(factory, run.Id, "b", "back");
        Assert.Equal(RunStatus.Blocked, stopped.Status);
        Assert.Equal(["b.back -> a#2:stopped"], Shown(stopped));
    }

    [Fact]
    public async Task A_block_that_works_has_a_working_token_and_a_failed_one_a_stopped_token()
    {
        await using var factory = new TestFactory();
        factory.Workflow("work", [Agent("write", "Write it."), Command("check", "exit 1")], ["start.next -> write", "write.next -> check", "check.pass -> end"]);
        var run = await factory.Start("work");
        await factory.Until(() => factory.Alta.Sent.Count > 0, "the agent is asked");
        Assert.Equal(["write#0:working"], Shown(await Checked(factory, run.Id)));
        factory.Alta.Say(factory.Alta.Ids.Single(), Result("next"));
        await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the check fails");
        Assert.Equal(["write.next -> check#0:stopped"], Shown(await Checked(factory, run.Id)));
    }

    // Two branches into a join: the one that delivered holds its token on its connection until the other comes, and the
    // join starts with it. When the work goes round again, the join holds anew.
    [Fact]
    public async Task A_branch_that_delivered_holds_its_token_before_the_join_until_the_other_comes()
    {
        await using var factory = new TestFactory();
        factory.Workflow("fork", [Wait("lead", "next"), Wait("a", "pass"), Wait("b", "pass"), Join("j", "pass", "rework")],
            ["start.next -> lead", "lead.next -> a", "lead.next -> b", "a.pass -> j", "b.pass -> j", "j.rework -> lead", "j.pass -> end"]);
        var run = await factory.Start("fork");
        Assert.Equal(["lead.next -> a#0:waiting", "lead.next -> b#0:waiting"], Shown(await Decide(factory, run.Id, "lead", "next")).Order());

        var one = await Decide(factory, run.Id, "a", "pass");
        Assert.Equal(["lead.next -> b#0:waiting", "a.pass -> j#0:held"], Shown(one));
        var held = one.Tokens!.Single(t => t.State == RunToken.Held);
        var both = await Decide(factory, run.Id, "b", "pass");
        Assert.Equal(["b.pass -> j#0:waiting"], Shown(both));
        Assert.Equal((held.At, held.Round), (both.Tokens![0].At, both.Tokens[0].Round));

        // Round again: the join took its tokens when it ended, and the branch that delivers first holds anew.
        Assert.Equal(["j.rework -> lead#1:waiting"], Shown(await Decide(factory, run.Id, "j", "rework")));
        await Decide(factory, run.Id, "lead", "next");
        Assert.Equal(["lead.next -> a#1:waiting", "b.pass -> j#1:held"], Shown(await Decide(factory, run.Id, "b", "pass")));
        Assert.Equal(["a.pass -> j#1:waiting"], Shown(await Decide(factory, run.Id, "a", "pass")));
    }

    // A paused run holds the round a token comes to: the token is at that round, paused, with the port that led it there.
    // At a join a branch that came first holds its token on its connection as always, and the join is held once the
    // other comes. Let go, the held round begins.
    [Fact]
    public async Task A_token_a_pause_holds_is_paused_at_its_round_and_begins_when_the_run_is_let_go()
    {
        await using var factory = new TestFactory();
        factory.Workflow("fork", [Wait("lead", "next"), Wait("a", "pass"), Wait("b", "pass"), Join("j", "pass")],
            ["start.next -> lead", "lead.next -> a", "lead.next -> b", "a.pass -> j", "b.pass -> j", "j.pass -> end"]);
        var run = await factory.Start("fork");
        await factory.Core.Engine.Pause(run.Id, null, Person);
        Assert.Equal(["lead.next -> a#0:paused", "lead.next -> b#0:paused"], Shown(await Decide(factory, run.Id, "lead", "next")).Order());

        await factory.Core.Engine.Unpause(run.Id, Person);
        await factory.Core.Engine.Pause(run.Id, null, Person);
        Assert.Equal(["lead.next -> b#0:waiting", "a.pass -> j#0:held"], Shown(await Decide(factory, run.Id, "a", "pass")));
        Assert.Equal(["b.pass -> j#0:paused"], Shown(await Decide(factory, run.Id, "b", "pass")));
        await factory.Core.Engine.Unpause(run.Id, Person);
        Assert.Equal(["b.pass -> j#0:waiting"], Shown(await Checked(factory, run.Id)));
    }

    // A join that leaves by a connection back to itself takes the token it just laid there, as it takes every token on its
    // connections when it ends: nothing is held there while another branch goes on.
    [Fact]
    public async Task A_join_that_goes_back_to_itself_holds_no_token_there()
    {
        await using var factory = new TestFactory();
        factory.Workflow("again", [Wait("lead", "next"), Wait("a", "pass"), Wait("b", "pass"), Wait("x", "pass"), Join("j", "again", "done")],
            ["start.next -> lead", "lead.next -> a", "lead.next -> b", "lead.next -> x", "a.pass -> j", "b.pass -> j", "j.again -> j", "j.done -> end", "x.pass -> end"]);
        var run = await factory.Start("again");
        await Decide(factory, run.Id, "lead", "next");
        await Decide(factory, run.Id, "a", "pass");
        Assert.Equal(["lead.next -> x#0:waiting", "b.pass -> j#0:waiting"], Shown(await Decide(factory, run.Id, "b", "pass")));
        Assert.Equal(["lead.next -> x#0:waiting"], Shown(await Decide(factory, run.Id, "j", "again")));
    }

    // Two branches into a block without a join: while the other branch is on its way to it, the block waits as a join
    // does, and the branch that delivered holds its token before it.
    [Fact]
    public async Task A_block_two_branches_lead_to_without_a_join_waits_while_the_other_is_on_its_way()
    {
        await using var factory = new TestFactory();
        factory.Workflow("two", [Wait("lead", "next"), Wait("a", "pass"), Wait("b", "pass"), Wait("c", "pass")],
            ["start.next -> lead", "lead.next -> a", "lead.next -> b", "a.pass -> c", "b.pass -> c", "c.pass -> end"]);
        var run = await factory.Start("two");
        await Decide(factory, run.Id, "lead", "next");
        Assert.Equal(["lead.next -> b#0:waiting", "a.pass -> c#0:held"], Shown(await Decide(factory, run.Id, "a", "pass")));
        Assert.Equal(["b.pass -> c#0:waiting"], Shown(await Decide(factory, run.Id, "b", "pass")));
        await factory.Core.Engine.Decide(run.Id, "c", "pass", null, by: Person);
        Assert.Equal(RunStatus.Finished, (await factory.Core.Engine.Get(run.Id, false)).Status);
    }

    // Branches of different lengths into a block without a join: the short one starts it, and the long one starts it
    // again while its first round is open. Every open round is a token, also once the later one ended; continuing such a
    // run refuses, as it does not choose which token goes on where (RunEngine.Twice).
    [Fact]
    public async Task Every_open_round_of_a_block_is_a_token()
    {
        await using var factory = new TestFactory();
        factory.Workflow("long", [Wait("lead", "next"), Wait("a", "pass"), Wait("b", "pass"), Wait("x", "pass"), Wait("c", "pass")],
            ["start.next -> lead", "lead.next -> a", "lead.next -> b", "a.pass -> c", "b.pass -> x", "x.pass -> c", "c.pass -> end"]);
        var run = await factory.Start("long");
        await Decide(factory, run.Id, "lead", "next");
        Assert.Equal(["lead.next -> b#0:waiting", "a.pass -> c#0:waiting"], Shown(await Decide(factory, run.Id, "a", "pass")));
        await Decide(factory, run.Id, "b", "pass");
        Assert.Equal(["a.pass -> c#0:waiting", "x.pass -> c#1:waiting"], Shown(await Decide(factory, run.Id, "x", "pass")));
        var preview = await factory.Core.Engine.ContinuePreview(run.Id, "projects/test/long", Path.Combine(factory.Project, ".alta", "factory", "workflows", "long"), factory.Load("long"), [], by: Person);
        Assert.Contains(preview.Faults, f => f.En.StartsWith("'c' would hold more than one token"));
        // The later round ends first: the earlier one still waits, and is still a token.
        await factory.Core.Engine.Decide(run.Id, "c", "pass", null, round: 1, by: Person);
        Assert.Equal(["a.pass -> c#0:waiting"], Shown(await Checked(factory, run.Id)));
        await factory.Core.Engine.Decide(run.Id, "c", "pass", null, round: 0, by: Person);
        Assert.Equal(RunStatus.Finished, (await factory.Core.Engine.Get(run.Id, false)).Status);
    }

    // A block can have an open round and a token on another connection into it at once: a branch that comes while another
    // is still on its way holds its token there, beside the round, until the last one comes and starts the block again.
    [Fact]
    public async Task A_block_with_an_open_round_holds_the_token_of_a_branch_that_came_after_it()
    {
        await using var factory = new TestFactory();
        factory.Workflow("beside", [Wait("lead", "next"), Wait("a", "pass"), Wait("b", "pass"), Wait("x", "pass"), Wait("y", "pass"), Wait("c", "pass")],
            ["start.next -> lead", "lead.next -> a", "lead.next -> b", "a.pass -> c", "b.pass -> x", "b.pass -> y", "x.pass -> c", "y.pass -> c", "c.pass -> end"]);
        var run = await factory.Start("beside");
        await Decide(factory, run.Id, "lead", "next");
        await Decide(factory, run.Id, "a", "pass");
        await Decide(factory, run.Id, "b", "pass");
        Assert.Equal(["a.pass -> c#0:waiting", "b.pass -> y#0:waiting", "x.pass -> c#1:held"], Shown(await Decide(factory, run.Id, "x", "pass")));
        Assert.Equal(["a.pass -> c#0:waiting", "y.pass -> c#1:waiting"], Shown(await Decide(factory, run.Id, "y", "pass")));
    }

    // Continuing goes on with the open round of a block, whatever rounds of it ended since. Such rounds come from branches
    // of different lengths into a block without a join, and whether the walk brings the block one token or two depends
    // on the order it passes the branches: the long one first, and the short one's token waits for it, so that the block
    // starts once, and the run goes on there with its open round; the short one first, and the long one starts the
    // block again, so that continuing refuses (Twice). With two open rounds it refuses either way.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Continuing_a_run_goes_on_with_the_open_round_of_a_block(bool longFirst)
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        object[] branches = longFirst ? [Wait("b", "pass"), Wait("a", "pass")] : [Wait("a", "pass"), Wait("b", "pass")];
        factory.Workflow("long", new { worktree = true, keepWorktree = true }, [Command("begin", "exit 0"), .. branches, Wait("x", "pass"), Wait("c", "pass")],
            ["start.next -> begin", "begin.pass -> a", "begin.pass -> b", "a.pass -> c", "b.pass -> x", "x.pass -> c", "c.pass -> end"]);
        var run = await factory.Start("long");
        await factory.Until(run.Id, r => r.Blocks.Count(b => b.Status == BlockStatus.Waiting) == 2 && r.Checkpoints!.Length > 0, "both branches wait");
        await Decide(factory, run.Id, "a", "pass");
        await Decide(factory, run.Id, "b", "pass");
        await Decide(factory, run.Id, "x", "pass");
        await factory.Core.Engine.Settled();
        var folder = Path.Combine(factory.Project, ".alta", "factory", "workflows", "long");
        Task<ContinuePreview> Preview() => factory.Core.Engine.ContinuePreview(run.Id, "projects/test/long", folder, factory.Load("long"), [], by: Person);
        Task<RunInfo> Continue(ContinuePreview preview) =>
            factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, "projects/test/long", "", preview.Confirmation, Origin: Person), factory.Load("long"), folder, "alta-1");
        var two = await Preview();
        Assert.Contains(two.Faults, f => f.En.StartsWith("'c' would hold more than one token"));
        await Assert.ThrowsAsync<WorkflowException>(() => Continue(two));

        // The newer round ends: the older one is still open, and the run stands at the block.
        await factory.Core.Engine.Decide(run.Id, "c", "pass", null, round: 1, by: Person);
        await factory.Core.Engine.Settled();
        Assert.Equal(["a.pass -> c#0:waiting"], Shown(await Checked(factory, run.Id)));
        var one = await Preview();
        Assert.Equal(["c"], one.Entries);
        if (!longFirst)
        {
            Assert.Contains(one.Faults, f => f.En.StartsWith("'c' would hold more than one token"));
            await Assert.ThrowsAsync<WorkflowException>(() => Continue(one));
            return;
        }
        Assert.Empty(one.Faults);
        // The new run goes on at the block, after the round it carries, as the open round came: from a.
        var next = await Checked(factory, (await Continue(one)).Id);
        Assert.Equal(["a.pass -> c#2:waiting"], Shown(next));
        Assert.Contains(next.Blocks, b => b is { Block: "c", Round: 1, CarriedFrom: not null });
    }

    // A run kept before the causes of its rounds were recorded: its tokens come from what the run infers, and the engine
    // says that none lies on a connection.
    [Fact]
    public async Task A_run_without_recorded_causes_has_no_token_on_a_connection()
    {
        await using var factory = new TestFactory();
        factory.Workflow("line", [Wait("a", "go"), Wait("b", "go")], ["start.next -> a", "a.go -> b", "b.go -> end"]);
        var run = await factory.Start("line");
        await Decide(factory, run.Id, "a", "go");
        await using (var db = factory.Core.Store.Open())
        {
            foreach (var row in db.Blocks.Where(b => b.RunId == run.Id)) row.Cause = null;
            await db.SaveChangesAsync();
        }
        Assert.Equal(["a.go -> b#0:waiting"], Shown(await Checked(factory, run.Id)));
    }

    // A run continued while a branch held its token before a block with an open round, beside another branch still on its
    // way: the run that continues holds it too, and the block starts again when the other branch comes.
    [Fact]
    public async Task A_run_that_continues_another_keeps_a_token_held_beside_an_open_round()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("beside", new { worktree = true, keepWorktree = true }, [Command("begin", "exit 0"), Wait("a", "pass"), Wait("b", "pass"), Wait("x", "pass"), Wait("y", "pass"), Wait("c", "pass")],
            ["start.next -> begin", "begin.pass -> a", "begin.pass -> b", "a.pass -> c", "b.pass -> x", "b.pass -> y", "x.pass -> c", "y.pass -> c", "c.pass -> end"]);
        var run = await factory.Start("beside");
        await factory.Until(run.Id, r => r.Blocks.Count(b => b.Status == BlockStatus.Waiting) == 2 && r.Checkpoints!.Length > 0, "both branches wait");
        await Decide(factory, run.Id, "a", "pass");
        await Decide(factory, run.Id, "b", "pass");
        Assert.Equal(["a.pass -> c#0:waiting", "b.pass -> y#0:waiting", "x.pass -> c#1:held"], Shown(await Decide(factory, run.Id, "x", "pass")));
        await factory.Core.Engine.Settled();
        var folder = Path.Combine(factory.Project, ".alta", "factory", "workflows", "beside");
        var preview = await factory.Core.Engine.ContinuePreview(run.Id, "projects/test/beside", folder, factory.Load("beside"), [], by: Person);
        Assert.Empty(preview.Faults);
        var next = await factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, "projects/test/beside", "", preview.Confirmation, Origin: Person), factory.Load("beside"), folder, "alta-1");
        Assert.Equal(["a.pass -> c#0:waiting", "b.pass -> y#0:waiting", "x.pass -> c#1:held"], Shown(await Checked(factory, next.Id)));
        Assert.Equal(["a.pass -> c#0:waiting", "y.pass -> c#1:waiting"], Shown(await Decide(factory, next.Id, "y", "pass")));
    }

    [Fact]
    public async Task A_cancelled_run_has_its_tokens_stopped_where_they_were()
    {
        await using var factory = new TestFactory();
        factory.Workflow("fork", [Wait("lead", "next"), Wait("a", "pass"), Wait("b", "pass"), Join("j", "pass")],
            ["start.next -> lead", "lead.next -> a", "lead.next -> b", "a.pass -> j", "b.pass -> j", "j.pass -> end"]);
        var run = await factory.Start("fork");
        await Decide(factory, run.Id, "lead", "next");
        await Decide(factory, run.Id, "a", "pass");
        await factory.Core.Engine.Cancel(run.Id);
        Assert.Equal(["lead.next -> b#0:stopped", "a.pass -> j#0:stopped"], Shown(await Checked(factory, run.Id)));
    }

    [Fact]
    public async Task A_token_waiting_in_a_subflow_is_projected_to_its_public_caller()
    {
        await using var factory = new TestFactory();
        factory.Workflow("review", [Wait("look", "pass"), Exit("pass")], ["start.next -> look", "look.pass -> pass"]);
        factory.Workflow("outer", [Flow("gates", "review", "pass"), Wait("owner", "ok")], ["start.next -> gates", "gates.pass -> owner", "owner.ok -> end"]);
        var run = await factory.Start("outer");
        var waiting = await factory.Until(run.Id, r => r.Invocations is [{ InputStatus: "waiting" }], "the private decision waits");
        Assert.Equal(["gates#0:waiting"], Shown(waiting));
        await using var db = factory.Core.Store.Open();
        var scope = Assert.Single(waiting.Invocations!).Id;
        var row = await db.Blocks.AsNoTracking().SingleAsync(b => b.RunId == run.Id && b.InvocationId == scope && b.BlockId == "look");
        await factory.Core.Engine.DecideInvocation(BlockExecution.Of(row), "pass");
        await factory.Until(run.Id, r => r.Waiting.Contains("owner"), "the root takes the returned port");
        Assert.Equal(["gates.pass -> owner#0:waiting"], Shown(await Checked(factory, run.Id)));
    }

    // A run that continues another: a token at its entry, which came as the open round of the run before did, one at the
    // block beside the way, which nothing led to, none at a carried round, and one held where the walk passed a branch
    // that delivered. The run before has none.
    [Fact]
    public async Task A_run_that_continues_another_has_tokens_at_its_entry_beside_the_way_and_before_the_join()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("fork", new { worktree = true, keepWorktree = true }, [Command("begin", "exit 0"), Wait("a", "pass"), Wait("b", "pass"), Join("j", "pass")],
            ["start.next -> begin", "begin.pass -> a", "begin.pass -> b", "a.pass -> j", "b.pass -> j", "j.pass -> end"]);
        var run = await factory.Start("fork");
        await factory.Until(run.Id, r => r.Blocks.Count(b => b.Status == BlockStatus.Waiting) == 2 && r.Checkpoints!.Length > 0, "both branches wait");
        await Decide(factory, run.Id, "a", "pass");
        await factory.Core.Engine.Settled();

        factory.Workflow("fork", new { worktree = true, keepWorktree = true }, [Command("begin", "exit 0"), Wait("a", "pass"), Wait("b", "pass"), Wait("c", "pass"), Join("j", "pass")],
            ["start.next -> begin", "begin.pass -> a", "begin.pass -> b", "begin.pass -> c", "a.pass -> j", "b.pass -> j", "c.pass -> j", "j.pass -> end"]);
        var folder = Path.Combine(factory.Project, ".alta", "factory", "workflows", "fork");
        var preview = await factory.Core.Engine.ContinuePreview(run.Id, "projects/test/fork", folder, factory.Load("fork"), [], by: Person, migrate: true);
        Assert.Equal(["b"], preview.Entries);
        Assert.Equal(["c"], preview.Beside);
        var next = await factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, "projects/test/fork", "", preview.Confirmation, Origin: Person, Migrate: true), factory.Load("fork"), folder, "alta-1");

        Assert.Empty((await factory.Core.Engine.Get(run.Id, false)).Tokens!);
        next = await Checked(factory, next.Id);
        Assert.Equal(["a", "begin"], next.Blocks.Where(b => b.CarriedFrom != null).Select(b => b.Block).Order());
        Assert.Equal(["begin.pass -> b#0:waiting", "c#0:waiting", "a.pass -> j#0:held"], Shown(next));
        await Decide(factory, next.Id, "b", "pass");
        Assert.Equal(["c.pass -> j#0:waiting"], Shown(await Decide(factory, next.Id, "c", "pass")));
    }
}
