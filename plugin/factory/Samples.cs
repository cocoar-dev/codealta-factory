using System.Text.Json;
using Factory.Contracts;

// The samples that come with the plugin: agent presets and workflows to start from, and an automation that starts
// issue-triage, which changes no file, when an issue gets a label. Installed, they are copies of the user's own: what exists is kept as it is,
// unless the user asks to update a copy that differs from the sample; the copy is backed up first, since whether the user changed it
// cannot be told from the copy.
// Shared puts them in the folder of the Factory (FACTORY_HOME) for every project; a project in its .alta/factory.
public sealed partial class FactoryPlugin
{
    // kind: preset, workflow or automation; state: new, current (as the sample), outdated (differs from the sample),
    // exists (an automation), and after an install installed or updated.
    internal sealed record SampleItem(string Kind, string Name, string State, string? Note = null);

    internal sealed record SampleList(SampleItem[] Items, string Target);

    // Backup: the folder the copies an update replaced were saved to, when it replaced any.
    internal sealed record SampleOutcome(SampleItem[] Installed, SampleItem[] Kept, string Target, string? Automation, string? Backup = null);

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

    // The samples and whether each is already there, as the sample or otherwise. automationProject: the project the
    // automation would run in.
    internal async Task<SampleList> ListSamples(string? projectDirectory, string? automationProject, string label, CancellationToken token)
    {
        var (agents, workflows, shown) = TargetOf(projectDirectory);
        var items = new List<SampleItem>();
        foreach (var preset in Directory.GetFiles(Path.Combine(SamplesRoot, "agents"), "*.md").Order())
        {
            var name = Path.GetFileNameWithoutExtension(preset);
            var copy = Path.Combine(agents, name + ".md");
            items.Add(new("preset", name, !File.Exists(copy) ? "new" : Same(preset, copy) ? "current" : "outdated"));
        }
        foreach (var flow in Directory.GetDirectories(Path.Combine(SamplesRoot, "workflows")).Order())
        {
            var name = Path.GetFileName(flow);
            var definition = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(flow, "workflow.json")));
            var subflow = definition.TryGetProperty("blocks", out var blocks) && blocks.EnumerateArray().Any(b => Field(b, "type") == "exit");
            var copy = Path.Combine(workflows, name);
            items.Add(new("workflow", name, !Directory.Exists(copy) ? "new" : SameFolder(flow, copy) ? "current" : "outdated", subflow ? "subflow" : null));
        }
        if (automationProject != null)
            items.Add(new("automation", AutomationName(projectDirectory, label), await AutomationExists(automationProject, AutomationName(projectDirectory, label), token) ? "exists" : "new"));
        return new SampleList([.. items], shown);
    }

    // kinds: preset, workflow, automation; names: when given, only these samples of them, as "kind/name". The automation
    // is made off: only the user switches an automation on. update: a copy that differs from its sample is replaced by
    // it, after it is backed up to $FACTORY_HOME/backups/<time>/; without it, such a copy is kept.
    internal async Task<SampleOutcome> InstallSamples(string? projectDirectory, string[] kinds, string? automationProject, string label, CancellationToken token,
        IReadOnlyCollection<string>? names = null, bool update = false)
    {
        var listed = await ListSamples(projectDirectory, kinds.Contains("automation") ? automationProject : null, label, token);
        var (agents, workflows, shown) = TargetOf(projectDirectory);
        var installed = new List<SampleItem>();
        var kept = new List<SampleItem>();
        string? automation = null, backup = null;
        foreach (var item in listed.Items.Where(i => kinds.Contains(i.Kind) && (names == null || names.Contains(i.Kind + "/" + i.Name))))
        {
            if (item.State is "exists" or "current" || item.State == "outdated" && !update) { kept.Add(item); continue; }
            if (item.State == "outdated")
            {
                backup ??= Path.Combine(Home, "backups", DateTime.Now.ToString("yyyyMMdd-HHmmss"), projectDirectory == null ? "shared" : Path.GetFileName(projectDirectory));
                if (item.Kind == "preset")
                {
                    Directory.CreateDirectory(Path.Combine(backup, "agents"));
                    File.Copy(Path.Combine(agents, item.Name + ".md"), Path.Combine(backup, "agents", item.Name + ".md"), overwrite: true);
                    File.Copy(Path.Combine(SamplesRoot, "agents", item.Name + ".md"), Path.Combine(agents, item.Name + ".md"), overwrite: true);
                }
                else
                {
                    CopyFolder(Path.Combine(workflows, item.Name), Path.Combine(backup, "workflows", item.Name), overwrite: true);
                    CopyFolder(Path.Combine(SamplesRoot, "workflows", item.Name), Path.Combine(workflows, item.Name), overwrite: true);
                }
                installed.Add(item with { State = "updated" });
                continue;
            }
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
        return new SampleOutcome([.. installed], [.. kept], shown, automation, backup);
    }

    private async Task<bool> AutomationExists(string project, string name, CancellationToken token) =>
        (await Alta(project, "alta.automation", ["automation", "list"], null, token)).Any(row => Field(row, "name") == name);

    private static void CopyFolder(string from, string to, bool overwrite = false)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite);
        foreach (var folder in Directory.GetDirectories(from)) CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)), overwrite);
    }

    private static bool Same(string a, string b) => File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    // A copy of a sample workflow is current when it has every file of the sample as it is; files of its own beside them
    // do not count.
    private static bool SameFolder(string sample, string copy) =>
        Directory.GetFiles(sample, "*", SearchOption.AllDirectories).All(file =>
            File.Exists(Path.Combine(copy, Path.GetRelativePath(sample, file))) && Same(file, Path.Combine(copy, Path.GetRelativePath(sample, file))));
}
