using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Factory.Contracts;

namespace Factory.Service;

public sealed record BlockDefinition
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string? File { get; init; }
    public string? Command { get; init; }
    // The outputs of a script or wait block. A script without this list has the ports its connections name.
    public string[]? Ports { get; init; }
    public string? Join { get; init; }
    // The source of a script block: read from its file when the workflow is loaded, and kept with the run.
    public string? Script { get; init; }
    // An agent block: what to do, the agent prompt of CodeAlta it works with, and its model: the name of a
    // model profile, or directly a model (provider:model) or a tier, each with a reasoning effort.
    public string? Prompt { get; init; }
    public string? Profile { get; init; }
    public string? ModelProfile { get; init; }
    public string? Model { get; init; }
    public string? Tier { get; init; }
    public string? Reasoning { get; init; }
    // The agent is asked for what the completion report of the run says about its work.
    public bool? Report { get; init; }
    public bool? SubSessions { get; init; }
    // A block of type "flow": the workflow of the project it runs as a subflow. Its ports are the exits of that workflow.
    public string? Flow { get; init; }
}

public sealed record ConnectionDefinition(string From, string Port, string To);

// Blocks the editor shows as one container that opens and closes. The service checks a group and runs its blocks as
// if there were none.
public sealed record GroupDefinition
{
    public string Id { get; init; } = "";
    public string? Label { get; init; }
    public string[] Blocks { get; init; } = [];
    public bool? Collapsed { get; init; }
    // A group the service made of a subflow when the run started: the name of the subflow, and its workflow as its file
    // says it, without scripts, for the run view to go into.
    public string? Flow { get; init; }
    public WorkflowDefinition? Definition { get; init; }
}

// Something a caller asked for is not possible; the text says why and is meant for them.
public interface IHasText
{
    Message Text { get; }
}

public sealed class WorkflowException(IReadOnlyList<Message> errors) : Exception(string.Join("\n", errors.Select(e => e.En))), IHasText
{
    public IReadOnlyList<Message> Errors { get; } = errors;
    public Message Text => new(string.Join("\n", Errors.Select(e => e.De)), string.Join("\n", Errors.Select(e => e.En)));
}

public sealed partial record WorkflowDefinition
{
    public const string Start = "start", End = "end";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static readonly JsonSerializerOptions FileJson = new(Json) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public int Version { get; init; }
    public string? DisplayName { get; init; }
    // What every agent of the workflow is told before its own prompt.
    public string? Context { get; init; }
    public string? DefaultModelProfile { get; init; }
    // A run works in a git worktree of its own instead of the folder of the project.
    public bool? Worktree { get; init; }
    // How often a block starts in one run before the run stops there. 0 is no limit.
    public int? MaxRounds { get; init; }
    public BlockDefinition[] Blocks { get; init; } = [];
    public ConnectionDefinition[] Connections { get; init; } = [];
    public GroupDefinition[]? Groups { get; init; }
    // Where the editor draws the blocks. The service does not read it.
    public Dictionary<string, double[]>? Layout { get; init; }

    public BlockDefinition Block(string id) => Blocks.Single(b => b.Id == id);
    public bool Connects(string block, string port) => Connections.Any(c => c.From == block && c.Port == port);

    public const int DefaultMaxRounds = 3;
    public static readonly string[] Tiers = ["quick", "standard", "complex"];
    public static readonly string[] Efforts = ["minimal", "none", "low", "medium", "high", "xhigh", "max"];

    [JsonIgnore]
    public int RoundLimit => MaxRounds ?? DefaultMaxRounds;

    public string[] PortsOf(BlockDefinition block) => block.Type switch
    {
        "command" => ["pass", "fail"],
        "wait" => block.Ports ?? [],
        "agent" => block.Ports ?? ["next"],
        "flow" => block.Ports ?? [],
        "exit" => [],
        _ => block.Ports ?? Connections.Where(c => c.From == block.Id).Select(c => c.Port).Distinct().ToArray()
    };

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\.(ts|js)$")]
    internal static partial Regex ScriptFile();

    private static Message M(string de, string en) => new(de, en);

    // A model as provider:model; the reasoning effort is named on its own.
    public static bool IsModel(string model)
    {
        var colon = model.IndexOf(':');
        return colon > 0 && colon < model.Length - 1 && !model.Contains('@') && !model.Any(char.IsWhiteSpace);
    }

    // modelProfiles: the names this computer has. Without the list, the names are not checked.
    public Message[] Errors(IReadOnlySet<string>? modelProfiles = null)
    {
        var errors = new List<Message>();
        if (Version != 2) errors.Add(M("Formatversion 2 verwenden.", "Use format version 2."));
        if (MaxRounds < 0) errors.Add(M("Das Rundenlimit ist 0 (kein Limit) oder größer.", "The round limit is 0 (no limit) or more."));
        if (DefaultModelProfile is { } standard && modelProfiles?.Contains(standard) == false)
            errors.Add(M($"Das Standard-Modellprofil '{standard}' gibt es auf diesem Rechner nicht.", $"This computer has no model profile '{standard}', the default of the workflow."));
        foreach (var block in Blocks)
        {
            if (!Identifier().IsMatch(block.Id))
            {
                errors.Add(M($"Baustein-ID '{block.Id}': Buchstaben, Ziffern, '-' und '_' verwenden, mit einem Buchstaben beginnen.",
                    $"Block id '{block.Id}': use letters, digits, '-' and '_', starting with a letter."));
                continue;
            }
            if (block.Id is Start or End) errors.Add(M($"'{block.Id}' ist ein fester Name.", $"'{block.Id}' is a reserved name."));
            if (Blocks.Count(b => b.Id == block.Id) > 1) errors.Add(M($"{block.Id}: Die ID kommt mehrfach vor.", $"{block.Id}: the id is used more than once."));
            switch (block.Type)
            {
                case "script":
                    if (string.IsNullOrWhiteSpace(block.File)) errors.Add(M($"{block.Id}: Skriptdatei angeben.", $"{block.Id}: name the script file."));
                    else if (!ScriptFile().IsMatch(block.File)) errors.Add(M($"{block.Id}: Die Skriptdatei ist ein Dateiname mit der Endung .ts oder .js.", $"{block.Id}: the script file is a file name ending in .ts or .js."));
                    else if (block.Script == null) errors.Add(M($"{block.Id}: Die Skriptdatei '{block.File}' fehlt.", $"{block.Id}: the script file '{block.File}' is missing."));
                    if (block.Ports is { } named && (named.Length == 0 || named.Any(string.IsNullOrWhiteSpace) || named.Distinct().Count() != named.Length))
                        errors.Add(M($"{block.Id}: Jeden Port einmal benennen.", $"{block.Id}: name every port once."));
                    break;
                case "command":
                    if (string.IsNullOrWhiteSpace(block.Command)) errors.Add(M($"{block.Id}: Kommando eingeben.", $"{block.Id}: enter a command."));
                    break;
                case "wait":
                    if (block.Ports is not { Length: > 0 } ports || ports.Any(string.IsNullOrWhiteSpace) || ports.Distinct().Count() != ports.Length)
                        errors.Add(M($"{block.Id}: Die Ports benennen, zwischen denen eine Person wählt.", $"{block.Id}: name the ports a person can choose."));
                    break;
                case "agent":
                    if (string.IsNullOrWhiteSpace(block.Prompt)) errors.Add(M($"{block.Id}: Auftrag für den Agenten eingeben.", $"{block.Id}: enter what the agent is to do."));
                    if (block.Ports is { } offered && (offered.Length == 0 || offered.Any(string.IsNullOrWhiteSpace) || offered.Distinct().Count() != offered.Length))
                        errors.Add(M($"{block.Id}: Jeden Port einmal benennen.", $"{block.Id}: name every port once."));
                    if (new[] { block.ModelProfile, block.Model, block.Tier }.Count(choice => !string.IsNullOrWhiteSpace(choice)) > 1)
                        errors.Add(M($"{block.Id}: Ein Modellprofil, ein Modell oder einen Tier wählen, nicht mehrere.", $"{block.Id}: choose a model profile, a model or a tier, not several."));
                    if (block.Model is { Length: > 0 } model && !IsModel(model))
                        errors.Add(M($"{block.Id}: Das Modell als provider:modell angeben.", $"{block.Id}: name the model as provider:model."));
                    if (block.Tier is { Length: > 0 } tier && !Tiers.Contains(tier))
                        errors.Add(M($"{block.Id}: Der Tier ist quick, standard oder complex.", $"{block.Id}: the tier is quick, standard or complex."));
                    if (block.Reasoning is { Length: > 0 } effort && !Efforts.Contains(effort))
                        errors.Add(M($"{block.Id}: unbekannter Reasoning-Aufwand '{effort}'.", $"{block.Id}: unknown reasoning effort '{effort}'."));
                    if (block.ModelProfile is { Length: > 0 } profile && modelProfiles?.Contains(profile) == false)
                        errors.Add(M($"{block.Id}: Das Modellprofil '{profile}' gibt es auf diesem Rechner nicht.", $"{block.Id}: this computer has no model profile '{profile}'."));
                    break;
                case "flow":
                    if (string.IsNullOrWhiteSpace(block.Flow) || !WorkflowFiles.Name().IsMatch(block.Flow))
                        errors.Add(M($"{block.Id}: Den Workflow wählen, der als Subflow läuft.", $"{block.Id}: choose the workflow that runs as the subflow."));
                    if (block.Ports is not { Length: > 0 } exits || exits.Any(string.IsNullOrWhiteSpace) || exits.Distinct().Count() != exits.Length)
                        errors.Add(M($"{block.Id}: Die Ports sind die Ausgänge des Subflows, jeder einmal.", $"{block.Id}: the ports are the exits of the subflow, each once."));
                    break;
                case "exit":
                    break;
                default:
                    errors.Add(M($"{block.Id}: unbekannter Typ '{block.Type}'.", $"{block.Id}: unknown type '{block.Type}'."));
                    break;
            }
            if (block.Join is not (null or "all")) errors.Add(M($"{block.Id}: 'join' kann nur \"all\" sein.", $"{block.Id}: 'join' can only be \"all\"."));
        }
        foreach (var group in Groups ?? [])
        {
            if (!Identifier().IsMatch(group.Id) || group.Id is Start or End || Blocks.Any(b => b.Id == group.Id))
                errors.Add(M($"Gruppe '{group.Id}': Buchstaben, Ziffern, '-' und '_' verwenden, mit einem Buchstaben beginnen, und keinen Namen eines Bausteins.",
                    $"Group '{group.Id}': use letters, digits, '-' and '_', starting with a letter, and not the name of a block."));
            if (Groups!.Count(g => g.Id == group.Id) > 1) errors.Add(M($"Gruppe '{group.Id}': Die ID kommt mehrfach vor.", $"Group '{group.Id}': the id is used more than once."));
            if (group.Blocks.Length == 0) errors.Add(M($"Gruppe '{group.Id}': Bausteine hineinlegen.", $"Group '{group.Id}': put blocks in it."));
            foreach (var block in group.Blocks.Where(b => Blocks.All(x => x.Id != b)))
                errors.Add(M($"Gruppe '{group.Id}': Den Baustein '{block}' gibt es nicht.", $"Group '{group.Id}': there is no block '{block}'."));
            foreach (var block in group.Blocks.Where(b => Groups!.Any(other => other != group && other.Blocks.Contains(b))))
                errors.Add(M($"Der Baustein '{block}' liegt in mehreren Gruppen.", $"The block '{block}' is in more than one group."));
        }
        errors = errors.Distinct().ToList();
        if (errors.Count > 0) return errors.ToArray();

        var ids = Blocks.Select(b => b.Id).ToHashSet();
        foreach (var connection in Connections)
        {
            var name = $"{connection.From}.{connection.Port} → {connection.To}";
            if (connection.From != Start && !ids.Contains(connection.From)) { errors.Add(M($"{name}: unbekannte Quelle.", $"{name}: unknown source.")); continue; }
            if (connection.To != End && !ids.Contains(connection.To)) { errors.Add(M($"{name}: unbekanntes Ziel.", $"{name}: unknown target.")); continue; }
            var source = connection.From == Start ? null : Block(connection.From);
            var ports = source == null ? ["next"] : source.Type == "script" && source.Ports == null ? null : PortsOf(source);
            if (string.IsNullOrWhiteSpace(connection.Port) || ports != null && !ports.Contains(connection.Port))
                errors.Add(M($"{name}: '{connection.From}' hat keinen Port '{connection.Port}'.", $"{name}: '{connection.From}' has no port '{connection.Port}'."));
            if (Connections.Count(c => c == connection) > 1) errors.Add(M($"{name}: Die Verbindung kommt mehrfach vor.", $"{name}: the connection is there more than once."));
        }
        if (!Connects(Start, "next")) errors.Add(M("'start' mit einem Baustein verbinden.", "Connect 'start' to a block."));
        foreach (var block in Blocks)
        {
            var required = block.Type == "command" ? ["pass"] : PortsOf(block);
            foreach (var port in required.Where(p => !Connects(block.Id, p)))
                errors.Add(M($"{block.Id}.{port}: Den Port verbinden.", $"{block.Id}.{port}: connect the port."));
            if (block.Type == "script" && required.Length == 0)
                errors.Add(M($"{block.Id}: Mindestens einen Port verbinden.", $"{block.Id}: connect at least one port."));
        }
        var reachable = new HashSet<string> { Start };
        while (true)
        {
            var before = reachable.Count;
            reachable.UnionWith(Connections.Where(c => reachable.Contains(c.From)).Select(c => c.To).ToArray());
            if (before == reachable.Count) break;
        }
        errors.AddRange(Blocks.Where(b => !reachable.Contains(b.Id)).Select(b => M($"{b.Id}: Kein Weg von 'start' führt hierher.", $"{b.Id}: no path from 'start' leads here.")));
        return errors.Distinct().ToArray();
    }
}

// Reads and writes the workflows of a project. They are folders of the repository: workflow.json and a file per script.
public static partial class WorkflowFiles
{
    private static Message M(string de, string en) => new(de, en);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]*$")]
    internal static partial Regex Name();

    public static string Root(string projectDirectory) => Path.Combine(projectDirectory, ".alta", "factory", "workflows");

    public static string FolderOf(string projectDirectory, string name) => Name().IsMatch(name)
        ? Path.Combine(Root(projectDirectory), name)
        : throw new WorkflowException([M($"'{name}': Ein Workflow-Name besteht aus Buchstaben, Ziffern, '-' und '_'.", $"'{name}': a workflow name has letters, digits, '-' and '_'.")]);

    // The address of a workflow is a tree path. Project workflows are folders of the repository.
    public static string Folder(string path, string projectDirectory)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not ["projects", _, var name])
            throw new WorkflowException([M($"'{path}': Einen Projekt-Workflow als projects/<projekt>/<name> angeben.", $"'{path}': name a project workflow as projects/<project>/<name>.")]);
        return FolderOf(projectDirectory, name);
    }

    public static string[] Names(string projectDirectory)
    {
        var root = Root(projectDirectory);
        return !Directory.Exists(root) ? [] : Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, "workflow.json")))
            .Select(d => Path.GetFileName(d)!).Where(n => Name().IsMatch(n)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string VersionOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content))[..16].ToLowerInvariant();

    // The workflow with its scripts, what is wrong with it and with the subflows it uses, and the version of its file.
    // A fault does not stop the reading.
    public static (WorkflowDefinition Definition, Message[] Errors, string Version, string Text) Read(string folder, IReadOnlySet<string>? modelProfiles = null)
    {
        var (definition, errors, version, text) = ReadFolder(folder, modelProfiles);
        return (definition, [.. errors, .. Subflows.Errors(folder, definition, modelProfiles)], version, text);
    }

    // The workflow of one folder and its own faults, without looking at its subflows.
    internal static (WorkflowDefinition Definition, Message[] Errors, string Version, string Text) ReadFolder(string folder, IReadOnlySet<string>? modelProfiles = null)
    {
        var file = Path.Combine(folder, "workflow.json");
        if (!File.Exists(file)) throw new WorkflowException([M($"Unter {file} liegt kein Workflow.", $"There is no workflow at {file}.")]);
        var content = File.ReadAllBytes(file);
        var text = Encoding.UTF8.GetString(content);
        WorkflowDefinition definition;
        try { definition = JsonSerializer.Deserialize<WorkflowDefinition>(text, WorkflowDefinition.Json) ?? new(); }
        catch (JsonException error) { return (new(), [Message.Same("workflow.json: " + error.Message)], VersionOf(content), text); }
        definition = definition with
        {
            Blocks = definition.Blocks.Select(block =>
            {
                if (block.Type != "script" || block.File == null || !WorkflowDefinition.ScriptFile().IsMatch(block.File)) return block with { Script = null };
                var script = Path.Combine(folder, block.File);
                return block with { Script = File.Exists(script) ? File.ReadAllText(script) : null };
            }).ToArray()
        };
        return (definition, definition.Errors(modelProfiles), VersionOf(content), text);
    }

    // The workflow as a run starts it: without faults, and with its subflows put in.
    public static WorkflowDefinition Load(string folder, IReadOnlySet<string>? modelProfiles = null)
    {
        var (definition, errors, _, _) = Read(folder, modelProfiles);
        return errors.Length == 0 ? Subflows.Expand(folder, definition) : throw new WorkflowException(errors);
    }

    // Writes workflow.json, also when the workflow still has faults, and gives a new script block its file.
    // Scripts that exist are never touched.
    public static SaveResult Save(string projectDirectory, string name, string definitionJson, string? expectedVersion, IReadOnlySet<string>? modelProfiles = null)
    {
        var folder = FolderOf(projectDirectory, name);
        var file = Path.Combine(folder, "workflow.json");
        WorkflowDefinition definition;
        try { definition = JsonSerializer.Deserialize<WorkflowDefinition>(definitionJson, WorkflowDefinition.Json) ?? new(); }
        catch (JsonException error) { throw new WorkflowException([Message.Same("workflow.json: " + error.Message)]); }
        definition = definition with { Blocks = definition.Blocks.Select(b => b with { Script = null }).ToArray() };

        // A save whose answer was lost is sent again: a file that already says the same is not a conflict.
        var text = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(definition, WorkflowDefinition.FileJson) + "\n");
        var written = File.Exists(file) ? File.ReadAllBytes(file) : null;
        if (written == null || !written.AsSpan().SequenceEqual(text))
        {
            var current = written == null ? "" : VersionOf(written);
            if (expectedVersion != null && expectedVersion != current) return new SaveResult(current, [], true);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(file, text);
        }
        foreach (var block in definition.Blocks.Where(b => b.Type == "script" && b.File != null && WorkflowDefinition.ScriptFile().IsMatch(b.File)))
        {
            var script = Path.Combine(folder, block.File!);
            if (!File.Exists(script)) File.WriteAllText(script, ScriptTemplate(block, definition));
        }
        ModuleTypes.Write(Root(projectDirectory));
        var (_, errors, version, _) = Read(folder, modelProfiles);
        return new SaveResult(version, errors, false);
    }

    private static string ScriptTemplate(BlockDefinition block, WorkflowDefinition definition) => $$"""
        import * as cli from 'cli';
        import * as agent from 'agent';
        import * as run from 'run';

        // {{block.Id}}: export `result` with the port to follow and the output that later blocks read.
        export const result = { port: "{{definition.PortsOf(block).FirstOrDefault() ?? "next"}}", output: null };

        """;
}
