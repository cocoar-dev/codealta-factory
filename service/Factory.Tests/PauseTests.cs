using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// A paused run begins no new round: what works finishes, its result moves the run on, and the round that comes next is
// held until the pause is lifted. The run keeps its status and its place in the line.
public class PauseTests
{
    // The request of the agent of a block, once it was asked; the latest when it was asked more than once.
    private static async Task<string> Asked(TestFactory factory, string block, int count = 1)
    {
        string[] Of() => factory.Alta.Sent.Where(s => s.Request.Title.Split(" · ")[^2] == block).Select(s => s.Request.Id).Distinct().ToArray();
        await factory.Until(() => Of().Length >= count, $"the agent of {block} is asked");
        return Of()[^1];
    }

    private static string[] Rounds(RunInfo run) => run.Blocks.Select(b => $"{b.Block}#{b.Round}:{b.Status}").ToArray();

    private static string[] Kinds(RunInfo run) => run.Events!.Select(e => e.Kind).ToArray();

    private static string[] Told(TestFactory factory) => factory.Alta.Notices.Select(n => n.Body.En).ToArray();

    // Passes on what the engine gives the runner to start, and keeps it; pass: false keeps it only, as a service that
    // ends before it starts it.
    private sealed class Recorder(IBlockRunner runner, bool pass = true) : IBlockRunner
    {
        private readonly List<string> started = [];
        public string[] Started { get { lock (started) return started.ToArray(); } }
        public void Start(BlockExecution execution)
        {
            lock (started) started.Add($"{execution.BlockId}#{execution.Round}");
            if (pass) runner.Start(execution);
        }
        public Task Stop(string runId) => runner.Stop(runId);
        public void Stop(BlockExecution execution) => runner.Stop(execution);
    }

    private static RunOrigin AgentSession => new("agent", "session-1");

    private static string WorkflowFolder(TestFactory factory, string workflow) => Path.Combine(factory.Project, ".alta", "factory", "workflows", workflow);

    private static Task<ContinuePreview> Preview(TestFactory factory, string run, string workflow, RunOrigin by) =>
        factory.Core.Engine.ContinuePreview(run, "projects/test/" + workflow, WorkflowFolder(factory, workflow), null, [], by: by);

    private static Task<RunInfo> Continue(TestFactory factory, string run, string workflow, ContinuePreview preview, RunOrigin by) =>
        factory.Core.Engine.Continue(new ContinueRunRequest(run, "projects/test/" + workflow, "", preview.Confirmation, Origin: by), null, WorkflowFolder(factory, workflow), "alta-1");

    // A project in git, as continuing needs one.
    private static void InGit(TestFactory factory)
    {
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        File.WriteAllText(factory.File("tracked.txt"), "as committed\n");
        RepoTests.Commit(factory.Project, "base");
    }

    // A run in a worktree whose agent thinks before its owner decides; it is paused while the agent thinks (by), and the
    // owner is held once the agent is done.
    private static async Task<RunInfo> HeldOwner(TestFactory factory, RunOrigin by)
    {
        InGit(factory);
        factory.Workflow("build", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Agent("think", "Think.", "done"), Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> think", "think.done -> owner", "owner.approve -> end"]);
        var run = await factory.Start("build");
        var think = await Asked(factory, "think");
        await factory.Core.Engine.Pause(run.Id, null, by);
        factory.Alta.Say(think, Result("done"));
        return await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the owner is held");
    }

    // The fact of a round as Insights count it.
    private static async Task<BlockFact> Fact(TestFactory factory, string run, string block)
    {
        await using var db = factory.Core.Store.Open();
        var row = await db.Runs.AsNoTracking().SingleAsync(x => x.Id == run);
        var fact = Facts.Of(row, await db.Blocks.AsNoTracking().Where(b => b.RunId == run).ToListAsync(), []);
        return fact.Blocks.Single(b => b.Block == block);
    }

    private static void Line(TestFactory factory) =>
        factory.Workflow("line", [Agent("work", "Build it.", "done"), Command("check", "exit 0")], ["start.next -> work", "work.done -> check", "check.pass -> end"]);

    // A run whose agent works when it is paused: its result is kept and moves the run on, the check is held.
    private static async Task<RunInfo> Held(TestFactory factory)
    {
        Line(factory);
        var run = await factory.Start("line");
        var work = await Asked(factory, "work");
        await factory.Core.Engine.Pause(run.Id, "Workflow anpassen", Person);
        factory.Alta.Say(work, Result("done", "gebaut"));
        return await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the pause takes hold");
    }

    [Fact]
    public async Task A_pause_holds_the_next_round_and_keeps_the_result_of_the_block_that_finished()
    {
        await using var factory = new TestFactory();
        Line(factory);
        var run = await factory.Start("line");
        var work = await Asked(factory, "work");
        var runner = factory.Core.Engine.Runner;
        var recorder = new Recorder(runner);
        factory.Core.Engine.Runner = recorder;

        var asked = await factory.Core.Engine.Pause(run.Id, " Workflow anpassen ", Person);
        Assert.Equal((RunPause.Requested, "work", "Workflow anpassen", "alta", RunStatus.Running),
            (asked.Pause!.State, Assert.Single(asked.Pause.WaitsFor), asked.Pause.Note, asked.Pause.By!.Kind, asked.Status));
        var paused = Assert.Single(asked.Events!);
        Assert.Equal(("pause", "Workflow anpassen", "alta"), (paused.Kind, paused.Detail, paused.By!.Kind));

        factory.Alta.Say(work, Result("done", "gebaut"));
        var held = await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the pause takes hold");
        Assert.Equal(["work#0:done", "check#0:paused"], Rounds(held));
        Assert.Equal(RunStatus.Running, held.Status);
        Assert.Contains("gebaut", held.Blocks[0].Output);
        Assert.Empty(held.Pause!.WaitsFor);
        Assert.Equal(new RunToken("check", 0, "work", "done", RunToken.Paused), Assert.Single(held.Tokens!));
        // The person hears once that the run stands, and the check does not begin.
        await factory.Until(() => factory.Alta.Notices.Count == 1, "the pause is told");
        Assert.Equal(["Paused: no block works any more."], Told(factory));
        await Task.Delay(300);
        Assert.Equal(["work#0:done", "check#0:paused"], Rounds(await factory.Core.Engine.Get(run.Id, false)));
        Assert.Single(factory.Alta.Notices);
        // The runner was given nothing to start.
        Assert.Empty(recorder.Started);
        // A held round has not begun: Insights count no round of it, and no time.
        var stats = JsonDocument.Parse(await factory.Core.Engine.Stats("project-1")).RootElement.GetProperty("workflows")[0];
        Assert.Equal(["work"], stats.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("block").GetString()));

        var before = DateTime.UtcNow;
        var resumed = await factory.Core.Engine.Unpause(run.Id, Person);
        Assert.Null(resumed.Pause);
        Assert.Equal(["pause", "resume"], Kinds(resumed));
        var finished = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the check runs once the run goes on");
        Assert.Equal(["check#0"], recorder.Started);
        factory.Core.Engine.Runner = runner;
        // Its time began when it was let run.
        Assert.True(DateTime.Parse(finished.Blocks[1].StartedAt!, null, System.Globalization.DateTimeStyles.RoundtripKind) >= before.AddMilliseconds(-1));
        Assert.Equal(("pass", "success"), (finished.Blocks[1].Port, finished.Outcome));
    }

    [Fact]
    public async Task Each_branch_holds_by_itself_and_the_pause_takes_hold_when_the_last_one_has_finished()
    {
        await using var factory = new TestFactory();
        factory.Workflow("branches", [Agent("a", "A.", "done"), Agent("b", "B.", "done"), Command("left", "exit 0"), Command("right", "exit 0"), Command("j", "exit 0", join: "all")],
            ["start.next -> a", "start.next -> b", "a.done -> left", "b.done -> right", "left.pass -> j", "right.pass -> j", "j.pass -> end"]);
        var run = await factory.Start("branches");
        var (a, b) = (await Asked(factory, "a"), await Asked(factory, "b"));
        Assert.Equal(["a", "b"], (await factory.Core.Engine.Pause(run.Id, null, Person)).Pause!.WaitsFor);

        factory.Alta.Say(a, Result("done"));
        var one = await factory.Until(run.Id, r => r.Blocks.Any(x => x.Block == "left"), "the first branch is held");
        Assert.Equal((RunPause.Requested, "b", BlockStatus.Paused), (one.Pause!.State, Assert.Single(one.Pause.WaitsFor), one.Blocks.Single(x => x.Block == "left").Status));
        Assert.Empty(factory.Alta.Notices);

        factory.Alta.Say(b, Result("done"));
        var both = await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the second branch is held too");
        Assert.Equal(["a#0:done", "b#0:done", "left#0:paused", "right#0:paused"], Rounds(both).Order());
        await factory.Until(() => factory.Alta.Notices.Count == 1, "the pause is told once");

        await factory.Core.Engine.Unpause(run.Id, Person);
        var finished = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "both branches go on and meet");
        Assert.Single(finished.Blocks, x => x.Block == "j");
    }

    [Fact]
    public async Task A_join_is_held_once_both_branches_have_come_and_begins_once_after_the_pause()
    {
        await using var factory = new TestFactory();
        factory.Workflow("join", [Agent("a", "A.", "done"), Agent("b", "B.", "done"), Command("j", "exit 0", join: "all")],
            ["start.next -> a", "start.next -> b", "a.done -> j", "b.done -> j", "j.pass -> end"]);
        var run = await factory.Start("join");
        var (a, b) = (await Asked(factory, "a"), await Asked(factory, "b"));
        await factory.Core.Engine.Pause(run.Id, null, Person);

        factory.Alta.Say(a, Result("done"));
        var one = await factory.Until(run.Id, r => r.Blocks.Any(x => x is { Block: "a", Status: BlockStatus.Done }), "the first branch has come");
        // The join waits for the other branch, as without a pause: the token lies on its connection.
        Assert.DoesNotContain(one.Blocks, x => x.Block == "j");
        Assert.Contains(one.Tokens!, t => t is { At: "j", From: "a", State: RunToken.Held });

        factory.Alta.Say(b, Result("done"));
        var both = await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "both branches have come");
        Assert.Equal("j#0:paused", Rounds(both).Single(x => x.StartsWith("j#")));

        await factory.Core.Engine.Unpause(run.Id, Person);
        var finished = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the join begins");
        Assert.Single(finished.Blocks, x => x.Block == "j");
    }

    // A decision is a step a person takes at a round that is there: it is taken, and what comes after it is held. Letting
    // the run go begins a held wait block, which then waits and is told, and a held end block, with which the run ends.
    [Fact]
    public async Task Letting_a_run_go_begins_held_wait_and_end_blocks_and_a_decision_meanwhile_is_taken()
    {
        await using var factory = new TestFactory();
        factory.Workflow("approve", [Agent("work", "Build it.", "done"), Wait("owner", "approve"), new { id = "fin", type = "end" }],
            ["start.next -> work", "work.done -> owner", "owner.approve -> fin"]);
        var run = await factory.Start("approve");
        var work = await Asked(factory, "work");
        await factory.Core.Engine.Pause(run.Id, null, Person);
        factory.Alta.Say(work, Result("done"));
        await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the wait block is held");
        await factory.Until(() => factory.Alta.Notices.Count == 1, "the pause is told");
        // A held wait block takes no decision and is no failure to retry: the pause holds it.
        var early = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Decide(run.Id, "owner", "approve", null, by: Person));
        Assert.Equal("The pause of the run holds 'owner': its round has not begun. Let the run go on first.", early.Message);
        Assert.Equal(early.Message, (await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Retry(run.Id, "owner", by: Person))).Message);

        var before = DateTime.UtcNow;
        var waits = await factory.Core.Engine.Unpause(run.Id, Person);
        var owner = waits.Blocks.Single(x => x.Block == "owner");
        Assert.Equal(BlockStatus.Waiting, owner.Status);
        Assert.True(DateTime.Parse(owner.StartedAt!, null, System.Globalization.DateTimeStyles.RoundtripKind) >= before.AddMilliseconds(-1));
        await factory.Until(() => factory.Alta.Notices.Count == 2, "the wait is told");
        Assert.Equal("Waits for your decision.", Told(factory)[1]);

        // Paused while the owner decides: nothing works, so the pause holds at once, and the person who paused is not told.
        Assert.Equal(RunPause.Paused, (await factory.Core.Engine.Pause(run.Id, null, Person)).Pause!.State);
        var decided = await factory.Core.Engine.Decide(run.Id, "owner", "approve", null, by: Person);
        Assert.Equal((RunStatus.Running, BlockStatus.Paused, RunPause.Paused), (decided.Status, decided.Blocks.Single(x => x.Block == "fin").Status, decided.Pause!.State));

        var ended = await factory.Core.Engine.Unpause(run.Id, Person);
        ended = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the end block ends the run");
        Assert.Equal(("success", (RunPause?)null), (ended.Outcome, ended.Pause));
        Assert.Equal(2, factory.Alta.Notices.Count);
    }

    [Fact]
    public async Task A_retry_while_paused_lets_the_block_work_and_what_comes_after_it_is_held()
    {
        await using var factory = new TestFactory();
        Line(factory);
        var run = await factory.Start("line");
        var work = await Asked(factory, "work");
        await factory.Core.Engine.Pause(run.Id, null, Person);
        factory.Alta.Say(work, "provider down", ok: false);
        var stopped = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the agent fails");
        Assert.Equal(RunPause.Paused, stopped.Pause!.State);
        // That the run stopped is told; that it stands paused besides is not told again.
        await factory.Until(() => factory.Alta.Notices.Count == 1, "the stop is told");
        Assert.StartsWith("Stopped:", Told(factory).Single());

        var retried = await factory.Core.Engine.Retry(run.Id, "work", by: Person);
        Assert.Equal((RunPause.Requested, "work"), (retried.Pause!.State, Assert.Single(retried.Pause.WaitsFor)));
        factory.Alta.Say(await Asked(factory, "work", 2), Result("done"));
        var held = await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the pause holds again");
        Assert.Equal(["work#0:done", "check#0:paused"], Rounds(held));
        await factory.Until(() => factory.Alta.Notices.Count == 2, "the pause is told");
        Assert.Equal("Paused: no block works any more.", Told(factory)[1]);
    }

    [Fact]
    public async Task A_restart_of_the_service_keeps_the_pause_and_begins_nothing_it_held()
    {
        await using var factory = new TestFactory();
        var run = await Held(factory);
        await factory.Restart();
        await Task.Delay(300);
        var after = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((RunPause.Paused, "Workflow anpassen"), (after.Pause!.State, after.Pause.Note));
        Assert.Equal(["work#0:done", "check#0:paused"], Rounds(after));

        await factory.Core.Engine.Unpause(run.Id, Person);
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run goes on after the restart");
    }

    [Fact]
    public async Task A_paused_run_is_cancelled_and_what_it_held_never_ran()
    {
        await using var factory = new TestFactory();
        var run = await Held(factory);
        await Task.Delay(50);
        var cancelled = await factory.Core.Engine.Cancel(run.Id, null, Person);
        Assert.Equal((RunStatus.Cancelled, (RunPause?)null), (cancelled.Status, cancelled.Pause));
        var check = cancelled.Blocks.Single(b => b.Block == "check");
        Assert.Equal((BlockStatus.Cancelled, true, false), (check.Status, check.NeverBegan, check.NotRun));
        // Never begun, the check is no round of Insights, and no round limit either.
        var counts = JsonDocument.Parse(await factory.Core.Engine.Stats("project-1")).RootElement.GetProperty("workflows")[0];
        Assert.Equal(["work"], counts.GetProperty("blocks").EnumerateArray().Select(b => b.GetProperty("block").GetString()));
        Assert.Equal(0, counts.GetProperty("counts").GetProperty("unplanned").GetProperty("roundLimits").GetInt32());
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Unpause(run.Id, Person));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Pause(run.Id, null, Person));
    }

    // There is no round left to hold when the last block that works leads to the end of the workflow.
    [Fact]
    public async Task A_run_whose_last_block_leads_to_the_end_ends_though_paused()
    {
        await using var factory = new TestFactory();
        factory.Workflow("short", [Agent("work", "Build it.", "done")], ["start.next -> work", "work.done -> end"]);
        var run = await factory.Start("short");
        var work = await Asked(factory, "work");
        await factory.Core.Engine.Pause(run.Id, null, Person);
        factory.Alta.Say(work, Result("done"));
        var finished = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run ends");
        Assert.Equal(("success", (RunPause?)null), (finished.Outcome, finished.Pause));
        await Task.Delay(200);
        Assert.Empty(factory.Alta.Notices);
    }

    [Fact]
    public async Task The_session_of_an_agent_does_not_lift_the_pause_of_a_person_and_a_second_pause_changes_nothing()
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("owner", "go"), Command("after", "exit 0")], ["start.next -> owner", "owner.go -> after", "after.pass -> end"]);
        var run = await factory.Start("hold");
        var agent = new RunOrigin("agent", "session-1");
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Unpause(run.Id, Person));

        await factory.Core.Engine.Pause(run.Id, "Erst prüfen", Person);
        var again = await factory.Core.Engine.Pause(run.Id, "Noch einmal", agent);
        Assert.Equal(("Erst prüfen", "alta"), (again.Pause!.Note, again.Pause.By!.Kind));
        Assert.Equal(["pause"], Kinds(again));
        var refused = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Unpause(run.Id, agent));
        Assert.Contains($"alta factory resume {run.Id}", refused.Message);
        Assert.NotNull((await factory.Core.Engine.Get(run.Id, false)).Pause);
        await factory.Core.Engine.Unpause(run.Id, new RunOrigin("canvas"));

        // What the session of an agent paused, an agent lets go on.
        await factory.Core.Engine.Pause(run.Id, null, agent);
        var resumed = await factory.Core.Engine.Unpause(run.Id, agent);
        Assert.Null(resumed.Pause);
        Assert.Equal(["pause", "resume", "pause", "resume"], Kinds(resumed));
        Assert.Equal(["canvas", "agent"], resumed.Events!.Where(e => e.Kind == "resume").Select(e => e.By!.Kind));

        // A person who pauses after an agent makes the pause theirs, and no agent lifts it then.
        await factory.Core.Engine.Pause(run.Id, "Agent hält an", agent);
        var taken = await factory.Core.Engine.Pause(run.Id, "Ich sehe es mir an", Person);
        Assert.Equal(("Ich sehe es mir an", "alta"), (taken.Pause!.Note, taken.Pause.By!.Kind));
        Assert.Equal(["agent", "alta"], taken.Events!.Skip(4).Where(e => e.Kind == "pause").Select(e => e.By!.Kind));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Unpause(run.Id, agent));
        Assert.Equal(6, Kinds(await factory.Core.Engine.Pause(run.Id, null, Person)).Length);
    }

    // A paused run keeps its place in the line of its project; continued, the run that continues it takes the place,
    // and the run behind it waits on. While a block of it works, it is not continued, as without a pause.
    [Fact]
    public async Task A_paused_run_keeps_its_place_in_the_line_and_is_continued_at_what_it_held()
    {
        await using var factory = new TestFactory();
        InGit(factory);
        factory.Workflow("build", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Agent("think", "Think.", "done"), Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> think", "think.done -> owner", "owner.approve -> end"]);
        factory.Workflow("tests", [Command("check", "exit 0")], ["start.next -> check", "check.pass -> end"]);
        ProjectSettings.Write(factory.Project, new ProjectSettings(OneRunAtATime: true));
        var run = await factory.Start("build");
        var think = await Asked(factory, "think");
        await factory.Core.Engine.Pause(run.Id, null, Person);
        var behind = await factory.Start("tests");
        Assert.Equal(RunStatus.Queued, behind.Status);

        Assert.Contains("'think' is still working", (await Preview(factory, run.Id, "build", Person)).Refused!.En);

        factory.Alta.Say(think, Result("done"));
        await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the pause takes hold");
        await factory.Core.Engine.StartNext("project-1");
        Assert.Equal(RunStatus.Queued, (await factory.Core.Engine.Get(behind.Id, false)).Status);

        var preview = await Preview(factory, run.Id, "build", Person);
        Assert.Null(preview.Refused);
        Assert.Equal(["owner"], preview.Entries);
        await Task.Delay(300);
        var next = await Continue(factory, run.Id, "build", preview, Person);
        next = await factory.Until(next.Id, r => r.Blocks.Any(b => b is { Block: "owner", Status: BlockStatus.Waiting, CarriedFrom: null }), "the new run waits at the owner");
        Assert.Null(next.Pause);
        var old = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((RunStatus.Finished, RunEngine.ContinuedOutcome, (RunPause?)null), (old.Status, old.Outcome, old.Pause));
        var owner = old.Blocks.Single(b => b.Block == "owner");
        Assert.Equal((BlockStatus.Cancelled, true, false), (owner.Status, owner.NeverBegan, owner.NotRun));
        // The owner held there never waited for a person: Insights count no time of it.
        var held = await Fact(factory, run.Id, "owner");
        Assert.Equal(((double?)null, 0.0, true), (held.Seconds, held.WaitedSeconds, held.NeverBegan));
        // The run behind waits for the one that continues: it starts when that one ends.
        await factory.Core.Engine.StartNext("project-1");
        Assert.Equal(RunStatus.Queued, (await factory.Core.Engine.Get(behind.Id, false)).Status);
        await factory.Core.Engine.Decide(next.Id, "owner", "approve", null, by: Person);
        await factory.Until(behind.Id, r => r.Status == RunStatus.Finished, "the run behind starts once the line moves");
    }

    // The work a review sent back counts as sent back, whether its round began or the run ended before: in the counter of
    // the way back, in Insights, and in the run that continues it, whose round at the entry is told it was sent back.
    [Fact]
    public async Task A_way_back_to_a_held_round_counts_after_a_cancel_and_in_the_run_that_continues()
    {
        await using var factory = new TestFactory();
        InGit(factory);
        factory.Workflow("review", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Agent("review", "Review.", "pass", "rework")],
            ["start.next -> work", "work.pass -> review", "review.rework -> work", "review.pass -> end"]);
        var run = await factory.Start("review");
        var review = await Asked(factory, "review");
        await factory.Core.Engine.Pause(run.Id, null, Person);
        factory.Alta.Say(review, Result("rework"));
        await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the work sent back is held");
        int Counted(RunInfo info) => info.Returns!.Single(l => (l.From, l.Port, l.To) == ("review", "rework", "work")).Count;
        async Task<int> SentBack() => JsonDocument.Parse(await factory.Core.Engine.Stats("project-1")).RootElement.GetProperty("workflows")[0]
            .GetProperty("counts").GetProperty("sentBack").GetInt32();

        var cancelled = await factory.Core.Engine.Cancel(run.Id, null, Person);
        Assert.Equal((1, 1), (Counted(cancelled), await SentBack()));
        var work = cancelled.Blocks.Single(b => b is { Block: "work", Round: 1 });
        Assert.Equal((true, false, true), (work.NeverBegan, work.NotRun, work.SentBack));

        var preview = await Preview(factory, run.Id, "review", Person);
        Assert.Equal(["work"], preview.Entries);
        var next = await Continue(factory, run.Id, "review", preview, Person);
        Assert.Equal(1, next.Walk!.Returns!.Single(l => l.From == "review").Count);
        Assert.True(next.Blocks.Single(b => b.Block == "work" && b.CarriedFrom == null).SentBack);
        Assert.Equal(1, Counted(await factory.Until(next.Id, r => r.Blocks.Any(b => b is { Block: "review", CarriedFrom: null }), "the review is asked again")));
    }

    // A block a pause holds has not begun: it is none that may have acted outward.
    [Fact]
    public async Task A_held_block_is_none_that_began_in_the_preview_of_continuing()
    {
        await using var factory = new TestFactory();
        InGit(factory);
        factory.Alta.Repository = factory.Project;
        factory.Workflow("think", new { worktree = true, keepWorktree = true }, [Agent("think", "Think.", "done"), Command("check", "exit 0")],
            ["start.next -> think", "think.done -> check", "check.pass -> end"]);
        var run = await factory.Start("think");
        var think = await Asked(factory, "think");
        await factory.Core.Engine.Pause(run.Id, null, Person);
        factory.Alta.Say(think, Result("done"));
        await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the check is held");
        var preview = await Preview(factory, run.Id, "think", Person);
        Assert.Null(preview.Refused);
        Assert.Equal(["check"], preview.Entries);
        Assert.Equal(["think"], preview.UnclearRan);
    }

    // A wait block a pause holds waits for nobody: held, and held until the run was cancelled, it has no time in Insights.
    [Fact]
    public async Task A_held_wait_block_has_no_time_held_or_cancelled()
    {
        await using var factory = new TestFactory();
        factory.Workflow("approve", [Agent("work", "Build it.", "done"), Wait("owner", "approve")], ["start.next -> work", "work.done -> owner", "owner.approve -> end"]);
        var run = await factory.Start("approve");
        var work = await Asked(factory, "work");
        await factory.Core.Engine.Pause(run.Id, null, Person);
        factory.Alta.Say(work, Result("done"));
        await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the owner is held");
        await Task.Delay(300);
        var held = await Fact(factory, run.Id, "owner");
        Assert.Equal(((double?)null, 0.0, true), (held.Seconds, held.WaitedSeconds, held.NeverBegan));

        await factory.Core.Engine.Cancel(run.Id, null, Person);
        var cancelled = await Fact(factory, run.Id, "owner");
        Assert.Equal(((double?)null, 0.0, true, BlockStatus.Cancelled), (cancelled.Seconds, cancelled.WaitedSeconds, cancelled.NeverBegan, cancelled.Status));
        var counts = JsonDocument.Parse(await factory.Core.Engine.Stats("project-1")).RootElement.GetProperty("workflows")[0];
        Assert.Equal(0.0, counts.GetProperty("counts").GetProperty("medianWaitedMinutes").GetDouble());
        Assert.Equal(0, counts.GetProperty("decisions").GetArrayLength());
    }

    // Continuing lets the work of a paused run go on: after the pause of a person, the session of an agent does not. And a
    // wait block a pause holds is the person's to pass, as one that waits.
    [Fact]
    public async Task The_session_of_an_agent_does_not_continue_a_run_a_person_paused_or_past_a_held_wait_block()
    {
        await using var factory = new TestFactory();
        var run = await HeldOwner(factory, AgentSession);
        Assert.Equal(BlockStatus.Paused, run.Blocks.Single(b => b.Block == "owner").Status);
        Assert.StartsWith("A person decides at 'owner'", (await Preview(factory, run.Id, "build", AgentSession)).Refused!.En);

        await factory.Core.Engine.Pause(run.Id, null, Person);
        var refused = (await Preview(factory, run.Id, "build", AgentSession)).Refused!.En;
        Assert.StartsWith("A person paused the run", refused);
        Assert.Contains($"alta factory continue {run.Id}", refused);
        var preview = await Preview(factory, run.Id, "build", Person);
        Assert.Null(preview.Refused);
        await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "build", preview, AgentSession));
        Assert.Equal(RunStatus.Running, (await factory.Core.Engine.Get(run.Id, false)).Status);
        Assert.Null((await Continue(factory, run.Id, "build", preview, Person)).Pause);
    }

    // Anyone cancels a run, the session of an agent too; the pause of a person stays with the run then, and the session of
    // an agent does not continue it past that pause. A person does, as any cancelled run.
    [Fact]
    public async Task The_session_of_an_agent_does_not_cancel_and_continue_a_run_past_the_pause_of_a_person()
    {
        await using var factory = new TestFactory();
        var run = await HeldOwner(factory, Person);
        var cancelled = await factory.Core.Engine.Cancel(run.Id, null, AgentSession);
        Assert.Equal((RunStatus.Cancelled, (RunPause?)null), (cancelled.Status, cancelled.Pause));

        var refused = (await Preview(factory, run.Id, "build", AgentSession)).Refused!.En;
        Assert.StartsWith("A person had paused the run before it was cancelled", refused);
        Assert.Contains($"alta factory continue {run.Id}", refused);
        var preview = await Preview(factory, run.Id, "build", Person);
        Assert.Null(preview.Refused);
        await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "build", preview, AgentSession));
        var next = await Continue(factory, run.Id, "build", preview, Person);
        Assert.Equal((RunStatus.Running, run.Id), (next.Status, next.Continues));
        await using var db = factory.Core.Store.Open();
        Assert.Null((await db.Runs.FindAsync(run.Id))!.Pause);
    }

    // The cancel of a person ends the pause of a person: the run is a cancelled run as any.
    [Fact]
    public async Task The_cancel_of_a_person_ends_the_pause_of_a_person()
    {
        await using var factory = new TestFactory();
        var run = await HeldOwner(factory, Person);
        await factory.Core.Engine.Cancel(run.Id, null, Person);
        await using var db = factory.Core.Store.Open();
        Assert.Null((await db.Runs.FindAsync(run.Id))!.Pause);
    }

    // A limit reached while the run is paused stops the block as always: its round is no round a pause holds.
    [Fact]
    public async Task A_limit_reached_while_paused_stops_the_block()
    {
        await using var factory = new TestFactory();
        factory.Workflow("loop", [Wait("a", "go"), Wait("b", "back", "done")], ["start.next -> a", "a.go -> b", "b.back -> a max=1", "b.done -> end"]);
        var run = await factory.Start("loop");
        var engine = factory.Core.Engine;
        await engine.Decide(run.Id, "a", "go", null, by: Person);
        await engine.Decide(run.Id, "b", "back", null, by: Person);
        await engine.Decide(run.Id, "a", "go", null, by: Person);
        await engine.Pause(run.Id, null, Person);
        var stopped = await engine.Decide(run.Id, "b", "back", null, by: Person);
        var limited = stopped.Blocks.Single(b => b is { Block: "a", Round: 2 });
        Assert.Equal((BlockStatus.Failed, true, false, RunStatus.Blocked), (limited.Status, limited.NotRun, limited.NeverBegan, stopped.Status));
        Assert.Equal(RunPause.Paused, stopped.Pause!.State);
    }

    // An agent that asks still works: the pause is requested until it has its answer and has finished.
    [Fact]
    public async Task A_block_that_asks_keeps_the_pause_requested_until_it_has_finished()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "Welche Version?";
        Line(factory);
        var run = await factory.Start("line");
        await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");
        var asked = await factory.Core.Engine.Pause(run.Id, null, Person);
        Assert.Equal((RunPause.Requested, "work"), (asked.Pause!.State, Assert.Single(asked.Pause.WaitsFor)));

        factory.Alta.Say(factory.Alta.Ids.Single(), Result("done", "Version 2"));
        var held = await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the pause takes hold");
        Assert.Equal(["work#0:done", "check#0:paused"], Rounds(held));
        await factory.Until(() => factory.Alta.Notices.Count == 2, "the question and the pause are told");
        Assert.Equal("Paused: no block works any more.", Told(factory)[1]);
    }

    // Branches of different lengths lead to one block without a join: the short one starts it, and the long one starts it
    // again while its first round works, which the pause holds then. The run still works, for its pause and for the
    // status of the service alike.
    [Fact]
    public async Task A_round_that_works_beside_a_held_round_of_its_block_keeps_the_run_working()
    {
        await using var factory = new TestFactory();
        factory.Workflow("long", [Agent("a", "A.", "done"), Agent("b", "B.", "done"), Agent("x", "X.", "done"), Agent("c", "C.", "done")],
            ["start.next -> a", "start.next -> b", "a.done -> c", "b.done -> x", "x.done -> c", "c.done -> end"]);
        var run = await factory.Start("long");
        var (a, b) = (await Asked(factory, "a"), await Asked(factory, "b"));
        factory.Alta.Say(a, Result("done"));
        var c = await Asked(factory, "c");
        factory.Alta.Say(b, Result("done"));
        var x = await Asked(factory, "x");
        await factory.Core.Engine.Pause(run.Id, null, Person);
        factory.Alta.Say(x, Result("done"));
        var both = await factory.Until(run.Id, r => r.Blocks.Count(y => y.Block == "c") == 2, "the second round of c is held");
        Assert.Equal(["c#0:running", "c#1:paused"], Rounds(both).Where(y => y.StartsWith("c#")));
        Assert.Equal((RunPause.Requested, "c"), (both.Pause!.State, Assert.Single(both.Pause.WaitsFor)));
        IFactoryService api = new FactoryMethods(factory.Core, new ConnectionRegistry());
        var project = Assert.Single((await api.Status()).Projects);
        Assert.Equal((1, 0), (project.Running, project.NeedsYou));
        // The round that works asks: an answer is needed, whatever the round beside it is.
        factory.Alta.Say(c, "Welche Farbe?");
        await factory.Until(run.Id, r => r.Blocks.Any(y => y is { Block: "c", Round: 0, Status: BlockStatus.Asking }), "c asks");
        project = (await api.Status()).Projects.Single();
        Assert.Equal((0, 1), (project.Running, project.NeedsYou));

        factory.Alta.Say(c, Result("done"));
        await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the pause takes hold");
        project = (await api.Status()).Projects.Single();
        Assert.Equal((0, 1), (project.Running, project.NeedsYou));
        await factory.Core.Engine.Unpause(run.Id, Person);
        factory.Alta.Say(await Asked(factory, "c", 2), Result("done"));
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the held round runs and the run ends");
    }

    // What letting a run go began is saved before the runner starts it: a service that ends in between starts it again.
    [Fact]
    public async Task A_restart_after_letting_a_run_go_starts_what_it_began()
    {
        await using var factory = new TestFactory();
        var run = await Held(factory);
        var recorder = new Recorder(factory.Core.Engine.Runner, pass: false);
        factory.Core.Engine.Runner = recorder;
        await factory.Core.Engine.Unpause(run.Id, Person);
        Assert.Equal(["check#0"], recorder.Started);
        await Task.Delay(200);
        Assert.Equal(["work#0:done", "check#0:running"], Rounds(await factory.Core.Engine.Get(run.Id, false)));

        await factory.Restart();
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the check runs after the restart");
    }

    // A block of a subflow is a block of the run: the pause holds it as any.
    [Fact]
    public async Task A_pause_holds_the_next_block_inside_a_subflow()
    {
        await using var factory = new TestFactory();
        factory.Workflow("inner", [Agent("work", "Build it.", "done"), Wait("check", "go"), new { id = "out", type = "exit" }],
            ["start.next -> work", "work.done -> check", "check.go -> out"]);
        factory.Workflow("outer", [new { id = "child", type = "flow", flow = "inner", ports = new[] { "out" } }], ["start.next -> child", "child.out -> end"]);
        var run = await factory.Start("outer");
        await factory.Until(() => factory.Alta.Ids.Length == 1, "the agent of the subflow works");
        Assert.Equal("child", Assert.Single((await factory.Core.Engine.Pause(run.Id, null, Person)).Pause!.WaitsFor));
        factory.Alta.Say(factory.Alta.Ids.Single(), Result("done"));
        var held = await factory.Until(run.Id, r => r.Pause?.State == RunPause.Paused, "the check of the subflow is held");
        Assert.Equal("child", Assert.Single(held.Blocks).Block);
        Assert.Equal("child", Assert.Single(held.Tokens!).At);
        Assert.Equal(RunToken.Paused, held.Tokens![0].State);
        await factory.Until(() => factory.Alta.Notices.Any(n => n.Body.En == "Paused: no block works any more."), "the root announces its pause");
        var scope = Assert.Single(held.Invocations!).Id;
        var detail = await factory.Core.Engine.InvocationDetails(run.Id, scope, "alta-1");
        Assert.Contains(detail.Steps, step => step.Block is { Block: "check", Status: BlockStatus.Paused });
        await factory.Core.Engine.Unpause(run.Id, Person);
        await factory.Until(() => factory.Alta.Notices.Any(n => n.Body.En == "A subflow needs your decision."), "unpause announces the held child wait");
        await using var db = factory.Core.Store.Open();
        var row = await db.Blocks.AsNoTracking().SingleAsync(b => b.RunId == run.Id && b.InvocationId == scope && b.BlockId == "check");
        Assert.Equal(BlockStatus.Waiting, row.Status);
        await factory.Core.Engine.DecideInvocation(BlockExecution.Of(row), "go");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the subflow goes on and ends");
    }

    [Fact]
    public async Task A_run_that_waits_in_line_is_not_paused()
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("owner", "go")], ["start.next -> owner", "owner.go -> end"]);
        ProjectSettings.Write(factory.Project, new ProjectSettings(OneRunAtATime: true));
        await factory.Start("hold");
        var queued = await factory.Start("hold", "Danach");
        var refused = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Pause(queued.Id, null, Person));
        Assert.Contains("waits in line", refused.Message);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(17)]
    public async Task A_main_database_keeps_its_wait_and_persons_pause_across_upgrade(int oldVersion)
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("owner", "go"), Command("after", "exit 0")], ["start.next -> owner", "owner.go -> after", "after.pass -> end"]);
        var run = await factory.Start("hold");
        if (oldVersion == 17) await factory.Core.Engine.Pause(run.Id, "before upgrade", Person);
        await using (var db = factory.Core.Store.Open())
        {
            await InvocationStoreTests.DropScopedLine(db);
            if (oldVersion == 16)
            {
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs DROP COLUMN Pause");
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE outputs DROP COLUMN NeverBegan");
                await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 16");
            }
            else await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 17");
        }
        await factory.Restart();

        var after = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal("owner", Assert.Single(after.Blocks).Block);
        Assert.Equal(BlockStatus.Waiting, after.Blocks[0].Status);
        Assert.Equal(oldVersion == 17 ? "before upgrade" : null, after.Pause?.Note);
        Assert.All(after.Blocks, b => Assert.False(b.NeverBegan));
        Assert.Equal(RunPause.Paused, (await factory.Core.Engine.Pause(run.Id, null, Person)).Pause!.State);
        await factory.Core.Engine.Decide(run.Id, "owner", "go", null, by: Person);
        Assert.Equal(BlockStatus.Paused, (await factory.Core.Engine.Get(run.Id, false)).Blocks.Single(b => b.Block == "after").Status);
    }
}
