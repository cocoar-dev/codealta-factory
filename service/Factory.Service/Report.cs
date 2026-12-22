using System.Text;
using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

// The completion report of a run. It says what the blocks reported and what the service saw itself:
// an agent's summary is its own word, the exit code of a command is a fact.
public static class CompletionReport
{
    private static Message M(string de, string en) => new(de, en);

    // What an agent block with "report" is asked for besides its summary, and the heading each gets.
    public static readonly (string Field, Message Heading)[] Facts =
    [
        ("rootCause", M("Ursache", "Root cause")), ("fixLocation", M("Ort und Art des Fixes", "Fix location and scope")),
        ("changedFiles", M("Geänderte Dateien", "Changed files")), ("checks", M("Vom Agenten gemeldete Prüfungen", "Checks the agent reports")),
        ("missingPrerequisites", M("Offene Prüfungen und Voraussetzungen", "Outstanding checks and prerequisites")),
        ("upstreamFollowUp", M("Upstream-Nacharbeit", "Upstream follow-up"))
    ];

    public static readonly Message Instructions = M(
        "Für den Abschlussbericht ergänze im JSON-Block, was zutrifft: rootCause, fixLocation (Repository oder Komponente, lokaler Workaround oder Upstream-Fix), upstreamFollowUp, changedFiles, checks (nur was du ausgeführt hast: Befehl und Ergebnis) und missingPrerequisites (was nicht geprüft werden konnte), je als Text oder Liste von Texten. Gib committed und pushed nur bei bekanntem Stand als Boolean an. Der Bericht kann auf GitHub erscheinen: keine Secrets, keine absoluten Pfade dieses Rechners, keine langen Logs.",
        "For the completion report, add to the JSON block what applies: rootCause, fixLocation (repository or component, local workaround or upstream fix), upstreamFollowUp, changedFiles, checks (only what you ran: the command and its outcome) and missingPrerequisites (what could not be checked), each as a text or a list of texts. Give committed and pushed as booleans only when you know them. The report can appear on GitHub: no secrets, no absolute paths of this computer, no long logs.");

    private static string[] Lines(JsonElement value) => (value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()],
        JsonValueKind.Array => value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()).ToArray(),
        _ => []
    }).Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => line!).ToArray();

    // rows: the latest finished execution of every block, in the order they ended. repos: the further repositories of the run.
    public static RunReport Of(RunRow run, WorkflowDefinition definition, IReadOnlyList<BlockRow> rows, IReadOnlyList<RunRepo>? repos = null,
        IReadOnlyDictionary<string, string>? inputs = null, Func<BlockRow, InvocationMeasure?>? invocation = null)
    {
        var source = RunEngine.SourceOf(run);
        var sections = new List<ReportSection>();
        void Add(Message heading, params string[] lines)
        {
            if (lines.Length > 0) sections.Add(new(heading, lines));
        }
        // A result the run carried over from the run it continues says so, and the id its block had when it was another.
        Message At(Message heading, BlockRow row) => row.CarriedFrom == null ? new($"{heading.De} · {row.BlockId}", $"{heading.En} · {row.BlockId}")
            : RunEngine.MadeOf(row)?.Was is { } was
                ? new($"{heading.De} · {row.BlockId} (übernommen aus Lauf {row.CarriedFrom}, war '{was}')", $"{heading.En} · {row.BlockId} (carried over from run {row.CarriedFrom}, was '{was}')")
                : new($"{heading.De} · {row.BlockId} (übernommen aus Lauf {row.CarriedFrom})", $"{heading.En} · {row.BlockId} (carried over from run {row.CarriedFrom})");

        Add(M("Workflow", "Workflow"), definition.DisplayName ?? run.Workflow);
        if (source is { Kind: not "text" }) Add(M("Quelle", "Source"), source.Url == null ? $"{source.Id} · {source.Title}" : $"{source.Title} ({source.Url})");
        Add(M("Auftrag", "Task"), run.Task);
        Add(M("Eingaben", "Inputs"), (inputs ?? RunEngine.InputsOf(run)).Where(i => i.Value.Length > 0).Select(i => $"{i.Key} = {i.Value}").ToArray());
        if (run.Outcome is "stopped" or "failed") Add(M("Ergebnis", "Outcome"), run.Outcome == "stopped" ? M("angehalten", "stopped").In(run.Language) : M("gescheitert", "failed").In(run.Language));
        if (run.TargetCommit != null) Add(M("Basis", "Base"), $"{run.TargetBranch} · {run.TargetCommit}");
        if (run.Worktree != null) Add(WorktreeHeading, run.Worktree);
        // What a person agreed to when continuing the run: a merge of this run did not check these gates.
        if (RunEngine.WalkOf(run)?.SkippedGates is { Length: > 0 } skipped)
            Add(M("Beim Fortsetzen übersprungene Gates", "Gates skipped when continuing"), skipped.Select(gate => M(
                $"{gate}: Der Token passierte es ohne eigenes Ergebnis, das seinen Port nahm, wie eine Person beim Fortsetzen von Lauf {run.Continues} bestätigt hat; ein Merge prüft es nicht, solange dieser Lauf es nicht selbst laufen ließ.",
                $"{gate}: the token passed it without a result of its own that took its port, as a person agreed when continuing run {run.Continues}; a merge does not check it unless this run ran it itself.").In(run.Language)).ToArray());
        Add(M("Repositorys", "Repositories"), (repos ?? []).Select(r => r.TargetCommit == null ? $"{r.Name}: {r.TargetBranch}" : $"{r.Name}: {r.TargetBranch} · {r.TargetCommit}").ToArray());
        Add(RepoFoldersHeading, (repos ?? []).Select(r => r.Worktree == null ? $"{r.Name}: {r.Directory}" : $"{r.Name}: {r.Directory} → {r.Worktree}").ToArray());
        foreach (var row in rows)
        {
            var block = definition.Block(row.BlockId);
            // A carried result is what its block was when it gave it; of a block that changed since, the command of today is not its.
            var made = RunEngine.MadeOf(row);
            var type = made?.Type ?? block.Type;
            using var output = JsonDocument.Parse(row.Output ?? "null");
            var result = output.RootElement;
            if (block.Type == "flow" && invocation?.Invoke(row) is { } measure)
            {
                var elapsed = measure.Seconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                var human = measure.HumanWaitSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                var locked = measure.LockWaitSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                var lines = new List<string>
                {
                    M($"{elapsed} s gesamt · {human} s auf Menschen · {locked} s auf Sperren",
                      $"{elapsed} s elapsed · {human} s awaiting people · {locked} s awaiting locks").In(run.Language)
                };
                if (row.Port != null) lines.Add($"→ {row.Port}");
                if (measure.Usage is { } usage)
                {
                    lines.Add(M($"{usage.InputTokens} Eingabe- und {usage.OutputTokens} Ausgabe-Tokens",
                        $"{usage.InputTokens} input and {usage.OutputTokens} output tokens").In(run.Language));
                    lines.AddRange(InvocationMeasurements.Costs([usage]).Select(cost =>
                        $"{cost.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} {cost.Key}"));
                }
                if (result.ValueKind == JsonValueKind.Object)
                {
                    if (result.TryGetProperty("summary", out var returned)) lines.AddRange(Lines(returned));
                    foreach (var (field, heading) in Facts)
                        if (result.TryGetProperty(field, out var fact)) lines.AddRange(Lines(fact).Select(line => $"{heading.In(run.Language)}: {line}"));
                }
                Add(At(M("Subflow", "Subflow"), row), lines.ToArray());
                continue;
            }
            if (type is "command" or "git" or "github")
            {
                var code = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("exitCode", out var exit) ? exit.GetRawText() : "?";
                var line = made?.Changed == true ? null : type == "command" ? block.Command : (type == "git" ? "git " : "gh ") + block.Args;
                Add(At(M("Kommando", "Command"), row), line == null ? $"→ Exit {code}" : $"{line} → Exit {code}");
                continue;
            }
            if (type == "checks" && result.ValueKind == JsonValueKind.Object && result.TryGetProperty("checks", out var ran))
            {
                if (CheckedRevision.From(result) is { } code)
                {
                    Add(At(code.Changed ? M("Git-Stand bei den Prüfungen geändert", "Git changed during checks") : M("Geprüfter Git-Baum", "Checked tree"), row),
                        $"{code.Tree} · HEAD {code.Head ?? "—"}");
                }
                Add(At(M("Prüfungen", "Checks"), row), ran.EnumerateArray().Select(check =>
                {
                    var status = check.GetProperty("status").GetString();
                    return check.GetProperty("name").GetString() + (status == "pass" ? " ✓" : status == "fail" ? " ✗" : " –");
                }).ToArray());
                continue;
            }
            // What the run ended as is said above.
            if (type == "end") continue;
            if (type == "exit")
            {
                Add(M("Ausgang", "Exit"), [row.BlockId]);
                continue;
            }
            if (type == "wait")
            {
                var note = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("note", out var said) && said.ValueKind == JsonValueKind.String ? said.GetString() : null;
                // The actor recorded with the port, including delegated and skipped decisions.
                var by = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("by", out var who) && who.ValueKind == JsonValueKind.Object
                    && who.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String ? kind.GetString() : null;
                var chosen = (by switch
                {
                    "canvas" => M($"{row.Port} (im Canvas)", $"{row.Port} (in the canvas)"),
                    "alta" => M($"{row.Port} (mit alta factory decide)", $"{row.Port} (with alta factory decide)"),
                    "agent" => M($"{row.Port} (von der Session eines Agenten)", $"{row.Port} (by the session of an agent)"),
                    "delegated" => M($"{row.Port} (Abnahme durch einen Agenten)", $"{row.Port} (delegated to an agent)"),
                    "skip" => M($"{row.Port} (Entscheidung übersprungen)", $"{row.Port} (decision skipped)"),
                    _ => Message.Same(row.Port!)
                }).In(run.Language);
                Add(At(M("Entscheidung", "Decision"), row), string.IsNullOrWhiteSpace(note) ? chosen : $"{chosen}: {note}");
                continue;
            }
            if (result.ValueKind != JsonValueKind.Object) continue;
            if (type == "merge" && result.TryGetProperty("verification", out var verification))
            {
                var proof = verification.Deserialize<MergeModule.Verification>(WorkflowDefinition.Json)!;
                var heading = proof.Matches ? M("PR entspricht dem geprüften Git-Baum", "PR matches the checked tree")
                    : M("Keine passenden Prüfungen für den PR", "PR has no matching checks");
                var steps = string.Join(" → ", proof.Path.Select(s => $"{s.Block} #{s.Round + 1} ({s.Port})"));
                var merged = result.TryGetProperty("mergeCommit", out var commit) ? commit.GetString() : null;
                var lines = proof.Gates.Select(g => $"{g.Block} #{g.Round + 1} · {(g.Passed ? "✓" : "✗")} {g.Tree ?? "—"}").ToList();
                if (steps.Length > 0) lines.Add(steps);
                lines.Add($"PR HEAD {proof.Head ?? "—"} · {proof.Tree ?? "—"}");
                if (merged != null) lines.Add($"Merge commit {merged}");
                Add(At(heading, row), lines.ToArray());
            }
            if (result.TryGetProperty("summary", out var summary)) Add(At(M("Ergebnis", "Result"), row), [.. Lines(summary), .. row.Port is null or "next" ? Array.Empty<string>() : [$"→ {row.Port}"]]);
            foreach (var (field, heading) in Facts)
                if (result.TryGetProperty(field, out var fact)) Add(At(heading, row), Lines(fact));
            var git = new[] { ("committed", "Commit"), ("pushed", "Push") }
                .Where(f => result.TryGetProperty(f.Item1, out var known) && known.ValueKind is JsonValueKind.True or JsonValueKind.False)
                .Select(f => (f.Item2, Yes: result.GetProperty(f.Item1).GetBoolean())).ToArray();
            if (git.Length > 0)
                sections.Add(new(At(M("Git-Stand laut Agent", "Git status the agent reports"), row),
                    git.Select(g => $"{g.Item1}: {(g.Yes ? "✓" : "✗")}").ToArray()));
        }
        var title = source is { Kind: not "text", Title: { } named } ? (source.Kind == "issue" ? $"#{source.Id} · {named}" : $"{source.Id} · {named}") : run.Task.Split('\n', 2)[0].Trim();
        return new RunReport(title, sections.ToArray());
    }

    // The folder of the worktree, and those of the further repositories, are paths of this computer: the report shows
    // them, a comment on the source does not.
    private static readonly Message WorktreeHeading = M("Worktree", "Worktree");
    private static readonly Message RepoFoldersHeading = M("Ordner der Repositorys", "Folders of the repositories");
    private static bool Local(ReportSection section) => section.Heading == WorktreeHeading || section.Heading == RepoFoldersHeading;

    // The sections of a report as Markdown, for a comment on the source of a run: without what only this computer has.
    public static string Markdown(RunReport report, string language)
    {
        var body = new StringBuilder();
        foreach (var section in report.Sections.Where(section => !Local(section)))
        {
            body.Append("## ").Append(section.Heading.In(language)).Append('\n');
            foreach (var line in section.Lines) body.Append(section.Lines.Length == 1 ? "" : "- ").Append(line).Append('\n');
            body.Append('\n');
        }
        return body.ToString().Trim();
    }
}
