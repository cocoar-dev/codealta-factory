namespace Factory.Service;

// What the Factory tells every agent of a run before its task: that it works in a workflow of the CodeAlta Factory,
// which one, and where; and, when Quality gates follow it, that they check its work, so that it does not run them too.
public static class Briefing
{
    // The connections that lead back: walking the workflow from the start, to a block on the way that led to them.
    public static HashSet<ConnectionDefinition> LoopsOf(WorkflowDefinition definition)
    {
        var next = definition.Connections.GroupBy(c => c.From).ToDictionary(g => g.Key, g => g.ToList());
        var back = new HashSet<ConnectionDefinition>();
        var done = new HashSet<string>();
        var onWay = new HashSet<string>();
        void Walk(string id)
        {
            onWay.Add(id);
            foreach (var c in next.GetValueOrDefault(id) ?? [])
            {
                if (onWay.Contains(c.To)) back.Add(c);
                else if (!done.Contains(c.To)) Walk(c.To);
            }
            onWay.Remove(id);
            done.Add(id);
        }
        foreach (var id in new[] { WorkflowDefinition.Start }.Concat(definition.Blocks.Select(b => b.Id)))
            if (!done.Contains(id)) Walk(id);
        return back;
    }

    // The Quality gates blocks that check the work of a block: those a way forward from it reaches, not by a loop
    // back and not past another Quality gates block.
    public static IReadOnlyList<BlockDefinition> GatesAfter(WorkflowDefinition definition, string blockId)
    {
        var loops = LoopsOf(definition);
        var found = new List<BlockDefinition>();
        var seen = new HashSet<string> { blockId };
        var queue = new Queue<string>([blockId]);
        while (queue.Count > 0)
        {
            foreach (var c in definition.Connections.Where(c => c.From == queue.Peek() && !loops.Contains(c)))
            {
                if (!seen.Add(c.To) || c.To == WorkflowDefinition.End) continue;
                var target = definition.Blocks.FirstOrDefault(b => b.Id == c.To);
                if (target == null) continue;
                if (target.Type == "checks") found.Add(target);
                else queue.Enqueue(c.To);
            }
            queue.Dequeue();
        }
        return found;
    }

    // name: the name of the workflow, such as feature; round: counted from 0.
    public static string Of(WorkflowDefinition definition, string name, string runId, string blockId, int round, string language)
    {
        var german = language == "de";
        var title = definition.DisplayName ?? name;
        var text = german
            ? $"Du arbeitest in einem Workflow der CodeAlta Factory: „{title}“ ({name}), Lauf {runId}, Baustein {blockId}, Runde {round + 1}. Der Workflow legt fest, was vor und nach dir geschieht: Erledige deinen Teil, nicht mehr."
            : $"You work in a workflow of the CodeAlta Factory: “{title}” ({name}), run {runId}, block {blockId}, round {round + 1}. The workflow decides what happens before and after you: do your part, no more.";
        var gates = GatesAfter(definition, blockId);
        if (gates.Count == 0) return text;
        var blocks = string.Join(german ? " und " : " and ", gates.Select(g => g.Id));
        var checks = string.Join(", ", gates.SelectMany(g => g.Checks ?? []).Select(c => c.Name));
        var where = definition.Worktree == true ? (german ? "im Worktree" : "in the worktree") : (german ? "im Projekt" : "in the project");
        text += "\n\n" + (german
            ? $"Nach dir {(gates.Count == 1 ? "prüft der Baustein" : "prüfen die Bausteine")} {blocks} die Arbeit {where}: {checks}. Führe diese Prüfungen nicht selbst aus; führe beim Arbeiten nur die Tests aus, die du brauchst."
            : $"After you, the block{(gates.Count == 1 ? "" : "s")} {blocks} check{(gates.Count == 1 ? "s" : "")} the work {where}: {checks}. Do not run these checks yourself; run only the tests you need while you work.");
        // Where a failed check leads back to this block, it comes back with the output of that check.
        if (gates.Any(g => definition.Connections.Any(c => c.From == g.Id && c.Port == "fail" && c.To == blockId)))
            text += german ? " Scheitert eine Prüfung, kommst du mit ihrer Ausgabe zurück." : " If a check fails, you come back with its output.";
        return text;
    }
}
