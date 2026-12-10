using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// What a run starts with besides its task: the named inputs of its workflow, and the environment its commands get,
// with secrets that CodeAlta puts in and the service never keeps.
public class InputTests
{
    private static readonly object Release = new
    {
        inputs = new object[]
        {
            new { name = "version", label = "Version", required = true, pattern = @"\d+\.\d+\.\d+" },
            new { name = "environment", choices = new[] { "staging", "production" }, @default = "staging" },
            new { name = "note" }
        }
    };

    private static Task<RunInfo> Start(TestFactory factory, string name, Dictionary<string, string>? inputs) =>
        factory.Core.Engine.Start(factory.Load(name), factory.Request(name) with { Inputs = inputs }, "alta-1");

    [Fact]
    public async Task A_run_starts_with_its_inputs_and_its_commands_and_agents_get_them()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("release", Release, [Command("tag", $"echo {TestShell.Variable("INPUT_VERSION")} on {TestShell.Variable("INPUT_ENVIRONMENT")}"), new { id = "show", type = "git", args = "--version {input.environment}" },
                Agent("notes", "Write the release notes.")],
            ["start.next -> tag", "tag.pass -> show", "show.pass -> notes", "show.fail -> notes", "notes.next -> end"]);

        var run = await Start(factory, "release", new() { ["version"] = " 1.2.0 " });
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.Equal(new Dictionary<string, string> { ["version"] = "1.2.0", ["environment"] = "staging", ["note"] = "" }, run.Inputs);
        Assert.Contains("1.2.0 on staging", run.Blocks.Single(b => b.Block == "tag").Output);
        Assert.Contains("""Inputs of the run: {"version":"1.2.0","environment":"staging","note":""}""", factory.Alta.Sent.Single().Request.Prompt);
        Assert.Contains((await factory.Core.Engine.Report(run.Id)).Sections, s => s.Heading.En == "Inputs" && s.Lines.SequenceEqual(["version = 1.2.0", "environment = staging"]));
    }

    [Fact]
    public async Task A_start_without_a_required_input_or_with_a_value_that_does_not_fit_is_refused()
    {
        await using var factory = new TestFactory();
        factory.Workflow("release", Release, [Command("tag", "exit 0")], ["start.next -> tag", "tag.pass -> end"]);

        var missing = await Assert.ThrowsAsync<WorkflowException>(() => Start(factory, "release", null));
        Assert.Contains("Enter 'Version'.", missing.Message);
        var wrong = await Assert.ThrowsAsync<WorkflowException>(() => Start(factory, "release",
            new() { ["version"] = "1.2", ["environment"] = "prod", ["owner"] = "me" }));
        Assert.Contains("'Version' does not have the form", wrong.Message);
        Assert.Contains("'environment' is one of: staging, production.", wrong.Message);
        Assert.Contains("The workflow has no input 'owner'.", wrong.Message);
        Assert.Empty(await factory.Core.Engine.List("project-1"));
    }

    [Fact]
    public async Task A_secret_of_the_environment_reaches_the_command_and_is_never_kept()
    {
        await using var factory = new TestFactory();
        factory.Alta.Secrets["NPM_TOKEN"] = "npm_s3cr3t_value";
        factory.Workflow("publish", [new { id = "publish", type = "command", command = $"echo token={TestShell.Variable("NPM_TOKEN")} mode={TestShell.Variable("MODE")}", env = new Dictionary<string, string> { ["NPM_TOKEN"] = "${secret:NPM_TOKEN}", ["MODE"] = "dry" } }],
            ["start.next -> publish", "publish.pass -> end"]);
        var run = await factory.Start("publish");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var output = run.Blocks.Single().Output!;
        Assert.Contains("token=*** mode=dry", output);
        Assert.DoesNotContain("npm_s3cr3t_value", output);
        await using var db = factory.Core.Store.Open();
        Assert.DoesNotContain(db.Calls.Where(c => c.RunId == run.Id).AsEnumerable(), c => (c.Argument + c.Result).Contains("npm_s3cr3t_value"));
        Assert.Equal(("project-1", $"Factory run {run.Id} · publish"), Assert.Single(factory.Alta.Resolved));
    }

    [Fact]
    public async Task A_secret_that_is_not_there_fails_the_block_with_the_reason()
    {
        await using var factory = new TestFactory();
        factory.Workflow("publish", [new { id = "publish", type = "command", command = "exit 0", env = new Dictionary<string, string> { ["NPM_TOKEN"] = "${secret:NPM_TOKEN}" } }],
            ["start.next -> publish", "publish.pass -> end"]);
        var run = await factory.Start("publish");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Blocked, "the block fails");
        Assert.Contains("The environment of 'publish' could not be resolved: The secret NPM_TOKEN is not set", run.Error!.En);

        factory.Alta.Secrets["NPM_TOKEN"] = "npm_s3cr3t_value";
        await factory.Core.Engine.Retry(run.Id, "publish");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the retry finds the secret");
    }

    [Fact]
    public async Task Faults_of_inputs_and_environments_are_named()
    {
        await using var factory = new TestFactory();
        factory.Workflow("faults", new
            {
                inputs = new object[]
                {
                    new { name = "1st" }, new { name = "env", choices = new[] { "a", "a" } }, new { name = "version", pattern = "(" },
                    new { name = "mode", choices = new[] { "dry", "live" }, @default = "test" }
                }
            },
            [new { id = "input", type = "command", command = "exit 0", env = new Dictionary<string, string> { ["INPUT_X"] = "1", ["TOKEN"] = "${secrets:X}", ["2BAD"] = "1" } },
                new { id = "ask", type = "agent", prompt = "Go.", env = new Dictionary<string, string> { ["A"] = "1" } }],
            ["start.next -> input", "input.pass -> ask", "ask.next -> end"]);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("faults")).Message;
        Assert.Contains("Input '1st': use letters", errors);
        Assert.Contains("Input 'env': name every choice once.", errors);
        Assert.Contains("Input 'version': the pattern ( is no regular expression.", errors);
        Assert.Contains("Input 'mode', default: 'mode' is one of: dry, live.", errors);
        Assert.Contains("'input' is the name of the inputs of the run", errors);
        Assert.Contains("input: 'INPUT_X' is no name of an environment variable", errors);
        Assert.Contains("input: '2BAD' is no name of an environment variable", errors);
        Assert.Contains("input.TOKEN: write a reference as ${secret:NAME}", errors);
        Assert.Contains("ask: 'env' is for commands, checks, git, gh and scripts.", errors);

        // {input.x} of an input the workflow does not have is no placeholder.
        factory.Workflow("unknown", Release, [new { id = "post", type = "comment", body = "{input.version} {input.owner}" }], ["start.next -> post", "post.next -> end"]);
        errors = Assert.Throws<WorkflowException>(() => factory.Load("unknown")).Message;
        Assert.Contains("post: {input.owner} is not a placeholder", errors);
        Assert.DoesNotContain("{input.version}", errors);
    }
}
