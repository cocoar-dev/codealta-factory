using System.Text;
using System.Text.Json.Nodes;
using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public class WorkflowMigrationTests
{
    // These are invented formats only; no such path is registered in the product.
    private static readonly WorkflowMigrations Example = new(
        new MigrationStep(0, "Rename title", json =>
        {
            json["displayName"] = json["title"]?.DeepClone();
            json.Remove("title");
        }),
        new MigrationStep(1, "Add context", json => json["context"] = "Review"));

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
        Assert.Empty(WorkflowFormatsPolicy.Describe().Migratable);
        Assert.Equal([0, 1], Example.Sources);
        var missing = new WorkflowMigrations(new MigrationStep(0, "incomplete", _ => { }));
        Assert.Empty(missing.Sources);
        Assert.Equal("unsupported", missing.Run(factory.Project, factory.Core.Home, null, "hold")[0].Status);
        Assert.Equal("unsupported", WorkflowMigrations.Production.Run(factory.Project, factory.Core.Home, null, "hold")[0].Status);
        var preview = Run(factory);
        Assert.Equal("preview", preview.Status);
        Assert.Equal(2, preview.Steps.Length);
        Assert.Contains("+ \"displayName\": \"Decision\"", preview.Diff);
        Assert.NotNull(preview.Confirmation);
        Assert.Equal(preview.Confirmation, Run(factory).Confirmation);
        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.False(Directory.Exists(Path.Combine(factory.Core.Home, "backups")));
        Assert.Throws<WorkflowException>(() => Example.Run(factory.Project, factory.Core.Home, null, null, preview.Confirmation, 2));
        Assert.Throws<WorkflowException>(() => Example.Run(factory.Project, factory.Core.Home, null, "hold", preview.Confirmation, 1));
        var changed = new WorkflowMigrations(new MigrationStep(0, "other", _ => { }), new MigrationStep(1, "other", _ => { }));
        Assert.Equal("conflict", changed.Run(factory.Project, factory.Core.Home, null, "hold", preview.Confirmation, 2)[0].Status);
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
        var invalid = new WorkflowMigrations(new MigrationStep(0, "no change", _ => { }),
            new MigrationStep(1, "invalid", json => json["blocks"] = JsonNode.Parse("[null]")));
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
        var invalid = new WorkflowMigrations(new MigrationStep(0, "no change", _ => { }),
            new MigrationStep(1, "invalid", json => json["blocks"] = JsonNode.Parse("""
                [{"id":"hold","type":"flow","flow":"absent","ports":["go"]},{"id":"code","type":"script","file":"code.ts"}]
                """)));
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
}
