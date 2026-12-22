using System.Collections.Concurrent;
using System.Text.Json;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class InvocationMergeTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Only_reachable_paths_are_required_but_missing_selected_and_live_parallel_checks_still_block(bool missingSelected, bool openParallel)
    {
        await using var factory = new TestFactory();
        var (head, tree) = InitGit(factory);
        var quick = Check("quick");
        var graph = new WorkflowDefinition
        {
            Version = 4,
            Blocks = [new BlockDefinition { Id = "choose", Type = "wait" }, quick, Check("full"), Check("smoke"),
                new BlockDefinition { Id = "full-call", Type = "flow" }, new BlockDefinition { Id = "land", Type = "merge" },
                new BlockDefinition { Id = "parallel", Type = "command" }, Check("parallel-check")],
            Connections = [new("start", "next", "choose"), new("choose", "quick", "quick"), new("quick", "pass", "land"),
                new("choose", "full", "full"), new("full", "pass", "full-call"), new("full-call", "done", "land"),
                new("land", "merged", "smoke"), new("parallel", "pass", "parallel-check")],
            ResolvedFlows = new()
            {
                ["full-call"] = new("optional", new WorkflowDefinition { Version = 4,
                    Blocks = [Check("optional-check")], Connections = [new("start", "next", "optional-check")] })
            }
        };
        var execution = new BlockExecution("run", "land", 0) { BookmarkId = "merge-bookmark" };
        List<BlockRow> rows =
        [
            new() { Id = 1, BlockId = "choose", Status = BlockStatus.Done, Port = "quick" },
            new() { Id = 3, BlockId = "land", BookmarkId = execution.BookmarkId, Cause = """{"block":"quick","port":"pass","round":0}""" }
        ];
        if (!missingSelected) rows.Add(new BlockRow { Id = 2, BlockId = "quick", Status = BlockStatus.Done, Port = "pass",
            Output = JsonSerializer.Serialize(new { checks = new[] { new { name = "test", status = "pass" } }, revision = new CheckedRevision(head, tree) }, WorkflowDefinition.Json) });
        if (openParallel) rows.Add(new BlockRow { Id = 4, BlockId = "parallel" });
        var proof = await MergeModule.VerifyInvocations(factory.Project, head, graph, execution, rows, [], default);
        Assert.NotNull(proof);
        var expected = openParallel ? new[] { "quick", "parallel-check" } : ["quick"];
        Assert.Equal(expected, proof.Gates.Select(g => g.Block));
        Assert.Equal(!missingSelected && !openParallel, proof.Matches);

        static BlockDefinition Check(string id) => new() { Id = id, Type = "checks", Checks = [new CheckDefinition { Name = "test", Command = "exit 0" }] };
    }

    [Theory]
    [InlineData("interrupted")]
    [InlineData("exit-zero")]
    [InlineData("merged")]
    [InlineData("refused")]
    public async Task Recovery_with_an_intent_never_rechecks_stale_gates_or_calls_gh_again(string journal)
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [new { id = "done", type = "exit" }], ["start.next -> done"]);
        factory.Workflow("outer", new { inputs = new[] { new { name = "head", required = true } } },
            [Gate("gate"), Call("prepare", "leaf", "done"), new { id = "land", type = "merge", pullRequest = "42", head = "{input.head}" },
                Wait("rework", "again"), Wait("repair", "again")],
            ["start.next -> gate", "gate.pass -> prepare", "prepare.done -> land", "land.merged -> end",
                "land.checks-failed -> rework", "land.error -> rework", "rework.again -> gate", "land.refused -> repair", "repair.again -> gate"]);
        var (head, _) = InitGit(factory);
        var drop = new DropMerge(factory.Core.Runner);
        factory.Core.Engine.Runner = drop;
        var run = await factory.Core.Engine.Start(factory.Load("outer"),
            factory.Request("outer") with { Inputs = new() { ["head"] = head } }, "alta-1");
        var blockedDispatch = await drop.Merge.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await using (var db = factory.Core.Store.Open())
        {
            // The service died before committing the block. The merge alone may have exited zero without
            // landing, so distinguish it from a journaled observation of the merged PR.
            var result = journal == "refused"
                ? new CliResult(1, "", "GraphQL: Pull Request is not mergeable (mergePullRequest)")
                : new CliResult(0, "", "");
            db.Calls.Add(new CallRow
            {
                RunId = run.Id, Key = $"{blockedDispatch.Key}/1", Name = "cli.run",
                Argument = JsonSerializer.Serialize<string[]>(["gh", "pr", "merge", "42", "--merge", "--match-head-commit", head]),
                Result = journal == "interrupted" ? null : JsonSerializer.Serialize(result, WorkflowDefinition.Json),
                EndedAt = journal == "interrupted" ? null : DateTime.UtcNow
            });
            if (journal == "merged")
                db.Calls.Add(new CallRow
                {
                    RunId = run.Id, Key = $"{blockedDispatch.Key}/2", Name = "cli.run",
                    Argument = JsonSerializer.Serialize<string[]>(["gh", "pr", "view", "42", "--json", "state,mergeCommit,headRefName"]),
                    Result = JsonSerializer.Serialize(new CliResult(0, """{"state":"MERGED"}""", ""), WorkflowDefinition.Json),
                    EndedAt = DateTime.UtcNow
                });
            db.Blocks.Add(new BlockRow { RunId = run.Id, BlockId = "gate", Round = 1, Status = BlockStatus.Done, Port = "fail" });
            await db.SaveChangesAsync();
        }
        var calls = new ConcurrentQueue<string[]>();
        await factory.Restart(beforeResume: core => core.Runner.MergeCli = (_, args) =>
        {
            calls.Enqueue(args);
            return Task.FromResult(new CliResult(0, "", ""));
        });
        var recovered = await factory.Until(run.Id, current => journal switch
        {
            "merged" => current.Status == RunStatus.Finished,
            "refused" => current.Blocks.Any(b => b.Block == "repair" && b.Status == BlockStatus.Waiting),
            _ => current.Status == RunStatus.Blocked
        }, "journal reviewed");
        Assert.Equal(journal is "merged" or "refused" ? journal : null, recovered.Blocks.Single(b => b.Block == "land").Port);
        Assert.DoesNotContain(recovered.Blocks, b => b.Block == "rework");
        Assert.Empty(calls);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task A_child_merge_uses_outer_and_parallel_gate_rounds_and_rechecks_after_remote_ci(bool redSibling, bool redOuter, bool newRoundDuringCi)
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf-a", [Gate("test"), new { id = "done", type = "exit", returns = new { passed = "pass" } }],
            ["start.next -> test", "test.pass -> done", "test.fail -> done"]);
        var inputs = new[] { new { name = "head", required = true }, new { name = "tree", required = true } };
        factory.Workflow("leaf-b", new { inputs }, [Gate("test", redSibling ? "exit 1" : "exit 0"),
                new { id = "pretend", type = "script", file = "pretend.ts" },
                new { id = "done", type = "exit", returns = new { checks = "{pretend.checks}", revision = "{pretend.revision}" } }],
            ["start.next -> test", "test.pass -> pretend", "test.fail -> pretend", "pretend.next -> done"], ("pretend.ts", """
                import * as run from 'run';
                export const result = {port: "next", output: {checks: [{name:"test",status:"pass"}], revision: {head:run.Inputs.head,tree:run.Inputs.tree,changed:false}}};
                """));
        var forward = new { head = "{input.head}", tree = "{input.tree}" };
        factory.Workflow("middle", new { inputs },
            [Call("left", "leaf-a", "done"), new { id = "right", type = "flow", flow = "leaf-b", ports = new[] { "done" }, arguments = forward },
                new { id = "land", type = "merge", join = "all", pullRequest = "42", head = "{input.head}", deleteBranch = false },
                new { id = "done", type = "exit", returns = new { landed = "{land.mergeCommit}" } },
                new { id = "refused", type = "exit", returns = new { summary = "{land.summary}" } }],
            ["start.next -> left", "start.next -> right", "left.done -> land", "right.done -> land", "land.merged -> done", "land.checks-failed -> refused"]);
        factory.Workflow("outer", new { inputs },
            [Gate("outer-test", redOuter ? "exit 1" : "exit 0"),
                new { id = "ship", type = "flow", flow = "middle", ports = new[] { "done", "refused" }, arguments = forward }],
            ["start.next -> outer-test", "outer-test.pass -> ship", "outer-test.fail -> ship", "ship.done -> end", "ship.refused -> end"]);
        var (head, tree) = InitGit(factory);
        var calls = new ConcurrentQueue<string>();
        factory.Core.Runner.MergeCli = async (execution, args) =>
        {
            calls.Enqueue(string.Join(" ", args));
            if (newRoundDuringCi && args is ["pr", "checks", ..])
            {
                await using var db = factory.Core.Store.Open();
                db.Blocks.Add(new BlockRow { RunId = execution.RunId, BlockId = "outer-test", Round = 1, Status = BlockStatus.Running });
                await db.SaveChangesAsync();
            }
            return args is ["pr", "view", ..] ? new CliResult(0, """{"state":"MERGED","mergeCommit":{"oid":"fixture-commit"}}""", "") : new CliResult(0, "", "");
        };
        var run = await factory.Core.Engine.Start(factory.Load("outer"),
            factory.Request("outer") with { Inputs = new() { ["head"] = head, ["tree"] = tree } }, "alta-1");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the scoped merge returns a public result");
        await using var journal = factory.Core.Store.Open();
        var merge = await journal.Blocks.SingleAsync(b => b.RunId == run.Id && b.BlockId == "land");
        var proof = JsonSerializer.Deserialize<MergeModule.Verification>(merge.MergeEvidence!, WorkflowDefinition.Json)!;
        Assert.Equal(tree, proof.Tree);
        Assert.Equal(["outer-test", "ship/left/test", "ship/right/test"], proof.Gates.Select(g => g.Block));
        Assert.Contains(proof.ScopedPath!, s => s.Block == "outer-test" && s.InvocationId == "");
        Assert.Contains(proof.ScopedPath!, s => s.Block == "land" && s.InvocationId == merge.InvocationId);
        Assert.DoesNotContain("verification", merge.Output);
        var output = run.Blocks.Single(b => b.Block == "ship").Output;
        Assert.DoesNotContain("ship/right/test", output);
        Assert.DoesNotContain("outer-test", output);
        Assert.DoesNotContain(tree, output);
        using var forged = JsonDocument.Parse((await journal.Blocks.SingleAsync(b => b.RunId == run.Id && b.BlockId == "right")).Output!);
        Assert.Equal(tree, forged.RootElement.GetProperty("revision").GetProperty("tree").GetString());
        Assert.Equal("pass", forged.RootElement.GetProperty("checks")[0].GetProperty("status").GetString());
        if (redSibling || redOuter || newRoundDuringCi)
        {
            Assert.False(proof.Matches);
            Assert.Equal("refused", run.Blocks.Single(b => b.Block == "ship").Port);
            Assert.DoesNotContain(calls, c => c.StartsWith("pr merge"));
            if (redSibling || redOuter)
            {
                Assert.Empty(calls);
                Assert.False(proof.Gates.Single(g => g.Block == (redOuter ? "outer-test" : "ship/right/test")).Passed);
            }
            else
            {
                Assert.Single(calls);
                Assert.Equal(1, proof.Gates.Single(g => g.Block == "outer-test").Round);
            }
        }
        else
        {
            Assert.True(proof.Matches);
            Assert.Contains(calls, c => c == $"pr merge 42 --merge --match-head-commit {head}");
            Assert.Equal("""{"landed":"fixture-commit"}""", output);
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("open")]
    [InlineData("open-prior")]
    [InlineData("inconsistent")]
    [InlineData("missing-stability")]
    [InlineData("malformed")]
    [InlineData("old-round")]
    [InlineData("old-attempt")]
    [InlineData("back-edge")]
    [InlineData("wrong-tree")]
    [InlineData("abbreviated-head")]
    public async Task Missing_open_or_superseded_records_stop_before_any_gh_call(string fault)
    {
        await using var factory = new TestFactory();
        var (head, tree) = InitGit(factory);
        var leaf = new WorkflowDefinition
        {
            Version = 4,
            Blocks = [new BlockDefinition { Id = "test", Type = "checks", Checks = [new CheckDefinition { Name = "test", Command = "exit 0" }] }],
            Connections = [new(WorkflowDefinition.Start, "next", "test")]
        };
        var root = new WorkflowDefinition
        {
            Version = 4,
            Blocks = [new BlockDefinition { Id = "rework", Type = "command" }, new BlockDefinition { Id = "again", Type = "wait" },
                new BlockDefinition { Id = "call", Type = "flow" }, new BlockDefinition { Id = "land", Type = "merge" }],
            Connections = [new(WorkflowDefinition.Start, "next", "rework"), new(WorkflowDefinition.Start, "next", "land"),
                new("rework", "pass", "call"), new("call", "done", "again"), new("again", "again", "rework")],
            ResolvedFlows = new() { ["call"] = new("leaf", leaf) }
        };
        var execution = new BlockExecution("run", "land", 0) { BookmarkId = "merge-bookmark" };
        var attempt = new FlowInvocationRow
        {
            RunId = "run", Id = "old", BlockId = "call", Status = RunStatus.Finished, Definition = JsonSerializer.Serialize(leaf, WorkflowDefinition.Json)
        };
        var checkedTree = fault == "wrong-tree" ? new string('a', 40) : tree;
        var gate = new BlockRow { RunId = "run", Id = 3, InvocationId = "old", BlockId = "test", Port = "pass", Status = BlockStatus.Done,
            Output = JsonSerializer.Serialize(new { checks = new[] { new { name = "test", status = "pass" } }, revision = new CheckedRevision(head, checkedTree) }, WorkflowDefinition.Json) };
        var caller = new BlockRow { RunId = "run", Id = 2, BlockId = "call", Port = "done", Status = BlockStatus.Done };
        List<BlockRow> rows =
        [
            new() { RunId = "run", Id = 1, BlockId = "rework", Port = "pass", Status = BlockStatus.Done }, caller, gate,
            new() { RunId = "run", Id = 6, BlockId = "land", BookmarkId = execution.BookmarkId }
        ];
        List<FlowInvocationRow> attempts = [attempt];
        switch (fault)
        {
            case "missing": rows.Remove(gate); break;
            case "open":
                rows.Add(new BlockRow { RunId = "run", Id = 5, InvocationId = "old", BlockId = "test", Round = 1 });
                break;
            case "open-prior":
                gate.Round = 1;
                rows.Add(new BlockRow { RunId = "run", Id = 5, InvocationId = "old", BlockId = "test", Round = 0 });
                break;
            case "inconsistent":
                gate.Output = $$"""{"checks":[{"name":"test","status":"fail"}],"revision":{"head":"{{head}}","tree":"{{tree}}"} }""";
                break;
            case "missing-stability":
                gate.Output = $$"""{"checks":[{"name":"test","status":"pass"}],"revision":{"head":"{{head}}","tree":"{{tree}}"} }""";
                break;
            case "malformed":
                gate.Output = "[";
                break;
            case "old-round":
                rows.Add(new BlockRow { RunId = "run", Id = 5, BlockId = "call", Round = 1 });
                break;
            case "old-attempt":
                caller.CallAttempt = 1;
                attempts.Add(new FlowInvocationRow { RunId = "run", Id = "new", BlockId = "call", Attempt = 1,
                    Status = RunStatus.Finished, Definition = attempt.Definition });
                break;
            case "back-edge":
                rows.Add(new BlockRow { RunId = "run", Id = 4, BlockId = "again", Port = "again", Status = BlockStatus.Done });
                rows.Add(new BlockRow { RunId = "run", Id = 5, BlockId = "rework", Round = 1, Port = "pass", Status = BlockStatus.Done,
                    Cause = """{"block":"again","port":"again","round":0}""" });
                break;
        }
        var target = fault == "abbreviated-head" ? head[..12] : head;
        var decision = await MergeModule.VerifyInvocations(factory.Project, target, root, execution, rows, attempts, default);
        Assert.NotNull(decision);
        Assert.False(decision.Matches);
        var called = false;
        var (port, _) = await MergeModule.Land("42", target, "merge", false, _ => { called = true; return Task.FromResult(new CliResult(0, "", "")); },
            _ => Task.CompletedTask, verification: decision);
        Assert.Equal("checks-failed", port);
        Assert.False(called);
    }

    [Fact]
    public async Task Gates_of_another_repository_are_not_evidence_for_this_merge()
    {
        await using var factory = new TestFactory();
        var definition = new WorkflowDefinition
        {
            Version = 4,
            Blocks = [new BlockDefinition { Id = "docs", Type = "checks", Repo = "docs" }, new BlockDefinition { Id = "land", Type = "merge" }]
        };
        var merge = new BlockExecution("run", "land", 0) { BookmarkId = "book" };
        List<BlockRow> rows = [new() { RunId = "run", BlockId = "docs", Status = BlockStatus.Failed },
            new() { RunId = "run", BlockId = "land", BookmarkId = "book" }];
        Assert.Null(await MergeModule.VerifyInvocations(factory.Project, null, definition, merge, rows, [], default));
        Assert.Null(await MergeModule.Verify(factory.Project, null, definition with { Version = 3 }, merge, rows, default));
    }

    private static object Call(string id, string flow, string port) => new { id, type = "flow", flow, ports = new[] { port } };
    private static object Gate(string id, string command = "exit 0") => new
        { id, type = "checks", checks = new[] { new { name = "test", command } } };

    private static (string Head, string Tree) InitGit(TestFactory factory)
    {
        RepoTests.Git(factory.Project, "init", "--quiet");
        File.WriteAllText(factory.File("fixture.txt"), "verified tree");
        RepoTests.Commit(factory.Project, "fixture only");
        return (RepoTests.Output(factory.Project, "rev-parse", "HEAD"), RepoTests.Output(factory.Project, "rev-parse", "HEAD^{tree}"));
    }

    private sealed class DropMerge(IBlockRunner inner) : IBlockRunner
    {
        public readonly TaskCompletionSource<BlockExecution> Merge = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Start(BlockExecution execution)
        {
            if (execution.BlockId == "land") Merge.TrySetResult(execution);
            else inner.Start(execution);
        }
        public void Stop(BlockExecution execution) => inner.Stop(execution);
        public Task Stop(string runId) => inner.Stop(runId);
    }
}
