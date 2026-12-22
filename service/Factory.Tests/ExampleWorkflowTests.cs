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

    // A project with the samples installed in it: the workflows to .alta/factory/workflows and the presets to
    // .alta/factory/agents. Its shared root is empty, so only the project counts.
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
    public void Every_example_workflow_loads_without_errors_and_its_presets_are_resolved()
    {
        using var project = new ExampleProject();
        var folders = Directory.GetDirectories(project.Workflows).Order().ToArray();
        Assert.NotEmpty(folders);
        foreach (var folder in folders)
        {
            var (_, errors, _, _) = WorkflowFiles.Read(folder, null, project.Shared, project.Workflows);
            Assert.True(errors.Length == 0, $"{Path.GetFileName(folder)} has errors: {string.Join("; ", errors.Select(e => e.En))}");
            var expanded = WorkflowFiles.Load(folder, null, project.Shared, project.Workflows);
            Assert.NotEmpty(expanded.Blocks);
            Assert.All(expanded.Blocks.Where(b => b.Use != null), b => Assert.False(string.IsNullOrWhiteSpace(b.UseVersion), $"{b.Id} has no preset version"));
        }
        // Every example preset is used by an example, and each reads without fault.
        var presets = Presets.List(Presets.ForProject(project.Directory, project.Shared));
        Assert.Equal(["implement", "improve", "plan", "publish", "retrospect", "review", "summarize", "triage"], presets.Select(p => p.Name).Order());
        var used = folders.SelectMany(folder => WorkflowFiles.Load(folder, null, project.Shared, project.Workflows).Blocks).Select(b => b.Use).OfType<string>().ToHashSet();
        Assert.Equal(presets.Select(p => p.Name).Order(), used.Order());
    }
}
