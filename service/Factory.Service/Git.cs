using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Factory.Contracts;

namespace Factory.Service;

// The tree identifies the files, including edits that have not yet been committed.
internal sealed record CheckedRevision(string? Head, string Tree, bool Changed = false)
{
    public static CheckedRevision? From(JsonElement result) =>
        result.ValueKind == JsonValueKind.Object && result.TryGetProperty("revision", out var value)
            ? value.Deserialize<CheckedRevision>(WorkflowDefinition.Json) : null;

    public static CheckedRevision? Combine(CheckedRevision? first, CheckedRevision? next) =>
        first == next ? first : (first ?? next!) with { Changed = true };
}

public static partial class Git
{
    [GeneratedRegex("^[0-9a-f]{40,64}\\z")]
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

    // HEAD describes the base, not necessarily what the checks read. Compute the Git tree a commit
    // of the current files would have, without staging them or leaving untracked blobs in the repository.
    internal static async Task<CheckedRevision?> Snapshot(string directory, CancellationToken cancellation, TimeSpan? timeout = null)
    {
        cancellation.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var duration = timeout ?? TimeSpan.FromMinutes(1);
        limit.CancelAfter(duration);
        try
        {
            if (!Directory.Exists(directory)) throw new DirectoryNotFoundException();
            var revision = await Capture(directory, limit.Token);
            limit.Token.ThrowIfCancellationRequested();
            return revision;
        }
        catch (Exception error) when (limit.IsCancellationRequested && error is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            cancellation.ThrowIfCancellationRequested();
            throw new FactoryException(new($"Git-Prüfstand nach {duration:g} abgebrochen. Große Build-Ausgaben ignorieren oder das Zeitlimit der Prüfungen erhöhen.",
                $"Git snapshot timed out after {duration:g}. Ignore large build outputs or increase the checks timeout."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new FactoryException(new("Git-Prüfstand nicht lesbar. Arbeitsverzeichnis, Dateirechte und freien Speicher prüfen.",
                "Cannot read the Git snapshot. Check the worktree, file permissions and free space."));
        }
    }

    private static async Task<CheckedRevision?> Capture(string directory, CancellationToken token)
    {
        var paths = await Cli.RunProgramAsync(directory, "git",
            ["rev-parse", "--path-format=absolute", "--git-path", "index", "--git-path", "objects"], token,
            environment: new Dictionary<string, string> { ["LC_ALL"] = "C" });
        if (paths.ExitCode != 0)
        {
            // Only a project outside Git can proceed without evidence. A damaged worktree is not one.
            var folder = new DirectoryInfo(directory);
            while (folder != null && !Path.Exists(Path.Combine(folder.FullName, ".git"))) folder = folder.Parent;
            if (folder == null && paths.ExitCode == 128 && paths.Stderr.Contains("not a git repository", StringComparison.Ordinal)) return null;
            throw new FactoryException(new("Git-Prüfstand nicht verfügbar. Git-Installation und Arbeitsverzeichnis prüfen.",
                "Git snapshot unavailable. Check that Git is installed and the worktree is accessible."));
        }
        var files = paths.Stdout.TrimEnd('\r', '\n').Split('\n');
        if (files.Length != 2) throw new FactoryException(new("Git-Pfade sind nicht eindeutig.", "Cannot determine Git paths."));
        var temp = Directory.CreateTempSubdirectory("factory-tree-");
        try
        {
            var index = Path.Combine(temp.FullName, "index");
            var original = files[0].TrimEnd('\r');
            if (File.Exists(original)) File.Copy(original, index);
            var env = new Dictionary<string, string>
            {
                ["GIT_INDEX_FILE"] = index,
                ["GIT_OBJECT_DIRECTORY"] = temp.FullName,
                ["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = files[1],
                ["GIT_NO_REPLACE_OBJECTS"] = "1"
            };
            async Task<string> Read(params string[] args)
            {
                var result = await Cli.RunProgramAsync(directory, "git", ["-c", "core.hooksPath=" + temp.FullName,
                    "-c", "core.fsmonitor=false", .. args], token, environment: env);
                if (result.ExitCode != 0) throw new FactoryException(new($"Git-Prüfstand fehlgeschlagen: git {args[0]}. Dateirechte, Git-Index und ungelöste Konflikte prüfen.",
                    $"Git snapshot failed at git {args[0]}. Check file permissions, the Git index and unresolved conflicts."));
                return result.Stdout.Trim();
            }

            var head = await Cli.RunProgramAsync(directory, "git", ["rev-parse", "--verify", "--quiet", "HEAD"], token);
            // An unborn branch has no HEAD yet. Other Git errors must not become a missing base commit.
            if (head.ExitCode is not (0 or 1))
                throw new FactoryException(new("Git-Prüfstand fehlgeschlagen. HEAD im Arbeitsverzeichnis prüfen.",
                    "Git snapshot failed. Check HEAD in the worktree."));
            await Read("add", "--all", "--", ":/");
            var tree = await Read("write-tree");
            return new CheckedRevision(head.ExitCode == 0 ? head.Stdout.Trim() : null, tree);
        }
        finally { Discard(temp, token); }
    }

    // Removes the private folder of a snapshot or a checkpoint.
    private static void Discard(DirectoryInfo temp, CancellationToken token)
    {
        try
        {
            // Git writes loose objects read-only. Windows refuses to delete them even after Git exits.
            // Only touch files in the private object directory, never links or the repository's objects.
            if (OperatingSystem.IsWindows())
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
                };
                foreach (var file in temp.EnumerateFiles("*", options))
                    if (file.IsReadOnly) file.IsReadOnly = false;
            }
            temp.Delete(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A terminating process may still hold the index. Preserve timeout and cancellation.
            token.ThrowIfCancellationRequested();
            throw new FactoryException(new("Temporäre Git-Prüfdateien konnten nicht gelöscht werden. Dateisperren und Zugriffsrechte prüfen.",
                "Could not delete temporary Git snapshot files. Check file locks and permissions."));
        }
    }

    internal static bool IsCommitId(string? value) => value is { Length: 40 or 64 } && CommitId().IsMatch(value);

    // Only a full object id can be used as the approved head. Do not follow replacement objects.
    internal static async Task<string?> CommitTree(string directory, string? head, CancellationToken token)
    {
        if (!IsCommitId(head)) return null;
        var result = await Cli.RunProgramAsync(directory, "git",
            ["--no-replace-objects", "rev-parse", "--verify", "--end-of-options", head + "^{commit}^{tree}"], token);
        return result.ExitCode == 0 ? result.Stdout.Trim() : null;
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

    // The folder of a further repository of a run: absolute, there, and in a git working tree. Gives the top folder of
    // that working tree, spelled as the folder was given, and the common git folder, which two folders of one repository
    // share, a worktree of it too.
    public static async Task<(string Top, string Common)> Repository(string directory)
    {
        if (!Path.IsPathFullyQualified(directory))
            throw new FactoryException(new($"den vollen Pfad seines Ordners angeben, nicht {directory}.", $"give the full path of its folder, not {directory}."));
        if (!Directory.Exists(directory)) throw new FactoryException(new($"den Ordner {directory} gibt es nicht.", $"there is no folder {directory}."));
        var up = await Run(directory, "rev-parse", "--show-cdup");
        var common = await Run(directory, "rev-parse", "--path-format=absolute", "--git-common-dir");
        return (Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(directory, up))), Path.TrimEndingDirectorySeparator(common));
    }

    // The branch origin names as its default, such as main.
    public static async Task<string> DefaultBranch(string directory)
    {
        const string head = "ref: refs/heads/";
        var line = (await Run(directory, "ls-remote", "--symref", "origin", "HEAD")).Split('\n').FirstOrDefault(l => l.StartsWith(head, StringComparison.Ordinal));
        return line?[head.Length..].Split('\t')[0] is { Length: > 0 } branch ? branch
            : throw new FactoryException(new("origin nennt keinen Standardbranch: Dem Repository im Workflow einen Branch geben.",
                "origin names no default branch: give the repository a branch in the workflow."));
    }

    // Makes a worktree on a new branch at a commit (null: where the project stands). One that is there on that branch
    // already, as when the service ended before it kept the worktree, is taken as it is.
    public static async Task AddWorktree(string directory, string path, string branch, string? commit)
    {
        if (Directory.Exists(path) && await BranchOf(path) == branch) return;
        await Run(directory, "check-ref-format", "refs/heads/" + branch);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await Run(directory, "worktree", "add", "--quiet", "-b", branch, "--", path, commit ?? "HEAD");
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
        if (branch?.StartsWith("factory/", StringComparison.Ordinal) == true) await DeleteWithoutOwnWork(directory, branch);
    }

    // Deletes a branch the Factory made for a worktree when no commit of it is its own: another branch has them all, as
    // after a run that only checked. Only of the very commit checked, as in DeleteLanded. (--exclude names a branch
    // without refs/heads/ for --branches.)
    private static async Task DeleteWithoutOwnWork(string directory, string branch)
    {
        try
        {
            var reference = "refs/heads/" + branch;
            await Run(directory, "check-ref-format", reference);
            var tip = await Run(directory, "rev-parse", "--verify", "--end-of-options", reference + "^{commit}");
            if ((await Run(directory, "rev-list", "-1", tip, "--not", "--exclude=" + branch, "--branches", "--remotes", "--tags")).Length > 0) return;
            await Run(directory, "update-ref", "-d", reference, tip);
        }
        catch (FactoryException) { }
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
