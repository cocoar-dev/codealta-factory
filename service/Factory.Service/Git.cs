using System.Diagnostics;
using System.Text.RegularExpressions;
using Factory.Contracts;

namespace Factory.Service;

public static partial class Git
{
    [GeneratedRegex("^[0-9a-f]{40,64}$")]
    private static partial Regex CommitId();

    private static async Task<string> Run(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("git did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var problem = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new FactoryException(Message.Same($"git {arguments[0]}: {(await problem).Trim()}"));
        return (await output).Trim();
    }

    // Fetches a branch of origin and says the commit it is on. A run pins it: its worktree starts there.
    public static async Task<string> FetchCommit(string directory, string branch)
    {
        if (branch.StartsWith('-') || branch.StartsWith("refs/", StringComparison.Ordinal) || branch == "HEAD")
            throw new FactoryException(new("Den Namen des Zielbranches angeben, zum Beispiel main.", "Name the target branch, for example main."));
        string source = "refs/heads/" + branch, local = "refs/remotes/origin/" + branch;
        await Run(directory, "check-ref-format", source);
        await Run(directory, "fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "origin", "+" + source + ":" + local);
        var commit = await Run(directory, "rev-parse", "--verify", "--end-of-options", local + "^{commit}");
        return CommitId().IsMatch(commit) ? commit : throw new FactoryException(Message.Same("git rev-parse: " + commit));
    }

    // Removes a clean worktree created for a run; refuses when uncommitted changes remain.
    public static async Task RemoveWorktree(string directory, string worktreePath)
    {
        if (!Directory.Exists(worktreePath)) return;
        await Run(directory, "worktree", "remove", worktreePath);
    }
}
