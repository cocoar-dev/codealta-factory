using System.Text.Json;
using System.Text.RegularExpressions;
using Factory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Factory.Service;

public static class CheckpointState { public const string Pending = "pending", Complete = "complete", Incomplete = "incomplete", Failed = "failed"; }

// What a checkpoint leaves out of a repository, by kind: a file is not in it (large, confidential, nested), or only
// part of it is (submodule: its commit without its changes; lfs: its pointer, the content only in the local LFS store).
public static class CheckpointGaps { public const string Large = "large", Confidential = "confidential", Nested = "nested", Submodule = "submodule", Lfs = "lfs"; }

public static partial class Git
{
    // A new file above this size is left out of a checkpoint: it would stay in the object store of the repository
    // until the checkpoint goes.
    internal const long LargeFile = 50L * 1024 * 1024;
    // How many ignored paths a checkpoint names, so that nobody takes them to be in it.
    private const int IgnoredNamed = 20;
    // How many of the files that differ from HEAD it names.
    private const int ChangedNamed = 100;

    // New files whose names say that they may hold a secret. Confidentiality comes before completeness: they are left
    // out and named. A file git tracks already is in the repository and stays in the checkpoint.
    [GeneratedRegex(@"(^|/)(\.env(\.[^/]*)?|[^/]*\.(pem|key|p12|pfx|keystore|jks)|id_(rsa|dsa|ecdsa|ed25519)|\.npmrc|\.netrc|credentials(\.[^/]*)?|secrets?(\.[^/]*)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex Confidential();

    private static readonly Dictionary<string, string> Identity = new()
    {
        ["GIT_AUTHOR_NAME"] = "CodeAlta Factory", ["GIT_AUTHOR_EMAIL"] = "factory@codealta.invalid",
        ["GIT_COMMITTER_NAME"] = "CodeAlta Factory", ["GIT_COMMITTER_EMAIL"] = "factory@codealta.invalid"
    };

    public static string CheckpointRef(string runId, int number) => $"refs/factory/{runId}/{number}";

    private static string[] Listed(string output) => output.Split('\0', StringSplitOptions.RemoveEmptyEntries);

    // The files of a working tree as a commit under a reference outside the branches: what git would commit of them now,
    // edits and new files included, ignored files left out, without touching HEAD, the index or the files.
    // reference null: only says what the checkpoint would be, and leaves nothing in the repository.
    internal static async Task<CheckpointRepo> Checkpoint(string directory, string name, string? reference, string message, CancellationToken token)
    {
        var paths = await Cli.RunProgramAsync(directory, "git", ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-path", "index", "--git-path", "objects"], token,
            environment: new Dictionary<string, string> { ["LC_ALL"] = "C" });
        var files = paths.Stdout.TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        if (paths.ExitCode != 0 || files.Length != 3)
            throw new FactoryException(new($"{directory} ist kein Git-Arbeitsverzeichnis.", $"{directory} is no git working tree."));
        var (top, index, objects) = (files[0], files[1], files[2]);
        var temp = Directory.CreateTempSubdirectory("factory-checkpoint-");
        try
        {
            var copy = Path.Combine(temp.FullName, "index");
            if (File.Exists(index)) File.Copy(index, copy);
            var env = new Dictionary<string, string>(Identity) { ["GIT_INDEX_FILE"] = copy, ["GIT_NO_REPLACE_OBJECTS"] = "1" };
            if (reference == null)
            {
                env["GIT_OBJECT_DIRECTORY"] = Directory.CreateDirectory(Path.Combine(temp.FullName, "objects")).FullName;
                env["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = objects;
            }
            async Task<string> Read(params string[] args)
            {
                var result = await Cli.RunProgramAsync(top, "git", ["-c", "core.hooksPath=" + temp.FullName, "-c", "core.fsmonitor=false", .. args], token, environment: env);
                if (result.ExitCode != 0)
                    throw new FactoryException(new($"git {args[0]}: {result.Stderr.Trim()}", $"git {args[0]}: {result.Stderr.Trim()}"));
                return result.Stdout.TrimEnd('\r', '\n');
            }

            var head = await Cli.RunProgramAsync(top, "git", ["rev-parse", "--verify", "--quiet", "HEAD"], token);
            if (head.ExitCode is not (0 or 1)) throw new FactoryException(new("HEAD im Arbeitsverzeichnis ist nicht lesbar.", "Cannot read HEAD in the working tree."));
            var parent = head.ExitCode == 0 ? head.Stdout.Trim() : null;

            // What is left out is decided before anything is added: a file that is left out never reaches the object store.
            var gaps = new List<CheckpointGap>();
            var left = new List<string>();
            var fresh = Listed(await Read("ls-files", "--others", "--exclude-standard", "-z"));
            foreach (var path in fresh)
            {
                // Git does not look into a repository inside the working tree: it names its folder.
                if (path.EndsWith('/')) { gaps.Add(new(CheckpointGaps.Nested, path)); left.Add(path.TrimEnd('/')); continue; }
                if (Confidential().IsMatch(path)) { gaps.Add(new(CheckpointGaps.Confidential, path)); left.Add(path); continue; }
                var file = new FileInfo(Path.Combine(top, path));
                if (file.Exists && file.LinkTarget == null && file.Length > LargeFile) { gaps.Add(new(CheckpointGaps.Large, path)); left.Add(path); }
            }
            foreach (var entry in Listed(await Read("ls-files", "--stage", "-z")).Where(e => e.StartsWith("160000 ", StringComparison.Ordinal)))
            {
                var submodule = entry[(entry.IndexOf('\t') + 1)..];
                if (!Path.Exists(Path.Combine(top, submodule, ".git"))) continue;
                var changed = await Cli.RunProgramAsync(Path.Combine(top, submodule), "git", ["status", "--porcelain"], token);
                if (changed.ExitCode != 0 || changed.Stdout.Trim().Length > 0) gaps.Add(new(CheckpointGaps.Submodule, submodule));
            }

            var spec = Path.Combine(temp.FullName, "pathspec");
            await File.WriteAllTextAsync(spec, string.Concat(new[] { ":/" }.Concat(left.Select(path => ":(exclude,top,literal)" + path)).Select(line => line + "\0")), token);
            await Read("add", "--all", "--pathspec-from-file=" + spec, "--pathspec-file-nul");
            var tree = await Read("write-tree");

            // What the checkpoint holds beyond HEAD: the files that differ from it.
            var differing = parent == null ? Listed(await Read("ls-files", "-z")) : Listed(await Read("diff", "--cached", "--name-only", "--no-renames", "-z", parent));
            long bytes = 0;
            foreach (var path in differing)
            {
                var file = new FileInfo(Path.Combine(top, path));
                if (file.Exists && file.LinkTarget == null) bytes += file.Length;
            }
            foreach (var chunk in differing.Chunk(200))
            {
                string[] asked = ["check-attr", "-z", "filter", "--", .. chunk];
                var attributes = Listed(await Read(asked));
                for (var i = 0; i + 2 < attributes.Length; i += 3)
                    if (attributes[i + 2] == "lfs") gaps.Add(new(CheckpointGaps.Lfs, attributes[i]));
            }
            var ignored = Listed(await Read("ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "-z"));

            string? commit = null;
            if (reference != null)
            {
                commit = parent == null ? await Read("commit-tree", tree, "-m", message) : await Read("commit-tree", tree, "-p", parent, "-m", message);
                // Only a reference that is not there yet: a checkpoint is never written over.
                await Read("update-ref", reference, commit, "");
            }
            return new CheckpointRepo(name, reference, commit, tree, parent, differing.Length, bytes, gaps.OrderBy(g => g.Kind).ThenBy(g => g.Path, StringComparer.Ordinal).ToArray(),
                ignored.Take(IgnoredNamed).ToArray(), ignored.Length, differing.Take(ChangedNamed).ToArray());
        }
        finally { Discard(temp, token); }
    }

    // Removes a reference of the Factory, when it is there.
    internal static async Task DropRef(string directory, string reference)
    {
        if (!reference.StartsWith("refs/factory/", StringComparison.Ordinal)) return;
        try { await Run(directory, "update-ref", "-d", reference); }
        catch (Exception error) when (error is FactoryException or System.ComponentModel.Win32Exception) { }
    }

    // The checkpoint references of a run in a repository.
    internal static async Task<string[]> CheckpointRefs(string directory, string runId)
    {
        try { return (await Run(directory, "for-each-ref", "--format=%(refname)", $"refs/factory/{runId}/")).Split('\n', StringSplitOptions.RemoveEmptyEntries); }
        catch (Exception error) when (error is FactoryException or System.ComponentModel.Win32Exception) { return []; }
    }
}

public sealed partial class RunEngine
{
    // A run owns the worktree it names while no run continues it: the one that continues it owns it from then on, and
    // what the earlier run names is where it worked, not what it may change or remove.
    internal static bool Owns(RunRow run) => !string.IsNullOrEmpty(run.Worktree) && run.ContinuedBy == null;

    private static FactoryException NotOwner(RunRow run) => new(run.ContinuedBy != null
        ? M($"Den Worktree dieses Laufs hat Lauf {run.ContinuedBy} übernommen.", $"Run {run.ContinuedBy} took over the worktree of this run.")
        : M("Dieser Lauf hat keinen eigenen Worktree.", "This run has no worktree of its own."));

    internal static Checkpoint Describe(CheckpointRow row) => new(row.Number, row.At.ToString("O"), row.Kind, row.State, row.Label, row.AfterBlock, row.AfterRound,
        JsonSerializer.Deserialize<CheckpointRepo[]>(row.Repos, WorkflowDefinition.Json) ?? [],
        row.By == null ? null : JsonSerializer.Deserialize<RunOrigin>(row.By, WorkflowDefinition.Json), row.Problem == null ? null : Message.FromWire(row.Problem));

    // The working trees of a run: its own under the name "", then those of its further repositories.
    private static async Task<List<(string Name, string Directory)>> Worktrees(FactoryDb db, RunRow run) =>
        [(Name: "", Directory: run.Worktree!), .. (await db.RunRepos.AsNoTracking().Where(r => r.RunId == run.Id && r.Worktree != null).OrderBy(r => r.Name).ToListAsync())
            .Select(r => (r.Name, Directory: r.Worktree!))];

    internal static string StateOf(IEnumerable<CheckpointRepo> repos) => repos.Any(r => r.Gaps.Length > 0) ? CheckpointState.Incomplete : CheckpointState.Complete;

    // What a checkpoint of the run would hold now, without leaving anything in a repository or the database.
    public async Task<CheckpointRepo[]> CheckpointPreview(string runId, CancellationToken token = default)
    {
        List<(string Name, string Directory)> worktrees;
        await using (var db = store.Open())
        {
            var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId, token) ?? throw NoRun(runId);
            if (!Owns(run)) throw NotOwner(run);
            worktrees = await Worktrees(db, run);
        }
        var repos = new List<CheckpointRepo>();
        foreach (var (name, directory) in worktrees) repos.Add(await Git.Checkpoint(directory, name, null, "", token));
        return repos.ToArray();
    }

    // Keeps the files of the run as they are now under refs/factory/<run>/<number> of each of its repositories.
    // The row is written before git and completed after it: a service that ends in between leaves a row that says so.
    // kind wait: when a wait block began to wait; nothing is kept while another block works, or when the files are those
    // of the checkpoint before.
    // Returns null for a checkpoint of kind wait that was not taken.
    public Task<Checkpoint?> Checkpoint(string runId, string kind = "manual", string? label = null, RunOrigin? by = null, CancellationToken token = default) =>
        Checkpoint(runId, kind, label, by, null, token);

    // at: called after each step of the checkpoint, with its name; a test ends the service there.
    internal async Task<Checkpoint?> Checkpoint(string runId, string kind, string? label, RunOrigin? by, Action<string>? at, CancellationToken token)
    {
        var gate = gates.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(token);
        try
        {
            await using var db = store.Open();
            var run = await db.Runs.FindAsync([runId], token) ?? throw NoRun(runId);
            var row = await Take(db, run, kind, label, by, at, token);
            if (row != null) changed?.Invoke(run.Connection, run.Id, run.Project);
            return row == null ? null : Describe(row);
        }
        finally { gate.Release(); }
    }

    // The checkpoint itself, for who holds the lock of the run.
    private async Task<CheckpointRow?> Take(FactoryDb db, RunRow run, string kind, string? label, RunOrigin? by, Action<string>? at, CancellationToken token)
    {
        if (!Owns(run))
        {
            if (kind is "wait" or "finish") return null;
            throw NotOwner(run);
        }
        var definition = Definition(run);
        var scoped = HasInvocationGraph(definition);
        var work = scoped ? await ReadRunWork(db, run, definition, token) : null;
        var rows = work?.Rows ?? await db.Blocks.AsNoTracking().Where(b => b.RunId == run.Id).ToListAsync(token);
        if (work != null)
        {
            if (kind == "wait" && !rows.Any(r => r.Status == BlockStatus.Waiting)) return null;
            var busy = InvocationHandoverFault(run, work);
            if (busy == null && PreparingWorktree(run, await db.RunRepos.AsNoTracking().Where(r => r.RunId == run.Id).ToListAsync(token)))
                busy = M("Ein Worktree wird noch vorbereitet.", "A worktree is still being prepared.");
            if (busy != null)
            {
                if (kind is "wait" or "finish") return null;
                throw new FactoryException(busy);
            }
        }
        var worktrees = await Worktrees(db, run);
        var before = await db.Checkpoints.Where(c => c.RunId == run.Id).OrderByDescending(c => c.Number).FirstOrDefaultAsync(token);
        if (kind is "wait" or "finish")
        {
            if (kind == "wait" && !scoped && rows.Any(r => r.Status is BlockStatus.Running or BlockStatus.Asking)) return null;
            // The same files as before, as after a decision that changed nothing: no second checkpoint of them.
            if (before is { State: CheckpointState.Complete or CheckpointState.Incomplete })
            {
                var now = new List<string>();
                foreach (var (name, directory) in worktrees) now.Add((await Git.Checkpoint(directory, name, null, "", token)).Tree);
                if (Describe(before).Repos.Select(r => r.Tree).SequenceEqual(now)) return null;
            }
        }
        var last = rows.Where(r => r.Status == BlockStatus.Done && (work == null || work.Block(r)?.Type is not ("flow" or "exit"))).MaxBy(r => r.EndedAt);
        var row = new CheckpointRow
        {
            RunId = run.Id, Number = (before?.Number ?? 0) + 1, At = DateTime.UtcNow, Kind = kind, State = CheckpointState.Pending,
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(), AfterBlock = last == null ? null : work?.PublicBlock(last) ?? last.BlockId,
            AfterRound = last?.InvocationId == "" ? last.Round : null, Repos = "[]",
            By = by == null ? null : JsonSerializer.Serialize(by, WorkflowDefinition.Json)
        };
        db.Checkpoints.Add(row);
        await db.SaveChangesAsync(token);
        at?.Invoke("pending");

        var reference = Git.CheckpointRef(run.Id, row.Number);
        var repos = new List<CheckpointRepo>();
        try
        {
            foreach (var (name, directory) in worktrees)
            {
                repos.Add(await Git.Checkpoint(directory, name, reference, $"Factory checkpoint {run.Id} #{row.Number}" + (row.Label == null ? "" : ": " + row.Label), token));
                at?.Invoke("ref:" + name);
            }
            row.State = StateOf(repos);
        }
        catch (Exception error) when (error is FactoryException or IOException or UnauthorizedAccessException)
        {
            // A checkpoint of some of the repositories is none: what was written of it goes.
            foreach (var (_, directory) in worktrees) await Git.DropRef(directory, reference);
            repos.Clear();
            row.State = CheckpointState.Failed;
            row.Problem = TextOf(error).ToWire();
        }
        row.Repos = JsonSerializer.Serialize(repos, WorkflowDefinition.Json);
        Record(db, run.Id, "checkpoint", by: by, detail: JsonSerializer.Serialize(new { number = row.Number, kind, state = row.State }, WorkflowDefinition.Json));
        await db.SaveChangesAsync(token);
        at?.Invoke("complete");
        return row;
    }

    // After a start of the service: a checkpoint whose row was written and never completed says that it failed, and what
    // it left in the repositories goes. The run it belongs to stands where it stood.
    private async Task SettleCheckpoints()
    {
        await using var db = store.Open();
        foreach (var row in await db.Checkpoints.Where(c => c.State == CheckpointState.Pending).ToListAsync())
        {
            if (await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == row.RunId) is { Worktree: not null } run)
                foreach (var (_, directory) in await Worktrees(db, run))
                    if (Directory.Exists(directory)) await Git.DropRef(directory, Git.CheckpointRef(row.RunId, row.Number));
            row.State = CheckpointState.Failed;
            row.Problem = M("Der Service endete, während der Checkpoint geschrieben wurde.", "The service ended while the checkpoint was written.").ToWire();
        }
        await db.SaveChangesAsync();
    }

    // The references of the checkpoints of a run go with the run, unless a run that continues it is still there: that
    // one began with them. They go with that run then, since the run before it is gone.
    private static async Task DropCheckpoints(FactoryDb db, RunRow run)
    {
        var directories = new[] { run.ProjectDirectory }.Concat(await db.RunRepos.AsNoTracking().Where(r => r.RunId == run.Id).Select(r => r.Directory).ToListAsync())
            .Where(Directory.Exists).ToArray();
        var gone = new List<string>();
        if (run.ContinuedBy == null || !await db.Runs.AsNoTracking().AnyAsync(r => r.Id == run.ContinuedBy)) gone.Add(run.Id);
        if (run.Continues != null && !await db.Runs.AsNoTracking().AnyAsync(r => r.Id == run.Continues)) gone.Add(run.Continues);
        foreach (var directory in directories)
            foreach (var id in gone)
                foreach (var reference in await Git.CheckpointRefs(directory, id)) await Git.DropRef(directory, reference);
        db.Checkpoints.RemoveRange(await db.Checkpoints.Where(c => c.RunId == run.Id).ToListAsync());
    }
}
