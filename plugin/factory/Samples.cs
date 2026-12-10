using System.Text.Json;
using Factory.Contracts;

// The samples that come with the plugin: agent presets and workflows to start from, and an automation that starts
// issue-triage, which changes no file, when an issue gets a label. Installed, they are copies of the user's own: what exists is kept as it is.
// Shared puts them in the folder of the Factory (FACTORY_HOME) for every project; a project in its .alta/factory.
public sealed partial class FactoryPlugin
{
    // kind: preset, workflow or automation; state: new or exists.
    internal sealed record SampleItem(string Kind, string Name, string State, string? Note = null);

    internal sealed record SampleList(SampleItem[] Items, string Target);

    internal sealed record SampleOutcome(SampleItem[] Installed, SampleItem[] Kept, string Target, string? Automation);

    internal const string SampleFlow = "issue-triage";
    internal const string SampleLabel = "factory";

    private string SamplesRoot => Path.Combine(Context?.PackageDirectory ?? AppContext.BaseDirectory, "samples");

    private static (string Agents, string Workflows, string Shown) TargetOf(string? projectDirectory) => projectDirectory == null
        ? (Path.Combine(Home, "agents"), Path.Combine(Home, "workflows"), Home)
        : (Path.Combine(projectDirectory, ".alta", "factory", "agents"), Path.Combine(projectDirectory, ".alta", "factory", "workflows"), Path.Combine(projectDirectory, ".alta", "factory"));

    // The workflow the automation starts, as its script gets it: the shared one when the samples go to every project.
    // The name of an automation says it the same way, since the canvas finds the automations of a workflow by it.
    private static string SampleWorkflow(string? projectDirectory) => projectDirectory == null ? "shared/" + SampleFlow : SampleFlow;
    private static string AutomationName(string? projectDirectory, string label) => $"Factory: {SampleWorkflow(projectDirectory)} on the label {label}";

    // The samples and whether each is already there. automationProject: the project the automation would run in.
    internal async Task<SampleList> ListSamples(string? projectDirectory, string? automationProject, string label, CancellationToken token)
    {
        var (agents, workflows, shown) = TargetOf(projectDirectory);
        var items = new List<SampleItem>();
        foreach (var preset in Directory.GetFiles(Path.Combine(SamplesRoot, "agents"), "*.md").Order())
        {
            var name = Path.GetFileNameWithoutExtension(preset);
            items.Add(new("preset", name, File.Exists(Path.Combine(agents, name + ".md")) ? "exists" : "new"));
        }
        foreach (var flow in Directory.GetDirectories(Path.Combine(SamplesRoot, "workflows")).Order())
        {
            var name = Path.GetFileName(flow);
            var definition = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(flow, "workflow.json")));
            var subflow = definition.TryGetProperty("blocks", out var blocks) && blocks.EnumerateArray().Any(b => Field(b, "type") == "exit");
            items.Add(new("workflow", name, Directory.Exists(Path.Combine(workflows, name)) ? "exists" : "new", subflow ? "subflow" : null));
        }
        if (automationProject != null)
            items.Add(new("automation", AutomationName(projectDirectory, label), await AutomationExists(automationProject, AutomationName(projectDirectory, label), token) ? "exists" : "new"));
        return new SampleList([.. items], shown);
    }

    // kinds: preset, workflow, automation; names: when given, only these samples of them, as "kind/name". The automation
    // is made off: only the user switches an automation on.
    internal async Task<SampleOutcome> InstallSamples(string? projectDirectory, string[] kinds, string? automationProject, string label, CancellationToken token,
        IReadOnlyCollection<string>? names = null)
    {
        var listed = await ListSamples(projectDirectory, kinds.Contains("automation") ? automationProject : null, label, token);
        var (agents, workflows, shown) = TargetOf(projectDirectory);
        var installed = new List<SampleItem>();
        var kept = new List<SampleItem>();
        string? automation = null;
        foreach (var item in listed.Items.Where(i => kinds.Contains(i.Kind) && (names == null || names.Contains(i.Kind + "/" + i.Name))))
        {
            if (item.State == "exists") { kept.Add(item); continue; }
            switch (item.Kind)
            {
                case "preset":
                    Directory.CreateDirectory(agents);
                    File.Copy(Path.Combine(SamplesRoot, "agents", item.Name + ".md"), Path.Combine(agents, item.Name + ".md"));
                    break;
                case "workflow":
                    CopyFolder(Path.Combine(SamplesRoot, "workflows", item.Name), Path.Combine(workflows, item.Name));
                    break;
                case "automation":
                    var workflow = SampleWorkflow(projectDirectory);
                    var created = await Alta(automationProject!, "alta.automation.created", ["automation", "create", "--name", item.Name, "--project", automationProject!,
                        "--trigger", "issue@labeled:" + label, "--script", "factory/start", "--script-args", JsonSerializer.Serialize(new { workflow }),
                        "--script-mode", "direct", "--disabled"], null, token);
                    automation = created.Select(row => Field(row, "id")).FirstOrDefault() ?? item.Name;
                    break;
            }
            installed.Add(item with { State = "installed" });
        }
        return new SampleOutcome([.. installed], [.. kept], shown, automation);
    }

    private async Task<bool> AutomationExists(string project, string name, CancellationToken token) =>
        (await Alta(project, "alta.automation", ["automation", "list"], null, token)).Any(row => Field(row, "name") == name);

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var folder in Directory.GetDirectories(from)) CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
    }
}
