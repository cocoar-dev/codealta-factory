using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// The blocks for labels, comments, git and gh.
public class BlockTypeTests
{
    private static readonly RunSource Pull = new("pr", "42", "Dark mode", "https://github.com/acme/app/pull/42", null, ["review"], []);

    private static object Labels(string id, string[] add, string[] remove) => new { id, type = "labels", add, remove };
    private static object Comment(string id, string body, string? marker = null) => new { id, type = "comment", body, marker };
    private static object Tool(string id, string type, string args) => new { id, type, args };

    private static Task<RunInfo> StartOn(TestFactory factory, string name, RunSource? source) =>
        factory.Core.Engine.Start(factory.Load(name), factory.Request(name) with { Source = source }, "alta-1");

    [Fact]
    public async Task A_command_past_its_time_limit_is_ended_and_its_block_fails()
    {
        await using var factory = new TestFactory();
        factory.Workflow("slow", [new { id = "wait", type = "command", command = TestShell.PrintThenWait("started", 30), timeout = "1" }],
            ["start.next -> wait", "wait.pass -> end", "wait.fail -> end"]);
        factory.Workflow("bad", [new { id = "wait", type = "command", command = "exit 0", timeout = "soon" }, new { id = "hold", type = "wait", ports = new[] { "go" }, timeout = "5" }],
            ["start.next -> wait", "wait.pass -> hold", "wait.fail -> end", "hold.go -> end"]);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var run = await factory.Start("slow");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the command is ended");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15));
        var block = run.Blocks.Single();
        Assert.Equal("fail", block.Port);
        Assert.Contains("\"exitCode\":124", block.Output);
        Assert.Contains("started", block.Output);
        Assert.Contains("the time limit of the block", block.Output);

        var faults = Assert.Throws<WorkflowException>(() => factory.Load("bad")).Message;
        Assert.Contains("wait: 'timeout' is for agents, commands, checks, git, gh and merge", faults);
        Assert.Contains("hold: 'timeout' is for agents, commands, checks, git, gh and merge", faults);
    }

    [Fact]
    public void A_failed_check_keeps_the_end_of_each_stream_in_its_share()
    {
        Assert.Equal("only out", BlockRunner.CheckOutput(new CliResult(1, "only out\n", "")));
        Assert.Equal("stderr:\nbad\n\nstdout:\nok", BlockRunner.CheckOutput(new CliResult(1, "ok", "bad")));
        var noisy = BlockRunner.CheckOutput(new CliResult(1, "error CS1002 at Program.cs:3\n" + new string('o', 20000), new string('e', 20000) + "\nlast error line"));
        Assert.True(noisy.Length < 8192);
        Assert.Contains("last error line", noisy);
        Assert.Contains("stdout:\n…", noisy);
    }

    [Fact]
    public void Placeholders_go_into_their_own_words_without_a_shell()
    {
        var values = new Dictionary<string, string?> { ["target"] = "feat/$(rm -rf ~);x %PATH%", ["number"] = "42", ["bad"] = "--upload-pack=evil" };
        Assert.Equal(["log", "feat/$(rm -rf ~);x %PATH%", "--grep", "42", "a b", "it's", "x\"y"],
            Placeholders.Arguments("log {target} --grep {number} \"a b\" \"it's\" 'x\"y'", name => values.GetValueOrDefault(name)));
        Assert.Equal(["--format=%h {target}"], Placeholders.Words("--format=%h\\ \\{target}"));
        var option = Assert.Throws<FactoryException>(() => Placeholders.Arguments("fetch origin {bad}", name => values.GetValueOrDefault(name)));
        Assert.Contains("starts with '-'", option.Message);
        Assert.Throws<FactoryException>(() => Placeholders.Words("log 'open"));
        Assert.Equal("it's", Placeholders.Fill("{x}", _ => "it's"));
        var missing = Assert.Throws<FactoryException>(() => Placeholders.Fill("pr view {number}", _ => null));
        Assert.Contains("no value for {number}", missing.Message);

        Assert.Equal("acme/app", Placeholders.OfRunValue("repo", Pull, null, null));
        Assert.Equal("42", Placeholders.OfRunValue("number", Pull, null, null));
        Assert.Null(Placeholders.OfRunValue("number", null, null, null));
        var outputs = new Dictionary<string, string> { ["review"] = """{"findings":"Two bugs.","count":2,"note":null}""", ["diff"] = """{"stdout":"a\nb\n"}""" };
        Assert.Equal("a\nb", Placeholders.OfOutput("diff.stdout", outputs));
        Assert.Equal("Two bugs.", Placeholders.OfOutput("review.findings", outputs));
        Assert.Equal("2", Placeholders.OfOutput("review.count", outputs));
        Assert.Equal("", Placeholders.OfOutput("review.note", outputs));
        Assert.Null(Placeholders.OfOutput("review.missing", outputs));
        Assert.Null(Placeholders.OfOutput("other.field", outputs));
    }

    [Fact]
    public async Task Faults_of_the_new_blocks_are_named()
    {
        await using var factory = new TestFactory();
        factory.Workflow("faults", [Labels("mark", [], []), Comment("post", "{review.text} {nope}", "has space"), Tool("diff", "git", "git diff {basis}"), Tool("gh", "github", " ")],
            ["start.next -> mark", "mark.next -> post", "post.next -> diff", "diff.pass -> gh", "gh.pass -> end"]);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("faults")).Message;
        Assert.Contains("mark: name a label to add or remove", errors);
        Assert.Contains("post: {review.text} is not a placeholder", errors);
        Assert.Contains("post: {nope} is not a placeholder", errors);
        Assert.Contains("post: the marker is letters", errors);
        Assert.Contains("diff: enter only the arguments, without 'git' in front", errors);
        Assert.Contains("diff: {basis} is not a placeholder", errors);
        Assert.Contains("gh: enter the arguments of gh", errors);

        // A field of a block: a name the type of the block does not give is a fault in arguments and in comments.
        factory.Workflow("fields", [Tool("diff", "git", "status"), Tool("show", "git", "show {diff.stdout} {diff.output}"), Comment("post", "{diff.exitCode} {show.findings}")],
            ["start.next -> diff", "diff.pass -> show", "show.pass -> post", "post.next -> end"]);
        errors = Assert.Throws<WorkflowException>(() => factory.Load("fields")).Message;
        Assert.Contains("show: {diff.output}: the result of 'diff' has no field 'output' (it has exitCode, stdout, stderr)", errors);
        Assert.Contains("post: {show.findings}: the result of 'show' has no field 'findings'", errors);
        Assert.DoesNotContain("{diff.stdout}", errors);
        Assert.DoesNotContain("{diff.exitCode}", errors);

        // The fail of git and gh may lead nowhere, as that of a command; their pass must lead somewhere.
        factory.Workflow("open", [Tool("diff", "git", "status")], ["start.next -> diff"]);
        Assert.Contains("diff.pass: connect the port", Assert.Throws<WorkflowException>(() => factory.Load("open")).Message);
        factory.Workflow("fine", [Tool("diff", "git", "status")], ["start.next -> diff", "diff.pass -> end"]);
        Assert.Equal(["pass", "fail"], factory.Load("fine").PortsOf(factory.Load("fine").Block("diff")));
    }

    [Fact]
    public async Task Labels_and_a_comment_change_the_pull_request_of_the_run()
    {
        await using var factory = new TestFactory();
        factory.Workflow("review", [Labels("mark", ["reviewing"], ["review"]), Comment("post", "## Review\n\n{mark.summary}\n\n{url}", "review")],
            ["start.next -> mark", "mark.next -> post", "post.next -> end"]);
        var run = await StartOn(factory, "review", Pull);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var (source, add, remove) = Assert.Single(factory.Alta.TagUpdates);
        Assert.Equal("42", source.Id);
        Assert.Equal(["reviewing"], add);
        Assert.Equal(["review"], remove);
        var (_, marker, body) = Assert.Single(factory.Alta.Comments);
        Assert.Equal("review run=" + run.Id, marker);
        Assert.Equal("## Review\n\n+reviewing −review\n\nhttps://github.com/acme/app/pull/42", body);
        Assert.Contains("#comment-1", run.Blocks.Single(b => b.Block == "post").Output);
    }

    [Fact]
    public async Task The_report_in_a_comment_leaves_out_the_worktree_of_this_computer()
    {
        await using var factory = new TestFactory();
        factory.Workflow("report", new { worktree = true }, [TestFactory.Agent("work", "Do it."), Comment("post", "{report}")],
            ["start.next -> work", "work.next -> post", "post.next -> end"]);
        factory.Alta.Answer = _ => TestFactory.Result("next", "Done.");
        var run = await StartOn(factory, "report", Pull);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.NotNull(run.Worktree);
        var (_, _, body) = Assert.Single(factory.Alta.Comments);
        Assert.Contains("Done.", body);
        Assert.DoesNotContain(run.Worktree!, body);
        Assert.DoesNotContain("## Worktree", body);
    }

    [Fact]
    public async Task Without_a_source_labels_and_a_comment_change_nothing()
    {
        await using var factory = new TestFactory();
        factory.Workflow("plain", [Labels("mark", ["reviewing"], []), Comment("post", "Done.")], ["start.next -> mark", "mark.next -> post", "post.next -> end"]);
        var run = await StartOn(factory, "plain", null);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Empty(factory.Alta.TagUpdates);
        Assert.Empty(factory.Alta.Comments);
        Assert.Contains("no issue or pull request", run.Blocks.Single(b => b.Block == "mark").Output);
    }

    [Fact]
    public async Task A_source_that_cannot_be_reached_fails_the_block_until_it_is_retried()
    {
        await using var factory = new TestFactory();
        factory.Alta.SourceReachable = false;
        factory.Workflow("unreachable", [Labels("mark", ["reviewing"], [])], ["start.next -> mark", "mark.next -> end"]);
        var run = await StartOn(factory, "unreachable", Pull);
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "mark" && b.Status == BlockStatus.Failed), "the block fails");
        Assert.Contains("could not be changed", run.Blocks.Single(b => b.Block == "mark").Reason!.En);

        factory.Alta.SourceReachable = true;
        await factory.Core.Engine.Retry(run.Id, "mark");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the retried run finishes");
        Assert.Single(factory.Alta.TagUpdates);
    }

    [Fact]
    public async Task Git_and_gh_run_with_the_values_of_the_run()
    {
        await using var factory = new TestFactory();
        // The folder of the test project is no repository: git status fails there and takes fail; git --version passes.
        factory.Workflow("git", [Tool("version", "git", "--version"), Tool("status", "git", "status"), Tool("view", "github", "pr view {number}")],
            ["start.next -> version", "version.pass -> status", "status.pass -> end", "status.fail -> view", "view.pass -> end"]);
        var run = await StartOn(factory, "git", null);
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "view" && b.Status == BlockStatus.Failed), "gh fails for want of a number");
        Assert.Equal("pass", run.Blocks.Single(b => b.Block == "version").Port);
        Assert.Contains("git version", run.Blocks.Single(b => b.Block == "version").Output);
        Assert.Equal("fail", run.Blocks.Single(b => b.Block == "status").Port);
        Assert.Contains("no value for {number}", run.Blocks.Single(b => b.Block == "view").Reason!.En);
    }

    [Fact]
    public async Task Git_takes_a_field_of_an_earlier_block_as_one_word()
    {
        await using var factory = new TestFactory();
        // The value has a space and a quote: it stays one word, and no shell reads it.
        factory.Workflow("word", [Command("name", TestShell.Of("printf 'a b\"c'", "echo a b\"c")), Tool("echo", "git", "check-ref-format --allow-onelevel {name.stdout}")],
            ["start.next -> name", "name.pass -> echo", "echo.pass -> end", "echo.fail -> end"]);
        var run = await StartOn(factory, "word", null);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        var calls = await CallArguments(factory, run.Id);
        Assert.Contains("""["git","check-ref-format","--allow-onelevel","a b\u0022c"]""", calls);

        // A value that would be read as an option is refused.
        factory.Workflow("option", [Command("name", "echo --upload-pack=evil"), Tool("echo", "git", "ls-remote {name.stdout}")],
            ["start.next -> name", "name.pass -> echo", "echo.pass -> end"]);
        run = await StartOn(factory, "option", null);
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the block refuses the value");
        Assert.Contains("The value of {name.stdout} starts with '-'", run.Error!.En);
    }

    private static async Task<string[]> CallArguments(TestFactory factory, string runId)
    {
        await using var db = factory.Core.Store.Open();
        return db.Calls.Where(c => c.RunId == runId).Select(c => c.Argument).ToArray();
    }
}
