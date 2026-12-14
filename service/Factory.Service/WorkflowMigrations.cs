using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Factory.Contracts;
using Json.Schema;

namespace Factory.Service;

// A step edits the original JSON tree, never the resolved definition used to execute a workflow.
internal sealed record MigrationStep(int From, string Description, Action<JsonObject> Transform);

internal sealed class WorkflowMigrations(params MigrationStep[] steps)
{
    public static readonly WorkflowMigrations Production = new(new MigrationStep(2,
        "maxRounds (how often a block may run) becomes maxReturns (how often one connection may send work back): one less, as the first run of a block is no return. "
        + "The limit now holds for each connection that leads back, not for all of them together.", ReturnsForRounds));

    // A block that might run n times was sent back n - 1 times at most. No return at all has no number in format 3,
    // where 0 is no limit as before: a block that might run once may be sent back once.
    private static void ReturnsForRounds(JsonObject workflow)
    {
        var rounds = WorkflowDefinition.DefaultMaxRounds;
        var at = workflow.Count;
        if (workflow.FirstOrDefault(p => p.Key.Equals("maxRounds", StringComparison.OrdinalIgnoreCase)).Key is { } key)
        {
            if (workflow[key] is JsonValue value && value.TryGetValue<int>(out var said)) rounds = said;
            at = workflow.IndexOf(key);
            workflow.RemoveAt(at);
        }
        var returns = rounds == 0 ? 0 : Math.Max(1, rounds - 1);
        if (returns != WorkflowDefinition.DefaultMaxReturns) workflow.Insert(at, "maxReturns", returns);
    }
    private const int Target = WorkflowFormatsPolicy.Current;
    private readonly Dictionary<int, MigrationStep> bySource = steps.ToDictionary(s => s.From);
    public int[] Sources => bySource.Keys.Where(v => PathFrom(v) != null).Order().ToArray();

    private static readonly Lazy<JsonSchema> TargetSchema = new(BuildTargetSchema);

    private static JsonSchema BuildTargetSchema()
    {
        // The editor schema also catches misspellings. A migration must carry extension
        // fields through, but must still validate the shape of every known field.
        var schema = JsonNode.Parse(WorkflowFormatsPolicy.Schema(Target))!.AsObject();
        schema.Remove("additionalProperties");
        foreach (var (_, definition) in schema["$defs"]!.AsObject())
            if (definition?["additionalProperties"]?.GetValueKind() == JsonValueKind.False)
                definition.AsObject().Remove("additionalProperties");
        return JsonSchema.FromText(schema.ToJsonString());
    }

    private List<MigrationStep>? PathFrom(int source)
    {
        if (source >= Target) return null;
        var path = new List<MigrationStep>();
        for (var v = source; v < Target; v++)
        {
            if (!bySource.TryGetValue(v, out var step)) return null;
            path.Add(step);
        }
        return path;
    }

    // No implicit shared lookup: migration of shared files must be explicit, never part of --all.
    public MigrationResult[] Run(string project, string home, IReadOnlySet<string>? models, string? name,
        string? confirmation = null, int? target = null)
    {
        if ((confirmation == null) != (target == null) || target != null && (name == null || target != Target))
            throw new WorkflowException([new("Einzelne Vorschau und Zielversion bestätigen.", "Confirm a single preview and its target version.")]);
        string[] names = name == null ? WorkflowFiles.Names(project) : [name];
        return names.Select(One).ToArray();

        MigrationResult One(string workflow)
        {
            int? source = null;
            string? hash = null;
            string[] changes = [], diff = [];
            MigrationResult Result(string status, string[] errors, string? token = null, string? backup = null) =>
                new(workflow, source, Target, status, hash, changes, diff, errors, token, backup);
            try
            {
                var shared = Path.Combine(home, "workflows");
                var folder = WorkflowFiles.FolderOf(project, workflow, shared);
                var file = Path.Combine(folder, "workflow.json");
                WorkflowFiles.NotLinked(file, 3);
                var original = File.ReadAllBytes(file);
                hash = Convert.ToHexStringLower(SHA256.HashData(original));
                using var json = JsonDocument.Parse(Encoding.UTF8.GetString(original).TrimStart('\uFEFF'));
                source = WorkflowFormatsPolicy.VersionOf(json.RootElement);
                if (source == Target) return confirmation == null ? Result("current", []) : Result("conflict", ["Already current; discard the old preview."]);
                if (source == null || PathFrom(source.Value) is not { } path)
                    return Result("unsupported", ["No migration path. Check the version and use a Factory that supports this format."]);

                var before = JsonObject.Create(json.RootElement)!;
                var after = (JsonObject)before.DeepClone();
                var versionKey = after.Single(p => p.Key.Equals("version", StringComparison.OrdinalIgnoreCase)).Key;
                if (versionKey != "version") after.Remove(versionKey);
                changes = path.Select(s => $"{s.From} -> {s.From + 1}: {s.Description}").ToArray();
                foreach (var step in path)
                {
                    step.Transform(after);
                    after["version"] = step.From + 1;
                }
                diff = Difference(before, after).ToArray();
                var text = after.ToJsonString(WorkflowDefinition.FileJson) + "\n";
                using var candidate = JsonDocument.Parse(text);
                if (!TargetSchema.Value.Evaluate(candidate.RootElement).IsValid)
                    return Result("invalid", [$"The result does not match workflow format {Target}."]);
                var definition = WorkflowFiles.ParseWorkflow(text, writing: true);
                var local = WorkflowFiles.Root(project);
                var (resolved, faults) = WorkflowFiles.ResolveFile(folder, definition, models, Presets.Roots(folder, local, shared));
                var errors = faults.Concat(Subflows.Errors(folder, resolved, models, shared, local)).Select(e => e.En).ToArray();
                if (errors.Length > 0) return Result("invalid", errors);

                // Bind consent to this file, the original bytes and the exact transformation shown.
                var token = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{file}\0{hash}\0{Target}\0{text}")));
                if (confirmation == null) return Result("preview", [], token);
                if (confirmation != token) return Result("conflict", ["The preview changed. Run --dry-run again."]);
                var backup = Replace(file, home, original, Encoding.UTF8.GetBytes(text));
                return Result("applied", [], backup: backup);
            }
            catch (Exception error) when (error is WorkflowException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
            {
                return Result("error", [error.Message]);
            }
        }
    }

    private static IEnumerable<string> Difference(JsonObject before, JsonObject after)
    {
        foreach (var key in before.Select(p => p.Key).Union(after.Select(p => p.Key)))
        {
            var had = before.TryGetPropertyValue(key, out var old);
            var has = after.TryGetPropertyValue(key, out var value);
            if (had == has && JsonNode.DeepEquals(old, value)) continue;
            if (had) yield return $"- {JsonSerializer.Serialize(key)}: {old?.ToJsonString() ?? "null"}";
            if (has) yield return $"+ {JsonSerializer.Serialize(key)}: {value?.ToJsonString() ?? "null"}";
        }
    }

    internal static string Replace(string file, string home, byte[] original, byte[] output)
    {
        var backups = Path.Combine(home, "backups", "migrations");
        WorkflowFiles.NotLinked(backups, 2);
        Directory.CreateDirectory(backups);
        var id = Guid.NewGuid().ToString("N");
        var backup = Path.Combine(backups, id + ".json");
        using (var stream = ServiceFile.CreatePrivate(backup)) stream.Write(original);
        WorkflowFiles.NotLinked(file, 3);
        var temporary = file + "." + id + ".tmp";
        var created = ServiceFile.CreatePrivate(temporary);
        try
        {
            using (created) created.Write(output);
            WorkflowFiles.NotLinked(file, 3);
            if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(original))
                throw new IOException("The workflow changed. Run --dry-run again.");
            File.Move(temporary, file, overwrite: true);
            return backup;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
