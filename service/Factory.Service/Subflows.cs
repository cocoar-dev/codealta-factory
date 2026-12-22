using Factory.Contracts;

namespace Factory.Service;

// A block of type "flow" runs another workflow of the project, whose blocks of type "exit" are the ports of the block.
// When a run starts, the subflow is put into the workflow: its blocks get the id of the flow block as a prefix
// (gates.build), a connection into the flow block leads to where the subflow starts, and a connection of the subflow to
// an exit leads to where that port of the flow block leads. Elsa, the round limit, restarts, retries and the report
// then see ordinary blocks.
public static class Subflows
{
    public const int Depth = 5;

    private static Message M(string de, string en) => new(de, en);

    private static string Root(string folder) => Path.GetDirectoryName(Path.GetFullPath(folder))!;

    private static bool IsInShared(string folder, string? sharedRoot)
    {
        if (sharedRoot == null) return false;
        var root = Path.TrimEndingDirectorySeparator(Root(folder));
        var shared = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sharedRoot));
        return string.Equals(root, shared, StringComparison.OrdinalIgnoreCase);
    }

    // Resolves a subflow reference: "shared/<name>" looks in sharedRoot; a plain "<name>" checks localRoot first and
    // falls back to sharedRoot so a project can override a shared subflow locally.
    private static (string Folder, string Key) Resolve(string localRoot, string? sharedRoot, string flowRef)
    {
        if (flowRef.StartsWith("shared/", StringComparison.Ordinal))
        {
            var shortName = flowRef["shared/".Length..];
            var shared = sharedRoot ?? WorkflowFiles.DefaultSharedRoot();
            return (Path.Combine(shared, shortName), "shared/" + shortName);
        }
        var local = Path.Combine(localRoot, flowRef);
        if (File.Exists(Path.Combine(local, "workflow.json"))) return (local, flowRef);
        var fallbackRoot = sharedRoot ?? WorkflowFiles.DefaultSharedRoot();
        var fallback = Path.Combine(fallbackRoot, flowRef);
        if (File.Exists(Path.Combine(fallback, "workflow.json"))) return (fallback, "shared/" + flowRef);
        return (local, flowRef);
    }

    private static IEnumerable<BlockDefinition> FlowBlocks(WorkflowDefinition definition) =>
        definition.Blocks.Where(b => b.Type == "flow" && b.Flow is { Length: > 0 } name && WorkflowFiles.IsFlowReference(name));

    public static string[] ExitsOf(WorkflowDefinition definition) => definition.Blocks.Where(b => b.Type == "exit").Select(b => b.Id).ToArray();

    // What is wrong with the subflows a workflow uses, through all levels: one that is missing or has faults, ports
    // that are not its exits, a workflow that comes back to itself, more than five levels, and a repository it works in
    // that the workflow at the top does not have: the subflows work in the repositories of that one.
    public static Message[] Errors(string folder, WorkflowDefinition definition, IReadOnlySet<string>? modelProfiles = null, string? sharedRoot = null, string? localRoot = null)
    {
        var errors = new List<Message>();
        var ownName = Path.GetFileName(Path.GetFullPath(folder));
        var ownKey = IsInShared(folder, sharedRoot) ? "shared/" + ownName : ownName;
        Check(localRoot ?? Root(folder), sharedRoot, definition, [ownKey], errors, modelProfiles, (definition.Repos ?? []).Select(r => r.Name).ToHashSet());
        return errors.Distinct().ToArray();
    }

    private static void Check(string root, string? sharedRoot, WorkflowDefinition definition, List<string> chain, List<Message> errors, IReadOnlySet<string>? modelProfiles,
        IReadOnlySet<string> repos)
    {
        foreach (var block in FlowBlocks(definition))
        {
            var name = block.Flow!;
            var (folder, key) = Resolve(root, sharedRoot, name);
            if (chain.Contains(key))
            {
                var loop = string.Join(" → ", [.. chain, key]);
                errors.Add(M($"{block.Id}: Die Subflows kommen auf sich selbst zurück: {loop}.", $"{block.Id}: the subflows come back to themselves: {loop}."));
                continue;
            }
            if (chain.Count >= Depth)
            {
                errors.Add(M($"{block.Id}: Subflows sind höchstens {Depth} Ebenen tief.", $"{block.Id}: subflows are at most {Depth} levels deep."));
                continue;
            }
            if (!File.Exists(Path.Combine(folder, "workflow.json")))
            {
                errors.Add(M($"{block.Id}: Den Workflow '{name}' gibt es nicht.", $"{block.Id}: there is no workflow '{name}'."));
                continue;
            }
            var (inner, faults, _, _) = WorkflowFiles.ReadFolder(folder, modelProfiles, Presets.Roots(folder, root, sharedRoot));
            if (faults.Length > 0)
                errors.Add(M($"{block.Id}: Der Subflow '{name}' hat Fehler.", $"{block.Id}: the subflow '{name}' has faults."));
            var exits = ExitsOf(inner);
            if (exits.Length == 0)
                errors.Add(M($"{block.Id}: Der Workflow '{name}' hat keinen Ausgang und kann kein Subflow sein.", $"{block.Id}: the workflow '{name}' has no exit and cannot be a subflow."));
            else if (!exits.Order().SequenceEqual((block.Ports ?? []).Order()))
                errors.Add(M($"{block.Id}: Die Ports sind die Ausgänge von '{name}': {string.Join(", ", exits)}.",
                    $"{block.Id}: the ports are the exits of '{name}': {string.Join(", ", exits)}."));
            foreach (var repo in inner.Blocks.SelectMany(inner.ReposNamed).Distinct().Where(r => !repos.Contains(r)))
                errors.Add(M($"{block.Id}: Der Subflow '{name}' arbeitet im Repository '{repo}', das dieser Workflow nicht hat.",
                    $"{block.Id}: the subflow '{name}' works in the repository '{repo}', which this workflow does not have."));
            Check(root, sharedRoot, inner, [.. chain, key], errors, modelProfiles, repos);
        }
    }

    // The workflow with every subflow put in. A workflow that is run on its own ends at an exit as at the end.
    public static WorkflowDefinition Expand(string folder, WorkflowDefinition definition, string? sharedRoot = null, string? localRoot = null)
    {
        var expanded = Insert(localRoot ?? Root(folder), sharedRoot, definition);
        var exits = ExitsOf(expanded);
        return exits.Length == 0 ? expanded
            : expanded with { Connections = [.. expanded.Connections, .. exits.Select(exit => new ConnectionDefinition(exit, "next", WorkflowDefinition.End))] };
    }

    private static WorkflowDefinition Insert(string root, string? sharedRoot, WorkflowDefinition definition)
    {
        foreach (var flow in FlowBlocks(definition).ToList())
        {
            var (folder, _) = Resolve(root, sharedRoot, flow.Flow!);
            var written = WorkflowFiles.ReadFolder(folder, presets: Presets.Roots(folder, root, sharedRoot)).Definition;
            definition = Insert(definition, flow, Insert(root, sharedRoot, written), flow.Flow!, written.Blocks.Select(b => b.Id).ToArray());
        }
        return definition;
    }

    // own: the ids of the blocks the subflow was written with, its flow blocks and exits included. A name of a block in
    // a placeholder or in reads that is one of them, or a block inside one of its flow blocks, is the subflow's own and
    // gets the prefix, even where the enclosing workflow has a block of the same name; its own check refuses any other.
    private static WorkflowDefinition Insert(WorkflowDefinition outer, BlockDefinition flow, WorkflowDefinition inner, string name, string[] own)
    {
        var prefix = flow.Id + ".";
        var exits = ExitsOf(inner).ToHashSet();
        var entries = inner.Connections.Where(c => c.From == WorkflowDefinition.Start).Select(c => c.To).ToArray();

        // Where a connection of the subflow leads: to a block inside it, to the end, or through an exit to where that
        // port of the flow block leads outside.
        IEnumerable<string> Targets(string target) =>
            target == WorkflowDefinition.End ? [target]
            : exits.Contains(target) ? outer.Connections.Where(c => c.From == flow.Id && c.Port == target).Select(c => c.To)
            : [prefix + target];

        var connections = new List<ConnectionDefinition>();
        foreach (var c in outer.Connections.Where(c => c.From != flow.Id))
        {
            if (c.To != flow.Id) connections.Add(c);
            else connections.AddRange(entries.SelectMany(Targets).Select(to => c with { To = to }));
        }
        // The collapsed run view draws exit lines in the outer coordinate system.
        // Keep their reviewed path, never the subflow's local bend coordinates.
        foreach (var c in inner.Connections.Where(c => c.From != WorkflowDefinition.Start))
        {
            if (exits.Contains(c.To))
                connections.AddRange(outer.Connections.Where(o => o.From == flow.Id && o.Port == c.To)
                    .Select(o => o with { From = prefix + c.From, Port = c.Port, MaxReturns = o.MaxReturns ?? c.MaxReturns }));
            else
                connections.AddRange(Targets(c.To).Select(to => new ConnectionDefinition(prefix + c.From, c.Port, to) { MaxReturns = c.MaxReturns }));
        }
        // The error port of the flow block is that of every block of the subflow that can fail and has none of its own.
        foreach (var error in outer.Connections.Where(c => c.From == flow.Id && c.Port == WorkflowDefinition.ErrorPort))
            connections.AddRange(inner.Blocks.Where(b => WorkflowDefinition.CanFail(b) && !inner.Connects(b.Id, WorkflowDefinition.ErrorPort))
                .Select(b => error with { From = prefix + b.Id }));

        string Read(string read) => own.Any(id => read == id || read.StartsWith(id + ".", StringComparison.Ordinal)) ? prefix + read : read;
        var blocks = inner.Blocks.Where(b => b.Type != "exit").Select(b => b with
        {
            Id = prefix + b.Id,
            // References to local outputs follow the block ids into the enclosing workflow.
            Reads = b.Reads?.Select(Read).ToArray(),
            Body = b.Body == null ? null : Placeholders.Rebase(b.Body, prefix, own),
            Args = b.Args == null ? null : Placeholders.Rebase(b.Args, prefix, own),
            PullRequest = b.PullRequest == null ? null : Placeholders.Rebase(b.PullRequest, prefix, own),
            Head = b.Head == null ? null : Placeholders.Rebase(b.Head, prefix, own),
            // What the subflow tells its agents, and the model it gives them, stay with its agents.
            Prompt = (b.Type == "agent" || b.DecisionMode == "agent") && !string.IsNullOrWhiteSpace(inner.Context) ? inner.Context + "\n\n" + b.Prompt : b.Prompt,
            ModelProfile = (b.Type == "agent" || b.DecisionMode == "agent") && b.ModelProfile == null && b.Model == null && b.Tier == null ? inner.DefaultModelProfile : b.ModelProfile,
        }).ToArray();

        var shown = inner with { Blocks = inner.Blocks.Select(b => b with { Script = null }).ToArray() };
        // A subflow that leads straight to an exit leaves no block behind, and nothing to open.
        var subflows = (outer.Subflows ?? [])
            .Concat((inner.Subflows ?? []).Select(s => s with { Id = prefix + s.Id, Blocks = s.Blocks.Select(b => prefix + b).ToArray() }))
            .Concat(blocks.Length == 0 ? [] : [new SubflowDefinition
            {
                Id = flow.Id, Label = inner.DisplayName ?? name, DisplayLabel = flow.Label,
                Description = flow.Description, Appearance = flow.Appearance,
                Blocks = blocks.Select(b => b.Id).ToArray(), Flow = name, Definition = shown
            }])
            .ToArray();

        return outer with
        {
            Blocks = [.. outer.Blocks.Where(b => b.Id != flow.Id), .. blocks],
            Connections = connections.DistinctBy(c => (c.From, c.Port, c.To)).ToArray(),
            Subflows = subflows,
        };
    }
}
