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
        factory.Workflow("plain", [Command("work", "true")], ["start.next -> work", "work.pass -> end"]);
        factory.Workflow("forever", new { keepRuns = 0 }, [Command("work", "true")], ["start.next -> work", "work.pass -> end"]);
        factory.Workflow("week", [Command("work", "true")], ["start.next -> work", "work.pass -> end"]);
        var old = await Finished(factory, "plain", 31);
        var recent = await Finished(factory, "plain", 10);
        var kept = await Finished(factory, "forever", 400);
        var week = await Finished(factory, "week", 8);
        // What the workflow says now counts, not what it said when the run started.
        factory.Workflow("week", new { keepRuns = 7 }, [Command("work", "true")], ["start.next -> work", "work.pass -> end"]);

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
        factory.Workflow("plain", [Command("work", "true")], ["start.next -> work", "work.pass -> end"]);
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

    private static string Worktree(TestFactory factory, string runId, string name)
    {
        var path = Path.Combine(Path.GetDirectoryName(factory.Project)!, "tree-" + name);
        Git(factory.Project, "worktree", "add", "--quiet", "--detach", path);
        using var db = factory.Core.Store.Open();
        db.Runs.Find(runId)!.Worktree = path;
        db.SaveChanges();
        return path;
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
