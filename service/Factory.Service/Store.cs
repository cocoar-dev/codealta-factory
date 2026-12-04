using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public sealed class RunRow
{
    public string Id { get; set; } = "";
    public string Workflow { get; set; } = "";
    public string Project { get; set; } = "";
    public string ProjectDirectory { get; set; } = "";
    public string Connection { get; set; } = "";
    public string Task { get; set; } = "";
    // The workflow as it was when the run started, with its scripts.
    public string Definition { get; set; } = "";
    public string Status { get; set; } = RunStatus.Running;
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

public sealed class RunStateRow
{
    public string RunId { get; set; } = "";
    public string State { get; set; } = "";
}

// One execution of a block in a run: a row per round, with its output once it is done.
public sealed class BlockRow
{
    public long Id { get; set; }
    public string RunId { get; set; } = "";
    public string BlockId { get; set; } = "";
    public int Round { get; set; }
    public string Status { get; set; } = BlockStatus.Running;
    public string? Port { get; set; }
    public string? Output { get; set; }
    public string? Reason { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

// A call a module made for a block, written before the call and completed with its result.
public sealed class CallRow
{
    public string Key { get; set; } = "";
    public string RunId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Argument { get; set; } = "";
    public string? Result { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

public static class RunStatus { public const string Running = "running", Blocked = "blocked", Finished = "finished"; }

public static class BlockStatus { public const string Running = "running", Waiting = "waiting", Failed = "failed", Done = "done"; }

public sealed class FactoryDb(DbContextOptions<FactoryDb> options) : DbContext(options)
{
    public DbSet<RunRow> Runs => Set<RunRow>();
    public DbSet<RunStateRow> States => Set<RunStateRow>();
    public DbSet<BlockRow> Blocks => Set<BlockRow>();
    public DbSet<CallRow> Calls => Set<CallRow>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<RunRow>().ToTable("runs").HasKey(r => r.Id);
        model.Entity<RunStateRow>().ToTable("run_state").HasKey(s => s.RunId);
        model.Entity<BlockRow>(block =>
        {
            block.ToTable("outputs").HasKey(b => b.Id);
            block.HasIndex(b => new { b.RunId, b.BlockId, b.Round }).IsUnique();
        });
        model.Entity<CallRow>(call =>
        {
            call.ToTable("calls").HasKey(c => c.Key);
            call.HasIndex(c => c.RunId);
        });
    }
}

// Opens the database. Every operation uses a context of its own.
public sealed class FactoryStore
{
    private readonly DbContextOptions<FactoryDb> options;

    public FactoryStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        options = new DbContextOptionsBuilder<FactoryDb>().UseSqlite($"Data Source={path}").Options;
        using var db = Open();
        db.Database.EnsureCreated();
        // Scripts of parallel blocks write their calls at the same time.
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    }

    public FactoryDb Open() => new(options);
}
