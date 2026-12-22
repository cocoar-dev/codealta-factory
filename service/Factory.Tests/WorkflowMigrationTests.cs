using System.Text;
using System.Text.Json.Nodes;
using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public class WorkflowMigrationTests
{
    [Fact]
    public async Task Migration_inventory_follows_saved_local_and_shared_calls_without_flagging_unrelated_legacy_files()
    {
        await using var factory = new TestFactory();
        var shared = factory.Core.SharedWorkflowsRoot;
        Write("local-caller", 3, "local-child", "shared/explicit");
        Write("current", 4, "shadow", "fallback");
        Write("local-child", 2);
        Write("shadow", 3);
        Write("shared/shadow", 3);
        Write("shared/fallback", 3, "nested-child");
        Write("shared/explicit", 2);
        Write("nested-child", 3);
        Write("unrelated", 2);
        var expected = new[] { "local-caller", "local-child", "nested-child", "shadow", "shared/explicit", "shared/fallback" };
        var inventory = WorkflowFormatsPolicy.Needed(factory.Project, shared);
        Assert.Empty(inventory.Unchecked);
        var actual = inventory.Needed;
        Assert.Equal(expected, actual.Select(n => n.Name).Order(StringComparer.Ordinal));
        Assert.True(actual.Single(n => n.Name == "local-caller").LegacyCaller);
        Assert.Equal(["current"], actual.Single(n => n.Name == "shadow").RequiredBy);
        Assert.Equal(["current"], actual.Single(n => n.Name == "shared/fallback").RequiredBy);
        Assert.Equal(["shared/fallback"], actual.Single(n => n.Name == "nested-child").RequiredBy);
        Assert.Equal(["local-caller"], actual.Single(n => n.Name == "shared/explicit").RequiredBy);
        Assert.Equal(2, WorkflowFormatsPolicy.Describe(factory.Project, "unrelated", shared).Workflow!.Version);
        Write("shadow", 4);
        Write("shared/explicit", 4);
        var after = WorkflowFormatsPolicy.Needed(factory.Project, shared).Needed;
        Assert.DoesNotContain(after, n => n.Name == "shadow" || n.Name == "shared/shadow" || n.Name == "shared/explicit");
        Assert.False(Directory.Exists(Path.Combine(factory.Core.Home, "backups")));

        void Write(string name, int version, params string[] calls)
        {
            var folder = Directory.CreateDirectory(WorkflowFiles.FolderOf(factory.Project, name, shared));
            File.WriteAllText(Path.Combine(folder.FullName, "workflow.json"), System.Text.Json.JsonSerializer.Serialize(new
            {
                version, blocks = calls.Select((flow, index) => new { id = "call-" + index, type = "flow", flow })
            }));
        }
    }

    [Fact]
    public async Task Case_aliases_only_match_existing_files_and_an_exact_local_file_wins()
    {
        await using var factory = new TestFactory();
        var shared = factory.Core.SharedWorkflowsRoot;
        factory.Workflow("Child", new { version = 3 }, [new { id = "done", type = "exit" }], ["start.next -> done"]);
        factory.Workflow("caller", [new { id = "call", type = "flow", flow = "child", ports = new[] { "done" } }],
            ["start.next -> call", "call.done -> end"]);
        var aliased = File.Exists(Path.Combine(WorkflowFiles.FolderOf(factory.Project, "child"), "workflow.json"));
        var matched = WorkflowFormatsPolicy.Needed(factory.Project, shared).Needed;
        if (aliased)
        {
            Assert.Equal("Child", Assert.Single(matched).Name);
            Assert.Equal(["caller"], matched[0].RequiredBy);
        }
        else
        {
            Assert.Empty(matched);
            factory.Workflow("child", new { version = 2 }, [new { id = "done", type = "exit" }], ["start.next -> done"]);
            Assert.Equal("child", Assert.Single(WorkflowFormatsPolicy.Needed(factory.Project, shared).Needed).Name);
        }
    }

    [Fact]
    public async Task Incomplete_scan_keeps_the_local_caller_but_does_not_read_through_linked_workflow_paths()
    {
        if (OperatingSystem.IsWindows()) return; // symlink privileges depend on Developer Mode
        await using var factory = new TestFactory();
        var shared = Path.Combine(factory.Core.Home, "linked-shared");
        var outside = Directory.CreateDirectory(Path.Combine(factory.Core.Home, "outside"));
        Directory.CreateSymbolicLink(shared, outside.FullName);
        var sharedWorkflow = Directory.CreateDirectory(Path.Combine(outside.FullName, "must-not-read"));
        File.WriteAllText(Path.Combine(sharedWorkflow.FullName, "workflow.json"),
            """{"version":3,"blocks":[{"type":"flow","flow":"child"}]}""");
        factory.Workflow("caller", new { version = 3 },
            [new { id = "call", type = "flow", flow = "shared/must-not-read", ports = new[] { "done" } }],
            ["start.next -> call", "call.done -> end"]);
        var broken = Directory.CreateDirectory(WorkflowFiles.FolderOf(factory.Project, "broken"));
        File.WriteAllText(Path.Combine(broken.FullName, "workflow.json"), "{");
        var linked = Directory.CreateDirectory(WorkflowFiles.FolderOf(factory.Project, "linked"));
        File.CreateSymbolicLink(Path.Combine(linked.FullName, "workflow.json"), Path.Combine(sharedWorkflow.FullName, "workflow.json"));
        var inventory = WorkflowFormatsPolicy.Needed(factory.Project, shared);
        Assert.Equal("caller", Assert.Single(inventory.Needed).Name);
        Assert.Equal(["broken", "linked", "shared/"], inventory.Unchecked);
    }

    // These are invented formats only; no such path is registered in the product.
    private static readonly WorkflowMigrations Example = new(
        new MigrationStep(0, "Rename title", json =>
        {
            json["displayName"] = json["title"]?.DeepClone();
            json.Remove("title");
        }),
        new MigrationStep(1, "Add context", json => json["context"] = "Review"),
        new MigrationStep(2, "Nothing", _ => { }), new MigrationStep(3, "Nothing", _ => { }));

    private static string Legacy(TestFactory factory)
    {
        factory.Workflow("hold", new { version = 0, title = "Decision", extra = new { unknown = true } },
            [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var file = Path.Combine(WorkflowFiles.FolderOf(factory.Project, "hold"), "workflow.json");
        File.WriteAllText(file, File.ReadAllText(file), new UTF8Encoding(true));
        return file;
    }

    private static MigrationResult Run(TestFactory factory, MigrationResult? preview = null) =>
        Assert.Single(Example.Run(factory.Project, factory.Core.Home, null, "hold", preview?.Confirmation, preview?.Target));

    [Fact]
    public async Task Only_a_complete_path_and_a_confirmed_preview_replace_the_file_and_never_a_run()
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("hold"), factory.Request("hold"), "alta-1");
        await factory.Until(run.Id, r => r.Blocks.Any(b => b.Status == BlockStatus.Waiting), "the run waits");
        string Snapshot()
        {
            using var db = factory.Core.Store.Open();
            return db.Runs.Single(r => r.Id == run.Id).Definition;
        }
        var snapshot = Snapshot();
        var file = Legacy(factory);
        var bytes = File.ReadAllBytes(file);
        Assert.Equal([2, 3], WorkflowFormatsPolicy.Describe().Migratable);
        Assert.Equal([0, 1, 2, 3], Example.Sources);
        var missing = new WorkflowMigrations(new MigrationStep(0, "incomplete", _ => { }));
        Assert.Empty(missing.Sources);
        Assert.Equal("unsupported", missing.Run(factory.Project, factory.Core.Home, null, "hold")[0].Status);
        Assert.Equal("unsupported", WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "hold")[0].Status);
        var preview = Run(factory);
        Assert.Equal("preview", preview.Status);
        Assert.Equal(4, preview.Steps.Length);
        Assert.Contains("+ \"displayName\": \"Decision\"", preview.Diff);
        Assert.NotNull(preview.Confirmation);
        Assert.Equal(preview.Confirmation, Run(factory).Confirmation);
        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.False(Directory.Exists(Path.Combine(factory.Core.Home, "backups")));
        Assert.Throws<WorkflowException>(() => Example.Run(factory.Project, factory.Core.Home, null, null, preview.Confirmation, 4));
        Assert.Throws<WorkflowException>(() => Example.Run(factory.Project, factory.Core.Home, null, "hold", preview.Confirmation, 2));
        var changed = new WorkflowMigrations(new MigrationStep(0, "other", _ => { }), new MigrationStep(1, "other", _ => { }),
            new MigrationStep(2, "other", _ => { }), new MigrationStep(3, "other", _ => { }));
        Assert.Equal("conflict", changed.Run(factory.Project, factory.Core.Home, null, "hold", preview.Confirmation, 4)[0].Status);
        var applied = Run(factory, preview);
        Assert.Equal("applied", applied.Status);
        Assert.Equal(preview.Diff, applied.Diff);
        Assert.Equal(bytes, File.ReadAllBytes(applied.Backup!));
        Assert.Equal("Decision", factory.Load("hold").DisplayName);
        var result = File.ReadAllBytes(file);
        Assert.True(JsonNode.Parse(result)!["extra"]!["unknown"]!.GetValue<bool>());
        Assert.Equal("current", Run(factory).Status);
        Assert.Equal(result, File.ReadAllBytes(file));
        Assert.Equal(snapshot, Snapshot());
        Assert.False(File.Exists(Path.Combine(WorkflowFiles.Root(factory.Project), "modules.d.ts")));
    }

    // The first step on the way to format 4. A block that might run n times was sent back n - 1 times at most; three rounds were
    // the default, as two returns are now, so neither is written.
    [Theory]
    [InlineData(null, null)]
    [InlineData(3, null)]
    [InlineData(4, 3)]
    [InlineData(1, 1)]
    [InlineData(0, 0)]
    public async Task Migration_through_format_3_carries_the_limit_of_each_way_back(int? rounds, int? returns)
    {
        await using var factory = new TestFactory();
        object settings = rounds == null ? new { version = 2, displayName = "Loop" } : new { version = 2, maxRounds = rounds, displayName = "Loop" };
        factory.Workflow("loop", settings, [Wait("hold", "go", "again")], ["start.next -> hold", "hold.go -> end", "hold.again -> hold"]);
        var file = Path.Combine(WorkflowFiles.FolderOf(factory.Project, "loop"), "workflow.json");
        List<string> Fields() => JsonNode.Parse(File.ReadAllText(file))!.AsObject().Select(p => p.Key).ToList();
        var stood = Fields().IndexOf("maxRounds");

        var preview = Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "loop"));
        Assert.Equal(("preview", 2, 4), (preview.Status, preview.Source, preview.Target));
        Assert.Collection(preview.Steps, step => Assert.Contains("2 -> 3: maxRounds", step), step => Assert.Contains("3 -> 4: Subflows", step));
        Assert.Equal(rounds != null, preview.Diff.Contains($"- \"maxRounds\": {rounds}"));
        Assert.Equal(returns != null, preview.Diff.Contains($"+ \"maxReturns\": {returns}"));
        Assert.Equal("applied", Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "loop", preview.Confirmation, 4)).Status);

        var written = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.Equal(4, written["version"]!.GetValue<int>());
        Assert.False(written.ContainsKey("maxRounds"));
        Assert.Equal(returns, written["maxReturns"]?.GetValue<int>());
        // The limit stands where the old one stood, and the workflow starts as before.
        if (returns != null) Assert.Equal(stood, Fields().IndexOf("maxReturns"));
        var loaded = factory.Load("loop");
        Assert.Equal((returns, null, "Loop"), (loaded.MaxReturns, loaded.MaxRounds, loaded.DisplayName));
        Assert.Equal("current", Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "loop")).Status);
    }

    [Fact]
    public async Task A_limit_of_the_other_format_is_a_fault_of_the_workflow()
    {
        await using var factory = new TestFactory();
        string Fault(string name, object settings, string back)
        {
            factory.Workflow(name, settings, [Wait("hold", "go", "again")], ["start.next -> hold", "hold.go -> end", back]);
            return Assert.Single(Assert.Throws<WorkflowException>(() => factory.Load(name)).Errors).En;
        }
        Assert.StartsWith("maxRounds is of format 2.", Fault("rounds", new { maxRounds = 2 }, "hold.again -> hold"));
        Assert.StartsWith("maxReturns is of format 3.", Fault("returns", new { version = 2, maxReturns = 2 }, "hold.again -> hold"));
        Assert.StartsWith("maxReturns is of format 3.", Fault("line", new { version = 2 }, "hold.again -> hold max=2"));
    }

    [Fact]
    public async Task Stale_preview_backup_failure_and_a_last_minute_edit_leave_the_file_alone()
    {
        await using var factory = new TestFactory();
        var file = Legacy(factory);
        var preview = Run(factory);
        var before = File.ReadAllBytes(file);
        File.AppendAllText(file, " ");
        var changed = File.ReadAllBytes(file);
        Assert.Equal("conflict", Run(factory, preview).Status);
        Assert.Throws<IOException>(() => WorkflowMigrations.Replace(file, factory.Core.Home, before, []));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
        var blocked = Path.Combine(factory.Core.Home, "not-a-folder");
        File.WriteAllText(blocked, "blocked");
        Assert.ThrowsAny<IOException>(() => WorkflowMigrations.Replace(file, blocked, changed, []));
        Assert.Equal(changed, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Failure_to_create_the_temporary_file_does_not_truncate_the_original()
    {
        await using var factory = new TestFactory();
        // The original fits the filesystem component limit; the sibling with a unique suffix does not.
        var file = Path.Combine(factory.Project, new string('w', 240));
        byte[] bytes = [1, 2, 3];
        File.WriteAllBytes(file, bytes);
        Assert.ThrowsAny<IOException>(() => WorkflowMigrations.Replace(file, factory.Core.Home, bytes, [4]));
        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.Equal([file], Directory.GetFiles(factory.Project));
    }

    [Fact]
    public async Task Malformed_target_is_rejected_before_resolution()
    {
        await using var factory = new TestFactory();
        var file = Legacy(factory);
        var original = File.ReadAllBytes(file);
        var invalid = new WorkflowMigrations(new MigrationStep(0, "no change", _ => { }), new MigrationStep(1, "no change", _ => { }),
            new MigrationStep(2, "invalid", json => json["blocks"] = JsonNode.Parse("[null]")), new MigrationStep(3, "no change", _ => { }));
        var preview = invalid.Run(factory.Project, factory.Core.Home, null, "hold")[0];
        Assert.Equal("invalid", preview.Status);
        Assert.Null(preview.Confirmation);
        Assert.Equal(original, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task Invalid_subflows_and_missing_scripts_are_reported_without_creating_files()
    {
        await using var factory = new TestFactory();
        var file = Legacy(factory);
        var original = File.ReadAllBytes(file);
        var invalid = new WorkflowMigrations(new MigrationStep(0, "no change", _ => { }), new MigrationStep(1, "no change", _ => { }),
            new MigrationStep(2, "invalid", json => json["blocks"] = JsonNode.Parse("""
                [{"id":"hold","type":"flow","flow":"absent","ports":["go"]},{"id":"code","type":"script","file":"code.ts"}]
                """)), new MigrationStep(3, "no change", _ => { }));
        var preview = invalid.Run(factory.Project, factory.Core.Home, null, "hold")[0];
        Assert.Equal("invalid", preview.Status);
        Assert.Contains(preview.Errors, s => s.Contains("absent"));
        Assert.Null(preview.Confirmation);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(file)!, "code.ts")));
        Assert.Equal(original, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task All_means_local_only_and_one_bad_file_does_not_hide_the_others()
    {
        await using var factory = new TestFactory();
        var file = Legacy(factory);
        var shared = Path.Combine(factory.Core.SharedWorkflowsRoot, "hold");
        Directory.CreateDirectory(shared);
        File.Copy(file, Path.Combine(shared, "workflow.json"));
        factory.Workflow("other", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        File.WriteAllText(file, "{");
        var batch = Example.Run(factory.Project, factory.Core.Home, null, null);
        Assert.Equal(["error", "current"], batch.Select(x => x.Status));
        Assert.Equal("preview", Example.Run(factory.Project, factory.Core.Home, null, "shared/hold")[0].Status);
        Assert.Equal(0, WorkflowFormatsPolicy.Describe(factory.Project, "shared/hold", factory.Core.SharedWorkflowsRoot).Workflow!.Version);
    }

    [Fact]
    public async Task A_parent_requires_migrated_children_and_a_fresh_preview_of_the_resolved_graph()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", new { version = 3 }, [new { id = "check", type = "command", command = "echo old" }, new { id = "done", type = "exit" }],
            ["start.next -> check", "check.pass -> done"]);
        factory.Workflow("caller", new { version = 2, maxRounds = 4 },
            [new { id = "verify", type = "flow", flow = "child", ports = new[] { "done" } }],
            ["start.next -> verify", "verify.done -> end"]);
        var caller = FileFor("caller");
        var original = File.ReadAllBytes(caller);
        Assert.Contains(Migrate("caller").Errors, e => e.Contains("migrate 'child' to format 4 first"));
        Assert.Equal(original, File.ReadAllBytes(caller));
        Assert.False(Directory.Exists(Path.Combine(factory.Core.Home, "backups")));

        var child = Migrate("child");
        Assert.Equal(("preview", 3, 4), (child.Status, child.Source, child.Target));
        Assert.Equal("applied", Migrate("child", child).Status);
        var first = Migrate("caller");
        Assert.Equal("preview", first.Status);
        Assert.Equal(2, first.Steps.Length);
        var childFile = FileFor("child");
        File.WriteAllText(childFile, File.ReadAllText(childFile).Replace("echo old", "echo new"));
        Assert.Equal("conflict", Migrate("caller", first).Status);
        Assert.Equal(original, File.ReadAllBytes(caller));
        var fresh = Migrate("caller");
        Assert.NotEqual(first.Confirmation, fresh.Confirmation);
        var applied = Migrate("caller", fresh);
        Assert.Equal("applied", applied.Status);
        Assert.Equal(original, File.ReadAllBytes(applied.Backup!));
        Assert.Equal("echo new", factory.Load("caller").ResolvedFlows!["verify"].Definition.Block("check").Command);
        Assert.True(WorkflowFormatsPolicy.Describe(factory.Project, "caller").Workflow!.CanExecute);
        var started = await factory.Start("caller");
        var completed = await factory.Until(started.Id, r => r.Status == RunStatus.Finished, "the migrated caller runs normally");
        Assert.Equal("done", completed.Blocks.Single(b => b.Block == "verify").Port);

        string FileFor(string name) => Path.Combine(WorkflowFiles.FolderOf(factory.Project, name), "workflow.json");
        MigrationResult Migrate(string name, MigrationResult? preview = null) =>
            Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, name, preview?.Confirmation, preview?.Target));
    }

    [Fact]
    public async Task A_caller_draft_has_the_same_diff_before_and_after_a_required_child_migration()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", new { version = 3 },
            [new { id = "check", type = "command", command = "echo old" }, new { id = "done", type = "exit" }],
            ["start.next -> check", "check.pass -> done"]);
        factory.Workflow("caller", new { version = 3 },
            [new { id = "call", type = "flow", flow = "child", ports = new[] { "done" } }],
            ["start.next -> call", "call.done -> end"]);
        var file = Path.Combine(WorkflowFiles.FolderOf(factory.Project, "caller"), "workflow.json");
        var original = File.ReadAllBytes(file);
        var draft = JsonNode.Parse(original)!;
        draft["version"] = 4;
        draft["blocks"]![0]!["arguments"] = new JsonObject();
        var text = draft.ToJsonString();

        var blocked = Migrate("caller", text);
        Assert.Equal("invalid", blocked.Status);
        Assert.Contains("migrate 'child' to format 4 first", Assert.Single(blocked.Errors));
        Assert.Null(blocked.Confirmation);
        Assert.NotEmpty(blocked.Diff);
        Assert.Equal("invalid", Migrate("caller", text, "not-a-preview-token").Status);
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.False(Directory.Exists(Path.Combine(factory.Core.Home, "backups")));

        var child = Migrate("child");
        Assert.Empty(child.Errors);
        Assert.Equal("preview", child.Status);
        Assert.NotNull(child.Confirmation);
        Assert.Equal("applied", Migrate("child", confirmation: child.Confirmation).Status);
        var ready = Migrate("caller", text);
        Assert.Empty(ready.Errors);
        Assert.Equal("preview", ready.Status);
        Assert.Equal(blocked.Diff, ready.Diff);
        Assert.Equal(blocked.Hash, ready.Hash);
        Assert.NotNull(ready.Confirmation);
        var applied = Migrate("caller", text, ready.Confirmation);
        Assert.Equal("applied", applied.Status);
        Assert.Equal(original, File.ReadAllBytes(applied.Backup!));
        Assert.Equal(text, File.ReadAllText(file));
        Assert.Equal("child", factory.Load("caller").ResolvedFlows!["call"].Source);

        MigrationResult Migrate(string name, string? draftText = null, string? confirmation = null) =>
            Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, name,
                confirmation, confirmation == null ? null : 4, draftText));
    }

    [Fact]
    public async Task A_preview_names_unmappable_placeholders_and_scripts_and_writes_nothing()
    {
        await using var factory = new TestFactory();
        factory.Workflow("child", [Command("check", "echo result"), new { id = "done", type = "exit" }], ["start.next -> check", "check.pass -> done"]);
        factory.Workflow("caller", new { version = 3 },
            [new { id = "verify", type = "flow", flow = "child", ports = new[] { "done" } }, new { id = "collect", type = "script", file = "collect.ts" },
                new { id = "send", type = "comment", body = "{verify.check.stdout} {report}" }],
            ["start.next -> verify", "verify.done -> collect", "collect.next -> send", "send.next -> end"],
            ("collect.ts", "import * as run from 'run'; export const result = {port: 'next', output: run.Outputs};"));
        var file = Path.Combine(WorkflowFiles.FolderOf(factory.Project, "caller"), "workflow.json");
        var before = File.ReadAllBytes(file);
        var inspect = WorkflowFormatsPolicy.Describe(factory.Project, "caller").Workflow!;
        Assert.False(inspect.CanExecute);
        Assert.Equal("migration-required", inspect.Reason);
        var preview = Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "caller"));
        Assert.Equal("invalid", preview.Status);
        Assert.Null(preview.Confirmation);
        Assert.Contains(preview.Errors, s => s.Contains("send: 'verify.check.stdout'") && s.Contains("explicit return"));
        Assert.Contains(preview.Errors, s => s.Contains("collect: a script"));
        Assert.Contains(preview.Errors, s => s.Contains("send: '{report}'"));
        var refused = Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "caller", "invalid-confirmation", 4));
        Assert.Equal("invalid", refused.Status);

        var draft = JsonNode.Parse(before)!;
        draft["version"] = 4;
        draft["blocks"]![0]!["arguments"] = new JsonObject();
        var manual = Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "caller", draft: draft.ToJsonString()));
        Assert.Equal("invalid", manual.Status);
        Assert.Null(manual.Confirmation);
        Assert.Contains(manual.Errors, s => s.Contains("send: {verify.check.stdout} is not a public return"));
        var reviews = manual.Errors.Where(s => s.Contains("--reviewed ")).Select(s => s.Split("--reviewed ")[1].TrimEnd('.')).ToArray();
        Assert.Equal(2, reviews.Length);
        var stillInvalid = Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "caller",
            draft: draft.ToJsonString(), reviewed: reviews));
        Assert.Equal("invalid", stillInvalid.Status);
        Assert.Null(stillInvalid.Confirmation);
        Assert.Contains(stillInvalid.Errors, s => s.Contains("send: {verify.check.stdout} is not a public return"));
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.False(Directory.Exists(Path.Combine(factory.Core.Home, "backups")));
    }

    [Fact]
    public async Task A_draft_requires_explicit_mappings_and_consent_covers_its_exact_text_scripts_and_presets()
    {
        await using var factory = new TestFactory();
        var presets = Directory.CreateDirectory(Path.Combine(factory.Project, ".alta", "factory", "agents")).FullName;
        var preset = Path.Combine(presets, "review.md");
        File.WriteAllText(preset, "Review the public result.");
        factory.Workflow("child", [new { id = "done", type = "exit" }], ["start.next -> done"]);
        factory.Workflow("caller", new { version = 3 },
            [new { id = "call", type = "flow", flow = "child", ports = new[] { "done" } },
                new { id = "collect", type = "script", file = "collect.ts" }, new { id = "review", use = "review" }],
            ["start.next -> call", "call.done -> collect", "collect.next -> review", "review.next -> end"],
            ("collect.ts", """import * as run from 'run'; export const result = {port: 'next', output: run.Outputs["call.check"]};"""));
        var folder = WorkflowFiles.FolderOf(factory.Project, "caller");
        var file = Path.Combine(folder, "workflow.json");
        var script = Path.Combine(folder, "collect.ts");
        var original = File.ReadAllBytes(file);
        var draft = JsonNode.Parse(original)!;
        draft["version"] = 4;
        MigrationResult Preview(string text, string? confirmation = null, params string[] reviewed) =>
            Assert.Single(WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "caller", confirmation,
                confirmation == null ? null : 4, text, reviewed));
        var unresolved = Preview(draft.ToJsonString());
        Assert.Equal("invalid", unresolved.Status);
        Assert.Contains(unresolved.Errors, e => e.Contains("call: give an explicit arguments map"));
        Assert.Contains(unresolved.Errors, e => e.Contains("review: give explicit reads"));
        Assert.Null(unresolved.Confirmation);
        draft["blocks"]![0]!["arguments"] = new JsonObject();
        draft["blocks"]![2]!["reads"] = new JsonArray("call", "collect");
        var text = draft.ToJsonString();

        var duplicate = Preview(text.Replace("\"version\":4", "\"version\":4,\"version\":4"));
        Assert.Equal("invalid", duplicate.Status);
        Assert.Null(duplicate.Confirmation);
        var outstanding = Preview(text);
        Assert.Equal("invalid", outstanding.Status);
        Assert.Null(outstanding.Confirmation);
        var oldReviewId = ScriptReview(outstanding);
        File.WriteAllText(script, """import * as run from 'run'; export const result = {port: 'next', output: run.Outputs["call"]};""");
        Assert.Equal("invalid", Preview(text, null, oldReviewId).Status);
        outstanding = Preview(text);
        var reviewId = ScriptReview(outstanding);
        Assert.Equal("invalid", Preview(text, null, "script:wrong").Status);
        Assert.Equal("invalid", Preview(text, null, reviewId, reviewId).Status);
        var preview = Preview(text, null, reviewId);
        Assert.Equal("preview", preview.Status);
        Assert.Equal("invalid", Preview(text + "\n", preview.Confirmation!, reviewId).Status);
        File.AppendAllText(preset, "\nReview it again.");
        Assert.Equal("invalid", Preview(text, preview.Confirmation!, reviewId).Status);
        var newReview = ScriptReview(Preview(text));
        Assert.Equal("conflict", Preview(text, preview.Confirmation!, newReview).Status);
        var withPresetChange = Preview(text, null, newReview);
        File.AppendAllText(script, "\n// changed since preview");
        Assert.Equal("invalid", Preview(text, withPresetChange.Confirmation!, newReview).Status);
        var withScriptChange = Preview(text, null, ScriptReview(Preview(text)));
        Assert.Equal("preview", withScriptChange.Status);
        Assert.NotEqual(withPresetChange.Confirmation, withScriptChange.Confirmation);
        Assert.Equal(original, File.ReadAllBytes(file));
        Assert.False(Directory.Exists(Path.Combine(factory.Core.Home, "backups")));

        static string ScriptReview(MigrationResult result) =>
            Assert.Single(result.Errors, e => e.Contains("--reviewed script:collect@")).Split("--reviewed ")[1].TrimEnd('.');
    }
}
