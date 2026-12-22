namespace Factory.Service;

// What the Factory tells every agent of a run before its task: that it works in a workflow of the CodeAlta Factory,
// which one, and where; and, when the workflow says it runs the checks itself, that the agent does not run them too.
// That is the workflow's word, not read from its ways: which way a run takes after an agent is decided later.
public static class Briefing
{
    // The checks of the Quality gates blocks of a workflow, each name with its command and the repository it runs in once.
    public static IReadOnlyList<(string Name, string Command, string? Repo)> ChecksOf(WorkflowDefinition definition) =>
        definition.Blocks.Where(b => b.Type == "checks").SelectMany(b => (b.Checks ?? []).Select(c => (c.Name, c.Command, b.Repo))).Distinct().ToList();

    // name: the name of the workflow, such as feature; round: counted from 0.
    public static string Of(WorkflowDefinition definition, string name, string runId, string blockId, int round, string language, bool rootRunsChecks = false)
    {
        var german = language == "de";
        var title = definition.DisplayName ?? name;
        var text = german
            ? $"Du arbeitest in einem Workflow der CodeAlta Factory: „{title}“ ({name}), Lauf {runId}, Baustein {blockId}, Runde {round + 1}. Der Workflow legt fest, was vor und nach dir geschieht: Erledige deinen Teil, nicht mehr."
            : $"You work in a workflow of the CodeAlta Factory: “{title}” ({name}), run {runId}, block {blockId}, round {round + 1}. The workflow decides what happens before and after you: do your part, no more.";
        if (!rootRunsChecks && definition.RunsChecks != true) return text;
        var checks = ChecksOf(definition);
        var named = checks.Count == 0 ? "" : ": " + string.Join(", ", checks.Select(c => c.Repo == null ? $"{c.Name} (`{c.Command}`)"
            : german ? $"{c.Name} (`{c.Command}`, im Repository {c.Repo})" : $"{c.Name} (`{c.Command}`, in the repository {c.Repo})"));
        text += "\n\n" + (german
            ? (checks.Count == 0 ? "Dieser Workflow führt die Prüfungen der Arbeit selbst aus, etwa Build, Lint und Test-Suiten." : $"Dieser Workflow führt die Prüfungen der Arbeit selbst aus{named}.")
              + " Führe sie nicht selbst aus, auch nicht am Ende zur Bestätigung; führe beim Arbeiten nur die Tests aus, die du schreibst oder änderst."
            : (checks.Count == 0 ? "This workflow runs the checks of the work itself, such as its build, lint and test suites." : $"This workflow runs the checks of the work itself{named}.")
              + " Do not run them yourself, not even at the end to confirm; while you work, run only the tests you write or change.");
        // Where a failed check leads back to this block, it comes back with the output of that check.
        if (definition.Blocks.Any(b => b.Type == "checks" && definition.Connections.Any(c => c.From == b.Id && c.Port == "fail" && c.To == blockId)))
            text += german ? " Scheitert eine Prüfung, kommst du mit ihrer Ausgabe zurück." : " If a check fails, you come back with its output.";
        return text;
    }
}
