using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

// Format capabilities, not the content hash used by Save or the version of the installed tool.
internal static class WorkflowFormatsPolicy
{
    // Format 2 limits how often a block runs (maxRounds), format 3 how often a connection sends work back (maxReturns).
    // A file of format 2 is read, run and saved as it is: only a migration changes its format.
    public const int Current = 3;
    internal static readonly int[] Readable = [2, Current], Executable = [2, Current], Writable = [2, Current];
    public static bool CanRead(int? version) => version is int v && Readable.Contains(v);
    public static bool CanExecute(int? version) => version is int v && Executable.Contains(v);
    public static bool CanWrite(int? version) => version is int v && Writable.Contains(v);

    public static int? VersionOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        var versions = root.EnumerateObject().Where(p => p.Name.Equals("version", StringComparison.OrdinalIgnoreCase)).ToArray();
        return versions is [var field] && field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var v) ? v : null;
    }

    public static WorkflowFormats Describe(string project = "", string? name = null, string? sharedRoot = null)
    {
        var paths = WorkflowMigrations.Production.Sources;
        WorkflowFormat? workflow = null;
        if (name != null)
        {
            var file = Path.Combine(WorkflowFiles.FolderOf(project, name, sharedRoot), "workflow.json");
            WorkflowFiles.NotLinked(file, 3);
            if (!File.Exists(file)) throw new WorkflowException([new($"Workflow '{name}' fehlt.", $"No workflow '{name}'.")]);
            int? version = null;
            string reason;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                version = VersionOf(json.RootElement);
                reason = version == null ? "missing-or-invalid-version" : CanRead(version) ? "supported" : "unsupported-version";
            }
            catch (JsonException) { reason = "invalid-json"; }
            workflow = new(name, version, CanRead(version), CanExecute(version), CanWrite(version),
                version is int v && paths.Contains(v) ? Current : null, reason);
        }
        return new(FactoryVersion.Value, Current, [.. Readable], [.. Executable], [.. Writable], paths, workflow);
    }

    public static WorkflowFormat[] Inventory(string? project, string sharedRoot)
    {
        var root = project == null ? sharedRoot : WorkflowFiles.Root(project);
        WorkflowFiles.NotLinked(root, project == null ? 1 : 3);
        if (project != null && !Directory.Exists(project)) throw new DirectoryNotFoundException(project);
        // A missing workflows folder is normal. Access errors must not look like an empty inventory.
        string[] folders;
        try { folders = Directory.GetDirectories(root); }
        catch (DirectoryNotFoundException) { return []; }
        var result = new List<WorkflowFormat>();
        foreach (var folder in folders.Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(folder);
            if (!WorkflowFiles.Name().IsMatch(name)) continue;
            if (project == null) name = "shared/" + name;
            try
            {
                WorkflowFiles.NotLinked(folder, 1);
                try { File.GetAttributes(Path.Combine(folder, "workflow.json")); }
                catch (FileNotFoundException) { continue; }
                result.Add(Describe(project ?? "", name, sharedRoot).Workflow!);
            }
            catch (Exception error) when (error is WorkflowException or IOException or UnauthorizedAccessException)
            {
                result.Add(new(name, null, false, false, false, null, "unreadable"));
            }
        }
        return result.ToArray();
    }

    public static string Schema(int version)
    {
        using var stream = typeof(WorkflowFormatsPolicy).Assembly.GetManifestResourceStream($"workflow-{version}.schema.json")
            ?? throw new WorkflowException([new($"Kein Schema für Format {version}.", $"No schema for format {version}.")]);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
