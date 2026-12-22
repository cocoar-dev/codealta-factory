using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class InvocationHandoverTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Internal_waits_protect_handover_and_only_the_root_transfers_the_worktree(bool delegated)
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Command("prepare", "echo changed > child.txt"), Agent("inspect", "Private inspection."),
                new { id = "post", type = "comment", marker = "fixture", body = "{inspect.summary}" },
                new { id = "approval", type = "wait", decisionMode = delegated ? "agent" : "manual", ports = new[] { "approve" } },
                new { id = "done", type = "exit" }],
            ["start.next -> prepare", "prepare.pass -> inspect", "inspect.next -> post", "post.next -> approval", "approval.approve -> done"]);
        factory.Workflow("outer", new { worktree = true, keepWorktree = true },
            [new { id = "call", type = "flow", flow = "child", ports = new[] { "done" }, @lock = "fixture" }],
            ["start.next -> call", "call.done -> end"]);
        factory.Workflow("next", new { worktree = true, keepWorktree = true }, [Agent("read", "Read the handover.")],
            ["start.next -> read", "read.next -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "fixture only");
        factory.Alta.Answer = r => r.Title.Contains("/acceptance", StringComparison.Ordinal)
            ? """{"escalate":true,"note":"PRIVATE ESCALATION DETAIL"}""" : r.Prompt.Contains("Read the handover.") ? Result("next") : null;
        var source = new RunSource("issue", "11", "Fixture", "https://example.invalid/issues/11", null, [], []);
        var engine = factory.Core.Engine;
        var original = await engine.Start(factory.Load("outer"), factory.Request("outer") with { Source = source }, "alta-1");
        await factory.Until(() => factory.Alta.Ids.Length == 1, "the scoped agent is working");
        var next = factory.Load("next");
        var folder = WorkflowFiles.FolderOf(factory.Project, "next");
        var address = factory.Request("next").Workflow;
        var busy = await engine.ContinuePreview(original.Id, address, folder, next, [], by: new("canvas"), migrate: true);
        Assert.NotNull(busy.Refused);
        Assert.DoesNotContain("inspect", busy.Refused.En);
        await Assert.ThrowsAsync<FactoryException>(() => engine.Checkpoint(original.Id));

        factory.Alta.Say(Assert.Single(factory.Alta.Ids), Result("next", "PRIVATE CHILD RESULT"));
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
        {
            await using var db = factory.Core.Store.Open();
            while (!await db.Blocks.AnyAsync(b => b.RunId == original.Id && b.BlockId == "approval" && b.Status == BlockStatus.Waiting, limit.Token))
                await Task.Delay(20, limit.Token);
        }
        await factory.Until(original.Id, r => r.Checkpoints is { Length: > 0 }, "the internal human wait permits a root checkpoint");
        var denied = await engine.ContinuePreview(original.Id, address, folder, next, [], by: new("agent"), migrate: true);
        Assert.Contains("A person decides at 'call'", denied.Refused?.En);
        var preview = await engine.ContinuePreview(original.Id, address, folder, next, [], by: new("canvas"), migrate: true);
        Assert.Null(preview.Refused);
        Assert.True(preview.NeedsEffects);
        Assert.Contains(preview.Done, e => e.Block == "call" && e.Type.Contains("comment"));
        Assert.Contains("call", preview.UnclearRan);
        var shown = System.Text.Json.JsonSerializer.Serialize(preview, WorkflowDefinition.Json);
        Assert.DoesNotContain("PRIVATE CHILD RESULT", shown);
        Assert.DoesNotContain("PRIVATE ESCALATION DETAIL", shown);
        var nested = await engine.ContinuePreview(original.Id, original.Workflow, WorkflowFiles.FolderOf(factory.Project, "outer"),
            factory.Load("outer"), [], null, new("canvas"));
        Assert.Contains(nested.Possible, e => e.Block == "call" && e.Type == "comment");
        Assert.Contains("call", nested.Unclear);
        Assert.True(nested.NeedsEffects);
        var request = new ContinueRunRequest(original.Id, address, "Continue the root", preview.Confirmation, Origin: new("canvas"), Migrate: true);
        await Assert.ThrowsAsync<FactoryException>(() => engine.Continue(request, next, folder, "alta-1"));
        var continued = await engine.Continue(request with { AllowEffects = true }, next, folder, "alta-1");
        continued = await factory.Until(continued.Id, r => r.Status == RunStatus.Finished, "the flat successor finishes");
        var old = await engine.Get(original.Id, true);
        Assert.Equal(continued.Id, old.ContinuedBy);
        Assert.Equal(original.Id, continued.Continues);
        Assert.Equal(old.Worktree, continued.Worktree);
        Assert.True(Directory.Exists(continued.Worktree));
        Assert.Contains("child.txt", Directory.GetFiles(continued.Worktree!).Select(Path.GetFileName));
        var prompt = Assert.Single(factory.Alta.Sent, s => s.Request.Prompt.Contains("Read the handover.")).Request.Prompt;
        Assert.Contains(original.Id, prompt);
        Assert.Contains("Check for other possible outward effects before repeating: call", prompt);
        Assert.DoesNotContain("PRIVATE CHILD RESULT", prompt);
        Assert.DoesNotContain("PRIVATE ESCALATION DETAIL", prompt);
        await using var journal = factory.Core.Store.Open();
        var scope = await journal.Invocations.SingleAsync(i => i.RunId == original.Id);
        Assert.Equal(RunStatus.Cancelled, scope.Status);
        Assert.False(scope.LockHeld);
        Assert.All(await journal.Blocks.Where(b => b.RunId == original.Id && b.Session != null).Select(b => b.Session!).ToListAsync(),
            session => Assert.Contains(session, factory.Alta.Archived));
        Assert.Single(factory.Alta.Comments);
    }

    [Fact]
    public async Task Scoped_restart_keeps_an_uncertain_root_without_a_replacement()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Agent("slow", "Working."), new { id = "done", type = "exit" }],
            ["start.next -> slow", "slow.next -> done"]);
        factory.Workflow("outer", [new { id = "call", type = "flow", flow = "child", ports = new[] { "done" } }],
            ["start.next -> call", "call.done -> end"]);
        var engine = factory.Core.Engine;
        var original = await engine.Start(factory.Load("outer"), factory.Request("outer"), "alta-1");
        await factory.Until(() => factory.Alta.Ids.Length == 1, "the external agent has an unanswered call");
        factory.Workflow("outer", [Wait("safe", "go")], ["start.next -> safe", "safe.go -> end"]);
        var replacement = factory.Request("outer") with { RestartOf = original.Id };
        await Assert.ThrowsAsync<FactoryException>(() => engine.Restart(original.Id, factory.Load("outer"), replacement, "alta-1"));
        var stopped = Assert.Single(await engine.List(replacement.Project));
        Assert.Equal(original.Id, stopped.Id);
        Assert.Equal(RunStatus.Cancelled, stopped.Status);
        Assert.Equal("uncertain", stopped.Cancellation);
        Assert.Null(stopped.RestartedBy);
        var sweep = await factory.Core.Retention.Sweep(replacement.Project, 0);
        Assert.Equal([original.Id], sweep.Kept);
        Assert.Empty(sweep.Removed);
        Assert.Empty(factory.Alta.Archived);
    }

    [Fact]
    public async Task A_delayed_recovered_leaf_start_cannot_run_after_cancel()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Command("effect", TestShell.Of("echo unsafe > marker", "echo unsafe>marker")), new { id = "done", type = "exit" }],
            ["start.next -> effect", "effect.pass -> done"]);
        factory.Workflow("outer", [new { id = "call", type = "flow", flow = "child", ports = new[] { "done" } }],
            ["start.next -> call", "call.done -> end"]);
        var core = factory.Core;
        var delayed = new HoldLeaf(core.Runner);
        core.Engine.Runner = delayed;
        var original = await core.Engine.Start(factory.Load("outer"), factory.Request("outer"), "alta-1");
        var stale = await delayed.Leaf.Task.WaitAsync(TimeSpan.FromSeconds(15));
        HoldLeaf recovered = null!;
        await factory.Restart(beforeResume: next => next.Engine.Runner = recovered = new HoldLeaf(next.Runner));
        core = factory.Core;
        Assert.Equal(stale, await recovered.Leaf.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.False(File.Exists(factory.File("marker")));
        await using (var db = core.Store.Open()) Assert.Empty(await db.Calls.ToListAsync());
        await core.Engine.Cancel(original.Id);
        core.Runner.Start(stale);
        await factory.Until(() => !core.Runner.IsActive(stale), "the stale dispatch exits without starting work");
        await core.Engine.ResumeAll();
        await using var saved = core.Store.Open();
        Assert.Empty(await saved.Calls.ToListAsync());
        Assert.False(File.Exists(factory.File("marker")));
    }

    private sealed class HoldLeaf(IBlockRunner inner) : IBlockRunner
    {
        public readonly TaskCompletionSource<BlockExecution> Leaf = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Start(BlockExecution execution)
        {
            if (execution.IsRoot) inner.Start(execution);
            else Leaf.TrySetResult(execution);
        }
        public void Stop(BlockExecution execution) => inner.Stop(execution);
        public Task Stop(string runId) => inner.Stop(runId);
    }
}
