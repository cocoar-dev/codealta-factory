using Factory.Tests;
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

    [Fact]
    public async Task Schema_and_migrations_distinguish_format_support_from_validation()
    {
        await using var bridge = await WithWorkflow();
        var formats = await bridge.Flow(null, "schema");
        Assert.Equal(0, formats.ExitCode);
        Assert.Equal(4, formats.Result["current"]!.GetValue<int>());
        Assert.Equal([2, 3], formats.Result["migratable"]!.AsArray().Select(v => v!.GetValue<int>()));
        foreach (var format in new[] { 2, 3, 4 })
        {
            var schema = await bridge.Flow(null, "schema", "--json-schema", format.ToString());
            Assert.Equal(0, schema.ExitCode);
            Assert.Equal(format, JsonNode.Parse(schema.Stdout)!["properties"]!["version"]!["const"]!.GetValue<int>());
        }
        Assert.Equal(1, (await bridge.Flow(null, "schema", "--json-schema", "99")).ExitCode);
        var project = bridge.Here.Id;
        // The released file declares its format and uses a boolean worktree setting, not a null placeholder.
        bridge.Workflow(bridge.Here, "hold", false, [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var preview = await bridge.Flow(project, "migrate", "hold", "--dry-run");
        Assert.Equal("preview", preview.Result[0]!["status"]!.GetValue<string>());
        Assert.Equal(4, preview.Result[0]!["target"]!.GetValue<int>());
        Assert.Equal(1, (await bridge.Flow(project, "migrate", "hold")).ExitCode);
        Assert.Equal(1, (await bridge.Flow(project, "migrate", "--all", "--confirm", "x", "--to", "4")).ExitCode);
        var file = Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows", "hold", "workflow.json");
        const string future = """{"version":99,"blocks":{"future":true}}""";
        File.WriteAllText(file, future);
        var info = (await bridge.Flow(project, "schema", "--workflow", "hold")).Result["workflow"]!;
        Assert.Equal(99, info["version"]!.GetValue<int>());
        Assert.False(info["canWrite"]!.GetValue<bool>());
        var batch = await bridge.Flow(project, "migrate", "--all", "--dry-run");
        Assert.Equal(1, batch.ExitCode);
        Assert.Equal("unsupported", batch.Result[0]!["status"]!.GetValue<string>());
        Assert.Equal(future, File.ReadAllText(file));
    }

    [Fact]
    public async Task Migration_accepts_a_manually_mapped_single_file_draft_only_with_its_own_fresh_confirmation()
    {
        await using var bridge = await Start();
        var root = Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows");
        var child = Directory.CreateDirectory(Path.Combine(root, "child")).FullName;
        var parent = Directory.CreateDirectory(Path.Combine(root, "caller")).FullName;
        var childFile = Path.Combine(child, "workflow.json");
        File.WriteAllText(childFile, """
            {"version":4,"inputs":[{"name":"suite","required":true}],
             "blocks":[{"id":"check","type":"command","command":"echo $INPUT_SUITE"},{"id":"done","type":"exit","returns":{"suite":"{input.suite}"}}],
             "connections":[{"from":"start","port":"next","to":"check"},{"from":"check","port":"pass","to":"done"}]}
            """);
        var file = Path.Combine(parent, "workflow.json");
        const string legacy = """
            {"version":3,"blocks":[{"id":"call","type":"flow","flow":"child","ports":["done"]},{"id":"review","type":"agent","prompt":"Review."},{"id":"post","type":"comment","body":"{report}"}],
             "connections":[{"from":"start","port":"next","to":"call"},{"from":"call","port":"done","to":"review"},{"from":"review","port":"next","to":"post"},{"from":"post","port":"next","to":"end"}]}
            """;
        const string draft = """
            {"version":4,"blocks":[{"id":"call","type":"flow","flow":"child","ports":["done"],"arguments":{"suite":"smoke"}},
             {"id":"review","type":"agent","prompt":"Review the selected suite.","reads":["call"]},{"id":"post","type":"comment","body":"{report}"}],
             "connections":[{"from":"start","port":"next","to":"call"},{"from":"call","port":"done","to":"review"},{"from":"review","port":"next","to":"post"},{"from":"post","port":"next","to":"end"}]}
            """;
        File.WriteAllText(file, legacy);
        var project = bridge.Here.Id;
        var automatic = await bridge.Flow(project, "migrate", "caller", "--dry-run");
        Assert.Equal(1, automatic.ExitCode);
        Assert.Equal("invalid", automatic.Result[0]!["status"]!.GetValue<string>());
        Assert.Equal(1, (await bridge.Session(project, draft, null, "migrate", "--all", "--dry-run", "--stdin")).ExitCode);
        var outstanding = await bridge.Session(project, draft, null, "migrate", "caller", "--dry-run", "--stdin");
        Assert.Equal(1, outstanding.ExitCode);
        Assert.Null(outstanding.Result[0]!["confirmation"]);
        var report = Site(outstanding, "report:post");
        var environment = Site(outstanding, "input-env:call/check");
        Assert.Equal(1, (await bridge.Session(project, draft, null, "migrate", "caller", "--dry-run", "--stdin", "--reviewed", report)).ExitCode);
        string[] reviews = ["--reviewed", report, "--reviewed", environment];
        var preview = await bridge.Session(project, draft, null, ["migrate", "caller", "--dry-run", "--stdin", .. reviews]);
        Assert.Equal(0, preview.ExitCode);
        Assert.Equal("preview", preview.Result[0]!["status"]!.GetValue<string>());
        Assert.Contains("smoke", preview.Result[0]!["diff"]!.ToJsonString());
        var token = preview.Result[0]!["confirmation"]!.GetValue<string>();
        Assert.Equal(1, (await bridge.Flow(project, "migrate", "caller", "--confirm", token, "--to", "4")).ExitCode);
        var stale = await bridge.Session(project, draft + "\n", null, ["migrate", "caller", "--stdin", "--confirm", token, "--to", "4", .. reviews]);
        Assert.Equal(1, stale.ExitCode);
        Assert.Equal("invalid", stale.Result[0]!["status"]!.GetValue<string>());
        Assert.Equal(legacy, File.ReadAllText(file));
        Assert.False(Directory.Exists(Path.GetFullPath(Path.Combine(bridge.Here.Path, "..", "..", "backups"))));

        File.WriteAllText(childFile, File.ReadAllText(childFile).Replace("echo $INPUT_SUITE", "printf %s $INPUT_SUITE"));
        var staleChild = await bridge.Session(project, draft, null, ["migrate", "caller", "--stdin", "--confirm", token, "--to", "4", .. reviews]);
        Assert.Equal("invalid", staleChild.Result[0]!["status"]!.GetValue<string>());
        Assert.Equal(legacy, File.ReadAllText(file));
        Assert.False(Directory.Exists(Path.GetFullPath(Path.Combine(bridge.Here.Path, "..", "..", "backups"))));
        var newSites = await bridge.Session(project, draft, null, "migrate", "caller", "--dry-run", "--stdin");
        string[] currentReviews = ["--reviewed", Site(newSites, "report:post"), "--reviewed", Site(newSites, "input-env:call/check")];
        var refreshed = await bridge.Session(project, draft, null, ["migrate", "caller", "--dry-run", "--stdin", .. currentReviews]);
        Assert.Equal(0, refreshed.ExitCode);
        var newToken = refreshed.Result[0]!["confirmation"]!.GetValue<string>();
        Assert.NotEqual(token, newToken);
        var applied = await bridge.Session(project, draft, null, ["migrate", "caller", "--stdin", "--confirm", newToken, "--to", "4", .. currentReviews]);
        Assert.Equal(0, applied.ExitCode);
        Assert.Equal("applied", applied.Result[0]!["status"]!.GetValue<string>());
        Assert.Equal(legacy, File.ReadAllText(applied.Result[0]!["backup"]!.GetValue<string>()));
        Assert.Equal(draft, File.ReadAllText(file));
        Assert.Empty(Runs(await bridge.Flow(project, "list")));

        static string Site(Output result, string kind) => Assert.Single(result.Result[0]!["errors"]!.AsArray()
            .Select(e => e!.GetValue<string>()), e => e.Contains("--reviewed " + kind + "@")).Split("--reviewed ")[1].TrimEnd('.');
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
    public async Task A_start_gives_the_inputs_of_the_workflow_as_name_value_or_as_JSON()
    {
        await using var bridge = await WithWorkflow();
        var folder = Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows", "release");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "workflow.json"), """
            { "version": 2, "inputs": [{ "name": "version", "required": true }, { "name": "environment", "choices": ["staging", "production"] }],
              "blocks": [{ "id": "hold", "type": "wait", "ports": ["go"] }],
              "connections": [{ "from": "start", "port": "next", "to": "hold" }, { "from": "hold", "port": "go", "to": "end" }] }
            """);

        var started = await bridge.Session(bridge.Here.Id, "Release", null, "start", "--workflow", "release", "--stdin", "--input", "version=1.2.0", "--input", "environment=production");
        Assert.Equal(0, started.ExitCode);
        Assert.Equal("1.2.0", started.Result["inputs"]!["version"]!.GetValue<string>());
        Assert.Equal("production", started.Result["inputs"]!["environment"]!.GetValue<string>());

        // As the script of an automation gives them; a value that does not fit refuses the start.
        var scripted = await bridge.Session(bridge.Here.Id, "Release 2", null, "start", "--workflow", "release", "--stdin", "--inputs", """{"version":"2.0.0","environment":"test"}""");
        Assert.Equal(1, scripted.ExitCode);
        Assert.Contains("'environment' is one of: staging, production.", scripted.Error);
    }

    // A git repository with an origin whose main has one commit.
    private static string GitRepository(string folder)
    {
        var origin = folder + ".git";
        Git(Path.GetDirectoryName(folder)!, "init", "--quiet", "--bare", "-b", "main", origin);
        Git(Path.GetDirectoryName(folder)!, "init", "--quiet", "-b", "main", folder);
        Git(folder, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "--quiet", "--allow-empty", "-m", "init");
        Git(folder, "remote", "add", "origin", origin);
        Git(folder, "push", "--quiet", "origin", "main");
        Git(origin, "symbolic-ref", "HEAD", "refs/heads/main");
        return folder;
    }

    [Fact]
    public async Task A_start_gives_the_folders_of_the_repositories_by_path_or_by_project_and_show_and_restart_carry_them()
    {
        await using var bridge = await WithWorkflow();
        var root = TestFolders.New("repos");
        Directory.CreateDirectory(root);
        var lib = GitRepository(Path.Combine(root, "lib"));
        var service = bridge.Project("p-svc", "svc");
        Directory.Delete(service.Path);
        GitRepository(service.Path);
        var folder = Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows", "release");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "workflow.json"), """
            { "version": 2, "repos": [{ "name": "svc" }, { "name": "lib" }],
              "blocks": [{ "id": "hold", "type": "wait", "ports": ["go"] }],
              "connections": [{ "from": "start", "port": "next", "to": "hold" }, { "from": "hold", "port": "go", "to": "end" }] }
            """);

        // A folder is a full path, anything else the id or slug of a project of CodeAlta.
        var started = await bridge.Session(bridge.Here.Id, "Release", null, "start", "--workflow", "release", "--stdin", "--repo", "svc=svc", "--repo", "lib=" + lib);
        Assert.Equal(0, started.ExitCode);
        string[] Folders(JsonNode run) => run["repos"]!.AsArray().Select(r => r!["name"]!.GetValue<string>() + "=" + Path.GetFileName(r["directory"]!.GetValue<string>())).ToArray();
        Assert.Equal(["lib=lib", "svc=svc"], Folders(started.Result));
        var id = started.Result["id"]!.GetValue<string>();
        Assert.Equal(["lib=lib", "svc=svc"], Folders(await bridge.Show(id)));

        var restarted = await bridge.Flow(bridge.Here.Id, "restart", id);
        Assert.Equal(0, restarted.ExitCode);
        Assert.NotEqual(id, restarted.Result["id"]!.GetValue<string>());
        Assert.Equal(["lib=lib", "svc=svc"], Folders(restarted.Result));

        var malformed = await bridge.Session(bridge.Here.Id, "Release", null, "start", "--workflow", "release", "--stdin", "--repo", "svc");
        Assert.Equal(1, malformed.ExitCode);
        Assert.Contains("Give a repository as name=folder.", malformed.Error);
        var unknown = await bridge.Session(bridge.Here.Id, "Release", null, "start", "--workflow", "release", "--stdin", "--repos", $$"""{"svc":"nowhere","lib":"{{lib.Replace("\\", "\\\\")}}"}""");
        Assert.Equal(1, unknown.ExitCode);
        Assert.Contains("Repository 'svc': 'nowhere' is no full path and no project of CodeAlta.", unknown.Error);
    }

    [Fact]
    public async Task Model_profiles_are_listed_set_renamed_and_deleted_from_the_command_line()
    {
        await using var bridge = await Bridge.Start();
        string[] Names(Output output) => output.Result.AsArray().Select(p => p!["name"]!.GetValue<string>()).ToArray();

        var set = await bridge.Flow(bridge.Here.Id, "models", "set", "fast", "--tier", "quick", "--reasoning", "low");
        Assert.Equal(0, set.ExitCode);
        var fast = set.Result.AsArray().Single()!;
        Assert.Equal("quick", fast["tier"]!.GetValue<string>());
        Assert.Equal("low", fast["reasoning"]!.GetValue<string>());

        Assert.Equal(0, (await bridge.Flow(bridge.Here.Id, "models", "set", "deep", "--model", "claude-code:opus")).ExitCode);
        var renamed = await bridge.Flow(bridge.Here.Id, "models", "set", "quick-low", "--tier", "quick", "--rename-from", "fast");
        Assert.Equal(["deep", "quick-low"], Names(renamed).Order());
        Assert.Equal(["deep", "quick-low"], Names(await bridge.Flow(bridge.Here.Id, "models", "list")).Order());

        // The service says what is wrong with a profile.
        var both = await bridge.Flow(bridge.Here.Id, "models", "set", "odd", "--tier", "quick", "--model", "claude-code:opus");
        Assert.Equal(1, both.ExitCode);
        Assert.Contains("exactly one model or tier", both.Error);

        var deleted = await bridge.Flow(bridge.Here.Id, "models", "delete", "deep");
        Assert.Equal(["quick-low"], Names(deleted));
    }

    [Fact]
    public async Task A_run_whose_workflow_changed_says_so_and_restart_starts_the_new_version_with_the_same_task()
    {
        await using var bridge = await WithWorkflow();
        var first = (await bridge.Session(bridge.Here.Id, "Release vorbereiten", null, "start", "--workflow", "hold", "--stdin")).Result["id"]!.GetValue<string>();
        Assert.False((await bridge.Show(first))["workflowChanged"]!.GetValue<bool>());

        // The workflow changes while the run waits at its decision.
        bridge.Workflow(bridge.Here, "hold", [Wait("hold", "go", "stop")], ["start.next -> hold", "hold.go -> end", "hold.stop -> end"]);
        Assert.True((await bridge.Show(first))["workflowChanged"]!.GetValue<bool>());

        var restarted = await bridge.Flow(bridge.Here.Id, "restart", first);
        Assert.Equal(0, restarted.ExitCode);
        var second = restarted.Result;
        Assert.NotEqual(first, second["id"]!.GetValue<string>());
        Assert.Equal("Release vorbereiten", second["task"]!.GetValue<string>());
        Assert.False(second["workflowChanged"]!.GetValue<bool>());
        Assert.Equal("cancelled", (await bridge.Show(first))["status"]!.GetValue<string>());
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
    public async Task Without_a_session_a_command_takes_the_project_of_project_or_needs_none()
    {
        await using var bridge = await WithWorkflow();
        var started = await bridge.Session(bridge.Here.Id, "Hold.", null, "start", "--workflow", "hold", "--stdin");
        Assert.Equal(0, started.ExitCode);
        var id = started.Result["id"]!.GetValue<string>();

        // A terminal, or a client of the MCP server of CodeAlta: no session calls, --project names the project.
        var listed = await bridge.Flow(null, "list", "--project", "here");
        Assert.Equal(0, listed.ExitCode);
        Assert.Equal([id], Runs(listed));
        // A command on a run by its id, or on the model profiles of this computer, needs no project.
        Assert.Equal(0, (await bridge.Flow(null, "show", id)).ExitCode);
        Assert.Equal(0, (await bridge.Flow(null, "models", "list")).ExitCode);

        var unnamed = await bridge.Flow(null, "list");
        Assert.Equal(1, unnamed.ExitCode);
        Assert.Equal("Name the project with --project, or run this command from a session of a project.", unnamed.Error);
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

    [Fact]
    public async Task A_start_from_an_issue_takes_the_default_branch_the_project_has_now()
    {
        await using var bridge = await WithWorkflow();
        bridge.IssueRepository("develop");
        bridge.Alta.Issues[7] = new JsonObject { ["url"] = "https://github.com/acme/shop/issues/7", ["title"] = "Erstes" };
        bridge.Alta.Issues[8] = new JsonObject { ["url"] = "https://github.com/acme/shop/issues/8", ["title"] = "Zweites" };
        var first = await bridge.Flow(bridge.Here.Id, "start", "--workflow", "hold", "--issue", "7");
        Assert.Equal(1, first.ExitCode);
        Assert.Contains("refs/heads/main", first.Error);

        // The default branch of the project changes in CodeAlta while the plugin stays loaded.
        bridge.Alta.Projects[bridge.Alta.Projects.IndexOf(bridge.Here)] = bridge.Here with { DefaultBranch = "develop" };
        var second = await bridge.Flow(bridge.Here.Id, "start", "--workflow", "hold", "--issue", "8");
        Assert.Equal(0, second.ExitCode);
        Assert.Equal("develop", second.Result["targetBranch"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_pull_request_start_needs_a_number_and_a_GitHub_origin()
    {
        await using var bridge = await WithWorkflow();
        var noNumber = await bridge.Flow(bridge.Here.Id, "start", "--workflow", "hold", "--pr", "abc");
        Assert.Equal(1, noNumber.ExitCode);
        Assert.Equal("Give a positive pull request number.", noNumber.Error);

        Git(bridge.Here.Path, "init", "-q");
        var noGitHub = await bridge.Flow(bridge.Here.Id, "start", "--workflow", "hold", "--pr", "#7");
        Assert.Equal(1, noGitHub.ExitCode);
        Assert.Equal("To start from a pull request, origin must point to a GitHub repository.", noGitHub.Error);
        Assert.Empty(Runs(await bridge.Flow(bridge.Here.Id, "list")));
    }

    private static async Task<string> Waiting(Bridge bridge, string task)
    {
        var id = (await bridge.Session(bridge.Here.Id, task, null, "start", "--workflow", "hold", "--stdin")).Result["id"]!.GetValue<string>();
        await Until(async () => (await bridge.Show(id))["waiting"]!.AsArray().Any(w => w!.GetValue<string>() == "hold"), "the run waits at hold");
        return id;
    }

    private static string Status(JsonNode run) => run["status"]!.GetValue<string>();

    [Fact]
    public async Task A_run_is_kept_as_a_checkpoint_and_continued_by_a_person_after_a_preview()
    {
        await using var bridge = await Start();
        var here = bridge.Here.Path;
        Git(here, "init", "--quiet", "-b", "main");
        bridge.Workflow(bridge.Here, "build", true, [new { id = "work", type = "command", command = "exit 0" }, Wait("owner", "approve")],
            ["start.next -> work", "work.pass -> owner", "owner.approve -> end"]);
        Git(here, "add", "--all");
        Git(here, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "commit", "--quiet", "-m", "base");
        var worker = bridge.Alta.Add(bridge.Here.Id, "Worker");
        var run = (await bridge.Session(bridge.Here.Id, "Build it.", worker.Id, "start", "--workflow", "build", "--stdin")).Result["id"]!.GetValue<string>();
        await Until(async () => (await bridge.Show(run))["waiting"]!.AsArray().Any(w => w!.GetValue<string>() == "owner"), "the run waits for its owner");
        var worktree = (await bridge.Show(run))["worktree"]!.GetValue<string>();
        File.WriteAllText(Path.Combine(worktree, "product.txt"), "the product");

        var kept = await bridge.Flow(bridge.Here.Id, "checkpoint", run, "--label", "first playable");
        Assert.Equal(0, kept.ExitCode);
        Assert.Equal(("complete", "first playable", "manual"), (kept.Result["state"]!.GetValue<string>(), kept.Result["label"]!.GetValue<string>(), kept.Result["kind"]!.GetValue<string>()));
        Assert.Equal(1, kept.Result["repos"]![0]!["files"]!.GetValue<int>());

        // The preview changes nothing and gives the confirmation; without it, or with one of the past, nothing continues.
        Assert.Equal(1, (await bridge.Flow(null, "continue", run)).ExitCode);
        var preview = await bridge.Flow(null, "continue", run, "--dry-run");
        Assert.Equal(0, preview.ExitCode);
        Assert.Null(preview.Result["refused"]);
        Assert.Equal((worktree, "complete"), (preview.Result["worktree"]!.GetValue<string>(), preview.Result["checkpointState"]!.GetValue<string>()));
        Assert.EndsWith(Path.Combine(".alta", "factory", "workflows", "build"), preview.Result["workflowFolder"]!.GetValue<string>());
        Assert.Contains("continues the run " + run, preview.Result["handover"]!.GetValue<string>());
        Assert.Equal("running", Status(await bridge.Show(run)));
        // It goes on with the version of the run unless it migrates, and only migrating names another workflow.
        Assert.False(preview.Result["migrate"]!.GetValue<bool>());
        Assert.Empty(preview.Result["migrateFaults"]!.AsArray());
        var migrated = await bridge.Flow(null, "continue", run, "--dry-run", "--migrate");
        Assert.True(migrated.Result["migrate"]!.GetValue<bool>());
        Assert.NotEqual(preview.Result["confirmation"]!.GetValue<string>(), migrated.Result["confirmation"]!.GetValue<string>());
        var other = await bridge.Flow(null, "continue", run, "--dry-run", "--workflow", "build");
        Assert.Equal(1, other.ExitCode);
        Assert.StartsWith("--workflow names the workflow to migrate to: give it with --migrate.", other.Error);
        var unmigrated = await bridge.Session(null, "Go on.", null, "continue", run, "--confirm", migrated.Result["confirmation"]!.GetValue<string>(), "--stdin");
        Assert.StartsWith("Something changed since the preview", unmigrated.Error);
        var stale = await bridge.Session(null, "Go on.", null, "continue", run, "--confirm", "0000", "--stdin");
        Assert.Equal(1, stale.ExitCode);
        Assert.StartsWith("Something changed since the preview", stale.Error);

        // The session of an agent does not continue a run past the person it waits for.
        var byAgent = await bridge.Session(bridge.Here.Id, null, "session-1", "continue", run, "--dry-run");
        Assert.StartsWith("A person decides at 'owner'", byAgent.Result["refused"]!.GetValue<string>());

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var pending = WorkerProviderTests.Wait(bridge.Plugin, worker.Id, run, limit.Token);
        var next = await bridge.Session(null, "Go on with the product.", null, "continue", run, "--confirm", preview.Result["confirmation"]!.GetValue<string>(), "--stdin");
        Assert.Equal(0, next.ExitCode);
        Assert.Equal((run, worktree, "Go on with the product."), (next.Result["continues"]!.GetValue<string>(), next.Result["worktree"]!.GetValue<string>(), next.Result["task"]!.GetValue<string>()));
        var ended = await bridge.Show(run);
        Assert.Equal(("finished", "continued", next.Result["id"]!.GetValue<string>()), (Status(ended), ended["outcome"]!.GetValue<string>(), ended["continuedBy"]!.GetValue<string>()));
        Assert.Equal(["wait", "manual", "continue"], ended["checkpoints"]!.AsArray().Select(c => c!["kind"]!.GetValue<string>()));
        Assert.Equal("the product", File.ReadAllText(Path.Combine(worktree, "product.txt")));

        // The worker still holds the issue after a handover. Only the successor's end counts.
        var successor = next.Result["id"]!.GetValue<string>();
        await Until(async () => (await bridge.Show(successor))["waiting"]!.AsArray().Any(w => w!.GetValue<string>() == "owner"), "the successor waits");
        Assert.False(pending.IsCompleted);
        Assert.Equal(0, (await bridge.Flow(null, "decide", successor, "--block", "owner", "--port", "approve")).ExitCode);
        var finished = (await pending).Structured!.Value;
        Assert.Equal(successor, finished.GetProperty("id").GetString());
        Assert.Equal("success", finished.GetProperty("outcome").GetString());
    }

    // The counts of one workflow are of that workflow only.
    [Fact]
    public async Task The_counts_of_a_workflow_named_are_of_that_workflow_only()
    {
        await using var bridge = await Start();
        bridge.Workflow(bridge.Here, "one", [new { id = "work", type = "command", command = "exit 0" }], ["start.next -> work", "work.pass -> end"]);
        bridge.Workflow(bridge.Here, "two", [new { id = "work", type = "command", command = "exit 0" }], ["start.next -> work", "work.pass -> end"]);
        foreach (var name in new[] { "one", "two" })
        {
            var run = (await bridge.Session(bridge.Here.Id, "Go.", null, "start", "--workflow", name, "--stdin")).Result["id"]!.GetValue<string>();
            await Until(async () => Status(await bridge.Show(run)) == "finished", "the run of " + name + " finishes");
        }
        var counted = await bridge.Flow(bridge.Here.Id, "stats", "--workflow", "one");
        Assert.Equal(0, counted.ExitCode);
        Assert.Equal(["one"], counted.Result["workflows"]!.AsArray().Select(w => w!["workflow"]!.GetValue<string>().Split('/')[^1]));
    }

    // The counter of a way back is reset by a person, at a run that stands, as an event of the run; the session of an
    // agent is refused, as it would lift its own limit.
    [Fact]
    public async Task A_person_resets_the_counter_of_a_way_back_and_the_session_of_an_agent_is_refused()
    {
        await using var bridge = await Start();
        bridge.Workflow(bridge.Here, "loop", false, [new { id = "work", type = "command", command = "exit 0" }, Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = (await bridge.Session(bridge.Here.Id, "Loop.", null, "start", "--workflow", "loop", "--stdin")).Result["id"]!.GetValue<string>();
        await Until(async () => (await bridge.Show(run))["waiting"]!.AsArray().Any(w => w!.GetValue<string>() == "owner"), "the run waits for its owner");
        Assert.Equal(0, (await bridge.Flow(null, "decide", run, "--block", "owner", "--port", "rework")).ExitCode);
        await Until(async () => (await bridge.Show(run))["blocks"]!.AsArray().Count(b => b!["block"]!.GetValue<string>() == "owner") == 2, "the owner waits again");
        int Count(System.Text.Json.Nodes.JsonNode shown) => shown["returns"]!.AsArray().Single(r => r!["from"]!.GetValue<string>() == "owner")!["count"]!.GetValue<int>();
        Assert.Equal(1, Count(await bridge.Show(run)));

        var byAgent = await bridge.Session(bridge.Here.Id, null, "session-1", "returns", "reset", run, "owner.rework");
        Assert.Equal(1, byAgent.ExitCode);
        Assert.StartsWith("A person resets the counter", byAgent.Error);
        var reset = await bridge.Flow(null, "returns", "reset", run, "owner.rework");
        Assert.Equal(0, reset.ExitCode);
        Assert.Equal(0, Count(reset.Result["run"]!));
        Assert.Empty(reset.Result["retry"]!.AsArray());
        Assert.Contains(reset.Result["run"]!["events"]!.AsArray(), e => e!["kind"]!.GetValue<string>() == "returns-reset" && e["block"]!.GetValue<string>() == "owner");
    }

    // A person pauses a run from a terminal: what comes after the decision is held, and the session of an agent does not
    // let it go on; the person does.
    [Fact]
    public async Task A_person_pauses_a_run_and_lets_it_go_on_and_the_session_of_an_agent_does_not()
    {
        await using var bridge = await Start();
        bridge.Workflow(bridge.Here, "loop", false, [new { id = "work", type = "command", command = "exit 0" }, Wait("owner", "approve", "rework")],
            ["start.next -> work", "work.pass -> owner", "owner.rework -> work", "owner.approve -> end"]);
        var run = (await bridge.Session(bridge.Here.Id, "Loop.", null, "start", "--workflow", "loop", "--stdin")).Result["id"]!.GetValue<string>();
        await Until(async () => (await bridge.Show(run))["waiting"]!.AsArray().Any(w => w!.GetValue<string>() == "owner"), "the run waits for its owner");

        var paused = await bridge.Flow(null, "pause", run, "--note", "Workflow anpassen");
        Assert.Equal(0, paused.ExitCode);
        Assert.Equal(("paused", "Workflow anpassen", "alta"), (paused.Result["pause"]!["state"]!.GetValue<string>(), paused.Result["pause"]!["note"]!.GetValue<string>(),
            paused.Result["pause"]!["by"]!["kind"]!.GetValue<string>()));
        Assert.Equal(0, (await bridge.Flow(null, "decide", run, "--block", "owner", "--port", "rework")).ExitCode);
        var held = (await bridge.Show(run))["blocks"]!.AsArray().Last()!;
        Assert.Equal(("work", "paused"), (held["block"]!.GetValue<string>(), held["status"]!.GetValue<string>()));
        Assert.Equal("paused", (await bridge.Flow(bridge.Here.Id, "list")).Result.AsArray().Single()!["pause"]!.GetValue<string>());

        var byAgent = await bridge.Session(bridge.Here.Id, null, "session-1", "resume", run);
        Assert.Equal(1, byAgent.ExitCode);
        Assert.StartsWith("A person paused the run", byAgent.Error);
        var resumed = await bridge.Flow(null, "resume", run);
        Assert.Equal(0, resumed.ExitCode);
        Assert.Null(resumed.Result["pause"]);
        await Until(async () => (await bridge.Show(run))["blocks"]!.AsArray().Count(b => b!["block"]!.GetValue<string>() == "owner") == 2, "the work goes on and the owner waits again");
        Assert.Equal(1, (await bridge.Flow(null, "resume", run)).ExitCode);
    }

    [Fact]
    public async Task A_person_decides_at_a_wait_block_and_the_session_of_an_agent_is_refused()
    {
        await using var bridge = await WithWorkflow();
        var id = await Waiting(bridge, "Freigabe des Releases");

        // The same command from a session of an agent: the block waits on.
        var agent = await bridge.Session(bridge.Here.Id, null, "session-of-an-agent", "decide", id, "--block", "hold", "--port", "go");
        Assert.Equal(1, agent.ExitCode);
        Assert.Contains("hold", agent.Error);
        Assert.Equal("running", Status(await bridge.Show(id)));

        // From a terminal a person decides, and the run says who did.
        Assert.Equal(0, (await bridge.Flow(bridge.Here.Id, "decide", id, "--block", "hold", "--port", "go")).ExitCode);
        await Until(async () => Status(await bridge.Show(id)) == "finished", "the run finishes");
        var decided = (await bridge.Show(id))["events"]!.AsArray().Single(e => e!["kind"]!.GetValue<string>() == "decide")!;
        Assert.Equal(("alta", "go"), (decided["by"]!["kind"]!.GetValue<string>(), decided["detail"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Stats_counts_the_runs_of_a_workflow_and_a_verdict_and_the_note_of_a_cancel_count_with_them()
    {
        await using var bridge = await WithWorkflow();
        var first = await Waiting(bridge, "Erster Auftrag");
        Assert.Equal(0, (await bridge.Flow(bridge.Here.Id, "cancel", first, "--note", "Falsches Issue.")).ExitCode);
        var cancelled = (await bridge.Show(first))["events"]!.AsArray().Single()!;
        Assert.Equal(("cancel", "Falsches Issue."), (cancelled["kind"]!.GetValue<string>(), cancelled["detail"]!.GetValue<string>()));

        var second = await Waiting(bridge, "Zweiter Auftrag");
        Assert.Equal(0, (await bridge.Flow(bridge.Here.Id, "decide", second, "--block", "hold", "--port", "go")).ExitCode);
        await Until(async () => Status(await bridge.Show(second)) == "finished", "the run finishes");
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, "verdict", second, "--as", "great")).ExitCode);
        var judged = await bridge.Flow(bridge.Here.Id, "verdict", second, "--as", "good", "--note", "Hielt.");
        Assert.Equal(("good", "Hielt."), (judged.Result["verdict"]!["value"]!.GetValue<string>(), judged.Result["verdict"]!["note"]!.GetValue<string>()));

        var stats = await bridge.Flow(bridge.Here.Id, "stats", "--workflow", "hold");
        Assert.Equal(0, stats.ExitCode);
        var hold = stats.Result["workflows"]!.AsArray().Single()!;
        Assert.EndsWith("/hold", hold["workflow"]!.GetValue<string>());
        var counts = hold["counts"]!;
        Assert.Equal((2, 1, 1, 1), (counts["runs"]!.GetValue<int>(), counts["outcomes"]!["success"]!.GetValue<int>(), counts["outcomes"]!["cancelled"]!.GetValue<int>(),
            counts["unplanned"]!["cancels"]!.GetValue<int>()));
        Assert.Equal(1, counts["verdicts"]!["good"]!.GetValue<int>());
        Assert.Equal("alta", hold["decisions"]!.AsArray().Single()!["by"]!.AsObject().Single().Key);
        // One run alone, the runs that began from a day on, and a text that is no day.
        var alone = await bridge.Flow(bridge.Here.Id, "stats", "--run", second);
        Assert.Equal((1, 1), (alone.Result["workflows"]!.AsArray().Single()!["counts"]!["runs"]!.GetValue<int>(), alone.Result["workflows"]![0]!["counts"]!["verdicts"]!["good"]!.GetValue<int>()));
        Assert.Equal(2, (await bridge.Flow(bridge.Here.Id, "stats", "--from", DateTime.Now.ToString("yyyy-MM-dd"), "--to", DateTime.Now.ToString("yyyy-MM-dd"))).Result["runs"]!.GetValue<int>());
        Assert.Empty((await bridge.Flow(bridge.Here.Id, "stats", "--from", DateTime.Now.AddDays(1).ToString("yyyy-MM-dd"))).Result["workflows"]!.AsArray());
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, "stats", "--from", "soon")).ExitCode);
        // The runs of another project are not counted here.
        Assert.Empty((await bridge.Flow(bridge.Other.Id, "stats")).Result["workflows"]!.AsArray());
    }

    [Fact]
    public async Task A_restart_says_which_run_it_replaces()
    {
        await using var bridge = await WithWorkflow();
        var id = await Waiting(bridge, "Hängt fest");
        var again = await bridge.Flow(bridge.Here.Id, "restart", id);
        Assert.Equal(0, again.ExitCode);
        Assert.Equal(id, again.Result["restartOf"]!.GetValue<string>());
        var replaced = await Cancelled(id);
        Assert.True(replaced["restart"]!.GetValue<bool>());
        Assert.Null(replaced["detail"]);

        // "restart" as the note of a cancel is a reason like any other.
        var next = again.Result["id"]!.GetValue<string>();
        Assert.Equal(0, (await bridge.Flow(bridge.Here.Id, "cancel", next, "--note", "restart")).ExitCode);
        var noted = await Cancelled(next);
        Assert.Equal("restart", noted["detail"]!.GetValue<string>());
        Assert.Null(noted["restart"]);

        async Task<JsonNode> Cancelled(string run) =>
            (await bridge.Show(run))["events"]!.AsArray().Single(e => e!["kind"]!.GetValue<string>() == "cancel")!;
    }

    [Fact]
    public async Task Decide_follows_the_chosen_port_and_report_shows_the_finished_run()
    {
        await using var bridge = await WithWorkflow();
        var id = await Waiting(bridge, "Freigabe des Releases");

        var wrong = await bridge.Flow(bridge.Here.Id, "decide", id, "--block", "hold", "--port", "stop");
        Assert.Equal(1, wrong.ExitCode);
        var early = await bridge.Flow(bridge.Here.Id, "report", id);
        Assert.Equal(1, early.ExitCode);

        var decided = await bridge.Flow(bridge.Here.Id, "decide", id, "--block", "hold", "--port", "go", "--note", "Passt so.");
        Assert.Equal(0, decided.ExitCode);
        await Until(async () => Status(await bridge.Show(id)) == "finished", "the run finishes");
        var hold = (await bridge.Show(id))["blocks"]!.AsArray().Single(b => b!["block"]!.GetValue<string>() == "hold")!;
        Assert.Equal("go", hold["port"]!.GetValue<string>());

        var report = await bridge.Flow(bridge.Here.Id, "report", id);
        Assert.Equal(0, report.ExitCode);
        Assert.StartsWith("# ", report.Stdout);
        Assert.Contains("Passt so.", report.Stdout);
        // The report says where the decision was made.
        Assert.Contains("alta factory decide", report.Stdout);
    }

    [Fact]
    public async Task Cancel_ends_a_run_and_cleanup_removes_only_the_worktree_of_an_ended_run()
    {
        await using var bridge = await WithWorkflow();
        var id = await Waiting(bridge, "Aufräumen");

        var active = await bridge.Flow(bridge.Here.Id, "cleanup", id);
        Assert.Equal(1, active.ExitCode);
        Assert.Contains("once the run has finished or been cancelled", active.Error);

        var cancelled = await bridge.Flow(bridge.Here.Id, "cancel", id);
        Assert.Equal(0, cancelled.ExitCode);
        Assert.Equal("cancelled", Status(cancelled.Result));
        var none = await bridge.Flow(bridge.Here.Id, "cleanup", id);
        Assert.Equal(1, none.ExitCode);
        Assert.Equal("This run has no worktree.", none.Error);
    }

    [Fact]
    public async Task Check_names_the_faults_of_a_workflow_and_none_when_it_can_start()
    {
        await using var bridge = await WithWorkflow();
        bridge.Workflow(bridge.Here, "open", [Wait("hold", "go")], ["start.next -> hold"]);

        var good = await bridge.Flow(bridge.Here.Id, "check", "hold");
        Assert.Equal(0, good.ExitCode);
        Assert.True(good.Result["ok"]!.GetValue<bool>());
        // A workflow with faults ends the command with an error, so that it fails a check that runs it; the faults are in its answer.
        var bad = await bridge.Flow(bridge.Here.Id, "check", "open");
        Assert.Equal(1, bad.ExitCode);
        Assert.False(bad.Result["ok"]!.GetValue<bool>());
        Assert.Contains("go", bad.Result["faults"]!.AsArray().Select(f => f!.GetValue<string>()).Single());

        // A bare name is the project's workflow when it has one, else the shared one, as for presets and subflows.
        bridge.SharedWorkflow("everywhere", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var shared = await bridge.Flow(bridge.Here.Id, "check", "everywhere");
        Assert.Equal("shared/everywhere", shared.Result["name"]!.GetValue<string>());
        Assert.True(shared.Result["ok"]!.GetValue<bool>());
        var started = await bridge.Session(bridge.Here.Id, "Hold it", null, "start", "--workflow", "everywhere", "--stdin");
        Assert.Equal("shared/everywhere", started.Result["workflow"]!.GetValue<string>());

        // A shared workflow is checked as a run of this project starts it: with the project's presets.
        var agents = Path.Combine(bridge.Here.Path, ".alta", "factory", "agents");
        Directory.CreateDirectory(agents);
        File.WriteAllText(Path.Combine(agents, "local.md"), "---\nports: next\n---\nDo it here.\n");
        bridge.SharedWorkflow("uses-local", [new { id = "work", type = "agent", use = "local" }], ["start.next -> work", "work.next -> end"]);
        var local = await bridge.Flow(bridge.Here.Id, "check", "shared/uses-local");
        Assert.True(local.Result["ok"]!.GetValue<bool>(), local.Result.ToJsonString());
    }

    [Fact]
    public async Task A_copy_that_differs_from_its_sample_is_outdated_and_an_update_replaces_it_after_a_backup()
    {
        await using var bridge = await Start();
        var home = Path.GetDirectoryName(Path.GetDirectoryName(bridge.Here.Path))!;
        var samples = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(samples.FullName, "plugin", "factory", "samples"))) samples = samples.Parent!;
        var bundled = Path.Combine(samples.FullName, "plugin", "factory", "samples");
        CopySamples(bundled, Path.Combine(home, "samples"));
        await bridge.Plugin.InstallSamples(bridge.Here.Path, ["preset", "workflow"], null, "factory", CancellationToken.None, ["preset/publish", "workflow/issue-to-merge"]);
        var factory = Path.Combine(bridge.Here.Path, ".alta", "factory");
        string State(FactoryPlugin.SampleList list, string key) => list.Items.Single(i => i.Kind + "/" + i.Name == key).State;

        var listed = await bridge.Plugin.ListSamples(bridge.Here.Path, null, "factory", CancellationToken.None);
        Assert.Equal("current", State(listed, "preset/publish"));
        Assert.Equal("current", State(listed, "workflow/issue-to-merge"));
        Assert.Equal("new", State(listed, "preset/review"));

        // An older copy, as an earlier version of the plugin installed it; a file of its own beside a workflow does not count.
        File.WriteAllText(Path.Combine(factory, "agents", "publish.md"), "---\noutputs: pullRequest\n---\nAn older publish.\n");
        File.WriteAllText(Path.Combine(factory, "workflows", "issue-to-merge", "notes.md"), "mine");
        listed = await bridge.Plugin.ListSamples(bridge.Here.Path, null, "factory", CancellationToken.None);
        Assert.Equal("outdated", State(listed, "preset/publish"));
        Assert.Equal("current", State(listed, "workflow/issue-to-merge"));

        var kept = await bridge.Plugin.InstallSamples(bridge.Here.Path, ["preset"], null, "factory", CancellationToken.None, ["preset/publish"]);
        Assert.Equal(["publish"], kept.Kept.Select(i => i.Name));
        Assert.Null(kept.Backup);
        Assert.Contains("An older publish.", File.ReadAllText(Path.Combine(factory, "agents", "publish.md")));

        var updated = await bridge.Plugin.InstallSamples(bridge.Here.Path, ["preset"], null, "factory", CancellationToken.None, ["preset/publish"], update: true);
        Assert.Equal([("publish", "updated")], updated.Installed.Select(i => (i.Name, i.State)));
        Assert.Equal(File.ReadAllText(Path.Combine(bundled, "agents", "publish.md")), File.ReadAllText(Path.Combine(factory, "agents", "publish.md")));
        Assert.Contains("An older publish.", File.ReadAllText(Path.Combine(updated.Backup!, "agents", "publish.md")));
        Assert.Equal("current", State(await bridge.Plugin.ListSamples(bridge.Here.Path, null, "factory", CancellationToken.None), "preset/publish"));
    }

    private static void CopySamples(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var folder in Directory.GetDirectories(from)) CopySamples(folder, Path.Combine(to, Path.GetFileName(folder)));
    }

    [Fact]
    public async Task Installing_samples_installs_the_ones_chosen_and_keeps_what_exists()
    {
        await using var bridge = await Start();
        var home = Path.GetDirectoryName(Path.GetDirectoryName(bridge.Here.Path))!;
        var samples = new DirectoryInfo(AppContext.BaseDirectory);
        while (!Directory.Exists(Path.Combine(samples.FullName, "plugin", "factory", "samples"))) samples = samples.Parent!;
        CopyFolder(Path.Combine(samples.FullName, "plugin", "factory", "samples"), Path.Combine(home, "samples"));

        var outcome = await bridge.Plugin.InstallSamples(bridge.Here.Path, ["preset", "workflow"], null, "factory", CancellationToken.None,
            ["workflow/pr-review", "preset/review"]);

        Assert.Equal(["preset/review", "workflow/pr-review"], outcome.Installed.Select(i => i.Kind + "/" + i.Name).Order());
        var factory = Path.Combine(bridge.Here.Path, ".alta", "factory");
        Assert.Equal(["review.md"], Directory.GetFiles(Path.Combine(factory, "agents")).Select(Path.GetFileName));
        Assert.Equal(["pr-review"], Directory.GetDirectories(Path.Combine(factory, "workflows")).Select(Path.GetFileName));

        static void CopyFolder(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            foreach (var folder in Directory.GetDirectories(from)) CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
        }
    }

    [Fact]
    public async Task Retry_runs_a_failed_block_again()
    {
        await using var bridge = await Start();
        // The command fails until go.txt is there, and counts its runs in marker.txt (it runs in the project folder).
        bridge.Workflow(bridge.Here, "check", [new { id = "check", type = "command", command = "echo run >> marker.txt && " + TestShell.Exists("go.txt") }],
            ["start.next -> check", "check.pass -> end"]);
        var id = (await bridge.Session(bridge.Here.Id, "Prüfen", null, "start", "--workflow", "check", "--stdin")).Result["id"]!.GetValue<string>();
        await Until(async () => (await bridge.Show(id))["blocks"]!.AsArray().Any(b => b!["status"]!.GetValue<string>() == "failed"), "the command fails");

        File.WriteAllText(Path.Combine(bridge.Here.Path, "go.txt"), "");
        var retried = await bridge.Flow(bridge.Here.Id, "retry", id, "--block", "check");
        Assert.Equal(0, retried.ExitCode);
        await Until(async () => Status(await bridge.Show(id)) == "finished", "the retry finishes the run");
        Assert.Equal(2, File.ReadAllLines(Path.Combine(bridge.Here.Path, "marker.txt")).Length);
        var missing = await bridge.Flow(bridge.Here.Id, "retry", id);
        Assert.Equal(1, missing.ExitCode);
        Assert.Equal("Give the block with --block.", missing.Error);
    }
}
