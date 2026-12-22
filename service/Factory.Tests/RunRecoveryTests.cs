using System.Text.Json;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class RunRecoveryTests
{
    [Fact]
    public async Task A_failed_recovery_is_retried_and_only_one_attempt_restores_the_deadline()
    {
        var clock = new OneFailureClock();
        await using var factory = new TestFactory(clock);
        factory.Workflow("leaf", [Wait("gate", "ok"), new { id = "done", type = "exit" }],
            ["start.next -> gate", "gate.ok -> done"]);
        factory.Workflow("outer", [new { id = "child", type = "flow", flow = "leaf", ports = new[] { "done" } }],
            ["start.next -> child", "child.done -> end"]);
        var outer = factory.Load("outer");
        await using (var db = factory.Core.Store.Open())
        {
            const string id = "recovered";
            db.Runs.Add(new RunRow { Id = id, Status = RunStatus.Running, Project = factory.Request("outer").Project,
                Definition = JsonSerializer.Serialize(outer, WorkflowDefinition.Json) });
            db.Invocations.Add(new FlowInvocationRow { RunId = id, Id = "timed-child", BlockId = "child", Status = RunStatus.Running,
                Deadline = clock.GetUtcNow().UtcDateTime.AddHours(1),
                Definition = JsonSerializer.Serialize(outer.ResolvedFlows!["child"].Definition, WorkflowDefinition.Json) });
            await db.SaveChangesAsync();
        }
        var engine = factory.Core.Engine;
        var first = engine.PrepareRecovery();
        await Assert.ThrowsAsync<IOException>(() => first);
        var callers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            // Return the shared task as data rather than awaiting it inside Task.Run.
            return (Preparation: engine.PrepareRecovery(), Marker: true);
        })));
        var second = callers[0].Preparation;
        Assert.NotSame(first, second);
        Assert.All(callers, caller => Assert.Same(second, caller.Preparation));
        await second;
        Assert.Same(second, engine.PrepareRecovery());
        Assert.Equal(2, clock.Attempts);
    }

    private sealed class OneFailureClock : TimeProvider
    {
        private int attempts;
        public int Attempts => Volatile.Read(ref attempts);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (Interlocked.Increment(ref attempts) == 1) throw new IOException("Fixture: temporary timer failure.");
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }
}
