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

    private static async Task<ContinuePreview> Preview(TestFactory factory, string run, string workflow, RunOrigin? by = null, Dictionary<string, string>? inputs = null)
    {
        WorkflowDefinition? definition = null;
        Message[] faults = [];
        try { definition = factory.Load(workflow); }
        catch (WorkflowException error) { faults = error.Errors.ToArray(); }
        return await factory.Core.Engine.ContinuePreview(run, Address(workflow), Folder(factory, workflow), definition, faults, inputs, by);
    }

    private static Task<RunInfo> Continue(TestFactory factory, string run, string workflow, string task, ContinuePreview preview, bool allowEffects = false, RunOrigin? by = null,
        Action<string>? at = null, Dictionary<string, string>? inputs = null) =>
        factory.Core.Engine.Continue(new ContinueRunRequest(run, Address(workflow), task, preview.Confirmation, allowEffects, inputs, by),
            factory.Load(workflow), Folder(factory, workflow), "alta-1", at);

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
        var preview = await Preview(factory, first.Id, "develop");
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

        var second = await Continue(factory, first.Id, "develop", "Polish the HUD.", await Preview(factory, first.Id, "develop"), by: new RunOrigin("canvas"));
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
        Assert.All(second.Blocks, b => Assert.Equal(0, b.Round));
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
        var again = await Preview(factory, first.Id, "develop");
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
    // run as it stood, with a checkpoint more, or the new run on its way.
    [Theory]
    [InlineData("checked", false)]
    [InlineData("pending", false)]
    [InlineData("ref:", false)]
    [InlineData("complete", false)]
    [InlineData("kept", false)]
    [InlineData("switched", true)]
    [InlineData("started", true)]
    public async Task A_service_that_ends_while_a_run_is_continued_leaves_one_owner_of_the_worktree(string step, bool switched)
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await CheckpointTests.Waiting(factory);
        Write(worktree, "src/new.txt", "the product\n");
        var preview = await Preview(factory, run.Id, "build");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Continue(factory, run.Id, "build", "Go on.", preview,
            at: reached => { if (reached == step) throw new InvalidOperationException("the service ends here"); }));
        await factory.Restart();

        List<RunRow> runs;
        await using (var db = factory.Core.Store.Open()) runs = await db.Runs.AsNoTracking().ToListAsync();
        var owner = Assert.Single(runs, r => r.Worktree == worktree && r.ContinuedBy == null);
        var before = await factory.Core.Engine.Get(run.Id, false);
        Assert.DoesNotContain(before.Checkpoints!, c => c.State == CheckpointState.Pending);
        Assert.Equal("the product", File.ReadAllText(Path.Combine(worktree, "src/new.txt")).Trim());
        if (!switched)
        {
            // Nothing was handed over: the run waits as it did, and can be continued again.
            Assert.Equal((run.Id, 1), (owner.Id, runs.Count));
            Assert.Equal((RunStatus.Running, null, BlockStatus.Waiting), (before.Status, before.ContinuedBy, before.Blocks.Last().Status));
            var again = await Continue(factory, run.Id, "build", "Go on.", await Preview(factory, run.Id, "build"));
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
        var byAgent = await Preview(factory, run.Id, "build", new RunOrigin("agent", "session-1"));
        Assert.StartsWith("A person decides at 'owner'", byAgent.Refused!.En);
        await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "build", "Go on.", byAgent, by: new RunOrigin("agent", "session-1")));

        // A workflow that cannot start continues nothing, and the run stands where it stood.
        factory.Workflow("broken", new { worktree = true }, [Wait("owner", "approve")], ["start.next -> owner"]);
        var broken = await Preview(factory, run.Id, "broken");
        Assert.NotEmpty(broken.Faults);
        Assert.Throws<WorkflowException>(() => factory.Load("broken"));

        // Without a task, and for a run in the folder of the project, there is nothing to continue.
        var preview = await Preview(factory, run.Id, "build");
        await Assert.ThrowsAsync<WorkflowException>(() => Continue(factory, run.Id, "build", " ", preview));
        var (here, _) = await CheckpointTests.Waiting(factory, "here", new { worktree = false });
        Assert.StartsWith("This run has no worktree of its own", (await Preview(factory, here.Id, "here")).Refused!.En);

        // A block that works: the run is continued when none does.
        await factory.Core.Engine.Decide(run.Id, "owner", "rework", null);
        factory.Workflow("slow", new { worktree = true, keepWorktree = true }, [Command("work", TestShell.WritePidThenWait(30)), Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> owner", "owner.approve -> end"]);
        var slow = await factory.Start("slow");
        await factory.Until(slow.Id, r => r.Worktree != null, "the slow run has its worktree");
        Assert.Equal("'work' is still working. A run is continued when none of its blocks works.", (await Preview(factory, slow.Id, "slow")).Refused!.En);
        await factory.Core.Engine.Cancel(slow.Id);
        // Cancelled, it can be continued: its worktree is still there.
        Assert.Null((await Preview(factory, slow.Id, "slow")).Refused);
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
        object[] blocks = [Command("work", "exit 0"), new { id = "post", type = "comment", body = "Done." }, Wait("owner", "approve")];
        string[] connections = ["start.next -> work", "work.pass -> post", "post.next -> owner", "owner.approve -> end"];
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        RepoTests.Commit(factory.Project, "base");
        factory.Workflow("publish", new { worktree = true, keepWorktree = true }, blocks, connections);
        var run = await factory.Start("publish");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting) && r.Checkpoints!.Length > 0, "the run waits");
        await factory.Core.Engine.Settled();

        // A workflow that newly acts outward is shown, also when the run before did nothing of the kind.
        factory.Workflow("quiet", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("owner", "approve")], ["start.next -> work", "work.pass -> owner", "owner.approve -> end"]);
        var quiet = await Preview(factory, run.Id, "quiet");
        Assert.Equal(["post"], quiet.Done.Select(e => e.Block));
        Assert.Empty(quiet.Possible);
        Assert.False(quiet.NeedsEffects);
        factory.Workflow("louder", new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), new { id = "push", type = "git", args = "push origin HEAD" }, Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> push", "push.pass -> owner", "owner.approve -> end"]);
        Assert.Equal([("push", "git")], (await Preview(factory, run.Id, "louder")).Possible.Select(e => (e.Block, e.Type)));

        var preview = await Preview(factory, run.Id, "publish");
        Assert.Equal([("post", "comment")], preview.Done.Select(e => (e.Block, e.Type)));
        Assert.Equal([("post", "comment")], preview.Possible.Select(e => (e.Block, e.Type)));
        Assert.Equal(["work"], preview.Unclear);
        Assert.True(preview.NeedsEffects);
        var refused = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "publish", "Go on.", preview));
        Assert.StartsWith("The run acted outward already", refused.Text.En);
        Assert.Equal(RunStatus.Running, (await factory.Core.Engine.Get(run.Id, false)).Status);

        var next = await Continue(factory, run.Id, "publish", "Go on.", await Preview(factory, run.Id, "publish"), allowEffects: true);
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
        var preview = await Preview(factory, run.Id, "aim");
        Assert.Equal([new ContinueInput("target", "game", "run"), new ContinueInput("note", "", "default")], preview.Inputs);
        Dictionary<string, string> editor = new() { ["target"] = "editor" };
        var other = await Preview(factory, run.Id, "aim", inputs: editor);
        Assert.Equal(new ContinueInput("target", "editor", "given"), other.Inputs[0]);
        Assert.NotEqual(preview.Confirmation, other.Confirmation);
        // The confirmation of one target continues nothing with another, although both are values the workflow takes.
        var aimed = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "aim", "Go on.", preview, inputs: editor));
        Assert.StartsWith("Something changed since the preview", aimed.Text.En);

        // Nor after the run went on to another wait block, with every file as it was.
        await factory.Core.Engine.Decide(run.Id, "first", "on", null);
        await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "second" && b.Status == BlockStatus.Waiting), "the run waits again");
        await factory.Core.Engine.Settled();
        var moved = await Assert.ThrowsAsync<FactoryException>(() => Continue(factory, run.Id, "aim", "Go on.", preview));
        Assert.StartsWith("Something changed since the preview", moved.Text.En);
        Assert.Null((await factory.Core.Engine.Get(run.Id, false)).ContinuedBy);

        // A workflow without an agent or a command: the Factory knows of nothing that acts outward, and still names the agent that ran.
        factory.Workflow("plain", new { worktree = true, keepWorktree = true }, [Wait("owner", "approve")], ["start.next -> owner", "owner.approve -> end"]);
        var plain = await Preview(factory, run.Id, "plain");
        Assert.Equal((0, 0, 0), (plain.Done.Length, plain.Possible.Length, plain.Unclear.Length));
        Assert.Equal(["lead"], plain.UnclearRan);
        Assert.Equal(["note", "target"], plain.DroppedInputs);

        var next = await Continue(factory, run.Id, "aim", "Go on.", await Preview(factory, run.Id, "aim", inputs: editor), inputs: editor);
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
            var preview = await Preview(factory, run.Id, workflow);
            Assert.Null(preview.Refused);
            Assert.StartsWith(said, Assert.Single(preview.Faults).En);
            var refused = await Assert.ThrowsAsync<WorkflowException>(() => Continue(factory, run.Id, workflow, "Go on.", preview));
            Assert.StartsWith(said, refused.Errors.Single().En);
            // Nor with the confirmation of a workflow that can continue it.
            var other = (await Preview(factory, run.Id, "build")).Confirmation;
            await Assert.ThrowsAsync<WorkflowException>(() => factory.Core.Engine.Continue(new ContinueRunRequest(run.Id, Address(workflow), "Go on.", other),
                factory.Load(workflow), Folder(factory, workflow), "alta-1", null));
        }

        // Nothing was kept and nothing handed over.
        Assert.Equal((rows, refs), (Rows(), RepoTests.Output(factory.Project, "for-each-ref", "--format=%(refname)")));
        var stands = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((RunStatus.Running, null, worktree, BlockStatus.Waiting), (stands.Status, stands.ContinuedBy, stands.Worktree, stands.Blocks.Last().Status));
        Assert.Null((await Preview(factory, run.Id, "build")).Faults.FirstOrDefault());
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
        var next = await Continue(factory, run.Id, "build", "Go on.", await Preview(factory, run.Id, "build"));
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

        var next = await Continue(factory, run.Id, "two", "Go on.", await Preview(factory, run.Id, "two"));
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
            // The database as the version before left it: no checkpoints, and runs that know of no other run.
            var version = db.Database.SqlQueryRaw<int>("SELECT user_version AS Value FROM pragma_user_version").AsEnumerable().Single();
            await db.Database.ExecuteSqlRawAsync("DROP TABLE checkpoints");
            foreach (var column in new[] { "Continues", "ContinuedBy", "Handover" })
#pragma warning disable EF1003 // The names are written here.
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE runs DROP COLUMN " + column);
            await db.Database.ExecuteSqlRawAsync("PRAGMA user_version = " + (version - 1));
#pragma warning restore EF1003
        }
        await factory.Restart();

        var shown = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((RunStatus.Running, BlockStatus.Waiting, 0, null), (shown.Status, shown.Blocks.Last().Status, shown.Checkpoints!.Length, shown.Continues));
        Assert.Equal(CheckpointState.Complete, (await factory.Core.Engine.Checkpoint(run.Id))!.State);
        var next = await Continue(factory, run.Id, "build", "Go on.", await Preview(factory, run.Id, "build"));
        Assert.Equal((run.Id, worktree), (next.Continues, next.Worktree));
    }
}
