using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class InvocationRuntimeTests
{
    [Fact]
    public async Task A_normal_queued_start_uses_its_saved_subflow_after_the_files_change_and_service_restarts()
    {
        await using var factory = new TestFactory();
        ProjectSettings.Write(factory.Project, new ProjectSettings(OneRunAtATime: true));
        factory.Workflow("hold", [Wait("owner", "go")], ["start.next -> owner", "owner.go -> end"]);
        factory.Workflow("leaf", [new { id = "done", type = "exit", returns = new { summary = "frozen" } }], ["start.next -> done"]);
        factory.Workflow("outer", [Call("child", "leaf", "done")], ["start.next -> child", "child.done -> end"]);
        var hold = await factory.Start("hold");
        var queued = await factory.Start("outer");
        Assert.Equal(RunStatus.Queued, queued.Status);
        factory.Workflow("leaf", [new { id = "done", type = "exit", returns = new { summary = "edited" } }], ["start.next -> done"]);
        await factory.Restart();
        Assert.Equal(RunStatus.Queued, (await factory.Core.Engine.Get(queued.Id, false)).Status);
        await factory.Core.Engine.Decide(hold.Id, "owner", "go", null, by: new("canvas"));
        var completed = await factory.Until(queued.Id, r => r.Status == RunStatus.Finished, "the queued frozen subflow ran");
        Assert.Contains("frozen", Assert.Single(completed.Blocks, b => b.Block == "child").Output);
        Assert.DoesNotContain("edited", Assert.Single(completed.Blocks, b => b.Block == "child").Output);
        Assert.Single(completed.Invocations!);
    }

    [Fact]
    public async Task Repeated_nested_calls_run_local_agents_and_only_return_public_data_to_the_parent()
    {
        await using var factory = new TestFactory();
        await factory.Core.Models.Save(new ModelProfile("child", "fake:child", null, null), null);
        await factory.Core.Models.Save(new ModelProfile("parent", "fake:parent", null, null), null);
        factory.Alta.Answer = _ => Result("next", "published");
        factory.Workflow("leaf", new { context = "CHILD-CONTEXT", defaultModelProfile = "child", inputs = new[] { new { name = "suite", required = true } } },
            [new { id = "gates", type = "checks", checks = new[] { new { name = "child-check", command = "echo private-gate" } } },
                Script("prepare"), Agent("same", "In the child."), new { id = "done", type = "exit", returns = new { details = "{prepare.details}", text = "{same.summary}" } }],
            ["start.next -> gates", "gates.pass -> prepare", "prepare.next -> same", "same.next -> done"], ("prepare.ts",
                """export const result = {port: "next", output: {details: [1, 2], secret: "CHILD-PRIVATE"}};"""));
        factory.Workflow("middle", new { inputs = new[] { new { name = "suite", required = true } } },
            [new { id = "call", type = "flow", flow = "leaf", ports = new[] { "done" }, arguments = new { suite = "{input.suite}" } },
                new { id = "done", type = "exit", returns = new { details = "{call.details}", text = "{call.text}" } }],
            ["start.next -> call", "call.done -> done"]);
        factory.Workflow("outer", new { context = "PARENT-CONTEXT", defaultModelProfile = "parent", runsChecks = true,
            inputs = new[] { new { name = "secret", @default = "PARENT-PRIVATE" } } },
            [new { id = "first", type = "flow", flow = "middle", ports = new[] { "done" }, arguments = new { suite = "smoke" } },
                new { id = "second", type = "flow", flow = "middle", ports = new[] { "done" }, arguments = new { suite = "full" } },
                new { id = "same", type = "agent", prompt = "In the parent.", join = "all", reads = new[] { "first", "second" } }],
            ["start.next -> first", "start.next -> second", "first.done -> same", "second.done -> same", "same.next -> end"]);
        var engine = factory.Core.Engine;
        var notices = new System.Collections.Concurrent.ConcurrentQueue<string>();
        engine.OnFinished = run => { notices.Enqueue(run.Id); return Task.CompletedTask; };
        var run = await Start(factory, "outer");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "only the root finishes");
        await factory.Until(() => notices.Count == 1, "one root completion");
        var sent = factory.Alta.Sent.Select(s => s.Request).ToList();
        var child = sent.Where(r => r.Prompt.Contains("In the child.")).ToArray();
        Assert.Equal(2, child.Length);
        Assert.Equal(2, child.Select(r => r.Title).Distinct().Count());
        Assert.All(child, r =>
        {
            Assert.Equal("fake:child", r.Model);
            Assert.Contains("CHILD-CONTEXT", r.Prompt);
            Assert.Contains("CHILD-PRIVATE", r.Prompt);
            Assert.Contains("child-check (`echo private-gate`)", r.Prompt);
            Assert.DoesNotContain("PARENT-PRIVATE", r.Prompt);
            Assert.DoesNotContain("PARENT-CONTEXT", r.Prompt);
        });
        Assert.Contains(child, r => r.Prompt.Contains("\"suite\":\"smoke\""));
        Assert.Contains(child, r => r.Prompt.Contains("\"suite\":\"full\""));
        var parent = Assert.Single(sent, r => r.Prompt.Contains("In the parent."));
        Assert.Equal("fake:parent", parent.Model);
        Assert.Contains("PARENT-PRIVATE", parent.Prompt);
        Assert.Contains("published", parent.Prompt);
        Assert.DoesNotContain("CHILD-PRIVATE", parent.Prompt);
        Assert.DoesNotContain("CHILD-CONTEXT", parent.Prompt);
        Assert.DoesNotContain("private-gate", parent.Prompt);
        var shown = await engine.Get(run.Id, true);
        Assert.Equal(new[] { "first", "same", "second" }, shown.Blocks.Select(b => b.Block).Order().ToArray());
        Assert.All(shown.Blocks.Where(b => b.Block != "same"), b =>
        {
            Assert.Equal("done", b.Port);
            Assert.Equal("""{"details":[1,2],"text":"published"}""", b.Output);
        });
        Assert.DoesNotContain("CHILD-PRIVATE", JsonSerializer.Serialize(shown));
        var report = await engine.Report(run.Id);
        Assert.DoesNotContain("CHILD-PRIVATE", CompletionReport.Markdown(report, "en"));
        await using var db = factory.Core.Store.Open();
        Assert.Single(await db.Runs.ToListAsync());
        var scopes = await db.Invocations.ToListAsync();
        Assert.Equal((4, 2), (scopes.Count, scopes.Count(i => i.ParentId == "")));
        Assert.All(scopes, i => Assert.Equal(RunStatus.Finished, i.Status));
        Assert.Equal([run.Id], notices);
    }

    [Fact]
    public async Task Recovery_before_and_after_a_committed_return_never_reenters_the_child_or_repeats_an_effect()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Command("once", TestShell.Of("echo child >> effects", "echo child>>effects")),
            Wait("review", "approve"), new { id = "done", type = "exit", returns = new { summary = "original" } }],
            ["start.next -> once", "once.pass -> review", "review.approve -> done"]);
        factory.Workflow("outer", [Call("call", "child", "done"), Command("after", TestShell.Of("echo parent >> effects", "echo parent>>effects"))],
            ["start.next -> call", "call.done -> after", "after.pass -> end"]);
        var run = await Start(factory, "outer");
        var before = await ChildWait(factory, "review");
        factory.Workflow("child", [Exit("different")], ["start.next -> different"]);
        DropOne dispatch = null!;
        await factory.Restart(beforeResume: core => core.Engine.Runner = dispatch = new DropOne(core.Runner, "after"));
        var engine = factory.Core.Engine;
        var reload = await ChildWait(factory, "review");
        Assert.Equal((before.Id, before.InvocationId, before.BookmarkId), (reload.Id, reload.InvocationId, reload.BookmarkId));
        await engine.DecideInvocation(BlockExecution.Of(reload), "approve");
        await dispatch.Dropped.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var committed = await engine.Get(run.Id, true);
        Assert.Equal("""{"summary":"original"}""", committed.Blocks.Single(b => b.Block == "call").Output);
        Assert.Equal(["after"], committed.Waiting);
        Assert.Equal(["child"], File.ReadAllLines(factory.File("effects")));
        await using (var db = factory.Core.Store.Open())
            Assert.Equal(RunStatus.Finished, (await db.Invocations.SingleAsync()).Status);

        await factory.Restart();
        engine = factory.Core.Engine;
        await engine.ResumeAll();
        await engine.Completed(BlockExecution.Of(reload), "approve", JsonSerializer.SerializeToElement(new { summary = "late" }));
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the root takes up only its committed work");
        Assert.Equal(["child", "parent"], File.ReadAllLines(factory.File("effects")));
        var finished = await engine.Get(run.Id, true);
        Assert.Equal("""{"summary":"original"}""", finished.Blocks.Single(b => b.Block == "call").Output);
        await using var reopened = factory.Core.Store.Open();
        Assert.Single(await reopened.Invocations.ToListAsync());
        Assert.Single(await reopened.Events.Where(e => e.Kind == "decide" && e.InvocationId != "").ToListAsync());
    }

    [Fact]
    public async Task A_child_return_waits_for_parallel_work_and_rejects_multiple_reached_exits()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Exit("one"), Wait("later", "proceed"), Exit("two")],
            ["start.next -> one", "start.next -> later", "later.proceed -> two"]);
        factory.Workflow("outer", [Call("check", "child", "one", "two")],
            ["start.next -> check", "check.one -> end", "check.two -> end"]);
        var run = await Start(factory, "outer");
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        {
            await using var db = factory.Core.Store.Open();
            while (!await db.Blocks.AnyAsync(b => b.BlockId == "one" && b.Status == BlockStatus.Done, deadline.Token))
                await Task.Delay(20, deadline.Token);
        }
        var waiting = await factory.Core.Engine.Get(run.Id, true);
        Assert.Equal(RunStatus.Running, waiting.Status);
        Assert.Null(Assert.Single(waiting.Blocks).Output);
        await factory.Core.Engine.DecideInvocation(BlockExecution.Of(await ChildWait(factory, "later")), "proceed");
        var refused = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the second exit makes the result ambiguous");
        Assert.Equal("Subflow 'check' failed.", refused.Error?.En);
        Assert.Null(Assert.Single(refused.Blocks).Output);
        await using var log = factory.Core.Store.Open();
        Assert.Contains(await log.Events.Where(e => e.InvocationId != "").ToListAsync(), e => e.Detail?.Contains("reached 2 exits") == true);
    }

    [Fact]
    public async Task The_parent_gets_a_new_call_round_and_the_child_counts_its_own_loop_limit()
    {
        await using var factory = new TestFactory();
        factory.Workflow("repeat", [Script("probe"), Exit("again"), Exit("done")],
            ["start.next -> probe", "probe.again -> again", "probe.done -> done"], ("probe.ts", $$"""
                import * as cli from 'cli';
                const seen = await cli.Run("{{TestShell.Exists("step.marker")}}");
                if (seen.ExitCode !== 0) await cli.Run("echo tried > step.marker");
                export const result = {port: seen.ExitCode === 0 ? 'done' : 'again'};
                """));
        factory.Workflow("iterate", [Call("call", "repeat", "again", "done")],
            ["start.next -> call", "call.again -> call max=1", "call.done -> end"]);
        var run = await Start(factory, "iterate");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "a new round calls the child again");
        Assert.Equal(["again", "done"], run.Blocks.Select(b => b.Port));
        await using (var db = factory.Core.Store.Open())
        {
            var attempts = await db.Invocations.Where(i => i.RunId == run.Id).OrderBy(i => i.Round).ToArrayAsync();
            Assert.Equal([0, 1], attempts.Select(i => i.Round));
            Assert.NotEqual(attempts[0].Id, attempts[1].Id);
        }

        factory.Workflow("limited", new { maxReturns = 1 }, [Command("step", "exit 0"), Exit("done")],
            ["start.next -> step", "step.pass -> step", "step.fail -> done"]);
        factory.Workflow("bounded", [Call("bounded", "limited", "done")], ["start.next -> bounded", "bounded.done -> end"]);
        var blocked = await Start(factory, "bounded");
        await factory.Until(blocked.Id, r => r.Status == RunStatus.Blocked, "the child's own limit blocks without returning successfully");
        await using var store = factory.Core.Store.Open();
        var local = await store.Blocks.Where(b => b.RunId == blocked.Id && b.InvocationId != "").OrderBy(b => b.Round).ToArrayAsync();
        Assert.Equal([BlockStatus.Done, BlockStatus.Done, BlockStatus.Failed], local.Select(b => b.Status));
        Assert.True(local[^1].NotRun);
    }

    [Fact]
    public async Task Resume_all_takes_up_a_bookmarked_flat_root_and_clears_its_stale_disconnection_note()
    {
        await using var factory = new TestFactory();
        factory.Workflow("flat", [Command("once", TestShell.Of("echo once > reboot", "echo once>reboot"))],
            ["start.next -> once", "once.pass -> end"]);
        var core = factory.Core;
        var dispatcher = new DropOne(core.Runner, "once");
        core.Engine.Runner = dispatcher;
        var run = await factory.Start("flat");
        await dispatcher.Dropped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await using (var db = core.Store.Open())
        {
            var row = await db.Blocks.SingleAsync(b => b.RunId == run.Id);
            Assert.NotNull(row.BookmarkId);
            lock (factory.Alta.Connected) factory.Alta.Connected.Remove("alta-1");
            await core.Engine.CodeAlta(BlockExecution.Of(row));
        }
        Assert.False(File.Exists(factory.File("reboot")));
        lock (factory.Alta.Connected) factory.Alta.Connected.Add("alta-1");
        await factory.Restart();
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the bookmarked flat root runs after restart");
        Assert.Null(Assert.Single(run.Blocks).Reason);
        Assert.Equal("once", File.ReadAllText(factory.File("reboot")).Trim());
    }

    [Fact]
    public async Task Child_comments_get_distinct_markers_and_reports_with_local_values_only()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", new { inputs = new[] { new { name = "child", required = true } } },
            [new { id = "post", type = "comment", marker = "note", body = "{input.child}\n{report}" }, Exit("done")],
            ["start.next -> post", "post.next -> done"]);
        factory.Workflow("outer", new { inputs = new[] { new { name = "secret", @default = "root-private" } } },
            [new { id = "a", type = "flow", flow = "child", ports = new[] { "done" }, arguments = new { child = "alpha" } },
                new { id = "b", type = "flow", flow = "child", ports = new[] { "done" }, arguments = new { child = "bravo" } }],
            ["start.next -> a", "start.next -> b", "a.done -> end", "b.done -> end"]);
        var request = factory.Request("outer") with
        {
            Source = new RunSource("issue", "1", "Fixture", "https://example.invalid/fixture", null, [], [])
        };
        var run = await factory.Core.Engine.Start(factory.Load("outer"), request, "alta-1");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the fake comments finish");
        var comments = factory.Alta.Comments.ToArray();
        Assert.Equal(2, comments.Length);
        Assert.Equal(2, comments.Select(c => c.Marker).Distinct().Count());
        Assert.All(comments, c =>
        {
            Assert.StartsWith($"note run={run.Id}/", c.Marker);
            Assert.DoesNotContain("root-private", c.Body);
        });
        Assert.Contains(comments, c => c.Body.StartsWith("alpha\n") && !c.Body.Contains("bravo"));
        Assert.Contains(comments, c => c.Body.StartsWith("bravo\n") && !c.Body.Contains("alpha"));
    }

    [Fact]
    public async Task Parent_and_children_use_one_root_worktree_and_no_child_run()
    {
        await using var factory = new TestFactory();
        var project = RepoTests.Repo(factory, "root-tree");
        factory.Workflow("child", [Command("where", TestShell.Folder), new { id = "done", type = "exit", returns = new { dir = "{where.stdout}" } }],
            ["start.next -> where", "where.pass -> done"]);
        factory.Workflow("outer", new { worktree = true, keepWorktree = true },
            [Call("first", "child", "done"), Call("second", "child", "done"), Command("root", TestShell.Folder, "all")],
            ["start.next -> first", "start.next -> second", "first.done -> root", "second.done -> root", "root.pass -> end"]);
        var request = factory.Request("outer") with { ProjectDirectory = project, TargetBranch = "main" };
        var run = await factory.Core.Engine.Start(factory.Load("outer"), request, "alta-1");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "all three commands use the same worktree");
        Assert.NotNull(run.Worktree);
        using var rootResult = JsonDocument.Parse(run.Blocks.Single(b => b.Block == "root").Output!);
        var directory = rootResult.RootElement.GetProperty("stdout").GetString()!.Trim();
        foreach (var call in run.Blocks.Where(b => b.Block != "root"))
        {
            using var result = JsonDocument.Parse(call.Output!);
            Assert.Equal(directory, result.RootElement.GetProperty("dir").GetString()!.TrimEnd('\r', '\n'));
        }
        Assert.Single(await factory.Core.Engine.List(request.Project));
        Assert.Single(Directory.GetDirectories(factory.Core.Options.WorktreesRoot!));
    }

    [Fact]
    public async Task Recovery_clears_the_connection_note_and_takes_up_root_and_child_agents_once()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next");
        lock (factory.Alta.Connected) factory.Alta.Connected.Clear();
        factory.Workflow("child", [Agent("inner", "Child prompt"), Exit("done")], ["start.next -> inner", "inner.next -> done"]);
        factory.Workflow("outer", [Agent("root", "Root prompt"), Call("call", "child", "done")],
            ["start.next -> root", "start.next -> call", "root.next -> end", "call.done -> end"]);
        var run = await Start(factory, "outer");
        await using (var db = factory.Core.Store.Open())
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (await db.Blocks.CountAsync(b => b.RunId == run.Id && b.Reason != null, deadline.Token) != 2)
                await Task.Delay(20, deadline.Token);
        }
        Assert.Empty(factory.Alta.Sent);
        await factory.Restart();
        Assert.Empty(factory.Alta.Sent); // Ordinary production recovery does not enable calls.
        lock (factory.Alta.Connected) factory.Alta.Connected.Add("alta-1");
        await factory.Core.Engine.ResumeAll();
        await factory.Core.Engine.ResumeAll();
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "both scopes take up their pending agents");
        Assert.Equal(2, factory.Alta.Ids.Length);
        Assert.Equal(2, factory.Alta.SessionCount);
        await using var reopened = factory.Core.Store.Open();
        Assert.All(await reopened.Blocks.Where(b => b.RunId == run.Id).ToListAsync(), b => Assert.Null(b.Reason));
    }

    private static object Exit(string id) => new { id, type = "exit" };
    private static object Call(string id, string flow, params string[] ports) => new { id, type = "flow", flow, ports };
    private static Task<RunInfo> Start(TestFactory factory, string name) =>
        factory.Core.Engine.Start(factory.Load(name), factory.Request(name), "alta-1");

    private static async Task<BlockRow> ChildWait(TestFactory factory, string block)
    {
        await using var db = factory.Core.Store.Open();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var row = await db.Blocks.AsNoTracking().SingleOrDefaultAsync(
                b => b.InvocationId != "" && b.BlockId == block && b.Status == BlockStatus.Waiting, deadline.Token);
            if (row != null) return row;
            await Task.Delay(20, deadline.Token);
        }
    }

    private sealed class DropOne(IBlockRunner inner, string block) : IBlockRunner
    {
        public readonly TaskCompletionSource Dropped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Start(BlockExecution execution)
        {
            if (execution.IsRoot && execution.BlockId == block) Dropped.TrySetResult();
            else inner.Start(execution);
        }
        public void Resume(BlockExecution execution) => inner.Resume(execution);
        public void Stop(BlockExecution execution) => inner.Stop(execution);
        public Task Stop(string runId) => inner.Stop(runId);
    }
}
