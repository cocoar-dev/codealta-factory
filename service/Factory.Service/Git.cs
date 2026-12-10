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

    // The branch a worktree has checked out, or null when it is detached or cannot be read.
    public static async Task<string?> BranchOf(string worktreePath)
    {
        try { return await Run(worktreePath, "symbolic-ref", "--quiet", "--short", "HEAD"); }
        catch (Exception error) when (error is FactoryException or System.ComponentModel.Win32Exception or IOException) { return null; }
    }

    // Removes a clean worktree created for a run; refuses when uncommitted changes remain. The branch the run's worktree
    // was made with (branch: recorded when the worktree came, never guessed now) goes too when the target branch of
    // origin already has its work (see DeleteLanded); a branch with more work stays.
    public static async Task RemoveWorktree(string directory, string worktreePath, string? target, string? branch)
    {
        if (!Directory.Exists(worktreePath)) return;
        await Run(directory, "worktree", "remove", worktreePath);
        if (branch != null && target != null && branch != target) await DeleteLanded(directory, branch, target);
    }

    // Deletes a branch whose work the target branch of origin has, merged in any way, a squash merge too: merging the
    // branch there would change nothing. Since git counts a squashed branch as not merged, the deletion is forced, but
    // only of the very commit checked: update-ref deletes the ref only while it still points there. Best effort: a
    // branch that cannot be checked stays.
    private static async Task DeleteLanded(string directory, string branch, string target)
    {
        try
        {
            var reference = "refs/heads/" + branch;
            await Run(directory, "check-ref-format", reference);
            var tip = await Run(directory, "rev-parse", "--verify", "--end-of-options", reference + "^{commit}");
            await FetchCommit(directory, target);
            var landed = "refs/remotes/origin/" + target;
            var merged = (await Run(directory, "merge-tree", "--write-tree", landed, tip)).Split('\n')[0];
            if (merged != await Run(directory, "rev-parse", landed + "^{tree}")) return;
            await Run(directory, "update-ref", "-d", reference, tip);
        }
        catch (FactoryException) { }
    }
}
