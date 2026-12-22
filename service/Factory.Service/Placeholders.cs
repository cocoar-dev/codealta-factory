using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Factory.Contracts;

namespace Factory.Service;

// What a git or gh block names in braces in its arguments, and a comment in its text: the values of the run ({base},
// {target}, {number}, {repo}, {url}), an input of the run ({input.version}), a field of the output of a block
// ({publish.pullRequest}), and in a comment also the report of the steps so far ({report}).
public static partial class Placeholders
{
    public static readonly string[] OfRun = ["base", "target", "number", "repo", "url"];
    public const string Report = "report";

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*)\}")]
    private static partial Regex Token();

    [GeneratedRegex(@"github\.com/([^/]+/[^/]+)/(?:issues|pull)/")]
    private static partial Regex GithubItem();

    public static IEnumerable<string> Names(string? text) => text == null ? [] : Token().Matches(text).Select(m => m.Groups[1].Value);

    // The names a text uses that it cannot have: the values of the run, its inputs and the fields of the blocks of its
    // workflow; a comment also the report.
    public static string[] Unknown(string? text, bool comment, IReadOnlySet<string> blocks, IReadOnlySet<string>? inputs = null, IReadOnlySet<string>? repos = null) =>
        Names(text).Where(name => !OfRun.Contains(name) && !(comment && name == Report) && !(name.Contains('.') && blocks.Contains(name.Split('.')[0]))
            && !(name.StartsWith(WorkflowDefinition.InputPrefix + ".", StringComparison.Ordinal) && inputs?.Contains(name[(WorkflowDefinition.InputPrefix.Length + 1)..]) == true)
            && !(WorkflowDefinition.RepoField(name) is var (repo, field) && repos?.Contains(repo) == true && WorkflowDefinition.RepoFields.Contains(field)))
            .Distinct().ToArray();

    // A value of a git or gh block or a comment: an input of the run ({input.version}), a value of a further repository
    // ({repos.service.base}), a field of the output of a block, or a value of the run.
    public static string? Of(string name, IReadOnlyDictionary<string, string> inputs, IReadOnlyDictionary<string, string> outputs, RunSource? source,
        string? targetCommit, string? targetBranch, IReadOnlyDictionary<string, RunRepo>? repos = null) =>
        name.StartsWith(WorkflowDefinition.InputPrefix + ".", StringComparison.Ordinal) ? inputs.GetValueOrDefault(name[(WorkflowDefinition.InputPrefix.Length + 1)..])
        : WorkflowDefinition.RepoField(name) is var (repo, field) && repos?.GetValueOrDefault(repo) is { } known ? OfRepo(known, field)
        : name.Contains('.') ? OfOutput(name, outputs)
        : OfRunValue(name, source, targetCommit, targetBranch);

    // A value of a further repository of the run: none for a worktree not made yet, or a field it does not have.
    public static string? OfRepo(RunRepo repo, string field) => field switch
    {
        "worktree" => repo.Worktree,
        "target" => repo.TargetBranch,
        "base" => repo.TargetCommit,
        _ => null,
    };

    // Text with the values of secrets in it blacked out, the longest first, so that what is kept of a command holds none.
    public static string Redact(string text, IReadOnlyCollection<string> secrets)
    {
        foreach (var secret in secrets.Where(s => s.Length >= 4).OrderByDescending(s => s.Length)) text = text.Replace(secret, "***", StringComparison.Ordinal);
        return text;
    }

    // The fields the output of a block has, by its type or the preset it uses; null where only its run knows them, as for
    // a script, an agent without declared fields, or a subflow.
    public static string[]? FieldsOf(BlockDefinition block) => block.Type switch
    {
        "command" or "git" or "github" => ["exitCode", "stdout", "stderr"],
        "checks" => ["summary", "failureDetail", "failed", "checks", "revision"],
        "merge" => ["pullRequest", "head", "mergeCommit", "checks", "branchDeleted", "failed", "summary", "reason", "verification"],
        "labels" => ["summary", "added", "removed"],
        "comment" => ["summary", "url"],
        "wait" => ["port", "note"],
        "agent" when block.Outputs is { Length: > 0 } declared => ["summary", .. declared],
        _ => null,
    };

    // The values of the run: none where the run has no such thing, such as a run without a pull request.
    public static string? OfRunValue(string name, RunSource? source, string? targetCommit, string? targetBranch) => name switch
    {
        "base" => targetCommit,
        "target" => targetBranch,
        "number" => source is { Kind: "issue" or "pr" } ? source.Id : null,
        "repo" => source?.Url is { } url && GithubItem().Match(url) is { Success: true } match ? match.Groups[1].Value : null,
        "url" => source is { Kind: not "text" } ? source.Url : null,
        _ => null,
    };

    // A field of the latest output of a block, as text: a text without the line break that ends it (what a command
    // printed), anything else as JSON; null when the block has no output or no such field. The block is the longest
    // start of the name that is one, so that a block inside a subflow (gates.plan) is found too.
    public static string? OfOutput(string name, IReadOnlyDictionary<string, string> outputs)
    {
        var parts = name.Split('.');
        var length = Enumerable.Range(1, parts.Length - 1).Reverse().FirstOrDefault(n => outputs.ContainsKey(string.Join('.', parts[..n])));
        if (length == 0 || !outputs.TryGetValue(string.Join('.', parts[..length]), out var json)) return null;
        return Text(Member(json, parts.Skip(length)));
    }

    // Contract lookups use exactly one local block ID. Unlike the legacy reader they do not recognize dotted
    // block IDs. The caller supplies only the inputs, published results and shared resources of this graph.
    internal static JsonElement? ContractValue(WorkflowDefinition graph, string name, IReadOnlyDictionary<string, string> inputs, IReadOnlyDictionary<string, string> outputs,
        RunSource? source = null, string? targetCommit = null, string? targetBranch = null, IReadOnlyDictionary<string, RunRepo>? repos = null)
    {
        var parts = name.Split('.');
        if (parts.Length == 1) return AsJson(OfRunValue(name, source, targetCommit, targetBranch));
        if (parts[0] == WorkflowDefinition.InputPrefix)
            return parts.Length == 2 && graph.Inputs?.Any(i => i.Name == parts[1]) == true ? AsJson(inputs.GetValueOrDefault(parts[1])) : null;
        if (WorkflowDefinition.RepoField(name) is var (repo, field) && graph.Repos?.Any(r => r.Name == repo) == true)
            return repos?.GetValueOrDefault(repo) is { } known ? AsJson(OfRepo(known, field)) : null;
        if (graph.Blocks.FirstOrDefault(b => b.Id == parts[0]) is not { } block) return null;
        if (block.Type == "flow" && (graph.ResolvedFlows?.GetValueOrDefault(block.Id) is not { } flow
            || !Subflows.Exits(flow.Definition).Any(exit => exit.Returns?.ContainsKey(parts[1]) == true))) return null;
        return outputs.TryGetValue(parts[0], out var json) ? Member(json, parts.Skip(1)) : null;

        static JsonElement? AsJson(string? text) => text == null ? null : JsonSerializer.SerializeToElement(text);
    }

    private static JsonElement? Member(string json, IEnumerable<string> path)
    {
        using var document = JsonDocument.Parse(json);
        var value = document.RootElement;
        foreach (var part in path)
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out var next)) return null;
            value = next;
        }
        return value.Clone();
    }

    internal static string? Text(JsonElement? value) => value is not { } found ? null
        : found.ValueKind switch
        {
            JsonValueKind.String => found.GetString()!.TrimEnd('\r', '\n'),
            JsonValueKind.Null => "",
            _ => found.GetRawText(),
        };

    internal static JsonElement Typed(string text, Func<string, JsonElement?> value)
    {
        var match = Token().Match(text);
        return match.Success && match.Length == text.Length
            ? value(match.Groups[1].Value)?.Clone() ?? throw MissingValue(match.Groups[1].Value)
            : JsonSerializer.SerializeToElement(Fill(text, name => Text(value(name))));
    }

    // Puts the values in. A name without a value stops the block: what it would run or post would be wrong.
    public static string Fill(string text, Func<string, string?> value) => Token().Replace(text, match =>
    {
        var name = match.Groups[1].Value;
        return value(name) ?? throw MissingValue(name);
    });

    // The inputs of the run in a text a person or an agent reads. Anything else in braces is text and stays as it is.
    public static string Inputs(string text, IReadOnlyDictionary<string, string> inputs) => Token().Replace(text, match =>
        match.Groups[1].Value.Split('.') is [WorkflowDefinition.InputPrefix, var name] && inputs.TryGetValue(name, out var value) ? value : match.Value);

    private static FactoryException MissingValue(string name) =>
        new(new($"Für {{{name}}} hat dieser Lauf keinen Wert.", $"This run has no value for {{{name}}}."));

    // The arguments of a git or gh block, as the program gets them: the text split into words as a shell splits it
    // (spaces part them, '…' and "…" keep them together, \ takes the next character as it is), each value put into
    // its word as it is. No shell runs, so no value can run anything; a value that starts with '-' is refused, since
    // the program would read it as an option.
    public static string[] Arguments(string text, Func<string, string?> value) => Words(text).Select(word => Token().Replace(word, match =>
    {
        var filled = Fill(match.Value, value);
        return filled.StartsWith('-')
            ? throw new FactoryException(new($"Der Wert von {match.Value} beginnt mit '-'.", $"The value of {match.Value} starts with '-'."))
            : filled;
    })).ToArray();

    // The words of the arguments; an open quote is a fault of the workflow.
    public static string[] Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;
        char? quote = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote == '\'') { if (c == '\'') quote = null; else word.Append(c); continue; }
            if (c == '\\' && i + 1 < text.Length) { word.Append(text[++i]); inWord = true; continue; }
            if (quote == '"') { if (c == '"') quote = null; else word.Append(c); continue; }
            if (c is '\'' or '"') { quote = c; inWord = true; continue; }
            if (char.IsWhiteSpace(c))
            {
                if (inWord) words.Add(word.ToString());
                word.Clear();
                inWord = false;
                continue;
            }
            word.Append(c);
            inWord = true;
        }
        if (quote != null) throw new FactoryException(new("Ein Anführungszeichen ist nicht geschlossen.", "A quote is not closed."));
        if (inWord) words.Add(word.ToString());
        return words.ToArray();
    }
}
