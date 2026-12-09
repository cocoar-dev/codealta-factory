using System.Text.Json;
using System.Text.RegularExpressions;
using Factory.Contracts;

namespace Factory.Service;

// What a git or gh block names in braces in its arguments, and a comment in its text: the values of the run ({base},
// {target}, {number}, {repo}, {url}), and in a comment also a field of the output of a block ({review.findings}) and
// the report of the steps so far ({report}).
public static partial class Placeholders
{
    public static readonly string[] OfRun = ["base", "target", "number", "repo", "url"];
    public const string Report = "report";

    [GeneratedRegex(@"\{([A-Za-z][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*)\}")]
    private static partial Regex Token();

    [GeneratedRegex(@"github\.com/([^/]+/[^/]+)/(?:issues|pull)/")]
    private static partial Regex GithubItem();

    public static IEnumerable<string> Names(string? text) => text == null ? [] : Token().Matches(text).Select(m => m.Groups[1].Value);

    // The names a text uses that it cannot have: arguments know the values of the run; a comment also the report and
    // the fields of the blocks of its workflow.
    public static string[] Unknown(string? text, bool comment, IReadOnlySet<string> blocks) =>
        Names(text).Where(name => !OfRun.Contains(name) && !(comment && (name == Report || name.Contains('.') && blocks.Contains(name.Split('.')[0]))))
            .Distinct().ToArray();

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
    // printed), anything else as JSON; null when the block has no output or no such field.
    public static string? OfOutput(string name, IReadOnlyDictionary<string, string> outputs)
    {
        var parts = name.Split('.');
        if (!outputs.TryGetValue(parts[0], out var json)) return null;
        using var document = JsonDocument.Parse(json);
        var value = document.RootElement;
        foreach (var part in parts.Skip(1))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out var next)) return null;
            value = next;
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!.TrimEnd('\r', '\n'),
            JsonValueKind.Null => "",
            _ => value.GetRawText(),
        };
    }

    // Puts the values in. quote: each value is quoted for the shell, so that a value cannot run anything. A name
    // without a value stops the block: what it would run or post would be wrong.
    public static string Fill(string text, Func<string, string?> value, bool quote) => Token().Replace(text, match =>
    {
        var name = match.Groups[1].Value;
        var found = value(name) ?? throw new FactoryException(new($"Für {{{name}}} hat dieser Lauf keinen Wert.", $"This run has no value for {{{name}}}."));
        return quote ? Quote(found) : found;
    });

    [GeneratedRegex(@"^[A-Za-z0-9._/:@%+=,-]+$")]
    private static partial Regex Plain();

    // A value of only plain characters, such as a number, a commit or a branch name without specials, goes in as it is.
    public static string Quote(string value) => Plain().IsMatch(value) ? value : OperatingSystem.IsWindows()
        ? "\"" + value.Replace("\"", "\\\"") + "\""
        : "'" + value.Replace("'", "'\\''") + "'";
}
