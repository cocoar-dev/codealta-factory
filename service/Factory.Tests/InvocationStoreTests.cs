using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Factory.Tests;

public sealed class InvocationStoreTests
{
    // Older upgrade tests reconstruct a prior schema from a freshly created database.
    internal static Task DropInvocationSchema(FactoryDb db) => db.Database.ExecuteSqlRawAsync("""
        DROP TABLE flow_invocations;
        DROP INDEX IX_outputs_RunId_InvocationId_BlockId_Round;
        DROP INDEX IX_outputs_RunId_InvocationId_BookmarkId;
        ALTER TABLE outputs DROP COLUMN InvocationId;
        ALTER TABLE outputs DROP COLUMN BookmarkId;
        ALTER TABLE outputs DROP COLUMN CallAttempt;
        ALTER TABLE outputs DROP COLUMN WorkGeneration;
        ALTER TABLE outputs DROP COLUMN MergeEvidence;
        CREATE UNIQUE INDEX IX_outputs_RunId_BlockId_Round ON outputs (RunId, BlockId, Round);
        ALTER TABLE calls DROP COLUMN InvocationId;
        ALTER TABLE run_events DROP COLUMN InvocationId;
        ALTER TABLE runs DROP COLUMN ScopedStop;
        ALTER TABLE runs DROP COLUMN StopReviewedAt;
        """);

    // What came after both branches were merged.
    internal static Task DropMergedLine(FactoryDb db) => db.Database.ExecuteSqlRawAsync("ALTER TABLE run_events DROP COLUMN Restart");

    internal static async Task DropScopedLine(FactoryDb db)
    {
        await DropMergedLine(db);
        await DropInvocationSchema(db);
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE runs DROP COLUMN Cancellation;
            ALTER TABLE runs DROP COLUMN RestartedBy;
            """);
    }

    internal static Task DropMainLine(FactoryDb db) => db.Database.ExecuteSqlRawAsync("""
        ALTER TABLE outputs DROP COLUMN CarriedFrom;
        ALTER TABLE outputs DROP COLUMN MadeBy;
        ALTER TABLE runs DROP COLUMN Walk;
        ALTER TABLE run_repos DROP COLUMN HandedTo;
        ALTER TABLE runs DROP COLUMN Pause;
        ALTER TABLE outputs DROP COLUMN NeverBegan;
        """);

    [Fact]
    public async Task A_mixed_unrecognized_fork_is_refused_without_writing_or_creating_a_backup()
    {
        var folder = TestFolders.New("ambiguous-schema");
        var path = Path.Combine(folder, "runs.sqlite");
        var old = new FactoryStore(path);
        await using (var db = old.Open())
        {
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 17");
            await db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)");
        }
        old.Release();
        var before = File.ReadAllBytes(path);
        Assert.Contains("unrecognized Factory schema 17", Assert.Throws<InvalidOperationException>(() => new FactoryStore(path)).Message);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(Directory.Exists(Path.Combine(folder, "backups")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fresh_and_upgraded_databases_keep_a_non_nullable_unique_root_and_call_site(bool upgrade)
    {
        var folder = Directory.CreateDirectory(TestFolders.New("invocation-addresses")).FullName;
        var path = Path.Combine(folder, "runs.sqlite");
        if (upgrade) File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "flat-runs", "runs.sqlite"), path);
        var store = new FactoryStore(path);
        try
        {
            const string root = "0e0ebc5c40a5";
            await using var db = store.Open();
            if (upgrade)
            {
                Assert.Empty(await db.Invocations.ToListAsync());
                var legacy = await db.FlatFlow(root).Round("gates.verify", 0).SingleAsync();
                Assert.Null(legacy.BookmarkId);
                Assert.Equal("", legacy.InvocationId);
                Assert.Equal($"{root}/gates.verify/0/0", (await db.FlatFlow(root).Calls.SingleAsync()).Key);
                Assert.Equal("", (await db.Events.SingleAsync(e => e.RunId == root)).InvocationId);
            }
            else db.Blocks.Add(new BlockRow { RunId = root, BlockId = "gates.verify" });

            db.Invocations.AddRange(
                Call("one", "", "gates.verify", 0, 0), Call("again", "", "gates.verify", 0, 1),
                Call("another-round", "", "gates.verify", 1, 0), Call("nested", "one", "same", 0, 0),
                Call("other-parent", "again", "same", 0, 0));
            db.Blocks.AddRange(
                new BlockRow { RunId = root, InvocationId = "one", BlockId = "gates.verify", BookmarkId = "left" },
                new BlockRow { RunId = root, InvocationId = "again", BlockId = "gates.verify", BookmarkId = "right" });
            await db.SaveChangesAsync();

            Assert.Equal("left", (await db.RoundsIn(root, "one").SingleAsync()).BookmarkId);
            Assert.Equal("right", (await db.RoundsIn(root, "again").SingleAsync()).BookmarkId);
            Assert.Null((await db.FlatFlow(root).Round("gates.verify", 0).SingleAsync()).BookmarkId);
            Assert.Equal("nested", (await db.Invocations.SingleAsync(i => i.RunId == root && i.ParentId == "one" && i.BlockId == "same")).Id);
            var duplicateBookmark = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
                INSERT INTO outputs (RunId, InvocationId, BlockId, BookmarkId, Round, Status, StartedAt, NotRun)
                VALUES ('0e0ebc5c40a5', 'one', 'other', 'left', 1, 'running', '2026-12-21', 0)
                """));
            Assert.Equal(2067, duplicateBookmark.SqliteExtendedErrorCode);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO outputs (RunId, InvocationId, BlockId, BookmarkId, Round, Status, StartedAt, NotRun)
                VALUES ('0e0ebc5c40a5', 'again', 'other', 'left', 1, 'running', '2026-12-21', 0)
                """);
            var rootDuplicate = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
                INSERT INTO outputs (RunId, BlockId, Round, Status, StartedAt, NotRun)
                VALUES ('0e0ebc5c40a5', 'gates.verify', 0, 'running', '2026-12-21', 0)
                """));
            Assert.Equal(2067, rootDuplicate.SqliteExtendedErrorCode); // SQLITE_CONSTRAINT_UNIQUE
            var runNull = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
                UPDATE outputs SET InvocationId = NULL WHERE RunId = '0e0ebc5c40a5' AND InvocationId = ''
                """));
            Assert.Equal(1299, runNull.SqliteExtendedErrorCode); // SQLITE_CONSTRAINT_NOTNULL
            var parentNull = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
                UPDATE flow_invocations SET ParentId = NULL WHERE Id = 'one'
                """));
            Assert.Equal(1299, parentNull.SqliteExtendedErrorCode);
            db.Invocations.Add(Call("duplicate", "", "gates.verify", 0, 0));
            var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(2067, Assert.IsType<SqliteException>(duplicate.InnerException).SqliteExtendedErrorCode);

            FlowInvocationRow Call(string id, string parent, string block, int round, int attempt) =>
                new() { RunId = root, Id = id, ParentId = parent, BlockId = block, Round = round, Attempt = attempt };
        }
        finally { store.Release(); TestFolders.Delete(folder); }
    }

    [Theory]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    public async Task Scoped_schema_keeps_existing_invocation_rounds_and_bookmarks(int version)
    {
        var folder = TestFolders.New("bookmark-index-upgrade");
        var path = Path.Combine(folder, "runs.sqlite");
        try
        {
            var old = new FactoryStore(path);
            try
            {
                await using var db = old.Open();
                db.Blocks.AddRange(
                    new BlockRow { RunId = "root", BlockId = "legacy-one" },
                    new BlockRow { RunId = "root", BlockId = "legacy-two" },
                    new BlockRow { RunId = "root", InvocationId = "call", BlockId = "hold", BookmarkId = "saved" });
                await db.SaveChangesAsync();
                await DropMergedLine(db);
                await DropMainLine(db);
                if (version < 21) await db.Database.ExecuteSqlRawAsync("ALTER TABLE outputs DROP COLUMN MergeEvidence");
                if (version < 20) await db.Database.ExecuteSqlRawAsync("""
                        ALTER TABLE outputs DROP COLUMN WorkGeneration;
                        DROP INDEX IX_flow_invocations_LockProject_LockName;
                        ALTER TABLE flow_invocations DROP COLUMN LockProject;
                        ALTER TABLE flow_invocations DROP COLUMN LockName;
                        ALTER TABLE flow_invocations DROP COLUMN LockHeld;
                        ALTER TABLE flow_invocations DROP COLUMN AcquiredAt;
                        ALTER TABLE flow_invocations DROP COLUMN Deadline;
                        ALTER TABLE runs DROP COLUMN ScopedStop;
                        ALTER TABLE runs DROP COLUMN StopReviewedAt;
                        """);
                if (version < 19) await db.Database.ExecuteSqlRawAsync("""
                        ALTER TABLE outputs DROP COLUMN CallAttempt;
                        ALTER TABLE flow_invocations DROP COLUMN StopState;
                        ALTER TABLE flow_invocations DROP COLUMN ErrorPortPending;
                        """);
                if (version < 18) await db.Database.ExecuteSqlRawAsync("DROP INDEX IX_outputs_RunId_InvocationId_BookmarkId");
#pragma warning disable EF1003 // InlineData are the only versions used in this fixture.
                await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = " + version);
#pragma warning restore EF1003
            }
            finally { old.Release(); }
            var upgraded = new FactoryStore(path);
            try
            {
                await using var db = upgraded.Open();
                Assert.All(await db.FlatFlow("root").Rounds.ToListAsync(), b => Assert.Null(b.BookmarkId));
                Assert.Equal("saved", (await db.RoundsIn("root", "call").SingleAsync()).BookmarkId);
                var duplicate = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO outputs (RunId, InvocationId, BlockId, BookmarkId, Round, Status, StartedAt, NotRun)
                    VALUES ('root', 'call', 'hold', 'saved', 1, 'running', '2026-12-21', 0)
                    """));
                Assert.Equal(2067, duplicate.SqliteExtendedErrorCode);
            }
            finally { upgraded.Release(); }
        }
        finally { TestFolders.Delete(folder); }
    }

    [Fact]
    public async Task Scopes_separate_reports_questions_calls_and_session_keys_from_the_flat_run()
    {
        var folder = TestFolders.New("invocation-context");
        var transport = new FakeCodeAlta();
        var graph = new WorkflowDefinition
        {
            Version = 4,
            Blocks = [new BlockDefinition { Id = "step", Type = "command", Command = "echo test" }]
        };
        var root = new RunRow { Id = "root", Task = "Review", Project = "test", SourceKey = "fixture",
            Inputs = """{"rootInput":"root-secret"}""", Definition = JsonSerializer.Serialize(graph, WorkflowDefinition.Json) };
        var flat = new BlockExecution(root.Id, "step", 0);
        var left = flat with { InvocationId = "left" };
        var right = flat with { InvocationId = "right" };
        try
        {
            await using var core = new FactoryCore(Path.Combine(folder, "runs.sqlite"), transport);
            await using var db = core.Store.Open();
            db.Runs.Add(root);
            db.Blocks.AddRange(
                new BlockRow { RunId = root.Id, BlockId = "step", Status = BlockStatus.Done, Output = """{"summary":"root-secret"}""" },
                new BlockRow { RunId = root.Id, InvocationId = "left", BlockId = "step", Round = 0, Status = BlockStatus.Asking,
                    Question = "left question", QuestionUrl = "test-left", BookmarkId = "left-bookmark" },
                new BlockRow { RunId = root.Id, InvocationId = "right", BlockId = "step", Round = 0, Status = BlockStatus.Asking,
                    Question = "right question", QuestionUrl = "test-right", BookmarkId = "right-bookmark" },
                new BlockRow { RunId = root.Id, InvocationId = "left", BlockId = "step", Round = 1, Status = BlockStatus.Done,
                    Output = """{"exitCode":0}""" });
            db.Events.AddRange(new EventRow { RunId = root.Id, Kind = "root-event" },
                new EventRow { RunId = root.Id, InvocationId = "left", Kind = "child-event" });
            await db.SaveChangesAsync();

            BlockContext Context(BlockExecution execution) => new(core.Store, core.Agents, core.Engine, core.Models, core.Options,
                root, false, [], execution, graph, new Dictionary<string, string> { ["scopeInput"] = execution.InstanceId },
                new Dictionary<string, string>(), null, [], default);
            var a = Context(left);
            var b = Context(right);
            Assert.Equal("Review · step · root", Context(flat).SessionTitle(""));
            Assert.Equal("root/step/0", flat.Key);
            Assert.Equal("Review · step · root/left", a.SessionTitle(""));
            Assert.NotEqual(a.SessionTitle("work"), b.SessionTitle("work"));
            Assert.Equal("left question", await a.Question());
            Assert.Equal("right question", await b.Question());
            Assert.True(await a.OtherQuestionsOpen());
            (await db.RoundsIn(root.Id, "right").SingleAsync()).QuestionUrl = null;
            await db.SaveChangesAsync();
            Assert.False(await a.OtherQuestionsOpen());
            var oldCall = await a.Recorded("test", "", async call =>
            {
                await a.CallState(call, "opaque left state");
                return call.Key;
            });
            Assert.Equal("root/left/step/0/0", oldCall);
            Assert.Null(await b.CallState(new Call(oldCall, "")));
            Assert.Equal("opaque left state", await Context(left).CallState(new Call(oldCall, "")));
            Assert.Equal(oldCall, await Context(left).Recorded<string>("test", "", _ => throw new InvalidOperationException("cached call was repeated")));
            var report = await a.ReportMarkdown();
            Assert.Contains("scopeInput = root/left", report);
            Assert.DoesNotContain("root-secret", report);

            // Until the invocation dispatcher is wired, neither reload nor a scoped callback can touch a flat namesake.
            var runner = new RecordingRunner();
            core.Engine.Runner = runner;
            await core.Engine.ResumeAll();
            Assert.Empty(runner.Started);
            await core.Engine.Failed(left, Message.Same("late failure"), orError: false);
            var shown = await core.Engine.Get(root.Id, true);
            Assert.Equal("root-event", Assert.Single(shown.Events!).Kind);
            Assert.Equal("root-event", Assert.Single((await core.Engine.List(root.Project)).Single().Events!).Kind);
            Assert.Equal(BlockStatus.Done, Assert.Single(shown.Blocks).Status);
        }
        finally { TestFolders.Delete(folder); }
    }

    [Fact]
    public async Task The_stored_address_reopens_the_same_child_bookmark_without_touching_its_sibling()
    {
        var folder = TestFolders.New("invocation-state");
        var path = Path.Combine(folder, "runs.sqlite");
        var graph = new WorkflowDefinition
        {
            Version = 4,
            Blocks = [new BlockDefinition { Id = "hold", Type = "command", Command = "echo test" }],
            Connections = [new("start", "next", "hold"), new("hold", "done", "end")]
        };
        var first = new BlockExecution("root", "hold", 0) { InvocationId = "first" };
        var sibling = first with { InvocationId = "sibling" };
        string siblingState;
        try
        {
            var store = new FactoryStore(path);
            try
            {
                await using var runner = new FlowRunner();
                await using var db = store.Open();
                foreach (var execution in new[] { first, sibling })
                {
                    var position = await runner.Start(execution.InstanceId, graph);
                    db.Invocations.Add(new FlowInvocationRow
                    {
                        RunId = execution.RunId, Id = execution.InvocationId, BlockId = execution.InvocationId,
                        Definition = JsonSerializer.Serialize(graph, WorkflowDefinition.Json), State = position.State
                    });
                    db.Blocks.Add(new BlockRow { RunId = execution.RunId, InvocationId = execution.InvocationId, BlockId = "hold",
                        BookmarkId = Assert.Single(position.Bookmarks).Id });
                }
                await db.SaveChangesAsync();
                siblingState = (await db.Invocations.FindAsync("root", "sibling"))!.State;
            }
            finally { store.Release(); }

            var reopened = new FactoryStore(path);
            try
            {
                await using var runner = new FlowRunner();
                await using var db = reopened.Open();
                var call = await db.Invocations.SingleAsync(i => i.RunId == "root" && i.ParentId == "" && i.BlockId == "first" && i.Round == 0 && i.Attempt == 0);
                Assert.Equal(first.InvocationId, call.Id);
                var round = await db.RoundsIn(call.RunId, call.Id).SingleAsync();
                var definition = JsonSerializer.Deserialize<WorkflowDefinition>(call.Definition, WorkflowDefinition.Json)!;
                var next = await runner.ResumeBookmark(first.InstanceId, definition, call.State,
                    new FlowBookmark(first.InstanceId, round.BookmarkId!, round.BlockId), "done");
                Assert.True(next.Finished);
                Assert.Equal(siblingState, (await db.Invocations.FindAsync("root", "sibling"))!.State);
            }
            finally { reopened.Release(); }
        }
        finally { TestFolders.Delete(folder); }
    }

    private sealed class RecordingRunner : IBlockRunner
    {
        public readonly List<BlockExecution> Started = [];
        public void Start(BlockExecution execution) => Started.Add(execution);
        public void Stop(BlockExecution execution) { }
        public Task Stop(string runId) => Task.CompletedTask;
    }
}
