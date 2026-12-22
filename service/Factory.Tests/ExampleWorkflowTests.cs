using System.Text.Json;
using Factory.Contracts;
using Factory.Service;

namespace Factory.Tests;

// Validates every sample workflow and its agent presets, so the samples the plugin installs never drift from the engine.
public class ExampleWorkflowTests
{
    private static string ExamplesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "plugin", "factory", "samples"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "plugin", "factory", "samples");
    }

    // Copy only the checked-in JSON and presets to a local fixture. No plugin, service or profile is installed.
    private sealed class ExampleProject : IDisposable
    {
        public readonly string Directory = TestFolders.New("examples");
        public string Workflows => Path.Combine(Directory, ".alta", "factory", "workflows");
        public string Shared => Path.Combine(Directory, "shared", "workflows");

        public ExampleProject()
        {
            var examples = ExamplesRoot();
            var folders = System.IO.Directory.GetDirectories(Path.Combine(examples, "workflows")).Select(dir => (dir, Path.Combine(Workflows, Path.GetFileName(dir))))
                .Append((Path.Combine(examples, "agents"), Path.Combine(Directory, ".alta", "factory", "agents")));
            foreach (var (dir, dest) in folders)
            {
                System.IO.Directory.CreateDirectory(dest);
                foreach (var file in System.IO.Directory.GetFiles(dir)) File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
            }
        }

        public void Dispose()
        {
            TestFolders.Delete(Directory);
        }
    }

    private static string ProjectWorkflows() =>
        Path.GetFullPath(Path.Combine(ExamplesRoot(), "..", "..", "..", ".alta", "factory", "workflows"));

    [Theory]
    [InlineData("pass", "success")]
    [InlineData("fail", "failed")]
    [InlineData("stop", "stopped")]
    public async Task Worker_trial_waits_for_a_person_and_reports_the_chosen_outcome(string port, string outcome)
    {
        await using var factory = new TestFactory();
        var root = ProjectWorkflows();
        var workflow = WorkflowFiles.Load(Path.Combine(root, "worker-trial"), null, factory.Core.SharedWorkflowsRoot, root);
        var issue = new RunSource("issue", "7", "Trial", "https://github.com/acme/shop/issues/7", null, [], []);
        var run = await factory.Core.Engine.Start(workflow, factory.Request("worker-trial") with { Source = issue }, "alta-1");
        await factory.Until(run.Id, r => r.Waiting.Contains("decision"), "waiting for the trial decision");
        await factory.Core.Engine.Decide(run.Id, "decision", port, null, by: new("canvas"));
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the trial ends");
        Assert.Equal(outcome, run.Outcome);
        Assert.Empty(factory.Alta.Sent);
    }

    [Theory]
    [InlineData("release", "tour", "pass")]
    [InlineData("release", "patch", "blocked")]
    [InlineData("release-preview", "tour", "blocked")]
    [InlineData("release-preview", "patch", "pass")]
    public async Task Release_notes_are_checked_again_after_rework(string name, string kind, string verdict)
    {
        await using var factory = new TestFactory();
        var root = ProjectWorkflows();
        var workflow = WorkflowFiles.Load(Path.Combine(root, name), null, factory.Core.SharedWorkflowsRoot, root);
        var release = name == "release";
        Assert.Equal("inventory", Assert.Single(workflow.Connections, c => c.From == (release ? "gates" : "preflight") && c.Port == "pass").To);
        if (release)
        {
            var tag = Assert.Single(workflow.Connections, c => c.To == "tag");
            Assert.Equal(("approval", "release"), (tag.From, tag.Port));
            Assert.Equal("notes", Assert.Single(workflow.Connections, c => c.From == "approval" && c.Port == "rework").To);
        }
        Assert.Equal("failed", Assert.Single(workflow.Connections, c => c.From == "inventory" && c.Port == "blocked").To);

        // Only exercise the editorial part. Never run the repository commands, tag or push in a test.
        string[] ids = ["inventory", "notes", "audit", "approval", "failed", "stopped"];
        var editorial = workflow with
        {
            Worktree = false, DefaultModelProfile = null,
            Blocks = workflow.Blocks.Where(b => ids.Contains(b.Id)).ToArray(),
            Connections = [new("start", "next", "inventory"), .. workflow.Connections.Where(c => ids.Contains(c.From) && c.To != "tag")]
        };
        string[] answers = ["ready", kind, "rework", kind, verdict];
        var turn = 0;
        factory.Alta.Answer = _ =>
        {
            var index = turn++;
            return TestFactory.Result(answers[index], $"evidence-{index}");
        };
        var request = factory.Request(name) with { Inputs = new() { ["version"] = "0.3.0" } };
        var run = await factory.Core.Engine.Start(editorial, request, "alta-1");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished || r.Waiting.Contains("approval"), "the audit decides");
        var prompts = factory.Alta.Sent.Select(s => s.Request.Prompt).ToArray();
        Assert.Equal(5, prompts.Length);
        Assert.Contains("evidence-0", prompts[1]);
        Assert.Contains("evidence-1", prompts[2]);
        Assert.Contains("evidence-2", prompts[3]);
        Assert.Contains("evidence-3", prompts[4]);
        if (release && verdict == "pass") Assert.Contains("approval", run.Waiting);
        else Assert.Equal(verdict == "blocked" ? "failed" : "success", run.Outcome);
    }

    [Fact]
    public void Every_sample_and_project_workflow_resolves_without_a_legacy_exception()
    {
        using var project = new ExampleProject();
        var folders = Directory.GetDirectories(project.Workflows).Order().ToArray();
        Assert.NotEmpty(folders);
        var used = new HashSet<string>();
        foreach (var folder in folders)
        {
            var (read, errors, _, _) = WorkflowFiles.Read(folder, null, project.Shared, project.Workflows);
            Assert.True(errors.Length == 0, $"{Path.GetFileName(folder)} has errors: {string.Join("; ", errors.Select(e => e.En))}");
            var workflow = WorkflowFiles.Load(folder, null, project.Shared, project.Workflows);
            Assert.NotEmpty(workflow.Blocks);
            Assert.Null(WorkflowFormatsPolicy.StartFault(workflow));
            foreach (var b in read.Blocks.Where(b => b.Use != null))
            {
                Assert.False(string.IsNullOrWhiteSpace(b.UseVersion), $"{b.Id} has no preset version");
                used.Add(b.Use!);
            }
        }
        // Every example preset is used by an example, and each reads without fault.
        var presets = Presets.List(Presets.ForProject(project.Directory, project.Shared));
        Assert.Equal(["implement", "improve", "plan", "publish", "retrospect", "review", "summarize", "triage"], presets.Select(p => p.Name).Order());
        Assert.Equal(presets.Select(p => p.Name).Order(), used.Order());
        var workflows = ProjectWorkflows();
        foreach (var folder in Directory.GetDirectories(workflows))
        {
            if (!File.Exists(Path.Combine(folder, "workflow.json"))) continue;
            // The project workflows use the shipped presets as shared defaults.
            var workflow = WorkflowFiles.Load(folder, null, project.Workflows, workflows);
            Assert.NotEmpty(workflow.Blocks);
            Assert.Null(WorkflowFormatsPolicy.StartFault(workflow));
        }
    }

    [Theory]
    [InlineData("issue-to-merge", true)]
    [InlineData("bugfix", false)]
    [InlineData("feature", false)]
    public async Task Packaged_gate_rework_supplies_only_public_details_to_the_next_implementation_turn(string name, bool sample)
    {
        await using var factory = new TestFactory();
        using var example = new ExampleProject();
        var directory = sample ? example.Workflows : ProjectWorkflows();
        var shipped = WorkflowFiles.Load(Path.Combine(directory, name), null, sample ? example.Shared : example.Workflows, directory);
        foreach (var profile in new[] { "analyze", "build", "review", "routine" })
            await factory.Core.Models.Save(new(profile, "fake:model", null, null), null);
        var qualityGates = shipped.ResolvedFlows!["gates"];
        Assert.Equal(4, shipped.Version);
        Assert.Equal(4, qualityGates.Definition.Version);
        Assert.Equal(new[] { "detail", "summary" }, qualityGates.Definition.Block("fail").Returns!.Keys.Order());
        Assert.Equal("summary", Assert.Single(qualityGates.Definition.Block("pass").Returns!).Key);
        // Keep the shipped caller, ports and return contract. The two fixture commands cannot
        // install, run CI or access GitHub. Stop before publishing or any approval.
        var child = qualityGates.Definition with
        {
            Blocks = qualityGates.Definition.Blocks.Select(b => b.Type != "checks" ? b : b with
            {
                Checks = [
                    new CheckDefinition { Name = "setup", Command = "echo PRIVATE_PASS_OUTPUT" },
                    new CheckDefinition { Name = "fixture-test", Command = TestShell.Of(
                        "test -f fixed || { echo public-test-failure >&2; exit 1; }",
                        "if not exist fixed (echo public-test-failure 1>&2 & exit /b 1) else (exit /b 0)") }
                ]
            }).ToArray()
        };
        var workflow = shipped with
        {
            Worktree = false,
            ResolvedFlows = new(shipped.ResolvedFlows) { ["gates"] = qualityGates with { Definition = child } }
        };
        var implementations = 0;
        factory.Alta.Answer = request =>
        {
            if (request.Title.Contains(" · triage · ", StringComparison.Ordinal)) return TestFactory.Result(name == "bugfix" ? "fix" : "build");
            if (!request.Title.Contains(" · implement · ", StringComparison.Ordinal)) return null;
            if (Interlocked.Increment(ref implementations) == 2) File.WriteAllText(factory.File("fixed"), "fixture fix");
            return TestFactory.Result("next");
        };
        var source = new RunSource("issue", "11", "Fixture", "https://example.invalid/issues/11", null, [], []);
        var run = await factory.Core.Engine.Start(workflow, factory.Request(name) with { Source = source }, "alta-1");
        var ready = await factory.Until(run.Id, current => current.Status == RunStatus.Blocked || current.Blocks.Any(b => b.Block == "gates" && b.Port == "pass"),
            "a new gate attempt passes after rework");
        Assert.NotEqual(RunStatus.Blocked, ready.Status);
        var gates = ready.Blocks.Where(b => b.Block == "gates").OrderBy(b => b.Round).ToArray();
        Assert.Equal(new[] { "fail", "pass" }, gates.Select(b => b.Port));
        using var failure = JsonDocument.Parse(gates[0].Output!);
        Assert.Contains("fixture-test", failure.RootElement.GetProperty("summary").GetString());
        Assert.Contains("public-test-failure", failure.RootElement.GetProperty("detail").GetString());
        Assert.DoesNotContain("PRIVATE_PASS_OUTPUT", gates[0].Output);
        Assert.False(failure.RootElement.TryGetProperty("checks", out _));
        Assert.False(failure.RootElement.TryGetProperty("revision", out _));
        var second = Assert.Single(factory.Alta.Sent, s => s.Request.Title.Contains(" · implement · ", StringComparison.Ordinal) &&
            s.Request.Prompt.Contains("You run in round 2", StringComparison.Ordinal));
        Assert.Contains("public-test-failure", second.Request.Prompt);
        Assert.DoesNotContain("PRIVATE_PASS_OUTPUT", second.Request.Prompt);
        Assert.Equal(2, implementations);
        Assert.DoesNotContain(factory.Alta.Sent, s => s.Request.Title.Contains(" · publish · ", StringComparison.Ordinal));
    }
}
