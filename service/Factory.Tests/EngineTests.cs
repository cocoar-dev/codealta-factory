using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public class EngineTests
{
    private static readonly RunSource Issue = new("issue", "42", "Dark mode", "https://github.com/acme/app/issues/42", null, [], []);

    [Fact]
    public async Task Concurrent_starts_share_one_key_and_other_keys_can_run()
    {
        await using var factory = new TestFactory();
        factory.Workflow("analysis", new { concurrencyKey = "analysis:opus" }, [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        factory.Workflow("plan", new { concurrencyKey = "analysis:opus" }, [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var engine = factory.Core.Engine;
        var request = factory.Request("analysis") with { Source = Issue };
        var otherEngine = new RunEngine(factory.Core.Store, factory.Core.Flow) { Runner = engine.Runner };
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = Enumerable.Range(0, 6).Select(index => Task.Run(async () =>
        {
            await go.Task;
            return await (index % 2 == 0 ? engine : otherEngine).Start(factory.Load("analysis"), request, "alta-1");
        })).ToArray();
        go.SetResult();

        var first = (await Task.WhenAll(starts))[0];
        Assert.All(starts, start => Assert.Equal(first.Id, start.Result.Id));
        Assert.Single(await engine.List(request.Project));
        Assert.Equal("analysis:opus", first.ConcurrencyKey);
        var differentlyCased = Issue with { Url = "https://github.com/Acme/App/issues/42" };
        var occupied = await Assert.ThrowsAsync<FactoryException>(() =>
            engine.Start(factory.Load("plan"), factory.Request("plan") with { Source = differentlyCased }, "alta-1"));
        Assert.Contains(first.Id, occupied.Text.En);
        await Assert.ThrowsAsync<FactoryException>(() => engine.Start(factory.Load("analysis"), request with { Task = "Another analysis" }, "alta-1"));

        var fable = await engine.Start(factory.Load("analysis"), request with { ConcurrencyKey = " analysis:fable " }, "alta-1");
        Assert.NotEqual(first.Id, fable.Id);
        Assert.Equal("analysis:fable", fable.ConcurrencyKey);
        var otherIssue = await engine.Start(factory.Load("analysis"), request with { Source = Issue with { Id = "43", Url = Issue.Url!.Replace("/42", "/43") } }, "alta-1");
        Assert.NotEqual(first.Id, otherIssue.Id);
        var otherProject = await engine.Start(factory.Load("analysis"), request with { Project = "project-2" }, "alta-1");
        Assert.NotEqual(first.Id, otherProject.Id);

        await factory.Restart();
        engine = factory.Core.Engine;
        Assert.Equal(first.Id, (await engine.Start(factory.Load("analysis"), request, "alta-1")).Id);
        await engine.Decide(first.Id, "hold", "go", null, by: Person);
        var again = await engine.Start(factory.Load("analysis"), request, "alta-1");
        Assert.NotEqual(first.Id, again.Id);
    }

    [Fact]
    public async Task Upgrading_preserves_the_default_key_of_preexisting_active_source_runs()
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var request = factory.Request("hold") with { Source = Issue };
        var active = await factory.Core.Engine.Start(factory.Load("hold"), request, "alta-1");

        await using (var db = factory.Core.Store.Open())
        {
            await InvocationStoreTests.DropInvocationSchema(db);
            await db.Database.ExecuteSqlRawAsync("DROP INDEX IX_runs_Project_SourceKey_ConcurrencyKey_Status");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs DROP COLUMN ConcurrencyKey");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE outputs DROP COLUMN Dialog");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE outputs DROP COLUMN Brief");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs DROP COLUMN Origin");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs DROP COLUMN WorktreeBranch");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs DROP COLUMN ArchivePending");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs DROP COLUMN Outcome");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs DROP COLUMN Inputs");
            await db.Database.ExecuteSqlRawAsync("DROP TABLE run_repos");
            foreach (var column in new[] { "runs DROP COLUMN RestartOf", "runs DROP COLUMN Verdict", "outputs DROP COLUMN Cause", "outputs DROP COLUMN Usage", "outputs DROP COLUMN NotRun",
                         "runs DROP COLUMN Continues", "runs DROP COLUMN ContinuedBy", "runs DROP COLUMN Handover",
                         "runs DROP COLUMN Cancellation", "runs DROP COLUMN RestartedBy", "outputs DROP COLUMN CarriedFrom", "outputs DROP COLUMN MadeBy", "runs DROP COLUMN Walk", "runs DROP COLUMN Pause", "outputs DROP COLUMN NeverBegan" })
#pragma warning disable EF1003 // The names are written here.
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE " + column);
#pragma warning restore EF1003
            await db.Database.ExecuteSqlRawAsync("DROP TABLE run_events");
            await db.Database.ExecuteSqlRawAsync("DROP TABLE run_facts");
            await db.Database.ExecuteSqlRawAsync("DROP TABLE checkpoints");
            // A database of that version has the column of the rule of triggers.json that started a run.
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs ADD COLUMN TriggerId TEXT NULL");
            await db.Database.ExecuteSqlRawAsync("UPDATE runs SET SourceKey = 'issue:https://github.com/Acme/App/issues/42', TriggerId = 'nightly'");
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 3");
        }

        await factory.Restart();
        var same = await factory.Core.Engine.Start(factory.Load("hold"), request, "alta-1");
        Assert.Equal(active.Id, same.Id);
        Assert.Equal("default", same.ConcurrencyKey);
        // A run a trigger started before runs kept their origin says so after the upgrade.
        Assert.Equal(new RunOrigin("trigger", "nightly"), (await factory.Core.Engine.Get(active.Id, false)).Origin);
        Assert.Empty((await factory.Core.Engine.Get(active.Id, false)).Repos!);
        // The table of the repositories of a run is there after the upgrade.
        var svc = RepoTests.Repo(factory, "svc");
        factory.Workflow("repos", new { repos = new object[] { new { name = "svc" } } }, [new { id = "work", type = "command", repo = "svc", command = "exit 0" }],
            ["start.next -> work", "work.pass -> end"]);
        var withRepo = await factory.Core.Engine.Start(factory.Load("repos"), factory.Request("repos") with { Repos = new() { ["svc"] = svc } }, "alta-1");
        await factory.Until(withRepo.Id, r => r.Status == RunStatus.Finished, "the run with a repository finishes");
    }

    [Fact]
    public async Task A_database_of_a_newer_service_is_left_as_it_is()
    {
        var path = TestFolders.New("store") + ".db";
        await using (var db = new FactoryStore(path).Open())
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 999");

        var refused = Assert.Throws<InvalidOperationException>(() => new FactoryStore(path));
        Assert.Contains("newer Factory service", refused.Message);
        await using (var db = new FactoryDb(new DbContextOptionsBuilder<FactoryDb>().UseSqlite($"Data Source={path}").Options))
            Assert.Equal(999, db.Database.SqlQueryRaw<int>("SELECT user_version AS Value FROM pragma_user_version").AsEnumerable().Single());
    }

    private sealed class ControlledStop : IBlockRunner
    {
        public readonly TaskCompletionSource Stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Start(BlockExecution execution) { }
        public void Stop(BlockExecution execution) { }
        public Task Stop(string runId) => Stopped.Task;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cancel_is_confirmed_only_after_a_successful_stop(bool success)
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var engine = factory.Core.Engine;
        var runner = new ControlledStop();
        engine.Runner = runner;
        var run = await factory.Start("hold");
        var cancelling = engine.Cancel(run.Id);
        await factory.Until(run.Id, r => r is { Status: "cancelled", Cancellation: "pending" }, "the stop is requested");
        if (success) runner.Stopped.SetResult();
        else runner.Stopped.SetException(new TimeoutException());
        var expected = success ? "confirmed" : "uncertain";
        Assert.Equal(expected, (await cancelling).Cancellation);
        await factory.Restart();
        Assert.Equal(expected, (await factory.Core.Engine.Get(run.Id, false)).Cancellation);
    }

    [Fact]
    public async Task After_a_crash_an_open_command_is_neither_repeated_nor_assumed_stopped()
    {
        await using var factory = new TestFactory();
        const string command = "echo repeated > repeated.txt";
        factory.Workflow("crash", [Command("work", command)], ["start.next -> work", "work.pass -> end"]);
        factory.Core.Engine.Runner = new ControlledStop();
        var run = await factory.Start("crash");
        // A killed service leaves the intent on disk. Its command may still be running.
        var execution = new BlockExecution(run.Id, "work", run.Blocks.Single().Round);
        await using (var db = factory.Core.Store.Open())
        {
            db.Calls.Add(new CallRow
            {
                Key = execution.Key + "/0", RunId = run.Id, Name = "cli.run", Argument = command, StartedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        await factory.Restart();
        var blocked = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "a missing command result needs review");
        Assert.Contains("ended while 'cli.run' was running", Assert.Single(blocked.Blocks).Reason!.En);
        Assert.False(File.Exists(factory.File("repeated.txt")));
        Assert.Equal("uncertain", (await factory.Core.Engine.Cancel(run.Id)).Cancellation);
    }

    [Fact]
    public async Task A_service_interrupted_before_confirmation_leaves_the_stop_uncertain()
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var run = await factory.Start("hold");
        await factory.Core.Engine.Cancel(run.Id);
        // Only the first save of the cancellation made it to disk.
        await using (var db = factory.Core.Store.Open())
            await db.Runs.Where(r => r.Id == run.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.Cancellation, "pending"));
        await factory.Restart();
        var after = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal("uncertain", after.Cancellation);
        Assert.Null(after.RestartedBy);
    }

    [Fact]
    public async Task Restart_cannot_take_over_another_issue_or_reuse_an_existing_run()
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var engine = factory.Core.Engine;
        var definition = factory.Load("hold");
        var request = factory.Request("hold") with { Source = Issue };
        var first = await engine.Start(definition, request, "alta-1");
        var restart = request with { RestartOf = first.Id };
        await Assert.ThrowsAsync<FactoryException>(() => engine.Restart(first.Id, definition,
            restart with { Source = Issue with { Id = "43" } }, "alta-1"));
        Assert.Equal("running", (await engine.Get(first.Id, false)).Status);
        var other = await engine.Start(definition, request with { ConcurrencyKey = "other" }, "alta-1");
        await Assert.ThrowsAsync<FactoryException>(() => engine.Restart(first.Id, definition,
            restart with { ConcurrencyKey = "other" }, "alta-1"));
        var old = await engine.Get(first.Id, false);
        Assert.Equal("uncertain", old.Cancellation);
        Assert.Null(old.RestartedBy);
        Assert.Equal("running", (await engine.Get(other.Id, false)).Status);
    }

    // A database as the service of schema 16 left it: the columns of the pause are not there yet.
    private static async Task<string> DatabaseOfSchema16()
    {
        var folder = TestFolders.New("home");
        var path = Path.Combine(folder, "factory.db");
        var store = new FactoryStore(path);
        await using (var db = store.Open())
        {
            await db.Database.ExecuteSqlRawAsync("INSERT INTO model_profiles (Name, Model) VALUES ('kept', 'some-model')");
            await InvocationStoreTests.DropScopedLine(db);
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs DROP COLUMN Pause");
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE outputs DROP COLUMN NeverBegan");
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 16");
        }
        store.Release();
        return path;
    }

    private static T Read<T>(string path, string sql)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T)Convert.ChangeType(command.ExecuteScalar()!, typeof(T));
    }

    [Fact]
    public async Task An_upgrade_keeps_a_copy_of_the_database_as_it_was_and_the_newest_copies_only()
    {
        var path = await DatabaseOfSchema16();
        var copies = Path.Combine(Path.GetDirectoryName(path)!, "backups", "database");
        Directory.CreateDirectory(copies);
        string[] earlier = ["20261201-080000-000-schema14.db", "20261205-080000-000-schema15.db", "20261210-080000-000-schema15.db"];
        foreach (var name in earlier) await File.WriteAllTextAsync(Path.Combine(copies, name), "");

        new FactoryStore(path).Release();

        Assert.Equal(23, Read<long>(path, "PRAGMA user_version"));
        var kept = Directory.GetFiles(copies).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(3, kept.Length);
        Assert.Equal(earlier[1..], kept[..2]);
        var copy = Path.Combine(copies, kept[2]!);
        Assert.EndsWith("-schema16.db", copy);
        Assert.Equal(16, Read<long>(copy, "PRAGMA user_version"));
        Assert.Equal("ok", Read<string>(copy, "PRAGMA integrity_check"));
        Assert.Equal("delete", Read<string>(copy, "PRAGMA journal_mode"));
        Assert.Equal(0, Read<long>(copy, "SELECT COUNT(*) FROM pragma_table_info('runs') WHERE name = 'Pause'"));
        Assert.Equal("kept", Read<string>(copy, "SELECT Name FROM model_profiles"));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(copy));

        // The service that starts on it again finds nothing to upgrade, and keeps no copy more.
        new FactoryStore(path).Release();
        Assert.Equal(3, Directory.GetFiles(copies).Length);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(22)]
    public async Task An_upgrade_marks_the_cancels_that_were_restarts(int version)
    {
        // Until schema 22 the note "restart" was the mark of a restart. No successor is recorded for this run.
        const string events = "INSERT INTO run_events (RunId, At, Kind, Detail) VALUES ('replaced', '2026-12-09', 'cancel', 'restart'), "
            + "('noted', '2026-12-09', 'cancel', 'Wrong issue.'), ('silent', '2026-12-09', 'cancel', NULL), ('next', '2026-12-09', 'restart', 'replaced')";
        string path;
        if (version == 16) path = await DatabaseOfSchema16();
        else
        {
            path = Path.Combine(TestFolders.New("home"), "factory.db");
            new FactoryStore(path).Release();
        }
        await using (var db = new FactoryDb(new DbContextOptionsBuilder<FactoryDb>().UseSqlite($"Data Source={path};Pooling=False").Options))
        {
            if (version == 22)
            {
                await InvocationStoreTests.DropMergedLine(db);
                await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = 22");
            }
            await db.Database.ExecuteSqlRawAsync(events);
        }

        var store = new FactoryStore(path);
        try
        {
            await using var db = store.Open();
            var after = await db.Events.ToDictionaryAsync(e => e.RunId);
            Assert.Equal((true, null), (after["replaced"].Restart, after["replaced"].Detail));
            Assert.Equal((false, "Wrong issue."), (after["noted"].Restart, after["noted"].Detail));
            Assert.Equal((false, null), (after["silent"].Restart, after["silent"].Detail));
            Assert.Equal((false, "replaced"), (after["next"].Restart, after["next"].Detail));
        }
        finally { store.Release(); }
        Assert.Equal(23, Read<long>(path, "PRAGMA user_version"));
    }

    [Fact]
    public void A_new_database_keeps_no_copy()
    {
        var folder = TestFolders.New("home");
        new FactoryStore(Path.Combine(folder, "factory.db")).Release();
        Assert.False(Directory.Exists(Path.Combine(folder, "backups")));
    }

    [Fact]
    public async Task A_database_whose_copy_cannot_be_written_is_not_upgraded()
    {
        var path = await DatabaseOfSchema16();
        // A file where the folder of the copies would go.
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(path)!, "backups"), "");

        Assert.ThrowsAny<IOException>(() => new FactoryStore(path));
        Assert.Equal(16, Read<long>(path, "PRAGMA user_version"));
        Assert.Equal(0, Read<long>(path, "SELECT COUNT(*) FROM pragma_table_info('runs') WHERE name = 'Pause'"));
    }

    [Fact]
    public async Task Work_that_comes_to_a_block_after_its_run_was_cancelled_does_nothing()
    {
        await using var factory = new TestFactory();
        factory.Workflow("slow", [Wait("hold", "go"), Command("work", "echo ran >> marker.txt")], ["start.next -> hold", "hold.go -> work", "work.pass -> end"]);
        var run = await factory.Start("slow");
        await factory.Core.Engine.Cancel(run.Id);

        // As if the start of the block had been on its way when the cancel came.
        factory.Core.Runner.Start(new BlockExecution(run.Id, "work", 0));
        factory.Core.Runner.Start(new BlockExecution(run.Id, "hold", 0));
        await Task.Delay(300);

        Assert.False(File.Exists(factory.File("marker.txt")));
        Assert.Equal(RunStatus.Cancelled, (await factory.Core.Engine.Get(run.Id, false)).Status);
    }

    [Fact]
    public async Task A_workflow_that_names_its_sources_starts_from_them_only()
    {
        await using var factory = new TestFactory();
        factory.Workflow("review", new { sources = new[] { "pr" } }, [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        factory.Workflow("odd", new { sources = new[] { "mail" } }, [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);

        var refused = await Assert.ThrowsAsync<FactoryException>(() => factory.Start("review"));
        Assert.Contains("This workflow starts from: pr, not from 'text'", refused.Message);
        var pr = new RunSource("pr", "42", "Sort the list", "https://github.com/acme/app/pull/42", "", [], []);
        var run = await factory.Core.Engine.Start(factory.Load("review"), factory.Request("review") with { Source = pr }, "alta-1");
        Assert.Equal(RunStatus.Running, run.Status);
        Assert.Contains("'sources' names what a run starts from", Assert.Throws<WorkflowException>(() => factory.Load("odd")).Message);
    }

    [Fact]
    public async Task A_workflow_folder_that_is_a_link_is_neither_read_nor_deleted()
    {
        await using var factory = new TestFactory();
        var outside = Path.Combine(Path.GetDirectoryName(factory.Project)!, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "workflow.json"), """{"version":2,"blocks":[],"connections":[]}""");
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "not the Factory's");
        var root = Path.Combine(factory.Project, ".alta", "factory", "workflows");
        Directory.CreateDirectory(root);
        Directory.CreateSymbolicLink(Path.Combine(root, "linked"), outside);

        Assert.Contains("is a link", Assert.Throws<WorkflowException>(() => factory.Load("linked")).Message);
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Delete(factory.Project, "linked"));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
    }

    [Fact]
    public async Task A_run_keeps_how_it_was_started()
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var byAgent = await factory.Core.Engine.Start(factory.Load("hold"), factory.Request("hold") with { Origin = new RunOrigin("agent", "session-1") }, "alta-1");
        Assert.Equal(new RunOrigin("agent", "session-1"), (await factory.Core.Engine.Get(byAgent.Id, false)).Origin);
    }

    private const string AskAgent = """
        import * as agent from 'agent';
        const answer = await agent.Ask("Review: NAME", { tier: "quick" });
        export const result = { port: "next", output: { text: answer.Text } };
        """;

    [Fact]
    public async Task Scripts_in_parallel_branches_wait_at_once_and_a_long_tool_blocks_nothing()
    {
        await using var factory = new TestFactory();
        factory.Workflow("parallel", [Script("security"), Script("usability"), Command("slow", TestShell.Of("while [ ! -f go.txt ]; do sleep 0.1; done; echo slept", "powershell -NoProfile -Command \"while (-not (Test-Path go.txt)) { Start-Sleep -Milliseconds 100 }; 'slept'\"")), Command("lint", "echo lint ok", join: "all")],
            ["start.next -> security", "start.next -> usability", "start.next -> slow", "security.next -> lint", "usability.next -> lint", "slow.pass -> lint", "lint.pass -> end"],
            ("security.ts", AskAgent.Replace("NAME", "security")), ("usability.ts", AskAgent.Replace("NAME", "usability")));
        var run = await factory.Start("parallel");

        await factory.Until(() => factory.Alta.Sent.Count == 2, "both scripts ask their agent");
        var meanwhile = await factory.Core.Engine.Get(run.Id, true);
        Assert.Equal(["security", "slow", "usability"], meanwhile.Waiting);
        Assert.All(factory.Alta.Sent, sent => Assert.Equal("quick", sent.Request.Tier));
        File.WriteAllText(factory.File("go.txt"), "");

        foreach (var (_, request) in factory.Alta.Sent) factory.Alta.Say(request.Id, "ok " + request.Id);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal(["lint", "security", "slow", "usability"], run.Blocks.Select(b => b.Block).Order());
        Assert.Contains("lint ok", run.Blocks.Single(b => b.Block == "lint").Output);
        Assert.Contains("slept", run.Blocks.Single(b => b.Block == "slow").Output);
    }

    [Fact]
    public async Task A_later_block_reads_the_outputs_of_the_blocks_before_it()
    {
        await using var factory = new TestFactory();
        factory.Workflow("outputs", [Command("count", "echo 3 failed && exit 1"), Script("judge")],
            ["start.next -> count", "count.pass -> end", "count.fail -> judge", "judge.many -> end", "judge.few -> end"],
            ("judge.ts", """
                import * as run from 'run';
                const failed: number = Number(/(\d+) failed/.exec(run.Outputs.count.stdout)![1]);
                export const result = { port: failed > 2 ? "many" : "few", output: { failed, task: run.Task } };
                """));
        var run = await factory.Start("outputs", task: "Tests reparieren");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        var judge = run.Blocks.Single(b => b.Block == "judge");
        Assert.Equal("many", judge.Port);
        Assert.Equal("""{"failed":3,"task":"Tests reparieren"}""", judge.Output);
    }

    [Fact]
    public async Task A_script_reads_what_a_module_returns_in_either_spelling()
    {
        await using var factory = new TestFactory();
        factory.Workflow("names", [Script("probe")], ["start.next -> probe", "probe.next -> end"], ("probe.ts", """
            import * as cli from 'cli';
            const r = await cli.Run("echo hi");
            export const result = { port: "next", output: { pascal: r.ExitCode ?? null, camel: r.exitCode ?? null, text: r.Stdout.trim() } };
            """));
        var run = await factory.Start("names");
        run = await factory.Until(run.Id, r => r.Status != RunStatus.Running, "the run ends");
        Assert.Equal("""{"pascal":0,"camel":0,"text":"hi"}""", run.Blocks.Single().Output);
    }

    [Fact]
    public async Task After_a_restart_a_waiting_agent_is_not_asked_twice_and_a_finished_tool_does_not_run_again()
    {
        await using var factory = new TestFactory();
        factory.Workflow("restart", [Script("fix")], ["start.next -> fix", "fix.next -> end"], ("fix.ts", """
            import * as cli from 'cli';
            import * as agent from 'agent';
            await cli.Run("echo ran >> marker.txt");
            const answer = await agent.Ask("Fix it");
            export const result = { port: "next", output: answer.Text };
            """));
        var run = await factory.Start("restart");
        await factory.Until(() => factory.Alta.Sent.Count == 1, "the agent is asked");

        await factory.Restart();
        await factory.Until(() => factory.Alta.Sent.Count == 2, "the script runs again and reaches the agent");
        Assert.Single(factory.Alta.Ids);
        Assert.Single(File.ReadAllLines(factory.File("marker.txt")));

        factory.Alta.Say(factory.Alta.Ids[0], "fixed");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal("\"fixed\"", run.Blocks.Single().Output);
    }

    // Reads a file that a process may still be writing.
    private static string ReadShared(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(stream).ReadToEnd();
        }
        catch (IOException) { return ""; }
    }

    [Fact]
    public async Task A_tool_that_was_running_when_the_service_ended_waits_for_a_deliberate_retry()
    {
        await using var factory = new TestFactory();
        factory.Workflow("tool", [Command("test", TestShell.Of("echo ran >> marker.txt; echo $$ > pid.txt; test -f go.txt || sleep 30", "powershell -NoProfile -Command \"Add-Content marker.txt ran; $PID | Set-Content pid.txt; if (-not (Test-Path go.txt)) { Start-Sleep 30 }\""))], ["start.next -> test", "test.pass -> end"]);
        var run = await factory.Start("tool");
        // The tool writes its process id after the marker: wait for that, as long as a cold PowerShell may take to start.
        var tool = 0;
        await factory.Until(() => File.Exists(factory.File("pid.txt")) && int.TryParse(ReadShared(factory.File("pid.txt")).Trim(), out tool), "the tool runs", 60);
        await factory.Restart();
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(tool));
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the block stops");
        Assert.Contains("ended while 'cli.run' was running", run.Blocks.Single().Reason!.En);
        Assert.Contains("Der Service endete, während 'cli.run' lief", run.Blocks.Single().Reason!.De);
        Assert.Single(File.ReadAllLines(factory.File("marker.txt")));

        File.WriteAllText(factory.File("go.txt"), "");
        await factory.Core.Engine.Retry(run.Id, "test");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the retry finishes the run");
        Assert.Equal(2, File.ReadAllLines(factory.File("marker.txt")).Length);
    }

    [Fact]
    public async Task A_person_decides_at_a_wait_block_and_the_run_survives_a_restart_at_every_step()
    {
        await using var factory = new TestFactory();
        factory.Workflow("approval", [Command("plan", "echo plan"), Wait("approval", "approve", "revise")],
            ["start.next -> plan", "plan.pass -> approval", "approval.revise -> plan", "approval.approve -> end"]);
        var run = await factory.Start("approval");
        run = await factory.Until(run.Id, r => r.Waiting.SequenceEqual(["approval"]), "the run waits for the approval");

        await factory.Restart();
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Decide(run.Id, "approval", "maybe", null, by: Person));
        await factory.Core.Engine.Decide(run.Id, "approval", "revise", "Erfolgsfall fehlt", by: Person);
        run = await factory.Until(run.Id, r => r.Blocks.Count(b => b.Block == "plan" && b.Status == BlockStatus.Done) == 2 && r.Waiting.SequenceEqual(["approval"]), "plan ran again");

        await factory.Restart();
        run = await factory.Core.Engine.Decide(run.Id, "approval", "approve", null, by: Person);
        Assert.Equal(RunStatus.Finished, run.Status);
        Assert.Contains("Erfolgsfall fehlt", run.Blocks.First(b => b.Block == "approval").Output);
        Assert.Equal([0, 1], run.Blocks.Where(b => b.Block == "approval").Select(b => b.Round));
    }

    [Fact]
    public async Task A_port_without_a_connection_stops_the_run_with_a_reason()
    {
        await using var factory = new TestFactory();
        factory.Workflow("port", [Script("choose")], ["start.next -> choose", "choose.yes -> end"],
            ("choose.ts", "export const result = { port: 'no', output: 1 };"));
        var run = await factory.Start("port");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the run stops");
        Assert.Contains("chose the port 'no', which has no connection", run.Error!.En);
        Assert.StartsWith("choose: Der Baustein hat den Port 'no' gewählt", run.Error.De);
    }

    [Fact]
    public async Task A_script_that_throws_stops_its_block_and_a_retry_runs_its_failed_command_again()
    {
        await using var factory = new TestFactory();
        factory.Workflow("throws", [Script("fragile")], ["start.next -> fragile", "fragile.next -> end"], ("fragile.ts", $$"""
            import * as cli from 'cli';
            const r = await cli.Run("{{TestShell.Exists("ready.txt")}}");
            if (r.ExitCode !== 0) throw new Error("not ready");
            export const result = { port: "next", output: "ready" };
            """));
        var run = await factory.Start("throws");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the block fails");
        Assert.Contains("not ready", run.Error!.En);
        Assert.Equal(run.Error.En, run.Error.De);
        // A command that failed runs again on a retry, also one the session of an agent asks for: no limit stopped it.
        File.WriteAllText(factory.File("ready.txt"), "");
        await factory.Core.Engine.Retry(run.Id, "fragile", by: new RunOrigin("agent", "session-1"));
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the retry runs the command again");
        Assert.Equal("\"ready\"", (await factory.Core.Engine.Get(run.Id, true)).Blocks.Single().Output);
    }

    [Fact]
    public async Task A_retry_goes_on_from_the_failure_and_does_not_post_a_comment_twice()
    {
        await using var factory = new TestFactory();
        factory.Workflow("post", [Script("notify")], ["start.next -> notify", "notify.next -> end"], ("notify.ts", """
            import * as agent from 'agent';
            import * as source from 'source';
            await source.Comment("Started.");
            const answer = await agent.Ask("Sum it up.");
            export const result = { port: "next", output: answer.Text };
            """));
        var issue = new RunSource("issue", "4", "Langsam", "https://github.com/acme/ui/issues/4", null, [], []);
        var run = await factory.Core.Engine.Start(factory.Load("post"), factory.Request("post") with { Source = issue }, "alta-1");
        await factory.Until(() => factory.Alta.Ids.Length == 1, "the agent is asked");
        factory.Alta.Say(factory.Alta.Ids.Single(), "provider down", ok: false);
        await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the block fails with its agent");

        factory.Alta.Answer = _ => "Summed up.";
        await factory.Core.Engine.Retry(run.Id, "notify");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the retry asks the agent again");
        Assert.Equal("\"Summed up.\"", run.Blocks.Single().Output);
        Assert.Single(factory.Alta.Comments);
    }

    [Fact]
    public async Task A_retry_from_the_start_asks_again_what_a_kept_result_would_fail_on()
    {
        await using var factory = new TestFactory();
        factory.Workflow("strict", [Script("judge")], ["start.next -> judge", "judge.next -> end"], ("judge.ts", """
            import * as agent from 'agent';
            const answer = await agent.Ask("Say yes.");
            if (answer.Text !== "yes") throw new Error("not yes: " + answer.Text);
            export const result = { port: "next", output: answer.Text };
            """));
        factory.Alta.Answer = _ => "maybe";
        var run = await factory.Start("strict");
        await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the script fails on the answer");

        factory.Alta.Answer = _ => "yes";
        await factory.Core.Engine.Retry(run.Id, "judge");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked && r.Blocks.Single().Status == BlockStatus.Failed, "the kept answer fails again");
        Assert.Single(factory.Alta.Ids);
        await factory.Core.Engine.Retry(run.Id, "judge", fromStart: true);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the agent is asked again");
        Assert.Equal(2, factory.Alta.Ids.Length);
    }

    [Fact]
    public async Task An_agent_that_needs_an_answer_leads_to_its_own_port()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = request => request.Prompt.Contains("iOS 18") ? "Der Fehler liegt am Touch-Handler." : "Gern.\nNEEDS_INPUT: Welche iOS-Version?";
        factory.Workflow("question", [Script("triage"), Wait("answer", "answered")],
            ["start.next -> triage", "triage.frage -> answer", "answer.answered -> triage", "triage.done -> end"], ("triage.ts", """
                import * as agent from 'agent';
                import * as run from 'run';
                const note = run.Outputs.answer ? " Antwort der Person: " + run.Outputs.answer.note : "";
                const answer = await agent.Ask("Ordne ein: " + run.Task + note);
                export const result = answer.NeedsInput
                    ? { port: "frage", output: { question: answer.NeedsInput } }
                    : { port: "done", output: { text: answer.Text } };
                """));
        var run = await factory.Start("question");
        run = await factory.Until(run.Id, r => r.Waiting.SequenceEqual(["answer"]), "the question reaches a person");
        Assert.Equal("""{"question":"Welche iOS-Version?"}""", run.Blocks.Single(b => b.Block == "triage").Output);
        Assert.Contains(AgentModule.NeedsInputMarker, factory.Alta.Sent.First().Request.Prompt);

        await factory.Core.Engine.Decide(run.Id, "answer", "answered", "iOS 18", by: Person);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal("""{"text":"Der Fehler liegt am Touch-Handler."}""", run.Blocks.Last(b => b.Block == "triage").Output);
    }

    [Fact]
    public async Task Every_change_of_a_run_is_announced_once_to_the_connection_that_started_it()
    {
        await using var factory = new TestFactory();
        factory.Workflow("announce", [Command("ok", "exit 0"), Command("broken", "exit 3")], ["start.next -> ok", "ok.pass -> broken", "broken.pass -> end"]);
        var run = await factory.Start("announce");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the second block fails");
        // The start, the first block done, the second block failed.
        await factory.Until(() => factory.Alta.Changes.Count == 3, "three changes");
        Assert.All(factory.Alta.Changes, change => Assert.Equal(("alta-1", run.Id, "project-1"), change));
    }

    [Fact]
    public async Task A_run_is_read_without_its_outputs_and_an_output_on_its_own()
    {
        await using var factory = new TestFactory();
        factory.Workflow("read", [Command("say", "echo hello")], ["start.next -> say", "say.pass -> end"]);
        var run = await factory.Start("read", task: "Sag hallo");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        var light = await factory.Core.Engine.Get(run.Id, false);
        Assert.Null(light.Blocks.Single().Output);
        Assert.True(DateTime.Parse(light.Blocks.Single().EndedAt!) >= DateTime.Parse(light.Blocks.Single().StartedAt!));
        Assert.True(DateTime.Parse(light.EndedAt!) >= DateTime.Parse(light.CreatedAt));
        Assert.Equal("Sag hallo", light.Task);
        Assert.Contains("\"command\":\"echo hello\"", light.Definition);
        Assert.Contains("hello", await factory.Core.Engine.GetBlockOutput(run.Id, "say", 0));
        Assert.Null(await factory.Core.Engine.GetBlockOutput(run.Id, "say", 7));
        Assert.Null((await factory.Core.Engine.List("project-1")).Single().Definition);
    }

    [Theory]
    [InlineData("Alles gut.", "Alles gut.", null)]
    [InlineData("NEEDS_INPUT: Welcher Browser?", null, "Welcher Browser?")]
    [InlineData("Ich brauche etwas.\n`NEEDS_INPUT: Welcher Browser?`", null, "Welcher Browser?")]
    public void The_answer_of_an_agent_is_its_text_or_its_question(string reply, string? text, string? question) =>
        Assert.Equal(new AgentAnswer(text, question), AgentModule.Answer(reply));
}
