using System.Text.Json;
using Factory.Contracts;
using Factory.Service;

namespace Factory.Tests;

// Validates every example workflow, its agent presets and the example trigger map so examples never drift from the engine.
public class ExampleWorkflowTests
{
    private static string ExamplesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "examples"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "examples");
    }

    // A project with the examples as the docs say to copy them: the workflows to .alta/factory/workflows and the
    // presets of examples/agents to .alta/factory/agents. Its shared root is empty, so only the project counts.
    private sealed class ExampleProject : IDisposable
    {
        public readonly string Directory = Path.Combine(Path.GetTempPath(), "factory-examples-" + Guid.NewGuid().ToString("N"));
        public string Workflows => Path.Combine(Directory, ".alta", "factory", "workflows");
        public string Shared => Path.Combine(Directory, "shared", "workflows");

        public ExampleProject()
        {
            var examples = ExamplesRoot();
            foreach (var dir in System.IO.Directory.GetDirectories(examples))
            {
                var name = Path.GetFileName(dir);
                var dest = name == "agents" ? Path.Combine(Directory, ".alta", "factory", "agents")
                    : File.Exists(Path.Combine(dir, "workflow.json")) ? Path.Combine(Workflows, name) : null;
                if (dest == null) continue;
                System.IO.Directory.CreateDirectory(dest);
                foreach (var file in System.IO.Directory.GetFiles(dir)) File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
            }
        }

        public void Dispose()
        {
            try { System.IO.Directory.Delete(Directory, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Every_example_workflow_loads_without_errors_and_its_presets_are_resolved()
    {
        using var project = new ExampleProject();
        var folders = Directory.GetDirectories(project.Workflows).Order().ToArray();
        Assert.NotEmpty(folders);
        foreach (var folder in folders)
        {
            var (_, errors, _, _) = WorkflowFiles.Read(folder, null, project.Shared, project.Workflows);
            Assert.True(errors.Length == 0, $"{Path.GetFileName(folder)} has errors: {string.Join("; ", errors.Select(e => e.En))}");
            var expanded = WorkflowFiles.Load(folder, null, project.Shared, project.Workflows);
            Assert.NotEmpty(expanded.Blocks);
            Assert.All(expanded.Blocks.Where(b => b.Use != null), b => Assert.False(string.IsNullOrWhiteSpace(b.UseVersion), $"{b.Id} has no preset version"));
        }
        // Every example preset is used by an example, and each reads without fault.
        var presets = Presets.List(Presets.ForProject(project.Directory, project.Shared));
        Assert.Equal(["implement", "plan", "publish", "review", "summarize", "triage"], presets.Select(p => p.Name).Order());
        var used = folders.SelectMany(folder => WorkflowFiles.Load(folder, null, project.Shared, project.Workflows).Blocks).Select(b => b.Use).OfType<string>().ToHashSet();
        Assert.Equal(presets.Select(p => p.Name).Order(), used.Order());
    }

    [Fact]
    public void Example_triggers_json_is_valid_against_the_example_workflows()
    {
        using var project = new ExampleProject();
        var examples = ExamplesRoot();
        var json = File.ReadAllText(Path.Combine(examples, "triggers.json"));
        var config = JsonSerializer.Deserialize<TriggerConfig>(json, WorkflowDefinition.Json)!;
        var errors = TriggerFiles.Validate(project.Directory, config, project.Shared);
        Assert.True(errors.Length == 0, string.Join("; ", errors.Select(e => e.En)));
    }
}
