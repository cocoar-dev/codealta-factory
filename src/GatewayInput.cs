using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

public sealed record GatewayInput(string BaseCommit, string HeadCommit, string[] Paths, string? Diff)
{
    private const int MaxOutputBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static async Task<GatewayInput> ReadAsync(string projectDirectory, string baseRef, string headRef, CancellationToken token, bool includePatch = true)
    {
        projectDirectory = Path.GetFullPath(projectDirectory);
        async Task<string> Resolve(string reference)
        {
            if (string.IsNullOrWhiteSpace(reference) || reference.StartsWith('-') || reference.Contains('\0'))
                throw FactoryLanguage.InvalidData("Eine Git-Commit-Referenz ist erforderlich.", "A Git commit reference is required.");
            var result = await Git(projectDirectory, token, "rev-parse", "--verify", "--end-of-options", reference + "^{commit}");
            return CommitId(result);
        }

        string baseCommit = await Resolve(baseRef);
        string headCommit = await Resolve(headRef);
        // A PR compares the merge base to the head. Require a unique merge base.
        string ancestor = CommitId(await Git(projectDirectory, token, "merge-base", "--all", baseCommit, headCommit));
        string[] diff = ["diff", "--no-ext-diff", "--no-textconv", "--no-color", "--no-relative",
            "--ignore-submodules=none", "--submodule=short"];
        // Listing deletions and additions separately retains both names of a rename.
        string names = await Git(projectDirectory, token, [.. diff, "--name-only", "--no-renames", "-z", ancestor, headCommit, "--"]);
        if (names.Length > 0 && names[^1] != '\0')
            throw FactoryLanguage.InvalidData("Git hat eine unvollständige Pfadliste geliefert.", "Git returned an incomplete path list.");
        string[] paths = names.Split('\0', StringSplitOptions.RemoveEmptyEntries);

        if (!includePatch) return new(baseCommit, headCommit, paths, null);

        string patch = await Git(projectDirectory, token, [.. diff, "--patch", "--full-index", "--find-renames",
            "--src-prefix=a/", "--dst-prefix=b/", ancestor, headCommit, "--"]);
        if ((paths.Length == 0) != (patch.Length == 0) || patch.Contains('\0') ||
            patch.Contains("\nBinary files ", StringComparison.Ordinal))
            throw FactoryLanguage.InvalidData("Ein vollständiger Git-Diff in Textform ist nicht verfügbar.", "A complete textual Git diff is unavailable.");
        return new(baseCommit, headCommit, paths, patch);
    }

    internal static string CommitId(string result)
    {
        string id = result.TrimEnd('\r', '\n');
        if (id.Length is not (40 or 64) || !id.All(Uri.IsHexDigit))
            throw FactoryLanguage.InvalidData("Git hat keinen eindeutigen Commit ermittelt.", "Git did not identify a unique commit.");
        return id;
    }

    internal static async Task<string> Git(string directory, CancellationToken token, params string[] args)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo("git") {
            WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        // The supplied directory selects the repository, even when the host was launched by Git.
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["LC_ALL"] = "C";
        start.ArgumentList.Add("--no-pager");
        start.ArgumentList.Add("--no-lazy-fetch");
        start.ArgumentList.Add("--no-replace-objects");
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException(FactoryLanguage.Text("Git konnte nicht gestartet werden.", "Could not start Git."));

        void Stop()
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // Already exited.
        }
        async Task<string> Read(Stream stream, int limit)
        {
            using var output = new MemoryStream();
            byte[] buffer = new byte[8192];
            try
            {
                int count;
                while ((count = await stream.ReadAsync(buffer, token)) > 0)
                {
                    if (output.Length + count > limit)
                        throw FactoryLanguage.InvalidData($"Die Git-Ausgabe überschreitet {limit} Bytes.", $"Git output exceeds {limit} bytes.");
                    output.Write(buffer, 0, count);
                }
                return StrictUtf8.GetString(output.GetBuffer(), 0, (int)output.Length);
            }
            catch
            {
                Stop();
                throw;
            }
        }

        using var cancel = token.Register(Stop);
        var stdout = Read(process.StandardOutput.BaseStream, MaxOutputBytes);
        var stderr = Read(process.StandardError.BaseStream, 16384);
        try { await Task.WhenAll(stdout, stderr, process.WaitForExitAsync()); }
        finally { token.ThrowIfCancellationRequested(); }
        if (process.ExitCode != 0 || stderr.Result.Length > 0)
            throw new IOException($"Git {args[0]} (exit {process.ExitCode}): {stderr.Result.Trim()}");
        return stdout.Result;
    }

    public static string? MatchPath(string[] paths, string patterns)
    {
        foreach (string pattern in patterns.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var expression = new StringBuilder(@"\A");
            for (int i = 0; i < pattern.Length; i++)
            {
                if (pattern[i] == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    if ((i == 0 || pattern[i - 1] == '/') && i + 2 < pattern.Length && pattern[i + 2] == '/')
                    {
                        expression.Append("(?:[^/]+/)*");
                        i += 2;
                    }
                    else
                    {
                        expression.Append(".*");
                        i++;
                    }
                }
                else if (pattern[i] == '*') expression.Append("[^/]*");
                else if (pattern[i] == '?') expression.Append("[^/]");
                else expression.Append(Regex.Escape(pattern[i].ToString()));
            }
            var regex = new Regex(expression.Append(@"\z").ToString(), RegexOptions.NonBacktracking | RegexOptions.Singleline);
            var match = paths.FirstOrDefault(path => regex.IsMatch(path));
            if (match != null) return match;
        }
        return null;
    }
}
