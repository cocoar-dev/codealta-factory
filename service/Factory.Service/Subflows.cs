using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

public static class Subflows
{
    public const int Depth = 5;

    private static Message M(string de, string en) => new(de, en);
    internal static IEnumerable<BlockDefinition> Exits(WorkflowDefinition definition) => definition.Blocks.Where(b => b.Type == "exit");
    public static string[] ExitsOf(WorkflowDefinition definition) => Exits(definition).Select(b => b.Id).ToArray();

    // The same lookup and traversal checks the files and captures the snapshot. Within one traversal a source is
    // read once, even when two blocks use it. Its lock context and diagnostics still belong to each call site.
    internal static (WorkflowDefinition Definition, Message[] Errors) Resolve(string folder, WorkflowDefinition definition,
        IReadOnlySet<string>? models, string? sharedRoot, string? localRoot,
        (string Name, WorkflowDefinition Definition)? proposedChild = null)
    {
        sharedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sharedRoot ?? WorkflowFiles.DefaultSharedRoot()));
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        localRoot = Path.GetFullPath(localRoot ?? Path.GetDirectoryName(folder)!);
        var knownDirectories = new Dictionary<string, string>(StringComparer.Ordinal);
        var chain = new List<(string Identity, string Source)>();
        if (definition.Version >= 4 && definition.Blocks.Any(b => b.Type == "flow"))
        {
            var rootName = Path.GetFileName(folder);
            var shared = FolderIdentity(Path.GetDirectoryName(folder)!, knownDirectories) == FolderIdentity(sharedRoot, knownDirectories);
            chain.Add((FolderIdentity(folder, knownDirectories), shared ? "shared/" + rootName : rootName));
        }
        var addresses = new Dictionary<string, (string Folder, string Source)>(StringComparer.Ordinal);
        var reads = new Dictionary<string, (WorkflowDefinition Definition, Message[] Errors)>(StringComparer.Ordinal);
        if (proposedChild is { } draft) reads.Add(Path.Combine(localRoot, draft.Name), (draft.Definition, []));
        var errors = new List<Message>();
        var repos = (definition.Repos ?? []).Select(repo => repo.Name).ToHashSet();
        return (Visit(definition, "", null, definition.QuestionsOnSource != false), errors.Distinct().ToArray());

        WorkflowDefinition Visit(WorkflowDefinition graph, string site, string? outerLock, bool questionsOnSource)
        {
            if (graph.Version < 4) return graph;
            Dictionary<string, FlowSnapshot> resolved = new(StringComparer.Ordinal);
            foreach (var block in graph.Blocks)
            {
                var at = site + block.Id;
                if (outerLock != null && block.Lock != null)
                    errors.Add(M($"{at}: Sperre '{block.Lock}' liegt unter der Sperre bei '{outerLock}'.",
                        $"{at}: lock '{block.Lock}' is inside the lock at '{outerLock}'."));
                if (block.Type != "flow" || block.Flow is not { } name || !WorkflowFiles.IsFlowReference(name)) continue;

                if (!addresses.TryGetValue(name, out var address)) addresses[name] = address = Find(name);
                var (target, source) = address;
                var file = Path.Combine(target, "workflow.json");
                if (!File.Exists(file) && !reads.ContainsKey(target))
                {
                    errors.Add(M($"{at}: Den Workflow '{name}' gibt es nicht.", $"{at}: there is no workflow '{name}'."));
                    continue;
                }
                // Compare physical directories only after checking the original path for forbidden links.
                // The original path, not its identity, is still used for reading the workflow and its scripts.
                try { WorkflowFiles.NotLinked(file, 3); }
                catch (WorkflowException error)
                {
                    foreach (var fault in error.Errors) errors.Add(M($"{at} ({source}): {fault.De}", $"{at} ({source}): {fault.En}"));
                    continue;
                }
                var identity = FolderIdentity(target, knownDirectories);
                if (chain.Any(frame => frame.Identity == identity))
                {
                    var cycle = string.Join(" → ", chain.Select(frame => frame.Source).Append(source));
                    errors.Add(M($"{at}: Die Subflows kommen auf sich selbst zurück: {cycle}.", $"{at}: the subflows come back to themselves: {cycle}."));
                    continue;
                }
                if (chain.Count >= Depth)
                {
                    errors.Add(M($"{at}: Subflows sind höchstens {Depth} Ebenen tief.", $"{at}: subflows are at most {Depth} levels deep."));
                    continue;
                }
                if (!reads.TryGetValue(target, out var saved))
                {
                    try
                    {
                        var (inner, faults, _, _) = WorkflowFiles.ReadFolder(target, models, Presets.Roots(target, localRoot, sharedRoot));
                        reads[target] = saved = (inner, faults);
                    }
                    catch (WorkflowException error) { reads[target] = saved = (new(), error.Errors.ToArray()); }
                }
                foreach (var fault in saved.Errors)
                    errors.Add(M($"{at} ({source}): {fault.De}", $"{at} ({source}): {fault.En}"));
                var child = saved.Definition;
                if (child.Version is 2 or 3)
                {
                    errors.Add(M($"{at}: Zuerst '{source}' auf Format 4 migrieren.", $"{at}: migrate '{source}' to format 4 first."));
                    continue;
                }
                if (saved.Errors.Length > 0) continue;

                var exits = ExitsOf(child);
                if (exits.Length == 0)
                    errors.Add(M($"{at}: Der Workflow '{name}' hat keinen Ausgang und kann kein Subflow sein.",
                        $"{at}: the workflow '{name}' has no exit and cannot be a subflow."));
                else if (!exits.Order().SequenceEqual((block.Ports ?? []).Order()))
                    errors.Add(M($"{at}: Die Ports sind die Ausgänge von '{name}': {string.Join(", ", exits)}.",
                        $"{at}: the ports are the exits of '{name}': {string.Join(", ", exits)}."));
                if (child.Connections.Any(c => c.To == WorkflowDefinition.End) || child.Blocks.Any(b => b.Type == "end"))
                    errors.Add(M($"{at}: '{name}' muss über 'exit' statt 'end' zurückkehren.", $"{at}: '{name}' must return through 'exit', not 'end'."));
                foreach (var repo in (child.Repos ?? []).Select(r => r.Name).Where(r => !repos.Contains(r)))
                    errors.Add(M($"{at}: Der Subflow '{name}' arbeitet im Repository '{repo}', das dieser Workflow nicht hat.",
                        $"{at}: the subflow '{name}' works in the repository '{repo}', which this workflow does not have."));

                errors.AddRange(ArgumentFaults(block, child, at));
                chain.Add((identity, source));
                var frozen = Visit(child, at + "/", outerLock ?? (block.Lock == null ? null : at), questionsOnSource && child.QuestionsOnSource != false);
                chain.RemoveAt(chain.Count - 1);
                resolved[block.Id] = new FlowSnapshot(source, frozen);
            }
            CheckReferences(graph, resolved, site, errors);
            return graph with { ResolvedFlows = resolved.Count == 0 ? null : resolved, QuestionsOnSource = questionsOnSource ? graph.QuestionsOnSource : false };
        }

        (string Folder, string Source) Find(string name)
        {
            if (name.StartsWith("shared/", StringComparison.Ordinal)) return (Path.Combine(sharedRoot, name["shared/".Length..]), name);
            var local = Path.Combine(localRoot, name);
            if (name == proposedChild?.Name || File.Exists(Path.Combine(local, "workflow.json"))) return (local, name);
            var fallback = Path.Combine(sharedRoot, name);
            return File.Exists(Path.Combine(fallback, "workflow.json")) ? (fallback, "shared/" + name) : (local, name);
        }
    }

    // Resolve ancestor aliases (for example macOS /var) and recover the on-disk spelling on an insensitive
    // volume. An exact match wins: "Foo" and "foo" on a case-sensitive filesystem must remain distinct.
    private static string FolderIdentity(string path, Dictionary<string, string> known)
    {
        if (known.TryGetValue(path, out var saved)) return saved;
        var folder = new DirectoryInfo(path);
        if (folder.Parent is not { } parent || !folder.Exists) return known[path] = folder.FullName;
        var physicalParent = FolderIdentity(parent.FullName, known);
        var physical = new DirectoryInfo(Path.Combine(physicalParent, folder.Name));
        try
        {
            if (physical.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                return known[path] = FolderIdentity(target.FullName, known);
            var matches = new DirectoryInfo(physicalParent).EnumerateDirectories(folder.Name, new EnumerationOptions
            {
                MatchCasing = MatchCasing.CaseInsensitive,
                AttributesToSkip = 0
            }).Where(dir => dir.Name.Equals(folder.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            return known[path] = matches is [var match] ? match.FullName : physical.FullName;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The spelling is less useful for cycle detection when it cannot be inspected; the depth guard still holds.
            return known[path] = physical.FullName;
        }
    }

    private static IEnumerable<Message> ArgumentFaults(BlockDefinition call, WorkflowDefinition child, string site)
    {
        var inputs = child.Inputs ?? [];
        foreach (var name in (call.Arguments?.Keys ?? Enumerable.Empty<string>()).Where(name => inputs.All(i => i.Name != name)))
            yield return M($"{site}: Unbekanntes Argument '{name}'.", $"{site}: unknown argument '{name}'.");
        foreach (var input in inputs)
        {
            var argument = call.Arguments?.GetValueOrDefault(input.Name);
            if (Placeholders.Names(argument).Any()) continue;
            var literal = argument?.Trim();
            if (string.IsNullOrEmpty(literal)) literal = input.Default ?? "";
            if (literal.Length == 0 && input.Required == true)
                yield return M($"{site}: Pflichtargument '{input.Name}' fehlt.", $"{site}: required argument '{input.Name}' is missing.");
            else if (literal.Length > 0 && WorkflowDefinition.InputError(input, literal) is { } fault)
                yield return M($"{site}: {fault.De}", $"{site}: {fault.En}");
        }
    }

    internal static IEnumerable<string?> Texts(BlockDefinition block) =>
        new[] { block.Args, block.Body, block.PullRequest, block.Head }.Concat(block.Arguments?.Values ?? Enumerable.Empty<string>())
            .Concat(block.Returns?.Values ?? Enumerable.Empty<string>());

    private static void CheckReferences(WorkflowDefinition graph, Dictionary<string, FlowSnapshot> flows, string site, List<Message> errors)
    {
        foreach (var block in graph.Blocks)
        {
            var at = site + block.Id;
            foreach (var name in Texts(block).SelectMany(Placeholders.Names).Distinct())
            {
                var parts = name.Split('.');
                if (parts.Length < 2 || !flows.TryGetValue(parts[0], out var child)) continue;
                if (!Exits(child.Definition).Any(exit => exit.Returns?.ContainsKey(parts[1]) == true))
                    errors.Add(M($"{at}: {{{name}}} liegt außerhalb der öffentlichen Rückgaben von '{parts[0]}'.",
                        $"{at}: {{{name}}} is not a public return of '{parts[0]}'."));
            }

            var contracts = (block.Arguments?.Values ?? Enumerable.Empty<string>()).Concat(block.Returns?.Values ?? Enumerable.Empty<string>());
            var references = contracts.SelectMany(Placeholders.Names).Select(n => n.Split('.')).Where(p => p.Length > 1)
                .Select(p => p[0]).Distinct().Where(id => graph.Blocks.Any(b => b.Id == id)).ToArray();
            if (references.Length == 0) continue;
            // A block not on any path into this step cannot supply a value. Even a possible predecessor might be
            // absent at runtime (for example on a different branch), so binding must also check for missing values.
            var before = new HashSet<string>();
            var next = new Stack<string>(graph.Connections.Where(c => c.To == block.Id).Select(c => c.From));
            while (next.TryPop(out var id))
                if (before.Add(id))
                    foreach (var edge in graph.Connections.Where(c => c.To == id)) next.Push(edge.From);
            foreach (var id in references.Where(id => !before.Contains(id)))
                errors.Add(M($"{at}: '{id}' kann vor diesem Schritt kein Ergebnis liefern.", $"{at}: '{id}' cannot produce an output before this step."));
        }
    }

    // Binding and publication take only values from their own side of the call boundary. In particular a return
    // is a projection, never a copy of the child's output map. A lone reference preserves the JSON type.
    internal static Dictionary<string, string> Bind(BlockDefinition call, WorkflowDefinition child, Func<string, JsonElement?> parent) =>
        child.InputsOf(call.Arguments?.ToDictionary(p => p.Key, p => Placeholders.Fill(p.Value, name => Placeholders.Text(parent(name)))));

    internal static JsonElement Publish(BlockDefinition exit, Func<string, JsonElement?> local) =>
        JsonSerializer.SerializeToElement((exit.Returns ?? []).ToDictionary(p => p.Key, p => Placeholders.Typed(p.Value, local)), WorkflowDefinition.Json);
}
