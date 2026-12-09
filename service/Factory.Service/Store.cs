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
    // The space of CodeAlta the run was started in: its sessions are created there.
    public string? Space { get; set; }
    public string Language { get; set; } = "en";
    // The RunSource as JSON, and what tells two starts for the same issue or work item apart from others.
    public string? Source { get; set; }
    public string? SourceKey { get; set; }
    public string? ConcurrencyKey { get; set; }
    public string? TargetBranch { get; set; }
    public string? TargetCommit { get; set; }
    // The worktree the run works in, and the agent request that creates it.
    public string? Worktree { get; set; }
    public string? WorktreeOwner { get; set; }
    // The trigger rule that started this run (if any), and the question tag active for its project.
    public string? TriggerId { get; set; }
    // How the run was started: the RunOrigin as JSON.
    public string? Origin { get; set; }
    public string? QuestionTag { get; set; }
}

public sealed class TriggerEventRow
{
    public long Id { get; set; }
    public string Project { get; set; } = "";
    public string TriggerId { get; set; } = "";
    public string SourceKey { get; set; } = "";
    public string RunId { get; set; } = "";
    public DateTime TriggeredAt { get; set; }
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
    // The agent session of the block, and what the agent asked there while the block is asking; QuestionUrl
    // when the question was also put to the source of the run.
    public string? Session { get; set; }
    public string? Question { get; set; }
    public string? QuestionUrl { get; set; }
    // Every question of the block in this round with its answer: a JSON list of DialogEntry.
    public string? Dialog { get; set; }
    // What an agent wrote for the person who decides at a wait block (Markdown).
    public string? Brief { get; set; }
}

// A call a module made for a block, written before the call and completed with its result.
public sealed class CallRow
{
    public string Key { get; set; } = "";
    public string RunId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Argument { get; set; } = "";
    public string? Result { get; set; }
    // How far a call that is still open has come, such as the question of agent.work it waits on.
    public string? State { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

public static class RunStatus { public const string Running = "running", Blocked = "blocked", Finished = "finished", Cancelled = "cancelled"; }

public static class BlockStatus { public const string Running = "running", Asking = "asking", Waiting = "waiting", Failed = "failed", Done = "done", Cancelled = "cancelled"; }

public sealed class ModelProfileRow
{
    public string Name { get; set; } = "";
    public string? Model { get; set; }
    public string? Tier { get; set; }
    public string? Reasoning { get; set; }
}

public sealed class FactoryDb(DbContextOptions<FactoryDb> options) : DbContext(options)
{
    public DbSet<RunRow> Runs => Set<RunRow>();
    public DbSet<RunStateRow> States => Set<RunStateRow>();
    public DbSet<BlockRow> Blocks => Set<BlockRow>();
    public DbSet<CallRow> Calls => Set<CallRow>();
    public DbSet<ModelProfileRow> ModelProfiles => Set<ModelProfileRow>();
    public DbSet<TriggerEventRow> TriggerEvents => Set<TriggerEventRow>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<RunRow>(run =>
        {
            run.ToTable("runs").HasKey(r => r.Id);
            run.HasIndex(r => new { r.Project, r.SourceKey, r.ConcurrencyKey, r.Status });
        });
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
        model.Entity<ModelProfileRow>().ToTable("model_profiles").HasKey(p => p.Name);
        model.Entity<TriggerEventRow>(ev =>
        {
            ev.ToTable("trigger_events").HasKey(e => e.Id);
            ev.HasIndex(e => new { e.Project, e.TriggerId });
            ev.HasIndex(e => e.RunId);
        });
    }
}

// Opens the database. Every operation uses a context of its own.
public sealed class FactoryStore
{
    // What a database of an earlier version needs to become the current one, by the version it has.
    private static readonly string[][] Upgrades =
    [
        [
            "ALTER TABLE runs ADD COLUMN Space TEXT NULL", "ALTER TABLE runs ADD COLUMN Language TEXT NOT NULL DEFAULT 'en'",
            "ALTER TABLE runs ADD COLUMN Source TEXT NULL", "ALTER TABLE runs ADD COLUMN SourceKey TEXT NULL",
            "ALTER TABLE runs ADD COLUMN TargetBranch TEXT NULL", "ALTER TABLE runs ADD COLUMN TargetCommit TEXT NULL",
            "ALTER TABLE runs ADD COLUMN Worktree TEXT NULL", "ALTER TABLE runs ADD COLUMN WorktreeOwner TEXT NULL",
            "ALTER TABLE outputs ADD COLUMN Session TEXT NULL", "ALTER TABLE outputs ADD COLUMN Question TEXT NULL", "ALTER TABLE calls ADD COLUMN State TEXT NULL",
            "CREATE TABLE model_profiles (Name TEXT NOT NULL CONSTRAINT PK_model_profiles PRIMARY KEY, Model TEXT NULL, Tier TEXT NULL, Reasoning TEXT NULL)"
        ],
        ["ALTER TABLE outputs ADD COLUMN QuestionUrl TEXT NULL"],
        [
            "ALTER TABLE runs ADD COLUMN TriggerId TEXT NULL",
            "ALTER TABLE runs ADD COLUMN QuestionTag TEXT NULL",
            "CREATE TABLE trigger_events (Id INTEGER NOT NULL CONSTRAINT PK_trigger_events PRIMARY KEY AUTOINCREMENT, Project TEXT NOT NULL, TriggerId TEXT NOT NULL, SourceKey TEXT NOT NULL, RunId TEXT NOT NULL, TriggeredAt TEXT NOT NULL)",
            "CREATE INDEX IX_trigger_events_Project_TriggerId ON trigger_events (Project, TriggerId)",
            "CREATE INDEX IX_trigger_events_RunId ON trigger_events (RunId)"
        ],
        [
            "ALTER TABLE runs ADD COLUMN ConcurrencyKey TEXT NULL",
            "UPDATE runs SET ConcurrencyKey = 'default' WHERE SourceKey IS NOT NULL",
            "UPDATE runs SET SourceKey = lower(SourceKey) WHERE SourceKey LIKE 'issue:https://github.com/%' OR SourceKey LIKE 'pr:https://github.com/%'",
            "CREATE INDEX IX_runs_Project_SourceKey_ConcurrencyKey_Status ON runs (Project, SourceKey, ConcurrencyKey, Status)"
        ],
        ["ALTER TABLE outputs ADD COLUMN Dialog TEXT NULL"],
        ["ALTER TABLE outputs ADD COLUMN Brief TEXT NULL"],
        [
            "ALTER TABLE runs ADD COLUMN Origin TEXT NULL",
            "UPDATE runs SET Origin = json_object('kind', 'trigger', 'id', TriggerId) WHERE TriggerId IS NOT NULL"
        ]
    ];

    private readonly DbContextOptions<FactoryDb> options;

    public FactoryStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        options = new DbContextOptionsBuilder<FactoryDb>().UseSqlite($"Data Source={path}").Options;
        using var db = Open();
        var created = db.Database.EnsureCreated();
        // A new database has the current tables. One that was there is brought up from the version it says it has.
        using var upgrade = db.Database.BeginTransaction();
        var version = created ? Upgrades.Length : db.Database.SqlQueryRaw<int>("SELECT user_version AS Value FROM pragma_user_version").AsEnumerable().Single();
        for (; version < Upgrades.Length; version++)
            foreach (var statement in Upgrades[version]) db.Database.ExecuteSqlRaw(statement);
#pragma warning disable EF1003 // A number of our own; a PRAGMA takes no parameter.
        db.Database.ExecuteSqlRaw("PRAGMA user_version = " + Upgrades.Length);
#pragma warning restore EF1003
        upgrade.Commit();
        // Scripts of parallel blocks write their calls at the same time.
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    }

    public FactoryDb Open() => new(options);
}
