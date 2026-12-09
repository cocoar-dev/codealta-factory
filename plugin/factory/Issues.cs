using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Factory.Contracts;
using XenoAtom.Logging;

// The channel of a run from a GitHub issue or pull request, with gh: a question of an agent is a comment with a
// marker, and the configured question tag (default needs-info) says that the run waits. Comments of the Factory are
// known by their marker, not by their author: the agent and the person often use the same account.
public sealed partial class FactoryPlugin
{
    private const string DefaultQuestionTag = "needs-info", Continue = "/factory continue", OwnMarker = "<!-- factory:";

    [GeneratedRegex(@"\Ahttps://github\.com/([a-z0-9._-]+/[a-z0-9._-]+)/(issues|pull)/([0-9]+)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GithubItemUrl();

    private sealed record IssueComment(long Id, string Url, string Author, string At, string Body);

    private static string TagOf(string? questionTag) => string.IsNullOrWhiteSpace(questionTag) ? DefaultQuestionTag : questionTag.Trim();

    // "author, time: text", as a comment is shown to the agents.
    private static string Said(string? author, string? at, string text) =>
        string.Join(", ", new[] { author, at }.Where(part => !string.IsNullOrEmpty(part))) is { Length: > 0 } who ? who + ": " + text : text;

    private static (string Repository, string Number) GithubItemOf(RunSource source) =>
        source.Kind is "issue" or "pr" && GithubItemUrl().Match(source.Url ?? "") is { Success: true } match
            ? (match.Groups[1].Value, match.Groups[3].Value)
            : throw new InvalidOperationException("The source is no GitHub issue or pull request: " + source.Url);

    // How the plugin calls gh: arguments, standard input, and the output. Tests put a fake GitHub here.
    internal Func<string[], string?, CancellationToken, Task<string>> RunGh { get; set; } = Gh;

    private static async Task<string> Gh(string[] arguments, string? stdin, CancellationToken token)
    {
        var start = new ProcessStartInfo("gh") { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("gh did not start.");
        if (stdin != null) await process.StandardInput.WriteAsync(stdin.AsMemory(), token);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        return process.ExitCode == 0 ? await output : throw new IOException("gh " + string.Join(' ', arguments.Take(2)) + ": " + (await error).Trim());
    }

    private Task<string> GhJson(string method, string path, object body, CancellationToken token) =>
        RunGh(["api", "-X", method, path, "--input", "-"], JsonSerializer.Serialize(body, Web), token);

    // The issue or pull request as it is now, with all its comments.
    private async Task<(RunSource Source, IssueComment[] Comments)> ReadIssue(RunSource source, CancellationToken token)
    {
        var (repository, number) = GithubItemOf(source);
        var issue = JsonSerializer.Deserialize<JsonElement>(await RunGh(["api", $"repos/{repository}/issues/{number}"], null, token));
        var pages = JsonSerializer.Deserialize<JsonElement>(await RunGh(["api", "--paginate", "--slurp", $"repos/{repository}/issues/{number}/comments"], null, token));
        var comments = pages.EnumerateArray().SelectMany(page => page.EnumerateArray()).Select(comment => new IssueComment(comment.GetProperty("id").GetInt64(),
            Field(comment, "html_url") ?? "", comment.TryGetProperty("user", out var user) ? Field(user, "login") ?? "" : "", Field(comment, "created_at") ?? "",
            Field(comment, "body") ?? "")).OrderBy(comment => comment.Id).ToArray();
        var labels = issue.TryGetProperty("labels", out var named) && named.ValueKind == JsonValueKind.Array
            ? named.EnumerateArray().Select(label => label.ValueKind == JsonValueKind.String ? label.GetString()! : Field(label, "name") ?? "").Where(name => name.Length > 0).ToArray() : [];
        // The issues API has no branches: a pull request is read once more for them.
        var (headBranch, baseBranch) = (source.HeadBranch, source.BaseBranch);
        if (source.Kind == "pr")
        {
            var pr = JsonSerializer.Deserialize<JsonElement>(await RunGh(["api", $"repos/{repository}/pulls/{number}"], null, token));
            headBranch = pr.TryGetProperty("head", out var head) ? Field(head, "ref") : null;
            baseBranch = pr.TryGetProperty("base", out var @base) ? Field(@base, "ref") : null;
        }
        return (source with
        {
            Title = Field(issue, "title") ?? source.Title, Body = Field(issue, "body"), Labels = labels, HeadBranch = headBranch, BaseBranch = baseBranch,
            Comments = comments.Select(comment => Said(comment.Author, comment.At, comment.Body)).ToArray()
        }, comments);
    }

    internal async Task<RunSource?> ReadSource(RunSource source)
    {
        try { return (await ReadIssue(source, CancellationToken.None)).Source; }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            Logger.Warn("The source " + source.Url + " could not be read: " + error.Message);
            return null;
        }
    }

    internal async Task<SourceQuestion?> PostQuestion(RunSource source, string runId, string block, string question, string language, string? questionTag = null)
    {
        try
        {
            var tag = TagOf(questionTag);
            var (repository, number) = GithubItemOf(source);
            var german = language == "de";
            var body = $"<!-- factory:question run={runId} block={block} -->\n" + (german
                ? $"**Rückfrage der Factory** (Lauf `{runId}`, Schritt `{block}`)\n\n{question}\n\nAntworte in einem Kommentar und entferne danach das Label `{tag}`, oder schreib `{Continue}`.\n\n_Diese Frage stellt [CodeAlta](https://codealta.io)._"
                : $"**Question from the Factory** (run `{runId}`, step `{block}`)\n\n{question}\n\nAnswer in a comment, then remove the label `{tag}`, or write `{Continue}`.\n\n_This question was asked by [CodeAlta](https://codealta.io)._");
            var comment = JsonSerializer.Deserialize<JsonElement>(await GhJson("POST", $"repos/{repository}/issues/{number}/comments", new { body }, CancellationToken.None));
            // GitHub creates the label when the repository has none of that name.
            await GhJson("POST", $"repos/{repository}/issues/{number}/labels", new { labels = new[] { tag } }, CancellationToken.None);
            return new SourceQuestion(source.Kind, Field(comment, "html_url") ?? source.Url!, comment.GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture),
                Field(comment, "created_at") ?? DateTime.UtcNow.ToString("O"));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            Logger.Warn("The question could not be put to " + source.Url + ": " + error.Message);
            return null;
        }
    }

    internal async Task<SourceAnswer?> ReadAnswer(RunSource source, SourceQuestion question, string? questionTag = null)
    {
        try
        {
            var tag = TagOf(questionTag);
            var (now, comments) = await ReadIssue(source, CancellationToken.None);
            var asked = long.Parse(question.CommentId, CultureInfo.InvariantCulture);
            var later = comments.Where(comment => comment.Id > asked && !comment.Body.Contains(OwnMarker, StringComparison.Ordinal)).ToArray();
            static bool Continues(string line) => line.Trim().Equals(Continue, StringComparison.OrdinalIgnoreCase);
            var continued = later.Any(comment => comment.Body.Split('\n').Any(Continues));
            var waits = now.Labels.Contains(tag, StringComparer.OrdinalIgnoreCase);
            if (waits && !continued) return null;
            if (waits) await RemoveLabel(source, tag);
            var replies = later.Select(comment => (comment, text: string.Join('\n', comment.Body.Split('\n').Where(line => !Continues(line))).Trim()))
                .Where(reply => reply.text.Length > 0).Select(reply => Said(reply.comment.Author, reply.comment.At, reply.text)).ToArray();
            return new SourceAnswer(now with { Labels = now.Labels.Where(label => !label.Equals(tag, StringComparison.OrdinalIgnoreCase)).ToArray() }, replies);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException or FormatException)
        {
            Logger.Warn("The answer in " + source.Url + " could not be read: " + error.Message);
            return null;
        }
    }

    // The question was answered in the session: the source no longer waits, and its comments keep the answer for a later run.
    internal async Task SettleQuestion(RunSource source, SourceQuestion question, string? answeredInSession, string? questionTag = null)
    {
        try
        {
            await RemoveLabel(source, TagOf(questionTag));
            if (string.IsNullOrWhiteSpace(answeredInSession)) return;
            var (repository, number) = GithubItemOf(source);
            var german = HostLanguage == "de";
            // An answer sent from the canvas is named so; its record is done with.
            var canvas = canvasAnswers.FirstOrDefault(a => a.Value == answeredInSession.Trim());
            var fromCanvas = canvas.Key != null && canvasAnswers.TryRemove(canvas);
            var (de, en) = fromCanvas ? ("der Factory-Canvas", "the Factory canvas") : ("der Session", "the session");
            var body = "<!-- factory:answer -->\n" + (german
                ? $"**Antwort in {de}** auf die [Rückfrage]({question.Url})\n\n{answeredInSession.Trim()}\n\n_Diese Antwort hat [CodeAlta](https://codealta.io) aus {de} übertragen._"
                : $"**Answer in {en}** to the [question]({question.Url})\n\n{answeredInSession.Trim()}\n\n_This answer was copied from {en} by [CodeAlta](https://codealta.io)._");
            await GhJson("POST", $"repos/{repository}/issues/{number}/comments", new { body }, CancellationToken.None);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException)
        {
            Logger.Warn("The question in " + source.Url + " could not be settled: " + error.Message);
        }
    }

    internal async Task<bool> UpdateSourceTags(RunSource source, string[] add, string[] remove)
    {
        try
        {
            var (repository, number) = GithubItemOf(source);
            var toAdd = add.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (toAdd.Length > 0)
                await GhJson("POST", $"repos/{repository}/issues/{number}/labels", new { labels = toAdd }, CancellationToken.None);
            foreach (var tag in remove.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                await RemoveLabel(source, tag);
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException)
        {
            Logger.Warn("Tags on " + source.Url + " could not be updated: " + error.Message);
            return false;
        }
    }

    internal async Task<string?> PostSourceComment(RunSource source, string? marker, string body)
    {
        try
        {
            var (repository, number) = GithubItemOf(source);
            var text = string.IsNullOrWhiteSpace(marker) ? body : $"<!-- factory:{marker.Trim()} -->\n{body}";
            var comment = JsonSerializer.Deserialize<JsonElement>(await GhJson("POST", $"repos/{repository}/issues/{number}/comments", new { body = text }, CancellationToken.None));
            return Field(comment, "html_url") ?? source.Url;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            Logger.Warn("Comment on " + source.Url + " could not be posted: " + error.Message);
            return null;
        }
    }

    internal async Task<RunSource[]> PollTaggedSources(string projectDirectory, string kind, string[] tags)
    {
        if (tags.Length == 0 || !kind.Equals("github.issue", StringComparison.OrdinalIgnoreCase) && !kind.Equals("github.pr", StringComparison.OrdinalIgnoreCase))
            return [];
        try
        {
            var remote = GithubRemote().Match(await Origin(projectDirectory, CancellationToken.None));
            if (!remote.Success) return [];
            var repository = $"{remote.Groups[1].Value}/{remote.Groups[2].Value}";
            var wantPr = kind.Equals("github.pr", StringComparison.OrdinalIgnoreCase);
            var items = JsonSerializer.Deserialize<JsonElement>(await RunGh(["api", $"repos/{repository}/issues?state=open&per_page=100"], null, CancellationToken.None));
            var wanted = new HashSet<string>(tags, StringComparer.OrdinalIgnoreCase);
            var found = new List<RunSource>();
            foreach (var item in items.EnumerateArray())
            {
                var isPr = item.TryGetProperty("pull_request", out _);
                if (isPr != wantPr) continue;
                var labels = item.TryGetProperty("labels", out var named) && named.ValueKind == JsonValueKind.Array
                    ? named.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.String ? l.GetString()! : Field(l, "name") ?? "").Where(n => n.Length > 0).ToArray()
                    : [];
                if (!labels.Any(wanted.Contains)) continue;
                var number = item.GetProperty("number").GetInt32().ToString(CultureInfo.InvariantCulture);
                var url = Field(item, "html_url") ?? $"https://github.com/{repository}/{(wantPr ? "pull" : "issues")}/{number}";
                var stub = new RunSource(wantPr ? "pr" : "issue", number, Field(item, "title") ?? "#" + number, url, Field(item, "body"), labels, []);
                found.Add((await ReadSource(stub)) ?? stub);
            }
            return found.ToArray();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JsonException or KeyNotFoundException)
        {
            Logger.Warn($"Trigger poll ({kind}) for {projectDirectory} failed: {error.Message}");
            return [];
        }
    }

    // A label that is gone already is fine.
    private async Task RemoveLabel(RunSource source, string tag)
    {
        var (repository, number) = GithubItemOf(source);
        try { await RunGh(["api", "-X", "DELETE", $"repos/{repository}/issues/{number}/labels/{Uri.EscapeDataString(tag)}"], null, CancellationToken.None); }
        catch (IOException error) when (error.Message.Contains("404", StringComparison.Ordinal) || error.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase)) { }
    }
}
