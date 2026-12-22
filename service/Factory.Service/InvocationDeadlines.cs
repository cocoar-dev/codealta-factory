using Factory.Contracts;

namespace Factory.Service;

public sealed partial class RunEngine
{
    private readonly Lock deadlineGate = new();
    private readonly Dictionary<(string Run, string Scope), ITimer> deadlines = new();
    private bool deadlinesClosed;

    private static DateTime? Earlier(DateTime? own, DateTime? inherited) =>
        inherited == null || own != null && own <= inherited ? own : inherited;

    internal bool DeadlinePassed(FlowInvocationRow invocation) => invocation.Deadline <= UtcNow;

    private void ScheduleDeadline(FlowInvocationRow invocation)
    {
        if (invocation.Deadline is not { } deadline) return;
        var key = (invocation.RunId, invocation.Id);
        lock (deadlineGate)
        {
            if (deadlinesClosed || deadlines.ContainsKey(key)) return;
            var timer = InvocationClock.CreateTimer(_ =>
            {
                lock (deadlineGate)
                {
                    if (!deadlines.TryGetValue(key, out var current)) return;
                    if (UtcNow < deadline)
                    {
                        current.Change(Delay(), Timeout.InfiniteTimeSpan);
                        return;
                    }
                    deadlines.Remove(key);
                    current.Dispose();
                    Background(() => EnforceDeadline(key.RunId, key.Id));
                }
            }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            deadlines.Add(key, timer);
            timer.Change(Delay(), Timeout.InfiniteTimeSpan);
        }

        TimeSpan Delay() => TimeSpan.FromTicks(Math.Clamp((deadline - UtcNow).Ticks, 0, TimeSpan.TicksPerDay));
    }

    private void CloseDeadline(string runId, string scope)
    {
        lock (deadlineGate)
            if (deadlines.Remove((runId, scope), out var timer)) timer.Dispose();
    }

    private void CloseRunDeadlines(string runId)
    {
        lock (deadlineGate)
            foreach (var key in deadlines.Keys.Where(key => key.Run == runId).ToArray())
                if (deadlines.Remove(key, out var timer)) timer.Dispose();
    }

    internal void CloseDeadlines()
    {
        lock (deadlineGate)
        {
            deadlinesClosed = true;
            foreach (var timer in deadlines.Values) timer.Dispose();
            deadlines.Clear();
        }
    }

    internal Task EnforceDeadline(string runId, string scope) =>
        ChangeInvocationGraph(runId, async (db, root, step) =>
            await ReadFrame(db, root, scope) is { } frame && await ExpireScope(db, root, step, frame));

    private async Task<bool> ExpireScope(FactoryDb db, RunRow root, GraphStep step, Frame frame)
    {
        if (frame.Invocation is not { } attempt || !DeadlinePassed(attempt)) return false;
        // When the effective deadline belongs to an ancestor, stop the ancestor's whole subtree, not just
        // whichever leaf noticed it first.
        while (attempt.ParentId.Length != 0 && await ReadFrame(db, root, attempt.ParentId) is { Invocation: { } enclosing } parent &&
            DeadlinePassed(enclosing))
        {
            frame = parent;
            attempt = enclosing;
        }
        var row = frame.Rounds.FirstOrDefault(IsOpen) ?? frame.Rounds.Last();
        var reason = M("Die Gesamtfrist des Subflows ist abgelaufen.", "The subflow's overall deadline expired.");
        await FailGraph(db, root, step, frame, row, reason, true);
        Record(db, root.Id, "invocation-timeout", invocationId: attempt.Id);
        return true;
    }
}
