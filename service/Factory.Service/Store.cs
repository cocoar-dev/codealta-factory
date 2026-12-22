using Microsoft.Data.Sqlite;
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
    // The worktree the run works in, the agent request that creates it, and the branch it was made with: the one
    // branch a clean-up may delete.
    public string? Worktree { get; set; }
    public string? WorktreeOwner { get; set; }
    public string? WorktreeBranch { get; set; }
    // The sessions of the finished run are still to be archived: its CodeAlta was away when it finished.
    public bool ArchivePending { get; set; }
    // The label a question of the run puts on its issue or pull request.
    // How the run was started: the RunOrigin as JSON.
    public string? Origin { get; set; }
    public string? QuestionTag { get; set; }
    // How a finished run ended: success, stopped or failed, as its end blocks say.
    public string? Outcome { get; set; }
    // The values of the inputs of the run, as a JSON object by name.
    public string? Inputs { get; set; }
    // The run this one replaced (alta factory restart).
    public string? RestartOf { get; set; }
    // A worker must not confuse a request to stop with proof that the work ended.
    public string? Cancellation { get; set; }
    public string? RestartedBy { get; set; }
    // A human review can release the cancelled run's resources without turning it into a worker result.
    public bool ScopedStop { get; set; }
    public DateTime? StopReviewedAt { get; set; }
    // How the result of the run was judged afterwards: a RunVerdict as JSON.
    public string? Verdict { get; set; }
    // The run this one continues, in its worktree and with the workflow as it was then, and the run that continues this
    // one. A run that is continued keeps what it names (its worktree, its branch, its base) as where it worked, and no
    // longer owns it: the run that continues it does (RunEngine.Owns).
    public string? Continues { get; set; }
    public string? ContinuedBy { get; set; }
    // What the run it continues hands over to its agents: a Handover as JSON.
    public string? Handover { get; set; }
    // Where it began when it went on where the run it continues stood: a RunWalk as JSON. The blocks its token passed
    // there count as visited first, for what a way back is.
    public string? Walk { get; set; }
    // Who paused the run, when and why, as JSON (RunEngine.PauseMark): no new round of it begins until the pause is lifted.
    // Whether the pause is still requested or has taken hold is not kept: it follows from its rounds (RunEngine.PauseOf).
    // A run that ends loses it.
    public string? Pause { get; set; }
}

// The files of a run at one moment, kept in git under refs/factory/<run>/<number> of each of its repositories.
// State: pending while git writes it, then complete, incomplete (kept, with what it leaves out named) or failed.
// Kind: manual, wait (a wait block began to wait) or continue (the files a run handed over). Repos: a CheckpointRepo per
// repository as JSON. Evidence: what was kept outside git with it; nothing yet.
public sealed class CheckpointRow
{
    public long Id { get; set; }
    public string RunId { get; set; } = "";
    public int Number { get; set; }
    public DateTime At { get; set; }
    public string Kind { get; set; } = "";
    public string State { get; set; } = CheckpointState.Pending;
    public string? Label { get; set; }
    public string? AfterBlock { get; set; }
    public int? AfterRound { get; set; }
    public string Repos { get; set; } = "[]";
    public string? By { get; set; }
    public string? Evidence { get; set; }
    public string? Problem { get; set; }
}

// A further repository of a run: the folder the start gave, the branch and commit it is pinned to (no commit while the
// run waits in line), and its worktree with the request that makes it and the branch it was made with, as for the
// worktree of the run.
public sealed class RunRepoRow
{
    public string RunId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Directory { get; set; } = "";
    public string? TargetBranch { get; set; }
    public string? TargetCommit { get; set; }
    public string? Worktree { get; set; }
    public string? WorktreeOwner { get; set; }
    public string? WorktreeBranch { get; set; }
    // The run that took the worktree of this row over when it continued this run: the worktree is that run's from then on.
    public string? HandedTo { get; set; }
}

public sealed class RunStateRow
{
    public string RunId { get; set; } = "";
    public string State { get; set; } = "";
}

// One attempt of a call. The empty parent denotes the root execution, not a second run.
// The site index lets a recovering parent find the already persisted attempt instead of allocating it again.
internal sealed class FlowInvocationRow
{
    public string RunId { get; set; } = "";
    public string Id { get; set; } = "";
    public string ParentId { get; set; } = "";
    public string BlockId { get; set; } = "";
    public int Round { get; set; }
    public int Attempt { get; set; }
    public string Definition { get; set; } = "";
    public string Inputs { get; set; } = "{}";
    public string State { get; set; } = "";
    public string Status { get; set; } = RunStatus.Running;
    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    // A terminal graph position is not proof that its already-started work has stopped.
    public string? StopState { get; set; }
    public bool ErrorPortPending { get; set; }
    public string? LockProject { get; set; }
    public string? LockName { get; set; }
    public bool LockHeld { get; set; }
    public DateTime? AcquiredAt { get; set; }
    public DateTime? Deadline { get; set; }
}

// One execution of a block in a run: a row per round, with its output once it is done.
public sealed class BlockRow
{
    public long Id { get; set; }
    public string RunId { get; set; } = "";
    public string InvocationId { get; set; } = "";
    public string BlockId { get; set; } = "";
    public int Round { get; set; }
    public int CallAttempt { get; set; }
    public int WorkGeneration { get; set; }
    // Legacy rounds have no exact bookmark address. Their Elsa state still uses the old lookup by block.
    public string? BookmarkId { get; set; }
    public string Status { get; set; } = BlockStatus.Running;
    public string? Port { get; set; }
    public string? Output { get; set; }
    // Scoped merge evidence is private to the run journal, not a workflow output or exit value.
    public string? MergeEvidence { get; set; }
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
    // The block and port whose result started this round: a BlockCause as JSON; null for the first blocks of a run.
    public string? Cause { get; set; }
    // What the agents of this round cost over their turns: a BlockUsage as JSON.
    public string? Usage { get; set; }
    // The row marks a round limit: the block was to start once more and did not run.
    public bool NotRun { get; set; }
    // The round never began: a pause held it, and its run ended before the pause was lifted. Whatever led to it still
    // led to it, as a way back that sent the work there.
    public bool NeverBegan { get; set; }
    // The run whose round this is: a run that continues another brings the latest result of each of its blocks as a
    // round of its own, which no limit, cost or count of this run takes for one it ran. MadeBy: what the block that gave
    // it was then, a CarriedMade as JSON, kept however often the round is carried on.
    public string? CarriedFrom { get; set; }
    public string? MadeBy { get; set; }
}

// Something that happened to a run besides the results of its blocks: a failure, a retry, a decision, a cancel, a
// restart, a verdict. Appended and never changed, so that what a retry clears of a block is still known.
public sealed class EventRow
{
    public long Id { get; set; }
    public string RunId { get; set; } = "";
    public string InvocationId { get; set; } = "";
    public DateTime At { get; set; }
    public string Kind { get; set; } = "";
    public string? BlockId { get; set; }
    public int? Round { get; set; }
    // Who did it: a RunOrigin as JSON.
    public string? By { get; set; }
    public string? Detail { get; set; }
    // A cancel that a restart made: a field of its own, since a person may write anything as the note.
    public bool Restart { get; set; }
}

// What is kept of a run when a clean-up removes it: its facts (Facts.cs) as JSON, without what agents, sources and
// people wrote. The counts of a workflow go on reading them.
public sealed class FactRow
{
    public string RunId { get; set; } = "";
    public string Project { get; set; } = "";
    public string Workflow { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string Facts { get; set; } = "";
}

// A call a module made for a block, written before the call and completed with its result.
public sealed class CallRow
{
    public string Key { get; set; } = "";
    public string RunId { get; set; } = "";
    public string InvocationId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Argument { get; set; } = "";
    public string? Result { get; set; }
    // How far a call that is still open has come, such as the question of agent.work it waits on.
    public string? State { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
}

// queued: a run of a project with one run at a time, waiting for the one on its way to end; nothing of it has run yet.
public static class RunStatus { public const string Queued = "queued", Running = "running", Blocked = "blocked", Finished = "finished", Cancelled = "cancelled"; }

// paused: a round of a paused run that has not begun; it begins when the pause is lifted.
public static class BlockStatus { public const string Running = "running", Asking = "asking", Waiting = "waiting", Paused = "paused", Failed = "failed", Done = "done", Cancelled = "cancelled"; }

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
    public DbSet<RunRepoRow> RunRepos => Set<RunRepoRow>();
    public DbSet<BlockRow> Blocks => Set<BlockRow>();
    public DbSet<CallRow> Calls => Set<CallRow>();
    public DbSet<ModelProfileRow> ModelProfiles => Set<ModelProfileRow>();
    public DbSet<EventRow> Events => Set<EventRow>();
    public DbSet<FactRow> Facts => Set<FactRow>();
    public DbSet<CheckpointRow> Checkpoints => Set<CheckpointRow>();
    internal DbSet<FlowInvocationRow> Invocations => Set<FlowInvocationRow>();

    internal FlatFlowRows FlatFlow(string runId) => new(this, runId);
    internal IQueryable<BlockRow> RoundsIn(string runId, string invocationId) =>
        Blocks.Where(b => b.RunId == runId && b.InvocationId == invocationId);
    internal IQueryable<CallRow> CallsIn(string runId, string invocationId) =>
        Calls.Where(c => c.RunId == runId && c.InvocationId == invocationId);

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<RunRow>(run =>
        {
            run.ToTable("runs").HasKey(r => r.Id);
            run.HasIndex(r => new { r.Project, r.SourceKey, r.ConcurrencyKey, r.Status });
            run.Property(r => r.ScopedStop).HasDefaultValue(false);
        });
        model.Entity<RunStateRow>().ToTable("run_state").HasKey(s => s.RunId);
        model.Entity<FlowInvocationRow>(invocation =>
        {
            invocation.ToTable("flow_invocations", table => table.HasCheckConstraint("CK_flow_invocations_address", "Id <> '' AND Round >= 0 AND Attempt >= 0"))
                .HasKey(i => new { i.RunId, i.Id });
            invocation.HasIndex(i => new { i.RunId, i.ParentId, i.BlockId, i.Round, i.Attempt }).IsUnique();
            invocation.Property(i => i.ErrorPortPending).HasDefaultValue(false);
            invocation.Property(i => i.LockHeld).HasDefaultValue(false);
            invocation.HasIndex(i => new { i.LockProject, i.LockName }).IsUnique().HasFilter("LockHeld = 1");
        });
        model.Entity<RunRepoRow>().ToTable("run_repos").HasKey(r => new { r.RunId, r.Name });
        model.Entity<BlockRow>(block =>
        {
            block.ToTable("outputs").HasKey(b => b.Id);
            block.Property(b => b.InvocationId).HasDefaultValue("");
            block.Property(b => b.CallAttempt).HasDefaultValue(0);
            block.Property(b => b.WorkGeneration).HasDefaultValue(0);
            block.Property(b => b.NeverBegan).HasDefaultValue(false);
            block.HasIndex(b => new { b.RunId, b.InvocationId, b.BlockId, b.Round }).IsUnique();
            block.HasIndex(b => new { b.RunId, b.InvocationId, b.BookmarkId }).IsUnique().HasFilter("BookmarkId IS NOT NULL");
        });
        model.Entity<CallRow>(call =>
        {
            call.ToTable("calls").HasKey(c => c.Key);
            call.Property(c => c.InvocationId).HasDefaultValue("");
            call.HasIndex(c => c.RunId);
        });
        model.Entity<ModelProfileRow>().ToTable("model_profiles").HasKey(p => p.Name);
        model.Entity<EventRow>(entry =>
        {
            entry.ToTable("run_events").HasKey(e => e.Id);
            entry.Property(e => e.InvocationId).HasDefaultValue("");
            entry.Property(e => e.Restart).HasDefaultValue(false);
            entry.HasIndex(e => e.RunId);
        });
        model.Entity<FactRow>(fact =>
        {
            fact.ToTable("run_facts").HasKey(f => f.RunId);
            fact.HasIndex(f => new { f.Project, f.Workflow });
        });
        model.Entity<CheckpointRow>(checkpoint =>
        {
            checkpoint.ToTable("checkpoints").HasKey(c => c.Id);
            checkpoint.HasIndex(c => new { c.RunId, c.Number }).IsUnique();
        });
    }
}

// An existing flat graph has one execution per run. Its local rows use the root run ID on disk.
// The caller still owns the context and saves the flow's progress with the root run's status and events.
internal sealed class FlatFlowRows(FactoryDb db, string runId)
{
    public IQueryable<BlockRow> Rounds => db.RoundsIn(runId, "");
    public IQueryable<BlockRow> Round(string block, int round) => Rounds.Where(b => b.BlockId == block && b.Round == round);
    public IQueryable<CallRow> Calls => db.CallsIn(runId, "");
    public ValueTask<RunStateRow?> LoadState() => db.States.FindAsync(runId);
    public void AddState(string state) => db.States.Add(new RunStateRow { RunId = runId, State = state });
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
        ],
        // The triggers of triggers.json gave way to the automations of CodeAlta.
        ["DROP TABLE IF EXISTS trigger_events"],
        // A clean-up deletes only the branch a run's worktree was made with.
        ["ALTER TABLE runs ADD COLUMN WorktreeBranch TEXT NULL"],
        // Archiving the sessions of a finished run waits for its CodeAlta when it was away.
        ["ALTER TABLE runs ADD COLUMN ArchivePending INTEGER NOT NULL DEFAULT 0"],
        // End blocks say how a run ended.
        ["ALTER TABLE runs ADD COLUMN Outcome TEXT NULL", "UPDATE runs SET Outcome = 'success' WHERE Status = 'finished'"],
        // A run starts with the values of the inputs of its workflow.
        ["ALTER TABLE runs ADD COLUMN Inputs TEXT NULL"],
        // A run works in further repositories besides its own.
        ["CREATE TABLE run_repos (RunId TEXT NOT NULL, Name TEXT NOT NULL, Directory TEXT NOT NULL, TargetBranch TEXT NULL, TargetCommit TEXT NULL, Worktree TEXT NULL, WorktreeOwner TEXT NULL, WorktreeBranch TEXT NULL, CONSTRAINT PK_run_repos PRIMARY KEY (RunId, Name))"],
        // What happened to a run is kept as events, a round says what led to it and what its agents cost, and the facts
        // of a run stay when a clean-up removes it.
        [
            "ALTER TABLE runs ADD COLUMN RestartOf TEXT NULL", "ALTER TABLE runs ADD COLUMN Verdict TEXT NULL",
            "ALTER TABLE outputs ADD COLUMN Cause TEXT NULL", "ALTER TABLE outputs ADD COLUMN Usage TEXT NULL",
            "ALTER TABLE outputs ADD COLUMN NotRun INTEGER NOT NULL DEFAULT 0",
            "UPDATE outputs SET NotRun = 1 WHERE Status = 'failed' AND Output IS NULL AND Session IS NULL AND (Reason LIKE '%Round limit reached%')",
            "CREATE TABLE run_events (Id INTEGER NOT NULL CONSTRAINT PK_run_events PRIMARY KEY AUTOINCREMENT, RunId TEXT NOT NULL, At TEXT NOT NULL, Kind TEXT NOT NULL, BlockId TEXT NULL, Round INTEGER NULL, \"By\" TEXT NULL, Detail TEXT NULL)",
            "CREATE INDEX IX_run_events_RunId ON run_events (RunId)",
            "CREATE TABLE run_facts (RunId TEXT NOT NULL CONSTRAINT PK_run_facts PRIMARY KEY, Project TEXT NOT NULL, Workflow TEXT NOT NULL, CreatedAt TEXT NOT NULL, Facts TEXT NOT NULL)",
            "CREATE INDEX IX_run_facts_Project_Workflow ON run_facts (Project, Workflow)"
        ],
        // A run continues another in its worktree, and the files of a run are kept as checkpoints.
        [
            "ALTER TABLE runs ADD COLUMN Continues TEXT NULL", "ALTER TABLE runs ADD COLUMN ContinuedBy TEXT NULL", "ALTER TABLE runs ADD COLUMN Handover TEXT NULL",
            "CREATE TABLE checkpoints (Id INTEGER NOT NULL CONSTRAINT PK_checkpoints PRIMARY KEY AUTOINCREMENT, RunId TEXT NOT NULL, Number INTEGER NOT NULL, At TEXT NOT NULL, Kind TEXT NOT NULL, State TEXT NOT NULL, Label TEXT NULL, AfterBlock TEXT NULL, AfterRound INTEGER NULL, Repos TEXT NOT NULL, \"By\" TEXT NULL, Evidence TEXT NULL, Problem TEXT NULL)",
            "CREATE UNIQUE INDEX IX_checkpoints_RunId_Number ON checkpoints (RunId, Number)"
        ]
    ];

    // Both branches shipped these schema numbers; the layout, not the number alone, identifies the branch.
    private const int Fork = 15, MainLast = 17, ScopedLast = 21, Merged = 22, Current = 23;
    private static readonly string[][] ScopedUpgrades =
    [
        // Older cancellations carry no proof of termination or handover.
        ["ALTER TABLE runs ADD COLUMN Cancellation TEXT NULL", "ALTER TABLE runs ADD COLUMN RestartedBy TEXT NULL"],
        [
            "ALTER TABLE outputs ADD COLUMN InvocationId TEXT NOT NULL DEFAULT ''",
            "ALTER TABLE outputs ADD COLUMN BookmarkId TEXT NULL",
            "ALTER TABLE calls ADD COLUMN InvocationId TEXT NOT NULL DEFAULT ''",
            "ALTER TABLE run_events ADD COLUMN InvocationId TEXT NOT NULL DEFAULT ''",
            "DROP INDEX IF EXISTS IX_outputs_RunId_BlockId_Round",
            "CREATE UNIQUE INDEX IX_outputs_RunId_InvocationId_BlockId_Round ON outputs (RunId, InvocationId, BlockId, Round)",
            """
            CREATE TABLE flow_invocations (
                RunId TEXT NOT NULL, Id TEXT NOT NULL, ParentId TEXT NOT NULL, BlockId TEXT NOT NULL,
                Round INTEGER NOT NULL, Attempt INTEGER NOT NULL, Definition TEXT NOT NULL, Inputs TEXT NOT NULL,
                State TEXT NOT NULL, Status TEXT NOT NULL, StartedAt TEXT NOT NULL, EndedAt TEXT NULL,
                CONSTRAINT PK_flow_invocations PRIMARY KEY (RunId, Id),
                CONSTRAINT CK_flow_invocations_address CHECK (Id <> '' AND Round >= 0 AND Attempt >= 0)
            )
            """,
            "CREATE UNIQUE INDEX IX_flow_invocations_RunId_ParentId_BlockId_Round_Attempt ON flow_invocations (RunId, ParentId, BlockId, Round, Attempt)"
        ],
        ["CREATE UNIQUE INDEX IX_outputs_RunId_InvocationId_BookmarkId ON outputs (RunId, InvocationId, BookmarkId) WHERE BookmarkId IS NOT NULL"],
        [
            "ALTER TABLE outputs ADD COLUMN CallAttempt INTEGER NOT NULL DEFAULT 0",
            "ALTER TABLE flow_invocations ADD COLUMN StopState TEXT NULL",
            "ALTER TABLE flow_invocations ADD COLUMN ErrorPortPending INTEGER NOT NULL DEFAULT 0"
        ],
        [
            "ALTER TABLE runs ADD COLUMN ScopedStop INTEGER NOT NULL DEFAULT 0",
            "ALTER TABLE runs ADD COLUMN StopReviewedAt TEXT NULL",
            """
            UPDATE runs SET ScopedStop = 1 WHERE Cancellation IS NOT NULL
                AND (EXISTS (SELECT 1 FROM flow_invocations i WHERE i.RunId = runs.Id)
                    OR CASE WHEN json_valid(Definition) THEN json_type(Definition, '$.resolvedFlows') = 'object' ELSE 0 END)
            """,
            "ALTER TABLE flow_invocations ADD COLUMN LockProject TEXT NULL",
            "ALTER TABLE flow_invocations ADD COLUMN LockName TEXT NULL",
            "ALTER TABLE flow_invocations ADD COLUMN LockHeld INTEGER NOT NULL DEFAULT 0",
            "ALTER TABLE flow_invocations ADD COLUMN AcquiredAt TEXT NULL",
            "ALTER TABLE flow_invocations ADD COLUMN Deadline TEXT NULL",
            "CREATE UNIQUE INDEX IX_flow_invocations_LockProject_LockName ON flow_invocations (LockProject, LockName) WHERE LockHeld = 1",
            "ALTER TABLE outputs ADD COLUMN WorkGeneration INTEGER NOT NULL DEFAULT 0"
        ],
        ["ALTER TABLE outputs ADD COLUMN MergeEvidence TEXT NULL"]
    ];

    private static readonly string[][] MainUpgrades =
    [
        // A run that continues another goes on where it stood, with the results of its blocks, and its further repositories
        // say who took their worktrees over. A run continued before handed over each repository the run that continued it
        // has a row for; where that run is gone, nobody can tell, and the worktree counts as handed over.
        [
            "ALTER TABLE outputs ADD COLUMN CarriedFrom TEXT NULL", "ALTER TABLE outputs ADD COLUMN MadeBy TEXT NULL", "ALTER TABLE runs ADD COLUMN Walk TEXT NULL",
            "ALTER TABLE run_repos ADD COLUMN HandedTo TEXT NULL",
            "UPDATE run_repos SET HandedTo = (SELECT ContinuedBy FROM runs WHERE runs.Id = run_repos.RunId) WHERE RunId IN (SELECT Id FROM runs WHERE ContinuedBy IS NOT NULL) "
                + "AND (EXISTS (SELECT 1 FROM run_repos AS next WHERE next.RunId = (SELECT ContinuedBy FROM runs WHERE runs.Id = run_repos.RunId) AND next.Name = run_repos.Name) "
                + "OR NOT EXISTS (SELECT 1 FROM runs AS next WHERE next.Id = (SELECT ContinuedBy FROM runs WHERE runs.Id = run_repos.RunId)))"
        ],
        // A run is paused: no new round of it begins, and a round it held may never begin.
        ["ALTER TABLE runs ADD COLUMN Pause TEXT NULL", "ALTER TABLE outputs ADD COLUMN NeverBegan INTEGER NOT NULL DEFAULT 0"]
    ];

    // The steps after both branches were merged, one for each number after Merged.
    private static readonly string[][] MergedUpgrades =
    [
        // A restart marks the cancel of the run it replaces. Before, the note "restart" was that mark, and a person who
        // wrote it cannot be told apart any more.
        [
            "ALTER TABLE run_events ADD COLUMN Restart INTEGER NOT NULL DEFAULT 0",
            "UPDATE run_events SET Restart = 1, Detail = NULL WHERE Kind = 'cancel' AND Detail = 'restart'"
        ]
    ];

    // The copies of the database kept before an upgrade (KeepCopy): the newest ones stay.
    private const int KeptCopies = 3;

    private readonly DbContextOptions<FactoryDb> options;
    private readonly string connection;

    public FactoryStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connection = $"Data Source={path}";
        options = new DbContextOptionsBuilder<FactoryDb>().UseSqlite(connection).Options;
        try { Prepare(path); }
        catch
        {
            // Nobody gets this store to release it, and the file it refused must stay free to be replaced.
            Release();
            throw;
        }
    }

    // Creates the database, or brings its schema up to date.
    private void Prepare(string path)
    {
        using var db = Open();
        var created = db.Database.EnsureCreated();
        if (created) db.Database.ExecuteSqlRaw("PRAGMA user_version = 23");
        else
        {
            var version = ReadVersion(db);
            var (main, scoped, merged) = SchemaLines(db, path, version);
            if (version < Current)
            {
                KeepCopy(path, version);
                using var upgrade = db.Database.BeginTransaction();
                if (ReadVersion(db) != version || SchemaLines(db, path, version) != (main, scoped, merged))
                    throw new InvalidOperationException($"{path} changed while its upgrade was being prepared. Restart the service.");
                Apply(Upgrades.Skip(Math.Min(version, Fork)));
                Apply(MainUpgrades.Skip(main));
                Apply(ScopedUpgrades.Skip(scoped));
                Apply(MergedUpgrades.Skip(merged));
                db.Database.ExecuteSqlRaw("PRAGMA user_version = 23");
                upgrade.Commit();
            }
        }
        // Scripts of parallel blocks write their calls at the same time.
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");

        void Apply(IEnumerable<string[]> steps)
        {
            foreach (var statement in steps.SelectMany(step => step))
                db.Database.ExecuteSqlRaw(statement);
        }
    }

    private static int ReadVersion(FactoryDb db) =>
        db.Database.SqlQueryRaw<int>("SELECT user_version AS Value FROM pragma_user_version").AsEnumerable().Single();

    // Every addition in each step must be present or absent as a group. Mixed branches, incomplete steps, and
    // a version that disagrees with its layout are refused before backup or DDL. Keep the old upgrade SQL intact.
    private static (int Main, int Scoped, int Merged) SchemaLines(FactoryDb db, string path, int version)
    {
        InvalidOperationException Unknown() => new($"{path} has an unrecognized Factory schema {version}. No upgrade was attempted.");
        if (version > Current)
            throw new InvalidOperationException($"{path} is of a newer Factory service (schema {version}, this one knows {Current}). Install the newer service again.");
        if (version < 0) throw Unknown();
        var columns = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? Columns(string table)
        {
            if (columns.TryGetValue(table, out var saved)) return saved;
            return columns[table] = db.Database.SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info({table})")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        var objects = db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_schema").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var main = ReadSteps(MainUpgrades);
        var scoped = ReadSteps(ScopedUpgrades);
        var merged = ReadSteps(MergedUpgrades);
        return version switch
        {
            < Merged when merged != 0 => throw Unknown(),
            <= Fork when main == 0 && scoped == 0 => (0, 0, 0),
            <= MainLast when main == version - Fork && scoped == 0 => (main, 0, 0),
            <= ScopedLast when main == 0 && scoped == version - Fork => (0, scoped, 0),
            >= Merged when main == MainUpgrades.Length && scoped == ScopedUpgrades.Length && merged == version - Merged => (main, scoped, merged),
            _ => throw Unknown()
        };

        int ReadSteps(string[][] steps)
        {
            var level = 0;
            foreach (var step in steps)
            {
                var additions = step.Select(sql => sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    .Select<string[], bool?>(words => words switch
                    {
                        ["ALTER", "TABLE", var table, "ADD", "COLUMN", var name, ..] => Columns(table)!.Contains(name),
                        ["CREATE", "TABLE", var table, ..] => objects.Contains(table),
                        ["CREATE", "UNIQUE", "INDEX", var name, ..] => objects.Contains(name),
                        _ => null
                    }).OfType<bool>().ToArray();
                if (additions.All(found => !found)) continue;
                if (!additions.All(found => found) || !ReferenceEquals(steps[level], step)) throw Unknown();
                level++;
            }
            return level;
        }
    }

    // Keeps the database as it is before an upgrade changes it, in backups/database beside it, readable only by its user:
    // a service of the version before refuses an upgraded database, and this copy is the way back to it. The copy is
    // whole in one file, its WAL included. A start whose copy cannot be written fails before anything is upgraded.
    private void KeepCopy(string path, int version)
    {
        var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "backups", "database");
        Directory.CreateDirectory(folder);
        // The names sort by the time of the copy.
        var copy = Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-schema{version}.db");
        ServiceFile.CreatePrivate(copy).Dispose();
        try
        {
            using var source = new SqliteConnection(connection);
            using var target = new SqliteConnection($"Data Source={copy};Pooling=False");
            source.Open();
            target.Open();
            source.BackupDatabase(target);
            using var single = target.CreateCommand();
            single.CommandText = "PRAGMA journal_mode=DELETE";
            single.ExecuteNonQuery();
        }
        catch (Exception)
        {
            File.Delete(copy);
            throw;
        }
        foreach (var older in Directory.GetFiles(folder, "*-schema*.db").Order(StringComparer.Ordinal).SkipLast(KeptCopies)) File.Delete(older);
    }

    public FactoryDb Open() => new(options);

    // Closes the pooled connections of the database: they keep its files open after the store is no longer used, and
    // on Windows a file that is open cannot be deleted or replaced.
    public void Release()
    {
        using var pooled = new SqliteConnection(connection);
        SqliteConnection.ClearPool(pooled);
    }
}
