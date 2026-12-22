using System.Text.Json;
using Factory.Contracts;

namespace Factory.Service;

// The merge block: it waits for the checks of a pull request and merges exactly the commit a person approved.
// gh runs the GitHub CLI and wait waits between looks, so the block is tested without GitHub.
public static partial class MergeModule
{
    public sealed record FailedCheck(string Name, string? State, string? Link);

    public sealed record Gate(string Block, int Round, string? Tree, bool Passed)
    {
        internal bool PassedWithoutRevision { get; init; }
        public string? InvocationId { get; init; }
        public int? Attempt { get; init; }
        public string? EvidenceFault { get; init; }
    }
    public sealed record EvidenceStep(string InvocationId, string Block, int Round, string? Port);
    public sealed record Verification(string? Head, string? Tree, Gate[] Gates, BlockCause[] Path)
    {
        public bool Matches => Tree != null && Gates.All(g => g.Passed && g.Tree == Tree);
        public EvidenceStep[]? ScopedPath { get; init; }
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
        Func<string[], Task<CliResult>> gh, Func<TimeSpan, Task> wait, TimeSpan? grace = null, Verification? verification = null,
        Func<string[], Task<(CliResult? Result, Verification? Evidence)>>? admitMerge = null)
    {
        if (Refusal() is { } initial) return ("checks-failed", initial);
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
        CliResult merged;
        if (admitMerge == null) merged = await gh([.. merge]);
        else
        {
            var admitted = await admitMerge([.. merge]);
            verification = admitted.Evidence;
            if (Refusal() is { } stale) return ("checks-failed", stale);
            merged = admitted.Result ?? throw new InvalidOperationException("The merge was not admitted.");
        }
        if (DefinitivelyRefused(merged)) return ("refused", new Refused(pullRequest, Said(merged), verification));
        if (merged.ExitCode != 0) throw EarlierMerge();

        // A zero exit may schedule a merge instead of performing one, without any CLI output.
        // Verify the state before reporting success or deleting the branch, and keep the query in the journal.
        var view = await gh(["pr", "view", pullRequest, "--json", "state,mergeCommit,headRefName"]);
        if (MergeObservation(view) is not { } observation) throw EarlierMerge();
        var (mergeCommit, branch) = observation;
        var deleted = deleteBranch && branch != null
            && (await gh(["api", "-X", "DELETE", "repos/{owner}/{repo}/git/refs/heads/" + branch])).ExitCode == 0;
        return ("merged", new Merged(pullRequest, head, mergeCommit, checks, deleted, verification));

        ChecksFailed? Refusal()
        {
            if (MayMerge(head, verification)) return null;
            var refused = verification!;
            var old = refused.ScopedPath == null ? refused.Gates.FirstOrDefault(g => g.PassedWithoutRevision) : null;
            return new ChecksFailed(pullRequest, [], old != null
                ? $"Gate '{old.Block}' has no Git evidence. Older Factory versions did not record it. Run the gate again in Git before approving the merge."
                : refused.Tree == null
                ? "The local gates need a full PR head commit available in this repository. No merge was attempted."
                : "The PR head does not have a current passing set of local checks for its tree. Run the gates again.", refused);
        }
    }

    internal static bool MayMerge(string? head, Verification? verification) =>
        verification == null || verification.Matches && verification.Head == head;

    internal static string[] CliWords(CallRow call)
    {
            try { return JsonSerializer.Deserialize<string[]>(call.Argument, WorkflowDefinition.Json) ?? []; }
        catch (JsonException) { return []; }
    }

    internal static bool IsMergeIntent(CallRow call) =>
        call.Name == "cli.run" && CliWords(call) is ["gh", "pr", "merge", ..];

    internal static bool IsMergeIntent(CallRow call, string target) =>
        call.Name == "cli.run" && CliWords(call) is ["gh", "pr", "merge", var pr, ..] && SamePullRequest(pr, target);

    private static bool SamePullRequest(string first, string second)
    {
        if (string.Equals(first, second, StringComparison.OrdinalIgnoreCase)) return true;
        var (number, repo) = Address(first);
        var (otherNumber, otherRepo) = Address(second);
        return number != null && number == otherNumber &&
            (repo == null || otherRepo == null || string.Equals(repo, otherRepo, StringComparison.OrdinalIgnoreCase));

        static (string? Number, string? Repo) Address(string text)
        {
            string? repo = null;
            if (Uri.TryCreate(text, UriKind.Absolute, out var url) &&
                url.AbsolutePath.Trim('/').Split('/') is [var owner, var name, "pull", var number])
            {
                text = number;
                repo = $"{url.Host}/{owner}/{name}";
            }
            return text.Length != 0 && text.All(char.IsAsciiDigit) ? (text.TrimStart('0'), repo) : (null, null);
        }
    }

    internal static bool SuccessfulIntent(CallRow call, IEnumerable<CallRow> journal) =>
        IsMergeIntent(call) && (call.State == ReviewedApplied || SavedObservation(call, journal) != null);

    internal static bool BlocksAnotherMerge(CallRow call) =>
        IsMergeIntent(call) && !RejectedIntent(call);

    internal const string ReviewedNotApplied = "merge-reviewed-not-applied", ReviewedApplied = "merge-reviewed-applied";

    internal static bool ReviewedIntent(CallRow call) =>
        IsMergeIntent(call) && call.State is ReviewedApplied or ReviewedNotApplied;

    internal static bool RejectedIntent(CallRow call) =>
        IsMergeIntent(call) && (call.State == ReviewedNotApplied || RecordedOutcome(call) is { } result && DefinitivelyRefused(result));

    // Not all nonzero exits reject the mutation: a timeout or transport failure may hide it.
    // Recognize only the specific GraphQL refusals and the CLI's preflight conflict diagnostic.
    private static bool DefinitivelyRefused(CliResult result)
    {
        if (result.ExitCode != 1 || !string.IsNullOrWhiteSpace(result.Stdout)) return false;
        var error = result.Stderr.Trim();
        return error is "GraphQL: Head branch was modified. Review and try the merge again. (mergePullRequest)"
            or "GraphQL: Pull Request is not mergeable (mergePullRequest)"
            || System.Text.RegularExpressions.Regex.IsMatch(error,
                @"\A(?:[^\s]+ )?Pull request [A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+#[0-9]+ is not mergeable: (?:the merge commit cannot be cleanly created|the base branch policy prohibits the merge|the head branch is not up to date with the base branch)\.(?:\r?\n|\z)");
    }

    internal static (string Port, object Output)? Recover(IReadOnlyCollection<CallRow> journal)
    {
        if (journal.Any(c => c.Name != "cli.run" || CliWords(c) is not ["gh", ..])) throw EarlierMerge();
        var merges = journal.Where(IsMergeIntent).ToArray();
        if (merges.Length == 0) return null;
        if (merges is not [var merge] || CliWords(merge) is not ["gh", "pr", "merge", var pr, _, .. var options]
            || options is not ([] or ["--match-head-commit", _]))
            throw EarlierMerge();
        var outcome = RecordedOutcome(merge);
        if (RejectedIntent(merge)) return ("refused", new Refused(pr, merge.State == ReviewedNotApplied
            ? "A person verified that the earlier merge did not take effect." : Said(outcome!)));
        if (SavedObservation(merge, journal) is not { } observation) throw EarlierMerge();
        // On recovery, use only the recorded effects. Never call GitHub again.
        var (commit, branch) = observation;
        var deleted = branch != null && journal.Any(c => c.Name == "cli.run" && CliWords(c) is ["gh", "api", "-X", "DELETE", var path]
            && path == "repos/{owner}/{repo}/git/refs/heads/" + branch && RecordedOutcome(c) is { ExitCode: 0 });
        return ("merged", new Merged(pr, options.Length == 2 ? options[1] : null, commit, "recorded", deleted));
    }

    private static (string? Commit, string? Branch)? SavedObservation(CallRow merge, IEnumerable<CallRow> journal)
    {
        if (RecordedOutcome(merge) is not { ExitCode: 0 } || CliWords(merge) is not ["gh", "pr", "merge", var pr, ..]) return null;
        var prefix = merge.Key[..(merge.Key.LastIndexOf('/') + 1)];
        var view = journal.FirstOrDefault(c => c.Name == "cli.run" && c.InvocationId == merge.InvocationId &&
            c.StartedAt >= merge.StartedAt && c.Key.StartsWith(prefix, StringComparison.Ordinal) && c.Key.AsSpan(prefix.Length).IndexOf('/') < 0 &&
            CliWords(c) is ["gh", "pr", "view", var target, "--json", "state,mergeCommit,headRefName" or "mergeCommit,headRefName"] && target == pr);
        return view == null ? null : MergeObservation(RecordedOutcome(view), legacy: CliWords(view)[^1] == "mergeCommit,headRefName");
    }

    private static (string? Commit, string? Branch)? MergeObservation(CliResult? view, bool legacy = false)
    {
        if (view is not { ExitCode: 0 }) return null;
        try
        {
            using var json = JsonDocument.Parse(view.Stdout);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var commit = root.TryGetProperty("mergeCommit", out var merge) && merge.ValueKind == JsonValueKind.Object ? Text(merge, "oid") : null;
            // Older journals queried the merge commit, but not the state.
            if (legacy ? string.IsNullOrEmpty(commit) : Text(root, "state") != "MERGED") return null;
            return (commit, Text(root, "headRefName"));
        }
        catch (JsonException) { return null; }

        static string? Text(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    internal static CliResult? RecordedOutcome(CallRow call)
    {
        if (call.EndedAt == null || call.Result == null) return null;
        try
        {
            using var result = JsonDocument.Parse(call.Result);
            return result.RootElement.ValueKind == JsonValueKind.Object &&
                result.RootElement.TryGetProperty("exitCode", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out _)
                ? result.RootElement.Deserialize<CliResult>(WorkflowDefinition.Json) : null;
        }
        catch (JsonException) { return null; }
    }

    internal static InterruptedException EarlierMerge() => new(new(
        "Ein früherer Merge-Aufruf muss geprüft werden. Der Merge wird nicht erneut ausgeführt.",
        "An earlier merge call needs review. The merge will not be attempted again."));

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
