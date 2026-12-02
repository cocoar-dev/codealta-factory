using System.Text.RegularExpressions;

internal sealed class WorkflowFiles
{
    private readonly string directory;
    private readonly string name;

    internal WorkflowFiles(string directory, string name)
    {
        if (!IsName(name)) throw new InvalidDataException("Ungültige Workflow-ID. Kleinbuchstaben, Ziffern und Bindestriche verwenden.");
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
        if (IsLink(path)) throw new InvalidDataException($"Symbolischer Link im Workflow-Pfad: {path}");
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

    internal static string[] Names(string directory)
    {
        var root = Root(Path.GetFullPath(directory));
        var folder = Child(root, "workflows");
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(folder))
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (Path.GetExtension(file) == ".json" && IsName(name) && !IsLink(file)) names.Add(name);
            }
        // The default editor and older installations can have a queue before their first save.
        if (!IsLink(Path.Combine(folder, "import.json")) &&
            (names.Count == 0 || File.Exists(Child(Child(root, "state"), "learning.db")))) names.Add("import");
        return names.ToArray();
    }
}
