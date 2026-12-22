using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

// Format capabilities, not the content hash used by Save or the version of the installed tool.
internal static class WorkflowFormatsPolicy
{
    // Format 2 limits how often a block runs (maxRounds), format 3 how often a connection sends work back (maxReturns).
    // A file of format 2 is read, run and saved as it is: only a migration changes its format.
    public const int Current = 4;
    internal const int SubflowFormat = 4;
    internal static readonly int[] Readable = [2, 3, 4], Executable = [2, 3, 4], Writable = [2, 3, 4];
    public static bool CanRead(int? version) => version is int v && Readable.Contains(v);
    public static bool CanExecute(int? version) => version is int v && Executable.Contains(v);
    public static bool CanWrite(int? version) => version is int v && Writable.Contains(v);

    internal static Message MigrateFlows => new(
        "Dieser Workflow verwendet 'flow' im alten Format. Mit `alta factory migrate <Workflow> --dry-run` die Migration auf Format 4 prüfen.",
        "This workflow uses 'flow' in an old format. Preview its migration to format 4 with `alta factory migrate <workflow> --dry-run`.");

    internal static Message? StartFault(WorkflowDefinition definition)
    {
        if (!CanExecute(definition.Version)) return new("Dieses Workflow-Format kann nicht ausgeführt werden.", "This workflow format cannot be executed.");
        if (definition.Version < SubflowFormat && (definition.Blocks.Any(b => b.Type == "flow") ||
            definition.ResolvedFlows is { Count: > 0 } || definition.Subflows is { Length: > 0 })) return MigrateFlows;
        return HasFrozenCalls(definition, 1) ? null : new(
            "Die Subflow-Aufrufe sind nicht vollständig aufgelöst. Die Workflow-Dateien prüfen und neu laden.",
            "The subflow calls are not fully resolved. Check and reload the workflow files.");
    }

    private static bool HasFrozenCalls(WorkflowDefinition graph, int depth)
    {
        if (depth > Subflows.Depth) return false;
        var calls = graph.Blocks.Where(b => b.Type == "flow").ToArray();
        return calls.Length == (graph.ResolvedFlows?.Count ?? 0) && calls.All(call =>
            graph.ResolvedFlows!.TryGetValue(call.Id, out var frozen) && frozen.Definition.Version == 4 &&
            HasFrozenCalls(frozen.Definition, depth + 1));
    }

    internal static void RequireStartable(WorkflowDefinition definition)
    {
        if (StartFault(definition) is { } fault) throw new WorkflowException([fault]);
    }

    // Only storage readers may pass a graph here. An old accepted caller already has executable dotted blocks,
    // not unresolved flow blocks. Do not expand anything, follow current workflow files, or admit this via Start.
    internal static Message? StoredStartFault(WorkflowDefinition definition)
    {
        if (definition.Version is 2 or 3 && definition.ResolvedFlows is not { Count: > 0 } &&
            definition.Subflows is { Length: > 0 } regions && definition.Blocks.All(b => b.Type != "flow"))
        {
            var ids = definition.Blocks.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
            if (regions.All(region => region.Blocks.Length > 0 && region.Blocks.All(id =>
                    ids.Contains(id) && id.StartsWith(region.Id + ".", StringComparison.Ordinal))))
                return null;
        }
        return StartFault(definition);
    }

    public static int? VersionOf(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        var versions = root.EnumerateObject().Where(p => p.Name.Equals("version", StringComparison.OrdinalIgnoreCase)).ToArray();
        return versions is [var field] && field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var v) ? v : null;
    }

    public static WorkflowFormats Describe(string project = "", string? name = null, string? sharedRoot = null)
    {
        var paths = WorkflowMigrations.Production.Sources;
        var workflow = name == null ? null : Inspect(project, name, sharedRoot, paths).Format;
        return new(FactoryVersion.Value, Current, [.. Readable], [.. Executable], [.. Writable], paths, workflow, SubflowFormat);
    }

    private static (WorkflowFormat Format, string[] References) Inspect(string project, string name, string? sharedRoot, int[] paths)
    {
        var file = Path.Combine(WorkflowFiles.FolderOf(project, name, sharedRoot), "workflow.json");
        WorkflowFiles.NotLinked(file, 3);
        if (!File.Exists(file)) throw new WorkflowException([new($"Workflow '{name}' fehlt.", $"No workflow '{name}'.")]);
        int? version = null;
        var hasFlow = false;
        string[] references = [];
        string reason;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            version = VersionOf(json.RootElement);
            reason = version == null ? "missing-or-invalid-version" : CanRead(version) ? "supported" : "unsupported-version";
            if (CanRead(version))
            {
                var calls = json.RootElement.EnumerateObject()
                    .Where(p => p.Name.Equals("blocks", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Array)
                    .SelectMany(p => p.Value.EnumerateArray()).Where(b => b.ValueKind == JsonValueKind.Object)
                    .Where(b => Fields(b, "type").Contains("flow")).ToArray();
                hasFlow = calls.Length > 0;
                references = calls.SelectMany(b => Fields(b, "flow")).Where(WorkflowFiles.IsFlowReference).Distinct().ToArray();
                if (hasFlow && version < SubflowFormat) reason = "migration-required";
            }
        }
        catch (JsonException) { reason = "invalid-json"; }
        return (new(name, version, CanRead(version), CanExecute(version) && !(hasFlow && version < SubflowFormat), CanWrite(version),
            version is int v && paths.Contains(v) ? Current : null, reason), references);

        static IEnumerable<string> Fields(JsonElement item, string name) => item.EnumerateObject()
            .Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
            .Select(p => p.Value.GetString()!);
    }

    public static WorkflowFormat[] Inventory(string? project, string sharedRoot) =>
        InspectRoot(project, sharedRoot).Select(item => item.Format).ToArray();

    private static (WorkflowFormat Format, string[] References)[] InspectRoot(string? project, string sharedRoot, bool migration = false)
    {
        var root = project == null ? sharedRoot : WorkflowFiles.Root(project);
        if (migration)
        {
            var directory = new DirectoryInfo(root);
            foreach (var part in project == null ? new[] { directory } : new[] { directory.Parent!.Parent!, directory.Parent, directory })
                RejectLink(part);
        }
        WorkflowFiles.NotLinked(root, project == null ? 1 : 3);
        if (project != null && !Directory.Exists(project)) throw new DirectoryNotFoundException(project);
        // A missing workflows folder is normal. Access errors must not look like an empty inventory.
        string[] folders;
        try { folders = Directory.GetDirectories(root); }
        catch (DirectoryNotFoundException) { return []; }
        var result = new List<(WorkflowFormat Format, string[] References)>();
        var paths = WorkflowMigrations.Production.Sources;
        foreach (var folder in folders.Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(folder);
            if (!WorkflowFiles.Name().IsMatch(name)) continue;
            if (project == null) name = "shared/" + name;
            try
            {
                var file = Path.Combine(folder, "workflow.json");
                if (migration)
                {
                    RejectLink(new DirectoryInfo(folder));
                    RejectLink(new FileInfo(file));
                }
                WorkflowFiles.NotLinked(folder, 1);
                try { File.GetAttributes(file); }
                catch (FileNotFoundException) { continue; }
                result.Add(Inspect(project ?? "", name, sharedRoot, paths));
            }
            catch (Exception error) when (error is WorkflowException or IOException or UnauthorizedAccessException)
            {
                result.Add((new(name, null, false, false, false, null, "unreadable"), []));
            }
        }
        return result.ToArray();

        static void RejectLink(FileSystemInfo path)
        {
            if (path.LinkTarget != null) throw new IOException("Cannot inspect a linked workflow path.");
        }
    }

    // Every saved local and shared definition is inspected once, even legacy callers whose children cannot yet be
    // resolved by the execution loader. Never infer a fallback through a root or a folder we could not inspect.
    internal static WorkflowMigrationInventory Needed(string project, string sharedRoot)
    {
        var uncheckedNames = new List<string>();
        var local = Scan(project, ".");
        var shared = Scan(null, "shared/");
        var files = (local ?? []).Concat(shared ?? []).ToArray();
        var byName = files.ToDictionary(file => file.Format.Name, file => file.Format, StringComparer.Ordinal);
        var bySpelling = byName.Keys.ToLookup(name => name, StringComparer.OrdinalIgnoreCase);
        var callers = files.SelectMany(file => file.References.Select(name => (Target: Target(name), Caller: file.Format.Name)))
            .ToLookup(pair => pair.Target, pair => pair.Caller, StringComparer.Ordinal);
        var needs = files.Where(file => file.Format.Version < SubflowFormat && file.Format.MigrationTarget == SubflowFormat)
            .Select(file => new WorkflowMigrationNeed(file.Format.Name, file.Format.Version!.Value, file.Format.Reason == "migration-required",
                callers[file.Format.Name].Distinct().Order(StringComparer.Ordinal).ToArray()))
            .Where(need => need.LegacyCaller || need.RequiredBy.Length > 0).ToArray();
        return new(needs, uncheckedNames.Distinct().Order(StringComparer.Ordinal).ToArray());

        (WorkflowFormat Format, string[] References)[]? Scan(string? rootProject, string scope)
        {
            try
            {
                var inspected = InspectRoot(rootProject, sharedRoot, migration: true);
                uncheckedNames.AddRange(inspected.Where(file => file.Format.Reason is "unreadable" or "invalid-json" or "missing-or-invalid-version")
                    .Select(file => file.Format.Name));
                return inspected;
            }
            catch (Exception error) when (error is WorkflowException or IOException or UnauthorizedAccessException)
            {
                uncheckedNames.Add(scope);
                return null;
            }
        }

        string? Target(string name)
        {
            if (name.StartsWith("shared/", StringComparison.Ordinal)) return shared == null ? null : Present(name);
            if (local == null) return null;
            return Present(name) ?? (shared == null ? null : Present("shared/" + name));
        }

        string? Present(string name)
        {
            if (byName.ContainsKey(name)) return name; // even unreadable local folders must not fall through
            if (bySpelling[name].ToArray() is not [var alias]) return null;
            // A linked/unreadable case variant may shadow shared on an insensitive volume. Do not look through it.
            if (byName[alias].Reason == "unreadable") return alias;
            var folder = WorkflowFiles.FolderOf(project, name, sharedRoot);
            return File.Exists(Path.Combine(folder, "workflow.json")) ? alias : null;
        }
    }

    public static string Schema(int version)
    {
        using var stream = typeof(WorkflowFormatsPolicy).Assembly.GetManifestResourceStream($"workflow-{version}.schema.json")
            ?? throw new WorkflowException([new($"Kein Schema für Format {version}.", $"No schema for format {version}.")]);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
