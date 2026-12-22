using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class InvocationLockTests
{
    [Fact]
    public async Task A_paused_lock_waiter_yields_the_queue_but_a_paused_owner_keeps_its_lease()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Wait("hold", "go"), Exit()], ["start.next -> hold", "hold.go -> done"]);
        Caller(factory, "one", "child", "shared");
        Caller(factory, "two", "child", "shared");
        Caller(factory, "three", "child", "shared");
        var one = await Start(factory, "one");
        var first = await UntilWait(factory, one.Id, "hold");
        var two = await Start(factory, "two");
        await UntilStored(factory, two.Id, i => i.Status == RunStatus.Queued && !i.LockHeld, "the second call waits");
        var person = new RunOrigin("canvas");
        await factory.Core.Engine.Pause(one.Id, by: person);
        await factory.Core.Engine.Pause(two.Id, by: person);
        await factory.Until(two.Id, r => r.Pause?.State == RunPause.Paused, "the queued caller is held");
        var three = await Start(factory, "three");
        await UntilStored(factory, three.Id, i => i.Status == RunStatus.Queued && !i.LockHeld, "the paused owner still holds the lease");
        await factory.Core.Engine.DecideInvocation(first, "go");
        await factory.Until(one.Id, r => r.Pause?.State == RunPause.Paused, "the exit is held while its attempt still owns the lease");
        await factory.Core.Engine.Unpause(one.Id, person);
        var last = await UntilWait(factory, three.Id, "hold");
        await UntilStored(factory, two.Id, i => !i.LockHeld && i.AcquiredAt == null, "the paused waiter did not get the lease");
        await factory.Core.Engine.Unpause(two.Id, person);
        await factory.Core.Engine.DecideInvocation(last, "go");
        await UntilWait(factory, two.Id, "hold");
    }

    [Fact]
    public async Task Concurrent_block_and_call_acquisition_admits_only_one_owner()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Wait("hold", "go"), Exit()], ["start.next -> hold", "hold.go -> done"]);
        Caller(factory, "scoped", "child", "racing");
        factory.Workflow("ordinary", [new { id = "work", type = "command", @lock = "racing",
            command = TestShell.Of("echo started > ordinary; while [ ! -f release ]; do sleep 0.05; done",
                "powershell -NoProfile -Command \"Set-Content ordinary started; while (!(Test-Path release)) { Start-Sleep -Milliseconds 50 }\"") }],
            ["start.next -> work", "work.pass -> end"]);
        var racers = await Task.WhenAll(Start(factory, "scoped"), factory.Start("ordinary"));
        bool scopeWon;
        try
        {
            var scope = await UntilStored(factory, racers[0].Id, i => i.LockHeld || File.Exists(factory.File("ordinary")),
                "one of the racers acquires the lock");
            scopeWon = scope.LockHeld;
            if (scopeWon)
            {
                var hold = await UntilWait(factory, racers[0].Id, "hold");
                await factory.Until(racers[1].Id, r => r.Blocks.Single().Reason?.En.Contains("lock 'racing'") == true, "ordinary block waits");
                Assert.False(File.Exists(factory.File("ordinary")));
                await factory.Core.Engine.DecideInvocation(hold, "go");
                await factory.Until(() => File.Exists(factory.File("ordinary")), "the ordinary block starts after release");
            }
            else
            {
                await factory.Until(() => File.Exists(factory.File("ordinary")), "the ordinary block won the race");
                await UntilStored(factory, racers[0].Id, i => i.Status == RunStatus.Queued && !i.LockHeld, "the call is still waiting");
            }
        }
        finally { File.WriteAllText(factory.File("release"), "go"); }
        await factory.Until(racers[1].Id, r => r.Status == RunStatus.Finished, "ordinary block finishes");
        if (!scopeWon) await factory.Core.Engine.DecideInvocation(await UntilWait(factory, racers[0].Id, "hold"), "go");
        await factory.Until(racers[0].Id, r => r.Status == RunStatus.Finished, "call finishes");
    }

    [Fact]
    public async Task Cancel_after_restart_can_prove_never_acquired_work_without_claiming_an_open_call_stopped()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => null;
        factory.Workflow("child", [Wait("hold", "go"), Exit()], ["start.next -> hold", "hold.go -> done"]);
        Caller(factory, "holder", "child", "held");
        var owner = await Start(factory, "holder");
        await UntilWait(factory, owner.Id, "hold");
        factory.Workflow("waiting", [Call("child", "held", null), Agent("agent", "External work.")],
            ["start.next -> call", "start.next -> agent", "call.done -> end", "agent.next -> end"]);
        var waiting = await Start(factory, "waiting");
        await UntilStored(factory, waiting.Id, i => i.Status == RunStatus.Queued && i.AcquiredAt == null, "call is waiting");
        await factory.Until(() => factory.Alta.Ids.Length == 1, "the parallel root agent started");
        await factory.Restart();
        var cancelled = await factory.Core.Engine.Cancel(waiting.Id);
        Assert.Equal("uncertain", cancelled.Cancellation);
        var scope = await UntilStored(factory, waiting.Id, i => i.StopState == "confirmed" && !i.LockHeld, "never-acquired request is confirmed");
        Assert.Null(scope.AcquiredAt);
        await using var db = factory.Core.Store.Open();
        Assert.True(await db.CallsIn(waiting.Id, "").AnyAsync(c => c.Name == "agent.work" && c.EndedAt == null));
    }

    [Fact]
    public async Task A_decision_at_the_deadline_or_on_an_already_consumed_bookmark_is_refused()
    {
        var clock = new ManualClock();
        await using var factory = new TestFactory(clock);
        factory.Workflow("child", [Wait("hold", "go"), Exit()], ["start.next -> hold", "hold.go -> done"]);
        Caller(factory, "timed", "child", null, "00:01:00");
        Caller(factory, "untimed", "child", null);
        var timed = await Start(factory, "timed");
        var afterDeadline = await UntilWait(factory, timed.Id, "hold");
        clock.Advance(TimeSpan.FromMinutes(1), fire: false);
        var engine = factory.Core.Engine;
        var refused = await Assert.ThrowsAsync<FactoryException>(() => engine.DecideInvocation(afterDeadline, "go"));
        Assert.Contains("deadline expired", refused.Message);
        await Assert.ThrowsAsync<FactoryException>(() => engine.DecideInvocation(afterDeadline, "go"));
        var untimed = await Start(factory, "untimed");
        var open = await UntilWait(factory, untimed.Id, "hold");
        var decisions = await Task.WhenAll(Decide(), Decide());
        Assert.Equal(1, decisions.Count(accepted => accepted));
        await using var db = factory.Core.Store.Open();
        Assert.False(await db.Events.AnyAsync(e => e.RunId == timed.Id && e.Kind == "decide"));
        Assert.Equal(1, await db.Events.CountAsync(e => e.RunId == untimed.Id && e.Kind == "decide"));

        async Task<bool> Decide()
        {
            try { await engine.DecideInvocation(open, "go"); return true; }
            catch (FactoryException) { return false; }
        }
    }

    [Fact]
    public async Task Root_stop_after_restart_distinguishes_an_unacquired_waiter_from_open_work()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => null;
        factory.Workflow("child", [Wait("hold", "go"), Exit()], ["start.next -> hold", "hold.go -> done"]);
        Caller(factory, "owner", "child", "held");
        var owner = await Start(factory, "owner");
        await UntilWait(factory, owner.Id, "hold");
        factory.Workflow("waiting", [Call("child", "held", null), Agent("agent", "External work.")],
            ["start.next -> call", "start.next -> agent", "call.done -> end", "agent.next -> end"]);
        var waiting = await Start(factory, "waiting");
        await UntilStored(factory, waiting.Id, i => i.Status == RunStatus.Queued && i.AcquiredAt == null, "call is waiting");
        await factory.Until(() => factory.Alta.Ids.Length == 1, "the parallel root agent started");
        await factory.Restart();
        var cancelled = await factory.Core.Engine.Cancel(waiting.Id);
        Assert.Equal("uncertain", cancelled.Cancellation);
        var scope = await UntilStored(factory, waiting.Id, i => i.StopState == "confirmed" && !i.LockHeld, "never-acquired request is confirmed");
        Assert.Null(scope.AcquiredAt);
        await using var db = factory.Core.Store.Open();
        Assert.True(await db.CallsIn(waiting.Id, "").AnyAsync(c => c.Name == "agent.work" && c.EndedAt == null));
    }

    [Fact]
    public async Task Held_and_waiting_calls_survive_reload_and_share_the_name_with_an_ordinary_block()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => null;
        factory.Workflow("holder-child", [Agent("agent", "Test agent."), Wait("human", "go"), Exit()],
            ["start.next -> agent", "agent.next -> human", "human.go -> done"]);
        factory.Workflow("waiting-child", [Wait("second", "go"), Exit()], ["start.next -> second", "second.go -> done"]);
        Caller(factory, "one", "holder-child", "shared");
        Caller(factory, "two", "waiting-child", "shared");
        factory.Workflow("ordinary", [new { id = "work", type = "command", @lock = "shared", command = "echo ordinary > ordinary" }],
            ["start.next -> work", "work.pass -> end"]);
        factory.Workflow("independent", [new { id = "work", type = "command", @lock = "different", command = "echo independent > independent" }],
            ["start.next -> work", "work.pass -> end"]);

        var first = await Start(factory, "one");
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the first child agent is in progress");
        var second = await Start(factory, "two");
        await UntilStored(factory, second.Id, i => i.Status == RunStatus.Queued && !i.LockHeld, "second call is durably queued");
        var ordinary = await factory.Start("ordinary");
        await factory.Until(ordinary.Id, r => r.Blocks.Single().Reason?.En.Contains("lock 'shared'") == true, "ordinary block waits on the same name");
        var independent = await factory.Start("independent");
        await factory.Until(independent.Id, r => r.Status == RunStatus.Finished, "another name is not blocked");
        Assert.False(File.Exists(factory.File("ordinary")));

        factory.Alta.Say(Assert.Single(factory.Alta.Ids), Result("next"));
        var human = await UntilWait(factory, first.Id, "human");
        await UntilStored(factory, first.Id, i => i.LockHeld, "the human wait still holds ownership");
        await factory.Restart();
        // Recovery restores both queues. The saved owner must still win regardless of redispatch order.
        await factory.Until(ordinary.Id, r => r.Blocks.Single().Reason?.En.Contains("lock 'shared'") == true, "ordinary recovery sees the saved owner");
        Assert.False(File.Exists(factory.File("ordinary")));
        var engine = factory.Core.Engine;
        await engine.DecideInvocation(human, "go");
        var secondWait = await UntilWait(factory, second.Id, "second");
        await UntilStored(factory, second.Id, i => i.LockHeld && i.Status == RunStatus.Running, "the older saved waiter acquires next");
        Assert.False(File.Exists(factory.File("ordinary")));
        await engine.DecideInvocation(secondWait, "go");
        await factory.Until(ordinary.Id, r => r.Status == RunStatus.Finished, "ordinary work starts after the second release");
        Assert.True(File.Exists(factory.File("ordinary")));
        Assert.Single(factory.Alta.Ids); // Resuming the held human wait did not start the agent again.
    }

    [Fact]
    public async Task Timeout_keeps_the_lease_when_agent_work_is_unconfirmed_even_after_another_restart()
    {
        var clock = new ManualClock();
        await using var factory = new TestFactory(clock);
        factory.Alta.Answer = _ => null;
        factory.Workflow("child", [Agent("agent", "Test agent."), Exit()], ["start.next -> agent", "agent.next -> done"]);
        Caller(factory, "timed", "child", "shared", "00:02:00");
        factory.Workflow("ordinary", [new { id = "work", type = "command", @lock = "shared", command = "echo released > released" }],
            ["start.next -> work", "work.pass -> end"]);
        var run = await Start(factory, "timed");
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the agent work is recorded");
        var scope = await UntilStored(factory, run.Id, i => i.LockHeld && i.AcquiredAt != null, "lock acquired");
        Assert.Equal(scope.AcquiredAt!.Value.AddMinutes(2), scope.Deadline);
        var ordinary = await factory.Start("ordinary");
        await factory.Until(ordinary.Id, r => r.Blocks.Single().Reason?.En.Contains("lock 'shared'") == true, "ordinary work queued at lock");
        // The entire deadline can elapse while the service is down. Neither the empty worker list nor recovery is proof.
        await factory.Restart(beforeResume: _ => clock.Advance(TimeSpan.FromMinutes(3)));
        await UntilStored(factory, run.Id, i => i.StopState == "uncertain" && i.LockHeld, "expired call retains uncertain ownership");
        Assert.False(File.Exists(factory.File("released")));
        await factory.Restart();
        await UntilStored(factory, run.Id, i => i.StopState == "uncertain" && i.LockHeld, "restart did not release uncertain ownership");
        Assert.False(File.Exists(factory.File("released")));
        await using (var db = factory.Core.Store.Open())
        {
            var open = await db.CallsIn(run.Id, scope.Id).Where(c => c.EndedAt == null).Select(c => c.Key).ToArrayAsync();
            var stopped = await db.Invocations.SingleAsync(i => i.Id == scope.Id);
            Assert.NotEmpty(open);
            await factory.Core.Engine.ConfirmInvocationStopped(run.Id, scope.Id, new("fixture-reviewer", "I verified that the agent task ended.", open, stopped.EndedAt));
        }
        await factory.Until(ordinary.Id, r => r.Status == RunStatus.Finished, "reviewed stop releases the lock");
        Assert.Equal(RunStatus.Blocked, (await factory.Core.Engine.Get(run.Id, true)).Status);
        Assert.True(File.Exists(factory.File("released")));
    }

    [Fact]
    public async Task A_waiting_calls_deadline_starts_at_acquisition_not_when_it_queued()
    {
        var clock = new ManualClock();
        await using var factory = new TestFactory(clock);
        factory.Workflow("child", [Wait("hold", "go"), Exit()], ["start.next -> hold", "hold.go -> done"]);
        Caller(factory, "first", "child", "shared");
        Caller(factory, "second", "child", "shared", "00:01:00");
        var first = await Start(factory, "first");
        var hold = await UntilWait(factory, first.Id, "hold");
        var second = await Start(factory, "second");
        var queued = await UntilStored(factory, second.Id, i => i.Status == RunStatus.Queued, "second scope waiting for the lock");
        Assert.Null(queued.AcquiredAt);
        Assert.Null(queued.Deadline);
        clock.Advance(TimeSpan.FromHours(2));
        await factory.Core.Engine.EnforceDeadline(second.Id, queued.Id);
        await factory.Core.Engine.DecideInvocation(hold, "go");
        await UntilWait(factory, second.Id, "hold");
        var acquired = await UntilStored(factory, second.Id, i => i.LockHeld, "waiting call acquired lock after two hours");
        Assert.Equal(clock.GetUtcNow().UtcDateTime, acquired.AcquiredAt);
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddMinutes(1), acquired.Deadline);
        clock.Advance(TimeSpan.FromMinutes(1));
        await UntilStored(factory, second.Id, i => i.StopState == "confirmed" && !i.LockHeld, "timed-out human wait stopped and released");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_the_owning_scope_of_the_earliest_deadline_times_out(bool outerFirst)
    {
        var clock = new ManualClock();
        await using var factory = new TestFactory(clock);
        factory.Workflow("leaf", [Wait("hold", "go"), Exit()], ["start.next -> hold", "hold.go -> done"]);
        factory.Workflow("child",
            [Call("leaf", null, outerFirst ? "00:05:00" : "00:01:00"), Exit()],
            ["start.next -> call", "call.done -> done", "call.error -> done"]);
        Caller(factory, "outer", "child", "shared", outerFirst ? "00:01:00" : "00:05:00");
        var run = await Start(factory, "outer");
        var hold = await UntilWait(factory, run.Id, "hold");
        var outer = await UntilStored(factory, run.Id, i => i.ParentId == "" && i.LockHeld, "outer owns the lock");
        var inner = await UntilStored(factory, run.Id, i => i.Id == hold.InvocationId, "inner recorded");
        Assert.Equal(clock.GetUtcNow().UtcDateTime.AddMinutes(1), inner.Deadline);
        clock.Advance(TimeSpan.FromMinutes(1));
        await UntilStored(factory, run.Id, i => i.Id == outer.Id && !i.LockHeld, "scope finished stopping or returned");

        await using var db = factory.Core.Store.Open();
        var expired = await db.Events.SingleAsync(e => e.RunId == run.Id && e.Kind == "invocation-timeout");
        Assert.Equal(outerFirst ? outer.Id : inner.Id, expired.InvocationId);
        var root = await factory.Core.Engine.Get(run.Id, true);
        Assert.Equal(outerFirst ? RunStatus.Blocked : RunStatus.Finished, root.Status);
    }

    private static object Exit() => new { id = "done", type = "exit" };
    private static object Call(string child, string? name, string? timeout) =>
        new { id = "call", type = "flow", flow = child, ports = new[] { "done" }, @lock = name, timeout };
    private static void Caller(TestFactory factory, string name, string child, string? @lock, string? timeout = null) =>
        factory.Workflow(name, [Call(child, @lock, timeout)], ["start.next -> call", "call.done -> end"]);
    private static Task<RunInfo> Start(TestFactory factory, string workflow) =>
        factory.Core.Engine.Start(factory.Load(workflow), factory.Request(workflow), "alta-1");

    private static async Task<FlowInvocationRow> UntilStored(TestFactory factory, string runId, Func<FlowInvocationRow, bool> predicate, string what)
    {
        await using var db = factory.Core.Store.Open();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                var rows = await db.Invocations.AsNoTracking().Where(i => i.RunId == runId).ToListAsync(limit.Token);
                if (rows.FirstOrDefault(predicate) is { } row) return row;
                await Task.Delay(20, limit.Token);
            }
        }
        catch (OperationCanceledException) { throw new TimeoutException(what); }
    }

    private static async Task<BlockExecution> UntilWait(TestFactory factory, string runId, string block)
    {
        await using var db = factory.Core.Store.Open();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var row = await db.Blocks.AsNoTracking().SingleOrDefaultAsync(b => b.RunId == runId && b.InvocationId != "" && b.BlockId == block &&
                b.Status == BlockStatus.Waiting, limit.Token);
            if (row != null) return BlockExecution.Of(row);
            await Task.Delay(20, limit.Token);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long ticks = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc).Ticks;
        private readonly Lock gate = new();
        private readonly List<ManualTimer> timers = [];
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            lock (gate) timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan time, bool fire = true)
        {
            Interlocked.Add(ref ticks, time.Ticks);
            if (!fire) return;
            ManualTimer[] ready;
            lock (gate)
            {
                var now = GetUtcNow();
                ready = timers.Where(t => t.Due <= now).ToArray();
                foreach (var timer in ready) timer.Due = null;
            }
            foreach (var timer in ready) timer.Fire();
        }

        private sealed class ManualTimer(ManualClock clock, Action fire) : ITimer
        {
            public DateTimeOffset? Due { get; set; }
            public void Fire() => fire();
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Assert.Equal(Timeout.InfiniteTimeSpan, period);
                lock (clock.gate)
                {
                    if (!clock.timers.Contains(this)) return false;
                    Due = dueTime is { Ticks: > 0 } ? clock.GetUtcNow() + dueTime : null;
                }
                if (dueTime == TimeSpan.Zero) _ = Task.Run(fire);
                return true;
            }
            public void Dispose()
            {
                lock (clock.gate) clock.timers.Remove(this);
            }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
