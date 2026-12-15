using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// The files of a run kept as a checkpoint: a commit under a reference outside the branches, which changes nothing a
// person or an agent sees of the working tree, says what it leaves out, and is told from one that was never finished.
public class CheckpointTests
{
    // A project in git with an ignored folder, and a run that works in a worktree of its own and waits for a person.
    internal static async Task<(RunInfo Run, string Worktree)> Waiting(TestFactory factory, string workflow = "build", object? settings = null)
    {
        if (!Directory.Exists(Path.Combine(factory.Project, ".git")))
        {
            RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
            File.WriteAllText(factory.File(".gitignore"), "cache/\n");
            File.WriteAllText(factory.File("tracked.txt"), "as committed\n");
            RepoTests.Commit(factory.Project, "base");
        }
        factory.Workflow(workflow, settings ?? new { worktree = true, keepWorktree = true }, [Command("work", "exit 0"), Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = await factory.Start(workflow);
        // The checkpoint of the wait block is taken beside the run: a run with a worktree has it a moment after it waits.
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "owner" && b.Status == BlockStatus.Waiting) && (r.Worktree == null || r.Checkpoints!.Length > 0),
            "the run waits for its owner");
        await factory.Core.Engine.Settled();
        return (run, run.Worktree!);
    }

    private static void Write(string worktree, string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(worktree, path))!);
        File.WriteAllText(Path.Combine(worktree, path), text);
    }

    // How git ended, for what may fail.
    private static int Exit(string directory, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var git = System.Diagnostics.Process.Start(start)!;
        git.StandardOutput.ReadToEnd();
        git.StandardError.ReadToEnd();
        git.WaitForExit();
        return git.ExitCode;
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [Fact]
    public async Task A_checkpoint_keeps_the_files_git_would_commit_and_names_what_it_leaves_out()
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await Waiting(factory);
        // The run did nothing to its files yet: the checkpoint of the wait block holds nothing beyond HEAD.
        var first = Assert.Single((await factory.Core.Engine.Get(run.Id, false)).Checkpoints!);
        Assert.Equal(("wait", CheckpointState.Complete, 1, 0), (first.Kind, first.State, first.Number, first.Repos.Single().Files));

        Write(worktree, "tracked.txt", "edited\n");
        Write(worktree, "src/new.txt", "new and not committed\n");
        Write(worktree, "cache/import.bin", "ignored");
        Write(worktree, ".env", "TOKEN=secret");
        Write(worktree, "keys/deploy.pem", "secret");
        using (var large = File.Create(Path.Combine(worktree, "recording.mov"))) large.SetLength(Git.LargeFile + 1);
        RepoTests.Git(worktree, "init", "--quiet", Path.Combine(worktree, "vendor"));
        Write(worktree, "vendor/readme.txt", "another repository");
        var status = RepoTests.Output(worktree, "status", "--porcelain");
        var head = RepoTests.Output(worktree, "rev-parse", "HEAD");
        var index = File.ReadAllBytes(RepoTests.Output(worktree, "rev-parse", "--path-format=absolute", "--git-path", "index"));

        var kept = (await factory.Core.Engine.Checkpoint(run.Id, label: "before the rework", by: new RunOrigin("canvas")))!;
        Assert.Equal((2, "manual", CheckpointState.Incomplete, "before the rework", "work", new RunOrigin("canvas")),
            (kept.Number, kept.Kind, kept.State, kept.Label, kept.AfterBlock, kept.By));
        var repo = Assert.Single(kept.Repos);
        Assert.Equal(("", $"refs/factory/{run.Id}/2", head, 2), (repo.Name, repo.Ref, repo.Head, repo.Files));
        Assert.Equal([(CheckpointGaps.Confidential, ".env"), (CheckpointGaps.Confidential, "keys/deploy.pem"), (CheckpointGaps.Large, "recording.mov"), (CheckpointGaps.Nested, "vendor/")],
            repo.Gaps.Select(g => (g.Kind, g.Path)));
        Assert.Equal(["cache/"], repo.Ignored);
        Assert.Equal(1, repo.IgnoredCount);
        Assert.Equal(["src/new.txt", "tracked.txt"], repo.Changed!);

        // It is a commit on the HEAD of the worktree, with the files as they are, in no branch.
        Assert.Equal(repo.Commit, RepoTests.Output(factory.Project, "rev-parse", repo.Ref + "^{commit}"));
        Assert.Equal(head, RepoTests.Output(factory.Project, "rev-parse", repo.Commit + "^"));
        Assert.Equal([".gitignore", "src/new.txt", "tracked.txt"], Lines(RepoTests.Output(factory.Project, "ls-tree", "-r", "--name-only", repo.Commit!)));
        Assert.Equal("edited", RepoTests.Output(factory.Project, "show", repo.Commit + ":tracked.txt"));
        Assert.Equal("", RepoTests.Output(factory.Project, "branch", "--all", "--contains", repo.Commit!));

        // Nothing a person or an agent sees of the worktree changed.
        Assert.Equal(status, RepoTests.Output(worktree, "status", "--porcelain"));
        Assert.Equal(head, RepoTests.Output(worktree, "rev-parse", "HEAD"));
        Assert.Equal(index, File.ReadAllBytes(RepoTests.Output(worktree, "rev-parse", "--path-format=absolute", "--git-path", "index")));

        // The reference keeps its objects through a clean-up of the repository.
        RepoTests.Git(factory.Project, "gc", "--quiet", "--prune=now");
        Assert.Equal("new and not committed", RepoTests.Output(factory.Project, "show", repo.Commit + ":src/new.txt"));

        // Without what it left out, the next one is complete; the run shows all of them.
        foreach (var path in new[] { ".env", "keys/deploy.pem", "recording.mov" }) File.Delete(Path.Combine(worktree, path));
        TestFolders.Delete(Path.Combine(worktree, "vendor"));
        Assert.Equal(CheckpointState.Complete, (await factory.Core.Engine.Checkpoint(run.Id))!.State);
        var shown = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal([1, 2, 3], shown.Checkpoints!.Select(c => c.Number));
        Assert.Equal(3, shown.Events!.Count(e => e.Kind == "checkpoint"));
    }

    [Fact]
    public async Task A_preview_says_what_a_checkpoint_would_hold_and_leaves_nothing_behind()
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await Waiting(factory);
        Write(worktree, "src/new.txt", "not yet anywhere in the repository\n");
        var blob = RepoTests.Output(worktree, "hash-object", "src/new.txt");
        string[] Refs() => Lines(RepoTests.Output(factory.Project, "for-each-ref", "--format=%(refname) %(objectname)"));
        var refs = Refs();
        int Rows()
        {
            using var db = factory.Core.Store.Open();
            return db.Checkpoints.Count() + db.Events.Count();
        }
        var rows = Rows();

        var preview = Assert.Single(await factory.Core.Engine.CheckpointPreview(run.Id));
        Assert.Equal((null, null, 1), (preview.Ref, preview.Commit, preview.Files));
        Assert.Equal(refs, Refs());
        Assert.Equal(rows, Rows());
        Assert.NotEqual(0, Exit(worktree, "cat-file", "-e", blob));

        // The checkpoint itself is of the very files the preview saw.
        var kept = (await factory.Core.Engine.Checkpoint(run.Id))!;
        Assert.Equal(preview.Tree, kept.Repos.Single().Tree);
        Assert.Equal(0, Exit(worktree, "cat-file", "-e", blob));
    }

    [Fact]
    public async Task A_wait_block_keeps_the_files_once_and_not_again_while_they_are_the_same()
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await Waiting(factory);
        async Task<RunInfo> Rework()
        {
            await factory.Core.Engine.Decide(run.Id, "owner", "rework", null, by: Person);
            await factory.Until(run.Id, r => r.Blocks.Count(b => b.Block == "owner") > run.Blocks.Count(b => b.Block == "owner") && r.Blocks.Last().Status == BlockStatus.Waiting, "the owner is asked again");
            await factory.Core.Engine.Settled();
            return run = await factory.Core.Engine.Get(run.Id, false);
        }
        // Sent back, and nothing changed: the checkpoint before is still the files.
        Assert.Single((await Rework()).Checkpoints!);
        Write(worktree, "src/new.txt", "the rework\n");
        var after = await Rework();
        Assert.Equal([("wait", 1), ("wait", 2)], after.Checkpoints!.Select(c => (c.Kind, c.Number)));
        Assert.Equal(1, after.Checkpoints![1].Repos.Single().Files);
    }

    [Fact]
    public async Task A_checkpoint_that_cannot_be_written_says_that_it_failed_and_one_that_was_never_finished_does_after_a_restart()
    {
        await using var factory = new TestFactory();
        var (run, worktree) = await Waiting(factory);
        Write(worktree, "src/new.txt", "new\n");

        // The service ends after git wrote the reference and before the row said so.
        await Assert.ThrowsAsync<InvalidOperationException>(() => factory.Core.Engine.Checkpoint(run.Id, "manual", null, null,
            step => { if (step == "ref:") throw new InvalidOperationException("the service ends here"); }, default));
        var reference = $"refs/factory/{run.Id}/2";
        Assert.Equal(0, Exit(factory.Project, "rev-parse", "--verify", "--quiet", reference));
        Assert.Equal(CheckpointState.Pending, (await factory.Core.Engine.Get(run.Id, false)).Checkpoints!.Last().State);
        await factory.Restart();
        var settled = (await factory.Core.Engine.Get(run.Id, false)).Checkpoints!.Last();
        Assert.Equal((2, CheckpointState.Failed), (settled.Number, settled.State));
        Assert.Contains("The service ended while the checkpoint was written", settled.Problem!.En);
        Assert.NotEqual(0, Exit(factory.Project, "rev-parse", "--verify", "--quiet", reference));
        // The run stands where it stood, and its first checkpoint is as it was.
        var still = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((RunStatus.Running, BlockStatus.Waiting, CheckpointState.Complete), (still.Status, still.Blocks.Last().Status, still.Checkpoints![0].State));

        // A working tree git cannot read: nothing is kept, and the checkpoint says why.
        File.Move(Path.Combine(worktree, ".git"), Path.Combine(worktree, ".git-away"));
        var failed = (await factory.Core.Engine.Checkpoint(run.Id))!;
        Assert.Equal((3, CheckpointState.Failed), (failed.Number, failed.State));
        Assert.Empty(failed.Repos);
        Assert.Contains("is no git working tree", failed.Problem!.En);
        File.Move(Path.Combine(worktree, ".git-away"), Path.Combine(worktree, ".git"));
        Assert.Equal(CheckpointState.Complete, (await factory.Core.Engine.Checkpoint(run.Id))!.State);
    }

    [Fact]
    public async Task The_references_of_a_run_go_with_it_and_a_run_without_a_worktree_has_none()
    {
        await using var factory = new TestFactory();
        var (run, _) = await Waiting(factory);
        await factory.Core.Engine.Checkpoint(run.Id);
        Assert.Equal(2, Lines(RepoTests.Output(factory.Project, "for-each-ref", "--format=%(refname)", "refs/factory/")).Length);
        await factory.Core.Engine.Cancel(run.Id);
        await factory.Core.Engine.DeleteRun(run.Id);
        Assert.Empty(Lines(RepoTests.Output(factory.Project, "for-each-ref", "--format=%(refname)", "refs/factory/")));

        // In the folder of the project a run changes the files of the person: the Factory keeps no checkpoint of those.
        var (here, _) = await Waiting(factory, "here", new { worktree = false });
        Assert.Null(here.Checkpoints!.FirstOrDefault());
        var refused = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Checkpoint(here.Id));
        Assert.Equal("This run has no worktree of its own.", refused.Text.En);
    }
}
