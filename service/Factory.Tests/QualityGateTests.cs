using System.Text.Json;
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
    public async Task With_run_all_every_check_runs_and_a_passing_one_keeps_what_it_printed()
    {
        await using var factory = new TestFactory();
        factory.Workflow("all", [Gates("gates", true, ("lint", "exit 1"), ("tests", "echo all good"))], ["start.next -> gates", "gates.pass -> end", "gates.fail -> end"]);
        var run = await factory.Start("all");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        var output = run.Blocks.Single(b => b.Block == "gates").Output!;
        Assert.Contains("1 of 2 checks passed; lint failed.", output);
        var tests = JsonDocument.Parse(output).RootElement.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "tests");
        Assert.Equal(("pass", "all good"), (tests.GetProperty("status").GetString(), tests.GetProperty("output").GetString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_agent_after_a_gate_gets_only_the_retained_output_once(bool passes)
    {
        await using var factory = new TestFactory();
        // A check that prints much, and at the end where its evidence is; one that prints nothing.
        var prints = TestShell.Of("for i in $(seq 1 200); do echo \"line $i of a long build log\"; done; echo \"evidence: Evidence/round-7\"",
            "powershell -NoProfile -Command \"1..200 | ForEach-Object { 'line ' + $_ + ' of a long build log' }; 'evidence: Evidence/round-7'\"");
        if (!passes) prints += " && exit 1";
        factory.Workflow("evidence", [Gates("unity", null, ("build", prints), ("quiet", "exit 0")), Agent("review", "Review by the evidence.")],
            ["start.next -> unity", "unity.pass -> review", "unity.fail -> review", "review.next -> end"]);
        factory.Alta.Answer = _ => Result("next");
        var run = await factory.Start("evidence");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        using var output = JsonDocument.Parse(run.Blocks.Single(b => b.Block == "unity").Output!);
        var checks = output.RootElement.GetProperty("checks").EnumerateArray().ToArray();
        var kept = checks[0].GetProperty("output").GetString()!;
        Assert.EndsWith("evidence: Evidence/round-7", kept);
        if (passes)
        {
            Assert.StartsWith("…line ", kept);
            Assert.InRange(kept.Length, 500, 1001);
            Assert.DoesNotContain("line 1 of", kept);
        }
        else
        {
            Assert.True(kept.Length > 1000);
            Assert.Equal(kept, output.RootElement.GetProperty("failureDetail").GetString());
        }
        Assert.False(checks[1].TryGetProperty("output", out _));
        var prompt = factory.Alta.Sent.Single().Request.Prompt;
        Assert.Equal(2, prompt.Split("evidence: Evidence/round-7", StringSplitOptions.None).Length);
        Assert.DoesNotContain("\"failureDetail\"", prompt);
    }

    [Fact]
    public async Task A_snapshot_with_new_git_objects_leaves_the_repository_and_file_attributes_alone()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        var objects = Path.Combine(factory.Project, ".git", "objects");
        var before = Directory.GetFiles(objects, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.GetAttributes);
        var input = factory.File("new.txt");
        File.WriteAllText(input, "uncommitted content");
        File.SetAttributes(input, File.GetAttributes(input) | FileAttributes.ReadOnly);

        // Creating a new blob and tree exercises cleanup of read-only loose objects on Windows.
        var snapshot = await Git.Snapshot(factory.Project, default);
        Assert.NotNull(snapshot);
        Assert.NotEqual(RepoTests.Output(factory.Project, "rev-parse", "HEAD^{tree}"), snapshot.Tree);
        Assert.True(File.GetAttributes(input).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal(before.Count, Directory.GetFiles(objects, "*", SearchOption.AllDirectories).Length);
        foreach (var (path, attributes) in before) Assert.Equal(attributes, File.GetAttributes(path));
    }

    [Fact]
    public async Task A_new_round_checks_the_new_files_without_touching_the_index()
    {
        await using var factory = new TestFactory();
        factory.Workflow("again", [Gates("gate", null, ("test", "exit 0")), Wait("review", "pass", "rework")],
            ["start.next -> gate", "gate.pass -> review", "review.rework -> gate", "review.pass -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        File.WriteAllText(factory.File(".gitignore"), "ignored.txt\n");
        File.WriteAllText(factory.File("code.txt"), "base");
        RepoTests.Commit(factory.Project, "base");
        var head = RepoTests.Output(factory.Project, "rev-parse", "HEAD");
        var run = await factory.Start("again");
        await factory.Until(run.Id, r => r.Waiting.Contains("review"), "the first review");

        File.WriteAllText(factory.File("code.txt"), "staged");
        RepoTests.Git(factory.Project, "add", "code.txt");
        var index = RepoTests.Output(factory.Project, "write-tree");
        File.WriteAllText(factory.File("code.txt"), "changed again");
        File.WriteAllText(factory.File("ignored.txt"), "ignored by Git");
        File.WriteAllText(factory.File("new.txt"), "new file");
        await factory.Core.Engine.Decide(run.Id, "review", "rework", null, by: Person);
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "review" && b.Round == 1), "the second review");

        var revisions = run.Blocks.Where(b => b.Block == "gate").Select(b =>
            JsonDocument.Parse(b.Output!).RootElement.GetProperty("revision").Deserialize<CheckedRevision>(WorkflowDefinition.Json)!).ToArray();
        Assert.Equal(2, revisions.Length);
        Assert.Equal(new CheckedRevision(head, RepoTests.Output(factory.Project, "rev-parse", "HEAD^{tree}")), revisions[0]);
        Assert.Equal(head, revisions[1].Head);
        Assert.Equal(index, RepoTests.Output(factory.Project, "write-tree"));
        Assert.NotEqual(index, revisions[1].Tree);
        RepoTests.Commit(factory.Project, "publish");
        Assert.Equal(RepoTests.Output(factory.Project, "rev-parse", "HEAD^{tree}"), revisions[1].Tree);
    }

    [Fact]
    public async Task A_command_that_changes_the_checked_files_cannot_leave_a_green_gate()
    {
        await using var factory = new TestFactory();
        factory.Workflow("writes", [Gates("gate", null, ("test", "echo changed >> code.txt"))],
            ["start.next -> gate", "gate.pass -> end", "gate.fail -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        var run = await factory.Start("writes");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the gate ends");
        var gate = Assert.Single(run.Blocks);
        Assert.Equal("fail", gate.Port);
        Assert.Contains("\"changed\":true", gate.Output);
        Assert.Contains(".gitignore", gate.Output);
        Assert.Contains("formatters before", gate.Output);
        var again = await factory.Start("writes");
        again = await factory.Until(again.Id, r => r.Status == RunStatus.Finished, "the check writes again");
        Assert.Equal("fail", Assert.Single(again.Blocks).Port);
    }

    // Git runs clean filters through its own shell on every platform. Only the new file triggers this filter.
    private static void BreakSnapshot(TestFactory factory, bool timeout)
    {
        RepoTests.Git(factory.Project, "config", "filter.probe.required", "true");
        RepoTests.Git(factory.Project, "config", "filter.probe.clean", timeout ? "sleep 10; cat" : "exit 1");
        File.WriteAllText(factory.File(".gitattributes"), "probe.txt filter=probe\n");
        File.WriteAllText(factory.File("probe.txt"), "new");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unreadable_snapshot_takes_fail_without_running_unverified_commands(bool timeout)
    {
        await using var factory = new TestFactory();
        factory.Workflow("snapshot", [new { id = "gate", type = "checks", timeout = "2", runAll = true,
            checks = new[] { new { name = "first", command = "echo ran > first.txt" },
                new { name = "next", command = "echo ran > next.txt" } } }],
            ["start.next -> gate", "gate.pass -> end", "gate.fail -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        BreakSnapshot(factory, timeout);
        var run = await factory.Start("snapshot");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "snapshot failed");
        var gate = Assert.Single(run.Blocks);
        Assert.Equal("fail", gate.Port);
        Assert.Contains(timeout ? "Git snapshot timed out" : "Git snapshot failed", gate.Output);
        Assert.DoesNotContain("\"revision\"", gate.Output);
        Assert.False(File.Exists(factory.File("first.txt")));
        Assert.False(File.Exists(factory.File("next.txt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retry_keeps_the_failure_until_a_snapshot_can_be_verified(bool timeout)
    {
        await using var factory = new TestFactory();
        factory.Workflow("retry", [new { id = "gate", type = "checks", timeout = "2",
            checks = new[] { new { name = "first", command = TestShell.Exists("first.txt") },
                new { name = "second", command = TestShell.Exists("second.txt") } } }],
            ["start.next -> gate", "gate.pass -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        File.WriteAllText(factory.File("first.txt"), "yes");
        RepoTests.Commit(factory.Project, "base");
        var run = await factory.Start("retry");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the second check fails");
        Assert.Contains("\"failed\":\"second\"", Assert.Single(run.Blocks).Output);
        BreakSnapshot(factory, timeout);
        var error = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Retry(run.Id, "gate"));
        Assert.Contains(timeout ? "Git snapshot timed out" : "Git snapshot failed", error.Text.En);
        Assert.Equal(RunStatus.Blocked, (await factory.Core.Engine.Get(run.Id, true)).Status);
        File.Delete(factory.File("probe.txt"));
        File.Move(factory.File("first.txt"), factory.File("second.txt"));
        await factory.Core.Engine.Retry(run.Id, "gate");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the old success is not reused");
        Assert.Contains("\"failed\":\"first\"", Assert.Single(run.Blocks).Output);
    }

    [Fact]
    public async Task A_failed_snapshot_after_the_command_warns_about_side_effects()
    {
        await using var factory = new TestFactory();
        factory.Workflow("post", [Gates("gate", null, ("write", "echo new > probe.txt"))],
            ["start.next -> gate", "gate.pass -> end", "gate.fail -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        BreakSnapshot(factory, false);
        File.Delete(factory.File("probe.txt"));
        var run = await factory.Start("post");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "snapshot failed after writing");
        var gate = Assert.Single(run.Blocks);
        Assert.Equal("fail", gate.Port);
        Assert.Contains("command already ran", gate.Output);
        Assert.DoesNotContain("\"revision\"", gate.Output);
        Assert.True(File.Exists(factory.File("probe.txt")));
    }

    [Fact]
    public async Task Cancelling_during_the_first_snapshot_does_not_record_a_failed_check()
    {
        await using var factory = new TestFactory();
        factory.Workflow("stop", [Gates("gate", null, ("first", "echo ran > first.txt"))],
            ["start.next -> gate", "gate.pass -> end", "gate.fail -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        BreakSnapshot(factory, true);
        RepoTests.Git(factory.Project, "config", "filter.probe.clean", "echo started > marker.txt; sleep 20; cat");
        var run = await factory.Start("stop");
        await factory.Until(() => File.Exists(factory.File("marker.txt")), "Git started the filter");
        await factory.Core.Engine.Cancel(run.Id).WaitAsync(TimeSpan.FromSeconds(8));
        var cancelled = await factory.Core.Engine.Get(run.Id, true);
        Assert.Equal(RunStatus.Cancelled, cancelled.Status);
        Assert.Null(Assert.Single(cancelled.Blocks).Output);
        Assert.False(File.Exists(factory.File("first.txt")));
    }

    [Fact]
    public async Task Cancelling_a_run_interrupts_a_slow_retry_snapshot()
    {
        await using var factory = new TestFactory();
        factory.Workflow("stop", [Gates("gate", null, ("first", "exit 0"), ("second", "exit 1")), Wait("parallel", "ok")],
            ["start.next -> gate", "gate.pass -> end", "start.next -> parallel", "parallel.ok -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        var run = await factory.Start("stop");
        await factory.Until(run.Id, r => r.Waiting.Contains("parallel") && r.Blocks.Any(b => b.Status == BlockStatus.Failed), "the second check fails");
        BreakSnapshot(factory, true);
        RepoTests.Git(factory.Project, "config", "filter.probe.clean", "echo started > marker.txt; sleep 20; cat");
        var retry = factory.Core.Engine.Retry(run.Id, "gate");
        await factory.Until(() => File.Exists(factory.File("marker.txt")), "Git started the filter");
        await factory.Core.Engine.Decide(run.Id, "parallel", "ok", null, by: Person).WaitAsync(TimeSpan.FromSeconds(5));
        var duplicate = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Retry(run.Id, "gate", fromStart: true));
        Assert.Contains("already checking", duplicate.Message);
        await factory.Core.Engine.Cancel(run.Id).WaitAsync(TimeSpan.FromSeconds(8));
        var cancelled = await Assert.ThrowsAsync<FactoryException>(() => retry.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("cancelled", cancelled.Message);
        Assert.Equal(RunStatus.Cancelled, (await factory.Core.Engine.Get(run.Id, true)).Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retry_after_an_edit_does_not_reuse_the_first_checks_old_success(bool git)
    {
        await using var factory = new TestFactory();
        factory.Workflow("retry", [Gates("gate", null, ("first", TestShell.Exists("first.txt")), ("second", TestShell.Exists("second.txt")))],
            ["start.next -> gate", "gate.pass -> end"]);
        File.WriteAllText(factory.File("first.txt"), "yes");
        if (git)
        {
            RepoTests.Git(factory.Project, "init", "--quiet");
            RepoTests.Commit(factory.Project, "base");
        }
        var run = await factory.Start("retry");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the second check fails");
        Assert.Contains("\"failed\":\"second\"", Assert.Single(run.Blocks).Output);
        File.Move(factory.File("first.txt"), factory.File("second.txt"));
        await factory.Core.Engine.Retry(run.Id, "gate");
        run = await factory.Until(run.Id, r => r.Status != RunStatus.Running, "the first check runs again");
        Assert.Equal(RunStatus.Blocked, run.Status);
        Assert.Contains("\"failed\":\"first\"", Assert.Single(run.Blocks).Output);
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
        var child = definition.ResolvedFlows!["gates"].Definition;
        Assert.True(definition.RunsChecks);
        Assert.Equal(("build", "make", (string?)null), Assert.Single(Briefing.ChecksOf(child)));
        // Previously stored flat graphs still describe the concrete checks and the failure return in a prompt.
        var legacy = new WorkflowDefinition
        {
            Version = 3, RunsChecks = true,
            Blocks = [definition.Block("implement"), child.Block("checks") with { Id = "gates.checks" }, child.Block("fix") with { Id = "gates.fix" }],
            Connections = [new("gates.checks", "fail", "gates.fix")]
        };
        Assert.Contains("This workflow runs the checks of the work itself: build (`make`).", Briefing.Of(legacy, "feature", "run-1", "implement", 0, "en"));
        Assert.EndsWith("If a check fails, you come back with its output.", Briefing.Of(legacy, "feature", "run-1", "gates.fix", 0, "en"));
        // Use a local failing command, then let the fake child agent fix its fixture.
        // The root hears the policy without the child's private command list.
        factory.Workflow("gates",
            [Agent("fix", "Fix."), Gates("checks", null, ("private-build", TestShell.Exists("ready"))), new { id = "pass", type = "exit" }],
            ["start.next -> checks", "checks.fail -> fix", "fix.next -> checks", "checks.pass -> pass"]);
        factory.Alta.Answer = r =>
        {
            if (r.Title.Contains(" · fix · ", StringComparison.Ordinal)) File.WriteAllText(factory.File("ready"), "fixture");
            return Result("next");
        };
        var started = await factory.Start("feature");
        await factory.Until(started.Id, r => r.Status == RunStatus.Finished, "the child fixes its failed gate and returns");
        var parentPrompt = Assert.Single(factory.Alta.Sent, s => s.Request.Title.Contains(" · implement · ", StringComparison.Ordinal)).Request.Prompt;
        var childPrompt = Assert.Single(factory.Alta.Sent, s => s.Request.Title.Contains(" · fix · ", StringComparison.Ordinal)).Request.Prompt;
        Assert.Contains("This workflow runs the checks of the work itself", parentPrompt);
        Assert.DoesNotContain("private-build", parentPrompt);
        Assert.Contains("This workflow runs the checks of the work itself: private-build", childPrompt);
        Assert.Contains("If a check fails, you come back with its output.", childPrompt);
        // Around a subflow that says it runs the checks, a workflow that does not say so tells no agent.
        factory.Workflow("gates-said", new { runsChecks = true }, [Gates("checks", null, ("build", "make")), new { id = "pass", type = "exit" }],
            ["start.next -> checks", "checks.pass -> pass"]);
        factory.Workflow("quiet", [Agent("implement", "Implement."), new { id = "gates", type = "flow", flow = "gates-said", ports = new[] { "pass" } }],
            ["start.next -> implement", "implement.next -> gates", "gates.pass -> end"]);
        Assert.DoesNotContain("checks", Briefing.Of(factory.Load("quiet"), "quiet", "run-1", "implement", 0, "en"));
    }
}
