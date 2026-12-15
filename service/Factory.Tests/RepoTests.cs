using System.Diagnostics;
using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// A run that works in further repositories: the workflow names them, the start says where each one lies, and the
// Factory pins each one, gives it a worktree on a branch of its own, and lets blocks work there.
public class RepoTests
{
    // A repository with an origin whose main has one commit, and a branch release with one more; returns its folder.
    internal static string Repo(TestFactory factory, string name)
    {
        var root = Path.GetDirectoryName(factory.Project)!;
        var origin = Path.Combine(root, name + ".git");
        var folder = Path.Combine(root, name);
        Git(root, "init", "--quiet", "--bare", "-b", "main", origin);
        Git(root, "init", "--quiet", "-b", "main", folder);
        File.WriteAllText(Path.Combine(folder, "readme.txt"), name);
        Commit(folder, "init");
        Git(folder, "remote", "add", "origin", origin);
        Git(folder, "push", "--quiet", "origin", "main");
        Git(folder, "switch", "--quiet", "-c", "release");
        Commit(folder, "release");
        Git(folder, "push", "--quiet", "origin", "release");
        Git(folder, "switch", "--quiet", "main");
        // origin says which branch is its default, as a hosted repository does.
        Git(origin, "symbolic-ref", "HEAD", "refs/heads/main");
        return folder;
    }

    // The runs keep their worktrees when they finish, so that the tests see them.
    private static readonly object TwoRepos = new
    {
        keepWorktree = true,
        repos = new object[] { new { name = "svc", label = "Service", description = "The service." }, new { name = "lib", branch = "release" } }
    };

    private static Task<RunInfo> Start(TestFactory factory, string workflow, Dictionary<string, string>? repos) =>
        factory.Core.Engine.Start(factory.Load(workflow), factory.Request(workflow) with { Repos = repos }, "alta-1");

    [Fact]
    public async Task Faults_of_repositories_are_named()
    {
        await using var factory = new TestFactory();
        factory.Workflow("faults", new
            {
                repos = new object[]
                {
                    new { name = "1st" }, new { name = "svc" }, new { name = "svc" }, new { name = "a-b" }, new { name = "a_b" },
                    new { name = "lib", branch = "-x" }
                }
            },
            [new { id = "work", type = "command", command = "exit 0", repo = "nope", env = new Dictionary<string, string> { ["REPO_SVC_WORKTREE"] = "x" } },
                new { id = "ask", type = "agent", prompt = "Go.", repo = "svc" },
                new { id = "post", type = "comment", body = "{repos.svc.worktree} {repos.svc.target} {repos.nope.base} {repos.svc.other}" }],
            ["start.next -> work", "work.pass -> ask", "ask.next -> post", "post.next -> end"]);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("faults")).Message;
        Assert.Contains("Repository '1st': use letters", errors);
        Assert.Contains("Repository 'svc': the name is used more than once.", errors);
        Assert.Contains("Repositories 'a-b' and 'a_b' give the same variables", errors);
        Assert.Contains("Repository 'lib': name the target branch, such as main.", errors);
        Assert.Contains("work: the workflow has no repository 'nope'.", errors);
        Assert.Contains("work: 'REPO_SVC_WORKTREE' is the variable of a repository", errors);
        Assert.Contains("ask: 'repo' is for commands, checks, git, gh and merge.", errors);
        Assert.Contains("post: a comment cannot name the folder of a repository", errors);
        Assert.Contains("post: {repos.nope.base} is not a placeholder", errors);
        Assert.Contains("post: {repos.svc.other} is not a placeholder", errors);
        Assert.DoesNotContain("{repos.svc.target}", errors);

        factory.Workflow("reserved", new { repos = new object[] { new { name = "svc" } } }, [Command("repos", "exit 0")], ["start.next -> repos", "repos.pass -> end"]);
        Assert.Contains("'repos' is the name of the repositories of the run", Assert.Throws<WorkflowException>(() => factory.Load("reserved")).Message);

        // Without repositories, none of this applies: a block may be called repos, {repos.<a>.<b>} is a field of its output,
        // also in a comment, and an env names anything.
        factory.Workflow("plain", [Agent("repos", "Find them."), new { id = "work", type = "command", command = "exit 0", env = new Dictionary<string, string> { ["REPO_SVC_WORKTREE"] = "x" } },
                new { id = "post", type = "comment", body = "{repos.first.worktree} {repos.first.path}" }],
            ["start.next -> repos", "repos.next -> work", "work.pass -> post", "post.next -> end"]);
        factory.Load("plain");
    }

    [Fact]
    public async Task A_start_is_refused_for_a_repository_it_cannot_use_and_leaves_nothing_behind()
    {
        await using var factory = new TestFactory();
        var svc = Repo(factory, "svc");
        var lib = Repo(factory, "lib");
        var plain = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(factory.Project)!, "plain")).FullName;
        factory.Workflow("two", TwoRepos, [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        factory.Workflow("missing-branch", new { repos = new object[] { new { name = "svc", branch = "gone" } } }, [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);

        await Refused(Start(factory, "two", new() { ["svc"] = svc }), "Give the folder of the repository 'lib'.");
        await Refused(Start(factory, "two", new() { ["svc"] = svc, ["lib"] = lib, ["web"] = svc }), "The workflow has no repository 'web'.");
        await Refused(Start(factory, "two", new() { ["svc"] = svc, ["lib"] = Path.Combine(plain, "nowhere") }), "Repository 'lib': there is no folder");
        await Refused(Start(factory, "two", new() { ["svc"] = svc, ["lib"] = "lib" }), "Repository 'lib': give the full path of its folder");
        await Refused(Start(factory, "two", new() { ["svc"] = svc, ["lib"] = plain }), "Repository 'lib': ");
        await Refused(Start(factory, "two", new() { ["svc"] = svc, ["lib"] = svc }), "'svc' and 'lib' are the same repository.");
        await Refused(Start(factory, "missing-branch", new() { ["svc"] = svc }), "Repository 'svc': git ");
        // The repository of the run itself is no further repository.
        Git(factory.Project, "init", "--quiet", "-b", "main");
        Commit(factory.Project, "init");
        await Refused(Start(factory, "two", new() { ["svc"] = svc, ["lib"] = Path.Combine(factory.Project, ".alta") }), "Repository 'lib': it is the repository of the run.");

        Assert.Empty(await factory.Core.Engine.List("project-1"));
        foreach (var folder in new[] { svc, lib })
        {
            Assert.Equal(["main", "release"], Branches(folder));
            Assert.Single(Output(folder, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries));
        }

        static async Task Refused(Task<RunInfo> start, string text)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => start);
            Assert.Contains(text, error.Message);
            Assert.IsAssignableFrom<IHasText>(error);
        }
    }

    [Fact]
    public async Task Blocks_with_a_repository_work_in_a_worktree_of_it_at_its_pinned_commit()
    {
        await using var factory = new TestFactory();
        var svc = Repo(factory, "svc");
        var lib = Repo(factory, "lib");
        // origin moves on after the start of the run: its worktree stays at the commit the run pinned.
        var pinnedLib = Output(lib, "rev-parse", "release");
        var pinnedSvc = Output(svc, "rev-parse", "main");
        factory.Workflow("two", TwoRepos,
            [
                new { id = "where", type = "command", repo = "svc", command = $"{TestShell.Folder} && echo {TestShell.Variable("REPO_LIB_TARGET")} {TestShell.Variable("REPO_SVC_BASE")}" },
                new { id = "head", type = "git", repo = "lib", args = "log -1 --format=%H {repos.lib.base}" },
                new { id = "branch", type = "git", repo = "lib", args = "rev-parse --abbrev-ref HEAD" },
                new { id = "gates", type = "checks", repo = "svc", checks = new[] { new { name = "readme", command = TestShell.Exists("readme.txt") } } },
                new { id = "home", type = "command", command = TestShell.Folder },
                Script("probe")
            ],
            ["start.next -> where", "where.pass -> head", "head.pass -> branch", "branch.pass -> gates", "gates.pass -> home", "home.pass -> probe", "probe.next -> end"],
            ("probe.ts", """
                import * as cli from 'cli';
                import * as run from 'run';
                const r = await cli.Run("git rev-parse --abbrev-ref HEAD", { repo: "lib" });
                export const result = { port: "next", output: { branch: r.stdout.trim(), target: run.Repos.lib.targetBranch, worktree: run.Repos.lib.worktree } };
                """));

        var run = await Start(factory, "two", new() { ["svc"] = svc, ["lib"] = lib + Path.DirectorySeparatorChar });
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        Assert.Equal(["lib", "svc"], run.Repos!.Select(r => r.Name).Order());
        var svcRepo = run.Repos!.Single(r => r.Name == "svc");
        var libRepo = run.Repos!.Single(r => r.Name == "lib");
        Assert.Equal(("main", pinnedSvc), (svcRepo.TargetBranch, svcRepo.TargetCommit));
        Assert.Equal(("release", pinnedLib), (libRepo.TargetBranch, libRepo.TargetCommit));
        Assert.Equal(Path.GetFullPath(lib), Path.GetFullPath(libRepo.Directory));
        Assert.NotNull(svcRepo.Worktree);
        Assert.NotNull(libRepo.Worktree);

        string Out(string block) => System.Text.Json.JsonDocument.Parse(run.Blocks.Single(b => b.Block == block).Output!).RootElement.GetProperty("stdout").GetString()!.Trim();
        var where = Out("where").Split('\n').Select(l => l.Trim()).ToArray();
        Assert.Equal(Path.GetFileName(svcRepo.Worktree!), Path.GetFileName(where[0]));
        Assert.Equal($"release {pinnedSvc}", where[1]);
        Assert.Equal(pinnedLib, Out("head"));
        Assert.Equal("factory/" + run.Id, Out("branch"));
        Assert.Equal("project", Path.GetFileName(Out("home")));
        Assert.Contains("\"status\":\"pass\"", run.Blocks.Single(b => b.Block == "gates").Output);
        Assert.Contains($"\"branch\":\"factory/{run.Id}\"", run.Blocks.Single(b => b.Block == "probe").Output);
        Assert.Contains("\"target\":\"release\"", run.Blocks.Single(b => b.Block == "probe").Output);

        // The folders of the repositories keep their branch and their files.
        Assert.Equal("main", Output(svc, "rev-parse", "--abbrev-ref", "HEAD"));
        Assert.Equal("main", Output(lib, "rev-parse", "--abbrev-ref", "HEAD"));
        Assert.Equal("", Output(svc, "status", "--porcelain"));
    }

    [Fact]
    public async Task Two_blocks_at_once_make_one_worktree_and_a_retry_goes_on_in_it()
    {
        await using var factory = new TestFactory();
        var svc = Repo(factory, "svc");
        factory.Workflow("both", new { repos = new object[] { new { name = "svc" } } },
            [
                new { id = "a", type = "command", repo = "svc", command = TestShell.Folder },
                new { id = "b", type = "command", repo = "svc", command = TestShell.Folder },
                new { id = "ready", type = "command", repo = "svc", command = TestShell.Exists("ready.txt"), join = "all" }
            ],
            ["start.next -> a", "start.next -> b", "a.pass -> ready", "b.pass -> ready", "ready.pass -> end"]);

        var run = await Start(factory, "both", new() { ["svc"] = svc });
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the run stops at ready");
        var worktree = run.Repos!.Single().Worktree!;
        Assert.Equal(2, run.Blocks.Where(b => b.Block is "a" or "b").Select(b => System.Text.Json.JsonDocument.Parse(b.Output!).RootElement.GetProperty("stdout").GetString()!.Trim())
            .Count(folder => Path.GetFileName(folder) == Path.GetFileName(worktree)));

        File.WriteAllText(Path.Combine(worktree, "ready.txt"), "ready");
        await factory.Core.Engine.Retry(run.Id, "ready");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the retry passes in the worktree that is there");
    }

    [Fact]
    public async Task A_worktree_made_before_the_service_ended_is_taken_as_it_is()
    {
        await using var factory = new TestFactory();
        var svc = Repo(factory, "svc");
        factory.Workflow("hold", new { keepWorktree = true, repos = new object[] { new { name = "svc" } } },
            [new { id = "touch", type = "command", repo = "svc", command = "echo work > work.txt" }, Wait("hold", "go"),
                new { id = "read", type = "command", repo = "svc", command = TestShell.Exists("work.txt") }],
            ["start.next -> touch", "touch.pass -> hold", "hold.go -> read", "read.pass -> end"]);
        var run = await Start(factory, "hold", new() { ["svc"] = svc });
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "hold" && b.Status == BlockStatus.Waiting), "the run waits");
        var worktree = run.Repos!.Single().Worktree!;
        // The record of the worktree is lost, as when the service ended before it kept it.
        await using (var db = factory.Core.Store.Open())
        {
            var row = db.RunRepos.Single(r => r.RunId == run.Id);
            row.Worktree = null;
            row.WorktreeOwner = null;
            await db.SaveChangesAsync();
        }
        await factory.Restart();

        // The next block that works there takes the worktree as it is, with the file the first one wrote, and records it again.
        await factory.Core.Engine.Decide(run.Id, "hold", "go", null, by: Person);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal("pass", run.Blocks.Single(b => b.Block == "read").Port);
        Assert.Equal(worktree, run.Repos!.Single().Worktree);
    }

    [Fact]
    public async Task Cancel_keeps_the_worktrees_of_the_repositories()
    {
        await using var factory = new TestFactory();
        var svc = Repo(factory, "svc");
        factory.Workflow("hold", new { repos = new object[] { new { name = "svc" } } },
            [new { id = "touch", type = "command", repo = "svc", command = "echo work > work.txt" }, Wait("hold", "go")],
            ["start.next -> touch", "touch.pass -> hold", "hold.go -> end"]);
        var run = await Start(factory, "hold", new() { ["svc"] = svc });
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "hold" && b.Status == BlockStatus.Waiting), "the run waits");
        var worktree = run.Repos!.Single().Worktree!;

        var cancelled = await factory.Core.Engine.Cancel(run.Id);
        Assert.Equal(RunStatus.Cancelled, cancelled.Status);
        Assert.Equal(worktree, cancelled.Repos!.Single().Worktree);
        Assert.True(File.Exists(Path.Combine(worktree, "work.txt")));
    }

    [Fact]
    public async Task A_queued_run_pins_its_repositories_when_it_starts_and_fails_with_the_name_when_it_cannot()
    {
        await using var factory = new TestFactory();
        var svc = Repo(factory, "svc");
        ProjectSettings.Write(factory.Project, new ProjectSettings(OneRunAtATime: true));
        factory.Workflow("hold", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        factory.Workflow("one", new { repos = new object[] { new { name = "svc" } } }, [new { id = "work", type = "command", repo = "svc", command = "exit 0" }],
            ["start.next -> work", "work.pass -> end"]);
        var first = await factory.Start("hold");
        await factory.Until(first.Id, r => r.Blocks.Any(b => b.Status == BlockStatus.Waiting), "the first run waits");
        var queued = await Start(factory, "one", new() { ["svc"] = svc });
        var gone = await Start(factory, "one", new() { ["svc"] = svc });
        Assert.Equal(RunStatus.Queued, queued.Status);
        Assert.Null(Assert.Single(queued.Repos!).TargetCommit);

        // While the run waits in line, origin moves on: it pins where origin is when it starts.
        File.WriteAllText(Path.Combine(svc, "later.txt"), "later");
        Commit(svc, "later");
        Git(svc, "push", "--quiet", "origin", "main");
        // The repository of the last run goes away while it waits. It is taken away before the line moves: the engine
        // starts the next run by itself as soon as the one before it has ended.
        await using (var db = factory.Core.Store.Open())
        {
            db.RunRepos.Single(r => r.RunId == gone.Id).Directory = Path.Combine(svc, "nowhere");
            await db.SaveChangesAsync();
        }
        await factory.Core.Engine.Decide(first.Id, "hold", "go", null, by: Person);
        queued = await factory.Until(queued.Id, r => r.Status == RunStatus.Finished, "the queued run starts and finishes");
        Assert.Equal(Output(svc, "rev-parse", "main"), queued.Repos!.Single().TargetCommit);

        // A repository that went away while its run waited ends that run as failed, with its name.
        gone = await factory.Until(gone.Id, r => r.Status == RunStatus.Finished, "the run ends as failed");
        Assert.Equal("failed", gone.Outcome);
        Assert.Contains("Repository 'svc'", gone.Error!.En);
    }

    [Fact]
    public async Task Agents_are_told_the_repositories_and_their_worktrees_and_the_report_keeps_folders_out_of_comments()
    {
        await using var factory = new TestFactory();
        var svc = Repo(factory, "svc");
        factory.Alta.Answer = _ => Result("next", "Done.");
        // The run keeps its worktrees when it finishes, so that the test sees the one the agent was told.
        factory.Workflow("agent", new { keepWorktree = true, repos = new object[] { new { name = "svc" } } }, [Agent("work", "Change both.")], ["start.next -> work", "work.next -> end"]);
        var run = await Start(factory, "agent", new() { ["svc"] = svc });
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var worktree = run.Repos!.Single().Worktree!;
        var prompt = factory.Alta.Sent.Single().Request.Prompt;
        Assert.Contains("Further repositories of the run", prompt);
        Assert.Contains("You may work in these worktrees", prompt);
        Assert.Contains($"svc: main at {run.Repos!.Single().TargetCommit}", prompt);
        Assert.Contains(worktree, prompt);
        Assert.Contains("factory/" + run.Id, prompt);
        Assert.True(Directory.Exists(worktree));

        var report = await factory.Core.Engine.Report(run.Id);
        Assert.Contains(report.Sections, s => s.Heading.En == "Repositories" && s.Lines.SequenceEqual([$"svc: main · {run.Repos!.Single().TargetCommit}"]));
        Assert.Contains(report.Sections, s => s.Lines.Any(l => l.Contains(worktree)));
        var markdown = CompletionReport.Markdown(report, "en");
        Assert.Contains("## Repositories", markdown);
        Assert.DoesNotContain(svc, markdown);
        Assert.DoesNotContain(worktree, markdown);
    }

    [Fact]
    public async Task The_summary_of_a_wait_block_lists_the_repositories_without_making_their_worktrees()
    {
        await using var factory = new TestFactory();
        var svc = Repo(factory, "svc");
        factory.Alta.Answer = _ => "The decision is about the release.";
        factory.Workflow("hold", new { repos = new object[] { new { name = "svc" } } }, [new { id = "hold", type = "wait", ports = new[] { "go" }, summarize = true }],
            ["start.next -> hold", "hold.go -> end"]);
        var run = await Start(factory, "hold", new() { ["svc"] = svc });
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Brief != null), "the summary is written");

        Assert.Contains("svc: main at", factory.Alta.Sent.Single().Request.Prompt);
        Assert.Contains("no worktree yet", factory.Alta.Sent.Single().Request.Prompt);
        Assert.DoesNotContain("You may work in these worktrees", factory.Alta.Sent.Single().Request.Prompt);
        Assert.Null(run.Repos!.Single().Worktree);
    }

    [Fact]
    public async Task A_named_concurrency_key_reuses_the_active_run_only_with_the_same_folders()
    {
        await using var factory = new TestFactory();
        var svc = Repo(factory, "svc");
        var other = Repo(factory, "other");
        factory.Workflow("hold", new { concurrencyKey = "release", repos = new object[] { new { name = "svc" } } }, [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var first = await Start(factory, "hold", new() { ["svc"] = svc });
        Assert.Equal(first.Id, (await Start(factory, "hold", new() { ["svc"] = svc })).Id);
        await Assert.ThrowsAsync<FactoryException>(() => Start(factory, "hold", new() { ["svc"] = other }));
    }

    internal static void Commit(string directory, string message)
    {
        Git(directory, "add", "--all");
        Git(directory, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "--quiet", "--allow-empty", "-m", message);
    }

    internal static string[] Branches(string directory) =>
        Output(directory, "branch", "--format=%(refname:short)").Split('\n', StringSplitOptions.RemoveEmptyEntries).Order().ToArray();

    internal static string Output(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var git = Process.Start(start)!;
        var output = git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, "git " + string.Join(' ', args) + ": " + git.StandardError.ReadToEnd());
        return output.Trim();
    }

    internal static void Git(string directory, params string[] args) => Output(directory, args);
}
