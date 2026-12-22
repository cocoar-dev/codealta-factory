using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public sealed partial class RunEngine
{
    // Both ordinary blocks and invocations use this admission gate and the same project/name. Only ordinary block
    // leases are process-local. A persisted owner is authoritative even before this service has resumed its run.
    private readonly SemaphoreSlim lockAdmission = new(1, 1);
    private readonly HashSet<(string Project, string Name)> blockLeases = [];
    private readonly Lock lockSignalGate = new();
    private TaskCompletionSource lockSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Task LockSignal()
    {
        lock (lockSignalGate) return lockSignal.Task;
    }

    private void WakeLockWaiters()
    {
        lock (lockSignalGate)
        {
            lockSignal.TrySetResult();
            lockSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    private static async Task WaitForLockChange(Task signal, CancellationToken cancellation)
    {
        // A different service process can finish a persisted transaction without signalling this process.
        try { await signal.WaitAsync(TimeSpan.FromMilliseconds(250), cancellation); }
        catch (TimeoutException) { }
    }

    private static IQueryable<FlowInvocationRow> NamedInvocations(FactoryDb db, string project, string name) =>
        db.Invocations.Where(i => i.LockProject == project && i.LockName == name);

    // A held lease remains authoritative even during a pause. A queued paused root does not reserve the next turn.
    private static IQueryable<FlowInvocationRow> EligibleWaiters(FactoryDb db, IQueryable<FlowInvocationRow> named) =>
        named.Where(i => i.Status == RunStatus.Queued && db.Runs.Any(r => r.Id == i.RunId && r.Pause == null));

    private static Message WaitsForLock(string name) =>
        M($"Wartet auf die Sperre '{name}': eine andere Ausführung des Projekts hält sie oder wartet bereits.",
            $"Waits for the lock '{name}': another execution of the project holds it or is already waiting.");

    internal async Task<IAsyncDisposable> AcquireBlockLock(string project, string name, BlockExecution execution, CancellationToken cancellation)
    {
        var key = (project, name);
        var told = false;
        while (true)
        {
            var signal = LockSignal();
            var acquired = false;
            await lockAdmission.WaitAsync(cancellation);
            try
            {
                await using var db = store.Open();
                var named = NamedInvocations(db, project, name);
                if (!blockLeases.Contains(key) && !await named.AnyAsync(i => i.LockHeld, cancellation) &&
                    !await EligibleWaiters(db, named).AnyAsync(cancellation))
                {
                    blockLeases.Add(key);
                    acquired = true;
                }
            }
            finally { lockAdmission.Release(); }
            if (acquired)
            {
                var lease = new BlockLease(this, key);
                try
                {
                    if (told) await Note(execution, null);
                    cancellation.ThrowIfCancellationRequested();
                    return lease;
                }
                catch { await lease.DisposeAsync(); throw; }
            }
            if (!told)
            {
                await Note(execution, WaitsForLock(name));
                told = true;
            }
            await WaitForLockChange(signal, cancellation);
        }
    }

    private sealed class BlockLease(RunEngine owner, (string Project, string Name) key) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await owner.lockAdmission.WaitAsync();
            try { owner.blockLeases.Remove(key); }
            finally { owner.lockAdmission.Release(); }
            owner.WakeLockWaiters();
        }
    }

    // Called with lockAdmission held. The caller saves the state, lease and initial rounds together before release.
    private async Task<bool> TryClaimInvocationLock(FactoryDb db, FlowInvocationRow request, CancellationToken cancellation)
    {
        if (request.LockName is not { } name || request.LockProject is not { } project) return true;
        if (blockLeases.Contains((project, name))) return false;
        var named = NamedInvocations(db, project, name);
        if (await named.AnyAsync(i => i.LockHeld, cancellation)) return false;
        var first = await EligibleWaiters(db, named).OrderBy(i => i.StartedAt)
            .ThenBy(i => i.RunId).ThenBy(i => i.Id).FirstOrDefaultAsync(cancellation);
        if (first == null || first.Id != request.Id || first.RunId != request.RunId) return false;
        request.LockHeld = true;
        return true;
    }
}
