using System.Security.Cryptography;
using System.Text;
using Factory.Contracts;

namespace Factory.Service;

// An agent preset: a special agent block kept once, as .alta/factory/agents/<name>.md in a project or as
// <FACTORY_HOME>/agents/<name>.md shared on this computer, and used in workflows with "use". Its front matter has
// simple "key: value" lines (lists separated by commas); the text after it is the task of the agent.
public sealed record AgentPreset(string Name, string Origin, string Path, string Version, string Prompt,
    string? DisplayName = null, string? Description = null, string[]? Ports = null, string[]? Outputs = null, string? Profile = null,
    string? ModelProfile = null, string? Model = null, string? Tier = null, string? Reasoning = null, bool? Report = null, bool? SubSessions = null,
    string? Source = null);

// Where the presets of a workflow are looked for: the project first (Local, null for none), then Shared.
public sealed record PresetRoots(string? Local, string Shared);

public static class Presets
{
    private static Message M(string de, string en) => new(de, en);

    private static readonly string[] Keys =
        ["displayName", "description", "ports", "outputs", "profile", "modelProfile", "model", "tier", "reasoning", "report", "subSessions", "source"];

    // The presets of a workflow in folder: those of its project, then the shared ones. A workflow of a project finds
    // the presets of that project beside its workflows; a shared workflow those of the project that uses it
    // (localWorkflowsRoot), when one does.
    public static PresetRoots Roots(string folder, string? localWorkflowsRoot = null, string? sharedWorkflowsRoot = null)
    {
        var shared = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(
            System.IO.Path.GetFullPath(sharedWorkflowsRoot ?? WorkflowFiles.DefaultSharedRoot())))!, "agents");
        var root = localWorkflowsRoot ?? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(folder));
        var inProject = root != null && System.IO.Path.GetFileName(root) == "workflows"
            && System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(root)) == "factory"
            && System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(root))) == ".alta";
        return new PresetRoots(inProject ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(root)!, "agents") : null, shared);
    }

    // The presets a project sees: its own, then the shared ones.
    public static PresetRoots ForProject(string projectDirectory, string? sharedWorkflowsRoot = null) =>
        Roots(WorkflowFiles.Root(projectDirectory), WorkflowFiles.Root(projectDirectory), sharedWorkflowsRoot);

    public static bool IsReference(string use) =>
        use.StartsWith("shared/", StringComparison.Ordinal) ? WorkflowFiles.Name().IsMatch(use["shared/".Length..]) : WorkflowFiles.Name().IsMatch(use);

    // The preset a block uses: "<name>" in the project first, then shared; "shared/<name>" only shared.
    public static (AgentPreset? Preset, Message? Error) Find(string use, PresetRoots roots)
    {
        if (!IsReference(use))
            return (null, M($"'{use}': Eine Vorlage heißt wie ihre Datei, aus Buchstaben, Ziffern, '-' und '_'.", $"'{use}': a preset is named like its file, with letters, digits, '-' and '_'."));
        if (use.StartsWith("shared/", StringComparison.Ordinal)) return Read(use["shared/".Length..], "shared", roots.Shared);
        if (roots.Local != null && File.Exists(System.IO.Path.Combine(roots.Local, use + ".md"))) return Read(use, "project", roots.Local);
        if (File.Exists(System.IO.Path.Combine(roots.Shared, use + ".md"))) return Read(use, "shared", roots.Shared);
        return (null, M($"Die Vorlage '{use}' gibt es nicht (gesucht in {roots.Local ?? "–"} und {roots.Shared}).",
            $"There is no preset '{use}' (looked in {roots.Local ?? "–"} and {roots.Shared})."));
    }

    // Every preset the editor can offer: those of the project, then the shared ones it does not override.
    public static AgentPreset[] List(PresetRoots roots)
    {
        var found = new List<AgentPreset>();
        foreach (var (origin, root) in new[] { ("project", roots.Local), ("shared", roots.Shared) })
        {
            if (root == null || !Directory.Exists(root)) continue;
            foreach (var file in Directory.GetFiles(root, "*.md").Order(StringComparer.OrdinalIgnoreCase))
            {
                var name = System.IO.Path.GetFileNameWithoutExtension(file);
                if (!WorkflowFiles.Name().IsMatch(name) || found.Any(p => p.Name == name)) continue;
                if (Read(name, origin, root).Preset is { } preset) found.Add(preset);
            }
        }
        return found.ToArray();
    }

    public static (AgentPreset? Preset, Message? Error) Read(string name, string origin, string root)
    {
        var file = System.IO.Path.Combine(root, name + ".md");
        if (!File.Exists(file)) return (null, M($"Die Vorlage {file} gibt es nicht.", $"There is no preset {file}."));
        try { WorkflowFiles.NotLinked(file, 2); }
        catch (WorkflowException linked) { return (null, linked.Errors[0]); }
        var content = File.ReadAllBytes(file);
        var version = Convert.ToHexString(SHA256.HashData(content))[..12].ToLowerInvariant();
        // An editor of Windows may write a byte order mark first, before the front matter.
        var lines = Encoding.UTF8.GetString(content).TrimStart('\uFEFF').Replace("\r\n", "\n").Split('\n');
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var body = 0;
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            var end = Array.FindIndex(lines, 1, line => line.Trim() == "---");
            if (end < 0) return (null, M($"{file}: Das Front Matter endet nicht mit '---'.", $"{file}: the front matter does not end with '---'."));
            for (var index = 1; index < end; index++)
            {
                var line = lines[index];
                if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#')) continue;
                var colon = line.IndexOf(':');
                var key = colon < 0 ? "" : line[..colon].Trim();
                if (colon < 0 || !Keys.Contains(key))
                    return (null, M($"{file}:{index + 1}: '{line.Trim()}' ist kein bekanntes Feld ({string.Join(", ", Keys)}).",
                        $"{file}:{index + 1}: '{line.Trim()}' is no known field ({string.Join(", ", Keys)})."));
                fields[key] = line[(colon + 1)..].Trim();
            }
            body = end + 1;
        }
        var prompt = string.Join('\n', lines.Skip(body)).Trim();
        if (prompt.Length == 0) return (null, M($"{file}: Der Auftrag fehlt (der Text nach dem Front Matter).", $"{file}: the task is missing (the text after the front matter)."));
        string[]? List(string key) => fields.TryGetValue(key, out var value) ? value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) : null;
        string? Text(string key) => fields.TryGetValue(key, out var value) && value.Length > 0 ? value : null;
        bool? Flag(string key) => fields.TryGetValue(key, out var value) ? bool.TryParse(value, out var flag) ? flag : null : null;
        foreach (var key in new[] { "report", "subSessions" })
            if (fields.TryGetValue(key, out var value) && !bool.TryParse(value, out _))
                return (null, M($"{file}: {key} ist true oder false.", $"{file}: {key} is true or false."));
        return (new AgentPreset(name, origin, file, version, prompt, Text("displayName"), Text("description"), List("ports"), List("outputs"),
            Text("profile"), Text("modelProfile"), Text("model"), Text("tier"), Text("reasoning"), Flag("report"), Flag("subSessions"), Text("source")), null);
    }

    // The workflow with every block that uses a preset made a whole agent block: the task of the preset, then what the
    // block adds; what the block sets itself goes before the preset. The block keeps its "use" and gets the version of
    // the preset, so a run, which keeps the workflow as it started, keeps that version too.
    public static (WorkflowDefinition Definition, Message[] Errors) Resolve(WorkflowDefinition definition, PresetRoots roots)
    {
        if (!definition.Blocks.Any(b => b.Use != null)) return (definition, []);
        var errors = new List<Message>();
        var blocks = definition.Blocks.Select(block =>
        {
            if (block.Use == null) return block;
            if (block.Type is not ("agent" or ""))
            {
                errors.Add(M($"{block.Id}: Nur ein Agent-Baustein nutzt eine Vorlage.", $"{block.Id}: only an agent block uses a preset."));
                return block;
            }
            var (preset, error) = Find(block.Use, roots);
            if (preset == null)
            {
                errors.Add(M($"{block.Id}: {error!.De}", $"{block.Id}: {error!.En}"));
                return block with { Type = "agent" };
            }
            var chooses = new[] { block.ModelProfile, block.Model, block.Tier }.Any(choice => !string.IsNullOrWhiteSpace(choice));
            return block with
            {
                Type = "agent",
                Prompt = PromptOf(preset, block.Prompt),
                Ports = block.Ports ?? preset.Ports,
                Profile = block.Profile ?? preset.Profile,
                ModelProfile = chooses ? block.ModelProfile : preset.ModelProfile,
                Model = chooses ? block.Model : preset.Model,
                Tier = chooses ? block.Tier : preset.Tier,
                Reasoning = block.Reasoning ?? preset.Reasoning,
                Report = block.Report ?? preset.Report,
                SubSessions = block.SubSessions ?? preset.SubSessions,
                Source = block.Source ?? preset.Source,
                // What the block adds to the prompt leaves the fields the preset declares.
                Outputs = preset.Outputs,
                UseVersion = preset.Version
            };
        }).ToArray();
        return (definition with { Blocks = blocks }, errors.ToArray());
    }

    // The fields of its outputs are not named here: the end of the prompt names them once, in the language of the run.
    internal static string PromptOf(AgentPreset preset, string? added)
    {
        var text = new StringBuilder(preset.Prompt);
        if (!string.IsNullOrWhiteSpace(added)) text.Append("\n\nAdditionally for this workflow:\n").Append(added.Trim());
        return text.ToString();
    }
}
