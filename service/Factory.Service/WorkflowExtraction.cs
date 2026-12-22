using System.Text;
using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

public static partial class WorkflowFiles
{
    private const string ExtractionMarker = ".factory-extraction.json";
    private const string ExtractionStage = ".factory-extract-";
    private const string ExtractionJournal = "transaction.json";
    private sealed record PendingExtraction(string Parent, string ParentVersion, string? Child = null, string? Transaction = null);

    private static PendingExtraction? ReadExtractionJournal(string directory, string file)
    {
        var path = Path.Combine(directory, file);
        if (!File.Exists(path)) return null;
        NotLinked(path, 3);
        return JsonSerializer.Deserialize<PendingExtraction>(File.ReadAllText(path), WorkflowDefinition.Json);
    }

    private static void RecoverExtractionParents(string root, string? only = null)
    {
        if (!Directory.Exists(root)) return;
        lock (WorkflowWrites)
        {
            foreach (var stage in Directory.EnumerateDirectories(root, ExtractionStage + "*"))
            {
                var name = Path.GetFileName(stage);
                if (!name.StartsWith(ExtractionStage, StringComparison.Ordinal) ||
                    !Guid.TryParseExact(name[ExtractionStage.Length..], "N", out _)) continue;
                var backup = Path.Combine(stage, "original.json");
                // A remaining next.json means that the replacement rename never happened.
                if (!File.Exists(backup) || !File.Exists(Path.Combine(stage, "next.json"))) continue;
                PendingExtraction? pending;
                try
                {
                    pending = ReadExtractionJournal(stage, ExtractionJournal);
                    if (pending?.Transaction != name || pending.Child == null || !Name().IsMatch(pending.Parent) ||
                        !Name().IsMatch(pending.Child) || only != null && pending.Parent != only ||
                        ReadExtractionJournal(Path.Combine(root, pending.Child), ExtractionMarker) != pending) continue;
                    NotLinked(backup, 3);
                }
                catch (Exception error) when (error is WorkflowException or IOException or UnauthorizedAccessException or JsonException)
                {
                    continue; // Unrecognised evidence is left in place for inspection.
                }

                var parent = Path.Combine(root, pending.Parent, "workflow.json");
                NotLinked(parent, 3);
                if (File.Exists(parent) || new FileInfo(parent).LinkTarget != null) continue;
                // Restore the exact file moved aside, not the preview's copy. Do not
                // replace a path an editor (or another recovery) filled in meantime.
                try { File.Move(backup, parent); }
                catch (IOException) when (!File.Exists(backup) || File.Exists(parent) || new FileInfo(parent).LinkTarget != null) { }
            }
        }
    }

    // A service crash can land between the two publishes. A marked child is not an
    // ordinary workflow until its parent was committed, even after a service restart.
    private static void CheckExtractionMarker(string folder)
    {
        var marker = Path.Combine(folder, ExtractionMarker);
        if (!File.Exists(marker)) return;
        try
        {
            var pending = ReadExtractionJournal(folder, ExtractionMarker);
            if (pending != null && Name().IsMatch(pending.Parent))
            {
                var root = Path.GetDirectoryName(folder)!;
                if (pending.Transaction is { } tx && tx.StartsWith(ExtractionStage, StringComparison.Ordinal) &&
                    Guid.TryParseExact(tx[ExtractionStage.Length..], "N", out _) && pending.Child == Path.GetFileName(folder))
                {
                    var stage = Path.Combine(root, tx);
                    // The atomic parent rename consumes next.json. Keep its journal while
                    // the child still has a marker, so later edits to the parent are irrelevant.
                    if (ReadExtractionJournal(stage, ExtractionJournal) == pending &&
                        File.Exists(Path.Combine(stage, "original.json")) && Missing(Path.Combine(stage, "next.json"))) return;
                }
                var parent = Path.Combine(root, pending.Parent, "workflow.json");
                NotLinked(parent, 3);
                if (File.Exists(parent) && VersionOf(File.ReadAllBytes(parent)) == pending.ParentVersion) return;
            }
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException) { }
        throw new WorkflowException([M("Dieser Subflow stammt aus einer nicht abgeschlossenen Auslagerung. Marker und Parent prüfen, bevor er verwendet wird.",
            "This child belongs to an incomplete extraction. Inspect the marker and parent before using it.")]);

        static bool Missing(string path)
        {
            // Permission errors are not evidence of a consumed file.
            try { File.GetAttributes(path); return false; }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
        }
    }

    internal static SaveResult Extract(string project, string parent, string child, string expectedVersion,
        string parentDraft, string childDraft, IReadOnlySet<string>? models = null, string? sharedRoot = null,
        Action? beforeParent = null, Action? parentAside = null, Action? afterCommit = null)
    {
        lock (WorkflowWrites)
        {
            if (!Name().IsMatch(parent) || !Name().IsMatch(child) || string.IsNullOrEmpty(expectedVersion)) throw UnsafeExtraction();
            var folder = FolderOf(project, parent);
            var childFolder = FolderOf(project, child);
            var parentFile = Path.Combine(folder, "workflow.json");
            var childFile = Path.Combine(childFolder, "workflow.json");
            if (!File.Exists(parentFile)) RecoverExtractionParents(Root(project), parent);
            NotLinked(parentFile, 3);
            NotLinked(childFolder, 2);
            var before = File.ReadAllBytes(parentFile);
            if (VersionOf(before) != expectedVersion) return new(VersionOf(before), [], true);
            if (Directory.Exists(childFolder) || File.Exists(childFolder) ||
                File.Exists(Path.Combine(FolderOf(project, "shared/" + child, sharedRoot), "workflow.json")) || Referenced()) throw new WorkflowException(
                [M($"'{child}' ist bereits belegt oder wird referenziert. Einen anderen Namen wählen.",
                    $"'{child}' already exists or is referenced. Choose another name.")]);

            var source = ParseWorkflow(Encoding.UTF8.GetString(before).TrimStart('\uFEFF'), writing: true);
            var next = ParseWorkflow(parentDraft, writing: true);
            var inner = ParseWorkflow(childDraft, writing: true);
            CheckExtraction(source, next, inner, child);
            var localRoot = Root(project);
            var (resolvedInner, innerFaults) = ResolveFile(childFolder, inner, models, Presets.Roots(childFolder, localRoot, sharedRoot));
            var (resolvedParent, parentFaults) = ResolveFile(folder, next, models, Presets.Roots(folder, localRoot, sharedRoot));
            var (_, references) = Subflows.Resolve(folder, resolvedParent, models, sharedRoot, localRoot, (child, resolvedInner));
            if (innerFaults.Length + parentFaults.Length + references.Length != 0)
                throw new WorkflowException([.. innerFaults, .. parentFaults, .. references]);

            var childBytes = Encode(inner);
            var parentBytes = Encode(next);
            var childMarker = Path.Combine(childFolder, ExtractionMarker);
            var transaction = ExtractionStage + Guid.NewGuid().ToString("N");
            var stage = Path.Combine(localRoot, transaction);
            var markerBytes = JsonSerializer.SerializeToUtf8Bytes(new PendingExtraction(parent, VersionOf(parentBytes), child, transaction), WorkflowDefinition.Json);
            var stageChild = Path.Combine(stage, "child");
            var stageFile = Path.Combine(stage, "next.json");
            var backup = Path.Combine(stage, "original.json");
            var published = false;
            var committed = false;
            var markerRemoved = false;
            try
            {
                Directory.CreateDirectory(stageChild);
                File.WriteAllBytes(Path.Combine(stageChild, "workflow.json"), childBytes);
                File.WriteAllBytes(Path.Combine(stageChild, ExtractionMarker), markerBytes);
                File.WriteAllBytes(stageFile, parentBytes);
                File.WriteAllBytes(Path.Combine(stage, ExtractionJournal), markerBytes);
                // Publish a wholly prepared directory, never write into a directory another editor created.
                Directory.Move(stageChild, childFolder);
                published = true;
                beforeParent?.Invoke();
                NotLinked(parentFile, 3);
                if (!File.ReadAllBytes(parentFile).AsSpan().SequenceEqual(before)) throw StaleExtraction();
                // Rename aside, then check the exact file we displaced. A concurrent new file is never overwritten.
                File.Move(parentFile, backup);
                parentAside?.Invoke();
                if (!File.ReadAllBytes(backup).AsSpan().SequenceEqual(before)) throw StaleExtraction();
                File.Move(stageFile, parentFile);
                committed = true;
                afterCommit?.Invoke();
                markerRemoved = TryDelete(childMarker);
                return new(VersionOf(parentBytes), [], false);
            }
            catch (Exception error) when (error is WorkflowException or IOException or UnauthorizedAccessException)
            {
                var retained = new List<string>();
                if (File.Exists(backup))
                {
                    try { File.Move(backup, parentFile); }
                    catch (Exception restore) when (restore is IOException or UnauthorizedAccessException) { retained.Add(backup); }
                }
                if (published)
                {
                    // Never recursively delete a published directory or remove an edited/referenced child.
                    try
                    {
                        NotLinked(childFile, 3);
                        NotLinked(childMarker, 3);
                        var untouched = Directory.EnumerateFileSystemEntries(childFolder).ToHashSet(StringComparer.Ordinal).SetEquals([childFile, childMarker]) &&
                            File.ReadAllBytes(childFile).AsSpan().SequenceEqual(childBytes) &&
                            File.ReadAllBytes(childMarker).AsSpan().SequenceEqual(markerBytes);
                        if (!untouched || Referenced()) retained.Add(childFolder);
                        else
                        {
                            File.Delete(childFile);
                            File.Delete(childMarker);
                            markerRemoved = true;
                            Directory.Delete(childFolder);
                        }
                    }
                    catch (Exception rollback) when (rollback is WorkflowException or IOException or UnauthorizedAccessException) { retained.Add(childFolder); }
                }
                if (retained.Count > 0) throw new WorkflowException([M(
                    $"Auslagern nicht abgeschlossen. Fremde Arbeit wurde nicht überschrieben; bitte prüfen: {string.Join(", ", retained)}.",
                    $"Extraction did not complete. Other work was not overwritten; inspect: {string.Join(", ", retained)}.")]);
                throw new WorkflowException([M($"Auslagern nicht gespeichert; der neue Subflow wurde nicht beibehalten. {error.Message}",
                    $"Extraction was not saved; the new subflow was not kept. {error.Message}")]);
            }
            finally
            {
                // A published marker still needs its durable evidence, even when removing it failed.
                if (!published || markerRemoved)
                {
                    TryDelete(stageFile);
                    TryDelete(Path.Combine(stage, ExtractionJournal));
                    if (committed) TryDelete(backup);
                }
                TryDelete(Path.Combine(stageChild, "workflow.json"));
                TryDelete(Path.Combine(stageChild, ExtractionMarker));
                TryRemove(stageChild);
                TryRemove(stage);
            }

            bool Referenced() => AllNames(project, sharedRoot).Where(name => name != child).Any(name =>
            {
                var file = Path.Combine(FolderOf(project, name, sharedRoot), "workflow.json");
                NotLinked(file, 3);
                // Conservative even for a draft with invalid JSON; do not shadow or remove a name another file uses.
                return File.ReadAllText(file).Contains(JsonSerializer.Serialize(child), StringComparison.Ordinal);
            });
        }

        static byte[] Encode(WorkflowDefinition definition) =>
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(definition, WorkflowDefinition.FileJson) + "\n");
        static bool TryDelete(string file)
        {
            try { File.Delete(file); return true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        static void TryRemove(string folder) { try { Directory.Delete(folder); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    private static WorkflowException StaleExtraction() => new([M("Der Parent wurde seit der Vorschau geändert. Erneut laden.",
        "The parent changed since the preview. Reload it.")]);

    private static WorkflowException UnsafeExtraction() => new([M("Diese Auslagerung würde den Workflow ändern oder Datenabhängigkeiten verlieren. Den gespeicherten Parent und die Verbindungen prüfen.",
        "This extraction would change the workflow or lose dependencies. Check the saved parent and its connections.")]);

    private static void CheckExtraction(WorkflowDefinition source, WorkflowDefinition next, WorkflowDefinition inner, string child)
    {
        var moved = inner.Blocks.Where(b => b.Type != "exit").ToArray();
        var ids = moved.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var remaining = source.Blocks.Where(b => !ids.Contains(b.Id)).ToArray();
        var retained = remaining.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var added = next.Blocks.Where(b => !retained.Contains(b.Id)).ToArray();
        var exits = inner.Blocks.Where(b => b.Type == "exit").Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var start = inner.Connections.Where(c => c.From == WorkflowDefinition.Start).ToArray();
        if (source.Version != 4 || inner.Version != 4 || ids.Count == 0 || ids.Count != moved.Length || exits.Count == 0 ||
            added is not [var call] || !Same(call, new BlockDefinition { Id = call.Id, Type = "flow", Flow = child, Ports = call.Ports }) ||
            call.Ports == null || !call.Ports.ToHashSet(StringComparer.Ordinal).SetEquals(exits) ||
            !Same(remaining, next.Blocks.Where(b => retained.Contains(b.Id)).ToArray()) ||
            !Same(source.Blocks.Where(b => ids.Contains(b.Id)).ToArray(), moved) ||
            !Same(source, next with { Blocks = source.Blocks, Connections = source.Connections, Layout = source.Layout }) ||
            !Same(new WorkflowDefinition { Version = 4, Repos = source.Repos, Context = source.Context,
                DefaultModelProfile = source.DefaultModelProfile, QuestionsOnSource = source.QuestionsOnSource },
                inner with { Blocks = [], Connections = [], Layout = null, DisplayName = null }) ||
            start is not [{ Port: "next", MaxReturns: null } entry] || !ids.Contains(entry.To) ||
            source.Blocks.Any(b => b.Type == "script") || moved.Any(b => b.Type is "flow" or "end" ||
                System.Text.RegularExpressions.Regex.IsMatch(JsonSerializer.Serialize(b, WorkflowDefinition.Json), @"\bINPUT_[a-z0-9_]+\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
            throw UnsafeExtraction();

        // Expanding just the boundary for comparison does not expose a flattened workflow to execution.
        // Compare executable connections, not the board coordinates of the cut lines.
        var incoming = next.Connections.Where(c => c.To == call.Id).ToArray();
        var outgoing = next.Connections.Where(c => c.From == call.Id).ToArray();
        var leavingChild = inner.Connections.Where(c => exits.Contains(c.To)).ToArray();
        if (incoming.Length == 0 || outgoing.Length == 0 ||
            leavingChild.Any(c => c.MaxReturns != null || c.Port == WorkflowDefinition.ErrorPort) ||
            incoming.Concat(outgoing).Any(c => c.MaxReturns != null || c.Port == WorkflowDefinition.ErrorPort) ||
            !leavingChild.Select(c => c.To).ToHashSet().SetEquals(exits) ||
            !outgoing.Select(c => c.Port).ToHashSet().SetEquals(exits))
            throw UnsafeExtraction();
        var expected = next.Connections.Except(incoming).Except(outgoing)
            .Concat(inner.Connections.Except(start).Except(leavingChild))
            .Concat(incoming.Select(c => c with { To = entry.To }))
            .Concat(leavingChild.SelectMany(c => outgoing.Where(o => o.Port == c.To).Select(o => c with { To = o.To })));
        if (!Edges(source.Connections).SequenceEqual(Edges(expected))) throw UnsafeExtraction();

        var originalBlocks = source.Blocks.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var b in source.Blocks)
        {
            var inside = ids.Contains(b.Id);
            bool Crosses(string reference) => originalBlocks.Contains(reference) && ids.Contains(reference) != inside;
            var reads = (b.Reads ?? []).Concat(b.Shows ?? []).Select(read => read.Split('.')[0]);
            var seesContext = b.Use != null || b.Type == "agent" || b.Type == "wait" && (b.Summarize == true || b.DecisionMode == "agent");
            if (reads.Any(Crosses) || SeesAcrossBoundary(b, seesContext) ||
                Placeholders.Names(JsonSerializer.Serialize(b, WorkflowDefinition.Json)).Select(n => n.Split('.')[0])
                    .Any(n => Crosses(n) || inside && n is "input" or "report"))
                throw UnsafeExtraction();

            bool SeesAcrossBoundary(BlockDefinition block, bool hasImplicitContext) =>
                (block.Join != null || hasImplicitContext) && source.Connections.Any(c => c.To == block.Id &&
                    c.From != WorkflowDefinition.Start && ids.Contains(c.From) != inside) ||
                hasImplicitContext && (block.Reads?.Length ?? 0) == 0 && source.Blocks.Any(other => ids.Contains(other.Id) != inside);
        }
        if (Placeholders.Names(source.Context).Select(n => n.Split('.')[0]).Any(n => originalBlocks.Contains(n) || n is "input" or "report") ||
            source.Connections.Where(c => ids.Contains(c.From)).GroupBy(c => (c.From, c.Port)).Any(g => g.Count() > 1))
            throw UnsafeExtraction();

        static IEnumerable<(string, string, string, int?)> Edges(IEnumerable<ConnectionDefinition> edges) =>
            edges.Select(c => (c.From, c.Port, c.To, c.MaxReturns)).Order();
        static bool Same<T>(T a, T b) => JsonSerializer.Serialize(a, WorkflowDefinition.Json) == JsonSerializer.Serialize(b, WorkflowDefinition.Json);
    }
}
