using System.Text.Json;
using System.Text.RegularExpressions;

namespace Factory.Service;

public sealed record BlockDefinition
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string? File { get; init; }
    public string? Command { get; init; }
    public string[]? Ports { get; init; }
    public string? Join { get; init; }
    // The source of a script block: read from its file when the workflow is loaded, and kept with the run.
    public string? Script { get; init; }
}

public sealed record ConnectionDefinition(string From, string Port, string To);

public sealed class WorkflowException(IReadOnlyList<string> errors) : Exception(string.Join("\n", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

public sealed partial record WorkflowDefinition
{
    public const string Start = "start", End = "end";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public int Version { get; init; }
    public string? DisplayName { get; init; }
    public BlockDefinition[] Blocks { get; init; } = [];
    public ConnectionDefinition[] Connections { get; init; } = [];

    public BlockDefinition Block(string id) => Blocks.Single(b => b.Id == id);
    public bool Connects(string block, string port) => Connections.Any(c => c.From == block && c.Port == port);

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex Identifier();

    public string[] Errors()
    {
        var errors = new List<string>();
        if (Version != 2) errors.Add("Use format version 2.");
        foreach (var block in Blocks)
        {
            if (!Identifier().IsMatch(block.Id)) { errors.Add($"Block id '{block.Id}': use letters, digits, '-' and '_', starting with a letter."); continue; }
            if (block.Id is Start or End) errors.Add($"'{block.Id}' is a reserved name.");
            if (Blocks.Count(b => b.Id == block.Id) > 1) errors.Add($"{block.Id}: the id is used more than once.");
            switch (block.Type)
            {
                case "script":
                    if (string.IsNullOrWhiteSpace(block.File)) errors.Add($"{block.Id}: name the script file.");
                    else if (block.Script == null) errors.Add($"{block.Id}: the script file '{block.File}' is missing.");
                    break;
                case "command":
                    if (string.IsNullOrWhiteSpace(block.Command)) errors.Add($"{block.Id}: enter a command.");
                    break;
                case "wait":
                    if (block.Ports is not { Length: > 0 } || block.Ports.Any(string.IsNullOrWhiteSpace)) errors.Add($"{block.Id}: name the ports a person can choose.");
                    break;
                default:
                    errors.Add($"{block.Id}: unknown type '{block.Type}'.");
                    break;
            }
            if (block.Join is not (null or "all")) errors.Add($"{block.Id}: 'join' can only be \"all\".");
        }
        errors = errors.Distinct().ToList();
        if (errors.Count > 0) return errors.ToArray();

        var ids = Blocks.Select(b => b.Id).ToHashSet();
        foreach (var connection in Connections)
        {
            var name = $"{connection.From}.{connection.Port} → {connection.To}";
            if (connection.From != Start && !ids.Contains(connection.From)) { errors.Add($"{name}: unknown source."); continue; }
            if (connection.To != End && !ids.Contains(connection.To)) { errors.Add($"{name}: unknown target."); continue; }
            var ports = connection.From == Start ? ["next"] : Block(connection.From) switch
            {
                { Type: "command" } => ["pass", "fail"],
                { Type: "wait" } wait => wait.Ports!,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(connection.Port) || ports != null && !ports.Contains(connection.Port)) errors.Add($"{name}: '{connection.From}' has no port '{connection.Port}'.");
            if (Connections.Count(c => c == connection) > 1) errors.Add($"{name}: the connection is there more than once.");
        }
        if (!Connects(Start, "next")) errors.Add("Connect 'start' to a block.");
        foreach (var block in Blocks)
        {
            var required = block.Type switch { "command" => ["pass"], "wait" => block.Ports!, _ => Array.Empty<string>() };
            foreach (var port in required.Where(p => !Connects(block.Id, p))) errors.Add($"{block.Id}.{port}: connect the port.");
            if (block.Type == "script" && !Connections.Any(c => c.From == block.Id)) errors.Add($"{block.Id}: connect at least one port.");
        }
        var reachable = new HashSet<string> { Start };
        while (true)
        {
            var before = reachable.Count;
            reachable.UnionWith(Connections.Where(c => reachable.Contains(c.From)).Select(c => c.To).ToArray());
            if (before == reachable.Count) break;
        }
        errors.AddRange(Blocks.Where(b => !reachable.Contains(b.Id)).Select(b => $"{b.Id}: no path from 'start' leads here."));
        return errors.Distinct().ToArray();
    }
}

public static class WorkflowFiles
{
    // The address of a workflow is a tree path. Project workflows are folders of the repository.
    public static string Folder(string path, string projectDirectory)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts is not ["projects", _, var name] || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new WorkflowException([$"'{path}': name a project workflow as projects/<project>/<name>."]);
        return Path.Combine(projectDirectory, ".alta", "factory", "workflows", name);
    }

    public static WorkflowDefinition Load(string folder)
    {
        var file = Path.Combine(folder, "workflow.json");
        if (!File.Exists(file)) throw new WorkflowException([$"There is no workflow at {file}."]);
        WorkflowDefinition definition;
        try { definition = JsonSerializer.Deserialize<WorkflowDefinition>(File.ReadAllText(file), WorkflowDefinition.Json) ?? new(); }
        catch (JsonException error) { throw new WorkflowException([$"workflow.json: {error.Message}"]); }
        definition = definition with
        {
            Blocks = definition.Blocks.Select(block =>
            {
                if (block.Type != "script" || string.IsNullOrWhiteSpace(block.File) || block.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return block with { Script = null };
                var script = Path.Combine(folder, block.File);
                return block with { Script = File.Exists(script) ? File.ReadAllText(script) : null };
            }).ToArray()
        };
        var errors = definition.Errors();
        return errors.Length == 0 ? definition : throw new WorkflowException(errors);
    }
}
