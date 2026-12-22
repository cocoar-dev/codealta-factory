using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class InvocationBlockRetryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_person_can_start_the_exact_subflow_round_its_return_limit_never_began(bool nested)
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [Wait("gate", "fail", "pass"), new { id = "fail", type = "exit" }, new { id = "pass", type = "exit" }],
            ["start.next -> gate", "gate.fail -> fail", "gate.pass -> pass"]);
        var ended = nested ? "done" : "end";
        object[] blocks =
        [
            new { id = "gates", type = "flow", flow = "leaf", @lock = "gates", ports = new[] { "pass", "fail" } },
            Command("fix", "echo repaired"),
            .. nested ? [new { id = "done", type = "exit" }] : Array.Empty<object>()
        ];
        factory.Workflow(nested ? "middle" : "outer", new { maxReturns = 1 }, blocks,
            ["start.next -> gates", "gates.fail -> fix", "fix.pass -> gates", $"gates.pass -> {ended}"]);
        if (nested) factory.Workflow("outer", [new { id = "call", type = "flow", flow = "middle", ports = new[] { "done" } }],
            ["start.next -> call", "call.done -> end"]);
        var engine = factory.Core.Engine;
        var run = await factory.Start("outer");
        for (var round = 0; round < 2; round++)
            await engine.DecideInvocation(BlockExecution.Of(await WaitingGate(round)), "fail");
        var stopped = await factory.Until(run.Id, r => nested ? r.Invocations is [{ StopState: "confirmed" }]
            : r.Blocks.Any(b => b is { Block: "gates", Round: 2, Status: BlockStatus.Failed, NotRun: true }),
            "the return limit stops the new caller before it can enter");
        var parent = nested ? Assert.Single(stopped.Invocations!).Id : "";
        var step = new InvocationBlockRef(parent, "gates", 2, 0);
        var preview = nested ? await engine.ReviewInvocationRetry(run.Id, parent, step, "alta-1") : null;
        await CheckAttempts(0);
        foreach (var by in new RunOrigin?[] { null, new("agent") })
            Assert.Contains("a person", (await Assert.ThrowsAsync<FactoryException>(() => Retry(by))).Text.En);
        await CheckAttempts(0);
        await Retry(new("canvas"));
        var third = await WaitingGate(2);
        await CheckAttempts(1);
        await Assert.ThrowsAsync<FactoryException>(() => Retry(new("canvas")));
        await engine.DecideInvocation(BlockExecution.Of(third), "pass");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the only new attempt returns normally");
        await CheckAttempts(1);

        Task Retry(RunOrigin? by) => nested
            ? engine.ReviewInvocationRetry(run.Id, parent, step, "alta-1", preview!.Confirmation, by)
            : engine.Retry(run.Id, "gates", by: by, round: 2);

        async Task CheckAttempts(int expected)
        {
            await using var db = factory.Core.Store.Open();
            var attempts = await db.Invocations.Where(i => i.RunId == run.Id && i.ParentId == parent && i.BlockId == "gates").ToListAsync();
            Assert.Equal(2 + expected, attempts.Count);
            Assert.All(attempts, attempt => Assert.Equal(0, attempt.Attempt));
            Assert.Equal(expected, attempts.Count(attempt => attempt.Round == 2));
        }

        async Task<BlockRow> WaitingGate(int round)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                await using var db = factory.Core.Store.Open();
                var row = await (from call in db.Invocations.AsNoTracking()
                    join block in db.Blocks.AsNoTracking() on call.Id equals block.InvocationId
                    where call.RunId == run.Id && call.BlockId == "gates" && call.Round == round &&
                        block.RunId == run.Id && block.BlockId == "gate" && block.Status == BlockStatus.Waiting
                    select block).SingleOrDefaultAsync(timeout.Token);
                if (row != null) return row;
                await Task.Delay(20, timeout.Token);
            }
        }
    }

    [Fact]
    public async Task Only_a_person_can_retry_a_child_round_stopped_by_a_return_limit()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", new { maxReturns = 1 }, [Wait("owner", "again", "leave"), new { id = "done", type = "exit" }],
            ["start.next -> owner", "owner.again -> owner", "owner.leave -> done"]);
        factory.Workflow("outer", [new { id = "call", type = "flow", flow = "child", ports = new[] { "done" } }],
            ["start.next -> call", "call.done -> end"]);
        var engine = factory.Core.Engine;
        var run = await factory.Start("outer");
        for (var round = 0; round < 2; round++)
        {
            await factory.Until(run.Id, r => r.Invocations is [{ NeedsInput: true }], "the child waits");
            await using var db = factory.Core.Store.Open();
            var row = await db.Blocks.AsNoTracking().SingleAsync(b => b.RunId == run.Id && b.InvocationId != "" && b.Round == round);
            await engine.DecideInvocation(BlockExecution.Of(row), "again");
        }
        await factory.Until(run.Id, r => r.Invocations is [{ StopState: "confirmed" }], "the failed attempt is stopped");
        var blocked = (await engine.Get(run.Id, false)).Invocations![0];
        var step = new InvocationBlockRef(blocked.Id, "owner", 2, blocked.Attempt);
        var preview = await engine.ReviewInvocationRetry(run.Id, blocked.Id, step, "alta-1");
        foreach (var by in new RunOrigin?[] { null, new("agent"), new("unknown") })
            Assert.Contains("a person", (await Assert.ThrowsAsync<FactoryException>(() =>
                engine.ReviewInvocationRetry(run.Id, blocked.Id, step, "alta-1", preview.Confirmation, by))).Text.En);
        await engine.ReviewInvocationRetry(run.Id, blocked.Id, step, "alta-1", preview.Confirmation, new("canvas"));
        var detail = await engine.InvocationDetails(run.Id, blocked.Id, "alta-1");
        Assert.Contains(detail.Steps, item => item.Block is { Round: 2, Status: BlockStatus.Waiting, NotRun: false });
    }

    [Fact]
    public async Task Internal_retry_keeps_confirmed_calls_and_the_parent_attempt_but_fences_old_callbacks()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Script("step"), new { id = "done", type = "exit" }],
            ["start.next -> step", "step.next -> done"], ("step.ts", $$"""
                import * as cli from 'cli';
                await cli.Run("{{TestShell.Of("echo once >> effects", "echo once>>effects")}}");
                const check = await cli.Run("{{TestShell.Exists("ready")}}");
                if (check.ExitCode !== 0) throw new Error("not ready");
                export const result = {port: "next", output: {summary: "ready"} };
                """));
        factory.Workflow("outer", [new { id = "call", type = "flow", flow = "child", ports = new[] { "done" } }],
            ["start.next -> call", "call.done -> end"]);
        var core = factory.Core;
        var deferred = new DeferRetry(core.Runner);
        core.Engine.Runner = deferred;
        var run = await core.Engine.Start(factory.Load("outer"), factory.Request("outer"), "alta-1");
        BlockExecution previous;
        await using (var db = core.Store.Open())
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!await db.Invocations.AnyAsync(i => i.RunId == run.Id && i.StopState == "confirmed", timeout.Token))
                await Task.Delay(20, timeout.Token);
            previous = BlockExecution.Of(await db.Blocks.AsNoTracking().SingleAsync(b => b.RunId == run.Id && b.BlockId == "step"));
        }
        Assert.Equal(["once"], File.ReadAllLines(factory.File("effects")));
        File.WriteAllText(factory.File("ready"), "go");
        var preview = await core.Engine.PreviewInvocationBlockRetry(previous);
        Assert.Equal($"{previous.Key}/2", Assert.Single(preview.Replays));
        await Assert.ThrowsAsync<InvalidOperationException>(() => core.Engine.RetryInvocationBlock(previous));
        await using (var db = core.Store.Open())
        {
            var ended = await db.Invocations.SingleAsync(i => i.RunId == run.Id);
            ended.EndedAt = ended.EndedAt!.Value.AddSeconds(1); // The stop evidence changed after the review.
            await db.SaveChangesAsync();
        }
        Assert.Contains("review changed", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            core.Engine.RetryInvocationBlock(previous, preview.Confirmation))).Message);
        Assert.False(deferred.Work.Task.IsCompleted);
        Assert.Equal(["once"], File.ReadAllLines(factory.File("effects")));
        await core.Engine.RetryInvocationBlock(previous, (await core.Engine.PreviewInvocationBlockRetry(previous)).Confirmation);
        var current = await deferred.Work.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(previous.Key, current.Key);
        Assert.Equal(previous.BookmarkId, current.BookmarkId);
        Assert.NotEqual(previous.WorkGeneration, current.WorkGeneration);
        await core.Engine.Completed(previous, "next", JsonSerializer.SerializeToElement("stale"));
        await using (var db = core.Store.Open())
        {
            var pending = await db.Blocks.AsNoTracking().SingleAsync(b => b.RunId == run.Id && b.BlockId == "step");
            Assert.Equal(BlockStatus.Running, pending.Status);
            Assert.Null(pending.Output);
            Assert.Equal(0, (await db.Invocations.SingleAsync(i => i.RunId == run.Id)).Attempt);
        }
        core.Runner.Start(current);
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the current generation returns on the original caller bookmark");
        Assert.Equal(["once"], File.ReadAllLines(factory.File("effects")));
        await using var log = core.Store.Open();
        Assert.Single(await log.Invocations.Where(i => i.RunId == run.Id).ToListAsync());
        Assert.True(await log.Calls.AnyAsync(c => c.Key == $"{previous.Key}/2/retired-0" && c.Result != null));
        Assert.True(await log.Calls.AnyAsync(c => c.Key == $"{previous.Key}/2" && c.Result != null));
    }

    [Theory]
    [InlineData("unanswered", "Unanswered work")]
    [InlineData("green", "fresh revision verification")]
    [InlineData("held", "cannot be reacquired")]
    public async Task Internal_retry_refuses_unsafe_reuse_or_a_conflicting_lock(string scenario, string message)
    {
        await using var factory = new TestFactory();
        object step = scenario == "green"
            ? new { id = "step", type = "checks", checks = new[] { new { name = "test", command = "exit 0" } } }
            : Command("step", "exit 0");
        factory.Workflow("child", [step, new { id = "done", type = "exit" }], ["start.next -> step", "step.pass -> done"]);
        factory.Workflow("outer", [new { id = "call", type = "flow", flow = "child", ports = new[] { "done" }, @lock = "held" }],
            ["start.next -> call", "call.done -> end"]);
        var core = factory.Core;
        var hold = new HoldStep(core.Runner);
        core.Engine.Runner = hold;
        var run = await core.Engine.Start(factory.Load("outer"), factory.Request("outer"), "alta-1");
        var work = await hold.Work.Task.WaitAsync(TimeSpan.FromSeconds(10));
        if (scenario != "held")
        {
            await using var db = core.Store.Open();
            db.Calls.Add(new CallRow
            {
                Key = $"{work.Key}/0", RunId = run.Id, InvocationId = work.InvocationId, Name = "cli.run",
                Result = scenario == "green" ? """{"exitCode":0}""" : null,
                EndedAt = scenario == "green" ? DateTime.UtcNow : null
            });
            await db.SaveChangesAsync();
        }
        await core.Engine.Failed(work, Factory.Contracts.Message.Same("controlled block failure"));
        await using (var db = core.Store.Open())
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (!await db.Invocations.AnyAsync(i => i.RunId == run.Id && (i.StopState == "confirmed" || i.StopState == "uncertain"), timeout.Token))
                await Task.Delay(20, timeout.Token);
            if (scenario == "unanswered")
            {
                var scope = await db.Invocations.AsNoTracking().SingleAsync();
                await core.Engine.ConfirmInvocationStopped(run.Id, scope.Id,
                    new("reviewer", "Verified its stop, not its result.", [$"{work.Key}/0"], scope.EndedAt));
            }
        }
        if (scenario == "held")
        {
            var preview = await core.Engine.PreviewInvocationBlockRetry(work);
            await using var competing = await core.Engine.AcquireBlockLock("project-1", "held", new("competitor", "work", 0), default);
            Assert.Contains(message, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                core.Engine.RetryInvocationBlock(work, preview.Confirmation))).Message);
        }
        else Assert.Contains(message, (await Assert.ThrowsAsync<InvalidOperationException>(() => core.Engine.PreviewInvocationBlockRetry(work))).Message);
        await using var saved = core.Store.Open();
        Assert.Equal(0, (await saved.Blocks.SingleAsync(b => b.BlockId == "step")).WorkGeneration);
    }

    private sealed class HoldStep(IBlockRunner inner) : IBlockRunner
    {
        public readonly TaskCompletionSource<BlockExecution> Work = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Start(BlockExecution execution)
        {
            if (execution.BlockId == "step") Work.TrySetResult(execution);
            else inner.Start(execution);
        }
        public void Stop(BlockExecution execution) => inner.Stop(execution);
        public Task Stop(string runId) => inner.Stop(runId);
        public Task<bool> Drain(IReadOnlyCollection<BlockExecution> executions) => inner.Drain(executions);
    }

    private sealed class DeferRetry(IBlockRunner inner) : IBlockRunner
    {
        public readonly TaskCompletionSource<BlockExecution> Work = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Start(BlockExecution execution)
        {
            if (execution.WorkGeneration == 0) inner.Start(execution);
            else Work.TrySetResult(execution);
        }
        public void Stop(BlockExecution execution) => inner.Stop(execution);
        public Task Stop(string runId) => inner.Stop(runId);
        public Task<bool> Drain(IReadOnlyCollection<BlockExecution> executions) => inner.Drain(executions);
    }
}
