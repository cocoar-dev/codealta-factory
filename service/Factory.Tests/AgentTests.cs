using System.Diagnostics;
using Factory.Contracts;
using Factory.Service;
using Microsoft.Data.Sqlite;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public class AgentTests
{
    [Fact]
    public async Task An_agent_block_follows_the_port_its_agent_chooses()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("rework", "Der Erfolgsfall fehlt");
        factory.Workflow("review", new { context = "Ziel ist develop." }, [Agent("review", "Prüfe den Arbeitsstand.", "pass", "rework")],
            ["start.next -> review", "review.pass -> end", "review.rework -> end"]);
        var run = await factory.Start("review", task: "Tooltip bleibt offen");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var block = run.Blocks.Single();
        Assert.Equal("rework", block.Port);
        Assert.Equal("""{"summary":"Der Erfolgsfall fehlt"}""", block.Output);
        Assert.Equal("session-1", block.Session);
        var request = factory.Alta.Sent.Single().Request;
        // First the Factory says where the agent works, then the context of the workflow, the task of the block and of the run.
        Assert.StartsWith($"Factory {request.Id}\nYou work in a workflow of the CodeAlta Factory: “review” (review), run {run.Id}, block review, round 1. "
            + "The workflow decides what happens before and after you: do your part, no more.\n\nZiel ist develop.\n\nPrüfe den Arbeitsstand.\n\nTask: Tooltip bleibt offen\n", request.Prompt);
        Assert.Contains("When you are done, end your answer with a JSON block whose `port` is `pass` or `rework`:\n```json\n{\"port\": \"pass\", \"summary\": \"…\"}\n```", request.Prompt);
        Assert.Equal("Tooltip bleibt offen · review · " + run.Id, request.Title);
        Assert.Equal([request.Id], factory.Alta.Stopped);
    }

    [Fact]
    public async Task A_block_says_that_it_waits_while_the_CodeAlta_of_its_run_is_not_connected()
    {
        await using var factory = new TestFactory();
        void Connect(bool there)
        {
            lock (factory.Alta.Connected)
            {
                if (there) factory.Alta.Connected.Add("alta-1");
                else factory.Alta.Connected.Remove("alta-1");
            }
            factory.Core.Agents.Changed("alta-1");
        }
        static string? Remark(RunInfo run) => run.Blocks.Single().Reason?.En;
        Connect(false);
        factory.Workflow("triage", [Agent("triage", "Ordne ein.")], ["start.next -> triage", "triage.next -> end"]);
        var run = await factory.Start("triage");
        run = await factory.Until(run.Id, r => Remark(r) != null, "the block says that it waits");
        Assert.StartsWith("Waits for the CodeAlta that started the run: it is not connected", Remark(run));
        Assert.Equal(BlockStatus.Running, run.Blocks.Single().Status);
        Assert.Null(run.Blocks.Single().Session);
        Assert.Empty(factory.Alta.Sent);

        // It connects: the agent is asked for, and the block no longer says that it waits.
        Connect(true);
        await factory.Until(run.Id, r => r.Blocks.Single().Session != null && Remark(r) == null, "the agent works");
        // It goes while the agent works, and comes back.
        Connect(false);
        await factory.Until(run.Id, r => Remark(r) != null, "the block waits again");
        Connect(true);
        await factory.Until(run.Id, r => Remark(r) == null, "the block waits no longer");
        factory.Alta.Say(factory.Alta.Ids.Single(), Result("next"));
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
    }

    [Fact]
    public async Task That_a_block_waits_for_its_CodeAlta_does_not_outlast_a_restart_of_the_service_and_is_not_said_of_a_wait_block()
    {
        await using var factory = new TestFactory();
        lock (factory.Alta.Connected) factory.Alta.Connected.Clear();
        factory.Workflow("triage", [Agent("triage", "Ordne ein."), new { id = "approval", type = "wait", ports = new[] { "ok" }, summarize = true }],
            ["start.next -> triage", "start.next -> approval", "triage.next -> end", "approval.ok -> end"]);
        var run = await factory.Start("triage");
        await factory.Until(run.Id, r => r.Blocks.Single(b => b.Block == "triage").Reason != null, "the agent block says that it waits");
        // The summary of the wait block waits for that CodeAlta too; the block waits for the person, and says no more.
        await factory.Until(() => factory.Core.Agents.Count == 2, "the summary is asked for");
        await Task.Delay(200);
        Assert.Null((await factory.Core.Engine.Get(run.Id, true)).Blocks.Single(b => b.Block == "approval").Reason);

        // The CodeAlta is there before the service that starts again asks for the agent: nothing tells that it came.
        lock (factory.Alta.Connected) factory.Alta.Connected.Add("alta-1");
        await factory.Restart();
        await factory.Until(run.Id, r => r.Blocks.Single(b => b.Block == "triage") is { Session: not null, Reason: null }, "the agent works and the block waits no longer");
    }

    [Fact]
    public async Task A_block_that_first_reads_the_issue_of_its_run_says_that_it_waits_for_its_CodeAlta_too()
    {
        await using var factory = new TestFactory();
        lock (factory.Alta.Connected) factory.Alta.Connected.Clear();
        factory.Workflow("issue", [Agent("fix", "Behebe es.")], ["start.next -> fix", "fix.next -> end"]);
        var source = factory.Alta.Issue = new RunSource("issue", "12", "Tooltip bleibt offen", "https://github.com/acme/ui/issues/12", "Nach dem Klick.", [], []);
        var run = await factory.Core.Engine.Start(factory.Load("issue"), factory.Request("issue") with { Source = source }, "alta-1");
        run = await factory.Until(run.Id, r => r.Blocks.Single().Reason != null, "the block says that it waits");
        Assert.StartsWith("Waits for the CodeAlta that started the run", run.Blocks.Single().Reason!.En);
        Assert.Empty(factory.Alta.SourceReads);

        lock (factory.Alta.Connected) factory.Alta.Connected.Add("alta-1");
        await factory.Until(run.Id, r => r.Blocks.Single().Session != null && r.Blocks.Single().Reason == null, "the issue is read and the agent works");
        Assert.Single(factory.Alta.SourceReads);
    }

    [Fact]
    public async Task An_answer_without_a_result_is_a_question_and_a_later_turn_of_the_session_ends_the_block()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "Welche iOS-Version ist betroffen?";
        factory.Workflow("ask", [Agent("triage", "Ordne ein.")], ["start.next -> triage", "triage.next -> end"]);
        var run = await factory.Start("ask");
        run = await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");
        Assert.Equal("Welche iOS-Version ist betroffen?", run.Blocks.Single().Question);
        Assert.Equal(RunStatus.Running, run.Status);
        var notice = Assert.Single(factory.Alta.Notices);
        Assert.Equal(("session-1", "Needs an answer: Welche iOS-Version ist betroffen?"), (notice.Session, notice.Body.En));
        Assert.Contains("triage", notice.Title);

        // The person answers in the session; the agent replies with a port the block does not have.
        var id = factory.Alta.Ids.Single();
        factory.Alta.Say(id, "Danke.\n```json\n{\"port\": \"done\"}\n```");
        run = await factory.Until(run.Id, r => r.Blocks.Single().Reason != null, "the wrong port is named");
        Assert.Equal(BlockStatus.Asking, run.Blocks.Single().Status);
        Assert.Contains("'done'", run.Blocks.Single().Reason!.En);

        factory.Alta.Say(id, Result("next", "iOS 18, Touch-Handler"));
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal("""{"summary":"iOS 18, Touch-Handler"}""", run.Blocks.Single().Output);
        Assert.Null(run.Blocks.Single().Question);
        Assert.Equal(1, factory.Alta.SessionCount);
    }

    [Fact]
    public async Task The_worktree_is_known_from_the_turn_when_the_message_that_the_session_started_is_lost()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next", "done");
        factory.Alta.LoseStarted = true;
        factory.Workflow("work", new { worktree = true }, [Agent("code", "Do it."), Command("look", TestShell.Folder)], ["start.next -> code", "code.next -> look", "look.pass -> end"]);
        var run = await factory.Start("work");
        run = await factory.Until(run.Id, r => r.Status != RunStatus.Running, "the run ends");

        Assert.Equal(RunStatus.Finished, run.Status);
        Assert.NotNull(run.Worktree);
        Assert.Contains(Path.GetFileName(run.Worktree!), run.Blocks.Single(b => b.Block == "look").Output);
    }

    [Fact]
    public async Task An_agent_past_the_time_limit_of_its_block_fails_it()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => null;
        factory.Workflow("slow", [new { id = "think", type = "agent", prompt = "Think.", timeout = "1" }], ["start.next -> think", "think.next -> end"]);
        var run = await factory.Start("slow");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the block fails at its time limit");
        Assert.Contains("ended no turn within", run.Blocks.Single().Reason!.En);
        Assert.Contains(factory.Alta.Ids.Single(), factory.Alta.Stopped);
    }

    [Fact]
    public async Task Two_blocks_with_long_ids_of_the_same_start_get_sessions_of_their_own()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next", "done");
        factory.Workflow("wide", [Agent("review-of-the-public-api-and-its-errors", "A."), Agent("review-of-the-public-api-and-its-tests", "B."),
            new { id = "join", type = "command", command = "exit 0", join = "all" }],
            ["start.next -> review-of-the-public-api-and-its-errors", "start.next -> review-of-the-public-api-and-its-tests",
             "review-of-the-public-api-and-its-errors.next -> join", "review-of-the-public-api-and-its-tests.next -> join", "join.pass -> end"]);
        var run = await factory.Start("wide");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal(2, factory.Alta.SessionCount);
        Assert.Equal(2, factory.Alta.Sent.Select(s => s.Request.Title).Distinct().Count());
    }

    [Fact]
    public async Task A_block_that_runs_again_is_told_first_why()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next", "done");
        factory.Workflow("ship", [Agent("work", "Build it.", "next"), Command("gate", TestShell.Of("test -f ok || { touch ok; echo boom-in-the-gate; exit 1; }", "if exist ok (exit 0) else (type nul > ok & echo boom-in-the-gate & exit 1)")), Wait("approval", "merge", "rework")],
            ["start.next -> work", "work.next -> gate", "gate.pass -> approval", "gate.fail -> work", "approval.rework -> work", "approval.merge -> end"]);
        var run = await factory.Start("ship");
        await factory.Until(run.Id, r => r.Waiting.SequenceEqual(["approval"]), "the run comes to the approval");

        var prompts = factory.Alta.Sent.Select(s => s.Request.Prompt).ToArray();
        Assert.DoesNotContain("You run in round", prompts[0]);
        var again = prompts[1];
        Assert.Contains("You run in round 2 because 'gate' chose 'fail'. What it found is your task now:", again);
        Assert.Contains("boom-in-the-gate", again);
        // Why comes before the results of the run.
        Assert.True(again.IndexOf("You run in round 2") < again.IndexOf("Results of the blocks so far"));
        // The session is there already: it gets the shorter prompt, without the task and the context it has.
        var followup = factory.Alta.Sent.ToArray()[1].Request.Followup!;
        Assert.StartsWith("Factory " + factory.Alta.Sent.ToArray()[1].Request.Id + "\n", followup);
        Assert.Contains("this round adds what follows", followup);
        Assert.Contains("boom-in-the-gate", followup);
        Assert.DoesNotContain("Build it.", followup);
        Assert.Contains("Build it.", again);
        Assert.Null(factory.Alta.Sent.ToArray()[0].Request.Followup);

        await factory.Core.Engine.Decide(run.Id, "approval", "rework", "Name the gate.", by: Person);
        await factory.Until(() => factory.Alta.Sent.Count == 3, "the work comes back");
        var reworked = factory.Alta.Sent.ToArray()[2].Request.Prompt;
        Assert.Contains("A person chose 'rework' at the block 'approval', which leads to you, and wrote: Name the gate.", reworked);
        Assert.DoesNotContain("because 'gate' chose 'fail'", reworked);
    }

    [Fact]
    public async Task A_result_block_that_does_not_fit_stays_in_the_canvas_and_is_not_posted_on_the_issue()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "Fertig.\n```json\n{\"port\": \"done\", \"summary\": \"x\"}\n```";
        factory.Workflow("fix", [Agent("fix", "Behebe es.", "pass", "rework")], ["start.next -> fix", "fix.pass -> end", "fix.rework -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("fix"), factory.Request("fix") with { Source = Issue }, "alta-1");

        run = await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the block waits for a correction");
        Assert.Contains("'done'", run.Blocks.Single().Reason!.En);
        await Task.Delay(200);
        Assert.Empty(factory.Alta.Posted);
    }

    [Fact]
    public async Task A_decision_goes_to_the_round_the_person_saw_or_is_refused()
    {
        await using var factory = new TestFactory();
        factory.Workflow("release", [Wait("approval", "ship", "again")], ["start.next -> approval", "approval.again -> approval", "approval.ship -> end"]);
        var run = await factory.Start("release");
        await factory.Core.Engine.Decide(run.Id, "approval", "again", "Add the date.", round: 0, by: Person);

        // A canvas that still shows round 1 decides nothing for round 2.
        var stale = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Decide(run.Id, "approval", "ship", "Old note", round: 0, by: Person));
        Assert.Contains("Round 1 of 'approval' no longer waits", stale.Message);
        run = await factory.Core.Engine.Decide(run.Id, "approval", "ship", null, round: 1, by: Person);
        Assert.Equal(RunStatus.Finished, run.Status);
        Assert.DoesNotContain("Old note", string.Join("", run.Blocks.Select(b => b.Output)));
    }

    [Fact]
    public async Task A_decision_that_waits_and_a_run_that_stops_are_told_once()
    {
        await using var factory = new TestFactory();
        factory.Workflow("release", [Wait("approval", "ship", "again")], ["start.next -> approval", "approval.again -> approval", "approval.ship -> end"]);
        factory.Workflow("broken", [Command("build", "exit 3")], ["start.next -> build", "build.pass -> end"]);

        var release = await factory.Start("release", task: "Release the new book list");
        await factory.Until(() => factory.Alta.Notices.Count == 1, "the decision is told");
        await factory.Core.Engine.Decide(release.Id, "approval", "again", null, by: Person);
        await factory.Until(() => factory.Alta.Notices.Count == 2, "the decision of the next round is told");
        var waits = factory.Alta.Notices.ToArray();
        Assert.All(waits, n => Assert.Null(n.Session));
        Assert.All(waits, n => Assert.Equal("Release the new book list · approval", n.Title));
        Assert.Equal("Waits for your decision.", waits[0].Body.En);

        var broken = await factory.Start("broken", task: "Build it");
        await factory.Until(broken.Id, r => r.Status == RunStatus.Blocked, "the run stops");
        await factory.Until(() => factory.Alta.Notices.Count == 3, "the stop is told");
        var stopped = factory.Alta.Notices.Last();
        Assert.Equal("Build it", stopped.Title);
        Assert.StartsWith("Stopped: build:", stopped.Body.En);
        await Task.Delay(200);
        Assert.Equal(3, factory.Alta.Notices.Count);
    }

    [Fact]
    public async Task A_block_that_asks_in_a_session_that_is_gone_starts_again_on_retry()
    {
        await using var factory = new TestFactory();
        var asked = 0;
        factory.Alta.Answer = _ => ++asked == 1 ? "Welche Version?" : Result("next", "Fertig.");
        factory.Workflow("ask", [Agent("triage", "Ordne ein.")], ["start.next -> triage", "triage.next -> end"]);
        var run = await factory.Start("ask");
        await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");

        factory.Alta.Delete(factory.Alta.Ids.Single());
        run = await factory.Core.Engine.Retry(run.Id, "triage");
        Assert.Null(run.Blocks.Single().Question);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the block runs again in a new session");
        Assert.Equal(2, factory.Alta.SessionCount);
    }

    [Fact]
    public async Task A_wait_block_that_sums_up_gets_a_brief_from_an_agent_while_the_person_can_already_decide()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "**Five commits**: sorting and a lent filter. Check the gates.";
        factory.Workflow("release", [Command("changes", "echo sort books by title"),
            new { id = "approval", type = "wait", ports = new[] { "approve", "reject" }, prompt = "Release them?", summarize = true, tier = "quick" }],
            ["start.next -> changes", "changes.pass -> approval", "approval.approve -> end", "approval.reject -> end"]);
        var run = await factory.Start("release");

        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "approval" && b.Brief != null), "the brief is written");
        var approval = run.Blocks.Single(b => b.Block == "approval");
        Assert.Equal((BlockStatus.Waiting, "**Five commits**: sorting and a lent filter. Check the gates."), (approval.Status, approval.Brief));
        var asked = factory.Alta.Sent.Single().Request;
        Assert.Contains("A person decides at the block 'approval' of this run, between approve, reject. What the workflow says about it: Release them?", asked.Prompt);
        Assert.Contains("sort books by title", asked.Prompt);
        Assert.Contains("the exit code of a check is a fact, the summary of an agent is its claim", asked.Prompt);
        Assert.Contains("Recommend no port", asked.Prompt);
        Assert.DoesNotContain("JSON block:", asked.Prompt);
        Assert.Contains("approval/brief", asked.Title);
        // The summary runs on the tier the wait block chooses, not on the model of the workflow.
        Assert.Equal("quick", asked.Tier);

        await factory.Core.Engine.Decide(run.Id, "approval", "approve", null, by: Person);
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
    }

    [Fact]
    public async Task The_note_of_a_decision_that_sends_the_work_back_stands_out_in_the_prompt()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next", "done");
        factory.Workflow("ship", [Agent("implement", "Build it.", "next"), Wait("approval", "merge", "rework")],
            ["start.next -> implement", "implement.next -> approval", "approval.rework -> implement", "approval.merge -> end"]);
        var run = await factory.Start("ship");
        await factory.Until(run.Id, r => r.Waiting.SequenceEqual(["approval"]), "the run waits for the approval");

        await factory.Core.Engine.Decide(run.Id, "approval", "rework", "Hide the line until the first load succeeds.", by: Person);
        await factory.Until(run.Id, r => r.Blocks.Count(b => b.Block == "approval") == 2 && r.Waiting.SequenceEqual(["approval"]), "the work comes back");

        Assert.DoesNotContain("A person chose", factory.Alta.Sent.ToArray()[0].Request.Prompt);
        Assert.Contains("A person chose 'rework' at the block 'approval', which leads to you, and wrote: Hide the line until the first load succeeds.\n",
            factory.Alta.Sent.ToArray()[1].Request.Prompt);
        run = await factory.Core.Engine.Decide(run.Id, "approval", "merge", null, by: Person);
        Assert.Equal(RunStatus.Finished, run.Status);
    }

    [Fact]
    public async Task A_summary_cut_by_a_restart_is_written_after_it()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => null;
        factory.Workflow("release", [new { id = "approval", type = "wait", ports = new[] { "approve" }, summarize = true }],
            ["start.next -> approval", "approval.approve -> end"]);
        var run = await factory.Start("release");
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the summary is asked");

        // The answer is there before the restart: the service asks again as soon as it is back.
        factory.Alta.Answer = _ => "**Ready** after the restart.";
        await factory.Restart();
        run = await factory.Until(run.Id, r => r.Blocks.Single().Brief != null, "the summary comes after the restart");
        Assert.Equal("**Ready** after the restart.", run.Blocks.Single().Brief);
        Assert.Equal(BlockStatus.Waiting, run.Blocks.Single().Status);
    }

    [Fact]
    public async Task A_brief_that_fails_leaves_a_note_and_the_decision()
    {
        await using var factory = new TestFactory();
        factory.Workflow("release", [new { id = "approval", type = "wait", ports = new[] { "approve" }, summarize = true }],
            ["start.next -> approval", "approval.approve -> end"]);
        var run = await factory.Start("release");
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the brief is asked");
        factory.Alta.Say(factory.Alta.Ids.Single(), "the provider is down", ok: false);

        run = await factory.Until(run.Id, r => r.Blocks.Single().Reason != null, "the failure is noted");
        Assert.Equal(BlockStatus.Waiting, run.Blocks.Single().Status);
        Assert.Null(run.Blocks.Single().Brief);
        Assert.Contains("The summary for the decision failed", run.Blocks.Single().Reason!.En);
        await factory.Core.Engine.Decide(run.Id, "approval", "approve", null, by: Person);
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
    }

    [Fact]
    public async Task Every_question_of_a_block_is_kept_with_its_answer_and_where_it_was_given()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "Welche iOS-Version?";
        factory.Workflow("ask", [Agent("triage", "Ordne ein.")], ["start.next -> triage", "triage.next -> end"]);
        var run = await factory.Start("ask");
        await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");
        var id = factory.Alta.Ids.Single();

        // Answered in the session; the agent asks a second time, which is answered in the canvas.
        factory.Alta.Say(id, "Und welches Gerät?", prompt: "iOS 18");
        await factory.Until(run.Id, r => r.Blocks.Single().Dialog?.Length == 2, "the second question is kept");
        factory.Alta.Say(id, Result("next", "iPhone 15, iOS 18"), prompt: "Ein iPhone 15.", from: "canvas");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var dialog = run.Blocks.Single().Dialog!;
        Assert.Equal([("Welche iOS-Version?", "iOS 18", "session"), ("Und welches Gerät?", "Ein iPhone 15.", "canvas")],
            dialog.Select(d => (d.Question, d.Answer, d.AnsweredIn)));
        Assert.All(dialog, d => Assert.NotNull(d.AnsweredAt));
    }

    [Fact]
    public async Task A_question_survives_a_restart_of_the_service_without_a_second_prompt()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "Welcher Browser?";
        factory.Workflow("ask", [Agent("triage", "Ordne ein.")], ["start.next -> triage", "triage.next -> end"]);
        var run = await factory.Start("ask");
        await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");

        await factory.Restart();
        await factory.Until(() => factory.Alta.Sent.Count == 3, "the open request is sent again");
        var again = factory.Alta.Sent.Last().Request;
        Assert.Equal("turn-1", again.After);
        Assert.Single(factory.Alta.Ids);
        Assert.Single(factory.Alta.Notices);
        Assert.Equal(BlockStatus.Asking, (await factory.Core.Engine.Get(run.Id, false)).Blocks.Single().Status);

        factory.Alta.Say(again.Id, Result("next"));
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal(1, factory.Alta.SessionCount);
    }

    [Fact]
    public async Task A_block_that_runs_again_talks_to_the_session_it_worked_in()
    {
        await using var factory = new TestFactory();
        var reviews = 0;
        factory.Alta.Answer = request => request.Title.Contains("review") ? Result(Interlocked.Increment(ref reviews) == 1 ? "rework" : "pass") : Result("next", "umgesetzt");
        factory.Workflow("loop", [Agent("implement", "Setze um."), Agent("review", "Prüfe.", "pass", "rework")],
            ["start.next -> implement", "implement.next -> review", "review.rework -> implement", "review.pass -> end"]);
        var run = await factory.Start("loop");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var implement = factory.Alta.Sent.Select(s => s.Request).Where(r => r.Title.Contains("implement")).ToArray();
        Assert.Equal(2, implement.Select(r => r.Id).Distinct().Count());
        Assert.Single(implement.Select(r => r.Title).Distinct());
        Assert.Equal(2, factory.Alta.SessionCount);
        Assert.Equal(["session-1", "session-1"], run.Blocks.Where(b => b.Block == "implement").Select(b => b.Session));
        // The second prompt of the implementer carries what the review found, once: as why it runs, not again in the results,
        // which name its own result with round and port.
        var second = implement.Last().Prompt;
        Assert.Contains("because 'review' chose 'rework'. What it found is your task now: {\"summary\":\"erledigt\"}", second);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(second, "\"summary\":\"erledigt\""));
        Assert.Contains("Results of the blocks so far (the latest of each, the newest last):\n- implement (round 1, next): {\"summary\":\"umgesetzt\"}", second);
    }

    [Fact]
    public async Task A_script_gives_work_to_an_agent_with_the_function_the_block_uses()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("b", "zwei Befunde");
        factory.Workflow("script", [Script("judge")], ["start.next -> judge", "judge.a -> end", "judge.b -> end"], ("judge.ts", """
            import * as agent from 'agent';
            const r = await agent.Work("Urteile.", { ports: ["a", "b"], tier: "quick", name: "richter" });
            export const result = { port: r.port, output: { said: r.output.summary, session: r.session } };
            """));
        var run = await factory.Start("script");
        run = await factory.Until(run.Id, r => r.Status != RunStatus.Running, "the run ends");
        Assert.Null(run.Error);
        Assert.Equal("""{"said":"zwei Befunde","session":"session-1"}""", run.Blocks.Single().Output);
        var request = factory.Alta.Sent.Single().Request;
        Assert.Equal("quick", request.Tier);
        Assert.EndsWith(" · judge/richter · " + run.Id, request.Title);
    }

    [Fact]
    public async Task A_session_that_fails_stops_the_block_and_a_retry_asks_anew()
    {
        await using var factory = new TestFactory();
        factory.Workflow("fail", [Agent("fix", "Behebe es.")], ["start.next -> fix", "fix.next -> end"]);
        var run = await factory.Start("fail");
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the agent is asked");
        var first = factory.Alta.Ids.Single();
        factory.Alta.Say(first, "the turn ended as failed", ok: false);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the block fails");
        Assert.Contains("the turn ended as failed", run.Error!.En);

        factory.Alta.Answer = _ => Result("next");
        await factory.Core.Engine.Retry(run.Id, "fix");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the retry finishes the run");
        Assert.Equal(2, factory.Alta.Ids.Length);
        Assert.Equal(1, factory.Alta.SessionCount);
    }

    [Fact]
    public async Task The_model_comes_from_the_block_then_from_the_workflow_and_a_profile_is_found_by_its_name()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next");
        await factory.Core.Models.Save(new ModelProfile("schnell", null, "quick", "low"), null);
        await factory.Core.Models.Save(new ModelProfile("gründlich", "anthropic:opus", null, "high"), null);
        object Block(string id, string? modelProfile = null, string? model = null, string? reasoning = null) => new { id, type = "agent", prompt = "Arbeite.", modelProfile, model, reasoning };
        factory.Workflow("models", new { defaultModelProfile = "schnell" }, [Block("standard"), Block("named", modelProfile: "gründlich"), Block("direct", model: "openai:gpt", reasoning: "medium")],
            ["start.next -> standard", "standard.next -> named", "named.next -> direct", "direct.next -> end"]);
        var run = await factory.Core.Engine.Start(WorkflowFiles.Load(WorkflowFiles.Folder("projects/test/models", factory.Project), await factory.Core.Models.Names()), factory.Request("models"), "alta-1");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal([(null, "quick", "low"), ("anthropic:opus", null, "high"), ("openai:gpt", null, "medium")],
            factory.Alta.Sent.Select(s => (s.Request.Model, s.Request.Tier, s.Request.Reasoning)));

        // A profile is renamed: the workflow that names it says so and does not start.
        await factory.Core.Models.Save(new ModelProfile("eilig", null, "quick", "low"), "schnell");
        Assert.Equal(["eilig", "gründlich"], (await factory.Core.Models.List()).Select(p => p.Name));
        var errors = WorkflowFiles.Read(WorkflowFiles.Folder("projects/test/models", factory.Project), await factory.Core.Models.Names()).Errors;
        Assert.Contains("'schnell'", Assert.Single(errors).En);
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Models.Save(new ModelProfile("beides", "a:b", "quick", null), null));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Models.Save(new ModelProfile("gründlich", null, "quick", null), "eilig"));
    }

    [Fact]
    public async Task The_agents_of_a_run_share_one_worktree_and_its_commands_run_there()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("worktree", new { worktree = true }, [Agent("backend", "Baue."), Agent("frontend", "Baue."), Command("where", TestShell.Folder, join: "all")],
            ["start.next -> backend", "start.next -> frontend", "backend.next -> where", "frontend.next -> where", "where.pass -> end"]);
        var run = await factory.Start("worktree");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var requests = factory.Alta.Sent.Select(s => s.Request).ToArray();
        Assert.Single(requests, r => r.Worktree == "new");
        Assert.Equal(run.Worktree, Assert.Single(requests, r => r.Worktree != "new").Worktree);
        Assert.True(Directory.Exists(run.Worktree));
        Assert.Contains(Path.GetFileName(run.Worktree)!, run.Blocks.Single(b => b.Block == "where").Output);
    }

    [Fact]
    public async Task A_command_before_the_first_agent_gets_a_worktree_the_Factory_makes_and_the_agent_works_there()
    {
        await using var factory = new TestFactory();
        Git(factory.Project, "init", "--quiet");
        Git(factory.Project, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "init");
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("early", new { worktree = true, keepWorktree = true }, [Command("install", "git branch --show-current"), Agent("build", "Baue.")],
            ["start.next -> install", "install.pass -> build", "build.next -> end"]);
        var run = await factory.Start("early");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        Assert.Contains($"factory/{run.Id}", run.Blocks.Single(b => b.Block == "install").Output);
        Assert.StartsWith(Path.Combine(factory.Core.Home, "worktrees"), run.Worktree);
        Assert.Equal(run.Worktree, Assert.Single(factory.Alta.Sent).Request.Worktree);

        // The clean-up removes it, as one an agent made, and its branch, which has no commit of its own.
        await factory.Core.Engine.CleanupWorktree(run.Id);
        Assert.False(Directory.Exists(run.Worktree));
        Assert.Equal("", Git(factory.Project, "branch", "--list", $"factory/{run.Id}").Trim());

        // A branch with a commit of its own stays.
        factory.Workflow("commits", new { worktree = true, keepWorktree = true },
            [Command("work", "git -c user.name=t -c user.email=t@example.invalid commit --quiet --allow-empty -m own")], ["start.next -> work", "work.pass -> end"]);
        var own = await factory.Start("commits");
        own = await factory.Until(own.Id, r => r.Status == RunStatus.Finished, "the run commits");
        await factory.Core.Engine.CleanupWorktree(own.Id);
        Assert.Contains($"factory/{own.Id}", Git(factory.Project, "branch", "--list", $"factory/{own.Id}"));
    }

    [Fact]
    public async Task A_run_keeps_its_source_and_a_second_start_for_it_is_the_same_run()
    {
        await using var factory = new TestFactory();
        factory.Workflow("issue", [Script("read"), Agent("fix", "Behebe es.")], ["start.next -> read", "read.next -> fix", "fix.next -> end"], ("read.ts", """
            import * as run from 'run';
            export const result = { port: "next", output: { title: run.Source.title, labels: run.Source.labels } };
            """));
        var source = new RunSource("issue", "12", "Tooltip bleibt offen", "https://github.com/acme/ui/issues/12", "Nach dem Klick.", ["bug"], ["Auch auf iOS."]);
        var request = factory.Request("issue", "Bearbeite Issue #12") with { Source = source, Space = "work", Language = "de" };
        var run = await factory.Core.Engine.Start(factory.Load("issue"), request, "alta-1");
        Assert.Equal(source.Url, run.Source!.Url);
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the agent is asked");
        Assert.Equal(run.Id, (await factory.Core.Engine.Start(factory.Load("issue"), request, "alta-1")).Id);

        var asked = factory.Alta.Sent.Single().Request;
        Assert.Equal("work", asked.Space);
        Assert.StartsWith("#12 · Tooltip bleibt offen · fix · ", asked.Title);
        Assert.Contains("Auftrag: Bearbeite Issue #12", asked.Prompt);
        Assert.Contains("\"comments\":[\"Auch auf iOS.\"]", asked.Prompt);
        Assert.Contains("Brauchst du vorher eine Antwort der Person", asked.Prompt);
        factory.Alta.Say(asked.Id, Result("next"));
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal("""{"title":"Tooltip bleibt offen","labels":["bug"]}""", run.Blocks.Single(b => b.Block == "read").Output);

        // The run has ended: the same issue starts a new one.
        Assert.NotEqual(run.Id, (await factory.Core.Engine.Start(factory.Load("issue"), request, "alta-1")).Id);
    }

    [Fact]
    public async Task An_agent_of_a_pull_request_run_knows_its_head_and_base_branch()
    {
        await using var factory = new TestFactory();
        factory.Workflow("review", [Agent("review", "Prüfe den Pull Request.")], ["start.next -> review", "review.next -> end"]);
        var source = new RunSource("pr", "31", "Tooltip schließen", "https://github.com/acme/ui/pull/31", "Schließt den Tooltip.", [], [],
            HeadBranch: "fix/tooltip", BaseBranch: "develop");
        await factory.Core.Engine.Start(factory.Load("review"), factory.Request("review") with { Source = source }, "alta-1");
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the agent is asked");

        var prompt = factory.Alta.Sent.Single().Request.Prompt;
        Assert.Contains("\"headBranch\":\"fix/tooltip\"", prompt);
        Assert.Contains("\"baseBranch\":\"develop\"", prompt);
    }

    private static readonly RunSource Issue = new("issue", "2", "Tooltip bleibt offen", "https://github.com/acme/ui/issues/2", "Nach dem Klick.", ["bug"], ["bea, 2026-12-05T09:00:00Z: Auch auf iOS."]);
    private const string Asked = "Welche iOS-Version ist betroffen?";
    private const string Reply = "anna, 2026-12-05T10:05:00Z: iOS 18";

    // The issue once the question was answered there: the question with its marker, and the answer.
    private static readonly RunSource AnsweredIssue = Issue with { Labels = ["bug"], Comments = [.. Issue.Comments,
        $"octo, 2026-12-05T10:00:00Z: <!-- factory:question run=r block=triage -->\n{Asked}", Reply] };

    private static async Task<RunInfo> StartFromIssue(TestFactory factory, RunSource? source = null)
    {
        factory.Workflow("ask", [Agent("triage", "Ordne ein.")], ["start.next -> triage", "triage.next -> end"]);
        return await factory.Core.Engine.Start(factory.Load("ask"), factory.Request("ask") with { Source = source ?? Issue, Language = "de" }, "alta-1");
    }

    [Fact]
    public async Task A_question_of_a_run_from_an_issue_is_put_there_once_also_after_a_restart()
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        factory.Alta.Answer = _ => Asked;
        var run = await StartFromIssue(factory);
        run = await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");
        Assert.Equal(Issue.Url + "#issuecomment-1001", run.Blocks.Single().QuestionUrl);
        Assert.Equal((run.Id, "triage", Asked, "de"), Assert.Single(factory.Alta.Posted));
        Assert.Single(factory.Alta.Notices);

        await factory.Restart();
        await factory.Until(() => factory.Alta.Sent.Count == 3, "the open request is sent again");
        Assert.Single((await factory.Core.Engine.Get(run.Id, false)).Blocks.Single().Dialog!);
        var checks = factory.Alta.AnswerChecks.Count;
        await factory.Until(() => factory.Alta.AnswerChecks.Count > checks + 1, "the issue is checked for an answer again");
        Assert.Single(factory.Alta.Posted);
        Assert.Single(factory.Alta.Notices);
        run = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((BlockStatus.Asking, Issue.Url + "#issuecomment-1001"), (run.Blocks.Single().Status, run.Blocks.Single().QuestionUrl));
    }

    [Fact]
    public async Task An_answer_in_the_issue_goes_on_in_the_same_session_and_the_run_keeps_the_issue_as_it_is_now()
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        factory.Alta.Answer = request => request.Reply == null ? Asked : Result("next", "iOS 18");
        var run = await StartFromIssue(factory);
        await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");

        factory.Alta.Answered = new SourceAnswer(AnsweredIssue, [Reply]);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal("""{"summary":"iOS 18"}""", run.Blocks.Single().Output);
        Assert.Null(run.Blocks.Single().QuestionUrl);
        Assert.Equal(AnsweredIssue.Comments, run.Source!.Comments);
        var said = Assert.Single(run.Blocks.Single().Dialog!);
        Assert.Equal((Asked, Issue.Url + "#issuecomment-1001", Reply, "source"), (said.Question, said.QuestionUrl, said.Answer, said.AnsweredIn));

        var id = factory.Alta.Ids.Single();
        var reply = factory.Alta.Sent.Last().Request.Reply!;
        Assert.StartsWith($"Factory {id} reply turn-", reply);
        Assert.Contains(Reply, reply);
        Assert.Equal(1, factory.Alta.SessionCount);
        Assert.Equal(["session-1", "session-1"], factory.Alta.Prompts.Select(p => p.Session));
        Assert.Equal(reply, factory.Alta.Prompts.Last().Prompt);
        Assert.Empty(factory.Alta.Settled);
    }

    [Fact]
    public async Task The_label_of_questions_stays_while_another_block_still_asks_on_the_issue()
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        factory.Alta.Answer = _ => Asked;
        factory.Workflow("both", [Agent("triage", "Ordne ein."), Agent("plan", "Plane.")],
            ["start.next -> triage", "start.next -> plan", "triage.next -> end", "plan.next -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("both"), factory.Request("both") with { Source = Issue }, "alta-1");
        await factory.Until(run.Id, r => r.Blocks.All(b => b.Status == BlockStatus.Asking), "both agents ask");
        var checks = factory.Alta.AnswerChecks.Count;
        await factory.Until(() => factory.Alta.AnswerChecks.Count > checks + 2, "the issue is checked for both answers");
        Assert.All(factory.Alta.KeptTags.Skip(checks), Assert.True);

        // One answer in its session: the other question still waits, and the label stays for it.
        var plan = factory.Alta.Sent.First(s => s.Request.Title.Contains("plan")).Request.Id;
        factory.Alta.Answer = _ => Result("next");
        factory.Alta.Say(plan, Result("next"), prompt: "Den Einstellungen-Screen.");
        await factory.Until(() => factory.Alta.Settled.Count == 1, "the answer in the session is settled");
        Assert.True(Assert.Single(factory.Alta.SettleKeptTags));
        await factory.Until(run.Id, r => r.Blocks.Single(b => b.Block == "plan").Status == BlockStatus.Done, "plan goes on");

        // The last open question takes the label off.
        checks = factory.Alta.KeptTags.Count;
        await factory.Until(() => factory.Alta.KeptTags.Count > checks, "the issue is checked for the last answer");
        Assert.False(factory.Alta.KeptTags.Last());
    }

    [Fact]
    public async Task A_session_that_is_gone_when_the_issue_answers_is_created_anew_with_the_question_and_its_answer()
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        factory.Alta.Answer = request => request.Reply != null || request.Prompt.Contains(Reply) ? Result("next", "iOS 18") : Asked;
        var run = await StartFromIssue(factory);
        await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");
        factory.Alta.Delete(factory.Alta.Ids.Single());

        factory.Alta.Answered = new SourceAnswer(AnsweredIssue, [Reply]);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal(2, factory.Alta.SessionCount);
        Assert.Equal("session-2", run.Blocks.Single().Session);
        var prompt = Assert.Single(factory.Alta.Prompts).Prompt;
        Assert.Contains(Asked, prompt);
        Assert.Contains(Reply, prompt);
        Assert.Contains("Frag nur, was danach noch offen ist.", prompt);
    }

    [Fact]
    public async Task A_workflow_that_keeps_questions_in_CodeAlta_puts_none_to_the_issue()
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        factory.Alta.Answer = _ => Asked;
        factory.Workflow("quiet", new { questionsOnSource = false }, [Agent("triage", "Ordne ein.")], ["start.next -> triage", "triage.next -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("quiet"), factory.Request("quiet") with { Source = Issue, Language = "de" }, "alta-1");
        run = await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");
        Assert.Empty(factory.Alta.Posted);
        Assert.Null(run.Blocks.Single().QuestionUrl);

        // The answer comes in the session, as it always can, and the run goes on.
        factory.Alta.Say(factory.Alta.Ids.Single(), Result("next"), prompt: "iOS 18");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Empty(factory.Alta.Settled);
    }

    // What stays in CodeAlta stays there when the service starts again: a question on a card of the session, and an answer
    // whose result block does not fit.
    [Theory]
    [InlineData("I wait for the answer.", "**BOM**\n\nWith a BOM?\n\n- Yes\n- No", "on a card")]
    [InlineData("I wait for the answer.", "", "on a card")]
    [InlineData("```json\n{\"port\": \"nowhere\"}\n```", null, "names the port 'nowhere'")]
    public async Task A_question_for_the_session_alone_is_not_put_to_the_issue_also_after_a_restart(string text, string? card, string reason)
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        var run = await StartFromIssue(factory);
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the agent is asked");
        factory.Alta.Say(factory.Alta.Ids.Single(), text, card: card);
        run = await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");
        await factory.Restart();
        await factory.Until(() => factory.Alta.Sent.Count == 3, "the open request is sent again");

        var block = (await factory.Core.Engine.Get(run.Id, true)).Blocks.Single();
        Assert.Equal((BlockStatus.Asking, string.IsNullOrEmpty(card) ? text : card), (block.Status, block.Question));
        Assert.Contains(reason, block.Reason!.En);
        Assert.Equal(card != null, Assert.Single(block.Dialog!).WaitsOnCard);
        Assert.Empty(factory.Alta.Posted);

        factory.Alta.Say(factory.Alta.Ids.First(), Result("next"), prompt: "# Ask response\n\nYes");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal(("session", false), (Assert.Single(run.Blocks.Single().Dialog!).AnsweredIn, run.Blocks.Single().Dialog![0].WaitsOnCard));
    }

    [Fact]
    public async Task An_answer_in_the_session_settles_the_question_in_the_issue()
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        factory.Alta.Answer = _ => Asked;
        var run = await StartFromIssue(factory);
        run = await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");

        factory.Alta.Say(factory.Alta.Ids.Single(), Result("next"), prompt: "iOS 18");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        var settled = Assert.Single(factory.Alta.Settled);
        Assert.Equal((run.Blocks.Single().QuestionUrl, "iOS 18"), (settled.Question.Url, settled.Answer));
        Assert.Equal(1, factory.Alta.SessionCount);
    }

    [Fact]
    public async Task Every_agent_reads_the_issue_again_and_sees_a_comment_that_came_during_the_run()
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        var later = Issue with { Comments = [.. Issue.Comments, "carl, 2026-12-05T11:00:00Z: Auch auf Android."] };
        factory.Alta.Answer = request =>
        {
            if (request.Title.Contains("triage")) factory.Alta.Issue = later;
            return Result("next");
        };
        factory.Workflow("two", [Agent("triage", "Ordne ein."), Agent("review", "Prüfe.")], ["start.next -> triage", "triage.next -> review", "review.next -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("two"), factory.Request("two") with { Source = Issue }, "alta-1");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var prompts = factory.Alta.Sent.Select(s => s.Request).ToDictionary(r => r.Title.Contains("triage") ? "triage" : "review", r => r.Prompt);
        Assert.DoesNotContain("Auch auf Android.", prompts["triage"]);
        Assert.Contains("Auch auf Android.", prompts["review"]);
        Assert.Contains("Questions of the Factory in the comments (marked `factory:question`)", prompts["review"]);
        Assert.Equal(later.Comments, run.Source!.Comments);
        Assert.Equal(2, factory.Alta.SourceReads.Count);
    }

    [Fact]
    public async Task An_issue_that_cannot_be_read_leaves_the_agent_with_what_was_saved()
    {
        await using var factory = new TestFactory();
        var run = await StartFromIssue(factory);
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the agent is asked");
        Assert.Contains("Auch auf iOS.", factory.Alta.Sent.Single().Request.Prompt);
        run = await factory.Until(run.Id, r => r.Blocks.Single().Reason != null, "the block says so");
        Assert.Contains("could not be read", run.Blocks.Single().Reason!.En);
        Assert.Equal(Issue.Comments, run.Source!.Comments);

        factory.Alta.Say(factory.Alta.Ids.Single(), Result("next"));
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
    }

    [Fact]
    public async Task A_run_from_a_text_has_no_channel_and_its_question_stays_in_the_session()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Asked;
        factory.Workflow("ask", [Agent("triage", "Ordne ein.")], ["start.next -> triage", "triage.next -> end"]);
        var run = await factory.Start("ask");
        run = await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");
        await Task.Delay(200);
        Assert.Null(run.Blocks.Single().QuestionUrl);

        factory.Alta.Say(factory.Alta.Ids.Single(), Result("next"), prompt: "iOS 18");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Empty(factory.Alta.SourceReads);
        Assert.Empty(factory.Alta.Posted);
        Assert.Empty(factory.Alta.AnswerChecks);
        Assert.Empty(factory.Alta.Settled);
        Assert.DoesNotContain("factory:question", factory.Alta.Sent.First().Request.Prompt);
    }

    [Fact]
    public async Task A_question_that_waits_from_before_is_put_to_the_issue_once()
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        factory.Alta.CanPost = false;
        factory.Alta.Answer = _ => Asked;
        var run = await StartFromIssue(factory);
        run = await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the agent asks");
        Assert.Contains("could not be put to the issue", run.Blocks.Single().Reason!.En);
        Assert.Null(run.Blocks.Single().QuestionUrl);

        // A service of the version before kept only the turn the agent asked in.
        await using (var db = factory.Core.Store.Open())
        {
            var call = db.Calls.Single(c => c.Name == "agent.work");
            using var state = System.Text.Json.JsonDocument.Parse(call.State!);
            call.State = state.RootElement.GetProperty("after").GetString();
            await db.SaveChangesAsync();
        }
        factory.Alta.CanPost = true;
        await factory.Restart();
        run = await factory.Until(run.Id, r => r.Blocks.Single().QuestionUrl != null, "the question is put to the issue");
        Assert.Equal((run.Id, "triage", Asked, "de"), Assert.Single(factory.Alta.Posted));
        Assert.Null(run.Blocks.Single().Reason);

        await factory.Restart();
        await factory.Until(() => factory.Alta.Sent.Count == 4, "the open request is sent again");
        await Task.Delay(200);
        Assert.Single(factory.Alta.Posted);
    }

    private static string Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-c", "user.name=test", "-c", "user.email=test@example.invalid" }.Concat(arguments)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "git " + string.Join(' ', arguments) + ": " + process.StandardError.ReadToEnd());
        return output.Trim();
    }

    [Fact]
    public async Task A_target_branch_is_fetched_and_its_commit_is_the_base_of_the_worktree()
    {
        await using var factory = new TestFactory();
        var origin = Path.Combine(Path.GetDirectoryName(factory.Project)!, "origin.git");
        Directory.CreateDirectory(origin);
        Git(origin, "init", "--quiet", "--bare", "--initial-branch=develop");
        Git(factory.Project, "init", "--quiet", "--initial-branch=develop");
        File.WriteAllText(factory.File("readme.txt"), "hello");
        Git(factory.Project, "add", "readme.txt");
        Git(factory.Project, "commit", "--quiet", "-m", "first");
        Git(factory.Project, "remote", "add", "origin", origin);
        Git(factory.Project, "push", "--quiet", "origin", "develop");
        var commit = Git(factory.Project, "rev-parse", "HEAD");

        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("based", new { worktree = true }, [Agent("fix", "Behebe es.")], ["start.next -> fix", "fix.next -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("based"), factory.Request("based") with { TargetBranch = "develop" }, "alta-1");
        Assert.Equal(("develop", commit), (run.TargetBranch, run.TargetCommit));
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        var asked = factory.Alta.Sent.Single().Request;
        Assert.Equal(("new", commit), (asked.Worktree, asked.Base));
        Assert.Contains($"Base: develop at {commit}", asked.Prompt);

        var missing = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Start(factory.Load("based"), factory.Request("based") with { TargetBranch = "nirgends" }, "alta-1"));
        Assert.StartsWith("git fetch", missing.Text.En);
    }

    [Fact]
    public async Task A_way_back_stops_at_its_limit_and_a_retry_by_a_person_allows_one_more()
    {
        await using var factory = new TestFactory();
        factory.Workflow("loop", [Command("work", "echo round >> rounds.txt"), Command("check", "exit 1")],
            ["start.next -> work", "work.pass -> check", "check.fail -> work", "check.pass -> end"]);
        var run = await factory.Start("loop");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the loop stops");
        // The checks sent the work back twice; the third time it does not start.
        Assert.Equal(3, File.ReadAllLines(factory.File("rounds.txt")).Length);
        var stopped = run.Blocks.Last();
        Assert.Equal(("work", 3, BlockStatus.Failed), (stopped.Block, stopped.Round, stopped.Status));
        Assert.Equal($"Limit of the way back reached: 'check' sent the work back to 'work' through 'fail' 2 times, counted across continued runs since the last start at the beginning or reset. A person's retry allows one more; the counter of the connection counts anew once reset, in the Factory canvas or with `alta factory returns reset {run.Id} check.fail`.", stopped.Reason!.En);
        Assert.StartsWith("Limit des Rückwegs erreicht: 'check' hat die Arbeit 2-mal über 'fail' an 'work' zurückgeschickt, gezählt über fortgesetzte Läufe", stopped.Reason.De);

        // The session of an agent, and a caller that says nothing, lift no limit, not even one round at a time.
        var refused = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Retry(run.Id, "work", by: new RunOrigin("agent", "session-1")));
        Assert.Equal($"The limit of a way back stopped 'work': a person lets it go round once more, with Retry in the Factory canvas or `alta factory retry {run.Id} --block work` in a terminal, after resetting the counter of the connection if they want it to count anew; the session of an agent lifts no limit, not even one round at a time.", refused.Text.En);
        Assert.StartsWith("Das Limit eines Rückwegs hat 'work' angehalten", refused.Text.De);
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Retry(run.Id, "work"));
        Assert.True((await factory.Core.Engine.Get(run.Id, false)).Blocks.Last() is { Block: "work", Round: 3, NotRun: true });

        // One more, and the run stops at the same connection again: the checks that follow the work are not limited.
        await factory.Core.Engine.Retry(run.Id, "work", by: new RunOrigin("canvas"));
        run = await factory.Until(run.Id, r => r.Blocks.Last() is { Block: "work", Round: 4 } && r.Status == RunStatus.Blocked, "it was sent back once more");
        Assert.Equal(4, File.ReadAllLines(factory.File("rounds.txt")).Length);
        Assert.Equal(4, run.Blocks.Count(b => b.Block == "check" && b.Status == BlockStatus.Done));
    }

    [Fact]
    public async Task Each_way_back_counts_for_itself_and_a_connection_can_have_its_own_limit()
    {
        await using var factory = new TestFactory();
        // Two reviews send the work back: the first at most once, the second as often as it likes.
        factory.Workflow("review", new { maxReturns = 1 }, [Command("work", "echo round >> rounds.txt"), Wait("first", "ok", "back"), Wait("second", "ok", "back")],
            ["start.next -> work", "work.pass -> first", "first.back -> work", "first.ok -> second", "second.back -> work max=0", "second.ok -> end"]);
        var run = await factory.Start("review");
        async Task<RunInfo> Decide(string block, string port)
        {
            await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == block && b.Status == BlockStatus.Waiting), block + " waits");
            return await factory.Core.Engine.Decide(run.Id, block, port, null, by: Person);
        }
        await Decide("first", "back");
        for (var i = 0; i < 3; i++)
        {
            await Decide("first", "ok");
            await Decide("second", "back");
        }
        // The work and the first review ran five times each by now: neither is what is limited.
        await Decide("first", "ok");
        run = await Decide("second", "ok");
        Assert.Equal(RunStatus.Finished, run.Status);
        Assert.Equal(5, File.ReadAllLines(factory.File("rounds.txt")).Length);

        // The first review sends the work back a second time: that is its limit.
        run = await factory.Start("review");
        await Decide("first", "back");
        run = await Decide("first", "back");
        Assert.Equal(RunStatus.Blocked, run.Status);
        Assert.Contains("'first' sent the work back to 'work' through 'back' once", run.Blocks.Last().Reason!.En);
    }

    [Fact]
    public async Task A_workflow_of_format_2_still_limits_how_often_a_block_runs()
    {
        await using var factory = new TestFactory();
        factory.Workflow("loop", new { version = 2 }, [Command("work", "echo round >> rounds.txt"), Command("check", "exit 1")],
            ["start.next -> work", "work.pass -> check", "check.fail -> work", "check.pass -> end"]);
        var run = await factory.Start("loop");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the loop stops");
        Assert.Equal(3, File.ReadAllLines(factory.File("rounds.txt")).Length);
        var stopped = run.Blocks.Last();
        Assert.Equal(("work", 3, BlockStatus.Failed), (stopped.Block, stopped.Round, stopped.Status));
        Assert.Contains("Round limit reached", stopped.Reason!.En);
        Assert.Contains("Rundenlimit erreicht", stopped.Reason.De);

        var refused = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Retry(run.Id, "work", by: new RunOrigin("agent", "session-1")));
        Assert.StartsWith("The round limit stopped 'work': a person lets it go round once more", refused.Text.En);
        Assert.StartsWith("Das Rundenlimit hat 'work' angehalten", refused.Text.De);
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Retry(run.Id, "work"));
        await factory.Core.Engine.Retry(run.Id, "work", by: Person);
        run = await factory.Until(run.Id, r => r.Blocks.Last().Block == "check" && r.Status == RunStatus.Blocked, "one more round ran");
        Assert.Equal(4, File.ReadAllLines(factory.File("rounds.txt")).Length);
        Assert.Equal(("check", 3, BlockStatus.Failed), (run.Blocks.Last().Block, run.Blocks.Last().Round, run.Blocks.Last().Status));
    }

    // Two branches lead to the block without a join, the second further back, behind a wait block (gate): the first
    // starts the block, and once gate is passed (SecondRound) the block runs a second time, a round the round limit
    // stops. port: the one the block goes on by.
    private static void TwoRounds(TestFactory factory, object block, string port) =>
        factory.Workflow("two", new { version = 2, maxRounds = 1 },
            [Command("a", "exit 0"), Wait("gate", "pass"), Command("b", "exit 0"), block, Wait("hold", "ok")],
            ["start.next -> a", "start.next -> gate", "gate.pass -> b", "a.pass -> work", "b.pass -> work", $"work.{port} -> hold", "hold.ok -> end"]);

    private static async Task<RunInfo> SecondRound(TestFactory factory, string runId)
    {
        await factory.Core.Engine.Decide(runId, "gate", "pass", null, by: Person);
        return await factory.Until(runId, r => r.Blocks.Any(b => b is { Block: "work", NotRun: true }), "the round limit stops the second round of the work");
    }

    [Fact]
    public async Task The_session_of_an_agent_retries_the_round_that_failed_while_it_ran_beside_one_its_limit_stopped()
    {
        await using var factory = new TestFactory();
        TwoRounds(factory, Command("work", TestShell.Exists("go.txt")), "pass");
        var run = await factory.Until((await factory.Start("two")).Id, r => r.Blocks.Any(b => b is { Block: "work", Status: BlockStatus.Failed }), "the work fails");
        run = await SecondRound(factory, run.Id);
        await factory.Core.Engine.Settled();
        Assert.Equal(2, run.Blocks.Count(b => b is { Block: "work", Status: BlockStatus.Failed }));
        var ran = run.Blocks.Single(b => b is { Block: "work", NotRun: false });

        File.WriteAllText(factory.File("go.txt"), "");
        run = await factory.Core.Engine.Retry(run.Id, "work", by: new RunOrigin("agent", "session-1"));
        Assert.Contains(run.Events!, e => e is { Kind: "retry", Block: "work", By.Kind: "agent" } && e.Round == ran.Round);
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b is { Block: "hold", Status: BlockStatus.Waiting }), "the work that failed went on");
        await factory.Core.Engine.Settled();
        // What is left to retry its limit stopped: a person's.
        var refused = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Retry(run.Id, "work", by: new RunOrigin("agent", "session-1")));
        Assert.StartsWith("The round limit stopped 'work'", refused.Text.En);
        await factory.Core.Engine.Retry(run.Id, "work", by: Person);
    }

    [Fact]
    public async Task A_retry_of_a_round_runs_that_round_and_not_another_that_failed()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "Welche Version?";
        TwoRounds(factory, Agent("work", "Frage."), "next");
        var run = await factory.Until((await factory.Start("two")).Id, r => r.Blocks.Any(b => b is { Block: "work", Status: BlockStatus.Asking }), "the work asks");
        run = await SecondRound(factory, run.Id);
        await factory.Core.Engine.Settled();
        Assert.Contains(run.Blocks, b => b is { Block: "work", Status: BlockStatus.Asking });
        var asking = run.Blocks.Single(b => b is { Block: "work", Status: BlockStatus.Asking });

        // As when the session of the question is gone: the round that asked starts anew, not the one its limit stopped.
        run = await factory.Core.Engine.Retry(run.Id, "work", by: new RunOrigin("agent", "session-1"), round: asking.Round);
        Assert.Contains(run.Events!, e => e is { Kind: "retry", Block: "work" } && e.Round == asking.Round);
        Assert.True(run.Blocks.Single(b => b is { Block: "work", NotRun: true }) is { Status: BlockStatus.Failed });
    }

    [Fact]
    public async Task A_person_who_decides_past_the_round_limit_gets_the_decision_back_after_a_retry()
    {
        await using var factory = new TestFactory();
        factory.Workflow("ask", new { maxReturns = 1 }, [Wait("approval", "approve", "revise")], ["start.next -> approval", "approval.revise -> approval", "approval.approve -> end"]);
        var run = await factory.Start("ask");
        run = await factory.Core.Engine.Decide(run.Id, "approval", "revise", null, by: Person);
        Assert.Equal(BlockStatus.Waiting, run.Blocks.Last().Status);
        run = await factory.Core.Engine.Decide(run.Id, "approval", "revise", null, by: Person);
        Assert.Equal(RunStatus.Blocked, run.Status);
        run = await factory.Core.Engine.Retry(run.Id, "approval", by: Person);
        Assert.Equal(BlockStatus.Waiting, run.Blocks.Last().Status);
        run = await factory.Core.Engine.Decide(run.Id, "approval", "approve", null, by: Person);
        Assert.Equal(RunStatus.Finished, run.Status);
    }

    [Fact]
    public async Task A_cancelled_run_stops_its_command_and_its_agent_and_the_same_source_can_start_anew()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "Welche Version?";
        factory.Workflow("stop", [Agent("ask", "Frage."), Command("slow", TestShell.WritePidThenWait(30))], ["start.next -> ask", "start.next -> slow", "ask.next -> end", "slow.pass -> end"]);
        var source = new RunSource("issue", "7", "Langsam", "https://github.com/acme/ui/issues/7", null, [], []);
        var request = factory.Request("stop") with { Source = source };
        var run = await factory.Core.Engine.Start(factory.Load("stop"), request, "alta-1");
        await factory.Until(run.Id, r => r.Blocks.Any(b => b.Status == BlockStatus.Asking) && File.Exists(factory.File("pid.txt")), "the agent asks and the command runs");
        var tool = int.Parse(File.ReadAllText(factory.File("pid.txt")));

        run = await factory.Core.Engine.Cancel(run.Id);
        Assert.Equal(RunStatus.Cancelled, run.Status);
        Assert.All(run.Blocks, block => Assert.Equal((BlockStatus.Cancelled, null), (block.Status, block.Question)));
        Assert.NotNull(run.EndedAt);
        await factory.Until(() => { try { System.Diagnostics.Process.GetProcessById(tool); return false; } catch (ArgumentException) { return true; } }, "the command is stopped");
        await factory.Until(() => factory.Alta.Stopped.Contains(factory.Alta.Ids.Single()), "the session is no longer watched");

        // What arrives late changes nothing, and nothing of the run can be taken up again.
        factory.Alta.Say(factory.Alta.Ids.Single(), Result("next"));
        await Task.Delay(200);
        run = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal(RunStatus.Cancelled, run.Status);
        Assert.All(run.Blocks, block => Assert.Equal(BlockStatus.Cancelled, block.Status));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Cancel(run.Id));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Retry(run.Id, "slow"));
        await factory.Restart();
        Assert.Equal(RunStatus.Cancelled, (await factory.Core.Engine.Get(run.Id, false)).Status);

        var again = await factory.Core.Engine.Start(factory.Load("stop"), request, "alta-1");
        Assert.NotEqual(run.Id, again.Id);
        await factory.Core.Engine.Cancel(again.Id);
    }

    [Fact]
    public async Task The_report_of_a_finished_run_says_what_its_blocks_reported_in_both_languages()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "Fertig.\n```json\n{\"port\": \"next\", \"summary\": \"Handler korrigiert\", \"rootCause\": \"Touch-Event wurde verschluckt\", \"changedFiles\": [\"src/tooltip.ts\", \"src/tooltip.test.ts\"], \"committed\": true, \"pushed\": false}\n```";
        object fix = new { id = "fix", type = "agent", prompt = "Behebe es.", report = true };
        factory.Workflow("report", new { displayName = "Bugfix" }, [fix, Command("lint", "echo ok"), Wait("approval", "approve")],
            ["start.next -> fix", "fix.next -> lint", "lint.pass -> approval", "approval.approve -> end"]);
        var source = new RunSource("workItem", "h474", "Tooltip schließen", null, null, [], []);
        var run = await factory.Core.Engine.Start(factory.Load("report"), factory.Request("report", "h474 · Tooltip schließen") with { Source = source }, "alta-1");
        await factory.Until(() => !factory.Alta.Sent.IsEmpty, "the agent is asked");
        Assert.Contains("rootCause", factory.Alta.Sent.First().Request.Prompt);
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Report(run.Id));
        await factory.Until(run.Id, r => r.Waiting.SequenceEqual(["approval"]), "the run waits");
        await factory.Core.Engine.Decide(run.Id, "approval", "approve", "passt", by: Person);

        var report = await factory.Core.Engine.Report(run.Id);
        Assert.Equal("h474 · Tooltip schließen", report.Title);
        string[] Section(string heading) => report.Sections.Single(s => s.Heading.En == heading).Lines;
        Assert.Equal(["Bugfix"], Section("Workflow"));
        Assert.Equal(["h474 · Tooltip schließen"], Section("Source"));
        Assert.Equal(["Handler korrigiert"], Section("Result · fix"));
        Assert.Equal(["Touch-Event wurde verschluckt"], Section("Root cause · fix"));
        Assert.Equal(["src/tooltip.ts", "src/tooltip.test.ts"], Section("Changed files · fix"));
        Assert.Equal(["Commit: ✓", "Push: ✗"], Section("Git status the agent reports · fix"));
        Assert.Equal(["echo ok → Exit 0"], Section("Command · lint"));
        Assert.Equal(["approve (with alta factory decide): passt"], Section("Decision · approval"));
        Assert.Contains(report.Sections, s => s.Heading.De == "Ursache · fix");
    }

    [Fact]
    public void A_long_output_keeps_the_end_of_its_texts_for_the_next_agent()
    {
        var log = new string('x', 20000) + " 3 failed";
        var shortened = AgentModule.Shortened(System.Text.Json.JsonSerializer.Serialize(new { exitCode = 1, stdout = log, stderr = "kurz", list = new[] { log } }));
        using var read = System.Text.Json.JsonDocument.Parse(shortened);
        Assert.Equal(1, read.RootElement.GetProperty("exitCode").GetInt32());
        Assert.Equal("kurz", read.RootElement.GetProperty("stderr").GetString());
        foreach (var text in new[] { read.RootElement.GetProperty("stdout").GetString()!, read.RootElement.GetProperty("list")[0].GetString()! })
        {
            Assert.StartsWith("…x", text);
            Assert.EndsWith(" 3 failed", text);
            Assert.True(text.Length < 9000);
        }
        Assert.Equal("""{"summary":"ok"}""", AgentModule.Shortened("""{"summary":"ok"}"""));
        const string gate = """{"summary":"build failed","failed":"build","checks":[{"name":"build","status":"fail","output":"diagnostic"}]}""";
        Assert.Equal(gate, AgentModule.Shortened(gate.Insert(1, "\"failureDetail\":\"diagnostic\",")));
        var fallback = gate.Insert(1, "\"failureDetail\":\"build failed\",");
        Assert.Equal(fallback, AgentModule.Shortened(fallback));
        const string unrelated = """{"failureDetail":"diagnostic","checks":[{"output":"diagnostic"}]}""";
        Assert.Equal(unrelated, AgentModule.Shortened(unrelated));
    }

    [Theory]
    [InlineData("Fertig.\n```json\n{\"port\": \"pass\", \"summary\": \"ok\"}\n```", "pass", """{"summary":"ok"}""")]
    [InlineData("{\"port\": \"pass\"}", "pass", "{}")]
    [InlineData("Erst so:\n```json\n{\"port\": \"rework\"}\n```\nNein, doch:\n```\n{\"port\": \"pass\"}\n```", "pass", "{}")]
    [InlineData("```json\n{\"port\": \"later\"}\n```", null, "")]
    [InlineData("```json\n{\"summary\": \"ohne Port\"}\n```", null, "")]
    [InlineData("Welche Version meinst du?", null, "")]
    public void The_result_of_an_agent_is_the_last_block_that_names_one_of_its_ports(string answer, string? port, string output)
    {
        var read = AgentModule.Read(answer, ["pass", "rework"]);
        Assert.Equal((port, output), (read.Port, read.Output));
        Assert.Equal(answer.Contains("later"), read.Hint != null);
    }

    [Fact]
    public async Task A_database_of_the_stage_before_is_brought_up_and_keeps_its_runs()
    {
        var folder = TestFolders.New("upgrade");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "factory.db");
        try
        {
            using (var old = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                old.Open();
                using var command = old.CreateCommand();
                command.CommandText = """
                    CREATE TABLE runs (Id TEXT NOT NULL CONSTRAINT PK_runs PRIMARY KEY, Workflow TEXT NOT NULL, Project TEXT NOT NULL, ProjectDirectory TEXT NOT NULL,
                        Connection TEXT NOT NULL, Task TEXT NOT NULL, Definition TEXT NOT NULL, Status TEXT NOT NULL, Error TEXT NULL, CreatedAt TEXT NOT NULL, EndedAt TEXT NULL);
                    CREATE TABLE run_state (RunId TEXT NOT NULL CONSTRAINT PK_run_state PRIMARY KEY, State TEXT NOT NULL);
                    CREATE TABLE outputs (Id INTEGER NOT NULL CONSTRAINT PK_outputs PRIMARY KEY AUTOINCREMENT, RunId TEXT NOT NULL, BlockId TEXT NOT NULL, Round INTEGER NOT NULL,
                        Status TEXT NOT NULL, Port TEXT NULL, Output TEXT NULL, Reason TEXT NULL, StartedAt TEXT NOT NULL, EndedAt TEXT NULL);
                    CREATE TABLE calls (Key TEXT NOT NULL CONSTRAINT PK_calls PRIMARY KEY, RunId TEXT NOT NULL, Name TEXT NOT NULL, Argument TEXT NOT NULL, Result TEXT NULL,
                        StartedAt TEXT NOT NULL, EndedAt TEXT NULL);
                    INSERT INTO runs VALUES ('old', 'projects/p/w', 'project-1', '/tmp/p', 'alta-1', 'Alter Auftrag', '{"version":2,"blocks":[],"connections":[]}', 'finished', NULL, '2026-12-04 10:00:00', NULL);
                    """;
                command.ExecuteNonQuery();
            }
            await using var core = new FactoryCore(path, new FakeCodeAlta());
            var run = Assert.Single(await core.Engine.List("project-1"));
            Assert.Equal(("old", "Alter Auftrag"), (run.Id, run.Task));
            Assert.Null(run.Source);
            Assert.Empty(await core.Models.List());
            // Opening it once more finds it current.
            await using var again = new FactoryCore(path, new FakeCodeAlta());
            Assert.Single(await again.Engine.List("project-1"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestFolders.Delete(folder);
        }
    }
}
