using System.Collections.Concurrent;
using System.Text.Json;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public sealed record BlockExecution(string RunId, string BlockId, int Round)
{
    public string Key => $"{RunId}/{BlockId}/{Round}";
}

// Starts the work of a block, or takes work up again that was running when the service ended. Returns at once.
// This is where the course of a run and the execution of its blocks meet: a central service would split here.
public interface IBlockRunner
{
    void Start(BlockExecution execution);
}

// Something the caller asked for is not possible; the message says why and is meant for them.
public sealed class FactoryException(string message) : InvalidOperationException(message);

public interface IBlockResults
{
    Task Completed(BlockExecution execution, string port, JsonElement output);
    Task Failed(BlockExecution execution, string reason);
}

// Keeps the runs: asks Elsa for the next blocks, saves where a run stands together with the output that
// moved it on, and hands the blocks that now wait to the block runner.
public sealed class RunEngine(FactoryStore store, FlowRunner flow) : IBlockResults
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new();
    public IBlockRunner Runner { get; set; } = null!;

    private static WorkflowDefinition Definition(RunRow run) =>
        JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition, WorkflowDefinition.Json)!;

    public async Task<RunInfo> Start(WorkflowDefinition definition, StartRunRequest request, string connection)
    {
        if (string.IsNullOrWhiteSpace(request.Task)) throw new WorkflowException(["Enter a task."]);
        var id = Guid.NewGuid().ToString("N")[..12];
        var position = await flow.Start(id, definition);
        List<BlockExecution> started;
        await using (var db = store.Open())
        {
            var run = new RunRow
            {
                Id = id, Workflow = request.Workflow, Project = request.Project, ProjectDirectory = request.ProjectDirectory,
                Connection = connection, Task = request.Task, CreatedAt = DateTime.UtcNow,
                Definition = JsonSerializer.Serialize(definition, WorkflowDefinition.Json)
            };
            db.Runs.Add(run);
            db.States.Add(new RunStateRow { RunId = id, State = position.State });
            started = Apply(db, run, definition, position, []);
            await db.SaveChangesAsync();
        }
        foreach (var execution in started) Runner.Start(execution);
        return await Get(id);
    }

    // Brings the rows of a run in line with where Elsa says it stands. Returns the executions that are new.
    private static List<BlockExecution> Apply(FactoryDb db, RunRow run, WorkflowDefinition definition, FlowPosition position, List<BlockRow> rows)
    {
        var started = new List<BlockExecution>();
        foreach (var waiting in position.Waiting.GroupBy(id => id))
        {
            var open = rows.Count(r => r.BlockId == waiting.Key && r.Status != BlockStatus.Done);
            for (var i = open; i < waiting.Count(); i++)
            {
                var row = new BlockRow
                {
                    RunId = run.Id, BlockId = waiting.Key, Round = rows.Count(r => r.BlockId == waiting.Key), StartedAt = DateTime.UtcNow,
                    Status = definition.Block(waiting.Key).Type == "wait" ? BlockStatus.Waiting : BlockStatus.Running
                };
                db.Blocks.Add(row);
                rows.Add(row);
                started.Add(new BlockExecution(run.Id, row.BlockId, row.Round));
            }
        }
        var failed = rows.FirstOrDefault(r => r.Status == BlockStatus.Failed);
        run.Error = position.Incident ?? (failed == null ? null : $"{failed.BlockId}: {failed.Reason}");
        run.Status = position.Finished ? RunStatus.Finished : run.Error != null ? RunStatus.Blocked : RunStatus.Running;
        run.EndedAt = position.Finished ? DateTime.UtcNow : null;
        return started;
    }

    public async Task Completed(BlockExecution execution, string port, JsonElement output)
    {
        var started = new List<BlockExecution>();
        var gate = gates.GetOrAdd(execution.RunId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(execution.RunId);
            if (run == null) return;
            var rows = await db.Blocks.Where(b => b.RunId == execution.RunId).ToListAsync();
            var row = rows.SingleOrDefault(r => r.BlockId == execution.BlockId && r.Round == execution.Round);
            if (row == null || row.Status == BlockStatus.Done) return;
            var definition = Definition(run);
            var state = (await db.States.FindAsync(execution.RunId))!;
            var position = new FlowPosition(state.State, rows.Where(r => r.Status != BlockStatus.Done).Select(r => r.BlockId).ToArray(), false, null);
            if (!definition.Connects(execution.BlockId, port))
            {
                // Elsa would end this branch without a word; a missing connection is a fault of the workflow.
                row.Status = BlockStatus.Failed;
                row.Reason = $"The block chose the port '{port}', which has no connection.";
            }
            else
            {
                position = await flow.Resume(execution.RunId, definition, state.State, execution.BlockId, port);
                row.Status = BlockStatus.Done;
                row.Port = port;
                row.Output = output.GetRawText();
                row.Reason = null;
                row.EndedAt = DateTime.UtcNow;
                state.State = position.State;
            }
            // The output and the new state are saved together or not at all.
            started = Apply(db, run, definition, position, rows);
            await db.SaveChangesAsync();
        }
        finally { gate.Release(); }
        foreach (var next in started) Runner.Start(next);
    }

    public async Task Failed(BlockExecution execution, string reason)
    {
        var gate = gates.GetOrAdd(execution.RunId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(execution.RunId);
            var row = await db.Blocks.SingleOrDefaultAsync(b => b.RunId == execution.RunId && b.BlockId == execution.BlockId && b.Round == execution.Round);
            if (run == null || row == null || row.Status == BlockStatus.Done) return;
            row.Status = BlockStatus.Failed;
            row.Reason = reason;
            run.Status = RunStatus.Blocked;
            run.Error = $"{row.BlockId}: {reason}";
            await db.SaveChangesAsync();
        }
        finally { gate.Release(); }
    }

    // A person chooses the port of a block that waits for them.
    public async Task<RunInfo> Decide(string runId, string block, string port, string? note)
    {
        BlockExecution execution;
        await using (var db = store.Open())
        {
            var run = await db.Runs.FindAsync(runId) ?? throw new FactoryException($"There is no run '{runId}'.");
            var row = await db.Blocks.Where(b => b.RunId == runId && b.BlockId == block && b.Status == BlockStatus.Waiting).OrderBy(b => b.Round).FirstOrDefaultAsync()
                ?? throw new FactoryException($"'{block}' does not wait for a decision.");
            var ports = Definition(run).Block(block).Ports!;
            if (!ports.Contains(port)) throw new FactoryException($"'{block}' offers {string.Join(", ", ports)}.");
            execution = new BlockExecution(runId, block, row.Round);
        }
        await Completed(execution, port, JsonSerializer.SerializeToElement(new { port, note }, WorkflowDefinition.Json));
        return await Get(runId);
    }

    // Runs a block again that failed or was interrupted. Calls that have a result keep it.
    public async Task<RunInfo> Retry(string runId, string block)
    {
        BlockExecution execution;
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync(runId) ?? throw new FactoryException($"There is no run '{runId}'.");
            var rows = await db.Blocks.Where(b => b.RunId == runId).ToListAsync();
            var row = rows.FirstOrDefault(r => r.BlockId == block && r.Status == BlockStatus.Failed)
                ?? throw new FactoryException($"'{block}' has not failed.");
            execution = new BlockExecution(runId, block, row.Round);
            var prefix = execution.Key + "/";
            db.Calls.RemoveRange(await db.Calls.Where(c => c.RunId == runId && c.Result == null && c.Key.StartsWith(prefix)).ToListAsync());
            row.Status = BlockStatus.Running;
            row.Reason = null;
            var failed = rows.FirstOrDefault(r => r.Status == BlockStatus.Failed);
            run.Error = failed == null ? null : $"{failed.BlockId}: {failed.Reason}";
            run.Status = failed == null ? RunStatus.Running : RunStatus.Blocked;
            await db.SaveChangesAsync();
        }
        finally { gate.Release(); }
        Runner.Start(execution);
        return await Get(runId);
    }

    // After a start of the service: the work that was running goes on.
    public async Task ResumeAll()
    {
        List<BlockExecution> running;
        await using (var db = store.Open())
            running = (await db.Blocks.Where(b => b.Status == BlockStatus.Running).ToListAsync())
                .Select(b => new BlockExecution(b.RunId, b.BlockId, b.Round)).ToList();
        foreach (var execution in running) Runner.Start(execution);
    }

    public async Task<RunInfo> Get(string runId)
    {
        await using var db = store.Open();
        var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId) ?? throw new FactoryException($"There is no run '{runId}'.");
        return Describe(run, await db.Blocks.AsNoTracking().Where(b => b.RunId == runId).ToListAsync());
    }

    public async Task<RunInfo[]> List(string project)
    {
        await using var db = store.Open();
        var runs = await db.Runs.AsNoTracking().Where(r => r.Project == project).OrderByDescending(r => r.CreatedAt).Take(50).ToListAsync();
        var ids = runs.Select(r => r.Id).ToList();
        var blocks = await db.Blocks.AsNoTracking().Where(b => ids.Contains(b.RunId)).ToListAsync();
        return runs.Select(run => Describe(run, blocks.Where(b => b.RunId == run.Id).ToList())).ToArray();
    }

    private static RunInfo Describe(RunRow run, List<BlockRow> blocks) => new(run.Id, run.Workflow, run.Project, run.Status, run.Error,
        blocks.Where(b => b.Status != BlockStatus.Done).Select(b => b.BlockId).Distinct().Order().ToArray(),
        blocks.OrderBy(b => b.Id).Select(b => new BlockInfo(b.BlockId, b.Round, b.Status, b.Port, b.Output, b.Reason)).ToArray(),
        run.CreatedAt.ToString("O"));
}