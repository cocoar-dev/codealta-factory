using System.Text.RegularExpressions;

internal sealed class WorkflowFiles
{
    private readonly string directory;
    private readonly string name;

    internal WorkflowFiles(string directory, string name)
    {
        if (!IsName(name)) throw FactoryLanguage.InvalidData("Ungültige Workflow-ID. Kleinbuchstaben, Ziffern und Bindestriche verwenden.", "Invalid workflow ID. Use lowercase letters, digits and hyphens.");
        this.directory = Path.GetFullPath(directory);
        this.name = name;
        _ = Draft;
    }

    private static bool IsName(string? value) =>
        value != null && Regex.IsMatch(value, @"\A[a-z0-9]+(?:-[a-z0-9]+)*\z") &&
        !(OperatingSystem.IsWindows() && Regex.IsMatch(value, @"\A(?:aux|con|nul|prn|com[1-9]|lpt[1-9])\z"));

    private static bool IsLink(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static string Child(string parent, string child)
    {
        var path = Path.Combine(parent, child);
        if (IsLink(path)) throw FactoryLanguage.InvalidData($"Symbolischer Link im Workflow-Pfad: {path}", $"Symbolic link in workflow path: {path}");
        return path;
    }

    private static string Root(string directory) => Child(Child(directory, ".alta"), "factory");
    internal string Draft => Child(Child(Root(directory), "workflows"), name + ".json");

    internal string Database()
    {
        var state = Child(Root(directory), "state");
        var file = name == "import" ? "learning.db" : $"learning-{name}.db";
        var database = Child(state, file);
        foreach (var suffix in new[] { "-journal", "-wal", "-shm" }) Child(state, file + suffix);
        Directory.CreateDirectory(state);
        return database;
    }

    internal string Archived => Child(Path.GetDirectoryName(Draft)!, name + ".json.archived");

    internal sealed record Entry(string Id, string Title, bool Archived);

    internal static string[] Names(string directory) =>
        Catalog(directory).Where(entry => !entry.Archived).Select(entry => entry.Id).ToArray();

    internal static Entry[] Catalog(string directory)
    {
        var folder = Child(Root(Path.GetFullPath(directory)), "workflows");
        if (!Directory.Exists(folder)) return [];
        var entries = new List<Entry>();
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var filename = Path.GetFileName(file);
            bool archived = filename.EndsWith(".json.archived", StringComparison.Ordinal);
            if (!archived && !filename.EndsWith(".json", StringComparison.Ordinal)) continue;
            var id = archived ? filename[..^14] : filename[..^5];
            if (!IsName(id) || IsLink(file)) continue;
            string title = id;
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                var root = document.RootElement;
                if (root.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    root.TryGetProperty("displayName", out var label) && label.ValueKind == System.Text.Json.JsonValueKind.String &&
                    label.GetString() is { Length: > 0 } value) title = value;
            }
            catch (FileNotFoundException) { continue; } // A concurrent archive or restore moved it.
            catch (System.Text.Json.JsonException) { } // Keep malformed files discoverable by ID.
            entries.Add(new(id, title, archived));
        }
        return entries.OrderBy(entry => entry.Id, StringComparer.Ordinal).ToArray();
    }
}
