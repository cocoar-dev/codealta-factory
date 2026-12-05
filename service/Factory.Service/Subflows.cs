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

    private static IEnumerable<BlockDefinition> FlowBlocks(WorkflowDefinition definition) =>
        definition.Blocks.Where(b => b.Type == "flow" && b.Flow is { Length: > 0 } name && WorkflowFiles.Name().IsMatch(name));

    public static string[] ExitsOf(WorkflowDefinition definition) => definition.Blocks.Where(b => b.Type == "exit").Select(b => b.Id).ToArray();

    // What is wrong with the subflows a workflow uses, through all levels: one that is missing or has faults, ports
    // that are not its exits, a workflow that comes back to itself, and more than five levels.
    public static Message[] Errors(string folder, WorkflowDefinition definition, IReadOnlySet<string>? modelProfiles = null)
    {
        var errors = new List<Message>();
        Check(Root(folder), definition, [Path.GetFileName(Path.GetFullPath(folder))], errors, modelProfiles);
        return errors.Distinct().ToArray();
    }

    private static void Check(string root, WorkflowDefinition definition, List<string> chain, List<Message> errors, IReadOnlySet<string>? modelProfiles)
    {
        foreach (var block in FlowBlocks(definition))
        {
            var name = block.Flow!;
            if (chain.Contains(name))
            {
                var loop = string.Join(" → ", [.. chain, name]);
                errors.Add(M($"{block.Id}: Die Subflows kommen auf sich selbst zurück: {loop}.", $"{block.Id}: the subflows come back to themselves: {loop}."));
                continue;
            }
            if (chain.Count >= Depth)
            {
                errors.Add(M($"{block.Id}: Subflows sind höchstens {Depth} Ebenen tief.", $"{block.Id}: subflows are at most {Depth} levels deep."));
                continue;
            }
            var folder = Path.Combine(root, name);
            if (!File.Exists(Path.Combine(folder, "workflow.json")))
            {
                errors.Add(M($"{block.Id}: Den Workflow '{name}' gibt es nicht.", $"{block.Id}: there is no workflow '{name}'."));
                continue;
            }
            var (inner, faults, _, _) = WorkflowFiles.ReadFolder(folder, modelProfiles);
            if (faults.Length > 0)
                errors.Add(M($"{block.Id}: Der Subflow '{name}' hat Fehler.", $"{block.Id}: the subflow '{name}' has faults."));
            var exits = ExitsOf(inner);
            if (exits.Length == 0)
                errors.Add(M($"{block.Id}: Der Workflow '{name}' hat keinen Ausgang und kann kein Subflow sein.", $"{block.Id}: the workflow '{name}' has no exit and cannot be a subflow."));
            else if (!exits.Order().SequenceEqual((block.Ports ?? []).Order()))
                errors.Add(M($"{block.Id}: Die Ports sind die Ausgänge von '{name}': {string.Join(", ", exits)}.",
                    $"{block.Id}: the ports are the exits of '{name}': {string.Join(", ", exits)}."));
            Check(root, inner, [.. chain, name], errors, modelProfiles);
        }
    }

    // The workflow with every subflow put in. A workflow that is run on its own ends at an exit as at the end.
    public static WorkflowDefinition Expand(string folder, WorkflowDefinition definition)
    {
        var expanded = Insert(Root(folder), definition);
        var exits = ExitsOf(expanded);
        return exits.Length == 0 ? expanded
            : expanded with { Connections = [.. expanded.Connections, .. exits.Select(exit => new ConnectionDefinition(exit, "next", WorkflowDefinition.End))] };
    }

    private static WorkflowDefinition Insert(string root, WorkflowDefinition definition)
    {
        foreach (var flow in FlowBlocks(definition).ToList())
            definition = Insert(definition, flow, Insert(root, WorkflowFiles.ReadFolder(Path.Combine(root, flow.Flow!)).Definition), flow.Flow!);
        return definition;
    }

    private static WorkflowDefinition Insert(WorkflowDefinition outer, BlockDefinition flow, WorkflowDefinition inner, string name)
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
        connections.AddRange(inner.Connections.Where(c => c.From != WorkflowDefinition.Start)
            .SelectMany(c => Targets(c.To).Select(to => new ConnectionDefinition(prefix + c.From, c.Port, to))));

        var blocks = inner.Blocks.Where(b => b.Type != "exit").Select(b => b with
        {
            Id = prefix + b.Id,
            // What the subflow tells its agents, and the model it gives them, stay with its agents.
            Prompt = b.Type == "agent" && !string.IsNullOrWhiteSpace(inner.Context) ? inner.Context + "\n\n" + b.Prompt : b.Prompt,
            ModelProfile = b.Type == "agent" && b.ModelProfile == null && b.Model == null && b.Tier == null ? inner.DefaultModelProfile : b.ModelProfile,
        }).ToArray();

        var shown = inner with { Blocks = inner.Blocks.Select(b => b with { Script = null }).ToArray() };
        var groups = (outer.Groups ?? [])
            .Select(g => g with { Blocks = g.Blocks.Where(b => b != flow.Id).ToArray() }).Where(g => g.Blocks.Length > 0)
            .Concat((inner.Groups ?? []).Select(g => g with { Id = prefix + g.Id, Blocks = g.Blocks.Select(b => prefix + b).ToArray() }))
            .Append(new GroupDefinition { Id = flow.Id, Label = inner.DisplayName ?? name, Blocks = blocks.Select(b => b.Id).ToArray(), Collapsed = true, Flow = name, Definition = shown })
            .ToArray();

        return outer with
        {
            Blocks = [.. outer.Blocks.Where(b => b.Id != flow.Id), .. blocks],
            Connections = connections.Distinct().ToArray(),
            Groups = groups,
        };
    }
}
