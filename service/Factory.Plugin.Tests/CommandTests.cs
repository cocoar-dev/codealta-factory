using System.Diagnostics;
using System.Text.Json.Nodes;
using static Factory.Plugin.Tests.Bridge;

namespace Factory.Plugin.Tests;

// The alta factory commands, as a session of CodeAlta calls them, with the real service behind the plugin.
public class CommandTests
{
    private static async Task<Bridge> WithWorkflow()
    {
        var bridge = await Start();
        foreach (var project in new[] { bridge.Here, bridge.Other })
            bridge.Workflow(project, "hold", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        return bridge;
    }

    private static string[] Runs(Output list) => list.Result.AsArray().Select(r => r!["id"]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task A_start_runs_the_workflow_of_the_calling_project_with_the_task_from_stdin()
    {
        await using var bridge = await WithWorkflow();
        var started = await bridge.Session(bridge.Here.Id, "Der Kaufen-Button reagiert nicht", null, "start", "--workflow", "hold", "--stdin");

        Assert.Equal(0, started.ExitCode);
        var run = started.Result;
        Assert.Equal("projects/here/hold", run["workflow"]!.GetValue<string>());
        Assert.Equal(bridge.Here.Id, run["project"]!.GetValue<string>());
        Assert.Equal("Der Kaufen-Button reagiert nicht", run["task"]!.GetValue<string>());
        var id = run["id"]!.GetValue<string>();
        Assert.Equal([id], Runs(await bridge.Flow(bridge.Here.Id, "list")));
        Assert.Empty(Runs(await bridge.Flow(bridge.Other.Id, "list")));
    }

    [Fact]
    public async Task A_start_passes_the_concurrency_key_to_the_service()
    {
        await using var bridge = await WithWorkflow();
        var first = await bridge.Session(bridge.Here.Id, "Analyse", null, "start", "--workflow", "hold", "--stdin", "--concurrency-key", "analysis:opus");
        var second = await bridge.Session(bridge.Here.Id, "Andere Analyse", null, "start", "--workflow", "hold", "--stdin", "--concurrency-key", "analysis:opus");
        var third = await bridge.Session(bridge.Here.Id, "Andere Analyse", null, "start", "--workflow", "hold", "--stdin", "--concurrency-key", "analysis:fable");

        Assert.Equal(0, first.ExitCode);
        Assert.Equal(1, second.ExitCode);
        Assert.Contains(first.Result["id"]!.GetValue<string>(), second.Error);
        Assert.Equal(0, third.ExitCode);
        Assert.Equal("analysis:fable", third.Result["concurrencyKey"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("slug")]
    [InlineData("path")]
    [InlineData("id")]
    public async Task Project_starts_and_lists_in_another_project(string by)
    {
        await using var bridge = await WithWorkflow();
        var reference = by switch { "slug" => bridge.Other.Slug, "path" => bridge.Other.Path, _ => bridge.Other.Id };
        var started = await bridge.Session(bridge.Here.Id, "Aufräumen", null, "start", "--workflow", "hold", "--project", reference, "--stdin");

        Assert.Equal(0, started.ExitCode);
        Assert.Equal("projects/other/hold", started.Result["workflow"]!.GetValue<string>());
        Assert.Equal(bridge.Other.Id, started.Result["project"]!.GetValue<string>());
        Assert.Single(Runs(await bridge.Flow(bridge.Here.Id, "list", "--project", reference)));
        Assert.Empty(Runs(await bridge.Flow(bridge.Here.Id, "list")));
    }

    [Fact]
    public async Task A_full_address_must_belong_to_the_chosen_project()
    {
        await using var bridge = await WithWorkflow();
        var elsewhere = await bridge.Session(bridge.Here.Id, "x", null, "start", "--workflow", "projects/other/hold", "--stdin");
        var chosen = await bridge.Session(bridge.Here.Id, "x", null, "start", "--workflow", "projects/here/hold", "--project", "other", "--stdin");
        var matching = await bridge.Session(bridge.Here.Id, "x", null, "start", "--workflow", "projects/other/hold", "--project", "other", "--stdin");

        Assert.Equal(1, elsewhere.ExitCode);
        Assert.Contains("projects/other/hold", elsewhere.Error);
        Assert.Contains("--project", elsewhere.Error);
        Assert.Equal(1, chosen.ExitCode);
        Assert.Equal(0, matching.ExitCode);
        Assert.Empty(Runs(await bridge.Flow(bridge.Here.Id, "list")));
    }

    [Fact]
    public async Task An_unknown_project_is_named_in_the_error()
    {
        await using var bridge = await WithWorkflow();
        var list = await bridge.Flow(bridge.Here.Id, "list", "--project", "nirgends");
        Assert.Equal(1, list.ExitCode);
        Assert.Equal("project.notFound: Project 'nirgends' was not found.", list.Error);
    }

    [Theory]
    [InlineData(new[] { "start", "--stdin" }, "Name the workflow with --workflow.")]
    [InlineData(new[] { "start", "--workflow", "hold" }, "Give the task with --stdin, or a source with --issue, --pr or --work-item.")]
    [InlineData(new[] { "start", "--workflow", "hold", "--issue", "1", "--work-item", "a1b2" }, "Give one source: --issue, --pr or --work-item.")]
    public async Task A_start_without_what_it_needs_is_refused(string[] args, string error)
    {
        await using var bridge = await WithWorkflow();
        var started = await bridge.Flow(bridge.Here.Id, args);
        Assert.Equal(1, started.ExitCode);
        Assert.Equal(error, started.Error);
    }

    [Fact]
    public async Task A_session_that_may_not_start_sessions_cannot_start_a_run()
    {
        await using var bridge = await WithWorkflow();
        var caller = bridge.Alta.Add(bridge.Here.Id, "Aufrufer");
        caller.SubSessions = false;
        var started = await bridge.Session(bridge.Here.Id, "x", caller.Id, "start", "--workflow", "hold", "--stdin");
        Assert.Equal(1, started.ExitCode);
        Assert.Contains("may not start further sessions", started.Error);
    }

    [Fact]
    public async Task A_work_item_is_read_from_CodeAlta_and_kept_as_the_source()
    {
        await using var bridge = await WithWorkflow();
        bridge.Alta.Tasks["a1b2"] = new JsonObject
        {
            ["id"] = "2026-12-01-login-a1b2", ["shortId"] = "a1b2", ["title"] = "Login hängt", ["summary"] = "Nach dem Update.", ["markdown"] = "## Why\nLogs"
        };
        var started = await bridge.Flow(bridge.Here.Id, "start", "--workflow", "hold", "--work-item", "a1b2");

        Assert.Equal(0, started.ExitCode);
        Assert.Equal("a1b2 · Login hängt", started.Result["task"]!.GetValue<string>());
        Assert.Equal("workItem", started.Result["source"]!["kind"]!.GetValue<string>());
        Assert.Equal("a1b2", started.Result["source"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_issue_must_belong_to_the_GitHub_repository_of_origin()
    {
        await using var bridge = await WithWorkflow();
        Git(bridge.Here.Path, "init", "-q");
        var noGitHub = await bridge.Flow(bridge.Here.Id, "start", "--workflow", "hold", "--issue", "7");
        Assert.Equal(1, noGitHub.ExitCode);
        Assert.Contains("origin must point to a GitHub repository", noGitHub.Error);

        Git(bridge.Here.Path, "remote", "add", "origin", "git@github.com:acme/shop.git");
        bridge.Alta.Issues[7] = new JsonObject { ["url"] = "https://github.com/acme/other/issues/7", ["title"] = "Fremd" };
        var foreign = await bridge.Flow(bridge.Here.Id, "start", "--workflow", "hold", "--issue", "7");
        Assert.Equal(1, foreign.ExitCode);
        Assert.Contains("does not belong to the GitHub repository of origin", foreign.Error);
        Assert.Empty(Runs(await bridge.Flow(bridge.Here.Id, "list")));
    }

    private static void Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var git = Process.Start(start)!;
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
    }
}
