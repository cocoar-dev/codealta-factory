using System.Collections.Concurrent;
using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class InvocationLifecycleTests
{
    [Fact]
    public async Task A_round_limit_does_not_orphan_work_created_by_the_same_root_transition()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Exit("done")], ["start.next -> done"]);
        factory.Workflow("outer", [Call(), Command("again", "exit 0"), Command("repeat", "exit 0"), Command("side", "exit 0")],
            ["start.next -> call", "call.done -> end", "start.next -> again", "again.pass -> repeat",
             "repeat.pass -> again max=1", "repeat.pass -> side", "side.pass -> end"]);
        var (engine, runner, id) = await Open(factory);
        await engine.Completed(runner.One("again"), "pass", Empty());
        await engine.Completed(runner.One("repeat"), "pass", Empty());
        await engine.Completed(runner.One("side"), "pass", Empty());
        await engine.Completed(Assert.Single(runner.Started, e => e.BlockId == "again" && e.Round == 1), "pass", Empty());
        await engine.Completed(Assert.Single(runner.Started, e => e.BlockId == "repeat" && e.Round == 1), "pass", Empty());
        var blocked = await engine.Get(id, true);
        Assert.Equal(RunStatus.Blocked, blocked.Status);
        Assert.True(blocked.Blocks.Single(b => b.Block == "again" && b.Round == 2).NotRun);
        var side = Assert.Single(runner.Started, e => e.BlockId == "side" && e.Round == 1);
        await engine.Completed(side, "pass", JsonSerializer.SerializeToElement("not orphaned"));
        Assert.Equal("\"not orphaned\"", await engine.GetBlockOutput(id, "side", 1));
    }

    [Fact]
    public async Task A_failed_attempt_drains_only_its_subtree_and_a_confirmed_retry_uses_a_new_attempt()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Command("effect", "echo effect"), Command("boom", "exit 0"), Wait("wait", "go"),
            new { id = "done", type = "exit", join = "all" }],
            ["start.next -> effect", "start.next -> wait", "effect.pass -> boom", "boom.pass -> done", "wait.go -> done"]);
        factory.Workflow("outer", [Call(), Command("outside", "echo outside"), Command("tail", "echo tail")],
            ["start.next -> call", "start.next -> outside", "call.done -> end", "outside.pass -> tail", "tail.pass -> end"]);
        factory.Workflow("next", [Wait("owner", "go")], ["start.next -> owner", "owner.go -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "fixture only");
        var (engine, runner, id) = await Open(factory);
        await using (var db = factory.Core.Store.Open())
        {
            // The controlled dispatcher does not create worktrees, so use the fixture repository.
            (await db.Runs.SingleAsync(r => r.Id == id)).Worktree = factory.Project;
            await db.SaveChangesAsync();
        }
        var caller = runner.One("call");
        await engine.EnterInvocation(caller, default);
        var effect = runner.One("effect");
        await engine.Completed(effect, "pass", JsonSerializer.SerializeToElement(new { proof = "original effect" }));
        var oldWait = runner.One("wait");
        await engine.Failed(runner.One("boom"), Message.Same("child-private-detail"));
        var stopping = await runner.Draining.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.All(stopping, row => Assert.Equal(effect.InvocationId, row.InvocationId));
        Assert.Contains(oldWait, stopping);
        Assert.Equal(RunStatus.Blocked, (await engine.Get(id, true)).Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.PreviewInvocationRetry(id, "", "call", 0));
        await engine.Completed(runner.One("outside"), "pass", JsonSerializer.SerializeToElement(new { summary = "outside kept" }));
        await engine.Completed(runner.One("tail"), "pass", Empty());
        var blocked = await engine.Get(id, true);
        Assert.Equal("""{"summary":"outside kept"}""", blocked.Blocks.Single(b => b.Block == "outside").Output);
        Assert.DoesNotContain("child-private-detail", JsonSerializer.Serialize(blocked));
        await using (var db = factory.Core.Store.Open())
        {
            var old = await db.Blocks.Where(b => b.InvocationId == effect.InvocationId).ToArrayAsync();
            Assert.Equal("""{"proof":"original effect"}""", old.Single(b => b.BlockId == "effect").Output);
            Assert.Equal(BlockStatus.Cancelled, old.Single(b => b.BlockId == "wait").Status);
            Assert.DoesNotContain(old, b => b.Status is BlockStatus.Running or BlockStatus.Waiting);
        }

        runner.Drained.SetResult(true);
        await WaitForStop(factory, effect.InvocationId, "confirmed");
        var review = await engine.PreviewInvocationRetry(id, "", "call", 0);
        Assert.Contains(review.Effects, s => s.Contains("/effect#0"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RetryInvocation(id, "", "call", 0));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RetryInvocation(id, "", "call", 0, "stale"));
        await engine.RetryInvocation(id, "", "call", 0, review.Confirmation);
        var retry = runner.One("call", attempt: 1);
        await engine.EnterInvocation(caller, default); // A dispatcher message from before the retry is stale.
        await engine.EnterInvocation(retry, default);
        await engine.EnterInvocation(retry, default);
        var again = runner.One("effect", except: effect.InvocationId);
        Assert.NotEqual(effect.InvocationId, again.InvocationId);
        await engine.Completed(oldWait, "go", JsonSerializer.SerializeToElement("late"));
        await engine.Completed(again, "pass", Empty());
        await engine.Completed(runner.One("boom", except: effect.InvocationId), "pass", Empty());
        var target = factory.Load("next");
        var folder = WorkflowFiles.FolderOf(factory.Project, "next");
        var address = factory.Request("next").Workflow;
        var live = await engine.ContinuePreview(id, address, folder, target, [], by: new("agent"), migrate: true);
        Assert.Contains("A person decides", live.Refused?.En);
        await engine.Completed(runner.One("wait", except: effect.InvocationId), "go", Empty());
        await engine.Completed(runner.One("done"), "next", Empty());
        Assert.Equal(RunStatus.Finished, (await engine.Get(id, true)).Status);
        var after = await engine.ContinuePreview(id, address, folder, target, [], by: new("agent"), migrate: true);
        Assert.Null(after.Refused);
        Assert.Contains("call", after.UnclearRan);
        await using var reopened = factory.Core.Store.Open();
        var attempts = await reopened.Invocations.Where(i => i.RunId == id).OrderBy(i => i.Attempt).Select(i => i.Attempt).ToArrayAsync();
        Assert.Equal([0, 1], attempts);
        Assert.Equal(BlockStatus.Cancelled, (await reopened.Blocks.SingleAsync(b => b.InvocationId == effect.InvocationId && b.BlockId == "wait")).Status);
    }

    [Fact]
    public async Task An_old_manual_wait_below_a_replaced_ancestor_does_not_block_agent_continue()
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [Wait("owner", "go"), Exit("leaf-done")],
            ["start.next -> owner", "owner.go -> leaf-done"]);
        factory.Workflow("child", [Command("route", "exit 0"), Command("probe", "exit 0"), Exit("done"),
            new { id = "nested", type = "flow", flow = "leaf", ports = new[] { "leaf-done" } }],
            ["start.next -> route", "route.pass -> done", "route.fail -> nested", "route.fail -> probe",
             "nested.leaf-done -> done", "probe.pass -> done"]);
        factory.Workflow("outer", [Call()], ["start.next -> call", "call.done -> end"]);
        factory.Workflow("next", [Wait("owner", "go")], ["start.next -> owner", "owner.go -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "fixture only");
        var (engine, runner, id) = await Open(factory);
        await using (var db = factory.Core.Store.Open())
        {
            (await db.Runs.SingleAsync(r => r.Id == id)).Worktree = factory.Project;
            await db.SaveChangesAsync();
        }
        await engine.EnterInvocation(runner.One("call"), default);
        var route = runner.One("route");
        await engine.Completed(route, "fail", Empty());
        await engine.EnterInvocation(runner.One("nested"), default);
        var wait = runner.One("owner");
        await engine.Failed(runner.One("probe"), Message.Same("Fixture failed."));
        runner.Drained.TrySetResult(true);
        await WaitForStop(factory, route.InvocationId, "confirmed");
        await WaitForStop(factory, wait.InvocationId, "confirmed");
        var target = factory.Load("next");
        var folder = WorkflowFiles.FolderOf(factory.Project, "next");
        var address = factory.Request("next").Workflow;
        var before = await engine.ContinuePreview(id, address, folder, target, [], by: new("agent"), migrate: true);
        Assert.Contains("A person decides", before.Refused?.En);
        var retry = await engine.PreviewInvocationRetry(id, "", "call", 0);
        await engine.RetryInvocation(id, "", "call", 0, retry.Confirmation);
        await engine.EnterInvocation(runner.One("call", attempt: 1), default);
        await engine.Completed(runner.One("route", except: route.InvocationId), "pass", Empty());
        await engine.Completed(runner.One("done"), "next", Empty());
        await using (var db = factory.Core.Store.Open())
            Assert.Equal(BlockStatus.Cancelled, (await db.Blocks.SingleAsync(b => b.InvocationId == wait.InvocationId && b.BlockId == "owner")).Status);
        var after = await engine.ContinuePreview(id, address, folder, target, [], by: new("agent"), migrate: true);
        Assert.Null(after.Refused);
        Assert.Contains("call", after.UnclearRan);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Technical_errors_follow_local_handlers_or_the_sanitized_call_error_after_draining(bool local)
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", local ? [Command("boom", "exit 0"), Command("recover", "exit 0"), Exit("done")] : [Command("boom", "exit 0"), Exit("done")],
            local ? ["start.next -> boom", "boom.pass -> done", "boom.error -> recover", "recover.pass -> done"] : ["start.next -> boom", "boom.pass -> done"]);
        factory.Workflow("outer", [Call(), Command("handle", "exit 0")],
            ["start.next -> call", "call.done -> end", "call.error -> handle", "handle.pass -> end"]);
        var (engine, runner, id) = await Open(factory);
        await engine.EnterInvocation(runner.One("call"), default);
        var failed = runner.One("boom");
        await engine.Failed(failed, Message.Same("private child arguments"));
        if (local)
        {
            Assert.False(runner.Draining.Task.IsCompleted);
            await engine.Completed(runner.One("recover"), "pass", Empty());
            await engine.Completed(runner.One("done"), "next", Empty());
        }
        else
        {
            Assert.False(runner.Has("handle"));
            runner.Drained.SetResult(true);
            await factory.Until(() => runner.Has("handle"), "the parent error path starts after drain proof");
            var snapshot = await engine.Get(id, true);
            Assert.Equal("error", snapshot.Blocks.Single(b => b.Block == "call").Port);
            Assert.Contains("Subflow", snapshot.Blocks.Single(b => b.Block == "call").Output);
            Assert.DoesNotContain("private child arguments", JsonSerializer.Serialize(snapshot));
            await engine.Failed(failed, Message.Same("second late result"));
            Assert.Single(runner.Started, e => e.BlockId == "handle");
            await engine.Completed(runner.One("handle"), "pass", Empty());
        }
        Assert.Equal(RunStatus.Finished, (await engine.Get(id, true)).Status);
    }

    [Fact]
    public async Task A_missing_caller_cannot_receive_a_late_exit()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Exit("done")], ["start.next -> done"]);
        factory.Workflow("outer", [Call(), Command("after", "exit 0")], ["start.next -> call", "call.done -> after", "after.pass -> end"]);
        var (engine, runner, id) = await Open(factory);
        await engine.EnterInvocation(runner.One("call"), default);
        var exit = runner.One("done");
        await using (var db = factory.Core.Store.Open())
            await db.Blocks.Where(b => b.RunId == id && b.InvocationId == "").ExecuteDeleteAsync();
        await engine.Completed(exit, "next", JsonSerializer.SerializeToElement("late private return"));
        runner.Drained.SetResult(true);
        await WaitForStop(factory, exit.InvocationId, "confirmed");
        Assert.False(runner.Has("after"));
        Assert.Empty((await engine.Get(id, true)).Blocks);
    }

    [Fact]
    public async Task Recovery_after_the_entry_commit_dispatches_the_same_attempt_once()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Command("effect", TestShell.Of("echo once >> effects", "echo once>>effects")), Exit("done")],
            ["start.next -> effect", "effect.pass -> done"]);
        factory.Workflow("outer", [Call()], ["start.next -> call", "call.done -> end"]);
        var core = factory.Core;
        var dropped = new DropChild(core.Runner);
        core.Engine.Runner = dropped;
        var run = await core.Engine.Start(factory.Load("outer"), factory.Request("outer"), "alta-1");
        var dispatched = await dropped.Child.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(File.Exists(factory.File("effects")));
        await using (var db = core.Store.Open())
            Assert.Equal(dispatched.InvocationId, (await db.Invocations.SingleAsync()).Id);

        await factory.Restart();
        await factory.Core.Engine.ResumeAll();
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the persisted attempt finishes after resume");
        Assert.Equal(["once"], File.ReadAllLines(factory.File("effects")));
        await using var reopened = factory.Core.Store.Open();
        var stored = await reopened.Invocations.SingleAsync();
        Assert.Equal((dispatched.InvocationId, 0), (stored.Id, stored.Attempt));
    }

    [Fact]
    public async Task A_retry_of_a_nested_call_keeps_its_parents_bookmark_and_completed_work()
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [Command("boom", "exit 0"), Exit("done")], ["start.next -> boom", "boom.pass -> done"]);
        factory.Workflow("child", [Command("prepare", "echo prepare"),
            new { id = "nested", type = "flow", flow = "leaf", ports = new[] { "done" } }, Exit("done")],
            ["start.next -> prepare", "prepare.pass -> nested", "nested.done -> done"]);
        factory.Workflow("outer", [Call()], ["start.next -> call", "call.done -> end"]);
        var (engine, runner, id) = await Open(factory);
        var notices = new List<(string Block, Message Body)>();
        engine.OnAttention = (_, block, body) => notices.Add((block, body));
        await engine.EnterInvocation(runner.One("call"), default);
        var prepare = runner.One("prepare");
        await engine.Completed(prepare, "pass", JsonSerializer.SerializeToElement("prepared once"));
        var nested = runner.One("nested");
        await engine.EnterInvocation(nested, default);
        var old = runner.One("boom");
        await engine.Failed(old, Message.Same("child failed"));
        Assert.Equal(("", "A nested subflow failed."), notices.Select(n => (n.Block, n.Body.En)).Single());
        runner.Drained.SetResult(true);
        await WaitForStop(factory, old.InvocationId, "confirmed");
        var review = await engine.PreviewInvocationRetry(id, prepare.InvocationId, "nested", 0);
        await engine.RetryInvocation(id, prepare.InvocationId, "nested", 0, review.Confirmation);
        var retry = runner.One("nested", attempt: 1);
        Assert.Equal((nested.InvocationId, nested.BookmarkId), (retry.InvocationId, retry.BookmarkId));
        await engine.EnterInvocation(retry, default);
        var fresh = runner.One("boom", except: old.InvocationId);
        await engine.Completed(fresh, "pass", Empty());
        await engine.Completed(Assert.Single(runner.Started, e => e.BlockId == "done" && e.InvocationId == fresh.InvocationId), "next", Empty());
        await engine.Completed(Assert.Single(runner.Started, e => e.BlockId == "done" && e.InvocationId == prepare.InvocationId), "next", Empty());
        Assert.Equal(RunStatus.Finished, (await engine.Get(id, true)).Status);
        Assert.Single(runner.Started, e => e.BlockId == "prepare");
        await using var db = factory.Core.Store.Open();
        Assert.Equal("\"prepared once\"", (await db.Blocks.SingleAsync(b => b.InvocationId == prepare.InvocationId && b.BlockId == "prepare")).Output);
        Assert.Single(await db.Invocations.Where(i => i.RunId == id && i.ParentId == "").ToListAsync());
    }

    [Fact]
    public async Task An_interrupted_external_call_needs_a_human_stop_confirmation_and_never_takes_the_error_port()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Agent("agent", "Test agent."), Exit("done")], ["start.next -> agent", "agent.next -> done"]);
        factory.Workflow("outer", [Call(), Command("error", "exit 0")],
            ["start.next -> call", "call.done -> end", "call.error -> error", "error.pass -> end"]);
        var (engine, runner, id) = await Open(factory);
        await engine.EnterInvocation(runner.One("call"), default);
        var agent = runner.One("agent");
        await using (var db = factory.Core.Store.Open())
        {
            db.Calls.Add(new CallRow { Key = $"{agent.Key}/0", RunId = id, InvocationId = agent.InvocationId, Name = "agent.work" });
            await db.SaveChangesAsync();
        }
        await engine.Failed(agent, Message.Same("lost agent"), orError: false);
        runner.Drained.SetResult(true);
        await WaitForStop(factory, agent.InvocationId, "uncertain");
        Assert.False(runner.Has("error"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.PreviewInvocationRetry(id, "", "call", 0));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ConfirmInvocationStopped(id, agent.InvocationId, new("", "claimed", [])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ConfirmInvocationStopped(id, agent.InvocationId, new("fixture-reviewer", "missed call", [])));
        await using (var snapshot = factory.Core.Store.Open())
        {
            var stopped = await snapshot.Invocations.SingleAsync(i => i.Id == agent.InvocationId);
            await engine.ConfirmInvocationStopped(id, agent.InvocationId,
                new("fixture-reviewer", "Verified the session ended.", [$"{agent.Key}/0"], stopped.EndedAt));
        }
        Assert.False(runner.Has("error"));
        Assert.Equal(RunStatus.Blocked, (await engine.Get(id, true)).Status);
        Assert.Contains((await engine.PreviewInvocationRetry(id, "", "call", 0)).Effects, e => e.Contains("end was unverified"));
        await using var log = factory.Core.Store.Open();
        Assert.Contains("Verified the session ended.", (await log.Events.SingleAsync(e => e.Kind == "invocation-stop-confirmed-by-person")).Detail);
    }

    [Fact]
    public async Task Root_cancel_stops_all_levels_but_does_not_confirm_an_unanswered_external_call()
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [Agent("agent", "Test agent."), Exit("done")], ["start.next -> agent", "agent.next -> done"]);
        factory.Workflow("child", [new { id = "nested", type = "flow", flow = "leaf", ports = new[] { "done" } }, Exit("done")],
            ["start.next -> nested", "nested.done -> done"]);
        factory.Workflow("outer", [Call(), Wait("outside", "go")], ["start.next -> call", "start.next -> outside", "call.done -> end", "outside.go -> end"]);
        var (engine, runner, id) = await Open(factory);
        await engine.EnterInvocation(runner.One("call"), default);
        await engine.EnterInvocation(runner.One("nested"), default);
        var agent = runner.One("agent");
        await using (var db = factory.Core.Store.Open())
        {
            db.Calls.Add(new CallRow { Key = $"{agent.Key}/0", RunId = id, InvocationId = agent.InvocationId, Name = "agent.work" });
            await db.SaveChangesAsync();
        }
        var cancelled = await engine.Cancel(id);
        Assert.Equal(RunStatus.Cancelled, cancelled.Status);
        Assert.Equal("uncertain", cancelled.Cancellation);
        await Assert.ThrowsAsync<FactoryException>(() => engine.DeleteRun(id));
        await Assert.ThrowsAsync<FactoryException>(() => engine.CleanupWorktree(id));
        await engine.Completed(agent, "next", Empty());
        await factory.Restart();
        await using var reopened = factory.Core.Store.Open();
        Assert.All(await reopened.Blocks.Where(b => b.RunId == id).ToListAsync(), b => Assert.Equal(BlockStatus.Cancelled, b.Status));
        var scopes = await reopened.Invocations.Where(i => i.RunId == id).ToListAsync();
        Assert.Equal(2, scopes.Count);
        Assert.All(scopes, i =>
        {
            Assert.Equal(RunStatus.Cancelled, i.Status);
            Assert.Equal("uncertain", i.StopState);
        });
        Assert.Null((await reopened.Calls.SingleAsync(c => c.RunId == id)).EndedAt);
    }

    [Fact]
    public async Task Root_review_after_restart_releases_the_queue_only_after_all_scopes_and_root_work_are_attested()
    {
        await using var factory = new TestFactory();
        ProjectSettings.Write(factory.Project, new ProjectSettings(OneRunAtATime: true));
        factory.Workflow("leaf", [Agent("agent", "Test agent."), Exit("done")], ["start.next -> agent", "agent.next -> done"]);
        factory.Workflow("outer", [
            new { id = "left", type = "flow", flow = "leaf", ports = new[] { "done" }, @lock = "left" },
            new { id = "right", type = "flow", flow = "leaf", ports = new[] { "done" }, @lock = "right" }, Agent("root", "Root agent.")],
            ["start.next -> left", "start.next -> right", "start.next -> root", "left.done -> end", "right.done -> end", "root.next -> end"]);
        factory.Workflow("later", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        factory.Workflow("following", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        factory.Workflow("parallel", [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        factory.Workflow("locked", [new { id = "work", type = "command", command = "exit 0", @lock = "left" }],
            ["start.next -> work", "work.pass -> end"]);
        var source = new RunSource("issue", "11", "Fixture", "https://example.invalid/issues/11", null, [], []);
        var engine = factory.Core.Engine;
        var runner = new ControlledRunner();
        engine.Runner = runner;
        var id = (await engine.Start(factory.Load("outer"),
            factory.Request("outer") with { Source = source, ConcurrencyKey = "same-key" }, "alta-1")).Id;
        await engine.EnterInvocation(runner.One("left"), default);
        await engine.EnterInvocation(runner.One("right"), default);
        var child = runner.Started.Where(b => b.BlockId == "agent").ToArray();
        Assert.Equal(2, child.Length);
        var own = runner.One("root");
        await using (var db = factory.Core.Store.Open())
        {
            db.Calls.AddRange(child.Append(own).Select(e => new CallRow
                { Key = $"{e.Key}/0", RunId = id, InvocationId = e.InvocationId, Name = "agent.work" }));
            await db.SaveChangesAsync();
        }
        var waiting = await factory.Start("later");
        Assert.Equal(RunStatus.Queued, waiting.Status);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.RootDrain = release.Task;
        var cancelling = engine.Cancel(id);
        await runner.RootStop.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.Equal("pending", (await engine.Get(id, false)).Cancellation);
            await engine.StartNext("project-1");
            Assert.Equal(RunStatus.Queued, (await engine.Get(waiting.Id, false)).Status);
        }
        finally { release.SetResult(); }
        Assert.Equal("uncertain", (await cancelling).Cancellation);
        await factory.Restart();
        engine = factory.Core.Engine;
        await engine.StartNext("project-1");
        Assert.Equal(RunStatus.Queued, (await factory.Start("following")).Status);
        Assert.Equal(RunStatus.Queued, (await engine.Get(waiting.Id, false)).Status);
        ProjectSettings.Write(factory.Project, new ProjectSettings(OneRunAtATime: false));
        var same = factory.Request("parallel") with { Source = source, ConcurrencyKey = "same-key" };
        await Assert.ThrowsAsync<FactoryException>(() => engine.Start(factory.Load("parallel"), same, "alta-1"));
        var foreign = await engine.Start(factory.Load("parallel"),
            same with { Source = source with { Id = "12", Url = "https://example.invalid/issues/12" } }, "alta-1");
        var independent = await factory.Start("parallel");
        var locked = await factory.Start("locked");
        await factory.Until(foreign.Id, r => r.Status == RunStatus.Finished, "same key at another source is independent");
        await factory.Until(independent.Id, r => r.Status == RunStatus.Finished, "a run without source or key is independent");
        await factory.Until(locked.Id, r => r.Blocks.Single().Reason?.En.Contains("lock 'left'") == true, "only work needing a held lock waits");
        ProjectSettings.Write(factory.Project, new ProjectSettings(OneRunAtATime: true));

        var left = await Review(child[0]);
        var right = await Review(child[1]);
        var rootReview = await Review(own);
        await engine.ConfirmInvocationStopped(id, child[0].InvocationId, left);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ConfirmRootStopped(id, rootReview));
        await engine.ConfirmInvocationStopped(id, child[1].InvocationId, right);
        await using (var db = factory.Core.Store.Open())
            Assert.All(await db.Invocations.Where(i => i.RunId == id).ToListAsync(), i => Assert.True(i.LockHeld));
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.ConfirmRootStopped(id, rootReview with { OpenCalls = [] }));
        Assert.Equal(RunStatus.Queued, (await engine.Get(waiting.Id, false)).Status);
        await engine.ConfirmRootStopped(id, rootReview);
        await factory.Until(locked.Id, r => r.Status == RunStatus.Finished, "the actually held lock is released");
        await factory.Until(waiting.Id, r => r.Status == RunStatus.Running, "the preexisting queue moves on");
        var cancelled = await engine.Get(id, false);
        Assert.Equal(RunStatus.Cancelled, cancelled.Status);
        Assert.Equal("uncertain", cancelled.Cancellation);
        Assert.Contains(cancelled.Events!, e => e.Kind == "root-stop-reviewed" && e.By?.Kind == "human-stop-review" &&
            e.Detail?.Contains($"{own.Key}/0") == true);
        await using (var db = factory.Core.Store.Open())
            Assert.All(await db.Invocations.Where(i => i.RunId == id).ToListAsync(), i => Assert.False(i.LockHeld));
        // The synthetic run never made a worktree. Cleanup now reaches that normal check, not the stop fence.
        Assert.Equal("This run has no worktree.", (await Assert.ThrowsAsync<FactoryException>(() => engine.CleanupWorktree(id))).Message);
        await engine.DeleteRun(id);

        async Task<StopReview> Review(BlockExecution e)
        {
            await using var db = factory.Core.Store.Open();
            var ended = e.IsRoot ? (await db.Runs.SingleAsync(r => r.Id == id)).EndedAt
                : (await db.Invocations.SingleAsync(i => i.Id == e.InvocationId)).EndedAt;
            return new("fixture-reviewer", "Verified that this work ended.", [$"{e.Key}/0"], ended);
        }
    }

    [Fact]
    public async Task Recovery_cannot_use_an_unfinished_stop_as_proof_or_take_a_pending_error_port()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Command("boom", "exit 0"), Exit("done")], ["start.next -> boom", "boom.pass -> done"]);
        factory.Workflow("outer", [Call(), Command("handle", "exit 0")],
            ["start.next -> call", "call.done -> end", "call.error -> handle", "handle.pass -> end"]);
        var (engine, runner, id) = await Open(factory);
        await engine.EnterInvocation(runner.One("call"), default);
        var boom = runner.One("boom");
        await engine.Failed(boom, Message.Same("private child error"));
        try
        {
            await runner.Draining.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var copy = factory.File("crash.sqlite");
            var cancelCopy = factory.File("crash-cancel.sqlite");
            await using (var db = factory.Core.Store.Open())
            {
                var attempt = await db.Invocations.SingleAsync();
                Assert.Equal("pending", attempt.StopState);
                Assert.True(attempt.ErrorPortPending);
                await db.Database.ExecuteSqlAsync($"VACUUM INTO {copy}");
                await db.Database.ExecuteSqlAsync($"VACUUM INTO {cancelCopy}");
            }
            await using (var stoppedWithoutResuming = new FactoryCore(cancelCopy, factory.Alta))
            {
                var cancelled = await stoppedWithoutResuming.Engine.Cancel(id);
                Assert.Equal("uncertain", cancelled.Cancellation);
                await using var stopped = stoppedWithoutResuming.Store.Open();
                Assert.Equal("uncertain", (await stopped.Invocations.SingleAsync()).StopState);
            }
            await using (var reviewOnly = new FactoryCore(copy, factory.Alta))
            {
                var disabled = new ControlledRunner();
                reviewOnly.Engine.Runner = disabled;
                await reviewOnly.Engine.ResumeAll();
                var preview = await reviewOnly.Engine.PreviewStopReview(id, boom.InvocationId, "alta-1");
                Assert.Equal(boom.InvocationId, preview.Invocation);
                Assert.Empty(disabled.Started); // A durable uncertain stop does not redispatch affected work.
            }
            await using var recovered = new FactoryCore(copy, factory.Alta);
            var control = new ControlledRunner();
            recovered.Engine.Runner = control;
            await recovered.Engine.ResumeAll();
            var run = await recovered.Engine.Get(id, true);
            Assert.Equal(RunStatus.Blocked, run.Status);
            Assert.False(control.Has("handle"));
            await using var reopened = recovered.Store.Open();
            var uncertain = await reopened.Invocations.SingleAsync();
            Assert.Equal("uncertain", uncertain.StopState);
            Assert.False(uncertain.ErrorPortPending);
            await Assert.ThrowsAsync<InvalidOperationException>(() => recovered.Engine.PreviewInvocationRetry(id, "", "call", 0));
        }
        finally { runner.Drained.TrySetResult(false); }
    }

    private static async Task<(RunEngine Engine, ControlledRunner Runner, string Id)> Open(TestFactory factory)
    {
        var engine = factory.Core.Engine;
        var runner = new ControlledRunner();
        engine.Runner = runner;
        var run = await engine.Start(factory.Load("outer"), factory.Request("outer"), "alta-1");
        return (engine, runner, run.Id);
    }

    private static async Task WaitForStop(TestFactory factory, string scope, string state)
    {
        await using var db = factory.Core.Store.Open();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await db.Invocations.AnyAsync(i => i.Id == scope && i.StopState == state, limit.Token))
            await Task.Delay(20, limit.Token);
    }

    private static object Call() => new { id = "call", type = "flow", flow = "child", ports = new[] { "done" } };
    private static object Exit(string id) => new { id, type = "exit" };
    private static JsonElement Empty() => JsonSerializer.SerializeToElement(new { });

    private sealed class ControlledRunner : IBlockRunner
    {
        public readonly ConcurrentQueue<BlockExecution> Started = new();
        public readonly TaskCompletionSource<IReadOnlyCollection<BlockExecution>> Draining = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource RootStop = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task RootDrain { get; set; } = Task.CompletedTask;
        public void Start(BlockExecution execution) => Started.Enqueue(execution);
        public void Stop(BlockExecution execution) { }
        public Task Stop(string runId) { RootStop.TrySetResult(); return RootDrain; }
        public Task<bool> Drain(IReadOnlyCollection<BlockExecution> executions)
        {
            Draining.TrySetResult(executions);
            return Drained.Task;
        }
        public BlockExecution One(string block, int attempt = 0, string? except = null) =>
            Assert.Single(Started, e => e.BlockId == block && (except == null || e.InvocationId != except) && e.CallAttempt == attempt);
        public bool Has(string block) => Started.Any(e => e.BlockId == block);
    }

    private sealed class DropChild(IBlockRunner inner) : IBlockRunner
    {
        public readonly TaskCompletionSource<BlockExecution> Child = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Start(BlockExecution execution)
        {
            if (execution.IsRoot) inner.Start(execution);
            else Child.TrySetResult(execution);
        }
        public void Stop(BlockExecution execution) => inner.Stop(execution);
        public Task Stop(string runId) => inner.Stop(runId);
    }
}
