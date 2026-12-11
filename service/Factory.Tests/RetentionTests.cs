using System.Diagnostics;
using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// Old runs go: past the days their workflow keeps them, or at once in a clean-up of the canvas; a worktree with work in it stays.
public class RetentionTests
{
    // A run that finished, as if it had ended so many days ago.
    private static async Task<string> Finished(TestFactory factory, string workflow, int daysAgo)
    {
        var run = await factory.Start(workflow);
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        await using var db = factory.Core.Store.Open();
        var row = (await db.Runs.FindAsync(run.Id))!;
        row.EndedAt = DateTime.UtcNow.AddDays(-daysAgo);
        await db.SaveChangesAsync();
        return run.Id;
    }

    private static string[] Left(TestFactory factory)
    {
        using var db = factory.Core.Store.Open();
        return db.Runs.Select(r => r.Id).ToArray();
    }

    [Fact]
    public async Task A_run_goes_after_the_days_its_workflow_says_now_or_thirty()
    {
        await using var factory = new TestFactory();
        factory.Workflow("plain", [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        factory.Workflow("forever", new { keepRuns = 0 }, [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        factory.Workflow("week", [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        var old = await Finished(factory, "plain", 31);
        var recent = await Finished(factory, "plain", 10);
        var kept = await Finished(factory, "forever", 400);
        var week = await Finished(factory, "week", 8);
        // What the workflow says now counts, not what it said when the run started.
        factory.Workflow("week", new { keepRuns = 7 }, [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);

        var outcome = await factory.Core.Retention.Sweep();

        Assert.Equal(new[] { old, week }.Order(), outcome.Removed.Order());
        Assert.Empty(outcome.Kept);
        Assert.Equal(new[] { recent, kept }.Order(), Left(factory).Order());
    }

    [Fact]
    public async Task A_clean_up_removes_the_runs_older_than_its_days_and_keeps_a_worktree_with_work_in_it()
    {
        await using var factory = new TestFactory();
        Git(factory.Project, "init", "--quiet");
        Git(factory.Project, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "init");
        factory.Workflow("plain", [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        var clean = await Finished(factory, "plain", 3);
        var busy = await Finished(factory, "plain", 3);
        var fresh = await Finished(factory, "plain", 1);
        var cleanTree = Worktree(factory, clean, "clean");
        var busyTree = Worktree(factory, busy, "busy");
        File.WriteAllText(Path.Combine(busyTree, "notes.txt"), "work not committed");

        var outcome = await factory.Core.Retention.Sweep("project-1", 2);

        Assert.Equal([clean], outcome.Removed);
        Assert.Equal([busy], outcome.Kept);
        Assert.False(Directory.Exists(cleanTree));
        Assert.True(Directory.Exists(busyTree));
        Assert.Equal(new[] { busy, fresh }.Order(), Left(factory).Order());
        // 0 days: every finished run of the project, except the one whose worktree stays.
        Assert.Equal([fresh], (await factory.Core.Retention.Sweep("project-1", 0)).Removed);
    }

    [Fact]
    public async Task A_run_that_finishes_archives_its_sessions_unless_its_workflow_keeps_them()
    {
        await using var factory = new TestFactory();
        factory.Workflow("done", [Agent("work", "Do it.")], ["start.next -> work", "work.next -> end"]);
        factory.Workflow("kept", new { keepSessions = true }, [Agent("work", "Do it.")], ["start.next -> work", "work.next -> end"]);
        factory.Alta.Answer = _ => Result("next", "Done.");
        var done = await factory.Start("done");
        done = await factory.Until(done.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        await factory.Until(() => factory.Alta.Archived.Count == 1, "its session is archived");
        Assert.Equal(done.Blocks.Single().Session, factory.Alta.Archived.Single());

        var kept = await factory.Start("kept");
        await factory.Until(kept.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        await Task.Delay(200);
        Assert.Single(factory.Alta.Archived);
    }

    [Fact]
    public async Task Archiving_waits_for_a_CodeAlta_that_was_away_when_the_run_finished()
    {
        await using var factory = new TestFactory();
        factory.Workflow("done", [Agent("work", "Do it.")], ["start.next -> work", "work.next -> end"]);
        factory.Alta.Answer = _ => Result("next", "Done.");
        factory.Alta.Away = true;
        var run = await factory.Start("done");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        await Task.Delay(200);
        Assert.Empty(factory.Alta.Archived);

        factory.Alta.Away = false;
        await factory.Core.Retention.Reconnected("alta-1");
        Assert.Equal(run.Blocks.Single().Session, Assert.Single(factory.Alta.Archived));
        // Once archived, a later connection archives nothing again.
        await factory.Core.Retention.Reconnected("alta-1");
        Assert.Single(factory.Alta.Archived);
    }

    [Fact]
    public async Task A_run_that_finishes_removes_its_worktree_unless_its_workflow_keeps_it()
    {
        await using var factory = new TestFactory();
        Git(factory.Project, "init", "--quiet");
        Git(factory.Project, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "init");
        factory.Workflow("plain", [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        var plain = await Finished(factory, "plain", 0);
        var tree = Worktree(factory, plain, "plain");
        await using (var db = factory.Core.Store.Open())
        {
            var row = (await db.Runs.FindAsync(plain))!;
            await factory.Core.Retention.Finished(row);
        }
        Assert.False(Directory.Exists(tree));

        factory.Workflow("keeps", new { keepWorktree = true }, [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        var keeps = await Finished(factory, "keeps", 0);
        var kept = Worktree(factory, keeps, "keeps");
        await using (var db = factory.Core.Store.Open())
            await factory.Core.Retention.Finished((await db.Runs.FindAsync(keeps))!);
        Assert.True(Directory.Exists(kept));
    }

    [Fact]
    public async Task A_removed_worktree_takes_its_branch_along_when_origin_has_its_work_squashed_too()
    {
        await using var factory = new TestFactory();
        var origin = Path.Combine(Path.GetDirectoryName(factory.Project)!, "origin.git");
        Git(Path.GetDirectoryName(factory.Project)!, "init", "--quiet", "--bare", "-b", "main", origin);
        Git(factory.Project, "init", "--quiet", "-b", "main");
        Commit(factory.Project, "init");
        Git(factory.Project, "remote", "add", "origin", origin);
        Git(factory.Project, "push", "--quiet", "origin", "main");
        factory.Workflow("plain", [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        var landed = await Finished(factory, "plain", 0);
        var open = await Finished(factory, "plain", 0);
        var landedTree = Worktree(factory, landed, "landed", "alta/landed");
        var openTree = Worktree(factory, open, "open", "alta/open");
        File.WriteAllText(Path.Combine(landedTree, "a.txt"), "a");
        Commit(landedTree, "a");
        File.WriteAllText(Path.Combine(openTree, "b.txt"), "b");
        Commit(openTree, "b");
        // The pull request of alta/landed is merged as one squashed commit; alta/open waits for review.
        Git(factory.Project, "merge", "--quiet", "--squash", "alta/landed");
        Commit(factory.Project, "a (#1)");
        Git(factory.Project, "push", "--quiet", "origin", "main");

        await factory.Core.Engine.CleanupWorktree(landed);
        await factory.Core.Engine.CleanupWorktree(open);

        Assert.False(Directory.Exists(landedTree));
        Assert.False(Directory.Exists(openTree));
        Assert.Equal(["alta/open", "main"], Branches(factory.Project));
    }

    [Fact]
    public async Task A_clean_up_deletes_only_the_branch_the_worktree_was_made_with()
    {
        await using var factory = new TestFactory();
        var origin = Path.Combine(Path.GetDirectoryName(factory.Project)!, "origin.git");
        Git(Path.GetDirectoryName(factory.Project)!, "init", "--quiet", "--bare", "-b", "main", origin);
        Git(factory.Project, "init", "--quiet", "-b", "main");
        Commit(factory.Project, "init");
        Git(factory.Project, "remote", "add", "origin", origin);
        Git(factory.Project, "push", "--quiet", "origin", "main");
        factory.Workflow("plain", [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        var run = await Finished(factory, "plain", 0);
        var tree = Worktree(factory, run, "switched", "alta/made");
        // Someone switches the worktree to a branch of their own, which has no work beyond main either.
        Git(tree, "switch", "--quiet", "-c", "mine");

        await factory.Core.Engine.CleanupWorktree(run);

        Assert.False(Directory.Exists(tree));
        Assert.Equal(["main", "mine"], Branches(factory.Project));
    }

    private static readonly object TwoRepos = new { repos = new object[] { new { name = "svc" }, new { name = "lib" } } };

    private static async Task<RunInfo> RunIn(TestFactory factory, string workflow, Dictionary<string, string> repos)
    {
        var run = await factory.Core.Engine.Start(factory.Load(workflow), factory.Request(workflow) with { Repos = repos }, "alta-1");
        return await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
    }

    [Fact]
    public async Task A_run_that_finishes_removes_the_worktrees_of_its_repositories_unless_its_workflow_keeps_them()
    {
        await using var factory = new TestFactory();
        var svc = RepoTests.Repo(factory, "svc");
        var lib = RepoTests.Repo(factory, "lib");
        object[] blocks = [new { id = "a", type = "command", repo = "svc", command = "exit 0" }, new { id = "b", type = "command", repo = "lib", command = "exit 0" }];
        string[] lines = ["start.next -> a", "a.pass -> b", "b.pass -> end"];
        factory.Workflow("plain", TwoRepos, blocks, lines);
        factory.Workflow("keeps", new { keepWorktree = true, repos = new object[] { new { name = "svc" }, new { name = "lib" } } }, blocks, lines);

        var plain = await RunIn(factory, "plain", new() { ["svc"] = svc, ["lib"] = lib });
        await factory.Until(() => factory.Core.Engine.Get(plain.Id, false).Result.Repos!.All(r => r.Worktree == null), "the worktrees go");
        Assert.All(plain.Repos!, r => Assert.False(Directory.Exists(r.Worktree)));
        // Their branches had no commit of their own, so they go too.
        Assert.Equal(["main", "release"], RepoTests.Branches(svc));
        Assert.Equal(["main", "release"], RepoTests.Branches(lib));

        var keeps = await RunIn(factory, "keeps", new() { ["svc"] = svc, ["lib"] = lib });
        await Task.Delay(200);
        Assert.All((await factory.Core.Engine.Get(keeps.Id, false)).Repos!, r => Assert.True(Directory.Exists(r.Worktree)));
    }

    [Fact]
    public async Task A_worktree_of_one_repository_that_git_keeps_stays_while_the_others_go_and_the_message_names_it()
    {
        await using var factory = new TestFactory();
        var svc = RepoTests.Repo(factory, "svc");
        var lib = RepoTests.Repo(factory, "lib");
        factory.Workflow("busy", new { keepWorktree = true, repos = new object[] { new { name = "svc" }, new { name = "lib" } } },
            [
                new { id = "a", type = "command", repo = "svc", command = "echo work > notes.txt" },
                new { id = "b", type = "command", repo = "lib", command = "echo work > work.txt && git add work.txt && git -c user.name=t -c user.email=t@example.invalid commit --quiet -m work" }
            ],
            ["start.next -> a", "a.pass -> b", "b.pass -> end"]);
        var run = await RunIn(factory, "busy", new() { ["svc"] = svc, ["lib"] = lib });
        var svcTree = run.Repos!.Single(r => r.Name == "svc").Worktree!;
        var libTree = run.Repos!.Single(r => r.Name == "lib").Worktree!;

        var error = await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.CleanupWorktree(run.Id));
        Assert.Contains("'svc'", error.Text.En);
        Assert.Contains("'svc'", error.Text.De);
        Assert.DoesNotContain("'lib'", error.Text.En);
        Assert.True(Directory.Exists(svcTree));
        Assert.False(Directory.Exists(libTree));
        // The branch with a commit that origin does not have stays; only the worktree went.
        Assert.Contains("factory/" + run.Id, RepoTests.Branches(lib));
        var after = await factory.Core.Engine.Get(run.Id, false);
        Assert.Equal((svcTree, (string?)null), (after.Repos!.Single(r => r.Name == "svc").Worktree, after.Repos!.Single(r => r.Name == "lib").Worktree));

        var sweep = await factory.Core.Retention.Sweep("project-1", 0);
        Assert.Equal([run.Id], sweep.Kept);
        Assert.Contains("'svc'", sweep.Reasons![run.Id].En);
        Assert.Single(Left(factory));

        // Once the work is put away, the run goes with its rows.
        File.Delete(Path.Combine(svcTree, "notes.txt"));
        Assert.Equal([run.Id], (await factory.Core.Retention.Sweep("project-1", 0)).Removed);
        Assert.False(Directory.Exists(svcTree));
        await using var db = factory.Core.Store.Open();
        Assert.Empty(db.RunRepos.Where(r => r.RunId == run.Id));
    }

    private static string Worktree(TestFactory factory, string runId, string name, string? branch = null)
    {
        var path = Path.Combine(Path.GetDirectoryName(factory.Project)!, "tree-" + name);
        if (branch == null) Git(factory.Project, "worktree", "add", "--quiet", "--detach", path);
        else Git(factory.Project, "worktree", "add", "--quiet", "-b", branch, path);
        using var db = factory.Core.Store.Open();
        var run = db.Runs.Find(runId)!;
        run.Worktree = path;
        run.WorktreeBranch = branch;
        run.TargetBranch = "main";
        db.SaveChanges();
        return path;
    }

    private static void Commit(string directory, string message)
    {
        Git(directory, "add", "--all");
        Git(directory, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "--quiet", "--allow-empty", "-m", message);
    }

    private static string[] Branches(string directory)
    {
        var start = new ProcessStartInfo("git", ["branch", "--format=%(refname:short)"]) { WorkingDirectory = directory, RedirectStandardOutput = true };
        using var git = Process.Start(start)!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order().ToArray();
    }

    private static void Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var git = Process.Start(start)!;
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, "git " + string.Join(' ', args) + ": " + git.StandardError.ReadToEnd());
    }
}
