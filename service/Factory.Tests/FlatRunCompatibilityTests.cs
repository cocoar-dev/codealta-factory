using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;

namespace Factory.Tests;

public sealed class FlatRunCompatibilityTests : IDisposable
{
    private const string Project = "fixture";
    private const string Cached = """{"exitCode":0,"stdout":"persisted result","stderr":""}""";
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "flat-runs");
    private readonly string folder = TestFolders.New("flat-runs");
    private readonly FakeCodeAlta alta = new();
    private string Database => Path.Combine(folder, "runs.sqlite");
    private FactoryCore Open() => new(Database, alta);

    public FlatRunCompatibilityTests()
    {
        Directory.CreateDirectory(folder);
        File.Copy(Path.Combine(Fixtures, "runs.sqlite"), Database);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Old_source_callers_need_migration_but_their_stored_graphs_do_not(int version)
    {
        var source = Path.Combine(Fixtures, $"release-{version}");
        var (definition, errors, _, _) = WorkflowFiles.Read(source, sharedRoot: folder);
        Assert.Equal(version, definition.Version);
        Assert.Equal("flow", Assert.Single(definition.Blocks).Type);
        Assert.Contains(errors, e => e.En.Contains("alta factory migrate"));
        Assert.Contains("alta factory migrate", Assert.Throws<WorkflowException>(() => WorkflowFiles.Load(source, sharedRoot: folder)).Message);
    }

    [Fact]
    public async Task A_saved_run_replays_a_successful_call_on_retry_and_resumes_its_saved_wait()
    {
        string id;
        DateTime callStarted;
        string? reviewStarted;
        await using (var core = Open())
        {
            var listed = Assert.Single(await core.Engine.List(Project), r => r.Workflow == "release-2");
            id = listed.Id;
            Assert.Equal("0e0ebc5c40a5", id);
            var run = await core.Engine.Get(id, true);
            Assert.Equal(RunStatus.Blocked, run.Status);
            AssertGraph(Snapshot(run), 2, 4, null);
            Assert.Equal("smoke", run.Inputs!["suite"]);
            Assert.Contains(run.Events!, e => e is { Kind: "failed", Block: "gates.verify", Round: 0 });
            Assert.Contains(run.Blocks, b => b is { Block: "gates.verify", Status: BlockStatus.Failed, Round: 0 });
            reviewStarted = Assert.Single(run.Blocks, b => b is { Block: "gates.review", Status: BlockStatus.Waiting, Round: 0 }).StartedAt;
            callStarted = await AssertCachedCall(core, id);

            await core.Engine.ResumeAll();
            await core.Engine.Retry(id, "gates.verify");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (await core.Engine.GetBlockOutput(id, "gates.verify", 0) == null)
                await Task.Delay(20, timeout.Token);
            Assert.Equal(Cached, await core.Engine.GetBlockOutput(id, "gates.verify", 0));
        }

        await using var reloaded = Open();
        await reloaded.Engine.ResumeAll();
        var waiting = await reloaded.Engine.Get(id, true);
        Assert.Equal(RunStatus.Running, waiting.Status);
        Assert.Equal(["gates.review"], waiting.Waiting);
        Assert.Equal(reviewStarted, Assert.Single(waiting.Blocks, b => b.Block == "gates.review").StartedAt);
        Assert.Equal("smoke", waiting.Inputs!["suite"]);
        AssertGraph(Snapshot(waiting), 2, 4, null);
        Assert.Equal(callStarted, await AssertCachedCall(reloaded, id));

        var refused = await Assert.ThrowsAsync<FactoryException>(() =>
            reloaded.Engine.Decide(id, "gates.review", "approve", null, 0, new RunOrigin("agent")));
        Assert.Contains("A person decides", refused.Message);
        Assert.Equal(["gates.review"], (await reloaded.Engine.Get(id, true)).Waiting);
        // The workflow files are not in the saved project's directory; the old Elsa bookmark must be usable as-is.
        var finished = await reloaded.Engine.Decide(id, "gates.review", "approve", "Fixture approval", 0, new RunOrigin("canvas"));
        Assert.Equal(RunStatus.Finished, finished.Status);
        Assert.Equal("success", finished.Outcome);
        Assert.Empty(finished.Waiting);
        Assert.Equal([("gates.review", 0), ("gates.verify", 0)], finished.Blocks.Select(b => (b.Block, b.Round)).Order());
        Assert.Equal(["failed", "retry", "decide"], finished.Events!.Select(e => e.Kind));
        Assert.Contains(finished.Events!, e => e is { Kind: "decide", Block: "gates.review", Round: 0, By.Kind: "canvas" });
        Assert.Empty(alta.Sent);
    }

    [Fact]
    public async Task A_finished_flat_run_keeps_its_historical_graph_rounds_and_report()
    {
        await using var core = Open();
        var listed = Assert.Single(await core.Engine.List(Project), r => r.Workflow == "release-3");
        Assert.Equal("6432d19485bf", listed.Id);
        Assert.Equal(RunStatus.Finished, listed.Status);
        Assert.Null(listed.Definition);
        var run = await core.Engine.Get(listed.Id, true);
        AssertGraph(Snapshot(run), 3, null, 5);
        Assert.Equal(["gates.review", "gates.verify"], run.Blocks.Select(b => b.Block).Order());
        Assert.All(run.Blocks, b => Assert.Equal(0, b.Round));
        Assert.Equal(Cached, await core.Engine.GetBlockOutput(run.Id, "gates.verify", 0));
        Assert.True(Assert.Single(run.Events!) is { Kind: "decide", Block: "gates.review", Round: 0, By.Kind: "human" });
        var report = await core.Engine.Report(run.Id);
        Assert.Contains(report.Sections, s => s.Heading.En == "Decision · gates.review" && s.Lines.SequenceEqual(["approve: Historical approval"]));
        Assert.Contains(report.Sections, s => s.Heading.En == "Command · gates.verify" && s.Lines.SequenceEqual(["echo recomputed → Exit 0"]));
    }

    [Fact]
    public async Task A_flat_run_keeps_its_named_repository_after_reopening_the_database()
    {
        const string id = "0e0ebc5c40a5";
        // Add a legacy-shaped row to the test copy only. Do not fetch, inspect or create a repository.
        await using (var core = Open())
        {
            await using var db = core.Store.Open();
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO run_repos (RunId, Name, Directory, TargetBranch, TargetCommit, Worktree, WorktreeBranch)
                VALUES ('0e0ebc5c40a5', 'docs', 'legacy-docs', 'main', 'fixture-commit', 'legacy-worktree', 'factory/0e0ebc5c40a5')
                """);
        }
        await using var reloaded = Open();
        var run = await reloaded.Engine.Get(id, true);
        Assert.Equal(new RunRepo("docs", "legacy-docs", "main", "fixture-commit", "legacy-worktree"), Assert.Single(run.Repos!));
        Assert.Contains("gates.review", run.Waiting);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task An_accepted_flat_queue_and_continue_own_their_saved_dotted_graph(int version)
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        ProjectSettings.Write(factory.Project, new ProjectSettings(OneRunAtATime: true));
        factory.Workflow("front", [TestFactory.Wait("front", "go")], ["start.next -> front", "front.go -> end"]);
        var front = await factory.Start("front");
        factory.Workflow("build", new { version, worktree = true, keepWorktree = true },
            [TestFactory.Command("verify", "echo old"), TestFactory.Wait("review", "approve"), TestFactory.Wait("owner", "go")],
            ["start.next -> verify", "verify.pass -> review", "review.approve -> owner", "owner.go -> end"]);
        var flat = factory.Load("build");
        string OldId(string id) => id is "verify" or "review" ? "gates." + id : id;
        flat = flat with
        {
            Blocks = flat.Blocks.Select(b => b with { Id = OldId(b.Id) }).ToArray(),
            Connections = flat.Connections.Select(c => c with { From = OldId(c.From), To = OldId(c.To) }).ToArray()
        };
        var engine = factory.Core.Engine;
        var queued = await engine.Start(flat, factory.Request("build"), "alta-1");
        Assert.Equal(RunStatus.Queued, queued.Status);
        var legacy = flat with { Subflows = [new SubflowDefinition { Id = "gates", Blocks = ["gates.verify", "gates.review"] }] };
        await using (var db = factory.Core.Store.Open())
        {
            var stored = await db.Runs.FindAsync(queued.Id);
            stored!.Definition = JsonSerializer.Serialize(legacy, WorkflowDefinition.Json);
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<WorkflowException>(() => engine.Start(legacy, factory.Request("build"), "alta-1"));
        await Assert.ThrowsAsync<WorkflowException>(() => engine.Restart(front.Id, legacy, factory.Request("build"), "alta-1"));
        var person = new RunOrigin("canvas");
        await engine.Decide(front.Id, "front", "go", null, by: person);
        await factory.Until(queued.Id, r => r.Waiting.Contains("gates.review"), "the accepted legacy queue starts at its saved graph");
        await engine.Decide(queued.Id, "gates.review", "approve", "saved choice", by: person);
        var waiting = await factory.Until(queued.Id, r => r.Waiting.SequenceEqual(["owner"]), "the root waiting after the dotted decision");
        var folder = WorkflowFiles.FolderOf(factory.Project, "build");
        var refused = await engine.ContinuePreview(queued.Id, waiting.Workflow, folder, legacy, [], by: person, migrate: true);
        Assert.Contains(refused.Faults, f => f.En.Contains("alta factory migrate"));
        var preview = await engine.ContinuePreview(queued.Id, waiting.Workflow, folder, null, [], by: person);
        Assert.Empty(preview.Faults);
        Assert.Equal(["owner"], preview.Entries);
        Assert.Contains(preview.Carried, b => b is { Block: "gates.review", Port: "approve" });
        var next = await engine.Continue(new(queued.Id, waiting.Workflow, "", preview.Confirmation, Origin: person), null, folder, "alta-1");
        Assert.Equal("approve", next.Blocks.Single(b => b.Block == "gates.review" && b.CarriedFrom == queued.Id).Port);
        Assert.Contains("saved choice", await engine.GetBlockOutput(next.Id, "gates.review", 0));
        Assert.Equal(["owner"], next.Waiting);
    }

    private static WorkflowDefinition Snapshot(RunInfo run) =>
        JsonSerializer.Deserialize<WorkflowDefinition>(Assert.IsType<string>(run.Definition), WorkflowDefinition.Json)!;

    private static void AssertGraph(WorkflowDefinition definition, int version, int? maxRounds, int? maxReturns)
    {
        Assert.Equal(version, definition.Version);
        Assert.Equal(maxRounds, definition.MaxRounds);
        Assert.Equal(maxReturns, definition.MaxReturns);
        Assert.Equal(["gates.review", "gates.verify"], definition.Blocks.Select(b => b.Id).Order());
        var subflow = Assert.Single(definition.Subflows!);
        Assert.Equal("gates", subflow.Id);
        Assert.Equal("approval", subflow.Flow);
        Assert.Equal(["gates.review", "gates.verify"], subflow.Blocks.Order());
        Assert.Equal("Release approval", subflow.Label);
        Assert.Equal(["approved", "review", "verify"], subflow.Definition!.Blocks.Select(b => b.Id).Order());
        Assert.Equal("echo recomputed", definition.Block("gates.verify").Command);
    }

    private static async Task<DateTime> AssertCachedCall(FactoryCore core, string id)
    {
        await using var db = core.Store.Open();
        var call = Assert.Single(await db.Calls.AsNoTracking().Where(c => c.RunId == id).ToListAsync());
        Assert.Equal($"{id}/gates.verify/0/0", call.Key);
        Assert.Equal("cli.run", call.Name);
        Assert.Equal(Cached, call.Result);
        return call.StartedAt;
    }

    public void Dispose() => TestFolders.Delete(folder);
}
