using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

// The merge block: it waits for the checks of a pull request and merges exactly the commit a person approved.
// gh runs the GitHub CLI and wait waits between looks, so the block is tested without GitHub.
public static class MergeModule
{
    public sealed record FailedCheck(string Name, string? State, string? Link);

    public sealed record Gate(string Block, int Round, string? Tree, bool Passed)
    {
        internal bool PassedWithoutRevision { get; init; }
    }
    public sealed record Verification(string? Head, string? Tree, Gate[] Gates, BlockCause[] Path)
    {
        public bool Matches => Tree != null && Gates.All(g => g.Passed && g.Tree == Tree);
    }

    public sealed record Merged(string PullRequest, string? Head, string? MergeCommit, string Checks, bool BranchDeleted, Verification? Verification = null);
    public sealed record ChecksFailed(string PullRequest, FailedCheck[] Failed, string Summary, Verification? Verification = null);
    public sealed record Refused(string PullRequest, string Reason, Verification? Verification = null);

    // skipped: the gates the token of a run that continues another passed without a result of their own that took the
    // port it took, as a person agreed to (RunWalk.SkippedGates): they are left out while the run has run none of them.
    internal static async Task<Verification?> Verify(string directory, string? head, WorkflowDefinition definition,
        BlockExecution merge, IReadOnlyList<BlockRow> history, CancellationToken token, IReadOnlyCollection<string>? skipped = null)
    {
        var repo = definition.Block(merge.BlockId).Repo;
        var ids = definition.Blocks.Where(b => b.Type == "checks" && b.Repo == repo).Select(b => b.Id).ToHashSet();
        // Include parallel gates too. A new round that hasn't passed yet supersedes an earlier green one. A round carried
        // from the run before counts only when it was a Quality gates block of the same repository that has not changed
        // since, and no later round of it failed or stopped.
        var gates = new List<Gate>();
        foreach (var group in history.Where(b => ids.Contains(b.BlockId)).GroupBy(b => b.BlockId))
        {
            if (skipped?.Contains(group.Key) == true && group.All(b => b.CarriedFrom != null)) continue;
            var row = group.MaxBy(b => b.Round)!;
            if (row.CarriedFrom != null && !(RunEngine.MadeOf(row) is { Type: "checks", Changed: false, Unconfirmed: false } made && made.Repo == repo))
            {
                gates.Add(new(row.BlockId, row.Round, null, false));
                continue;
            }
            using var output = JsonDocument.Parse(row.Output ?? "{}");
            var revision = CheckedRevision.From(output.RootElement);
            var passed = row.Status == BlockStatus.Done && row.Port == "pass";
            gates.Add(new(row.BlockId, row.Round, revision?.Tree, passed && revision is { Changed: false })
            {
                PassedWithoutRevision = passed && revision == null
            });
        }
        if (gates.Count == 0) return null;

        // Follow recorded transitions, not block names or the newest review of an unrelated branch.
        // A round is visited once: no history of causes, however it came to be, makes the path go round.
        var rounds = history.ToDictionary(b => (b.BlockId, b.Round));
        var path = new List<BlockCause>();
        var step = rounds[(merge.BlockId, merge.Round)];
        var visited = new HashSet<(string, int)> { (merge.BlockId, merge.Round) };
        while (Facts.Cause(step) is { } cause && rounds.TryGetValue((cause.Block, cause.Round), out var prior) && visited.Add((cause.Block, cause.Round)))
        {
            path.Add(cause);
            if (ids.Contains(cause.Block)) break;
            step = prior;
        }
        path.Reverse();
        var tree = await Git.CommitTree(directory, head, token);
        return new(Git.IsCommitId(head) ? head : null, tree, gates.ToArray(), path.ToArray());
    }

    // How long a pull request without checks is looked at again before it counts as one without CI, and how often.
    public static readonly TimeSpan NoChecksGrace = TimeSpan.FromMinutes(2), LookAgain = TimeSpan.FromSeconds(15);

    // method: merge, squash or rebase. head: the commit that may be merged; GitHub refuses when the branch has
    // moved past it. deleteBranch: the branch of the pull request on GitHub; the local one goes with the worktree.
    public static async Task<(string Port, object Output)> Land(string pullRequest, string? head, string method, bool deleteBranch,
        Func<string[], Task<CliResult>> gh, Func<TimeSpan, Task> wait, TimeSpan? grace = null, Verification? verification = null)
    {
        if (verification != null && (!verification.Matches || verification.Head != head))
        {
            var missing = verification.Gates.FirstOrDefault(g => g.PassedWithoutRevision);
            return ("checks-failed", new ChecksFailed(pullRequest, [], missing != null
                ? $"Gate '{missing.Block}' has no Git evidence. Older Factory versions did not record it. Run the gate again in Git before approving the merge."
                : verification.Tree == null
                ? "The local gates need a full PR head commit available in this repository. No merge was attempted."
                : "The PR head does not have a passing set of local checks for its tree. Run the gates again.", verification));
        }
        var checks = "passed";
        var waited = TimeSpan.Zero;
        while (true)
        {
            var watched = await gh(["pr", "checks", pullRequest, "--watch", "--fail-fast"]);
            if (watched.ExitCode == 0) break;
            if (NoChecks(watched))
            {
                // GitHub makes the checks a little after a push: a pull request without any is looked at again for a while.
                if (waited >= (grace ?? NoChecksGrace)) { checks = "none"; break; }
                await wait(LookAgain);
                waited += LookAgain;
                continue;
            }
            if (watched.ExitCode == Cli.TimedOut)
                return ("checks-failed", new ChecksFailed(pullRequest, [], "The checks did not finish within the time limit of the block.", verification));
            var failed = await FailedChecks(pullRequest, gh);
            var summary = failed.Length == 0 ? Said(watched)
                : $"{failed.Length} check{(failed.Length == 1 ? "" : "s")} failed: " + string.Join(", ", failed.Select(c => c.Name));
            return ("checks-failed", new ChecksFailed(pullRequest, failed, summary, verification));
        }

        List<string> merge = ["pr", "merge", pullRequest, "--" + method];
        if (!string.IsNullOrWhiteSpace(head)) merge.AddRange(["--match-head-commit", head]);
        var merged = await gh([.. merge]);
        if (merged.ExitCode != 0) return ("refused", new Refused(pullRequest, Said(merged), verification));

        string? mergeCommit = null, branch = null;
        var view = await gh(["pr", "view", pullRequest, "--json", "mergeCommit,headRefName"]);
        if (view.ExitCode == 0)
        {
            try
            {
                using var json = JsonDocument.Parse(view.Stdout);
                if (json.RootElement.TryGetProperty("mergeCommit", out var commit) && commit.ValueKind == JsonValueKind.Object && commit.TryGetProperty("oid", out var oid))
                    mergeCommit = oid.GetString();
                if (json.RootElement.TryGetProperty("headRefName", out var name)) branch = name.GetString();
            }
            catch (JsonException) { }
        }
        var deleted = deleteBranch && branch != null
            && (await gh(["api", "-X", "DELETE", "repos/{owner}/{repo}/git/refs/heads/" + branch])).ExitCode == 0;
        return ("merged", new Merged(pullRequest, head, mergeCommit, checks, deleted, verification));
    }

    private static bool NoChecks(CliResult result) =>
        (result.Stderr + result.Stdout).Contains("no checks reported", StringComparison.OrdinalIgnoreCase);

    private static async Task<FailedCheck[]> FailedChecks(string pullRequest, Func<string[], Task<CliResult>> gh)
    {
        // gh ends with 1 when a check failed and with 8 while some are pending; the list is in its output either way.
        var listed = await gh(["pr", "checks", pullRequest, "--json", "name,bucket,state,link"]);
        try
        {
            using var json = JsonDocument.Parse(listed.Stdout);
            return json.RootElement.EnumerateArray()
                .Where(c => c.TryGetProperty("bucket", out var bucket) && bucket.GetString() is "fail" or "cancel")
                .Select(c => new FailedCheck(c.GetProperty("name").GetString() ?? "",
                    c.TryGetProperty("state", out var state) ? state.GetString() : null, c.TryGetProperty("link", out var link) ? link.GetString() : null))
                .ToArray();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException) { return []; }
    }

    private static string Said(CliResult result)
    {
        var text = (result.Stderr.Trim().Length > 0 ? result.Stderr : result.Stdout).Trim();
        return text.Length > 0 ? text : $"gh ended with exit code {result.ExitCode}.";
    }
}
