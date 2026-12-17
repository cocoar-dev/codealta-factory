using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// A run continued with the workflow as it is now, in its worktree, as a new run: the run before it ends and keeps what
// it was, the new one owns the worktree, and whatever ends the service in between leaves exactly one owner.
public class ContinueTests
{
    private static string Address(string workflow) => "projects/test/" + workflow;
    private static string Folder(TestFactory factory, string workflow) => Path.Combine(factory.Project, ".alta", "factory", "workflows", workflow);

    // migrate: go on with the workflow as its file is now, instead of the version the run has.
    private static async Task<ContinuePreview> Preview(TestFactory factory, string run, string workflow, RunOrigin? by = null, Dictionary<string, string>? inputs = null,
        bool fresh = false, BlockMap[]? map = null, string[]? reset = null, bool migrate = false, params string[] from)
    {
        WorkflowDefinition? definition = null;
        Message[] faults = [];
        try { definition = factory.Load(workflow); }
        catch (WorkflowException error) { faults = error.Errors.ToArray(); }
        return await factory.Core.Engine.ContinuePreview(run, Address(workflow), Folder(factory, workflow), definition, faults, inputs, by ?? Person, from, fresh, map, reset, migrate);
    }

    // As the preview it confirms: at the same entries, afresh, migrating or not, and with the same mapping, unless map gives another. The
    // blocks of the new run are held until it was read once: it stands where the preview said, as it begins, whatever its
    // blocks do then.
    private static async Task<RunInfo> Continue(TestFactory factory, string run, string workflow, string task, ContinuePreview preview, bool allowEffects = false, RunOrigin? by = null,
        Action<string>? at = null, Dictionary<string, string>? inputs = null, string[]? from = null, BlockMap[]? map = null, bool allowSkippedGates = false, string[]? reset = null)
    {
        var engine = factory.Core.Engine;
        var runner = engine.Runner;
        var held = new HeldRunner(runner);
        engine.Runner = held;
        RunInfo next;
        try
        {
            next = await engine.Continue(new ContinueRunRequest(run, Address(workflow), task, preview.Confirmation, allowEffects, inputs, by ?? Person, From: from, Fresh: preview.Fresh,
                    Map: map ?? (preview.Map.Length > 0 ? preview.Map : null), AllowSkippedGates: allowSkippedGates, Reset: reset, Migrate: preview.Migrate),
                preview.Migrate ? factory.Load(workflow) : null, Folder(factory, workflow), "alta-1", at);
        }
        finally { engine.Runner = runner; }
        Assert.Equal(Shown(preview.Tokens), Shown(next.Tokens!));
        foreach (var execution in held.Started) runner.Start(execution);
        return next;
    }

    // Holds the blocks a run starts; stops what the runner it stands for runs.
    private sealed class HeldRunner(IBlockRunner runner) : IBlockRunner
    {
        public List<BlockExecution> Started { get; } = [];
        public void Start(BlockExecution execution) { lock (Started) Started.Add(execution); }
        public Task Stop(string runId) => runner.Stop(runId);
        public void Stop(BlockExecution execution) => runner.Stop(execution);
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static void Write(string folder, string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, path))!);
        File.WriteAllText(Path.Combine(folder, path), text);
    }

    private static object Reviewer(string id, string prompt) => new { id, type = "agent", prompt, ports = new[] { "pass", "rework" }, reads = new[] { "unity" } };

    // The first workflow of a product, in the format before: a lead builds, a command checks, a reviewer who reads only
    // the checks reviews, a recorder writes the record, and the owner decides.
    private static void Develop(TestFactory factory, int format, params object[] reviewers)
    {
        var blocks = new List<object> { Agent("lead", "Build the level.", "verify"), Command("unity", "exit 0") };
        blocks.AddRange(reviewers);
        blocks.Add(Agent("record", "Record the round.", "ready"));
        blocks.Add(Wait("owner", "approve", "rework"));
        var ids = reviewers.Select(r => (string)r.GetType().GetProperty("id")!.GetValue(r)!).ToArray();
        var connections = new List<string> { "start.next -> lead", "lead.verify -> unity", "unity.fail -> lead", $"unity.pass -> {ids[0]}" };
        for (var i = 0; i < ids.Length; i++)
        {
            connections.Add($"{ids[i]}.rework -> lead");
            connections.Add($"{ids[i]}.pass -> {(i + 1 < ids.Length ? ids[i + 1] : "record")}");
        }
        connections.AddRange(["record.ready -> owner", "owner.rework -> lead", "owner.approve -> end"]);
        factory.Workflow("develop", new { version = format, worktree = true, keepWorktree = true }, blocks.ToArray(), connections.ToArray());
    }

    [Fact]
    public async Task A_product_is_continued_with_a_changed_workflow_in_its_worktree_and_nothing_of_the_run_before_counts_as_approved()
    {
        await using var factory = new TestFactory();
        // A project in git without an origin, as a local project has it.
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        Write(factory.Project, ".gitignore", "Evidence/\ncache/\n");
        Write(factory.Project, "README.md", "A game.\n");
        Write(factory.Project, "docs/playtests.md", "# Playtests\n");
        Write(factory.Project, "tools/check.txt", "check v1\n");
        Develop(factory, 2, Reviewer("visual", "Review the look."));
        RepoTests.Commit(factory.Project, "base");
        var @base = RepoTests.Output(factory.Project, "rev-parse", "HEAD");
        factory.Alta.Repository = factory.Project;

        // The agents of the first run: the lead builds the product, new and not committed, with evidence git ignores.
        var prompts = new List<(string Block, string Prompt)>();
        string? worktree = null;
        var beforeFirstWrite = "";
        factory.Alta.Answer = request =>
        {
            var block = request.Title.Split(" · ")[^2];
            lock (prompts) prompts.Add((block, request.Followup ?? request.Prompt));
            worktree ??= factory.Alta.Made;
            switch (block)
            {
                case "lead" when request.Prompt.Contains("continues the run"):
                    // The run that continues: what its lead finds before it writes anything.
                    beforeFirstWrite = RepoTests.Output(worktree!, "status", "--porcelain") + "\n" + RepoTests.Output(worktree!, "rev-parse", "HEAD", "--abbrev-ref", "HEAD");
                    Write(worktree!, "Game/Assets/Hud.cs", "class Hud {}\n");
                    Write(worktree!, "Evidence/round-2/current.txt", "EVIDENCE-2");
                    return Result("verify", "LEADMARK-2 polished the HUD");
                case "lead":
                    Write(worktree!, "README.md", "A game with a level.\n");
                    Write(worktree!, "Game/Assets/Run.cs", "class Run {}\n");
                    Write(worktree!, "Game/Assets/Run.cs.meta", "guid: 1\n");
                    Write(worktree!, "docs/game-limits.json", "{\"p95\": 50}\n");
                    Write(worktree!, "Evidence/round-1/current.txt", "EVIDENCE-1");
                    Write(worktree!, "cache/import.bin", "cache");
                    return Result("verify", "LEADMARK-1 built the level");
                case "record":
                    // After the checks passed, the record changes one more file git tracks.
                    File.AppendAllText(Path.Combine(worktree!, "docs/playtests.md"), "round\n");
                    return Result("ready", "RECORDMARK all reviews passed");
                default:
                    return Result("pass", block.ToUpperInvariant() + "MARK passed with remarks");
            }
        };
        var first = await factory.Start("develop", "Build the first level.");
        first = await factory.Until(first.Id, r => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting) && r.Checkpoints!.Length > 0, "the first run waits for its owner");
        await factory.Core.Engine.Settled();
        Assert.Equal(worktree, first.Worktree);
        // The checkpoint of the wait block holds the files as they are there, the record included, not as the checks saw them.
        var atWait = Assert.Single((await factory.Core.Engine.Get(first.Id, false)).Checkpoints!);
        Assert.Contains("docs/playtests.md", atWait.Repos.Single().Changed!);

        // Meanwhile the project moves on: the workflow gets a stricter reviewer and one more, in the new format; a tool
        // changes and is committed; a file is new and not committed; and the project adds a file the worktree has too.
        Develop(factory, 3, Reviewer("visual", "Review the look against the references, strictly."), Reviewer("play", "Review the play."));
        Write(factory.Project, "tools/check.txt", "check v2\n");
        Write(factory.Project, "docs/game-limits.json", "{\"p95\": 30}\n");
        RepoTests.Git(factory.Project, "add", "tools/check.txt", "docs/game-limits.json");
        RepoTests.Git(factory.Project, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "--quiet", "-m", "stricter");
        Write(factory.Project, "MASTER_PROMPT.md", "new, not committed\n");

        string[] Refs() => Lines(RepoTests.Output(factory.Project, "for-each-ref", "--format=%(refname) %(objectname)"));
        int Rows()
        {
            using var db = factory.Core.Store.Open();
            return db.Runs.Count() + db.Checkpoints.Count() + db.Events.Count() + db.Blocks.Count();
        }
        var (refs, rows) = (Refs(), Rows());
        var status = RepoTests.Output(worktree!, "status", "--porcelain");
        var headAndBranch = RepoTests.Output(worktree!, "rev-parse", "HEAD", "--abbrev-ref", "HEAD");
        var index = File.ReadAllBytes(RepoTests.Output(worktree!, "rev-parse", "--path-format=absolute", "--git-path", "index"));

        // The preview: what would be kept, where the workflow comes from, and what lies between project and worktree.
        var preview = await Preview(factory, first.Id, "develop", fresh: true, migrate: true);
        Assert.Null(preview.Refused);
        Assert.Empty(preview.Faults);
        Assert.Equal(CheckpointState.Complete, preview.CheckpointState);
        Assert.Equal((worktree, @base, Folder(factory, "develop")), (preview.Worktree, preview.Base, preview.WorkflowFolder));
        var files = preview.Checkpoint.Single();
        Assert.Equal(["Game/Assets/Run.cs", "Game/Assets/Run.cs.meta", "README.md", "docs/game-limits.json", "docs/playtests.md"], files.Changed!.Order(StringComparer.Ordinal));
        Assert.Equal(["Evidence/", "cache/"], files.Ignored.Order(StringComparer.Ordinal));
        var drift = preview.Drift!;
        Assert.Equal(@base, drift.Base);
        Assert.Equal(["docs/game-limits.json", "tools/check.txt"], drift.Project.Order(StringComparer.Ordinal));
        Assert.Contains("MASTER_PROMPT.md", drift.Uncommitted);
        Assert.Contains(".alta/factory/workflows/develop/workflow.json", drift.Uncommitted);
        Assert.Contains("Game/Assets/Run.cs", drift.Worktree);
        // The one true overlap: a path the project committed and the worktree has as a new file.
        Assert.Equal(["docs/game-limits.json"], drift.Overlap);
        // How the workflow differs from the one the run started with: the stricter reviewer, the one more and the format.
        var changes = preview.Changes!;
        Assert.Equal(["play"], changes.Added);
        Assert.Empty(changes.Removed);
        Assert.Equal(["visual: prompt"], changes.Changed.Select(c => $"{c.Block}: {string.Join(", ", c.What)}"));
        Assert.Equal(["visual.pass -> play", "play.rework -> lead", "play.pass -> record"], changes.ConnectionsAdded);
        Assert.Equal(["visual.pass -> record"], changes.ConnectionsRemoved);
        Assert.Equal(["version"], changes.Settings);
        Assert.Equal((0, 0, false), (preview.Done.Length, preview.Possible.Length, preview.NeedsEffects));
        // Whether its agents and its command act outward, the Factory cannot say: of the workflow, and of what ran.
        Assert.Equal(["lead", "unity", "visual", "play", "record"], preview.Unclear);
        Assert.Equal(["lead", "unity", "visual", "record"], preview.UnclearRan);
        // The preview wrote nothing: not into the repository, not into the database, not into the worktree.
        Assert.Equal(refs, Refs());
        Assert.Equal(rows, Rows());
        Assert.Equal(status, RepoTests.Output(worktree!, "status", "--porcelain"));
        Assert.Equal(index, File.ReadAllBytes(RepoTests.Output(worktree!, "rev-parse", "--path-format=absolute", "--git-path", "index")));

        // A preview of the past is refused: the files changed since.
        Write(worktree!, "Game/Assets/Late.cs", "class Late {}\n");
        var stale = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, first.Id, "develop", "Polish the HUD.", preview));
        Assert.StartsWith("Something changed since the preview", stale.Text.En);
        File.Delete(Path.Combine(worktree!, "Game/Assets/Late.cs"));
        // So is one of another project: a file it has not committed reads otherwise now, at the same path.
        Write(factory.Project, "MASTER_PROMPT.md", "new, not committed, and edited since\n");
        await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, first.Id, "develop", "Polish the HUD.", preview));
        Write(factory.Project, "MASTER_PROMPT.md", "new, not committed\n");
        // And a file that changes after the preview matched, while the checkpoint is written: nothing is handed over.
        var late = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, first.Id, "develop", "Polish the HUD.", preview,
            at: reached => { if (reached == "checked") Write(worktree!, "Game/Assets/Late.cs", "class Late {}\n"); }));
        Assert.StartsWith("Something changed since the preview", late.Text.En);
        File.Delete(Path.Combine(worktree!, "Game/Assets/Late.cs"));
        var stands = await factory.Core.Engine.Get(first.Id, false);
        Assert.Equal((RunStatus.Running, null, BlockStatus.Waiting), (stands.Status, stands.ContinuedBy, stands.Blocks.Last().Status));
        await using (var db = factory.Core.Store.Open()) Assert.Equal(1, await db.Runs.CountAsync());

        var second = await Continue(factory, first.Id, "develop", "Polish the HUD.", await Preview(factory, first.Id, "develop", fresh: true, migrate: true), by: new RunOrigin("canvas"));
        second = await factory.Until(second.Id, r => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting), "the run that continues waits for its owner");

        // The run before ended as continued and keeps what it was; the new one owns the worktree and has the workflow as it is now.
        var ended = await factory.Core.Engine.Get(first.Id, false);
        Assert.Equal((RunStatus.Finished, "continued", second.Id, worktree), (ended.Status, ended.Outcome, ended.ContinuedBy, ended.Worktree));
        // The checkpoint of the attempt that was refused stays, as one more of the run.
        Assert.Equal(["wait", "continue", "continue"], ended.Checkpoints!.Select(c => c.Kind));
        // What it handed over: the files of its last checkpoint, on the commit it began from.
        Assert.Equal((@base, CheckpointState.Complete), (ended.Checkpoints![2].Repos.Single().Head, ended.Checkpoints[2].State));
        Assert.Contains(ended.Events!, e => e is { Kind: "continue", By.Kind: "canvas" } && e.Detail!.Contains(second.Id));
        Assert.Equal((first.Id, worktree, @base, "Polish the HUD."), (second.Continues, second.Worktree, second.TargetCommit, second.Task));
        Assert.Contains("\"play\"", second.Definition);
        Assert.Contains("\"version\":3", second.Definition);
        // Nothing changed for the lead of the new run before it wrote: the same files, the same commit, the same branch.
        Assert.Equal(status + "\n" + headAndBranch, beforeFirstWrite);

        // Every block ran afresh, the new reviewer too, in sessions of its own; no approval came along.
        Assert.Equal(["lead", "unity", "visual", "play", "record", "owner"], second.Blocks.Select(b => b.Block));
        Assert.All(second.Blocks, b => Assert.Equal((0, null), (b.Round, b.CarriedFrom)));
        Assert.Equal(7, factory.Alta.SessionCount);
        Assert.DoesNotContain(second.Blocks.Select(b => b.Session).Intersect(first.Blocks.Select(b => b.Session)), s => s != null);

        // The lead reads what the run before left; a reviewer who reads only the checks learns no earlier verdict,
        // neither from the review nor through the record.
        string FirstPrompt(string block) => prompts.Last(p => p.Block == block).Prompt;
        var lead = FirstPrompt("lead");
        Assert.Contains($"This run continues the run {first.Id}", lead);
        Assert.Contains("history, not an approval", lead);
        Assert.Contains("Task: Polish the HUD.", lead);
        Assert.Matches(@"\nBase: (\S+ at )?[0-9a-f]{40}\n", lead);
        Assert.Contains("The task of that run: Build the first level.", lead);
        Assert.Contains($"refs/factory/{first.Id}/3", lead);
        foreach (var mark in new[] { "LEADMARK-1", "VISUALMARK", "RECORDMARK" }) Assert.Contains(mark, lead);
        foreach (var reviewer in new[] { "visual", "play" })
        {
            var prompt = FirstPrompt(reviewer);
            Assert.Contains($"This run continues the run {first.Id}", prompt);
            Assert.Contains("Earlier results of that run", prompt);
            Assert.Contains("- unity (round 1, pass)", prompt[prompt.IndexOf("Earlier results of that run")..]);
            foreach (var mark in new[] { "LEADMARK-1", "VISUALMARK", "RECORDMARK" }) Assert.DoesNotContain(mark, prompt);
        }
        Assert.Contains("strictly", FirstPrompt("visual"));

        // The product and the earlier evidence are still there, beside the new; what git ignores is in no checkpoint.
        foreach (var path in new[] { "Game/Assets/Run.cs", "Game/Assets/Run.cs.meta", "Game/Assets/Hud.cs", "docs/game-limits.json", "Evidence/round-1/current.txt", "Evidence/round-2/current.txt", "cache/import.bin" })
            Assert.True(File.Exists(Path.Combine(worktree!, path)), path);
        Assert.Equal("{\"p95\": 50}", File.ReadAllText(Path.Combine(worktree!, "docs/game-limits.json")).Trim());
        var handedOver = ended.Checkpoints![2].Repos.Single().Commit!;
        Assert.DoesNotContain(Lines(RepoTests.Output(factory.Project, "ls-tree", "-r", "--name-only", handedOver)), path => path.StartsWith("Evidence/") || path.StartsWith("cache/"));

        // Cleaning up after the run before does not touch what is the new run's now.
        var refused = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.CleanupWorktree(first.Id));
        Assert.Equal($"Run {second.Id} took over the worktree of this run.", refused.Text.En);
        // And it is not continued a second time: one run continues a run.
        var again = await Preview(factory, first.Id, "develop", fresh: true, migrate: true);
        Assert.Equal($"Run {second.Id} took over the worktree of this run.", again.Refused!.En);
        await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, first.Id, "develop", "Again.", again));
        await factory.Core.Engine.DeleteRun(first.Id);
        Assert.True(Directory.Exists(worktree));
        Assert.Equal(handedOver, RepoTests.Output(factory.Project, "rev-parse", $"refs/factory/{first.Id}/3"));
        Assert.Equal(first.Id, (await factory.Core.Engine.Get(second.Id, false)).Continues);
        // With the run that continued it, its references go too.
        await factory.Core.Engine.Cancel(second.Id);
        await factory.Core.Engine.DeleteRun(second.Id);
        Assert.Empty(Lines(RepoTests.Output(factory.Project, "for-each-ref", "--format=%(refname)", "refs/factory/")));
        Assert.True(Directory.Exists(worktree));
    }

    private static void Preset(TestFactory factory, string name, string prompt)
    {
        Directory.CreateDirectory(Path.Combine(factory.Project, ".alta", "factory", "agents"));
        File.WriteAllText(Path.Combine(factory.Project, ".alta", "factory", "agents", name + ".md"), "---\nports: next\noutputs: criteria\n---\n" + prompt + "\n");
    }

    // A workflow of every kind of change a person makes: an agent, one from a preset, a script with its file, a Quality
    // gates block, a subflow, a command, and the owner with a limit for the way back.
    private static void Product(TestFactory factory, bool changed)
    {
        Preset(factory, "triage", changed ? "Triage the issue, strictly." : "Triage the issue.");
        factory.Workflow("gates", [Command("lint", changed ? "true" : "exit 0"), new { id = "ok", type = "exit" }], ["start.next -> lint", "lint.pass -> ok"]);
        object[] blocks =
        [
            changed ? new { id = "lead", type = "agent", prompt = "Build it well.", tier = "standard", reads = new[] { "gate" } } : new { id = "lead", type = "agent", prompt = "Build.", tier = "quick", reads = (string[]?)null },
            new { id = "triage", type = "agent", use = "triage" },
            Script("probe"),
            new { id = "gate", type = "checks", checks = new[] { new { name = "test", command = changed ? "make test-all" : "make test" } } },
            new { id = "gates", type = "flow", flow = "gates", ports = new[] { "ok" } },
            changed ? Agent("play", "Play it.") : Command("old", "exit 0"),
            changed ? Wait("owner", "approve", "rework", "stop") : Wait("owner", "approve", "rework")
        ];
        string[] connections = ["start.next -> lead", "lead.next -> triage", "triage.next -> probe", "probe.next -> gate", "gate.pass -> gates", "gate.fail -> lead", "owner.approve -> end",
            .. changed ? new[] { "gates.ok -> play", "play.next -> owner", "owner.rework -> lead max=2", "owner.stop -> end" } : ["gates.ok -> old", "old.pass -> owner", "owner.rework -> lead max=1"]];
        factory.Workflow("product", changed ? new { maxReturns = 1, inputs = new[] { new { name = "target" } } } : new { maxReturns = 2, inputs = (object[]?)null }, blocks, connections,
            ("probe.ts", changed ? "export const result = { port: 'next', output: { strict: true } };" : "export const result = { port: 'next' };"));
    }

    // What a person sees of a changed workflow: the blocks, connections and settings that make a run do otherwise, as the
    // file names them, and nothing of where the canvas draws them, what it calls them or in which order it lists them.
    [Fact]
    public async Task Two_versions_of_a_workflow_differ_in_what_a_run_does_and_not_in_how_they_are_drawn()
    {
        await using var factory = new TestFactory();
        Product(factory, changed: false);
        var before = factory.Load("product");

        var file = Path.Combine(factory.Project, ".alta", "factory", "workflows", "product", "workflow.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
        json["displayName"] = "The product";
        json["layout"] = System.Text.Json.Nodes.JsonNode.Parse("""{"lead":[10,20]}""");
        var blocks = json["blocks"]!.AsArray().Select(b => b!.DeepClone()).Reverse().ToArray();
        foreach (var block in blocks)
        {
            block["label"] = "Shown";
            block["description"] = "On the card";
            block["appearance"] = System.Text.Json.Nodes.JsonNode.Parse("""{"width":300,"height":150,"color":"blue","icon":"bot"}""");
        }
        json["blocks"] = new System.Text.Json.Nodes.JsonArray(blocks);
        var connections = json["connections"]!.AsArray().Select(c => c!.DeepClone()).Reverse().ToArray();
        foreach (var connection in connections)
        {
            connection["fromSide"] = "bottom";
            connection["waypoints"] = System.Text.Json.Nodes.JsonNode.Parse("[[80,120]]");
        }
        json["connections"] = new System.Text.Json.Nodes.JsonArray(connections);
        File.WriteAllText(file, json.ToJsonString());
        Assert.False(WorkflowDefinition.Changes(before, factory.Load("product")).Any());

        Product(factory, changed: true);
        var changes = WorkflowDefinition.Changes(before, factory.Load("product"));
        Assert.Equal(["play"], changes.Added);
        Assert.Equal(["old"], changes.Removed);
        // The preset changed its prompt, the script its file, the subflow the command of its block, which comes with the
        // blocks the subflow became, after those of the workflow.
        Assert.Equal(["lead: prompt, tier, reads", "triage: prompt, use", "probe: file", "gate: checks", "owner: ports", "gates.lint: command"],
            changes.Changed.Select(c => $"{c.Block}: {string.Join(", ", c.What)}"));
        // A connection is named with its limit, so that another limit reads as one connection gone and one come.
        // The way out of the subflow is named by the block in it that leads there, as the run follows it.
        Assert.Equal(["gates.lint.pass -> play", "owner.rework -> lead (maxReturns 2)", "owner.stop -> end", "play.next -> owner"], changes.ConnectionsAdded.Order(StringComparer.Ordinal));
        Assert.Equal(["gates.lint.pass -> old", "old.pass -> owner", "owner.rework -> lead (maxReturns 1)"], changes.ConnectionsRemoved.Order(StringComparer.Ordinal));
        Assert.Equal(["maxReturns", "inputs"], changes.Settings);
        // A time limit is a field of the file, and only that.
        factory.Workflow("timed", [new { id = "work", type = "command", command = "exit 0", timeout = "60" }], ["start.next -> work", "work.pass -> end"]);
        var timed = factory.Load("timed");
        Assert.Equal(["work: timeout"], WorkflowDefinition.Changes(timed, timed with { Blocks = [timed.Blocks[0] with { Timeout = "120" }] }).Changed.Select(c => $"{c.Block}: {string.Join(", ", c.What)}"));
    }

    // The notice of a run says its workflow changed exactly when the preview of continuing it names a change.
    [Fact]
    public async Task The_notice_of_a_changed_workflow_and_the_preview_of_continuing_agree()
    {
        await using var factory = new TestFactory();
        var (run, _) = await CheckpointTests.Waiting(factory);
        async Task<(bool Notice, bool Preview)> Both() => (await factory.Core.WorkflowChanged(run.Id), (await Preview(factory, run.Id, "build")).Changes!.Any());

        // Another name and another order of the blocks: neither says the workflow changed.
        factory.Workflow("build", new { worktree = true, keepWorktree = true, displayName = "Build the product" }, [Wait("owner", "approve", "rework"), Command("work", "exit 0")],
            ["owner.approve -> end", "owner.rework -> work", "work.pass -> owner", "start.next -> work"]);
        Assert.Equal((false, false), await Both());

        factory.Workflow("build", new { worktree = true, keepWorktree = true }, [Command("work", "exit 1"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        Assert.Equal((true, true), await Both());
        Assert.Equal("work", Assert.Single((await Preview(factory, run.Id, "build")).Changes!.Changed).Block);
    }

    // The service ends after each step of continuing. Afterwards exactly one run owns the worktree, and it is either the
    // run as it stood, with a checkpoint more, or the new run on its way with all it carries; never one with a part of it.
    [Theory]
    [InlineData("checked", false, false)]
    [InlineData("pending", false, false)]
    [InlineData("ref:", false, false)]
    [InlineData("complete", false, false)]
    [InlineData("kept", false, false)]
    [InlineData("switched", true, false)]
    [InlineData("started", true, false)]
    [InlineData("kept", false, true)]
    [InlineData("switched", true, true)]
    [InlineData("started", true, true)]
    public async Task A_service_that_ends_while_a_run_is_continued_leaves_one_owner_of_the_worktree(string step, bool switched, bool fresh)
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await CheckpointTests.Waiting(factory);
        Write(worktree, "src/new.txt", "the product\n");
        var preview = await Preview(factory, run.Id, "build", fresh: fresh);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Continue(factory, run.Id, "build", "Go on.", preview,
            at: reached => { if (reached == step) throw new InvalidOperationException("the service ends here"); }));
        await factory.Restart();

        List<RunRow> runs;
        await using (var db = factory.Core.Store.Open()) runs = await db.Runs.AsNoTracking().ToListAsync();
        var owner = Assert.Single(runs, r => r.Worktree == worktree && r.ContinuedBy == null);
        var before = await factory.Core.Engine.Get(run.Id, false);
        Assert.DoesNotContain(before.Checkpoints!, c => c.State == CheckpointState.Pending);
        Assert.Equal("the product", File.ReadAllText(Path.Combine(worktree, "src/new.txt")).Trim());
        await using (var db = factory.Core.Store.Open())
            Assert.Equal(switched && !fresh ? [(owner.Id, "work", (string?)run.Id)] : [],
                await db.Blocks.AsNoTracking().Where(b => b.CarriedFrom != null).Select(b => ValueTuple.Create(b.RunId, b.BlockId, b.CarriedFrom)).ToListAsync());
        if (!switched)
        {
            // Nothing was handed over: the run waits as it did, and can be continued again.
            Assert.Equal((run.Id, 1), (owner.Id, runs.Count));
            Assert.Equal((RunStatus.Running, null, BlockStatus.Waiting), (before.Status, before.ContinuedBy, before.Blocks.Last().Status));
            var again = await Continue(factory, run.Id, "build", "Go on.", await Preview(factory, run.Id, "build", fresh: fresh));
            Assert.Equal(run.Id, again.Continues);
        }
        else
        {
            // The new run has the worktree and goes on by itself, as any run does after a start of the service.
            Assert.Equal((2, run.Id), (runs.Count, owner.Continues));
            Assert.Equal((RunStatus.Finished, "continued", owner.Id, worktree), (before.Status, before.Outcome, before.ContinuedBy, before.Worktree));
            // A command of it that was running when the service ended has no result, as in any run: a retry runs it.
            bool AtOwner(RunInfo r) => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting);
            var next = await factory.Until(owner.Id, r => AtOwner(r) || r.Status == RunStatus.Blocked, "the new run goes on");
            if (!AtOwner(next))
            {
                Assert.Contains("The service ended while 'cli.run' was running", next.Error!.En);
                await factory.Core.Engine.Retry(owner.Id, "work");
                next = await factory.Until(owner.Id, AtOwner, "the new run reaches its owner");
            }
            Assert.Equal(worktree, next.Worktree);
        }
    }

    [Fact]
    public async Task A_run_is_not_continued_while_it_works_by_an_agent_past_a_person_or_with_a_workflow_that_has_faults()
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await CheckpointTests.Waiting(factory);

        // The session of an agent does not continue a run past the person it waits for.
        var byAgent = await Preview(factory, run.Id, "build", new RunOrigin("agent", "session-1"), migrate: true);
        Assert.StartsWith("A person decides at 'owner'", byAgent.Refused!.En);
        await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "build", "Go on.", byAgent, by: new RunOrigin("agent", "session-1")));

        // A workflow that cannot start continues nothing, and the run stands where it stood.
        factory.Workflow("broken", new { worktree = true }, [Wait("owner", "approve")], ["start.next -> owner"]);
        var broken = await Preview(factory, run.Id, "broken", migrate: true);
        Assert.NotEmpty(broken.Faults);
        Assert.Throws<WorkflowException>(() => factory.Load("broken"));

        // Begun afresh without a task, and for a run in the folder of the project, there is nothing to continue.
        var preview = await Preview(factory, run.Id, "build", fresh: true, migrate: true);
        await Assert.ThrowsAsync<WorkflowException>(() => Continue(factory, run.Id, "build", " ", preview));
        var (here, _) = await CheckpointTests.Waiting(factory, "here", new { worktree = false });
        Assert.StartsWith("This run has no worktree of its own", (await Preview(factory, here.Id, "here", migrate: true)).Refused!.En);

        // A block that works: the run is continued when none does.
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
        factory.Workflow("slow", new { worktree = true, keepWorktree = true }, [Command("work", TestShell.WritePidThenWait(30)), Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> owner", "owner.approve -> end"]);
        var slow = await factory.Start("slow");
        await factory.Until(slow.Id, r => r.Worktree != null, "the slow run has its worktree");
        Assert.Equal("'work' is still working. A run is continued when none of its blocks works.", (await Preview(factory, slow.Id, "slow", migrate: true)).Refused!.En);
        await factory.Core.Engine.Cancel(slow.Id);
        // Cancelled, it can be continued: its worktree is still there.
        Assert.Null((await Preview(factory, slow.Id, "slow", migrate: true)).Refused);
        Assert.Equal(RunStatus.Running, (await factory.Core.Engine.Get(run.Id, false)).Status);
        Assert.True(Directory.Exists(worktree));
    }

    [Fact]
    public async Task The_session_of_an_agent_continues_no_run_past_a_person_when_another_branch_of_it_failed()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        // Two branches: one waits for its owner, the other fails. The run stops, and still waits for the person.
        factory.Workflow("fork", new { worktree = true, keepWorktree = true },
            [Command("begin", "exit 0"), Wait("owner", "approve"), Command("breaks", "exit 3"), Command("after", "exit 0", join: "all")],
            ["start.next -> begin", "begin.pass -> owner", "begin.pass -> breaks", "owner.approve -> after", "breaks.pass -> after", "after.pass -> end"]);
        var run = await factory.Start("fork");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked && r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting), "the run stopped, and waits for its owner");
        await factory.Core.Engine.Settled();
        Assert.DoesNotContain(run.Blocks, b => b.Status is BlockStatus.Running or BlockStatus.Asking);
        int Rows()
        {
            using var db = factory.Core.Store.Open();
            return db.Runs.Count() + db.Checkpoints.Count();
        }
        var rows = Rows();

        var agent = new RunOrigin("agent", "session-1");
        var byAgent = await Preview(factory, run.Id, "fork", agent);
        Assert.StartsWith("A person decides at 'owner'", byAgent.Refused!.En);
        // The block that failed began: whether it acted outward before it failed, nobody knows.
        Assert.Equal(["begin", "breaks"], byAgent.UnclearRan);
        await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "fork", "Go on.", byAgent, by: agent));
        // Nor with the confirmation a person got.
        var byPerson = await Preview(factory, run.Id, "fork", new RunOrigin("canvas"));
        Assert.Null(byPerson.Refused);
        var refused = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "fork", "Go on.", byPerson, by: agent));
        Assert.StartsWith("A person decides at 'owner'", refused.Text.En);

        // Nothing was kept and nothing handed over: the run stands where it stood, and owns its worktree.
        var stands = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((RunStatus.Blocked, null, rows), (stands.Status, stands.ContinuedBy, Rows()));
        Assert.Contains(stands.Blocks, b => b.Block == "owner" && b.Status == BlockStatus.Waiting);
        // The person continues it.
        var next = await Continue(factory, run.Id, "fork", "Go on.", byPerson, by: new RunOrigin("canvas"));
        Assert.Equal((run.Id, run.Worktree), (next.Continues, next.Worktree));
    }

    [Fact]
    public async Task What_a_run_did_outward_and_what_the_workflow_can_do_outward_are_named_and_both_together_ask_for_a_word_of_their_own()
    {
        await using var factory = new TestFactory();
        object[] blocks = [Command("work", "exit 0"), new { id = "post", type = "comment", body = "Done." }, Wait("owner", "approve", "rework")];
        string[] connections = ["start.next -> work", "work.pass -> post", "post.next -> owner", "owner.rework -> work", "owner.approve -> end"];
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("publish", new { worktree = true, keepWorktree = true }, blocks, connections);
        var run = await factory.Start("publish");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting) && r.Checkpoints!.Length > 0, "the run waits");
        await factory.Core.Engine.Settled();

        // A workflow that newly acts outward is shown, also when the run before did nothing of the kind.
        factory.Workflow("quiet", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("owner", "approve")], ["start.next -> work", "work.pass -> owner", "owner.approve -> end"]);
        var quiet = await Preview(factory, run.Id, "quiet", migrate: true);
        Assert.Equal(["post"], quiet.Done.Select(e => e.Block));
        Assert.Empty(quiet.Possible);
        Assert.False(quiet.NeedsEffects);
        factory.Workflow("louder", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), new { id = "push", type = "git", args = "push origin HEAD" }, Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> push", "push.pass -> owner", "owner.approve -> end"]);
        Assert.Equal([("push", "git")], (await Preview(factory, run.Id, "louder", fresh: true, migrate: true)).Possible.Select(e => (e.Block, e.Type)));
        // Gone on at the owner, the run cannot come to the push any more: nothing there acts outward, nor is unclear.
        var atOwner = await Preview(factory, run.Id, "louder", migrate: true);
        Assert.Equal(["owner"], atOwner.Entries);
        Assert.Equal((0, 0), (atOwner.Possible.Length, atOwner.Unclear.Length));

        var preview = await Preview(factory, run.Id, "publish", migrate: true);
        Assert.Equal([("post", "comment")], preview.Done.Select(e => (e.Block, e.Type)));
        Assert.Equal([("post", "comment")], preview.Possible.Select(e => (e.Block, e.Type)));
        Assert.Equal(["work"], preview.Unclear);
        Assert.True(preview.NeedsEffects);
        var refused = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "publish", "Go on.", preview));
        Assert.StartsWith("The run acted outward already", refused.Text.En);
        Assert.Equal(RunStatus.Running, (await factory.Core.Engine.Get(run.Id, false)).Status);

        var next = await Continue(factory, run.Id, "publish", "Go on.", await Preview(factory, run.Id, "publish", migrate: true), allowEffects: true);
        var ended = await factory.Core.Engine.Get(run.Id, false);
        Assert.Contains("\"allowedEffects\":true", ended.Events!.Single(e => e.Kind == "continue").Detail);
        // The run that continues is told what went outward already.
        await using var db = factory.Core.Store.Open();
        Assert.Contains("\"effects\":[{\"block\":\"post\",\"type\":\"comment\"", (await db.Runs.AsNoTracking().SingleAsync(r => r.Id == next.Id)).Handover);
    }

    [Fact]
    public async Task A_confirmation_holds_for_the_inputs_and_for_where_the_run_stood_and_an_agent_that_ran_is_named_whatever_the_workflow()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Alta.Repository = factory.Project;
        factory.Alta.Answer = _ => Result("next");
        var settings = new
        {
            worktree = true, keepWorktree = true,
            inputs = new object[] { new { name = "target", choices = new[] { "game", "editor" }, @default = "editor" }, new { name = "note" } }
        };
        factory.Workflow("aim", settings, [Agent("lead", "Build."), Wait("first", "on"), Wait("second", "approve")],
            ["start.next -> lead", "lead.next -> first", "first.on -> second", "second.approve -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("aim"), factory.Request("aim") with { Inputs = new() { ["target"] = "game" } }, "alta-1");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "first" && b.Status == BlockStatus.Waiting) && r.Checkpoints!.Length > 0, "the run waits");
        await factory.Core.Engine.Settled();

        // The values the new run would start with, and where each comes from.
        var preview = await Preview(factory, run.Id, "aim", migrate: true);
        Assert.Equal([new ContinueInput("target", "game", "run"), new ContinueInput("note", "", "default")], preview.Inputs);
        Dictionary<string, string> editor = new() { ["target"] = "editor" };
        var other = await Preview(factory, run.Id, "aim", inputs: editor, migrate: true);
        Assert.Equal(new ContinueInput("target", "editor", "given"), other.Inputs[0]);
        Assert.NotEqual(preview.Confirmation, other.Confirmation);
        // The confirmation of one target continues nothing with another, although both are values the workflow takes.
        var aimed = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "aim", "Go on.", preview, inputs: editor));
        Assert.StartsWith("Something changed since the preview", aimed.Text.En);

        // Nor after the run went on to another wait block, with every file as it was.
        await factory.Core.Engine.Decide(run.Id, "first", "on", null, by: Person);
        await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "second" && b.Status == BlockStatus.Waiting), "the run waits again");
        await factory.Core.Engine.Settled();
        var moved = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "aim", "Go on.", preview));
        Assert.StartsWith("Something changed since the preview", moved.Text.En);
        Assert.Null((await factory.Core.Engine.Get(run.Id, false)).ContinuedBy);

        // A workflow without an agent or a command: the Factory knows of nothing that acts outward, and still names the agent that ran.
        factory.Workflow("plain", new { worktree = true, keepWorktree = true }, [Wait("owner", "approve")], ["start.next -> owner", "owner.approve -> end"]);
        var plain = await Preview(factory, run.Id, "plain", migrate: true);
        Assert.Equal((0, 0, 0), (plain.Done.Length, plain.Possible.Length, plain.Unclear.Length));
        Assert.Equal(["lead"], plain.UnclearRan);
        Assert.Equal(["note", "target"], plain.DroppedInputs);

        var next = await Continue(factory, run.Id, "aim", "Go on.", await Preview(factory, run.Id, "aim", inputs: editor, migrate: true), inputs: editor);
        Assert.Equal("editor", next.Inputs!["target"]);
    }

    // A workflow that works in no worktree, or in a repository the run did not have, would run its commands elsewhere than
    // in what is handed over: it continues nothing, whatever the confirmation, and the run stands as it stood.
    [Fact]
    public async Task A_workflow_without_a_worktree_or_with_a_repository_the_run_did_not_have_continues_nothing()
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await CheckpointTests.Waiting(factory);
        Write(worktree, "src/new.txt", "the product\n");
        int Rows()
        {
            using var db = factory.Core.Store.Open();
            return db.Runs.Count() + db.Checkpoints.Count() + db.RunRepos.Count();
        }
        var (rows, refs) = (Rows(), RepoTests.Output(factory.Project, "for-each-ref", "--format=%(refname)"));
        object[] blocks = [Command("work", "exit 0"), Wait("owner", "approve", "rework")];
        string[] connections = ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"];

        foreach (var (workflow, settings, said) in new (string, object, string)[]
        {
            ("here", new { keepWorktree = true }, "This workflow works in no worktree"),
            ("off", new { worktree = false }, "This workflow works in no worktree"),
            ("wider", new { worktree = true, repos = new object[] { new { name = "svc" } } }, "The workflow names the repository 'svc', which this run did not work in")
        })
        {
            factory.Workflow(workflow, settings, blocks, connections);
            var preview = await Preview(factory, run.Id, workflow, migrate: true);
            Assert.Null(preview.Refused);
            Assert.StartsWith(said, Assert.Single(preview.Faults).En);
            var refused = await Assert.ThrowsAsync<WorkflowException>(() => Continue(factory, run.Id, workflow, "Go on.", preview));
            Assert.StartsWith(said, refused.Errors.Single().En);
            // Nor with the confirmation of a workflow that can continue it.
            var other = (await Preview(factory, run.Id, "build", migrate: true)).Confirmation;
            await Assert.ThrowsAsync<WorkflowException>(() => factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, Address(workflow), "Go on.", other, Origin: Person, Migrate: true),
                factory.Load(workflow), Folder(factory, workflow), "alta-1", null));
        }

        // Nothing was kept and nothing handed over.
        Assert.Equal((rows, refs), (Rows(), RepoTests.Output(factory.Project, "for-each-ref", "--format=%(refname)")));
        var stands = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((RunStatus.Running, null, worktree, BlockStatus.Waiting), (stands.Status, stands.ContinuedBy, stands.Worktree, stands.Blocks.Last().Status));
        Assert.Null((await Preview(factory, run.Id, "build", migrate: true)).Faults.FirstOrDefault());
    }

    // The commands and checks of a run that continues work in the worktree it took over, not in the folder of the project.
    [Fact]
    public async Task The_commands_of_a_run_that_continues_work_in_the_worktree_it_took_over()
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await CheckpointTests.Waiting(factory);
        Write(worktree, "handed.txt", "the product\n");
        factory.Workflow("build", new { worktree = true, keepWorktree = true },
            [Command("needs", TestShell.Exists("handed.txt")), Command("work", TestShell.Of("echo continued > where.txt", "echo continued> where.txt")),
                new { id = "gate", type = "checks", checks = new[] { new { name = "here", command = TestShell.Exists("where.txt") } } }, Wait("owner", "approve", "rework")],
            ["start.next -> needs", "needs.pass -> work", "work.pass -> gate", "gate.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var next = await Continue(factory, run.Id, "build", "Go on.", await Preview(factory, run.Id, "build", fresh: true, migrate: true));
        next = await factory.Until(next.Id, r => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting) || r.Status == RunStatus.Blocked, "the run that continues waits for its owner");
        Assert.Equal(["needs:pass", "work:pass", "gate:pass", "owner:"], next.Blocks.Select(b => b.Block + ":" + b.Port));
        Assert.Equal(worktree, next.Worktree);
        Assert.Equal("continued", File.ReadAllText(Path.Combine(worktree, "where.txt")).Trim());
        Assert.False(File.Exists(factory.File("where.txt")));
    }

    // A further repository whose worktree a clean-up removed before the run is continued is handed over without the claim
    // of who made it: the first block of the new run that needs it makes a new one, and nothing waits for it.
    [Fact]
    public async Task A_repository_whose_worktree_was_removed_gets_a_new_one_in_the_run_that_continues()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var svc = RepoTests.Repo(factory, "svc");
        factory.Workflow("two", new { worktree = true, keepWorktree = true, repos = new object[] { new { name = "svc" } } },
            [Command("work", "exit 0"), new { id = "there", type = "command", repo = "svc", command = TestShell.Of("echo here > made.txt", "echo here> made.txt") }, Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> there", "there.pass -> owner", "owner.approve -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("two"), factory.Request("two") with { Repos = new() { ["svc"] = svc } }, "alta-1");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting) && r.Checkpoints!.Length > 0, "the run waits");
        await factory.Core.Engine.Settled();
        var there = run.Repos!.Single().Worktree!;
        Write(run.Worktree!, "src/new.txt", "the product\n");
        File.Delete(Path.Combine(there, "made.txt"));

        // The run ends; its own worktree has changes and stays, that of the repository is clean and goes.
        await factory.Core.Engine.Cancel(run.Id);
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.CleanupWorktree(run.Id));
        Assert.False(Directory.Exists(there));
        await using (var db = factory.Core.Store.Open())
            Assert.Equal((null, null), await db.RunRepos.Where(r => r.RunId == run.Id).Select(r => ValueTuple.Create(r.Worktree, r.WorktreeOwner)).SingleAsync());

        var next = await Continue(factory, run.Id, "two", "Go on.", await Preview(factory, run.Id, "two", fresh: true));
        next = await factory.Until(next.Id, r => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting) || r.Status == RunStatus.Blocked, "the run that continues waits for its owner");
        Assert.Equal(["work:pass", "there:pass", "owner:"], next.Blocks.Select(b => b.Block + ":" + b.Port));
        var made = next.Repos!.Single().Worktree!;
        Assert.Equal("here", File.ReadAllText(Path.Combine(made, "made.txt")).Trim());
        Assert.Equal((run.Worktree, "the product"), (next.Worktree, File.ReadAllText(Path.Combine(run.Worktree!, "src/new.txt")).Trim()));
    }

    [Fact]
    public async Task A_run_with_further_repositories_hands_all_its_worktrees_over_or_none()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var svc = RepoTests.Repo(factory, "svc");
        factory.Workflow("two", new { worktree = true, keepWorktree = true, repos = new object[] { new { name = "svc" } } },
            [Command("work", "exit 0"), new { id = "there", type = "command", repo = "svc", command = "exit 0" }, Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> there", "there.pass -> owner", "owner.approve -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("two"), factory.Request("two") with { Repos = new() { ["svc"] = svc } }, "alta-1");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting) && r.Checkpoints!.Length > 0, "the run waits");
        await factory.Core.Engine.Settled();
        var there = run.Repos!.Single().Worktree!;
        Write(there, "service.txt", "new in the service\n");

        // The repository of the service cannot be read: nothing is kept of either, and nothing is handed over.
        File.Move(Path.Combine(there, ".git"), Path.Combine(there, ".git-away"));
        var unreadable = await Preview(factory, run.Id, "two");
        Assert.StartsWith("The files cannot be kept as a checkpoint", unreadable.Refused!.En);
        await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "two", "Go on.", unreadable));
        Assert.Equal((RunStatus.Running, null), ((await factory.Core.Engine.Get(run.Id, false)).Status, (await factory.Core.Engine.Get(run.Id, false)).ContinuedBy));
        File.Move(Path.Combine(there, ".git-away"), Path.Combine(there, ".git"));

        var preview = await Preview(factory, run.Id, "two");
        Assert.Equal(["", "svc"], preview.Checkpoint.Select(r => r.Name));
        var next = await Continue(factory, run.Id, "two", "Go on.", preview);
        Assert.Equal((run.Worktree, there), (next.Worktree, next.Repos!.Single().Worktree));
        var kept = (await factory.Core.Engine.Get(run.Id, false)).Checkpoints!.Last();
        Assert.Equal(["", "svc"], kept.Repos.Select(r => r.Name));
        Assert.Equal(kept.Repos[1].Commit, RepoTests.Output(svc, "rev-parse", $"refs/factory/{run.Id}/{kept.Number}"));
        // The run before still names where it worked.
        Assert.Equal(there, (await factory.Core.Engine.Get(run.Id, false)).Repos!.Single().Worktree);
    }

    private static async Task<RunInfo> Waits(TestFactory factory, string run, string block, string what) =>
        await factory.Until(run, r => r.Blocks.Any(b => b.Block == block && b.Status == BlockStatus.Waiting) && (r.Worktree == null || r.Checkpoints!.Length > 0), what);

    private static string[] Rounds(RunInfo run) => run.Blocks.Select(b => $"{b.Block}#{b.Round}:{b.Status}{(b.CarriedFrom == null ? "" : ":carried")}").ToArray();

    // The run waits for its owner, and the workflow changed before the token: a block more that two blocks after it read,
    // a block changed, and a block gone. It goes on at the owner with what its blocks gave, and goes round as any run.
    [Fact]
    public async Task A_run_goes_on_at_the_wait_block_it_stood_at_with_the_results_of_its_blocks_and_the_person_decides_there()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("make", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Command("old", "exit 0"), Command("check", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> old", "old.pass -> check", "check.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("make")).Id, "owner", "the run waits for its owner");
        await factory.Core.Engine.Settled();

        factory.Workflow("make", new { worktree = true, keepWorktree = true },
            [Command("work", "true"), Command("brief", "exit 0"), Command("check", "exit 0"), Wait("owner", "approve", "rework"),
                new { id = "review", type = "agent", prompt = "Review.", ports = new[] { "next" }, reads = new[] { "brief" } },
                new { id = "tell", type = "git", args = "log -1 --format=%s {brief.stdout}" }],
            ["start.next -> work", "work.pass -> brief", "brief.pass -> check", "check.pass -> owner", "owner.rework -> work", "owner.approve -> review", "review.next -> tell", "tell.pass -> end"]);
        int Rows()
        {
            using var db = factory.Core.Store.Open();
            return db.Runs.Count() + db.Blocks.Count() + db.Events.Count() + db.Checkpoints.Count();
        }
        var rows = Rows();
        var preview = await Preview(factory, run.Id, "make", migrate: true);
        Assert.Empty(preview.Faults);
        Assert.Equal((false, "owner"), (preview.Fresh, Assert.Single(preview.Entries)));
        Assert.Empty(preview.Beside);
        Assert.Equal([new CarriedResult("work", 0, "pass", true, run.Id, Type: "command"), new CarriedResult("check", 0, "pass", false, run.Id, Type: "command")], preview.Carried);
        var skipped = Assert.Single(preview.Skipped);
        Assert.Equal("brief", skipped.Block);
        Assert.Equal(["review", "tell"], skipped.ReadBy);
        var left = Assert.Single(preview.Left);
        Assert.Equal(("old", 0, "The workflow has no block of this id."), (left.Block, left.Round, left.Why.En));
        // The handover names what is carried no more: only what was left.
        Assert.Contains($"continues the run {run.Id} (projects/test/make) where it stood", preview.Handover);
        Assert.Contains("- old (round 1, pass)", preview.Handover);
        Assert.DoesNotContain("- work (", preview.Handover);

        // Afresh nothing is carried, all is history, and the confirmation is another one.
        var fresh = await Preview(factory, run.Id, "make", fresh: true, migrate: true);
        Assert.Equal((true, 0, 0, 0, 0), (fresh.Fresh, fresh.Entries.Length, fresh.Carried.Length, fresh.Skipped.Length, fresh.Left.Length));
        Assert.Contains("- work (round 1, pass)", fresh.Handover);
        Assert.NotEqual(preview.Confirmation, fresh.Confirmation);
        var stale = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, Address("make"), "Go on.", fresh.Confirmation, Origin: Person, Migrate: true),
            factory.Load("make"), Folder(factory, "make"), "alta-1", null));
        Assert.StartsWith("Something changed since the preview", stale.Text.En);

        // Elsewhere: at the check, the token passes the block more on its way there too.
        var atCheck = await Preview(factory, run.Id, "make", from: ["check"], migrate: true);
        Assert.Equal(["check"], atCheck.Entries);
        // The handover says where the run goes on: not where it stood.
        Assert.Contains($"continues the run {run.Id} (projects/test/make) at 'check':", atCheck.Handover);
        Assert.Equal(("brief", 2), (Assert.Single(atCheck.Skipped).Block, atCheck.Carried.Length));
        // A block the workflow does not have, an entry behind another, and both ways at once continue nothing.
        Assert.Equal("The workflow has no block 'old'.", Assert.Single((await Preview(factory, run.Id, "make", from: ["old"], migrate: true)).Faults).En);
        var unreached = await Preview(factory, run.Id, "make", from: ["check", "owner"], migrate: true);
        Assert.StartsWith("The walk from the start found no way to 'owner'", Assert.Single(unreached.Faults).En);
        // Those faults are about where it goes on, which the dialog says in that row too.
        Assert.Equal(unreached.Faults, unreached.EntryFaults);
        var both = await Preview(factory, run.Id, "make", fresh: true, from: ["check"], migrate: true);
        Assert.StartsWith("Either from the start", Assert.Single(both.Faults).En);
        // A preview with a fault of the request stands for no other request: not for the fresh start alone, nor for an entry
        // without the one the workflow lacks.
        var alone = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, Address("make"), "Go on.", both.Confirmation, Origin: Person, Fresh: true, Migrate: true),
            factory.Load("make"), Folder(factory, "make"), "alta-1", null));
        Assert.StartsWith("Something changed since the preview", alone.Text.En);
        var missing = await Preview(factory, run.Id, "make", from: ["check", "nothere"], migrate: true);
        Assert.Equal("The workflow has no block 'nothere'.", Assert.Single(missing.Faults).En);
        var fewer = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, Address("make"), "", missing.Confirmation, Origin: Person, From: ["check"], Migrate: true),
            factory.Load("make"), Folder(factory, "make"), "alta-1", null));
        Assert.StartsWith("Something changed since the preview", fewer.Text.En);
        // None of the previews wrote anything.
        Assert.Equal(rows, Rows());

        // Without a task of its own the run that continues keeps the task of the run before.
        var next = await Continue(factory, run.Id, "make", " ", preview);
        Assert.Equal(run.Task, next.Task);
        Assert.Equal(["work#0:done:carried", "check#0:done:carried", "owner#0:waiting"], Rounds(next));
        Assert.All(next.Blocks.Where(b => b.CarriedFrom != null), b => Assert.Equal(run.Id, b.CarriedFrom));
        Assert.Contains(next.Events!, e => e.Kind == "continue" && e.Detail!.Contains("\"entries\":[\"owner\"]"));

        // The person decides there: the work goes round again, through the block more, as in any run.
        await factory.Core.Engine.Decide(next.Id, "owner", "rework", null, by: Person);
        next = await factory.Until(next.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the run waits for its owner again");
        Assert.Equal(["work#0:done:carried", "check#0:done:carried", "owner#0:done", "work#1:done", "brief#0:done", "check#1:done", "owner#1:waiting"], Rounds(next));
    }

    // A run goes on with the version of the workflow it has, whatever its file says, unless the person migrates to the
    // workflow as it is now: the preview names the newer version either way and why migrating would not do, and a
    // confirmation holds only for what it was asked with. A file saved and not committed is a change of the project,
    // which makes a preview one of the past, whether it migrates or not.
    [Fact]
    public async Task A_run_goes_on_with_the_version_of_its_workflow_unless_it_migrates()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        object settings = new { worktree = true, keepWorktree = true };
        factory.Workflow("make", settings, [Command("work", "exit 0"), Command("check", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> check", "check.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("make")).Id, "owner", "the run waits for its owner");
        await factory.Core.Engine.Settled();
        var own = await Preview(factory, run.Id, "make");
        Assert.Equal((false, false), (own.Migrate, own.Changes!.Any()));
        Assert.Empty(own.MigrateFaults!);

        // A block more, and one changed: the run would still go on with its own version, and the preview names the newer one.
        factory.Workflow("make", settings, [Command("work", "true"), Command("lint", "exit 0"), Command("check", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> lint", "lint.pass -> check", "check.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var stays = await Preview(factory, run.Id, "make");
        Assert.Equal(("lint", "work"), (string.Join(",", stays.Changes!.Added), string.Join(",", stays.Changes.Changed.Select(c => c.Block))));
        Assert.Empty(stays.MigrateFaults!);
        Assert.Equal(["work", "check", "owner"], stays.Blocks.Select(b => b.Id));
        Assert.Equal([new CarriedResult("work", 0, "pass", false, run.Id, Type: "command"), new CarriedResult("check", 0, "pass", false, run.Id, Type: "command")], stays.Carried);
        Assert.Contains($"continues the run {run.Id} (projects/test/make) where it stood: in the same worktree, with the same workflow.", stays.Handover);
        // Migrating takes the workflow as its file is now, which the same changes name.
        var migrated = await Preview(factory, run.Id, "make", migrate: true);
        Assert.True(migrated.Migrate);
        Assert.Empty(migrated.MigrateFaults!);
        Assert.Equal(("lint", "work"), (string.Join(",", migrated.Changes!.Added), string.Join(",", migrated.Changes.Changed.Select(c => c.Block))));
        Assert.Equal(["work", "lint", "check", "owner"], migrated.Blocks.Select(b => b.Id));
        Assert.True(migrated.Carried.Single(c => c.Block == "work").Changed);
        Assert.Contains("where it stood: in the same worktree, with the workflow as it is now.", migrated.Handover);
        Assert.NotEqual(stays.Confirmation, migrated.Confirmation);

        // A confirmation continues only as it was asked: without migrating not with it, and the other way round.
        foreach (var (confirmation, migrate) in new[] { (stays.Confirmation, true), (migrated.Confirmation, false) })
        {
            var stale = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, Address("make"), "Go on.", confirmation, Origin: Person,
                Migrate: migrate), factory.Load("make"), Folder(factory, "make"), "alta-1", null));
            Assert.StartsWith("Something changed since the preview", stale.Text.En);
        }
        // Another workflow only by migrating to it.
        factory.Workflow("other", settings, [Wait("owner", "approve", "rework")], ["start.next -> owner", "owner.rework -> owner", "owner.approve -> end"]);
        var another = await Assert.ThrowsAsync<FactoryException>(() => Preview(factory, run.Id, "other"));
        Assert.Equal("Without migrating, a run goes on with its own version of 'projects/test/make'. To continue with 'projects/test/other', migrate to it (--migrate).", another.Text.En);
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, Address("other"), "Go on.", stays.Confirmation, Origin: Person),
            null, Folder(factory, "other"), "alta-1", null));
        Assert.Empty((await Preview(factory, run.Id, "other", migrate: true)).Faults);

        // A workflow that could not continue the run is no fault when the run does not migrate to it: the preview says why
        // migrating would not do, beside it.
        factory.Workflow("make", new { keepWorktree = true }, [Command("work", "exit 0"), Command("check", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> check", "check.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var unfit = await Preview(factory, run.Id, "make");
        Assert.Empty(unfit.Faults);
        Assert.StartsWith("This workflow works in no worktree", Assert.Single(unfit.MigrateFaults!).En);
        Assert.NotEmpty(unfit.Changes!.Settings);
        Assert.StartsWith("This workflow works in no worktree", Assert.Single((await Preview(factory, run.Id, "make", migrate: true)).Faults).En);

        // Nor is a file that does not load: it has no changes then, and migrating would fail with its faults.
        Write(Folder(factory, "make"), "workflow.json", "{ not json");
        var broken = await Preview(factory, run.Id, "make");
        Assert.Equal((0, null), (broken.Faults.Length, broken.Changes));
        Assert.NotEmpty(broken.MigrateFaults!);
        var cannot = await Preview(factory, run.Id, "make", migrate: true);
        Assert.NotEmpty(cannot.Faults);
        Assert.Empty(cannot.MigrateFaults!);

        // Nor is a file that cannot be read, which fails a preview that migrates. Windows has no file mode to take the
        // right to read with.
        if (!OperatingSystem.IsWindows())
        {
            IFactoryService api = new FactoryMethods(factory.Core, new ConnectionRegistry());
            var file = Path.Combine(Folder(factory, "make"), "workflow.json");
            File.SetUnixFileMode(file, UnixFileMode.None);
            try
            {
                var unread = await api.PreviewContinue(run.Id, Address("make"), by: Person);
                Assert.Empty(unread.Faults);
                Assert.StartsWith("The workflow cannot be read: ", Assert.Single(unread.MigrateFaults!).En);
                await Assert.ThrowsAnyAsync<Exception>(() => api.PreviewContinue(run.Id, Address("make"), by: Person, migrate: true));
            }
            finally { File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        }

        // The confirmation read before the file was saved is one of the past: the project changed, as the file is not
        // committed, and the run stands where it stood.
        var saved = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "make", "", own));
        Assert.StartsWith("Something changed since the preview", saved.Text.En);
        Assert.Equal((RunStatus.Running, null), ((await factory.Core.Engine.Get(run.Id, false)).Status, (await factory.Core.Engine.Get(run.Id, false)).ContinuedBy));

        // That of the file that does not load continues, with the version of the run, the file unread.
        var next = await Continue(factory, run.Id, "make", "", broken);
        Assert.Equal(["work#0:done:carried", "check#0:done:carried", "owner#0:waiting"], Rounds(next));
        Assert.Equal(Definition(run), Definition(next));
        Assert.Contains(next.Events!, e => e.Kind == "continue" && e.Detail!.Contains("\"migrated\":false"));
        await using var db = factory.Core.Store.Open();
        Assert.Contains("\"migrated\":false", (await db.Runs.AsNoTracking().SingleAsync(r => r.Id == next.Id)).Handover);
    }

    // The blocks and connections of the workflow a run has, as it gives them.
    private static string Definition(RunInfo run)
    {
        var definition = System.Text.Json.JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition!, WorkflowDefinition.Json)!;
        return string.Join(" ", definition.Blocks.Select(b => b.Id + ":" + b.Command)) + " | " + string.Join(" ", definition.Connections.Select(c => $"{c.From}.{c.Port}->{c.To}"));
    }

    // A handover kept before migrating was a choice said that the run went on with the workflow as it is now, which it did.
    [Fact]
    public void A_handover_says_with_which_workflow_the_run_went_on()
    {
        var handover = new Handover("abc", "projects/test/make", "Build.", null, 1, "complete", "refs/factory/abc/1", [], 0, [], [], []);
        Assert.Contains("with the workflow as it is now", RunEngine.Said(handover, null, false));
        Assert.Contains("mit dem Workflow, wie er jetzt ist", RunEngine.Said(handover, null, true));
        Assert.True(System.Text.Json.JsonSerializer.Deserialize<Handover>("{\"run\":\"abc\",\"workflow\":\"w\",\"task\":\"t\",\"checkpoint\":1,\"checkpointState\":\"complete\",\"gaps\":[],\"files\":0,\"changed\":[],\"results\":[],\"effects\":[]}",
            WorkflowDefinition.Json)!.Migrated);
        var same = handover with { Migrated = false, Fresh = false };
        Assert.Contains("where it stood: in the same worktree, with the same workflow.", RunEngine.Said(same, null, false));
        Assert.Contains("dort fort, wo er stand: im selben Worktree, mit demselben Workflow.", RunEngine.Said(same, null, true));
        Assert.DoesNotContain("as it is now", RunEngine.Said(same with { Fresh = true }, null, false));
    }

    private static object Gate(string id, string command) => new { id, type = "checks", checks = new[] { new { name = "test", command } } };

    // The gate failed; its command is corrected, and the run goes on at the gate without doing the work before it again.
    [Fact]
    public async Task A_run_goes_on_at_a_failed_gate_with_its_command_corrected()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        string[] connections = ["start.next -> work", "work.pass -> gate", "gate.pass -> owner", "owner.approve -> end"];
        factory.Workflow("gated", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Gate("gate", "exit 3"), Wait("owner", "approve")], connections);
        var run = await factory.Start("gated");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the gate fails");

        factory.Workflow("gated", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Gate("gate", "exit 0"), Wait("owner", "approve")], connections);
        var preview = await Preview(factory, run.Id, "gated", migrate: true);
        Assert.Equal(["gate"], preview.Entries);
        Assert.Equal(["work"], preview.Carried.Select(c => c.Block));
        Assert.Contains(preview.Changes!.Changed, c => c.Block == "gate");
        var next = await Continue(factory, run.Id, "gated", "", preview);
        next = await Waits(factory, next.Id, "owner", "the corrected gate passes");
        Assert.Equal(["work#0:done:carried", "gate#0:done", "owner#0:waiting"], Rounds(next));
    }

    // Branches side by side: the one beside the token delivered and hands its token on to the join, a new one did not and
    // gets a token of its own; the join runs once, when both have come.
    [Fact]
    public async Task A_branch_beside_the_token_that_delivered_is_passed_and_one_that_did_not_runs()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("fork", new { worktree = true, keepWorktree = true },
            [Command("begin", "exit 0"), Command("a", "exit 0"), Command("b", "exit 3"), Command("j", "exit 0", join: "all"), Wait("owner", "approve")],
            ["start.next -> begin", "begin.pass -> a", "begin.pass -> b", "a.pass -> j", "b.pass -> j", "j.pass -> owner", "owner.approve -> end"]);
        var run = await factory.Start("fork");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked && r.Blocks.Any(b => b is { Block: "a", Status: BlockStatus.Done }), "b fails beside a");

        factory.Workflow("fork", new { worktree = true, keepWorktree = true },
            [Command("begin", "exit 0"), Command("a", "exit 0"), Command("b", "exit 0"), Command("c", "exit 0"), Command("j", "exit 0", join: "all"), Wait("owner", "approve")],
            ["start.next -> begin", "begin.pass -> a", "begin.pass -> b", "begin.pass -> c", "a.pass -> j", "b.pass -> j", "c.pass -> j", "j.pass -> owner", "owner.approve -> end"]);
        var preview = await Preview(factory, run.Id, "fork", migrate: true);
        Assert.Equal(["b"], preview.Entries);
        Assert.Equal(["c"], preview.Beside);
        Assert.Equal(["begin", "a"], preview.Carried.Select(c => c.Block));
        Assert.Empty(preview.Skipped);
        var next = await Continue(factory, run.Id, "fork", "", preview);
        next = await Waits(factory, next.Id, "owner", "both branches came to the join");
        Assert.Equal(["a#0:done:carried", "b#0:done", "begin#0:done:carried", "c#0:done", "j#0:done", "owner#0:waiting"], Rounds(next).Order(StringComparer.Ordinal));
    }

    private static string[] Shown(RunToken[] tokens) =>
        tokens.Select(t => $"{(t.From == null ? "" : t.From + "." + t.Port + " -> ")}{t.At}#{t.Round}:{t.State}").Order(StringComparer.Ordinal).ToArray();

    // The preview gives the canvas the workflow it read, without the texts of its scripts, and the tokens of the new run
    // as that run says them once it began: at the entry with the connection that led to its open round, beside it without
    // one, and held on the connection into the join a carried branch delivered to. Afresh they stand at the start; a
    // workflow that cannot be loaded gives neither.
    [Fact]
    public async Task The_preview_shows_the_workflow_it_read_and_the_tokens_of_the_new_run_as_that_run_says_them()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        Prompts(factory, (_, _) => null);
        factory.Workflow("fork", new { worktree = true, keepWorktree = true },
            [Command("begin", "exit 0"), Command("a", "exit 0"), Command("b", "exit 3"), Command("j", "exit 0", join: "all"), Wait("owner", "approve")],
            ["start.next -> begin", "begin.pass -> a", "begin.pass -> b", "a.pass -> j", "b.pass -> j", "j.pass -> owner", "owner.approve -> end"]);
        var run = await factory.Start("fork");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked && r.Blocks.Any(b => b is { Block: "a", Status: BlockStatus.Done }), "b fails beside a");

        // b becomes an agent, and c a branch of its own; both work until the run is cancelled. a becomes an agent too.
        factory.Workflow("fork", new { worktree = true, keepWorktree = true },
            [Command("begin", "exit 0"), Agent("a", "Look.", "pass"), Agent("b", "Build.", "pass"), Agent("c", "Test.", "pass"), Command("j", "exit 0", join: "all"), Script("note"),
                Wait("owner", "approve")],
            ["start.next -> begin", "begin.pass -> a", "begin.pass -> b", "begin.pass -> c", "a.pass -> j", "b.pass -> j", "c.pass -> j", "j.pass -> note", "note.next -> owner",
                "owner.approve -> end"],
            ("note.ts", "export const result = { port: 'next' };"));
        var preview = await Preview(factory, run.Id, "fork", migrate: true);
        Assert.Empty(preview.Faults);
        var read = System.Text.Json.JsonSerializer.Deserialize<WorkflowDefinition>(preview.Definition!, WorkflowDefinition.Json)!;
        Assert.Equal(["begin", "a", "b", "c", "j", "note", "owner"], read.Blocks.Select(b => b.Id));
        Assert.Null(read.Block("note").Script);
        Assert.NotNull(factory.Load("fork").Block("note").Script);
        Assert.Equal(["a.pass -> j#0:held", "begin.pass -> b#0:working", "c#0:working"], Shown(preview.Tokens));
        // The result of a is of the command that made it, which the canvas reads it as, not of the agent a is now.
        Assert.Equal("command", preview.Carried.Single(c => c.Block == "a").Type);

        // The run that continues stands where the preview said (Continue compares them).
        var next = await Continue(factory, run.Id, "fork", "", preview);
        await factory.Core.Engine.Cancel(next.Id);

        // Afresh the tokens stand where a run of the workflow begins; at a wait block the token waits.
        var fresh = await Preview(factory, next.Id, "fork", fresh: true, migrate: true);
        Assert.Equal(["begin#0:working"], Shown(fresh.Tokens));
        var atOwner = await Preview(factory, next.Id, "fork", from: ["owner"], migrate: true);
        Assert.Equal(["owner#0:waiting"], Shown(atOwner.Tokens));

        // A workflow that cannot be loaded is no workflow to show.
        File.WriteAllText(Path.Combine(Folder(factory, "fork"), "workflow.json"), "{");
        var broken = await Preview(factory, next.Id, "fork", migrate: true);
        Assert.NotEmpty(broken.Faults);
        Assert.Equal((null, 0), (broken.Definition, broken.Tokens.Length));
    }

    // What a block after the token is told: a placeholder and a reads find a carried result as one of this run, named as
    // carried; a reviewer that reads only the gate learns of no carried verdict. The report says what was carried.
    [Fact]
    public async Task A_placeholder_and_a_reads_find_a_carried_result_and_a_reviewer_learns_only_what_it_reads()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Alta.Repository = factory.Project;
        var prompts = new List<(string Block, string Prompt)>();
        factory.Alta.Answer = request =>
        {
            var block = request.Title.Split(" · ")[^2];
            lock (prompts) prompts.Add((block, request.Prompt));
            return block switch { "lead" => Result("verify", "LEADMARK"), "record" => Result("next", "RECORDMARK"), _ => Result("pass", block.ToUpperInvariant() + "MARK") };
        };
        object[] blocks = [Agent("lead", "Build.", "verify"), Gate("gate", "exit 0"), new { id = "visual", type = "agent", prompt = "Look.", ports = new[] { "pass" }, reads = new[] { "gate" } },
            Wait("owner", "approve")];
        string[] connections = ["start.next -> lead", "lead.verify -> gate", "gate.pass -> visual", "visual.pass -> owner"];
        factory.Workflow("review", new { worktree = true, keepWorktree = true }, blocks, [.. connections, "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("review")).Id, "owner", "the run waits for its owner");
        await factory.Core.Engine.Settled();

        factory.Workflow("review", new { worktree = true, keepWorktree = true },
            [.. blocks, new { id = "play", type = "agent", prompt = "Play.", ports = new[] { "pass" }, reads = new[] { "gate" } },
                new { id = "record", type = "agent", prompt = "Record.", ports = new[] { "next" }, reads = new[] { "lead" } },
                new { id = "note", type = "git", args = "-c factory.said={lead.summary} config factory.said" }],
            [.. connections, "owner.approve -> play", "play.pass -> record", "record.next -> note", "note.pass -> end"]);
        var next = await Continue(factory, run.Id, "review", "", await Preview(factory, run.Id, "review", migrate: true));
        await factory.Core.Engine.Decide(next.Id, "owner", "approve", null, by: Person);
        next = await factory.Until(next.Id, r => r.Status == RunStatus.Finished, "the run that continues finishes");
        Assert.Equal(["lead", "gate", "visual"], next.Blocks.Where(b => b.CarriedFrom == run.Id).Select(b => b.Block));

        var play = prompts.Single(p => p.Block == "play").Prompt;
        Assert.Contains($"continues the run {run.Id} (projects/test/review) where it stood", play);
        Assert.Contains($"- gate (round 1, pass, carried over from run {run.Id}): ", play);
        foreach (var mark in new[] { "LEADMARK", "VISUALMARK" }) Assert.DoesNotContain(mark, play);
        var recorded = prompts.Single(p => p.Block == "record").Prompt;
        Assert.Contains($"- lead (round 1, verify, carried over from run {run.Id}): ", recorded);
        Assert.Contains("LEADMARK", recorded);
        Assert.DoesNotContain("VISUALMARK", recorded);
        Assert.Contains("LEADMARK", next.Blocks.Single(b => b.Block == "note").Output);
        // No agent of the run before worked again, and the sessions of the carried rounds stay the run before's: each is archived once.
        Assert.Equal(1, prompts.Count(p => p.Block == "lead"));
        var record = next.Blocks.Single(b => b.Block == "record").Session!;
        await factory.Until(() => factory.Alta.Archived.Contains(record), "the sessions of the run that continues are archived");
        Assert.Equal(factory.Alta.Archived.Distinct().Count(), factory.Alta.Archived.Count);

        var report = await factory.Core.Engine.Report(next.Id);
        Assert.Contains(report.Sections, s => s.Heading.En == $"Result · lead (carried over from run {run.Id})");
        Assert.Contains(report.Sections, s => s.Heading.En == $"Checks · gate (carried over from run {run.Id})");
        Assert.Contains(report.Sections, s => s.Heading.En == "Result · play");
    }

    // Format 2 counts the rounds a block ran after a person continued; from format 3 a connection counts its ways back
    // across the runs that continue one another, so that a run continued where it stood has none left.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task The_limits_of_a_run_that_continues_count_rounds_anew_and_ways_back_on(int format)
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        // Format 2: two rounds of a block; format 3: one way back of the owner.
        object settings = format == 2 ? new { version = 2, worktree = true, keepWorktree = true, maxRounds = 2 } : new { worktree = true, keepWorktree = true, maxReturns = 1 };
        factory.Workflow("loop", settings, [Command("work", "exit 0"), Wait("owner", "approve", "rework")], ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the run waits again, its limit used up");
        await factory.Core.Engine.Settled();

        var next = await Continue(factory, run.Id, "loop", "", await Preview(factory, run.Id, "loop"));
        Assert.Equal(["work#1:done:carried", "owner#0:done:carried", "owner#1:waiting"], Rounds(next));
        if (format == 3)
        {
            // The one way back the limit allows was taken in the run before: the next stops at once.
            Assert.Equal([new LineCount("owner", "rework", "work", 1, 1)], next.Returns);
            await factory.Core.Engine.Decide(next.Id, "owner", "rework", null, by: Person);
            next = await factory.Until(next.Id, r => r.Status == RunStatus.Blocked, "the limit stops the run");
            Assert.Equal(["work#1:done:carried", "owner#0:done:carried", "owner#1:done", "work#2:failed"], Rounds(next));
            Assert.True(next.Blocks.Last().NotRun);
            await OnlyAPersonGoesOnAt("work");
            return;
        }
        Assert.Null(next.Returns);
        // As many rounds again as the limit lets a run, and then no more: the owner stops at its third round in this run,
        // after the work ran twice more.
        await factory.Core.Engine.Decide(next.Id, "owner", "rework", null, by: Person);
        next = await factory.Until(next.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 2, Status: BlockStatus.Waiting }), "the work went round once more");
        await factory.Core.Engine.Decide(next.Id, "owner", "rework", null, by: Person);
        next = await factory.Until(next.Id, r => r.Status == RunStatus.Blocked, "the limit stops the run");
        Assert.Equal(["work#1:done:carried", "owner#0:done:carried", "owner#1:done", "work#2:done", "owner#2:done", "work#3:done", "owner#3:failed"], Rounds(next));
        Assert.True(next.Blocks.Last().NotRun);
        await OnlyAPersonGoesOnAt("owner");

        // Where the run stands, at the block its limit stopped, the session of an agent does not go on: the new run would
        // let the block go round once more. A person does.
        async Task OnlyAPersonGoesOnAt(string block)
        {
            await factory.Core.Engine.Settled();
            var agent = new RunOrigin("agent", "session-1");
            var byAgent = await Preview(factory, next.Id, "loop", agent);
            Assert.StartsWith(format == 2 ? $"The round limit stopped the open round of '{block}'" : $"A limit stopped the open round of '{block}'", byAgent.Refused!.En);
            Assert.Contains("Die Session eines Agenten hebt kein Limit auf", byAgent.Refused.De, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(byAgent.Refused, (await Preview(factory, next.Id, "loop", agent, from: block)).Refused);
            await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, next.Id, "loop", "", byAgent, by: agent));
            var byPerson = await Preview(factory, next.Id, "loop");
            Assert.Null(byPerson.Refused);
        }
    }

    // Stands in for the merge blocks of the runs: what a merge block does with the history of its run, kept as it is,
    // with the gh of a test, which records what it was asked.
    private sealed class Merges(IBlockRunner inner, FactoryStore store, IBlockResults results) : IBlockRunner
    {
        public readonly List<string> Calls = [];

        public void Start(BlockExecution execution)
        {
            if (execution.BlockId == "merge") _ = Task.Run(() => Land(execution));
            else inner.Start(execution);
        }

        public Task Stop(string runId) => inner.Stop(runId);
        public void Stop(BlockExecution execution) => inner.Stop(execution);

        private async Task Land(BlockExecution execution)
        {
            RunRow run;
            List<BlockRow> history;
            await using (var db = store.Open())
            {
                run = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == execution.RunId);
                history = await db.Blocks.AsNoTracking().Where(b => b.RunId == execution.RunId).OrderBy(b => b.Id).ToListAsync();
            }
            var definition = System.Text.Json.JsonSerializer.Deserialize<WorkflowDefinition>(run.Definition, WorkflowDefinition.Json)!;
            using var published = System.Text.Json.JsonDocument.Parse(history.Last(b => b.BlockId == "publish").Output!);
            var head = published.RootElement.GetProperty("stdout").GetString()!.Trim();
            var proof = await MergeModule.Verify(run.Worktree!, head, definition, execution, history, default, RunEngine.WalkOf(run)?.SkippedGates);
            var gh = new MergeTests.Gh();
            var (port, output) = await MergeModule.Land("42", head, "merge", false, gh.Run, gh.Wait, verification: proof);
            lock (Calls) Calls.AddRange(gh.Calls);
            await results.Completed(execution, port, System.Text.Json.JsonSerializer.SerializeToElement(output, output.GetType(), WorkflowDefinition.Json));
        }
    }

    private static Merges Merging(TestFactory factory)
    {
        var merges = new Merges(factory.Core.Engine.Runner, factory.Core.Store, factory.Core.Engine);
        factory.Core.Engine.Runner = merges;
        return merges;
    }

    // What the merge of a run that continues makes of the gate it carries. The owner decides in the run that continues,
    // and the merge follows the path of its rounds back to the carried gate. check: the command of the gate in the
    // workflow that continues; madeIn: the carried gate says it checked this further repository then, and nothing else
    // differs (a workflow that moves a gate to another repository changes the gate, which refuses it already); late: a
    // file changes after the gate;
    // inputs: the run that continues starts with them; failedAgain: the gate failed in a later round of the run before;
    // renamed: the gate has this id in the workflow that continues, and the person maps it there.
    private static async Task<(string Port, string[] Calls, ContinuePreview Preview, MergeModule.Verification Proof, BlockInfo Gate)> Shipped(TestFactory factory, Merges merges,
        string? check = null, string? madeIn = null, bool late = false, Dictionary<string, string>? inputs = null, bool failedAgain = false, string? renamed = null)
    {
        var marker = Path.Combine(Path.GetDirectoryName(factory.Project)!, "fail-now");
        void Ship(string command, string id = "gate") => factory.Workflow("ship", new { worktree = true, keepWorktree = true, inputs = new[] { new { name = "target", @default = "desktop" } } },
            [Command("work", TestShell.Of("echo made > made.txt", "echo made> made.txt")), Gate(id, command),
                Wait("owner", "approve", "rework"), new { id = "publish", type = "git", args = "rev-parse HEAD" }, new { id = "merge", type = "merge", pullRequest = "42", head = "{publish.stdout}" }],
            ["start.next -> work", $"work.pass -> {id}", $"{id}.pass -> owner", "owner.rework -> work", "owner.approve -> publish", "publish.pass -> merge", "merge.merged -> end",
                "merge.checks-failed -> end", "merge.refused -> end"]);
        var gate = failedAgain ? TestShell.Of($"test ! -f '{marker}'", $"if exist \"{marker}\" (exit 1) else (exit 0)") : "exit 0";
        Ship(gate);
        var run = await Waits(factory, (await factory.Start("ship")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        if (failedAgain)
        {
            File.WriteAllText(marker, "");
            await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
            run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the gate fails in its second round");
            File.Delete(marker);
        }
        // What the gate checked, committed, as a pull request would have it.
        RepoTests.Commit(run.Worktree!, "the checked files");
        Ship(check ?? gate, renamed ?? "gate");
        var preview = await Preview(factory, run.Id, "ship", inputs: inputs, map: renamed == null ? null : [new BlockMap("gate", renamed)], migrate: true, from: failedAgain ? ["owner"] : []);
        var next = await Continue(factory, run.Id, "ship", "", preview, inputs: inputs, from: failedAgain ? ["owner"] : null);
        if (madeIn != null)
            await using (var db = factory.Core.Store.Open())
            {
                var carried = await db.Blocks.SingleAsync(b => b.RunId == next.Id && b.BlockId == "gate");
                carried.MadeBy = System.Text.Json.JsonSerializer.Serialize(new CarriedMade("checks", madeIn, false, false), WorkflowDefinition.Json);
                await db.SaveChangesAsync();
            }
        if (late)
        {
            File.AppendAllText(Path.Combine(next.Worktree!, "made.txt"), "not checked\n");
            RepoTests.Commit(next.Worktree!, "a late change");
        }
        int calls;
        lock (merges.Calls) calls = merges.Calls.Count;
        await factory.Core.Engine.Decide(next.Id, "owner", "approve", null, by: Person);
        next = await factory.Until(next.Id, r => r.Status == RunStatus.Finished, "the merge follows");
        var merge = next.Blocks.Single(b => b.Block == "merge");
        using var output = System.Text.Json.JsonDocument.Parse(merge.Output!);
        lock (merges.Calls)
            return (merge.Port!, merges.Calls.Skip(calls).ToArray(), preview,
                System.Text.Json.JsonSerializer.Deserialize<MergeModule.Verification>(output.RootElement.GetProperty("verification"), WorkflowDefinition.Json)!,
                next.Blocks.Single(b => b.Block == (renamed ?? "gate") && b.CarriedFrom != null));
    }

    // A carried gate counts for a merge only for the files it checked, while its block is the Quality gates block of the
    // same repository it was, given the same values, and no later round of it failed.
    [Fact]
    public async Task A_merge_takes_a_carried_gate_only_for_the_same_files_block_repository_and_values_and_when_nothing_failed_since()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var merges = Merging(factory);

        var same = await Shipped(factory, merges);
        Assert.Equal("merged", same.Port);
        Assert.Equal(["gate:0:pass", "owner:0:approve", "publish:0:pass"], same.Proof.Path.Select(p => $"{p.Block}:{p.Round}:{p.Port}"));
        Assert.Equal(["pr checks 42 --watch --fail-fast", $"pr merge 42 --merge --match-head-commit {same.Proof.Head}", "pr view 42 --json mergeCommit,headRefName"], same.Calls);
        // A gate that only got another id, mapped to it, is the same gate: the merge takes it, by the path of its rounds.
        var renamed = await Shipped(factory, merges, renamed: "checks");
        Assert.Equal("merged", renamed.Port);
        Assert.Equal(["checks:0:pass", "owner:0:approve", "publish:0:pass"], renamed.Proof.Path.Select(p => $"{p.Block}:{p.Round}:{p.Port}"));
        // Mapped, it counts no more than it would under its own id: not changed, not after a later round failed, not for other files.
        foreach (var (what, shipped) in new (string, Func<Task<(string Port, string[] Calls, ContinuePreview Preview, MergeModule.Verification Proof, BlockInfo Gate)>>)[]
        {
            ("renamed and changed", () => Shipped(factory, merges, renamed: "checks", check: "exit 0 && exit 0")),
            ("renamed after a later round failed", () => Shipped(factory, merges, renamed: "checks", failedAgain: true)),
            ("renamed, for other files", () => Shipped(factory, merges, renamed: "checks", late: true))
        })
        {
            var refused = await shipped();
            Assert.True(refused.Port == "checks-failed" && refused.Calls.Length == 0 && !refused.Proof.Matches, what);
        }

        foreach (var (what, shipped) in new (string, Func<Task<(string Port, string[] Calls, ContinuePreview Preview, MergeModule.Verification Proof, BlockInfo Gate)>>)[]
        {
            ("another tree", () => Shipped(factory, merges, late: true)),
            ("a changed gate", () => Shipped(factory, merges, check: "exit 0 && exit 0")),
            ("another repository", () => Shipped(factory, merges, madeIn: "svc")),
            ("other values", () => Shipped(factory, merges, inputs: new() { ["target"] = "mobile" })),
            ("a later round that failed", () => Shipped(factory, merges, failedAgain: true))
        })
        {
            var refused = await shipped();
            Assert.True(refused.Port == "checks-failed", what);
            Assert.True(refused.Calls.Length == 0, what);
            Assert.False(refused.Proof.Matches, what);
        }
        // The preview says why the gate does not count: other values change it, and a later round that failed leaves it unconfirmed.
        var other = await Shipped(factory, merges, inputs: new() { ["target"] = "mobile" });
        Assert.True(other.Preview.Carried.Single(c => c.Block == "gate").Changed);
        var unconfirmed = await Shipped(factory, merges, failedAgain: true);
        Assert.Equal((false, true), unconfirmed.Preview.Carried.Single(c => c.Block == "gate") is var gate ? (gate.Changed, gate.Unconfirmed) : default);
        // The carried round in the run says the same.
        Assert.Equal((true, false), (other.Gate.CarriedChanged, other.Gate.CarriedUnconfirmed));
        Assert.Equal((false, true), (unconfirmed.Gate.CarriedChanged, unconfirmed.Gate.CarriedUnconfirmed));
        Assert.Equal((false, false, "checks"), (same.Gate.CarriedChanged, same.Gate.CarriedUnconfirmed, same.Gate.CarriedType));
    }

    // A cause that names a round the run that continues does not carry leads nowhere, and is not kept: a block removed
    // and put back after the token would close a circle of causes that a merge would follow for ever.
    [Fact]
    public async Task A_cause_of_a_round_that_is_not_carried_is_not_kept_and_the_merge_follows_no_circle()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var merges = Merging(factory);
        object[] Blocks(params object[] more) => [Command("work", TestShell.Of("echo made > made.txt", "echo made> made.txt")), Gate("gate", "exit 0"), Wait("owner", "approve", "rework"), .. more];
        factory.Workflow("line", new { worktree = true, keepWorktree = true }, Blocks(Command("x", "exit 0")),
            ["start.next -> work", "work.pass -> gate", "gate.pass -> x", "x.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var first = await Waits(factory, (await factory.Start("line")).Id, "owner", "the first run waits");
        await factory.Core.Engine.Settled();
        RepoTests.Commit(first.Worktree!, "the checked files");

        factory.Workflow("line", new { worktree = true, keepWorktree = true }, Blocks(), ["start.next -> work", "work.pass -> gate", "gate.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var second = await Continue(factory, first.Id, "line", "", await Preview(factory, first.Id, "line", migrate: true));
        await factory.Core.Engine.Settled();
        Assert.Null(second.Blocks.Single(b => b.Block == "owner").Cause);

        factory.Workflow("line", new { worktree = true, keepWorktree = true },
            Blocks(Command("x", "exit 0"), new { id = "publish", type = "git", args = "rev-parse HEAD" }, new { id = "merge", type = "merge", pullRequest = "42", head = "{publish.stdout}" }),
            ["start.next -> work", "work.pass -> gate", "gate.pass -> owner", "owner.rework -> work", "owner.approve -> x", "x.pass -> publish", "publish.pass -> merge",
                "merge.merged -> end", "merge.checks-failed -> end", "merge.refused -> end"]);
        var third = await Continue(factory, second.Id, "line", "", await Preview(factory, second.Id, "line", migrate: true));
        Assert.Null(third.Blocks.Single(b => b.Block == "owner").Cause);
        await factory.Core.Engine.Decide(third.Id, "owner", "approve", null, by: Person);
        third = await factory.Until(third.Id, r => r.Status == RunStatus.Finished, "the merge of the third run follows");
        Assert.Equal("merged", third.Blocks.Single(b => b.Block == "merge").Port);
        Assert.Null(third.Blocks.Single(b => b.Block == "owner").Cause);
        // Nor did a dangling cause make a way back of this run.
        using var stats = System.Text.Json.JsonDocument.Parse(await factory.Core.Engine.Stats(factory.Request("line").Project, run: third.Id));
        Assert.Equal(0, stats.RootElement.GetProperty("workflows")[0].GetProperty("rework").GetArrayLength());
    }

    // A worktree of a further repository is the run's that took it over, as its row says, whichever run of the line is
    // deleted first; one the workflow that continues no longer names stays the earlier run's, which removes it.
    [Fact]
    public async Task A_handed_over_worktree_of_a_repository_is_never_the_earlier_runs_in_a_line_of_three()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var svc = RepoTests.Repo(factory, "svc");
        object[] blocks = [Command("work", "exit 0"), new { id = "there", type = "command", repo = "svc", command = "exit 0" }, Wait("owner", "approve", "rework")];
        string[] connections = ["start.next -> work", "work.pass -> there", "there.pass -> owner", "owner.rework -> work", "owner.approve -> end"];
        factory.Workflow("two", new { worktree = true, keepWorktree = true, repos = new object[] { new { name = "svc" } } }, blocks, connections);
        factory.Workflow("one", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);

        async Task<RunInfo> First()
        {
            var started = await factory.Core.Engine.Start(factory.Load("two"), factory.Request("two") with { Repos = new() { ["svc"] = svc } }, "alta-1");
            await factory.Core.Engine.Settled();
            var waits = await Waits(factory, started.Id, "owner", "the run waits");
            await factory.Core.Engine.Settled();
            return waits;
        }
        async Task<RunInfo> Next(RunInfo run, string workflow)
        {
            var next = await Continue(factory, run.Id, workflow, "", await Preview(factory, run.Id, workflow, migrate: true));
            await factory.Core.Engine.Settled();
            return next;
        }
        async Task<bool> Has(string run)
        {
            await using var db = factory.Core.Store.Open();
            return await factory.Core.Engine.HasWorktree(await db.Runs.AsNoTracking().SingleAsync(r => r.Id == run));
        }

        // Three runs of a line; the middle one goes first, then the last.
        var a = await First();
        var there = a.Repos!.Single().Worktree!;
        var b = await Next(a, "two");
        var c = await Next(b, "two");
        Assert.Equal((b.Id, c.Id, (string?)null), ((await factory.Core.Engine.Get(a.Id, false)).Repos!.Single().HandedTo, (await factory.Core.Engine.Get(b.Id, false)).Repos!.Single().HandedTo, c.Repos!.Single().HandedTo));
        await factory.Core.Engine.DeleteRun(b.Id);
        Assert.Equal((false, true), (await Has(a.Id), await Has(c.Id)));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.CleanupWorktree(a.Id));
        Assert.True(Directory.Exists(there));
        await factory.Core.Engine.Cancel(c.Id);
        await factory.Core.Engine.DeleteRun(c.Id);
        Assert.False(await Has(a.Id));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.CleanupWorktree(a.Id));
        Assert.True(Directory.Exists(there));

        // The last one goes first: the two before it still own nothing of what they handed over.
        await factory.Core.Engine.DeleteRun(a.Id);
        var d = await First();
        var e = await Next(d, "two");
        var f = await Next(e, "two");
        await factory.Core.Engine.Cancel(f.Id);
        await factory.Core.Engine.DeleteRun(f.Id);
        Assert.Equal((false, false), (await Has(d.Id), await Has(e.Id)));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.CleanupWorktree(e.Id));
        Assert.True(Directory.Exists(f.Repos!.Single().Worktree!));

        // A workflow that no longer names the repository leaves its worktree with the run before, which removes it alone.
        var g = await First();
        var kept = g.Repos!.Single().Worktree!;
        var h = await Next(g, "one");
        Assert.Null((await factory.Core.Engine.Get(g.Id, false)).Repos!.Single().HandedTo);
        Assert.True(await Has(g.Id));
        await factory.Core.Engine.CleanupWorktree(g.Id);
        Assert.False(Directory.Exists(kept));
        Assert.True(Directory.Exists(h.Worktree));
        Assert.False(await Has(g.Id));
    }

    // A run continued before this version copied the rows of its further repositories and kept its own. After the upgrade
    // a row says it was handed over where the run that continued has the repository too, or is gone and nobody can tell;
    // one the run that continued did not take stays the earlier run's, which may remove it.
    [Fact]
    public async Task A_worktree_a_run_handed_over_before_this_version_stays_the_continuing_runs_after_the_upgrade()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var svc = RepoTests.Repo(factory, "svc");
        factory.Workflow("two", new { worktree = true, keepWorktree = true, repos = new object[] { new { name = "svc" } } },
            [Command("work", "exit 0"), new { id = "there", type = "command", repo = "svc", command = "exit 0" }, Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> there", "there.pass -> owner", "owner.approve -> end"]);
        factory.Workflow("one", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> owner", "owner.approve -> end"]);
        async Task<RunInfo> First()
        {
            var started = await factory.Core.Engine.Start(factory.Load("two"), factory.Request("two") with { Repos = new() { ["svc"] = svc } }, "alta-1");
            var waits = await Waits(factory, started.Id, "owner", "the run waits");
            await factory.Core.Engine.Settled();
            return waits;
        }
        async Task<RunInfo> Next(RunInfo run, string workflow)
        {
            var next = await Waits(factory, (await Continue(factory, run.Id, workflow, "Go on.", await Preview(factory, run.Id, workflow, fresh: true, migrate: true))).Id, "owner", "the run that continues waits");
            await factory.Core.Engine.Settled();
            return next;
        }
        async Task<bool> Has(string run)
        {
            await using var db = factory.Core.Store.Open();
            return await factory.Core.Engine.HasWorktree(await db.Runs.AsNoTracking().SingleAsync(r => r.Id == run));
        }
        async Task<string?> HandedTo(string run) => (await factory.Core.Engine.Get(run, false)).Repos!.Single().HandedTo;

        // Taken over; not taken, as the workflow that continued names no repository; taken by a run that is gone; and a line of three.
        var taken = await First();
        var taker = await Next(taken, "two");
        var kept = await First();
        await Next(kept, "one");
        var orphan = await First();
        var gone = await Next(orphan, "two");
        await factory.Core.Engine.Cancel(gone.Id);
        await factory.Core.Engine.DeleteRun(gone.Id);
        var a = await First();
        var b = await Next(a, "two");
        var c = await Next(b, "two");
        await using (var db = factory.Core.Store.Open())
        {
            // The database as the version before left it: nothing carried, no walk kept, and no repository that says it was handed over.
            var version = db.Database.SqlQueryRaw<int>("SELECT user_version AS Value FROM pragma_user_version").AsEnumerable().Single();
            foreach (var column in new[] { "outputs DROP COLUMN CarriedFrom", "outputs DROP COLUMN MadeBy", "runs DROP COLUMN Walk", "run_repos DROP COLUMN HandedTo" })
#pragma warning disable EF1003 // The names are written here.
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE " + column);
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = " + (version - 1));
#pragma warning restore EF1003
        }
        await factory.Restart();

        Assert.Equal((taker.Id, (string?)null), (await HandedTo(taken.Id), await HandedTo(taker.Id)));
        Assert.Equal((false, true), (await Has(taken.Id), await Has(taker.Id)));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.CleanupWorktree(taken.Id));
        Assert.True(Directory.Exists(taken.Repos!.Single().Worktree));
        Assert.Equal((null, true), (await HandedTo(kept.Id), await Has(kept.Id)));
        Assert.Equal((gone.Id, false), (await HandedTo(orphan.Id), await Has(orphan.Id)));
        Assert.Equal((b.Id, c.Id, (string?)null), (await HandedTo(a.Id), await HandedTo(b.Id), await HandedTo(c.Id)));
        Assert.Equal((false, false, true), (await Has(a.Id), await Has(b.Id), await Has(c.Id)));
        // The one the run that continued never took is the earlier run's to remove.
        await factory.Core.Engine.CleanupWorktree(kept.Id);
        Assert.False(Directory.Exists(kept.Repos!.Single().Worktree));
    }

    // Passing a wait block on the way to the entries decides there: the session of an agent does not, whether the run
    // stopped before the wait block or was cancelled at it. A person may.
    [Fact]
    public async Task The_session_of_an_agent_does_not_walk_a_run_past_a_person()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var agent = new RunOrigin("agent", "session-1");
        string[] connections = ["start.next -> work", "work.pass -> gate", "gate.pass -> owner", "owner.approve -> after", "after.pass -> end"];
        factory.Workflow("guard", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Gate("gate", "exit 3"), Wait("owner", "approve"), Command("after", "exit 0")], connections);
        var stopped = await factory.Start("guard");
        stopped = await factory.Until(stopped.Id, r => r.Status == RunStatus.Blocked, "the gate fails before the owner");
        factory.Workflow("guard", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Gate("gate", "exit 0"), Wait("owner", "approve"), Command("after", "exit 0")], connections);

        var byAgent = await Preview(factory, stopped.Id, "guard", agent, from: ["after"]);
        Assert.StartsWith("The way to the entries passes 'owner', where a person decides", byAgent.Refused!.En);
        var byPerson = await Preview(factory, stopped.Id, "guard", new RunOrigin("canvas"), from: ["after"]);
        Assert.Null(byPerson.Refused);
        Assert.Equal(["work.pass:False", "gate.pass:False", "owner.approve:False"], byPerson.Passed.Select(p => $"{p.Block}.{p.Port}:{p.Rerouted}"));
        var refused = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, stopped.Id, "guard", "", byPerson, by: agent, from: ["after"]));
        Assert.StartsWith("The way to the entries passes 'owner'", refused.Text.En);
        Assert.Null((await factory.Core.Engine.Get(stopped.Id, false)).ContinuedBy);

        // Cancelled at the wait block by an agent, the run is not walked past it by one either; the person goes on there.
        var held = await Waits(factory, (await factory.Start("guard")).Id, "owner", "the run waits for its owner");
        await factory.Core.Engine.Settled();
        await factory.Core.Engine.Cancel(held.Id, by: agent);
        Assert.StartsWith("The way to the entries passes 'owner'", (await Preview(factory, held.Id, "guard", agent, from: ["after"])).Refused!.En);
        Assert.Null((await Preview(factory, held.Id, "guard", agent)).Refused);
        var next = await Continue(factory, held.Id, "guard", "", await Preview(factory, held.Id, "guard", new RunOrigin("canvas"), from: ["after"]), by: new RunOrigin("canvas"), from: ["after"]);
        next = await factory.Until(next.Id, r => r.Status == RunStatus.Finished, "the run past the owner finishes");
        Assert.Equal(["work#0:done:carried", "gate#0:done:carried", "after#0:done"], Rounds(next));
        Assert.Equal(["work", "gate", "owner"], next.Walk!.Passed.Select(p => p.Block));
    }

    // A block with more than one open round holds more than one token: continuing does not choose between them.
    [Fact]
    public async Task A_block_that_waits_more_than_once_is_not_gone_on_at()
    {
        await using var factory = new TestFactory();
        var (run, _) = await CheckpointTests.Waiting(factory);
        await using (var db = factory.Core.Store.Open())
        {
            db.Blocks.Add(new BlockRow { RunId = run.Id, BlockId = "owner", Round = 1, Status = BlockStatus.Waiting, StartedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        Assert.StartsWith("'owner' would hold more than one token", Assert.Single((await Preview(factory, run.Id, "build")).Faults).En);
        Assert.Empty((await Preview(factory, run.Id, "build", fresh: true)).Faults);
    }

    // What a way back is follows this run: a block new on the loop and one with a new id were passed when the run
    // began, before the owner, so that the owner sending the work back to them is a way back, and its limit holds.
    [Fact]
    public async Task A_way_back_to_a_block_the_run_passed_when_it_began_counts_for_the_limit()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("loop", new { worktree = true, keepWorktree = true, maxReturns = 1 }, [Command("lead", "exit 0"), Command("visual", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> lead", "lead.pass -> visual", "visual.pass -> owner", "owner.rework -> lead", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        factory.Workflow("loop", new { worktree = true, keepWorktree = true, maxReturns = 1 }, [Command("plan", "exit 0"), Command("lead", "exit 0"), Command("look", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> plan", "plan.pass -> lead", "lead.pass -> look", "look.pass -> owner", "owner.rework -> plan", "owner.approve -> end"]);
        var preview = await Preview(factory, run.Id, "loop", migrate: true);
        Assert.Equal(["plan", "look"], preview.Skipped.Select(s => s.Block));
        Assert.Equal(["visual"], preview.Left.Select(l => l.Block));
        var next = await Continue(factory, run.Id, "loop", "", preview);
        Assert.Equal(["plan", "lead", "look"], next.Walk!.Passed.Select(p => p.Block));

        await factory.Core.Engine.Decide(next.Id, "owner", "rework", null, by: Person);
        next = await factory.Until(next.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the work went back once");
        await factory.Core.Engine.Decide(next.Id, "owner", "rework", null, by: Person);
        next = await factory.Until(next.Id, r => r.Status == RunStatus.Blocked, "the limit of the way back stops the run");
        Assert.Equal(["lead#0:done:carried", "owner#0:done", "plan#0:done", "lead#1:done", "look#0:done", "owner#1:done", "plan#1:failed"], Rounds(next));
        Assert.True(next.Blocks.Last().NotRun);
        // Insights see the one way back of this run, from the owner to the plan, and nothing before it.
        using var stats = System.Text.Json.JsonDocument.Parse(await factory.Core.Engine.Stats(factory.Request("loop").Project, run: next.Id));
        var rework = stats.RootElement.GetProperty("workflows")[0].GetProperty("rework");
        Assert.Equal(["owner.rework -> plan: 1"], rework.EnumerateArray().Select(r => $"{r.GetProperty("from").GetString()}.{r.GetProperty("port").GetString()} -> {r.GetProperty("to").GetString()}: {r.GetProperty("rounds").GetInt32()}"));
    }

    // A round at an entry goes on with the open round of the run before: a lead the owner sent back reads the owner's
    // note, carried, unless it reads other blocks only; and a block's first round in this run is no round that came back.
    [Fact]
    public async Task A_round_at_an_entry_learns_why_it_runs_as_far_as_it_reads_and_a_first_round_here_did_not_come_back()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Alta.Repository = factory.Project;
        var prompts = new List<(string Run, string Block, string Prompt)>();
        factory.Alta.Answer = request =>
        {
            var parts = request.Title.Split(" · ");
            var (run, block) = (parts[^1], parts[^2]);
            lock (prompts)
            {
                prompts.Add((run, block, request.Prompt));
                // The second round of the lead in the run before never answers: it works when the run is cancelled.
                if (block == "lead" && prompts.Count(p => p.Run == run && p.Block == "lead") == 2) return null;
            }
            return block == "lead" ? Result("verify", "LEADMARK") : Result("pass", block.ToUpperInvariant() + "MARK");
        };
        foreach (var (workflow, reads) in new[] { ("free", (string[]?)null), ("narrow", new[] { "gate" }) })
        {
            factory.Workflow(workflow, new { worktree = true, keepWorktree = true },
                [new { id = "lead", type = "agent", prompt = "Build.", ports = new[] { "verify" }, reads }, Gate("gate", "exit 0"),
                    new { id = "visual", type = "agent", prompt = "Look.", ports = new[] { "pass" }, reads = (string[]?)["gate"] }, Wait("owner", "approve", "rework")],
                ["start.next -> lead", "lead.verify -> gate", "gate.pass -> visual", "visual.pass -> owner", "owner.rework -> lead", "owner.approve -> end"]);
            var run = await Waits(factory, (await factory.Start(workflow)).Id, "owner", "the run waits");
            await factory.Core.Engine.Settled();
            await factory.Core.Engine.Decide(run.Id, "owner", "rework", "NOTEMARK: the jump is too short", by: Person);
            await factory.Until(() => { lock (prompts) return prompts.Count(p => p.Run == run.Id && p.Block == "lead") == 2; }, "the lead works again");
            await factory.Core.Engine.Cancel(run.Id);

            var preview = await Preview(factory, run.Id, workflow);
            Assert.Equal(["lead"], preview.Entries);
            var next = await Continue(factory, run.Id, workflow, "", preview);
            next = await Waits(factory, next.Id, "owner", "the run that continues waits for its owner");
            Assert.Equal(new BlockCause("owner", "rework", 0), next.Blocks.Single(b => b is { Block: "lead", CarriedFrom: null }).Cause);
            string Prompt(string block) { lock (prompts) return prompts.Single(p => p.Run == next.Id && p.Block == block).Prompt; }
            if (reads == null)
                Assert.Contains($"A person chose 'rework' at the block 'owner', which leads to you, and wrote (carried over from run {run.Id}): NOTEMARK", Prompt("lead"));
            else Assert.DoesNotContain("NOTEMARK", Prompt("lead"));
            // The reviewer runs its first round here: told the results it reads, not that it came back with the lead's.
            Assert.DoesNotContain("You run in round", Prompt("visual"));
            Assert.DoesNotContain("LEADMARK", Prompt("visual"));
        }
    }

    // Which rounds came back is decided by this run alone, as for its limits and the counts: the blocks its token passed
    // when it began come first. Sent back from the owner, the lead came back; the owner after it did not.
    [Fact]
    public async Task A_run_that_continues_says_which_of_its_rounds_were_sent_back_as_its_limits_count_them()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("loop", new { worktree = true, keepWorktree = true }, [Command("lead", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> lead", "lead.pass -> owner", "owner.rework -> lead", "owner.approve -> end"]);
        var first = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, first.Id, "loop");
        // The blocks a person may choose to go on at are those of the workflow the preview was read with; nothing is wrong with where it goes on.
        Assert.Equal(["lead:command", "owner:wait"], preview.Blocks.Select(b => $"{b.Id}:{b.Type}"));
        Assert.Empty(preview.EntryFaults);
        var next = await Continue(factory, first.Id, "loop", "", preview);
        Assert.Equal(["lead"], next.Walk!.Passed.Select(p => p.Block));
        await factory.Core.Engine.Decide(next.Id, "owner", "rework", null, by: Person);
        next = await factory.Until(next.Id, r => r.Blocks.Count(b => b is { Block: "owner", CarriedFrom: null }) == 2 && r.Blocks.Last().Status == BlockStatus.Waiting,
            "the owner waits again");
        Assert.Equal(["lead:carried:False", "owner:0:False", "lead:1:True", "owner:1:False"],
            next.Blocks.Select(b => $"{b.Block}:{(b.CarriedFrom == null ? b.Round.ToString() : "carried")}:{b.SentBack}"));
    }

    // A run kept before causes were recorded: what led to a round is inferred, as its counts infer it, and the round that
    // came back says from where.
    [Fact]
    public async Task A_run_kept_before_causes_were_recorded_says_what_came_back_and_from_where()
    {
        await using var factory = new TestFactory();
        factory.Workflow("loop", [Command("lead", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> lead", "lead.pass -> owner", "owner.rework -> lead", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
        await factory.Until(run.Id, r => r.Blocks.Count(b => b.Block == "owner") == 2 && r.Blocks.Last().Status == BlockStatus.Waiting, "the owner waits again");
        await using (var db = factory.Core.Store.Open())
            await db.Blocks.Where(b => b.RunId == run.Id).ExecuteUpdateAsync(set => set.SetProperty(b => b.Cause, (string?)null));
        var shown = await factory.Core.Engine.Get(run.Id, false);
        var back = Assert.Single(shown.Blocks, b => b.SentBack);
        Assert.Equal(("lead", 1, new BlockCause("owner", "rework", 0)), (back.Block, back.Round, back.Cause));
        // The counter of the connection reads the same causes as Insights.
        Assert.Equal([new LineCount("owner", "rework", "lead", 1, 2)], shown.Returns);
    }

    // A result carried on twice is still what its block was when it gave it: a command changed since is reported without
    // the command of today, and an agent that became a comment block did not act outward.
    [Fact]
    public async Task A_result_carried_on_twice_keeps_what_made_it()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Alta.Repository = factory.Project;
        factory.Alta.Answer = _ => Result("next", "NOTEDMARK");
        string[] connections = ["start.next -> work", "work.pass -> note", "note.next -> owner", "owner.rework -> work", "owner.approve -> end"];
        factory.Workflow("twice", new { worktree = true, keepWorktree = true }, [Command("work", "true"), Agent("note", "Note.", "next"), Wait("owner", "approve", "rework")], connections);
        var first = await Waits(factory, (await factory.Start("twice")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        factory.Workflow("twice", new { worktree = true, keepWorktree = true }, [Command("work", "deploy"), new { id = "note", type = "comment", body = "Done." }, Wait("owner", "approve", "rework")],
            connections);
        var second = await Continue(factory, first.Id, "twice", "", await Preview(factory, first.Id, "twice", migrate: true));
        await factory.Core.Engine.Settled();

        // The workflow did not change between the second run and the third: the results are still those of changed blocks.
        var preview = await Preview(factory, second.Id, "twice", migrate: true);
        Assert.Equal([new CarriedResult("work", 0, "pass", true, first.Id, Type: "command"), new CarriedResult("note", 0, "next", true, first.Id, Type: "agent")], preview.Carried);
        Assert.Empty(preview.Done);
        Assert.False(preview.NeedsEffects);
        var third = await Continue(factory, second.Id, "twice", "", preview);
        await factory.Core.Engine.Decide(third.Id, "owner", "approve", null, by: Person);
        await factory.Until(third.Id, r => r.Status == RunStatus.Finished, "the third run finishes");
        var report = await factory.Core.Engine.Report(third.Id);
        Assert.Equal(["→ Exit 0"], report.Sections.Single(s => s.Heading.En == $"Command · work (carried over from run {first.Id})").Lines);
        Assert.Contains(report.Sections, s => s.Heading.En == $"Result · note (carried over from run {first.Id})");
    }

    // An end block ends only the branch of the run that reaches it: it is not carried, and how the run that continues
    // ends is what it reached itself.
    [Fact]
    public async Task An_end_block_is_not_carried_and_the_run_ends_as_it_reached_its_ends()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("branches", new { worktree = true, keepWorktree = true },
            [Command("begin", "exit 0"), Command("side", "exit 0"), new { id = "stop", type = "end", outcome = "stopped" }, Wait("owner", "approve")],
            ["start.next -> begin", "begin.pass -> side", "begin.pass -> owner", "side.pass -> stop", "owner.approve -> end"]);
        var run = await factory.Until((await factory.Start("branches")).Id, r => r.Blocks.Any(b => b is { Block: "stop", Status: BlockStatus.Done })
            && r.Blocks.Any(b => b is { Block: "owner", Status: BlockStatus.Waiting }), "one branch ended, the other waits");
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, run.Id, "branches");
        Assert.Equal(["begin", "side"], preview.Carried.Select(c => c.Block));
        // The end block of the branch beside the token gets a token of its own: the run that continues reaches it itself.
        Assert.Equal(["stop"], preview.Beside);
        Assert.Equal(("stop", "An end block ends only the branch that reaches it: the new run reaches its ends itself."), (Assert.Single(preview.Left).Block, preview.Left[0].Why.En));
        Assert.Contains("Results of that run this run does not carry over", preview.Handover);
        var next = await Continue(factory, run.Id, "branches", "", preview);
        await factory.Core.Engine.Decide(next.Id, "owner", "approve", null, by: Person);
        next = await factory.Until(next.Id, r => r.Status == RunStatus.Finished, "the run that continues finishes");
        Assert.Equal("stopped", next.Outcome);
        Assert.Null(next.Blocks.Single(b => b.Block == "stop").CarriedFrom);
    }

    // The prompts of agents, by run and block, and what each answers, given by its block and how often it was asked.
    private static List<(string Run, string Block, string Prompt)> Prompts(TestFactory factory, Func<string, int, string?> answer)
    {
        var prompts = new List<(string Run, string Block, string Prompt)>();
        factory.Alta.Repository = factory.Project;
        factory.Alta.Answer = request =>
        {
            var parts = request.Title.Split(" · ");
            lock (prompts)
            {
                prompts.Add((parts[^1], parts[^2], request.Followup ?? request.Prompt));
                return answer(parts[^2], prompts.Count(p => p.Block == parts[^2]));
            }
        };
        return prompts;
    }

    private static string PromptOf(List<(string Run, string Block, string Prompt)> prompts, string run, string block)
    {
        lock (prompts) return prompts.Last(p => p.Run == run && p.Block == block).Prompt;
    }

    // The prompt of the first round of a block in a run. Where a fake agent answers at once and the work comes back to
    // it (a gate that fails, a review that sends it back), its next round can be asked before the test reads: the last
    // prompt is then of a round the assertion is not about.
    private static string FirstPromptOf(List<(string Run, string Block, string Prompt)> prompts, string run, string block)
    {
        lock (prompts) return prompts.First(p => p.Run == run && p.Block == block).Prompt;
    }

    // A block the token passed when the run began was visited: work the gate sends back to it is a way back, and its agent
    // is told why it runs again, as the limits and Insights count it.
    [Fact]
    public async Task Work_sent_back_to_a_block_the_run_passed_tells_its_agent_why()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (block, _) => Result("verify", "LEADMARK"));
        object[] blocks = [Agent("lead", "Build.", "verify"), Gate("gate", "exit 3"), Wait("owner", "approve")];
        factory.Workflow("back", new { worktree = true, keepWorktree = true }, blocks, ["start.next -> lead", "lead.verify -> gate", "gate.pass -> owner", "owner.approve -> end"]);
        var run = await factory.Until((await factory.Start("back")).Id, r => r.Status == RunStatus.Blocked, "the gate fails");
        factory.Workflow("back", new { worktree = true, keepWorktree = true }, blocks, ["start.next -> lead", "lead.verify -> gate", "gate.fail -> lead", "gate.pass -> owner", "owner.approve -> end"]);
        var next = await Continue(factory, run.Id, "back", "", await Preview(factory, run.Id, "back", migrate: true));
        await factory.Until(() => { lock (prompts) return prompts.Any(p => p.Run == next.Id && p.Block == "lead"); }, "the gate sends the work back to the lead");
        var lead = FirstPromptOf(prompts, next.Id, "lead");
        Assert.Contains("You run in round 2 because 'gate' chose 'fail'", lead);
        Assert.Contains("\"problem\"", lead);
        await factory.Core.Engine.Cancel(next.Id);
    }

    // A carried trigger is what its block was when it gave it: an agent's answer is no person's choice, though the block is
    // a wait block now; a person's decision keeps its note, though the block is an agent now, and a transition the
    // workflow no longer has is said as one of then.
    [Fact]
    public async Task A_carried_trigger_speaks_as_the_block_it_came_from_was()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (block, asked) => block switch
        {
            "review" => "Fertig.\n```json\n{\"port\": \"approve\", \"summary\": \"fine\", \"note\": \"AGENTNOTE\"}\n```",
            // The first round of what follows a decision never answers in the run before: it works when that run is cancelled.
            "next" when asked == 1 => null,
            "lead" when asked == 2 => null,
            "owner" => Result("approve"),
            _ => Result(block == "lead" ? "verify" : "next")
        });

        factory.Workflow("agent", new { worktree = true, keepWorktree = true }, [Agent("review", "Review.", "approve"), Agent("next", "Go on.", "next")],
            ["start.next -> review", "review.approve -> next", "next.next -> end"]);
        var run = (await factory.Start("agent")).Id;
        await factory.Until(() => { lock (prompts) return prompts.Any(p => p.Run == run && p.Block == "next"); }, "the block after the review works");
        await factory.Core.Engine.Cancel(run);
        factory.Workflow("agent", new { worktree = true, keepWorktree = true }, [Wait("review", "approve"), Agent("next", "Go on.", "next")],
            ["start.next -> review", "review.approve -> next", "next.next -> end"]);
        var next = await Continue(factory, run, "agent", "", await Preview(factory, run, "agent", migrate: true));
        await factory.Until(next.Id, r => r.Status == RunStatus.Finished, "the run that continues finishes");
        Assert.DoesNotContain("chose 'approve'", PromptOf(prompts, next.Id, "next"));

        factory.Workflow("person", new { worktree = true, keepWorktree = true }, [Agent("lead", "Build.", "verify"), Wait("owner", "approve", "rework")],
            ["start.next -> lead", "lead.verify -> owner", "owner.rework -> lead", "owner.approve -> end"]);
        var decided = await Waits(factory, (await factory.Start("person")).Id, "owner", "the run waits for its owner");
        await factory.Core.Engine.Settled();
        await factory.Core.Engine.Decide(decided.Id, "owner", "rework", "NOTEMARK", by: Person);
        await factory.Until(() => { lock (prompts) return prompts.Count(p => p.Run == decided.Id && p.Block == "lead") == 2; }, "the lead works again");
        await factory.Core.Engine.Cancel(decided.Id);
        factory.Workflow("person", new { worktree = true, keepWorktree = true }, [Agent("lead", "Build.", "verify"), Agent("owner", "Judge.", "approve", "rework"), Command("plan", "exit 0")],
            ["start.next -> lead", "lead.verify -> owner", "owner.rework -> plan", "plan.pass -> lead", "owner.approve -> end"]);
        var again = await Continue(factory, decided.Id, "person", "", await Preview(factory, decided.Id, "person", migrate: true));
        await factory.Until(() => { lock (prompts) return prompts.Any(p => p.Run == again.Id && p.Block == "lead"); }, "the lead of the run that continues works");
        Assert.Contains($"A person chose 'rework' at the block 'owner', which led here then, and wrote (carried over from run {decided.Id}): NOTEMARK", PromptOf(prompts, again.Id, "lead"));
    }

    // A round of a run kept before rounds said what led to them still learns why it runs, as then, also on a retry; a
    // round at an entry a person moved has no cause, and learns of none.
    [Fact]
    public async Task A_round_without_a_cause_learns_why_it_runs_only_in_a_run_kept_before_causes()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (block, _) => Result(block == "lead" ? "verify" : "pass", block.ToUpperInvariant() + "MARK"));
        factory.Workflow("old", new { worktree = true, keepWorktree = true, maxReturns = 1 }, [Agent("lead", "Build.", "verify"), Wait("owner", "approve", "rework")],
            ["start.next -> lead", "lead.verify -> owner", "owner.rework -> lead", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("old")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", "the first note", by: Person);
        await factory.Until(run.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the run waits again");
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", "NOTEMARK", by: Person);
        await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the limit of the way back stops the lead");
        await using (var db = factory.Core.Store.Open())
        {
            // As a round of that version: nothing says what led to it.
            var lead = await db.Blocks.SingleAsync(b => b.RunId == run.Id && b.BlockId == "lead" && b.Round == 2);
            lead.Cause = null;
            await db.SaveChangesAsync();
        }
        await factory.Core.Engine.Retry(run.Id, "lead", by: Person);
        await factory.Until(() => { lock (prompts) return prompts.Count(p => p.Run == run.Id && p.Block == "lead") == 3; }, "the retried lead works");
        Assert.Contains("A person chose 'rework' at the block 'owner', which leads to you, and wrote: NOTEMARK", PromptOf(prompts, run.Id, "lead"));

        factory.Workflow("moved", new { worktree = true, keepWorktree = true }, [Gate("gate", "exit 0"), Agent("visual", "Look.", "pass"), Wait("owner", "approve")],
            ["start.next -> gate", "gate.pass -> visual", "visual.pass -> owner", "owner.approve -> end"]);
        var moved = await Waits(factory, (await factory.Start("moved")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        var next = await Continue(factory, moved.Id, "moved", "", await Preview(factory, moved.Id, "moved", from: ["visual"]), from: ["visual"]);
        await Waits(factory, next.Id, "owner", "the moved entry ran");
        Assert.Null(next.Blocks.Single(b => b is { Block: "visual", CarriedFrom: null }).Cause);
        Assert.DoesNotContain("because 'gate' chose", PromptOf(prompts, next.Id, "visual"));
    }

    // The walk tries one way at each block: where two would do and the first leads to only one of the entries, it says
    // that it found none, and what the person can do.
    [Fact]
    public async Task The_walk_says_that_it_found_no_way_where_it_tries_one_of_two()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("pick", new { worktree = true, keepWorktree = true },
            [Wait("pick", "one", "both"), Wait("choose", "x", "y"), Command("fork", "exit 0"), Command("x", "exit 0"), Command("y", "exit 0")],
            ["start.next -> pick", "pick.one -> choose", "pick.both -> fork", "choose.x -> x", "choose.y -> y", "fork.pass -> x", "fork.pass -> y", "x.pass -> end", "y.pass -> end"]);
        var run = await Waits(factory, (await factory.Start("pick")).Id, "pick", "the run waits at the pick");
        await factory.Core.Engine.Settled();
        // Where it stood nothing is done yet, and the handover does not say that results were carried.
        Assert.Contains("where it stood: in the same worktree, with the workflow as it is now. None of the results of its blocks is carried over.", (await Preview(factory, run.Id, "pick", migrate: true)).Handover);
        var preview = await Preview(factory, run.Id, "pick", from: ["x", "y"], migrate: true);
        Assert.Equal("The walk from the start found no way to 'y': it takes one way at each block, passes no block twice and goes through no other entry, and tries no other. Go on at a block before it, name the entries one at a time, or begin at the start.",
            Assert.Single(preview.Faults).En);
    }

    // A round of a run that went on elsewhere, which went round itself within a second, is one way back for Insights:
    // nothing is guessed for the round at the entry, which has no cause.
    [Fact]
    public async Task Insights_count_one_way_back_for_a_self_loop_at_a_moved_entry()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var flag = Path.Combine(Path.GetDirectoryName(factory.Project)!, "went-round");
        factory.Workflow("self", new { worktree = true, keepWorktree = true },
            [Command("work", TestShell.Of($"test -f '{flag}' || (touch '{flag}'; exit 1)", $"if exist \"{flag}\" (exit 0) else (type nul > \"{flag}\" & exit 1)")), Wait("owner", "approve")],
            ["start.next -> work", "work.fail -> work", "work.pass -> owner", "owner.approve -> end"]);
        File.WriteAllText(flag, "");
        var run = await Waits(factory, (await factory.Start("self")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        File.Delete(flag);
        var next = await Continue(factory, run.Id, "self", "", await Preview(factory, run.Id, "self", from: ["work"]), from: ["work"]);
        next = await Waits(factory, next.Id, "owner", "the work went round once and waits for its owner");
        Assert.Equal(["work#0:done:carried", "work#1:done", "work#2:done", "owner#0:waiting"], Rounds(next));
        await using (var db = factory.Core.Store.Open())
        {
            // The round at the entry ended within the second a guess from the times would take for the round its own result led to.
            var entry = await db.Blocks.SingleAsync(b => b.RunId == next.Id && b.BlockId == "work" && b.Round == 1);
            entry.EndedAt = entry.StartedAt.AddMilliseconds(500);
            await db.SaveChangesAsync();
        }
        using var stats = System.Text.Json.JsonDocument.Parse(await factory.Core.Engine.Stats(factory.Request("self").Project, run: next.Id));
        var rework = stats.RootElement.GetProperty("workflows")[0].GetProperty("rework");
        Assert.Equal(["work.fail -> work: 1"], rework.EnumerateArray().Select(r => $"{r.GetProperty("from").GetString()}.{r.GetProperty("port").GetString()} -> {r.GetProperty("to").GetString()}: {r.GetProperty("rounds").GetInt32()}"));
    }

    // Only a round that work was sent back to is told why it runs with what the sender gave: the lead a review sent back,
    // not the review after the reworked work, which reads only the gate and learns nothing of the review before it. The
    // same in a run that never continued another and in one that went on at the owner.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_a_round_that_work_was_sent_back_to_is_told_what_the_sender_gave(bool continued)
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (block, asked) => block switch
        {
            "lead" => Result("verify", "LEADMARK"),
            "reviewA" => asked switch { 1 => Result("pass", "AFIRSTMARK"), 2 => Result("rework", "AFOUNDMARK"), _ => Result("pass", "APASSMARK") },
            _ => Result("pass", "BMARK")
        });
        factory.Workflow("reviews", new { worktree = true, keepWorktree = true },
            [Agent("lead", "Build.", "verify"), Command("gate", "exit 0"), Agent("reviewA", "Review the look.", "pass", "rework"),
                new { id = "reviewB", type = "agent", prompt = "Review the play.", ports = new[] { "pass" }, reads = new[] { "gate" } }, Wait("owner", "approve", "rework")],
            ["start.next -> lead", "lead.verify -> gate", "gate.pass -> reviewA", "reviewA.rework -> lead", "reviewA.pass -> reviewB", "reviewB.pass -> owner",
                "owner.rework -> lead", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("reviews")).Id, "owner", "the run waits for its owner");
        await factory.Core.Engine.Settled();
        if (continued) run = await Continue(factory, run.Id, "reviews", "", await Preview(factory, run.Id, "reviews"));
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", "NOTEMARK", by: Person);
        await factory.Until(run.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the work went round to the owner again");

        string[] Of(string block) { lock (prompts) return prompts.Where(p => p.Run == run.Id && p.Block == block).Select(p => p.Prompt).ToArray(); }
        // The lead: sent back by the owner with its note, then by the first review with what it found.
        var lead = Of("lead")[^2..];
        Assert.Contains("A person chose 'rework' at the block 'owner', which leads to you, and wrote: NOTEMARK", lead[0]);
        Assert.Contains("You run in round 3 because 'reviewA' chose 'rework'. What it found is your task now: ", lead[1]);
        Assert.Contains("AFOUNDMARK", lead[1]);
        // The reviews after the reworked work step forward: neither is told it runs because of the block before it.
        Assert.All(Of("reviewA")[^2..].Concat(Of("reviewB")[^1..]), prompt => Assert.DoesNotContain("You run in round", prompt));
        var reviewB = Of("reviewB")[^1];
        foreach (var mark in new[] { "AFIRSTMARK", "AFOUNDMARK", "APASSMARK" }) Assert.DoesNotContain(mark, reviewB);
    }

    // A round at an entry goes on with the open round of the run before as that run said it: there the gate had sent the
    // work back to a lead the token had passed, so the lead of the run that continues is told why it runs again, and asked
    // what the problem was, although it has no round of its own before.
    // So also when the lead got another id meanwhile, and the person maps it to the block it is now.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_round_at_an_entry_is_sent_back_when_the_run_before_said_so(bool renamed)
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        // The lead of the second run works until that run is cancelled; the one after answers.
        var prompts = Prompts(factory, (block, asked) => block == "lead" && asked == 1 ? null : Result("verify", "LEADMARK"));
        factory.Workflow("back", new { worktree = true, keepWorktree = true }, [Gate("gate", "exit 3"), Wait("owner", "approve")], ["start.next -> gate", "gate.pass -> owner", "owner.approve -> end"]);
        var first = await factory.Until((await factory.Start("back")).Id, r => r.Status == RunStatus.Blocked, "the gate fails");
        factory.Workflow("back", new { worktree = true, keepWorktree = true }, [Agent("lead", "Build.", "verify"), Gate("gate", "exit 3"), Wait("owner", "approve")],
            ["start.next -> lead", "lead.verify -> gate", "gate.fail -> lead", "gate.pass -> owner", "owner.approve -> end"]);
        var second = await Continue(factory, first.Id, "back", "", await Preview(factory, first.Id, "back", migrate: true));
        Assert.Equal(["lead"], second.Walk!.Passed.Select(p => p.Block));
        await factory.Until(() => { lock (prompts) return prompts.Any(p => p.Run == second.Id && p.Block == "lead"); }, "the gate sends the work back to the lead");
        Assert.True((await factory.Core.Engine.Get(second.Id, false)).Blocks.Single(b => b.Block == "lead").SentBack);
        await factory.Core.Engine.Cancel(second.Id);

        var block = renamed ? "builder" : "lead";
        if (renamed)
            factory.Workflow("back", new { worktree = true, keepWorktree = true }, [Agent("builder", "Build.", "verify"), Gate("gate", "exit 3"), Wait("owner", "approve")],
                ["start.next -> builder", "builder.verify -> gate", "gate.fail -> builder", "gate.pass -> owner", "owner.approve -> end"]);
        var preview = await Preview(factory, second.Id, "back", map: renamed ? Map("lead=builder") : null, migrate: true);
        Assert.Equal([block], preview.Entries);
        var third = await Continue(factory, second.Id, "back", "", preview);
        Assert.Equal([block], third.Walk!.SentBack);
        await factory.Until(() => { lock (prompts) return prompts.Any(p => p.Run == third.Id && p.Block == block); }, "the lead of the third run works");
        var lead = FirstPromptOf(prompts, third.Id, block);
        Assert.Contains($"You run in round 1 because 'gate' chose 'fail' (carried over from run {second.Id}). What it found is your task now: ", lead);
        Assert.Contains("\"fault\"", lead);
        // The step says so too, as the agent was told it: the round at the entry, the first of the block in this run. The
        // lead answers at once, so the gate may have failed and sent the work back to a later round already.
        Assert.True((await factory.Core.Engine.Get(third.Id, false)).Blocks.Where(b => b is { CarriedFrom: null } && b.Block == block).MinBy(b => b.Round)!.SentBack);
        await factory.Core.Engine.Cancel(third.Id);
    }

    // Continuing a run kept before rounds said what led to them: the round at the entry takes the cause the facts of the
    // run before infer, as the round of the gate is carried, and its agent is told why it runs.
    [Fact]
    public async Task A_round_at_an_entry_of_a_run_kept_before_causes_takes_the_cause_its_facts_infer()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        // The lead the gate sends back works until its run is cancelled; the others answer.
        var prompts = Prompts(factory, (block, asked) => asked == 2 ? null : Result("verify", "LEADMARK"));
        factory.Workflow("legacy", new { worktree = true, keepWorktree = true }, [Agent("lead", "Build.", "verify"), Gate("gate", "exit 3"), Wait("owner", "approve")],
            ["start.next -> lead", "lead.verify -> gate", "gate.fail -> lead", "gate.pass -> owner", "owner.approve -> end"]);
        var run = (await factory.Start("legacy")).Id;
        await factory.Until(() => { lock (prompts) return prompts.Count(p => p.Run == run && p.Block == "lead") == 2; }, "the gate sends the work back to the lead");
        await factory.Core.Engine.Cancel(run);
        await using (var db = factory.Core.Store.Open())
            // As the rounds of that version: nothing says what led to them.
            await db.Blocks.Where(b => b.RunId == run).ExecuteUpdateAsync(set => set.SetProperty(b => b.Cause, (string?)null));

        var next = await Continue(factory, run, "legacy", "", await Preview(factory, run, "legacy"));
        Assert.Equal(new BlockCause("gate", "fail", 0), next.Blocks.Single(b => b is { Block: "lead", CarriedFrom: null }).Cause);
        Assert.Equal(["lead"], next.Walk!.SentBack);
        await factory.Until(() => { lock (prompts) return prompts.Any(p => p.Run == next.Id && p.Block == "lead"); }, "the lead of the run that continues works");
        Assert.Contains($"You run in round 2 because 'gate' chose 'fail' (carried over from run {run}). What it found is your task now: ", FirstPromptOf(prompts, next.Id, "lead"));
        await factory.Core.Engine.Cancel(next.Id);
    }

    // A round of a run kept before rounds said what led to them has one cause wherever it is asked: of two branches that
    // lead to it, the one that ended last, for its prompt as for Insights, not the one whose row came last.
    [Fact]
    public async Task A_round_kept_before_causes_is_told_the_cause_Insights_count()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (block, asked) => asked == 1 ? null : Result("next"));
        factory.Workflow("both", new { worktree = true, keepWorktree = true },
            [Wait("a", "go"), Wait("b", "go"), new { id = "c", type = "agent", prompt = "Join.", ports = new[] { "next" }, join = "all", timeout = "1" }],
            ["start.next -> a", "start.next -> b", "a.go -> c", "b.go -> c", "c.next -> end"]);
        var run = await factory.Until((await factory.Start("both")).Id, r => r.Waiting.Length == 2, "both branches wait");
        // The branch whose row came first is decided last.
        var (early, late) = run.Blocks[0].Block == "a" ? ("a", "b") : ("b", "a");
        await factory.Core.Engine.Decide(run.Id, late, "go", "ROWNOTE", by: Person);
        await factory.Core.Engine.Decide(run.Id, early, "go", "TIMENOTE", by: Person);
        await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the joined agent works past its time limit");
        await using (var db = factory.Core.Store.Open())
        {
            // As a round of that version: nothing says what led to it.
            var joined = await db.Blocks.SingleAsync(b => b.RunId == run.Id && b.BlockId == "c");
            joined.Cause = null;
            await db.SaveChangesAsync();
        }
        await factory.Core.Engine.Retry(run.Id, "c", fromStart: true);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the retried agent answers");
        var prompt = PromptOf(prompts, run.Id, "c");
        Assert.Contains($"at the block '{early}', which leads to you, and wrote: TIMENOTE", prompt);
        Assert.DoesNotContain("ROWNOTE", prompt[..prompt.IndexOf("Results of the blocks so far", StringComparison.Ordinal)]);
        Assert.Equal(new BlockCause(early, "go", 0), run.Blocks.Single(b => b.Block == "c").Cause);
    }

    private static BlockMap[] Map(params string[] pairs) => pairs.Select(p => new BlockMap(p[..p.IndexOf('=')], p[(p.IndexOf('=') + 1)..])).ToArray();

    // A block got another id while the run waits behind it. Without a word its result is left, and the blocks it could go
    // to are named; mapped, it is carried under the new id, unchanged, where a placeholder and a reads find it, and the
    // report says what it was. The confirmation holds for the mapping, and a second continue carries it on as any.
    [Fact]
    public async Task A_result_of_a_block_whose_id_changed_is_mapped_to_the_block_it_is_now()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (block, _) => Result(block is "implement" or "lead" ? "verify" : "next", block == "implement" ? "LEADMARK" : block.ToUpperInvariant() + "MARK"));
        factory.Workflow("named", new { worktree = true, keepWorktree = true }, [Agent("implement", "Build.", "verify"), Gate("gate", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> implement", "implement.verify -> gate", "gate.pass -> owner", "owner.rework -> implement", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("named")).Id, "owner", "the run waits for its owner");
        await factory.Core.Engine.Settled();
        factory.Workflow("named", new { worktree = true, keepWorktree = true },
            [Agent("lead", "Build.", "verify"), Gate("gate", "exit 0"), Wait("owner", "approve", "rework"),
                new { id = "review", type = "agent", prompt = "Review.", ports = new[] { "next" }, reads = new[] { "lead" } },
                new { id = "note", type = "git", args = "-c factory.said={lead.summary} config factory.said" }],
            ["start.next -> lead", "lead.verify -> gate", "gate.pass -> owner", "owner.rework -> lead", "owner.approve -> review", "review.next -> note", "note.pass -> end"]);

        var unmapped = await Preview(factory, run.Id, "named", migrate: true);
        var left = Assert.Single(unmapped.Left);
        Assert.Equal(("implement", "The workflow has no block of this id."), (left.Block, left.Why.En));
        Assert.Equal(["lead", "review", "note"], left.Targets);
        Assert.Equal(["lead"], unmapped.Skipped.Select(b => b.Block));
        Assert.Empty(unmapped.Map);

        var preview = await Preview(factory, run.Id, "named", map: Map("implement=lead"), migrate: true);
        Assert.Empty(preview.Faults);
        Assert.Equal(Map("implement=lead"), preview.Map);
        Assert.Equal([new CarriedResult("lead", 0, "verify", false, run.Id, false, "implement", "agent"), new CarriedResult("gate", 0, "pass", false, run.Id, Type: "checks")], preview.Carried);
        Assert.Empty(preview.Left);
        Assert.Empty(preview.Skipped);
        // The mapping as it was taken keeps what the result could be given to instead.
        Assert.Equal(["lead", "review", "note"], Assert.Single(preview.Mapped, m => m is { From: "implement", To: "lead", Round: 0, Stood: null }).Targets);
        Assert.Empty(unmapped.Mapped);
        Assert.NotEqual(unmapped.Confirmation, preview.Confirmation);
        // The confirmation of a mapping continues with that mapping alone.
        var stale = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "named", "", preview, map: Map("implement=review")));
        Assert.StartsWith("Something changed since the preview", stale.Text.En);
        await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "named", "", unmapped, map: Map("implement=lead")));

        var next = await Continue(factory, run.Id, "named", "", preview);
        Assert.Equal(("implement", run.Id), (next.Blocks.Single(b => b.Block == "lead").CarriedWas, next.Blocks.Single(b => b.Block == "lead").CarriedFrom));
        await factory.Core.Engine.Settled();
        // A second continue carries it on as any result of the block it is now, with what it was.
        var again = await Preview(factory, next.Id, "named", migrate: true);
        Assert.Equal(new CarriedResult("lead", 0, "verify", false, run.Id, false, "implement", "agent"), again.Carried[0]);
        var third = await Continue(factory, next.Id, "named", "", again);
        await factory.Core.Engine.Decide(third.Id, "owner", "approve", null, by: Person);
        third = await factory.Until(third.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Contains($"- lead (round 1, verify, carried over from run {run.Id}): ", PromptOf(prompts, third.Id, "review"));
        Assert.Contains("LEADMARK", PromptOf(prompts, third.Id, "review"));
        Assert.Contains("LEADMARK", third.Blocks.Single(b => b.Block == "note").Output);
        var report = await factory.Core.Engine.Report(third.Id);
        Assert.Contains(report.Sections, s => s.Heading.En == $"Result · lead (carried over from run {run.Id}, was 'implement')");
    }

    // A block that got another id and was changed too: its mapped result says it changed.
    [Fact]
    public async Task A_result_mapped_to_a_block_that_was_changed_too_is_named_changed()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        string[] Connections(string work) => ["start.next -> " + work, work + ".pass -> owner", "owner.rework -> " + work, "owner.approve -> end"];
        factory.Workflow("renamed", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")], Connections("work"));
        var run = await Waits(factory, (await factory.Start("renamed")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        factory.Workflow("renamed", new { worktree = true, keepWorktree = true }, [Command("build", "exit 0"), Wait("owner", "approve", "rework")], Connections("build"));
        Assert.False(Assert.Single((await Preview(factory, run.Id, "renamed", map: Map("work=build"), migrate: true)).Carried).Changed);
        factory.Workflow("renamed", new { worktree = true, keepWorktree = true }, [Command("build", "true"), Wait("owner", "approve", "rework")], Connections("build"));
        var changed = Assert.Single((await Preview(factory, run.Id, "renamed", map: Map("work=build"), migrate: true)).Carried);
        Assert.Equal(("build", "work", true), (changed.Block, changed.Was, changed.Changed));
    }

    // The run stood at a block whose id changed: without a mapping it has no entry there, mapped it goes on at the block
    // it is now, waiting as it waited, or at the gate that had failed, with what led there.
    [Fact]
    public async Task A_run_that_stood_at_a_block_whose_id_changed_goes_on_at_the_block_it_is_now()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("waits", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("owner", "approve")], ["start.next -> work", "work.pass -> owner", "owner.approve -> end"]);
        var waiting = await Waits(factory, (await factory.Start("waits")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        factory.Workflow("waits", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("judge", "approve")], ["start.next -> work", "work.pass -> judge", "judge.approve -> end"]);
        var unmapped = await Preview(factory, waiting.Id, "waits", migrate: true);
        Assert.StartsWith("The run stood at 'owner', which the workflow no longer has. Map it to the block it is now (--map owner=<block>)", Assert.Single(unmapped.Faults).En);
        var stood = Assert.Single(unmapped.Left);
        Assert.Equal(("owner", "The run stood at this block, and the workflow has no block of this id."), (stood.Block, stood.Why.En));
        Assert.Equal(["judge"], stood.Targets);
        var preview = await Preview(factory, waiting.Id, "waits", map: Map("owner=judge"), migrate: true);
        Assert.Equal(["judge"], preview.Entries);
        var next = await Continue(factory, waiting.Id, "waits", "", preview);
        Assert.Equal(["work#0:done:carried", "judge#0:waiting"], Rounds(next));
        Assert.Equal(new BlockCause("work", "pass", 0), next.Blocks.Single(b => b.Block == "judge").Cause);

        // A block with a result and a round the run stood at: both are said, also when the run goes on elsewhere.
        factory.Workflow("again", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var twice = await Waits(factory, (await factory.Start("again")).Id, "owner", "the run waits");
        await factory.Core.Engine.Decide(twice.Id, "owner", "rework", null, by: Person);
        twice = await factory.Until(twice.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the run waits again");
        await factory.Core.Engine.Settled();
        factory.Workflow("again", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("judge", "approve", "rework")],
            ["start.next -> work", "work.pass -> judge", "judge.rework -> work", "judge.approve -> end"]);
        foreach (var elsewhere in new[] { false, true })
        {
            var both = Assert.Single((await Preview(factory, twice.Id, "again", from: elsewhere ? ["work"] : [], migrate: true)).Left);
            Assert.Equal(("owner", 0, 1, "The workflow has no block of this id."), (both.Block, both.Round, both.Stood, both.Why.En));
        }
        var judged = await Continue(factory, twice.Id, "again", "", await Preview(factory, twice.Id, "again", map: Map("owner=judge"), migrate: true));
        Assert.Equal(["work#1:done:carried", "judge#0:done:carried", "judge#1:waiting"], Rounds(judged));

        factory.Workflow("fails", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Gate("gate", "exit 3"), Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> gate", "gate.pass -> owner", "owner.approve -> end"]);
        var failed = await factory.Until((await factory.Start("fails")).Id, r => r.Status == RunStatus.Blocked, "the gate fails");
        factory.Workflow("fails", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Gate("test", "exit 0"), Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> test", "test.pass -> owner", "owner.approve -> end"]);
        var gone = await Continue(factory, failed.Id, "fails", "", await Preview(factory, failed.Id, "fails", map: Map("gate=test"), migrate: true));
        gone = await Waits(factory, gone.Id, "owner", "the gate under its new id passes");
        Assert.Equal(["work#0:done:carried", "test#0:done", "owner#0:waiting"], Rounds(gone));
        Assert.Equal(new BlockCause("work", "pass", 0), gone.Blocks.Single(b => b.Block == "test").Cause);
    }

    // Two blocks the run stood at side by side both got another id: mapped, the run goes on at both.
    [Fact]
    public async Task Two_entries_whose_ids_changed_are_both_mapped()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("sides", new { worktree = true, keepWorktree = true }, [Command("begin", "exit 0"), Wait("a", "go"), Wait("b", "go")],
            ["start.next -> begin", "begin.pass -> a", "begin.pass -> b", "a.go -> end", "b.go -> end"]);
        var run = await factory.Until((await factory.Start("sides")).Id, r => r.Waiting.Length == 2, "both sides wait");
        await factory.Core.Engine.Settled();
        factory.Workflow("sides", new { worktree = true, keepWorktree = true }, [Command("begin", "exit 0"), Wait("x", "go"), Wait("y", "go")],
            ["start.next -> begin", "begin.pass -> x", "begin.pass -> y", "x.go -> end", "y.go -> end"]);
        foreach (var named in new[] { Array.Empty<string>(), ["x", "y"] })
        {
            var preview = await Preview(factory, run.Id, "sides", map: Map("a=x", "b=y"), from: named, migrate: true);
            Assert.Empty(preview.Faults);
            Assert.Equal(["x", "y"], preview.Entries.Order());
            Assert.Empty(preview.Left);
        }
        var next = await Continue(factory, run.Id, "sides", "", await Preview(factory, run.Id, "sides", map: Map("a=x", "b=y"), migrate: true));
        Assert.Equal(["begin#0:done:carried", "x#0:waiting", "y#0:waiting"], Rounds(next).Order(StringComparer.Ordinal));
    }

    // A block mapped once and given another id again is mapped again: its result keeps the id it was first made under.
    [Fact]
    public async Task A_result_mapped_twice_keeps_the_id_it_was_made_under()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        void Version(string work) => factory.Workflow("twice", new { worktree = true, keepWorktree = true }, [Command(work, "exit 0"), Wait("owner", "approve")],
            ["start.next -> " + work, work + ".pass -> owner", "owner.approve -> end"]);
        Version("work");
        var first = await Waits(factory, (await factory.Start("twice")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        Version("build");
        var second = await Continue(factory, first.Id, "twice", "", await Preview(factory, first.Id, "twice", map: Map("work=build"), migrate: true));
        await factory.Core.Engine.Settled();
        Version("make");
        var preview = await Preview(factory, second.Id, "twice", map: Map("build=make"), migrate: true);
        Assert.Equal([new CarriedResult("make", 0, "pass", false, first.Id, false, "work", "command")], preview.Carried);
        var third = await Continue(factory, second.Id, "twice", "", preview);
        Assert.Equal(("work", first.Id), (third.Blocks.Single(b => b.Block == "make").CarriedWas, third.Blocks.Single(b => b.Block == "make").CarriedFrom));
    }

    // What cannot be mapped is said before anything starts.
    [Fact]
    public async Task A_mapping_that_cannot_be_done_is_a_fault_of_the_preview()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("faults", new { worktree = true, keepWorktree = true }, [Command("a", "exit 0"), Command("b", "exit 0"), new { id = "fin", type = "end" }, Wait("owner", "approve")],
            ["start.next -> a", "a.pass -> b", "a.pass -> fin", "b.pass -> owner", "owner.approve -> end"]);
        var run = await factory.Until((await factory.Start("faults")).Id, r => r.Waiting.Contains("owner") && r.Blocks.Any(b => b is { Block: "fin", Status: BlockStatus.Done }), "one branch ended, the other waits");
        await factory.Core.Engine.Settled();
        factory.Workflow("faults", new { worktree = true, keepWorktree = true }, [Command("lead", "exit 0"), Command("extra", "exit 0"), new { id = "stop", type = "end" }, Wait("owner", "approve")],
            ["start.next -> lead", "lead.pass -> extra", "lead.pass -> stop", "extra.pass -> owner", "owner.approve -> end"]);
        // An end block that is gone is left as an end block, which takes no mapping; the others are offered the blocks without rounds.
        var left = (await Preview(factory, run.Id, "faults", migrate: true)).Left;
        Assert.Equal(("An end block ends only the branch that reaches it: the new run reaches its ends itself.", null),
            (left.Single(l => l.Block == "fin").Why.En, left.Single(l => l.Block == "fin").Targets));
        Assert.All(left.Where(l => l.Block != "fin"), l => Assert.Equal(["lead", "extra"], l.Targets));
        async Task<string[]> Faults(BlockMap[] map, bool fresh = false) => (await Preview(factory, run.Id, "faults", fresh: fresh, map: map, migrate: true)).Faults.Select(f => f.En).ToArray();

        Assert.Equal(["From the start nothing is carried: there is nothing to map."], await Faults(Map("a=lead"), fresh: true));
        Assert.Equal(["The workflow still has the block 'owner': its result stays under that id, and there is nothing to map."], await Faults(Map("owner=lead")));
        Assert.Equal(["The run has no result of 'ghost' and did not stand there: there is nothing to map."], await Faults(Map("ghost=lead")));
        Assert.Equal(["The workflow has no block 'nothere' to map 'a' to."], await Faults(Map("a=nothere")));
        Assert.Equal(["'owner' has rounds of its own in the run before: a block takes no second history. Map 'a' to a block without rounds."], await Faults(Map("a=owner")));
        Assert.Equal(["'a' and 'b' are both mapped to 'lead': a block takes one at most."], await Faults(Map("a=lead", "b=lead")));
        Assert.Equal(["'stop' is an end block: it takes no result, as the new run reaches its ends itself."], await Faults(Map("a=stop")));
        Assert.Equal(["'fin' was an end block: its result is not carried, as the new run reaches its ends itself."], await Faults(Map("fin=extra")));
        // A side left empty, and one id given to two blocks, are said as they were written, not mended.
        Assert.Equal(["A mapping names a block on both sides, old=new, not 'a='."], await Faults(Map("a=   ")));
        Assert.Equal(["'a' is mapped to more than one block ('lead', 'extra'): a result goes to one."], await Faults(Map("a=lead", "a=extra")));
        Assert.Equal(["A mapping names a block on both sides, old=new, not 'a='.", "From the start nothing is carried: there is nothing to map."], await Faults(Map("a= "), fresh: true));
        // The preview shows the mapping as it was asked, and its confirmation continues nothing: not with the mapping,
        // and not without it, though the run could go on so.
        var refused = await Preview(factory, run.Id, "faults", map: Map("a=lead", "b=lead"), migrate: true);
        Assert.Equal(Map("a=lead", "b=lead"), refused.Map);
        // The faults of the mapping are said as such, for the canvas to show them where the person maps.
        Assert.Equal(refused.Faults, refused.MapFaults);
        Assert.Equal(refused.Faults, refused.EntryFaults);
        Assert.Empty(refused.Mapped);
        await Assert.ThrowsAsync<WorkflowException>(() => Continue(factory, run.Id, "faults", "", refused));
        var without = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, Address("faults"), "", refused.Confirmation, Origin: Person, Migrate: true),
            factory.Load("faults"), Folder(factory, "faults"), "alta-1", null));
        Assert.StartsWith("Something changed since the preview", without.Text.En);
        Assert.Null((await factory.Core.Engine.Get(run.Id, false)).ContinuedBy);
        Assert.Empty(await Faults(Map("a=lead", "b=extra")));

        // An end block the run stood at, as one a cancel caught: it is left as an end block, offered no block to be mapped to.
        await using (var db = factory.Core.Store.Open())
            await db.Blocks.Where(b => b.RunId == run.Id && b.BlockId == "fin").ExecuteUpdateAsync(set => set.SetProperty(b => b.Status, BlockStatus.Cancelled));
        var caught = await Preview(factory, run.Id, "faults", from: ["owner"], migrate: true);
        var fin = caught.Left.Single(l => l.Block == "fin");
        Assert.Equal(("An end block ends only the branch that reaches it: the new run reaches its ends itself.", null, 0), (fin.Why.En, fin.Targets, fin.Stood));
        Assert.Contains("The run stood at the end block 'fin', which the workflow no longer has.", (await Preview(factory, run.Id, "faults", migrate: true)).Faults.Select(f => f.En).First());
    }

    // Entries named with a mapping: at the block a result is mapped to, which runs its next round, or at a block before it,
    // which the token reaches with the mapped result carried behind.
    [Fact]
    public async Task Entries_and_a_mapping_go_together()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("both", new { worktree = true, keepWorktree = true }, [Command("implement", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> implement", "implement.pass -> owner", "owner.rework -> implement", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("both")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        factory.Workflow("both", new { worktree = true, keepWorktree = true }, [Command("plan", "exit 0"), Command("lead", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> plan", "plan.pass -> lead", "lead.pass -> owner", "owner.rework -> plan", "owner.approve -> end"]);

        var atLead = await Preview(factory, run.Id, "both", map: Map("implement=lead"), from: ["lead"], migrate: true);
        Assert.Empty(atLead.Faults);
        Assert.Equal(["lead"], atLead.Entries);
        Assert.Equal(("lead", "implement"), (atLead.Carried.Single().Block, atLead.Carried.Single().Was));
        var before = await Preview(factory, run.Id, "both", map: Map("implement=lead"), from: ["plan"], migrate: true);
        Assert.Empty(before.Faults);
        Assert.Equal(["plan"], before.Entries);
        Assert.Equal(("lead", "implement"), (before.Carried.Single().Block, before.Carried.Single().Was));

        var next = await Continue(factory, run.Id, "both", "", atLead, from: ["lead"]);
        next = await Waits(factory, next.Id, "owner", "the lead ran its next round");
        Assert.Equal(["lead#0:done:carried", "lead#1:done", "owner#0:waiting"], Rounds(next));
    }

    // A block of a subflow whose id changed maps by its dotted id.
    [Fact]
    public async Task A_block_of_a_subflow_whose_id_changed_is_mapped_by_its_dotted_id()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("gates", [Command("lint", "exit 0"), new { id = "ok", type = "exit" }], ["start.next -> lint", "lint.pass -> ok"]);
        object[] blocks = [new { id = "gates", type = "flow", flow = "gates", ports = new[] { "ok" } }, Wait("owner", "approve")];
        factory.Workflow("outer", new { worktree = true, keepWorktree = true }, blocks, ["start.next -> gates", "gates.ok -> owner", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("outer")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        factory.Workflow("gates", [Command("style", "exit 0"), new { id = "ok", type = "exit" }], ["start.next -> style", "style.pass -> ok"]);
        var preview = await Preview(factory, run.Id, "outer", map: Map("gates.lint=gates.style"), migrate: true);
        Assert.Empty(preview.Faults);
        Assert.Contains(new CarriedResult("gates.style", 0, "pass", false, run.Id, false, "gates.lint", "command"), preview.Carried);
        var next = await Continue(factory, run.Id, "outer", "", preview);
        Assert.Equal("gates.lint", next.Blocks.Single(b => b.Block == "gates.style").CarriedWas);
    }

    [Fact]
    public async Task A_run_that_began_before_this_version_is_shown_kept_and_continued_after_the_database_was_brought_up()
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await CheckpointTests.Waiting(factory, settings: new { version = 2, worktree = true, keepWorktree = true });
        Write(worktree, "src/new.txt", "the product\n");
        // A run of the version before has no checkpoint, in the database or in git.
        RepoTests.Git(factory.Project, "update-ref", "-d", $"refs/factory/{run.Id}/1");
        await using (var db = factory.Core.Store.Open())
        {
            // The database as the version before the checkpoints left it: no checkpoints, runs that know of no other run,
            // and no round carried over or worktree handed over.
            var version = db.Database.SqlQueryRaw<int>("SELECT user_version AS Value FROM pragma_user_version").AsEnumerable().Single();
            await db.Database.ExecuteSqlRawAsync("DROP TABLE checkpoints");
            foreach (var column in new[] { "runs DROP COLUMN Continues", "runs DROP COLUMN ContinuedBy", "runs DROP COLUMN Handover", "outputs DROP COLUMN CarriedFrom", "outputs DROP COLUMN MadeBy", "runs DROP COLUMN Walk", "run_repos DROP COLUMN HandedTo" })
#pragma warning disable EF1003 // The names are written here.
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE " + column);
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = " + (version - 2));
#pragma warning restore EF1003
        }
        await factory.Restart();

        var shown = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((RunStatus.Running, BlockStatus.Waiting, 0, null), (shown.Status, shown.Blocks.Last().Status, shown.Checkpoints!.Length, shown.Continues));
        Assert.Equal(CheckpointState.Complete, (await factory.Core.Engine.Checkpoint(run.Id))!.State);
        // It goes on where it stood, with the result of its work.
        var next = await Continue(factory, run.Id, "build", "", await Preview(factory, run.Id, "build"));
        Assert.Equal((run.Id, worktree, run.Task), (next.Continues, next.Worktree, next.Task));
        Assert.Equal(["work:pass:" + run.Id, "owner::"], next.Blocks.Select(b => $"{b.Block}:{b.Port}:{b.CarriedFrom}"));
    }

    private static RunOrigin AgentSession => new("agent", "session-1");

    // Behind a block a person named with a port, the token goes on every connection of that port. owner.rework leads back
    // to the lead, which the token passed: the crossing is a way back, which counts for the limit and in Insights and is
    // what led to the round of the lead. The lead is told who put the token there, and nothing of the decision the owner
    // made before, which took another port.
    [Fact]
    public async Task A_token_put_behind_a_block_crosses_its_way_back_which_counts_and_says_why()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (_, _) => Result("verify", "LEADMARK"));
        factory.Workflow("ship", new { worktree = true, keepWorktree = true }, [Agent("lead", "Build.", "verify"), Wait("owner", "approve", "rework"), Command("publish", "exit 1")],
            ["start.next -> lead", "lead.verify -> owner", "owner.rework -> lead", "owner.approve -> publish", "publish.pass -> end"]);
        var run = await Waits(factory, (await factory.Start("ship")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        await factory.Core.Engine.Decide(run.Id, "owner", "approve", "APPROVEMARK: ship it", by: Person);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the publish fails");
        await factory.Core.Engine.Settled();

        var preview = await Preview(factory, run.Id, "ship", from: "owner.rework");
        Assert.Empty(preview.Faults);
        Assert.Empty(preview.Entries);
        Assert.Equal([new CrossedLine("owner", "rework", "lead", true, 1, 2)], preview.Crossed);
        Assert.Equal(["lead.verify", "owner.rework:rerouted"], preview.Passed.Select(p => $"{p.Block}.{p.Port}{(p.Rerouted ? ":rerouted" : "")}"));
        Assert.Empty(preview.SkippedGates);
        Assert.Contains(") behind 'owner' by 'rework': in the same worktree", preview.Handover);
        var next = await Continue(factory, run.Id, "ship", "", preview, from: ["owner.rework"]);
        Assert.Equal(preview.Crossed, next.Walk!.Crossed);
        next = await Waits(factory, next.Id, "owner", "the lead worked, and the owner waits");
        var lead = next.Blocks.Single(b => b is { Block: "lead", CarriedFrom: null });
        Assert.Equal((new BlockCause("owner", "rework", -1, true), true), (lead.Cause, lead.SentBack));
        var prompt = PromptOf(prompts, next.Id, "lead");
        Assert.Contains("A person put the token behind 'owner' by 'rework' when continuing the run, which leads to you.", prompt);
        Assert.DoesNotContain("chose 'approve'", prompt);
        Assert.DoesNotContain("had been decided so", prompt);
        Assert.Equal([new LineCount("owner", "rework", "lead", 1, 2)], next.Returns);
        using (var stats = System.Text.Json.JsonDocument.Parse(await factory.Core.Engine.Stats(factory.Request("ship").Project, run: next.Id)))
            Assert.Equal(["owner.rework -> lead: 1"], stats.RootElement.GetProperty("workflows")[0].GetProperty("rework").EnumerateArray()
                .Select(r => $"{r.GetProperty("from").GetString()}.{r.GetProperty("port").GetString()} -> {r.GetProperty("to").GetString()}: {r.GetProperty("rounds").GetInt32()}"));

        // The crossing is one of the two ways back the limit allows.
        await factory.Core.Engine.Decide(next.Id, "owner", "rework", null, by: Person);
        next = await factory.Until(next.Id, r => r.Blocks.Count(b => b is { Block: "owner", CarriedFrom: null, Status: BlockStatus.Waiting }) == 1
            && r.Blocks.Count(b => b is { Block: "lead", CarriedFrom: null }) == 2, "the owner sent the work back once");
        Assert.Equal([new LineCount("owner", "rework", "lead", 2, 2)], next.Returns);
        await factory.Core.Engine.Decide(next.Id, "owner", "rework", "REWORKMARK: the jump is too short", by: Person);
        next = await factory.Until(next.Id, r => r.Status == RunStatus.Blocked, "the limit stops the run");
        Assert.True(next.Blocks.Last() is { Block: "lead", NotRun: true });
        await factory.Core.Engine.Settled();

        // Continued behind the owner again, whose result took 'rework' this time, with a counter that a person resets: the
        // lead is told what the owner wrote with that decision.
        var again = await Preview(factory, next.Id, "ship", reset: ["owner.rework"], from: "owner.rework");
        Assert.Equal([new CrossedLine("owner", "rework", "lead", true, 1, 2)], again.Crossed);
        var third = await Continue(factory, next.Id, "ship", "", again, from: ["owner.rework"], reset: ["owner.rework"], by: new RunOrigin("alta"));
        await Waits(factory, third.Id, "owner", "the lead of the third run worked");
        Assert.Contains("'owner' had been decided so (carried over from run " + next.Id + "), with the note: REWORKMARK", PromptOf(prompts, third.Id, "lead"));
    }

    // The counter of a connection runs on across continued runs since the last that began at the start: behind the owner
    // the way back would go past its limit, and the token goes on at the end of the connection, before the work, which
    // does not count, or a person counts it anew, when continuing or at a run that stands. The session of an agent does not.
    [Fact]
    public async Task The_counter_of_a_way_back_runs_on_across_continued_runs_until_a_person_resets_it()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("loop", new { worktree = true, keepWorktree = true, maxReturns = 1 }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var first = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Decide(first.Id, "owner", "rework", null, by: Person);
        first = await factory.Until(first.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the run waits again");
        await factory.Core.Engine.Settled();
        Assert.Equal([new LineCount("owner", "rework", "work", 1, 1)], first.Returns);

        var behind = await Preview(factory, first.Id, "loop", from: "owner.rework");
        Assert.Equal([new CrossedLine("owner", "rework", "work", true, 2, 1)], behind.Crossed);
        Assert.StartsWith("The connection 'owner' 'rework' → 'work' sent the work back once already", Assert.Single(behind.EntryFaults).En);
        // The canvas says it at the exit it is about, and draws the counter the new run would begin with.
        Assert.Equal(("owner.rework", behind.EntryFaults[0]), (Assert.Single(behind.FaultsAt!).At, behind.FaultsAt![0].Why));
        Assert.Equal([new LineCount("owner", "rework", "work", 2, 1)], behind.Returns);
        var before = await Preview(factory, first.Id, "loop", from: "work");
        Assert.Equal((0, 0), (before.Faults.Length, before.Crossed.Length));
        Assert.Equal([new LineCount("owner", "rework", "work", 1, 1)], before.Returns);
        Assert.Equal(["work", "work.pass"], (await Preview(factory, first.Id, "loop", from: ["work", "work.pass"])).FaultsAt!.Select(f => f.At));
        // From the start nothing is counted to reset, and a port must be one of the block.
        Assert.Contains((await Preview(factory, first.Id, "loop", fresh: true, reset: ["owner.rework"])).Faults, f => f.En.StartsWith("From the start every connection counts from nothing"));
        Assert.Contains((await Preview(factory, first.Id, "loop", reset: ["owner.nothere"])).Faults, f => f.En.StartsWith("'owner' has no port 'nothere'"));

        var counted = await Preview(factory, first.Id, "loop", reset: ["owner.rework"], from: "owner.rework");
        Assert.Empty(counted.Faults);
        Assert.Equal([new CrossedLine("owner", "rework", "work", true, 1, 1)], counted.Crossed);
        Assert.Equal([new LineCount("owner", "rework", "work", 1, 1)], counted.Returns);
        Assert.Equal([new LineCount("owner", "rework", "work", 0, 1)], (await Preview(factory, first.Id, "loop", reset: ["owner.rework"], from: "work")).Returns);
        // Without the reset, it goes past the limit; and the confirmation binds the reset as it was asked.
        Assert.Contains("--reset owner.rework", (await Assert.ThrowsAsync<WorkflowException>(() => Continue(factory, first.Id, "loop", "", counted, from: ["owner.rework"]))).Message);
        Assert.StartsWith("Something changed since the preview",
            (await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, first.Id, "loop", "", before, from: ["work"], reset: ["owner.rework"]))).Text.En);
        var second = await Continue(factory, first.Id, "loop", "", counted, from: ["owner.rework"], reset: ["owner.rework"], by: new RunOrigin("alta"));
        Assert.Equal([new LineCount("owner", "rework", "work", 1)], second.Walk!.Returns);
        Assert.Contains(second.Events!, e => e is { Kind: RunEngine.ResetKind, Block: "owner", By.Kind: "alta" });
        second = await Waits(factory, second.Id, "owner", "the work ran behind the owner");
        Assert.Equal([new LineCount("owner", "rework", "work", 1, 1)], second.Returns);
        await factory.Core.Engine.Decide(second.Id, "owner", "rework", null, by: Person);
        second = await factory.Until(second.Id, r => r.Status == RunStatus.Blocked, "the limit stops the run");
        Assert.True(second.Blocks.Last() is { Block: "work", NotRun: true });
        await factory.Core.Engine.Settled();
        // Going on before the work its limit stopped lets it go round once more, as a retry does: a person's, not the
        // session of an agent's. Counting anew is a person's too.
        Assert.StartsWith("A limit stopped the open round of 'work'", (await Preview(factory, second.Id, "loop", AgentSession, from: "work")).Refused!.En);
        Assert.StartsWith("A limit stopped the open round of 'work'", (await Preview(factory, second.Id, "loop", AgentSession)).Refused!.En);
        Assert.Null((await Preview(factory, second.Id, "loop", from: "work")).Refused);
        Assert.StartsWith("A person resets the counter", (await Preview(factory, second.Id, "loop", AgentSession, reset: ["owner.rework"], from: "work")).Refused!.En);

        // At a run that stands, without continuing it: a person, not the session of an agent, and not at a run that ended.
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.ResetReturns(second.Id, "owner.rework", AgentSession));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.ResetReturns(first.Id, "owner.rework", new RunOrigin("alta")));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.ResetReturns(second.Id, "owner.nothere", new RunOrigin("alta")));
        var reset = await factory.Core.Engine.ResetReturns(second.Id, "owner.rework", new RunOrigin("alta"));
        Assert.Equal(("owner", "rework"), (reset.Block, reset.Port));
        Assert.Equal(["work"], reset.Retry);
        second = reset.Run;
        Assert.Equal([new LineCount("owner", "rework", "work", 0, 1)], second.Returns);
        // The work the limit stopped goes on once retried, as the event of the reset says.
        Assert.Contains("\"retry\":[\"work\"]", second.Events!.Last(e => e is { Kind: RunEngine.ResetKind, Block: "owner", By.Kind: "alta" }).Detail);
        await factory.Core.Engine.Retry(second.Id, "work", by: Person);
        second = await Waits(factory, second.Id, "owner", "the work ran again");
        await factory.Core.Engine.Decide(second.Id, "owner", "rework", null, by: Person);
        second = await factory.Until(second.Id, r => r.Blocks.Count(b => b is { Block: "owner", Status: BlockStatus.Waiting }) == 1
            && r.Blocks.Count(b => b is { Block: "work", CarriedFrom: null, Status: BlockStatus.Done }) == 3, "the counted-anew way back is taken");
        Assert.Equal([new LineCount("owner", "rework", "work", 1, 1)], second.Returns);
    }

    // Behind a decision by another port than it took: a connection that leads on sends nothing back and counts nothing,
    // and the block of another id the decision now has is mapped as any. The session of an agent puts no token past the
    // person who decides there.
    [Fact]
    public async Task A_token_put_behind_a_decision_by_another_port_goes_on_forward_with_a_mapping_and_not_by_an_agent()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        object[] Blocks(string pick) => [Wait(pick, "a", "b"), Command("x", "exit 1"), Command("y", "exit 0"), Wait("owner", "approve")];
        string[] Lines(string pick) => [$"start.next -> {pick}", $"{pick}.a -> x", $"{pick}.b -> y", "x.pass -> owner", "y.pass -> owner", "owner.approve -> end"];
        factory.Workflow("pick", new { worktree = true, keepWorktree = true }, Blocks("triage"), Lines("triage"));
        var run = await Waits(factory, (await factory.Start("pick")).Id, "triage", "the run waits for the triage");
        await factory.Core.Engine.Decide(run.Id, "triage", "a", "AMARK", by: Person);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "x fails");
        await factory.Core.Engine.Settled();
        factory.Workflow("pick", new { worktree = true, keepWorktree = true }, Blocks("choose"), Lines("choose"));

        var preview = await Preview(factory, run.Id, "pick", map: Map("triage=choose"), from: "choose.b", migrate: true);
        Assert.Empty(preview.Faults);
        Assert.Equal([new CrossedLine("choose", "b", "y", false)], preview.Crossed);
        Assert.Equal(["choose.b:rerouted"], preview.Passed.Select(p => $"{p.Block}.{p.Port}{(p.Rerouted ? ":rerouted" : "")}"));
        Assert.Equal("triage", preview.Carried.Single(c => c.Block == "choose").Was);
        Assert.StartsWith("The way to the entries passes 'choose'", (await Preview(factory, run.Id, "pick", AgentSession, map: Map("triage=choose"), from: "choose.b", migrate: true)).Refused!.En);
        var next = await Continue(factory, run.Id, "pick", "", preview, from: ["choose.b"]);
        next = await Waits(factory, next.Id, "owner", "y ran, and the owner waits");
        var y = next.Blocks.Single(b => b.Block == "y");
        Assert.Equal((new BlockCause("choose", "b", -1, true), false), (y.Cause, y.SentBack));
        Assert.DoesNotContain(next.Returns!, l => l.Count > 0);
    }

    // A port with two connections puts a token on each: one back to the lead, which counts, one on to the notes, which
    // does not. A connection into a join brings the token there, where it waits for the other branch, which brings its own.
    [Fact]
    public async Task A_token_put_behind_a_block_goes_on_every_connection_of_its_port_and_into_a_join()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("two", new { worktree = true, keepWorktree = true }, [Command("lead", "exit 0"), Wait("owner", "approve", "rework"), Command("notes", "exit 0")],
            ["start.next -> lead", "lead.pass -> owner", "owner.rework -> lead", "owner.rework -> notes", "owner.approve -> end", "notes.pass -> end"]);
        var run = await Waits(factory, (await factory.Start("two")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, run.Id, "two", from: "owner.rework");
        Assert.Empty(preview.Faults);
        Assert.Equal([new CrossedLine("owner", "rework", "lead", true, 1, 2), new CrossedLine("owner", "rework", "notes", false)], preview.Crossed);
        Assert.Equal(["lead", "notes"], preview.Tokens.Select(t => t.At).Order());
        var next = await Continue(factory, run.Id, "two", "", preview, from: ["owner.rework"]);
        Assert.All(next.Blocks.Where(b => b.CarriedFrom == null), b => Assert.Equal(new BlockCause("owner", "rework", -1, true), b.Cause));

        factory.Workflow("join", new { worktree = true, keepWorktree = true },
            [Command("lead", "exit 0"), Command("a", "exit 0"), Command("b", "exit 1"), Command("j", "exit 0", join: "all"), Wait("owner", "approve")],
            ["start.next -> lead", "lead.pass -> a", "lead.pass -> b", "a.pass -> j", "b.pass -> j", "j.pass -> owner", "owner.approve -> end"]);
        var joined = await factory.Until((await factory.Start("join")).Id, r => r.Status == RunStatus.Blocked && r.Blocks.Any(b => b is { Block: "a", Status: BlockStatus.Done }),
            "b fails, and a passed");
        await factory.Core.Engine.Settled();
        var into = await Preview(factory, joined.Id, "join", from: "b.pass");
        Assert.Empty(into.Faults);
        Assert.Equal([new CrossedLine("b", "pass", "j", false)], into.Crossed);
        Assert.Equal(["lead.pass", "a.pass", "b.pass"], into.Passed.Select(p => $"{p.Block}.{p.Port}"));
        Assert.Equal(["j"], into.Tokens.Select(t => t.At));
        var after = await Continue(factory, joined.Id, "join", "", into, from: ["b.pass"]);
        after = await Waits(factory, after.Id, "owner", "the join ran");
        Assert.Equal(new BlockCause("b", "pass", -1, true), after.Blocks.Single(b => b.Block == "j").Cause);
    }

    // How a block and a port are named, and what is wrong with a name.
    [Fact]
    public async Task A_block_and_a_port_are_named_as_they_are_or_the_preview_says_why_not()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("names", new { worktree = true, keepWorktree = true }, [Command("lead", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> lead", "lead.pass -> owner", "owner.rework -> lead", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("names")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        async Task<string> Fault(bool fresh = false, params string[] from) => Assert.Single((await Preview(factory, run.Id, "names", fresh: fresh, from: from)).EntryFaults).En;
        Assert.StartsWith("'owner' has no port 'nothere'", await Fault(false, "owner.nothere"));
        Assert.StartsWith("The port 'fail' of 'lead' leads nowhere", await Fault(false, "lead.fail"));
        Assert.StartsWith("'owner' is named as an entry and as an exit", await Fault(false, "owner", "owner.rework"));
        Assert.StartsWith("Either from the start", await Fault(true, "owner.rework"));
        Assert.StartsWith("The workflow has no block 'ghost.port'", await Fault(false, "ghost.port"));
    }

    // A Quality gates block the token passes without a result of its own that took the port it takes would not be seen
    // by a merge: continuing asks for a word of its own, which the session of an agent cannot give, also at a block after
    // it. With the word the merge leaves out that gate, and only that one, and the report names it.
    [Fact]
    public async Task A_gate_the_token_skips_asks_for_a_word_of_its_own_and_the_merge_leaves_out_only_that_gate()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var merges = Merging(factory);
        factory.Workflow("ship", new { worktree = true, keepWorktree = true },
            [Command("work", TestShell.Of("echo made > made.txt", "echo made> made.txt")), Gate("lint", "exit 0"), Gate("gate", "exit 1"), Wait("owner", "approve"),
                new { id = "publish", type = "git", args = "rev-parse HEAD" }, new { id = "merge", type = "merge", pullRequest = "42", head = "{publish.stdout}" }],
            ["start.next -> work", "work.pass -> lint", "lint.pass -> gate", "gate.pass -> owner", "owner.approve -> publish", "publish.pass -> merge", "merge.merged -> end",
                "merge.checks-failed -> end", "merge.refused -> end"]);
        var run = await factory.Until((await factory.Start("ship")).Id, r => r.Status == RunStatus.Blocked, "the gate fails");
        await factory.Core.Engine.Settled();
        RepoTests.Commit(run.Worktree!, "the checked files");
        foreach (var from in new[] { "gate.pass", "owner" })
        {
            var asked = await Preview(factory, run.Id, "ship", from: from);
            Assert.Equal(["gate"], asked.SkippedGates);
            // The session of an agent is refused: at the gate it would make the gate's decision, after it skip the gate.
            Assert.StartsWith(from == "owner" ? "The token skips the gate 'gate'" : "The way leaves 'gate' by 'pass' without a result of it",
                (await Preview(factory, run.Id, "ship", AgentSession, from: from)).Refused!.En);
            var refused = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "ship", "", asked, from: [from]));
            Assert.Contains("--allow-skipped-gates", refused.Text.En);
        }
        var preview = await Preview(factory, run.Id, "ship", from: "gate.pass");
        var next = await Continue(factory, run.Id, "ship", "", preview, from: ["gate.pass"], allowSkippedGates: true);
        Assert.Equal(["gate"], next.Walk!.SkippedGates);
        await factory.Until(next.Id, r => r.Blocks.Any(b => b is { Block: "owner", Status: BlockStatus.Waiting }), "the owner waits");
        await factory.Core.Engine.Decide(next.Id, "owner", "approve", null, by: Person);
        next = await factory.Until(next.Id, r => r.Status == RunStatus.Finished, "the merge follows");
        var merge = next.Blocks.Single(b => b.Block == "merge");
        Assert.Equal("merged", merge.Port);
        using (var output = System.Text.Json.JsonDocument.Parse(merge.Output ?? (await factory.Core.Engine.Get(next.Id, true)).Blocks.Single(b => b.Block == "merge").Output!))
            Assert.Equal(["lint"], output.RootElement.GetProperty("verification").GetProperty("gates").EnumerateArray().Select(g => g.GetProperty("block").GetString()));
        var report = await factory.Core.Engine.Report(next.Id);
        Assert.StartsWith("gate: the token passed it", Assert.Single(report.Sections, s => s.Heading.En == "Gates skipped when continuing").Lines.Single());
    }

    // A block one branch reaches by a port a person named and another by a carried result holds two tokens: only the round
    // the crossing led to is of that exit; the other came the way the run went (here b failed back to the lead until its
    // limit stopped the run there), has the cause its open round had, and belongs to no place of the request.
    [Fact]
    public async Task Of_two_tokens_at_one_block_only_the_one_a_crossing_led_to_belongs_to_its_exit()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("fork", new { worktree = true, keepWorktree = true, maxReturns = 1 },
            [Command("lead", "exit 0"), Command("a", "exit 0"), Command("b", "exit 1"), Wait("owner", "approve")],
            ["start.next -> lead", "lead.pass -> a", "lead.pass -> b", "a.pass -> owner", "a.fail -> lead", "b.fail -> lead", "b.pass -> owner", "owner.approve -> end"]);
        var run = await factory.Until((await factory.Start("fork")).Id, r => r.Blocks.Any(b => b is { Block: "lead", NotRun: true }), "the limit stops the lead");
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, run.Id, "fork", from: "a.fail");
        Assert.Equal([("a", "fail", "a.fail"), ("b", "fail", (string?)null)], preview.Tokens.Where(t => t is { At: "lead", State: not RunToken.Held })
            .Select(t => (t.From, t.Port, t.Place)).OrderBy(t => t.From));
    }

    // The counters a run lists: a connection forward as the run went is not listed, though it lies on a loop; the way back
    // is, at nothing before it was taken; one that counted is; and one whose port was reset stays, at nothing, also a
    // forward one.
    [Fact]
    public async Task A_run_lists_its_ways_back_at_nothing_before_they_are_taken_and_a_port_reset_stays()
    {
        await using var factory = new TestFactory();
        factory.Workflow("loop", new { maxReturns = 2 }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        Assert.Equal([new LineCount("owner", "rework", "work", 0, 2)], run.Returns);
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the owner waits again");
        await factory.Core.Engine.Settled();
        Assert.Equal([new LineCount("owner", "rework", "work", 1, 2)], run.Returns);
        await factory.Core.Engine.ResetReturns(run.Id, "owner.rework", new RunOrigin("alta"));
        await factory.Core.Engine.ResetReturns(run.Id, "work.pass", new RunOrigin("alta"));
        run = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal([new LineCount("work", "pass", "owner", 0, 2), new LineCount("owner", "rework", "work", 0, 2)], run.Returns);
    }

    [Fact]
    public async Task Each_connection_crossed_counts_once_whichever_round_took_its_token()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("two", new { worktree = true, keepWorktree = true, maxReturns = 1 },
            [Command("lead", "exit 0"), Command("a", "exit 0"), Command("b", "exit 0"), Command("j", "exit 0", join: "all"), Wait("owner", "approve")],
            ["start.next -> lead", "lead.pass -> a", "lead.pass -> b", "a.pass -> j", "b.pass -> j", "a.fail -> lead", "b.fail -> lead", "j.pass -> owner", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("two")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        var both = await Preview(factory, run.Id, "two", from: ["a.fail", "b.fail"]);
        Assert.StartsWith("'lead' would hold more than one token", Assert.Single(both.EntryFaults).En);
        Assert.Equal([new CrossedLine("a", "fail", "lead", true, 1, 1), new CrossedLine("b", "fail", "lead", true, 1, 1)], both.Crossed);
        // The fault is about both exits, and each token at the lead belongs to the exit whose crossing led to it.
        Assert.Equal(["a.fail", "b.fail"], both.FaultsAt!.Select(f => f.At));
        Assert.Equal([("a", "a.fail"), ("b", "b.fail")], both.Tokens.Where(t => t is { At: "lead", State: not RunToken.Held }).Select(t => (t.From!, t.Place!)).Order());

        var next = await Continue(factory, run.Id, "two", "", await Preview(factory, run.Id, "two", from: "a.fail"), from: ["a.fail"]);
        next = await factory.Until(next.Id, r => r.Blocks.Any(b => b is { Block: "owner", CarriedFrom: null, Status: BlockStatus.Waiting }), "the lead ran once more, and the owner waits");
        await factory.Core.Engine.Settled();
        await using (var db = factory.Core.Store.Open())
        {
            var row = await db.Runs.SingleAsync(r => r.Id == next.Id);
            var walk = RunEngine.WalkOf(row)!;
            row.Walk = System.Text.Json.JsonSerializer.Serialize(walk with { Crossed = [.. walk.Crossed!, new CrossedLine("b", "fail", "lead", true, 1, 1)] }, WorkflowDefinition.Json);
            await db.SaveChangesAsync();
        }
        next = await factory.Core.Engine.Get(next.Id, false);
        Assert.Single(next.Blocks, b => b is { Block: "lead", CarriedFrom: null });
        Assert.Contains(new LineCount("a", "fail", "lead", 1, 1), next.Returns!);
        Assert.Contains(new LineCount("b", "fail", "lead", 1, 1), next.Returns!);
        using (var stats = System.Text.Json.JsonDocument.Parse(await factory.Core.Engine.Stats(factory.Request("two").Project, run: next.Id)))
            Assert.Equal(["a.fail -> lead: 1", "b.fail -> lead: 1"], stats.RootElement.GetProperty("workflows")[0].GetProperty("rework").EnumerateArray()
                .Select(r => $"{r.GetProperty("from").GetString()}.{r.GetProperty("port").GetString()} -> {r.GetProperty("to").GetString()}: {r.GetProperty("rounds").GetInt32()}").Order());
        Assert.StartsWith("The connection 'b' 'fail' → 'lead' sent the work back once already", Assert.Single((await Preview(factory, next.Id, "two", from: "b.fail")).EntryFaults).En);
    }

    // A token put behind a block that waits at a join for the other branch stays told when the other branch completes
    // the join and becomes the cause of its round: the walk says where a person put it.
    [Fact]
    public async Task A_token_put_behind_a_block_into_a_join_is_told_when_the_other_branch_completes_it()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (_, _) => Result("pass", "JOINMARK"));
        object[] Blocks(string b) => [Command("lead", "exit 0"), Command("a", "exit 1"), Command("b", b), new { id = "j", type = "agent", prompt = "Join.", ports = new[] { "pass" }, join = "all" },
            Wait("owner", "approve")];
        string[] lines = ["start.next -> lead", "lead.pass -> a", "lead.pass -> b", "a.pass -> j", "b.pass -> j", "j.pass -> owner", "owner.approve -> end"];
        factory.Workflow("join", new { worktree = true, keepWorktree = true }, Blocks("exit 1"), lines);
        var run = await factory.Until((await factory.Start("join")).Id, r => r.Blocks.Count(b => b.Status == BlockStatus.Failed) == 2, "both branches fail");
        await factory.Core.Engine.Settled();
        factory.Workflow("join", new { worktree = true, keepWorktree = true }, Blocks("exit 0"), lines);
        var preview = await Preview(factory, run.Id, "join", from: "a.pass", migrate: true);
        Assert.Empty(preview.Faults);
        Assert.Equal([new CrossedLine("a", "pass", "j", false)], preview.Crossed);
        Assert.Equal(["b"], preview.Beside);
        var next = await Continue(factory, run.Id, "join", "", preview, from: ["a.pass"]);
        next = await Waits(factory, next.Id, "owner", "b completed the join, and the owner waits");
        Assert.Equal(new BlockCause("b", "pass", 0), next.Blocks.Single(b => b.Block == "j").Cause);
        Assert.Contains("A person put the token behind 'a' by 'pass' when continuing the run, which leads to you.", PromptOf(prompts, next.Id, "j"));
    }

    // Leaving a block by another port than its result took makes its decision for it: a person's, however it is asked.
    // The gate failed: going on behind the route by fail, or at fast, which the way reaches only by fail, passes no gate
    // and would merge without one. The session of an agent is refused both; a person may.
    [Fact]
    public async Task The_session_of_an_agent_goes_no_way_its_results_did_not_take_and_a_person_may()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("route", new { worktree = true, keepWorktree = true }, [Command("route", "exit 0"), Gate("gate", "exit 1"), Command("fast", "exit 0"), Command("publish", "exit 0")],
            ["start.next -> route", "route.pass -> gate", "route.fail -> fast", "gate.pass -> publish", "fast.pass -> publish", "publish.pass -> end"]);
        var run = await factory.Until((await factory.Start("route")).Id, r => r.Status == RunStatus.Blocked, "the gate fails");
        await factory.Core.Engine.Settled();
        foreach (var from in new[] { "route.fail", "fast" })
        {
            Assert.StartsWith("The way leaves 'route' by 'fail', while its result took 'pass'", (await Preview(factory, run.Id, "route", AgentSession, from: from)).Refused!.En);
            var person = await Preview(factory, run.Id, "route", from: from);
            Assert.Null(person.Refused);
            Assert.Contains(person.Passed, p => p is { Block: "route", Port: "fail", Rerouted: true });
        }
        // The port its result took is the agent's way too.
        var taken = await Preview(factory, run.Id, "route", AgentSession, from: "route.pass");
        Assert.Null(taken.Refused);
        Assert.Equal([new CrossedLine("route", "pass", "gate", false)], taken.Crossed);
    }

    // The same for a review whose result sent the work back: the way past it by pass is a person's. The fix it sent the
    // work to failed, and the run stands there.
    [Fact]
    public async Task The_session_of_an_agent_does_not_walk_past_a_review_that_sent_the_work_back()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        Prompts(factory, (block, _) => block == "review" ? Result("rework", "REVIEWMARK") : Result("verify", "LEADMARK"));
        factory.Workflow("review", new { worktree = true, keepWorktree = true },
            [Agent("lead", "Build.", "verify"), Agent("review", "Review.", "pass", "rework"), Command("fix", "exit 1"), Command("record", "exit 0")],
            ["start.next -> lead", "lead.verify -> review", "review.rework -> fix", "fix.pass -> review", "review.pass -> record", "record.pass -> end"]);
        var run = await factory.Until((await factory.Start("review")).Id, r => r.Status == RunStatus.Blocked, "the fix fails");
        await factory.Core.Engine.Settled();
        Assert.StartsWith("The way leaves 'review' by 'pass', while its result took 'rework'", (await Preview(factory, run.Id, "review", AgentSession, from: "record")).Refused!.En);
        Assert.Null((await Preview(factory, run.Id, "review", from: "record")).Refused);
    }

    // A block the way passes that has no result at all, as one new in the workflow, decides nothing: the session of an
    // agent goes on past it.
    [Fact]
    public async Task The_session_of_an_agent_passes_a_block_new_in_the_workflow()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("line", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Command("check", "exit 1")],
            ["start.next -> work", "work.pass -> check", "check.pass -> end"]);
        var run = await factory.Until((await factory.Start("line")).Id, r => r.Status == RunStatus.Blocked, "the check fails");
        await factory.Core.Engine.Settled();
        factory.Workflow("line", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Command("lint", "exit 0"), Command("check", "exit 0")],
            ["start.next -> work", "work.pass -> lint", "lint.pass -> check", "check.pass -> end"]);
        var preview = await Preview(factory, run.Id, "line", AgentSession, migrate: true);
        Assert.Null(preview.Refused);
        Assert.Empty(preview.Faults);
        Assert.Equal(["work.pass", "lint.pass"], preview.Passed.Select(p => $"{p.Block}.{p.Port}"));
    }

    // Only a person decides at a wait block, and the session of an agent where the block lets one: no other kind.
    [Fact]
    public async Task A_wait_block_takes_a_decision_from_a_person_and_from_no_other_kind()
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("hold", "go"), new { id = "free", type = "wait", ports = new[] { "go" }, agentDecides = true }],
            ["start.next -> hold", "hold.go -> free", "free.go -> end"]);
        var run = await factory.Until((await factory.Start("hold")).Id, r => r.Waiting.Contains("hold"), "the run waits");
        foreach (var kind in new[] { "agent", "block", "trigger", "nobody knows" })
            await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Decide(run.Id, "hold", "go", null, by: new RunOrigin(kind, "x")));
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Decide(run.Id, "hold", "go", null));
        await factory.Core.Engine.Decide(run.Id, "hold", "go", null, by: new RunOrigin("canvas"));
        await factory.Until(run.Id, r => r.Waiting.Contains("free"), "the run waits where an agent may decide");
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Decide(run.Id, "free", "go", null, by: new RunOrigin("block", "x")));
        await factory.Core.Engine.Decide(run.Id, "free", "go", null, by: new RunOrigin("agent", "session-1"));
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
    }

    // Counts of one connection kept under two ids add up when a mapping gives them one block: the work of the first run
    // and the build of the second are the same block in the third.
    [Fact]
    public async Task Counts_of_one_connection_under_two_ids_add_up_when_a_mapping_joins_them()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        void Loop(string work) => factory.Workflow("loop", new { worktree = true, keepWorktree = true, maxReturns = 3 }, [Command(work, "exit 0"), Wait("owner", "approve", "rework")],
            [$"start.next -> {work}", $"{work}.pass -> owner", $"owner.rework -> {work}", "owner.approve -> end"]);
        async Task<RunInfo> Rework(RunInfo run)
        {
            await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
            run = await factory.Until(run.Id, r => r.Blocks.Count(b => b is { Block: "owner", CarriedFrom: null }) == 2 && r.Blocks.Last().Status == BlockStatus.Waiting,
                "the owner waits again");
            await factory.Core.Engine.Settled();
            return run;
        }
        Loop("work");
        var first = await Rework(await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits"));
        Loop("build");
        var second = await Continue(factory, first.Id, "loop", "", await Preview(factory, first.Id, "loop", migrate: true));
        second = await Rework(second);
        Assert.Contains(new LineCount("owner", "rework", "build", 1, 3), second.Returns!);
        Loop("work");
        var third = await Continue(factory, second.Id, "loop", "", await Preview(factory, second.Id, "loop", map: Map("build=work"), migrate: true));
        Assert.Equal([new LineCount("owner", "rework", "work", 2)], third.Walk!.Returns);
    }

    // What a block behind a crossing is told of the block before is the round the run carried of it, fixed as the run
    // began, not a newer result of that block; and each crossing that came to the round is told as what it is: the one
    // that sends work back with what it found as the work to do, the one forward with where the token was put alone.
    [Fact]
    public async Task A_round_behind_crossings_is_told_each_as_what_it_is_by_the_round_carried()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (block, _) => block == "review" ? Result("rework", "REVIEWMARK") : Result("next", block.ToUpperInvariant() + "MARK"));
        factory.Workflow("review", new { worktree = true, keepWorktree = true, maxReturns = 1 },
            [Agent("prep", "Prepare.", "next"), Agent("lead", "Build.", "next"), Agent("review", "Review.", "pass", "rework"), Command("record", "exit 0")],
            ["start.next -> prep", "prep.next -> lead", "lead.next -> review", "review.rework -> lead", "review.pass -> record", "record.pass -> end"]);
        var run = await factory.Until((await factory.Start("review")).Id, r => r.Status == RunStatus.Blocked, "the limit stops the run");
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, run.Id, "review", reset: ["review.rework"], from: "review.rework");
        Assert.Equal([new CrossedLine("review", "rework", "lead", true, 1, 1)], preview.Crossed);
        // As the run that continues begins, before its lead works: a newer result of the review, which the walk was not
        // put behind, and a second crossing into the round, forward from prep, as a join would take it.
        void Before(string step)
        {
            if (step != "switched") return;
            using var db = factory.Core.Store.Open();
            var next = db.Runs.Single(r => r.Continues == run.Id);
            var walk = RunEngine.WalkOf(next)!;
            next.Walk = System.Text.Json.JsonSerializer.Serialize(walk with { Crossed = [.. walk.Crossed!, new CrossedLine("prep", "next", "lead", false)] }, WorkflowDefinition.Json);
            db.Blocks.Add(new BlockRow { RunId = next.Id, BlockId = "review", Round = 9, Status = BlockStatus.Done, Port = "rework", StartedAt = DateTime.UtcNow, EndedAt = DateTime.UtcNow,
                Output = "{\"port\":\"rework\",\"summary\":\"NEWERMARK\"}" });
            db.SaveChanges();
        }
        var next = await Continue(factory, run.Id, "review", "", preview, at: Before, from: ["review.rework"], reset: ["review.rework"]);
        await factory.Until(() => { lock (prompts) return prompts.Any(p => p.Run == next.Id && p.Block == "lead"); }, "the lead works");
        var prompt = FirstPromptOf(prompts, next.Id, "lead");
        Assert.Contains("A person put the token behind 'review' by 'rework' when continuing the run, which leads to you. What 'review' found by 'rework' (carried over from run", prompt);
        Assert.Contains("REVIEWMARK", prompt);
        Assert.DoesNotContain("NEWERMARK", prompt);
        Assert.Contains("A person put the token behind 'prep' by 'next' when continuing the run, which leads to you.\n", prompt);
        Assert.DoesNotContain("What 'prep' found", prompt);
        Assert.Contains("PREPMARK", prompt);
        await factory.Core.Engine.Cancel(next.Id);
    }

    // A token put behind a block whose port leads to the end finishes the new run as it begins, and it gets what any run
    // that finishes gets: its worktree goes, as the workflow does not keep it.
    [Fact]
    public async Task A_run_that_finishes_as_it_begins_is_cleaned_up_as_any_run_that_finishes()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("end", new { worktree = true }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("end")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, run.Id, "end", from: "owner.approve");
        Assert.Empty(preview.Faults);
        Assert.Empty(preview.Tokens);
        var next = await Continue(factory, run.Id, "end", "", preview, from: ["owner.approve"]);
        Assert.Equal((RunStatus.Finished, "success"), (next.Status, next.Outcome));
        await factory.Until(() => !Directory.Exists(run.Worktree!), "the worktree goes, as after any run that finishes");
    }

    // A forward connection a person put the token on says where it was put, and what the block before gave is its result,
    // not work sent back: nobody asks what the problem was.
    [Fact]
    public async Task A_token_put_behind_a_block_on_a_way_forward_is_told_where_and_not_that_work_came_back()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var prompts = Prompts(factory, (block, _) => Result("pass", block.ToUpperInvariant() + "MARK"));
        factory.Workflow("review", new { worktree = true, keepWorktree = true }, [Agent("build", "Build.", "pass"), Agent("reviewer", "Review.", "pass", "rework"), Wait("owner", "approve")],
            ["start.next -> build", "build.pass -> reviewer", "reviewer.pass -> owner", "reviewer.rework -> build", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("review")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, run.Id, "review", from: "build.pass");
        Assert.Equal([new CrossedLine("build", "pass", "reviewer", false)], preview.Crossed);
        var next = await Continue(factory, run.Id, "review", "", preview, from: ["build.pass"]);
        next = await Waits(factory, next.Id, "owner", "the reviewer ran");
        var prompt = PromptOf(prompts, next.Id, "reviewer");
        Assert.Contains("A person put the token behind 'build' by 'pass' when continuing the run, which leads to you.", prompt);
        Assert.Contains("BUILDMARK", prompt);
        Assert.DoesNotContain("is your task now", prompt);
        Assert.DoesNotContain("what the problem actually was", prompt);
        Assert.False(next.Blocks.Single(b => b is { Block: "reviewer", CarriedFrom: null }).SentBack);
    }

    // A round a crossing led to that is still open when its run is continued goes on with that cause: it is told how its
    // token got there, and the connection is not counted a second time.
    [Fact]
    public async Task An_open_round_behind_a_crossing_keeps_its_cause_when_its_run_is_continued()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        // The lead of the second run works until that run is cancelled.
        var prompts = Prompts(factory, (block, asked) => block == "lead" && asked == 2 ? null : Result("verify", "LEADMARK"));
        factory.Workflow("loop", new { worktree = true, keepWorktree = true }, [Agent("lead", "Build.", "verify"), Wait("owner", "approve", "rework")],
            ["start.next -> lead", "lead.verify -> owner", "owner.rework -> lead", "owner.approve -> end"]);
        var first = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        var second = await Continue(factory, first.Id, "loop", "", await Preview(factory, first.Id, "loop", from: "owner.rework"), from: ["owner.rework"]);
        await factory.Until(() => { lock (prompts) return prompts.Any(p => p.Run == second.Id && p.Block == "lead"); }, "the lead of the second run works");
        await factory.Core.Engine.Cancel(second.Id);
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, second.Id, "loop");
        Assert.Equal(["lead"], preview.Entries);
        Assert.Empty(preview.Crossed);
        var third = await Continue(factory, second.Id, "loop", "", preview);
        third = await Waits(factory, third.Id, "owner", "the lead of the third run worked");
        Assert.Equal(new BlockCause("owner", "rework", -1, true), third.Blocks.Single(b => b is { Block: "lead", CarriedFrom: null }).Cause);
        Assert.Contains("A person put the token behind 'owner' by 'rework' when continuing the run", PromptOf(prompts, third.Id, "lead"));
        Assert.Equal([new LineCount("owner", "rework", "lead", 1, 2)], third.Returns);
    }

    // The counters begin at nothing in a run that began at the start, also in the middle of a chain, and a run that
    // continued another before the counters were kept with the walk counts back through the run it continues.
    [Fact]
    public async Task The_counters_begin_anew_from_the_start_and_count_back_through_a_run_kept_before_them()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("loop", new { worktree = true, keepWorktree = true, maxReturns = 1 }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        async Task<RunInfo> Reworked()
        {
            var run = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
            await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
            run = await factory.Until(run.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the run waits again");
            await factory.Core.Engine.Settled();
            return run;
        }
        var first = await Reworked();
        var fresh = await Continue(factory, first.Id, "loop", "Again.", await Preview(factory, first.Id, "loop", fresh: true));
        Assert.Null(fresh.Walk);
        fresh = await Waits(factory, fresh.Id, "owner", "the run from the start waits");
        Assert.Equal([new LineCount("owner", "rework", "work", 0, 1)], fresh.Returns);
        await factory.Core.Engine.Settled();
        var after = await Continue(factory, fresh.Id, "loop", "", await Preview(factory, fresh.Id, "loop"));
        Assert.Equal([new LineCount("owner", "rework", "work", 0, 1)], after.Returns);

        // A run that continued another before this version kept no counters with its walk: the one after it counts the
        // way back of the run before it.
        var old = await Reworked();
        var kept = await Continue(factory, old.Id, "loop", "", await Preview(factory, old.Id, "loop"));
        await factory.Core.Engine.Settled();
        await using (var db = factory.Core.Store.Open())
        {
            var row = await db.Runs.SingleAsync(r => r.Id == kept.Id);
            var walk = RunEngine.WalkOf(row)!;
            row.Walk = System.Text.Json.JsonSerializer.Serialize(walk with { Returns = null }, WorkflowDefinition.Json);
            await db.SaveChangesAsync();
        }
        var behind = await Preview(factory, kept.Id, "loop", from: "owner.rework");
        Assert.Equal([new CrossedLine("owner", "rework", "work", true, 2, 1)], behind.Crossed);
        var next = await Continue(factory, kept.Id, "loop", "", await Preview(factory, kept.Id, "loop"));
        Assert.Equal([new LineCount("owner", "rework", "work", 1)], next.Walk!.Returns);
    }

    // What a connection counted stays counted through a block that got another id (--map), a version of the workflow
    // without that connection, and a changed limit.
    [Fact]
    public async Task A_counter_keeps_its_count_through_a_renamed_block_a_version_without_its_connection_and_a_new_limit()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        void Loop(string work, int limit, bool back) => factory.Workflow("loop", new { worktree = true, keepWorktree = true, maxReturns = limit },
            back ? [Command(work, "exit 0"), Wait("owner", "approve", "rework")] : [Command(work, "exit 0"), Wait("owner", "approve", "rework"), Command("note", "exit 0")],
            back ? [$"start.next -> {work}", $"{work}.pass -> owner", $"owner.rework -> {work}", "owner.approve -> end"]
                : [$"start.next -> {work}", $"{work}.pass -> owner", "owner.rework -> note", "note.pass -> end", "owner.approve -> end"]);
        Loop("work", 1, true);
        var first = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Decide(first.Id, "owner", "rework", null, by: Person);
        first = await factory.Until(first.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the run waits again");
        await factory.Core.Engine.Settled();

        Loop("build", 1, false);
        var second = await Continue(factory, first.Id, "loop", "", await Preview(factory, first.Id, "loop", map: Map("work=build"), migrate: true));
        Assert.Equal([new LineCount("owner", "rework", "build", 1)], second.Walk!.Returns);
        Assert.DoesNotContain(second.Returns!, l => l.To == "build");
        await factory.Core.Engine.Settled();

        Loop("build", 3, true);
        var third = await Continue(factory, second.Id, "loop", "", await Preview(factory, second.Id, "loop", migrate: true));
        Assert.Equal([new LineCount("owner", "rework", "build", 1, 3)], third.Returns);
        Assert.Equal([new CrossedLine("owner", "rework", "build", true, 2, 3)], (await Preview(factory, second.Id, "loop", from: "owner.rework", migrate: true)).Crossed);
    }

    // A block of a subflow is named by its dotted id, with a port as for any block, and so is the port of a reset.
    [Fact]
    public async Task A_block_of_a_subflow_is_left_by_a_port_and_its_counter_reset_by_its_dotted_id()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("gates", [Command("check", "exit 0"), Command("fix", "exit 0"), new { id = "ok", type = "exit" }],
            ["start.next -> check", "check.pass -> ok", "check.fail -> fix", "fix.pass -> check"]);
        factory.Workflow("outer", new { worktree = true, keepWorktree = true }, [new { id = "gates", type = "flow", flow = "gates", ports = new[] { "ok" } }, Wait("owner", "approve")],
            ["start.next -> gates", "gates.ok -> owner", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("outer")).Id, "owner", "the run waits");
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, run.Id, "outer", reset: ["gates.fix.pass"], from: "gates.check.fail");
        Assert.Empty(preview.Faults);
        Assert.Equal([new CrossedLine("gates.check", "fail", "gates.fix", false)], preview.Crossed);
        Assert.StartsWith("'gates.check' has no port 'nothere'", Assert.Single((await Preview(factory, run.Id, "outer", reset: ["gates.check.nothere"])).Faults).En);
    }

    // The word for a gate holds for that continue: a gate the new run runs again is checked by its merge as any, and a
    // further continue that passes it again asks anew.
    [Fact]
    public async Task A_gate_agreed_to_skip_counts_again_once_it_runs_and_the_word_is_not_carried_on()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var merges = Merging(factory);
        factory.Workflow("ship", new { worktree = true, keepWorktree = true },
            [Command("work", TestShell.Of("echo made > made.txt", "echo made> made.txt")), Gate("gate", "exit 1"), Wait("owner", "approve", "rework"),
                new { id = "publish", type = "git", args = "rev-parse HEAD" }, new { id = "merge", type = "merge", pullRequest = "42", head = "{publish.stdout}" }],
            ["start.next -> work", "work.pass -> gate", "gate.pass -> owner", "gate.fail -> owner", "owner.rework -> work", "owner.approve -> publish", "publish.pass -> merge",
                "merge.merged -> end", "merge.checks-failed -> end", "merge.refused -> end"]);
        var run = await Waits(factory, (await factory.Start("ship")).Id, "owner", "the gate failed, and the owner waits");
        await factory.Core.Engine.Settled();
        RepoTests.Commit(run.Worktree!, "the checked files");
        var preview = await Preview(factory, run.Id, "ship", from: "gate.pass");
        Assert.Equal(["gate"], preview.SkippedGates);
        var next = await Continue(factory, run.Id, "ship", "", preview, from: ["gate.pass"], allowSkippedGates: true);
        await factory.Until(next.Id, r => r.Blocks.Any(b => b is { Block: "owner", CarriedFrom: null, Status: BlockStatus.Waiting }), "the owner waits");
        await factory.Core.Engine.Settled();

        // Continued again behind the gate, the token passes it without a result that took that port once more: the word
        // the run before was given does not hold, and is asked anew.
        Assert.Equal(["gate"], next.Walk!.SkippedGates);
        var again = await Preview(factory, next.Id, "ship", from: "gate.pass");
        Assert.Equal(["gate"], again.SkippedGates);
        Assert.Contains("--allow-skipped-gates", (await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, next.Id, "ship", "", again, from: ["gate.pass"]))).Text.En);

        // The gate runs again in the run, and fails: its merge checks it as any gate.
        await factory.Core.Engine.Decide(next.Id, "owner", "rework", null, by: Person);
        next = await factory.Until(next.Id, r => r.Blocks.Count(b => b is { Block: "owner", CarriedFrom: null }) == 2 && r.Blocks.Last().Status == BlockStatus.Waiting,
            "the gate ran and failed, and the owner waits again");
        await factory.Core.Engine.Decide(next.Id, "owner", "approve", null, by: Person);
        next = await factory.Until(next.Id, r => r.Status == RunStatus.Finished, "the merge follows");
        Assert.Equal("checks-failed", next.Blocks.Single(b => b.Block == "merge").Port);
    }

    // A counter reset at the run between the preview and continuing changes what the preview counted: the confirmation
    // of that preview continues nothing.
    [Fact]
    public async Task A_counter_reset_at_the_run_after_the_preview_makes_the_preview_one_of_the_past()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("loop", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the run waits again");
        await factory.Core.Engine.Settled();
        var preview = await Preview(factory, run.Id, "loop");
        await factory.Core.Engine.ResetReturns(run.Id, "owner.rework", Person);
        Assert.StartsWith("Something changed since the preview", (await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "loop", "", preview))).Text.En);
    }

    // A result a later round of its block did not confirm is no decision for the session of an agent to follow: the run
    // stood at that review. A person may go on past it, and the preview says the result is unconfirmed.
    [Fact]
    public async Task The_session_of_an_agent_does_not_walk_past_a_result_a_later_round_did_not_confirm()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        var marker = Path.Combine(Path.GetDirectoryName(factory.Project)!, "fail-now");
        factory.Workflow("ship", new { worktree = true, keepWorktree = true },
            [Command("work", "exit 0"), Command("review", TestShell.Of($"test ! -f '{marker}'", $"if exist \"{marker}\" (exit 1) else (exit 0)")),
                new { id = "owner", type = "wait", ports = new[] { "approve", "rework" }, agentDecides = true }, Command("publish", "exit 0")],
            ["start.next -> work", "work.pass -> review", "review.pass -> owner", "owner.rework -> work", "owner.approve -> publish", "publish.pass -> end"]);
        var run = await Waits(factory, (await factory.Start("ship")).Id, "owner", "the review passed, and the owner waits");
        File.WriteAllText(marker, "");
        try
        {
            await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
            run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the review fails in its second round");
            await factory.Core.Engine.Settled();
        }
        finally { File.Delete(marker); }
        Assert.StartsWith("The way passes 'review' by 'pass', the result of a round a later round did not confirm",
            (await Preview(factory, run.Id, "ship", AgentSession, from: "publish")).Refused!.En);
        var person = await Preview(factory, run.Id, "ship", from: "publish");
        Assert.Null(person.Refused);
        Assert.True(person.Carried.Single(c => c.Block == "review").Unconfirmed);
    }

    // A block a limit stopped is named to retry, also when a later round of it came by another connection.
    [Fact]
    public async Task A_reset_names_the_block_its_limit_stopped_whatever_came_to_that_block_later()
    {
        await using var factory = new TestFactory();
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("loop", new { worktree = true, keepWorktree = true, maxReturns = 1 }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = await Waits(factory, (await factory.Start("loop")).Id, "owner", "the run waits");
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
        await factory.Until(run.Id, r => r.Blocks.Any(b => b is { Block: "owner", Round: 1, Status: BlockStatus.Waiting }), "the run waits again");
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the limit stops the work");
        await factory.Core.Engine.Settled();
        await using (var db = factory.Core.Store.Open())
        {
            db.Blocks.Add(new BlockRow { RunId = run.Id, BlockId = "work", Round = 9, Status = BlockStatus.Done, Port = "pass", StartedAt = DateTime.UtcNow, EndedAt = DateTime.UtcNow,
                Output = "{}", Cause = System.Text.Json.JsonSerializer.Serialize(new BlockCause("start", "next", 0), WorkflowDefinition.Json) });
            await db.SaveChangesAsync();
        }
        Assert.Equal(["work"], (await factory.Core.Engine.ResetReturns(run.Id, "owner.rework", Person)).Retry);
    }
}
