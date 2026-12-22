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
        + "The limit now holds for each connection that leads back, not for all of them together.", ReturnsForRounds),
        new MigrationStep(3, "Subflows become separate calls. Migrate children first; review inputs, returns and how errors and loops cross the call. "
            + "No inputs or returns are inferred. Migrate legacy callers before starting them; existing saved flat runs stay readable and resumable.", _ => { }));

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
    private static readonly Lazy<JsonSchema> DraftSchema = new(() => JsonSchema.FromText(WorkflowFormatsPolicy.Schema(Target)));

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
        string? confirmation = null, int? target = null, string? draft = null, string[]? reviewed = null)
    {
        if ((confirmation == null) != (target == null) || target != null && (name == null || target != Target))
            throw new WorkflowException([new("Einzelne Vorschau und Zielversion bestätigen.", "Confirm a single preview and its target version.")]);
        if (draft != null && name == null)
            throw new WorkflowException([new("Den Entwurf für einen einzelnen Workflow angeben.", "Supply a draft for one named workflow.")]);
        if (draft == null && reviewed is { Length: > 0 })
            throw new WorkflowException([new("--reviewed benötigt --stdin.", "--reviewed requires --stdin.")]);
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
                if (source == Target) return confirmation == null && draft == null
                    ? Result("current", []) : Result("conflict", ["Already in the target format; migration does not replace a current workflow."]);
                if (source == null || PathFrom(source.Value) is not { } path)
                    return Result("unsupported", ["No migration path. Check the version and use a Factory that supports this format."]);

                var before = JsonObject.Create(json.RootElement)!;
                changes = path.Select(s => $"{s.From} -> {s.From + 1}: {s.Description}").ToArray();
                string text;
                if (draft == null)
                {
                    var after = (JsonObject)before.DeepClone();
                    var versionKey = after.Single(p => p.Key.Equals("version", StringComparison.OrdinalIgnoreCase)).Key;
                    if (versionKey != "version") after.Remove(versionKey);
                    foreach (var step in path)
                    {
                        step.Transform(after);
                        after["version"] = step.From + 1;
                    }
                    text = after.ToJsonString(WorkflowDefinition.FileJson) + "\n";
                }
                else
                {
                    text = draft;
                    changes = [.. changes, "Use the supplied format-4 draft exactly as given, with the data mappings and other edits shown in the diff."];
                }
                var jsonText = text.TrimStart('\uFEFF');
                using var candidate = JsonDocument.Parse(jsonText);
                var schema = draft == null ? TargetSchema.Value : DraftSchema.Value;
                if (draft != null && HasDuplicateNames(candidate.RootElement))
                    return Result("invalid", ["The draft has duplicate JSON property names."]);
                if (candidate.RootElement.ValueKind == JsonValueKind.Object)
                    diff = Difference(before, JsonObject.Create(candidate.RootElement)!).ToArray();
                if (!schema.Evaluate(candidate.RootElement).IsValid)
                    return Result("invalid", [$"The result does not match workflow format {Target}."]);
                var definition = WorkflowFiles.ParseWorkflow(jsonText, writing: true);
                var local = WorkflowFiles.Root(project);
                var (resolved, faults) = WorkflowFiles.ResolveFile(folder, definition, models, Presets.Roots(folder, local, shared));
                var (snapshot, subflowFaults) = Subflows.Resolve(folder, resolved, models, shared, local);
                var legacyInputs = json.RootElement.EnumerateObject().Any(p => p.Name.Equals("inputs", StringComparison.OrdinalIgnoreCase)
                    && p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() > 0);
                var legacyCaller = json.RootElement.EnumerateObject().Where(p => p.Name.Equals("blocks", StringComparison.OrdinalIgnoreCase)
                    && p.Value.ValueKind == JsonValueKind.Array).SelectMany(p => p.Value.EnumerateArray()).Any(b =>
                        b.ValueKind == JsonValueKind.Object && b.EnumerateObject().Any(p => p.Name.Equals("type", StringComparison.OrdinalIgnoreCase)
                            && p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == "flow"));
                var sites = legacyCaller || snapshot.Blocks.Any(b => b.Type == "flow") ? RiskSites(snapshot, legacyInputs).ToArray() : [];
                var mapping = (draft == null ? UnclearContracts(snapshot).Concat(sites.Select(s => s.Message)) : ExplicitContracts(snapshot)).ToArray();
                if (draft == null && mapping.Length > 0)
                    mapping = [.. mapping, "After reviewing the data mappings, preview an explicit format-4 draft with --dry-run --stdin."];
                // The review IDs and write token serve different purposes. Neither a stale site review nor a
                // site review by itself can authorize a write.
                var dependencies = JsonSerializer.Serialize(snapshot, WorkflowDefinition.Json);
                var mode = draft == null ? "automatic" : "draft";
                var material = $"{file}\0{hash}\0{Target}\0{mode}\0{text}\0{dependencies}";
                var reviews = draft == null ? [] : ReviewFaults(sites, Digest("review\0" + material), reviewed ?? []).ToArray();
                var errors = faults.Concat(subflowFaults).Select(e => e.En).Concat(mapping).Concat(reviews).Distinct().ToArray();
                if (errors.Length > 0) return Result("invalid", errors);

                // Bind consent to the transformation and to the scripts, presets and children that were checked.
                var token = Digest("apply\0" + material);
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

    private static string Digest(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private sealed record ReviewSite(string Kind, string Path, string Message);

    private static IEnumerable<string> ReviewFaults(ReviewSite[] sites, string fingerprint, string[] reviewed)
    {
        var expected = sites.ToDictionary(site => $"{site.Kind}:{site.Path}@{fingerprint}", StringComparer.Ordinal);
        var supplied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in reviewed)
            if (!expected.ContainsKey(id) || !supplied.Add(id))
                yield return $"Unknown, stale or duplicate --reviewed site: '{id}'. Use the IDs from this draft's current preview.";
        foreach (var (id, site) in expected)
            if (!supplied.Contains(id)) yield return $"{site.Message} After reviewing it, add --reviewed {id}.";
    }

    private static IEnumerable<ReviewSite> RiskSites(WorkflowDefinition definition, bool legacyInputs) =>
        Visit(definition, "", child: false, legacyInputs);

    private static IEnumerable<ReviewSite> Visit(WorkflowDefinition graph, string site, bool child, bool inheritedInputs)
    {
        foreach (var block in graph.Blocks)
        {
            var at = site + block.Id;
            if (block.Type == "script")
                yield return new("script", at, $"{at}: a script ('{block.File}') may read inline outputs, inputs or history. Review its data dependencies before migrating.");
            if (Subflows.Texts(block).SelectMany(Placeholders.Names).Contains(Placeholders.Report))
                yield return new("report", at, $"{at}: '{{report}}' may include inline subflow results. Review the report before migrating.");
            if (child && block.Type is "command" or "checks" or "git" or "github" or "merge" or "script"
                && (inheritedInputs || new[] { block.Command, block.Args, block.Script }.Concat((block.Checks ?? []).Select(c => c.Command))
                    .Concat(block.Env?.Values ?? Enumerable.Empty<string>()).Any(text => text?.Contains("INPUT_", StringComparison.OrdinalIgnoreCase) == true)))
                yield return new("input-env", at, $"{at}: the child may use the parent's INPUT_* environment. Review its input mapping before migrating.");
            if (graph.ResolvedFlows?.GetValueOrDefault(block.Id) is { } nested)
                foreach (var item in Visit(nested.Definition, at + "/", child: true, inheritedInputs || graph.Inputs is { Length: > 0 })) yield return item;
        }
    }

    private static bool HasDuplicateNames(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.Object => json.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal)
            .Any(fields => fields.Count() > 1 || HasDuplicateNames(fields.First().Value)),
        JsonValueKind.Array => json.EnumerateArray().Any(HasDuplicateNames),
        _ => false
    };

    // The operator must state the boundary, even when it passes no arguments or the prompt needs no block results.
    // Static validation above still checks every binding and reference; supplying a draft does not dismiss those faults.
    private static IEnumerable<string> ExplicitContracts(WorkflowDefinition definition)
    {
        if (!definition.Blocks.Any(b => b.Type == "flow")) yield break;
        foreach (var block in definition.Blocks)
        {
            if (block.Type == "flow" && block.Arguments == null)
                yield return $"{block.Id}: give an explicit arguments map ({{}} for no arguments).";
            if (ReadsResults(block) && block.Reads == null)
                yield return $"{block.Id}: give explicit reads ([] for no additional block results).";
        }
    }

    private static bool ReadsResults(BlockDefinition block) =>
        block.Type == "agent" || block.Type == "wait" && (block.DecisionMode == "agent" || block.Summarize == true);

    private static IEnumerable<string> UnclearContracts(WorkflowDefinition definition)
    {
        // A legacy property ignored at runtime must not become an active contract just because the version changes.
        foreach (var b in definition.Blocks.Where(b => b.Arguments != null || b.Returns != null))
            yield return $"{b.Id}: review the arguments or returns and define them explicitly in format 4; migration cannot activate them.";
        if (!definition.Blocks.Any(b => b.Type == "flow")) yield break;
        foreach (var issue in Visit(definition, "", child: false)) yield return issue;

        IEnumerable<string> Visit(WorkflowDefinition graph, string site, bool child)
        {
            if (child && graph.Inputs is { Length: > 0 })
                yield return $"{site.TrimEnd('/')}: review how to bind the child's inputs; migration cannot infer arguments.";
            var flows = graph.Blocks.Where(b => b.Type == "flow").Select(b => b.Id).ToHashSet();
            bool NamesFlow(string reference) => flows.Contains(reference.Split('.')[0]);
            foreach (var block in graph.Blocks)
            {
                var at = site + block.Id;
                var names = Subflows.Texts(block).SelectMany(Placeholders.Names).ToArray();
                foreach (var reference in names.Concat(block.Reads ?? []).Concat(block.Shows ?? []).Where(NamesFlow).Distinct())
                    yield return $"{at}: '{reference}' may depend on an inline subflow. Map it to an explicit return before migrating.";
                if (ReadsResults(block))
                    yield return $"{at}: review the prompt's reads, trigger, inputs and report across the call boundary before migrating.";
                if (graph.ResolvedFlows?.GetValueOrDefault(block.Id) is { } nested)
                    foreach (var issue in Visit(nested.Definition, at + "/", child: true)) yield return issue;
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
        EnsureUnchanged();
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
            EnsureUnchanged();
            File.Move(temporary, file, overwrite: true);
            return backup;
        }
        finally
        {
            File.Delete(temporary);
        }

        void EnsureUnchanged()
        {
            WorkflowFiles.NotLinked(file, 3);
            if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(original))
                throw new IOException("The workflow changed. Run --dry-run again.");
        }
    }
}
