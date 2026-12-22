using System.Text.Json;
using Factory.Contracts;
using Factory.Service;

namespace Factory.Tests;

// The merge block: it waits for the checks of the pull request and merges exactly the approved commit, with gh
// answered here instead of by GitHub.
public class MergeTests
{
    internal sealed class Gh
    {
        public readonly List<string> Calls = [];
        public readonly Queue<CliResult> Checks = new();
        public CliResult Merge = new(0, "", "");
        public CliResult List = new(1, "[]", "");
        public CliResult View = new(0, """{"state":"MERGED","mergeCommit":{"oid":"m3rg3"},"headRefName":"factory/run-1"}""", "");
        public int Waits;

        public Task<CliResult> Run(string[] arguments)
        {
            var line = string.Join(" ", arguments);
            Calls.Add(line);
            return Task.FromResult(arguments switch
            {
                ["pr", "checks", _, "--watch", ..] => Checks.Count > 0 ? Checks.Dequeue() : new CliResult(0, "", ""),
                ["pr", "checks", _, "--json", ..] => List,
                ["pr", "merge", ..] => Merge,
                ["pr", "view", ..] => View,
                _ => new CliResult(0, "", ""),
            });
        }

        public Task Wait(TimeSpan _) { Waits++; return Task.CompletedTask; }
    }

    private static readonly CliResult NoChecks = new(1, "", "no checks reported on the 'factory/run-1' branch");

    private static async Task<(string Port, JsonElement Output)> Land(Gh gh, string? head = "abc123", string method = "merge", bool deleteBranch = true, TimeSpan? grace = null)
    {
        var (port, output) = await MergeModule.Land("42", head, method, deleteBranch, gh.Run, gh.Wait, grace);
        return (port, JsonSerializer.SerializeToElement(output, output.GetType(), WorkflowDefinition.Json));
    }

    [Fact]
    public async Task Green_checks_merge_exactly_the_approved_commit_and_delete_the_branch_on_GitHub()
    {
        var gh = new Gh();
        var (port, output) = await Land(gh);

        Assert.Equal("merged", port);
        Assert.Equal(["pr checks 42 --watch --fail-fast", "pr merge 42 --merge --match-head-commit abc123", "pr view 42 --json state,mergeCommit,headRefName",
            "api -X DELETE repos/{owner}/{repo}/git/refs/heads/factory/run-1"], gh.Calls);
        Assert.Equal("m3rg3", output.GetProperty("mergeCommit").GetString());
        Assert.Equal("passed", output.GetProperty("checks").GetString());
        Assert.True(output.GetProperty("branchDeleted").GetBoolean());
    }

    [Fact]
    public async Task Only_a_commit_of_the_checked_files_can_reach_GitHub()
    {
        await using var factory = new TestFactory();
        factory.Workflow("checked", [
            new { id = "gate", type = "checks", checks = new[] { new { name = "test", command = "exit 0" } } },
            TestFactory.Wait("approval", "ok"), new { id = "merge", type = "merge", pullRequest = "42", head = "unused" }],
            ["start.next -> gate", "gate.pass -> approval", "approval.ok -> merge", "merge.merged -> end"]);
        var definition = factory.Load("checked");
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        File.WriteAllText(factory.File("new.txt"), "reviewed");
        var run = await factory.Start("checked");
        run = await factory.Until(run.Id, r => r.Waiting.Contains("approval"), "the decision");
        var gate = run.Blocks.Single(b => b.Block == "gate");
        var merge = new BlockExecution(run.Id, "merge", 0);
        List<BlockRow> history = [new() { BlockId = gate.Block, Status = gate.Status, Port = gate.Port, Output = gate.Output },
            new() { BlockId = merge.BlockId }];
        RepoTests.Commit(factory.Project, "publish");
        var head = RepoTests.Output(factory.Project, "rev-parse", "HEAD");
        var proof = await MergeModule.Verify(factory.Project, head, definition, merge, history, default);
        Assert.True(proof!.Matches);
        var gh = new Gh();
        var (port, result) = await MergeModule.Land("42", head, "merge", false, gh.Run, gh.Wait, verification: proof);
        Assert.Equal("merged", port);
        Assert.Equal(proof, Assert.IsType<MergeModule.Merged>(result).Verification);

        File.AppendAllText(factory.File("new.txt"), "not checked");
        RepoTests.Commit(factory.Project, "late change");
        var other = RepoTests.Output(factory.Project, "rev-parse", "HEAD");
        foreach (var target in new[] { other, null, "HEAD" })
        {
            gh = new Gh();
            var drift = await MergeModule.Verify(factory.Project, target, definition, merge, history, default);
            var (failed, _) = await MergeModule.Land("42", target, "merge", false, gh.Run, gh.Wait, verification: drift);
            Assert.Equal("checks-failed", failed);
            Assert.Empty(gh.Calls);
        }
        history.Add(new BlockRow { BlockId = "gate", Round = 1, Status = BlockStatus.Running });
        var pending = await MergeModule.Verify(factory.Project, head, definition, merge, history, default);
        Assert.False(pending!.Matches);
        gh = new Gh();
        var (_, waiting) = await MergeModule.Land("42", head, "merge", false, gh.Run, gh.Wait, verification: pending);
        Assert.DoesNotContain("Older Factory", Assert.IsType<MergeModule.ChecksFailed>(waiting).Summary);
        history[^1].Status = BlockStatus.Done;
        history[^1].Port = "fail";
        history[^1].Output = """{"summary":"Git snapshot failed."}""";
        var snapshotFailure = await MergeModule.Verify(factory.Project, head, definition, merge, history, default);
        var (_, refused) = await MergeModule.Land("42", head, "merge", false, gh.Run, gh.Wait, verification: snapshotFailure);
        Assert.DoesNotContain("Older Factory", Assert.IsType<MergeModule.ChecksFailed>(refused).Summary);
        Assert.Empty(gh.Calls);
        var otherRepo = definition with { Blocks = definition.Blocks.Select(b => b.Id == "merge" ? b with { Repo = "svc" } : b).ToArray() };
        Assert.Null(await MergeModule.Verify(factory.Project, head, otherRepo, merge, history, default));
    }

    // Rounds whose causes go round, however they came to be, end the path where it meets a round it has.
    [Fact]
    public async Task The_path_of_a_merge_ends_where_the_causes_of_its_rounds_go_round()
    {
        await using var factory = new TestFactory();
        factory.Workflow("round", [new { id = "gate", type = "checks", checks = new[] { new { name = "test", command = "exit 0" } } }, TestFactory.Wait("owner", "ok"),
                TestFactory.Command("x", "exit 0"), new { id = "merge", type = "merge", pullRequest = "42", head = "unused" }],
            ["start.next -> gate", "gate.pass -> owner", "owner.ok -> x", "x.pass -> merge", "merge.merged -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        string Led(string block, string port) => JsonSerializer.Serialize(new BlockCause(block, port, 0), WorkflowDefinition.Json);
        List<BlockRow> history = [new() { BlockId = "gate", Status = BlockStatus.Done, Port = "pass", Output = "{}" }, new() { BlockId = "owner", Status = BlockStatus.Done, Port = "ok", Cause = Led("x", "pass") },
            new() { BlockId = "x", Status = BlockStatus.Done, Port = "pass", Cause = Led("owner", "ok") }, new() { BlockId = "merge", Cause = Led("x", "pass") }];
        // On a thread of its own: a path that went round for ever would never give the wait a task to time out.
        var head = RepoTests.Output(factory.Project, "rev-parse", "HEAD");
        var definition = factory.Load("round");
        var proof = await Task.Run(() => MergeModule.Verify(factory.Project, head, definition, new BlockExecution("run", "merge", 0), history, default)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(["owner:ok", "x:pass"], proof!.Path.Select(p => $"{p.Block}:{p.Port}"));
    }

    [Fact]
    public async Task Approval_after_upgrade_explains_why_a_v020_gate_needs_new_evidence()
    {
        await using var factory = new TestFactory();
        factory.Workflow("upgrade", [
            new { id = "gate", type = "checks", checks = new[] { new { name = "test", command = "exit 0" } } },
            new { id = "publish", type = "git", args = "rev-parse HEAD" },
            TestFactory.Wait("approval", "ok"), new { id = "merge", type = "merge", pullRequest = "42", head = "{publish.stdout}" }],
            ["start.next -> gate", "gate.pass -> publish", "publish.pass -> approval", "approval.ok -> merge",
                "merge.merged -> end", "merge.checks-failed -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        var run = await factory.Start("upgrade");
        await factory.Until(run.Id, r => r.Waiting.Contains("approval"), "waiting for approval");
        await using (var db = factory.Core.Store.Open())
        {
            // v0.2.0 recorded the passing command but not the Git revision.
            var gate = db.Blocks.Single(b => b.RunId == run.Id && b.BlockId == "gate");
            gate.Output = """{"summary":"1 of 1 checks passed.","checks":[{"name":"test","status":"pass"}]}""";
            await db.SaveChangesAsync();
        }
        await factory.Restart();
        await factory.Core.Engine.Decide(run.Id, "approval", "ok", null, by: TestFactory.Person);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "merge refused");
        var merge = run.Blocks.Single(b => b.Block == "merge");
        Assert.Equal("checks-failed", merge.Port);
        var failure = JsonSerializer.Deserialize<MergeModule.ChecksFailed>(merge.Output!, WorkflowDefinition.Json)!;
        Assert.Contains("Gate 'gate' has no Git evidence", failure.Summary);
        Assert.Contains("Run the gate again", failure.Summary);
    }

    [Fact]
    public async Task A_late_edit_after_review_routes_the_approved_head_to_checks_failed_with_its_history()
    {
        await using var factory = new TestFactory();
        factory.Workflow("late", [
            new { id = "gate", type = "checks", checks = new[] { new { name = "test", command = "exit 0" } } },
            TestFactory.Wait("review", "pass", "rework"),
            new { id = "publish", type = "git", args = "rev-parse HEAD" },
            TestFactory.Wait("approval", "ok"),
            new { id = "merge", type = "merge", pullRequest = "42", head = "{publish.stdout}" }],
            ["start.next -> gate", "gate.pass -> review", "review.rework -> gate", "review.pass -> publish",
                "publish.pass -> approval", "approval.ok -> merge", "merge.merged -> end", "merge.checks-failed -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet");
        RepoTests.Commit(factory.Project, "base");
        var run = await factory.Start("late");
        await factory.Until(run.Id, r => r.Waiting.Contains("review"), "the first review");
        File.WriteAllText(factory.File("code.txt"), "rework");
        await factory.Core.Engine.Decide(run.Id, "review", "rework", null, by: TestFactory.Person);
        await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "review" && b.Round == 1), "the second review");
        File.AppendAllText(factory.File("code.txt"), "late edit");
        RepoTests.Commit(factory.Project, "publish");
        var head = RepoTests.Output(factory.Project, "rev-parse", "HEAD");
        await factory.Core.Engine.Decide(run.Id, "review", "pass", null, by: TestFactory.Person);
        await factory.Until(run.Id, r => r.Waiting.Contains("approval"), "approval");
        await factory.Core.Engine.Decide(run.Id, "approval", "ok", null, by: TestFactory.Person);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the merge is prevented");
        var merge = run.Blocks.Single(b => b.Block == "merge");
        Assert.Equal("checks-failed", merge.Port);
        var proof = JsonSerializer.Deserialize<MergeModule.ChecksFailed>(merge.Output!, WorkflowDefinition.Json)!.Verification!;
        Assert.False(proof.Matches);
        Assert.Equal(head, proof.Head);
        Assert.Equal(1, Assert.Single(proof.Gates).Round);
        Assert.Equal(["gate:1:pass", "review:1:pass", "publish:0:pass", "approval:0:ok"],
            proof.Path.Select(p => $"{p.Block}:{p.Round}:{p.Port}"));
        var report = await factory.Core.Engine.Report(run.Id);
        Assert.Contains(report.Sections.SelectMany(s => s.Lines), line => line.Contains(head));
    }

    [Fact]
    public async Task Squash_without_a_head_and_keeping_the_branch_is_what_the_block_says()
    {
        var gh = new Gh();
        var (port, output) = await Land(gh, head: null, method: "squash", deleteBranch: false);

        Assert.Equal("merged", port);
        Assert.Contains("pr merge 42 --squash", gh.Calls);
        Assert.DoesNotContain(gh.Calls, c => c.StartsWith("api", StringComparison.Ordinal));
        Assert.False(output.GetProperty("branchDeleted").GetBoolean());
    }

    [Fact]
    public async Task Checks_that_GitHub_has_not_made_yet_are_looked_for_again()
    {
        var gh = new Gh();
        gh.Checks.Enqueue(NoChecks);
        gh.Checks.Enqueue(NoChecks);
        var (port, output) = await Land(gh);

        Assert.Equal("merged", port);
        Assert.Equal(2, gh.Waits);
        Assert.Equal(3, gh.Calls.Count(c => c.Contains("--watch")));
        Assert.Equal("passed", output.GetProperty("checks").GetString());
    }

    [Fact]
    public async Task A_pull_request_that_gets_no_checks_merges_once_the_wait_for_them_is_over()
    {
        var gh = new Gh();
        for (var i = 0; i < 20; i++) gh.Checks.Enqueue(NoChecks);
        var (port, output) = await Land(gh, grace: TimeSpan.FromSeconds(30));

        Assert.Equal("merged", port);
        Assert.Equal(2, gh.Waits);
        Assert.Equal("none", output.GetProperty("checks").GetString());
    }

    [Fact]
    public async Task Red_checks_name_what_failed_and_merge_nothing()
    {
        var gh = new Gh();
        gh.Checks.Enqueue(new CliResult(1, "", "some checks failed"));
        gh.List = new CliResult(1, """[{"name":"build","bucket":"fail","state":"FAILURE","link":"https://ci/1"},{"name":"lint","bucket":"pass","state":"SUCCESS","link":"https://ci/2"},{"name":"tests","bucket":"cancel","state":"CANCELLED","link":"https://ci/3"}]""", "");
        var (port, output) = await Land(gh);

        Assert.Equal("checks-failed", port);
        Assert.DoesNotContain(gh.Calls, c => c.StartsWith("pr merge", StringComparison.Ordinal));
        Assert.Equal(["build", "tests"], output.GetProperty("failed").EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.Equal("https://ci/1", output.GetProperty("failed")[0].GetProperty("link").GetString());
        Assert.Equal("2 checks failed: build, tests", output.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task Checks_past_the_time_limit_count_as_failed()
    {
        var gh = new Gh();
        gh.Checks.Enqueue(new CliResult(Cli.TimedOut, "", "Ended after 01:00:00: the time limit of the block."));
        var (port, output) = await Land(gh);

        Assert.Equal("checks-failed", port);
        Assert.Contains("time limit", output.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task A_merge_GitHub_refuses_says_why()
    {
        var gh = new Gh { Merge = new CliResult(1, "", "GraphQL: Head branch was modified. Review and try the merge again. (mergePullRequest)") };
        var (port, output) = await Land(gh);

        Assert.Equal("refused", port);
        Assert.Contains("Head branch was modified", output.GetProperty("reason").GetString());
        Assert.DoesNotContain(gh.Calls, c => c.StartsWith("pr view", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(Cli.TimedOut, "The call timed out.")]
    [InlineData(1, "Post https://api.github.com/graphql: connection reset by peer")]
    [InlineData(1, "GraphQL: internal server error (mergePullRequest)")]
    public async Task An_uncertain_merge_does_not_take_the_refused_port(int exit, string error)
    {
        var gh = new Gh { Merge = new CliResult(exit, "", error) };
        await Assert.ThrowsAsync<InterruptedException>(() => Land(gh));
        Assert.Single(gh.Calls, c => c.StartsWith("pr merge", StringComparison.Ordinal));
        Assert.DoesNotContain(gh.Calls, c => c.StartsWith("pr view", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_zero_exit_that_only_queues_a_merge_does_not_finish_or_delete_the_branch()
    {
        var gh = new Gh { View = new(0, """{"state":"OPEN","mergeCommit":null,"headRefName":"factory/run-1"}""", "") };
        await Assert.ThrowsAsync<InterruptedException>(() => Land(gh));
        Assert.Single(gh.Calls, c => c.StartsWith("pr merge", StringComparison.Ordinal));
        Assert.Single(gh.Calls, c => c.StartsWith("pr view", StringComparison.Ordinal));
        Assert.DoesNotContain(gh.Calls, c => c.StartsWith("api -X DELETE", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("round")]
    [InlineData("retry")]
    [InlineData("continue")]
    [InlineData("restart")]
    public async Task A_documented_conflict_allows_a_new_merge_of_the_same_pr(string transition)
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "fixture only");
        var land = new { id = "land", type = "merge", pullRequest = "42", deleteBranch = false };
        var edges = transition == "retry"
            ? new[] { "start.next -> land", "land.merged -> end" }
            : ["start.next -> land", "land.merged -> end", "land.refused -> fix", "fix.go -> land"];
        object[] blocks = transition == "retry" ? [land] : [land, TestFactory.Wait("fix", "go")];
        factory.Workflow("landing", new { worktree = true, keepWorktree = true }, blocks, edges);
        var calls = 0;
        var engine = factory.Core.Engine;
        factory.Core.Runner.MergeCli = (_, args) => Task.FromResult(args is ["pr", "merge", ..] && Interlocked.Increment(ref calls) == 1
            ? new CliResult(1, "", "X Pull request acme/shop#42 is not mergeable: the merge commit cannot be cleanly created.\nTo have the pull request merged after all the requirements have been met, add the `--auto` flag.")
            : new CliResult(0, """{"state":"MERGED"}""", ""));
        var run = await factory.Start("landing");
        run = await factory.Until(run.Id, r => transition == "retry" ? r.Status == RunStatus.Blocked : r.Waiting.Contains("fix"),
            "the first merge is definitively refused");
        Assert.Equal(1, calls);
        switch (transition)
        {
            case "round":
                await engine.Decide(run.Id, "fix", "go", null, by: new("canvas"));
                break;
            case "retry":
                await engine.Retry(run.Id, "land");
                break;
            case "continue":
                var workflow = factory.Request("landing").Workflow;
                var folder = WorkflowFiles.FolderOf(factory.Project, "landing");
                var target = factory.Load("landing");
                var preview = await engine.ContinuePreview(run.Id, workflow, folder, target, [], by: new("canvas"), fresh: true);
                Assert.DoesNotContain(preview.Done, effect => effect.Type == "merge");
                run = await engine.Continue(new(run.Id, workflow, "After the fix", preview.Confirmation, AllowEffects: true, Origin: new("canvas"), Fresh: true), target, folder, "alta-1");
                break;
            case "restart":
                run = await engine.Restart(run.Id, factory.Load("landing"), factory.Request("landing") with { RestartOf = run.Id }, "alta-1");
                break;
        }
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the admitted replacement merge finishes");
        Assert.Equal("merged", run.Blocks.Last(b => b.Block == "land").Port);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Parallel_blocks_cannot_repeat_an_admitted_merge_using_another_spelling_of_the_pr()
    {
        await using var factory = new TestFactory();
        factory.Workflow("landing",
            [new { id = "first", type = "merge", pullRequest = "42", deleteBranch = false },
             new { id = "second", type = "merge", pullRequest = "https://github.com/acme/shop/pull/42", deleteBranch = false }],
            ["start.next -> first", "start.next -> second", "first.merged -> end", "second.merged -> end"]);
        var checkedBoth = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkedCount = 0;
        var mergeCount = 0;
        factory.Core.Runner.MergeCli = async (_, args) =>
        {
            if (args is ["pr", "checks", ..])
            {
                if (Interlocked.Increment(ref checkedCount) == 2) checkedBoth.TrySetResult();
                await checkedBoth.Task.WaitAsync(TimeSpan.FromSeconds(15));
            }
            if (args is ["pr", "merge", ..]) Interlocked.Increment(ref mergeCount);
            return new CliResult(0, """{"state":"MERGED"}""", "");
        };
        var run = await factory.Start("landing");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Port == "merged") && r.Blocks.Any(b => b.Status == BlockStatus.Failed),
            "one merge finished and its sibling stopped for review");
        Assert.Equal(2, checkedCount);
        Assert.Equal(1, mergeCount);
        Assert.Single(run.Blocks, b => b.Port == "merged");
    }

    [Fact]
    public async Task A_merge_block_names_its_pull_request_and_its_method_and_connects_merged()
    {
        await using var factory = new TestFactory();
        factory.Workflow("ok", [new { id = "land", type = "merge", pullRequest = "{number}", head = "abc123", method = "squash", timeout = "00:30:00" }],
            ["start.next -> land", "land.merged -> end"]);
        factory.Workflow("bad", [new { id = "land", type = "merge", method = "fast-forward" }], ["start.next -> land", "land.merged -> end"]);
        factory.Workflow("open", [new { id = "land", type = "merge", pullRequest = "{number}" }], ["start.next -> land"]);
        string[] Faults(string name) => WorkflowFiles.Read(WorkflowFiles.Folder("projects/test/" + name, factory.Project), null).Errors.Select(e => e.En).ToArray();

        Assert.Empty(Faults("ok"));
        Assert.Equal(["land: name the pull request, such as {publish.pullRequest} or {number}.", "land: 'method' is merge, squash or rebase."], Faults("bad"));
        // Only merged must lead somewhere: checks that fail and a refused merge stop the run with the reason.
        Assert.Equal(["land.merged: connect the port."], Faults("open"));
    }

    [Fact]
    public async Task A_run_without_a_pull_request_fails_the_block_before_gh_is_called()
    {
        await using var factory = new TestFactory();
        factory.Workflow("land", [new { id = "land", type = "merge", pullRequest = "{number}" }], ["start.next -> land", "land.merged -> end"]);
        var run = await factory.Start("land");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "land" && b.Status == BlockStatus.Failed), "the merge block fails");

        Assert.Contains("no value for {number}", run.Blocks.Single(b => b.Block == "land").Reason!.En);
    }

    [Fact]
    public async Task A_merge_block_with_a_repository_works_in_the_worktree_of_that_repository()
    {
        await using var factory = new TestFactory();
        var svc = RepoTests.Repo(factory, "svc");
        factory.Workflow("land", new { repos = new object[] { new { name = "svc" } } },
            [new { id = "land", type = "merge", repo = "svc", pullRequest = "{number}", head = "{repos.svc.base}" }], ["start.next -> land", "land.merged -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("land"), factory.Request("land") with { Repos = new() { ["svc"] = svc } }, "alta-1");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "land" && b.Status == BlockStatus.Failed), "the merge block fails");

        // gh takes its repository from the folder it runs in: the worktree of svc is there before gh would be called.
        Assert.Contains("no value for {number}", run.Blocks.Single(b => b.Block == "land").Reason!.En);
        Assert.True(Directory.Exists(run.Repos!.Single().Worktree));
        Assert.Equal("factory/" + run.Id, RepoTests.Output(run.Repos!.Single().Worktree!, "rev-parse", "--abbrev-ref", "HEAD"));
    }
}
