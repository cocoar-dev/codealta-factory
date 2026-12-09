using System.Text.Json;
using Factory.Contracts;
using Factory.Service;

namespace Factory.Tests;

// Validates every example workflow and the example trigger map so examples never drift from the engine.
public class ExampleWorkflowTests
{
    private static string ExamplesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "examples"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "examples");
    }

    [Fact]
    public void Every_example_workflow_loads_without_errors()
    {
        var examples = ExamplesRoot();
        var folders = Directory.GetDirectories(examples).Where(d => File.Exists(Path.Combine(d, "workflow.json"))).Order().ToArray();
        Assert.NotEmpty(folders);
        foreach (var folder in folders)
        {
            var (_, errors, _, _) = WorkflowFiles.Read(folder, null, examples, examples);
            Assert.True(errors.Length == 0, $"{Path.GetFileName(folder)} has errors: {string.Join("; ", errors.Select(e => e.En))}");
            var expanded = WorkflowFiles.Load(folder, null, examples, examples);
            Assert.NotEmpty(expanded.Blocks);
        }
    }

    [Fact]
    public void Example_triggers_json_is_valid_against_the_example_workflows()
    {
        var examples = ExamplesRoot();
        var temp = Path.Combine(Path.GetTempPath(), "factory-examples-" + Guid.NewGuid().ToString("N"));
        try
        {
            var workflows = Path.Combine(temp, ".alta", "factory", "workflows");
            foreach (var dir in Directory.GetDirectories(examples).Where(d => File.Exists(Path.Combine(d, "workflow.json"))))
            {
                var dest = Path.Combine(workflows, Path.GetFileName(dir));
                Directory.CreateDirectory(dest);
                foreach (var file in Directory.GetFiles(dir))
                    File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
            }
            var json = File.ReadAllText(Path.Combine(examples, "triggers.json"));
            var config = JsonSerializer.Deserialize<TriggerConfig>(json, WorkflowDefinition.Json)!;
            var errors = TriggerFiles.Validate(temp, config, examples);
            Assert.True(errors.Length == 0, string.Join("; ", errors.Select(e => e.En)));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch (IOException) { }
        }
    }
}
