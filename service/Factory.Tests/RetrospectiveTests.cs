using System.Diagnostics;
using System.Text.Json.Nodes;
using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// The sample workflow retrospective, from the counts of the runs of a workflow to a change of it that waits for a
// person: its scripts count and check without a model, its agents are played here.
public class RetrospectiveTests
{
    private static string Samples()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "plugin", "factory", "samples"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "plugin", "factory", "samples");
    }

    private static void Git(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "git " + string.Join(' ', arguments) + ": " + process.StandardError.ReadToEnd());
    }

    private static void Install(TestFactory factory)
    {
        var installed = Path.Combine(factory.Project, ".alta", "factory");
        Directory.CreateDirectory(Path.Combine(installed, "workflows", "retrospective"));
        Directory.CreateDirectory(Path.Combine(installed, "agents"));
        foreach (var file in Directory.GetFiles(Path.Combine(Samples(), "workflows", "retrospective")))
            File.Copy(file, Path.Combine(installed, "workflows", "retrospective", Path.GetFileName(file)));
        foreach (var file in Directory.GetFiles(Path.Combine(Samples(), "agents"))) File.Copy(file, Path.Combine(installed, "agents", Path.GetFileName(file)));
    }

    [Fact]
    public async Task A_retrospective_ends_without_a_decision_when_there_is_nothing_it_can_change()
    {
        await using var factory = new TestFactory();
        Install(factory);
        factory.Workflow("work", [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        var worked = await factory.Start("work");
        await factory.Until(worked.Id, r => r.Status == RunStatus.Finished, "a run of the workflow finishes");
        // The agents find something, and the files of the workflow are not in the worktree, as when the repository does not hold them.
        factory.Alta.Answer = request => request.Title.Split(" · ")[^2] == "diagnose"
            ? "Read.\n```json\n{\"port\": \"findings\", \"summary\": \"One finding.\", \"findings\": \"1. Something repeats.\"}\n```"
            : "Nothing to change here.\n```json\n{\"port\": \"next\", \"summary\": \"Unchanged.\", \"changes\": \"The files are not in the worktree.\"}\n```";

        var run = await factory.Core.Engine.Start(factory.Load("retrospective"), factory.Request("retrospective", "Weekly retrospective") with { Inputs = new() { ["workflow"] = "work" } }, "alta-1");
        run = await factory.Until(run.Id, r => r.Status is RunStatus.Finished or RunStatus.Blocked, "the retrospective ends");
        Assert.True(run.Status == RunStatus.Finished, run.Error?.En);
        Assert.Equal("nothing", run.Blocks.Single(b => b.Block == "check").Port);
        Assert.DoesNotContain(run.Blocks, b => b.Block is "decide" or "commit" or "publish");
    }

    [Fact]
    public async Task A_retrospective_counts_the_runs_prepares_a_change_and_waits_for_a_person()
    {
        await using var factory = new TestFactory();
        Install(factory);
        var installed = Path.Combine(factory.Project, ".alta", "factory");

        // The workflow it looks at: its review sends the work back once in every run.
        factory.Workflow("work", [Agent("implement", "Do it."), Agent("review", "Check it.", "pass", "rework")],
            ["start.next -> implement", "implement.next -> review", "review.rework -> implement", "review.pass -> end"]);
        var reviews = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        string? worktree = null;
        var prompts = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        Exception? played = null;
        factory.Alta.Answer = request =>
        {
            try { return Play(request); }
            catch (Exception error) { played = error; throw; }
        };
        string? Play(AgentRequest request)
        {
            var block = request.Title.Split(" · ")[^2];
            prompts[block] = request.Followup ?? request.Prompt;
            switch (block)
            {
                case "review": return Result(reviews.AddOrUpdate(request.Title, 1, (_, n) => n + 1) == 1 ? "rework" : "pass");
                case "implement": return Result("next");
                case "diagnose":
                    return "Read.\n```json\n{\"port\": \"findings\", \"summary\": \"One finding.\", \"findings\": \"1. review sends implement back in 3 of 3 runs.\"}\n```";
                case "prepare":
                    // What the agent does in the worktree of the run: one sentence in the task of implement, and the note.
                    worktree ??= Directory.Exists(request.Worktree) ? request.Worktree : throw new InvalidOperationException("The agent has no worktree: '" + request.Worktree + "'.");
                    if (!Directory.Exists(Path.Combine(worktree, ".git")))
                    {
                        Git(worktree, "init", "-q");
                        foreach (var (name, value) in new[] { ("user.name", "Test"), ("user.email", "test@example.invalid"), ("commit.gpgsign", "false") }) Git(worktree, "config", name, value);
                        var copy = Path.Combine(worktree, ".alta", "factory", "workflows", "work");
                        Directory.CreateDirectory(copy);
                        File.Copy(Path.Combine(installed, "workflows", "work", "workflow.json"), Path.Combine(copy, "workflow.json"));
                    }
                    var file = Path.Combine(worktree, ".alta", "factory", "workflows", "work", "workflow.json");
                    // In its first round the change breaks the workflow, and the check sends it back.
                    File.WriteAllText(file, request.Followup == null
                        ? File.ReadAllText(file).Replace("\"Do it.\"", "\"Do it, and write a test.\"").Replace("\"to\":\"end\"", "\"to\":\"nowhere\"")
                        : File.ReadAllText(file).Replace("\"to\":\"nowhere\"", "\"to\":\"end\""));
                    File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "CHANGES.md"), "- implement writes a test. Watch: rework from review, over 10 runs.\n");
                    return "Done.\n```json\n{\"port\": \"next\", \"summary\": \"Changed.\", \"changes\": \"One sentence in implement.\"}\n```";
                case "publish": return "Done.\n```json\n{\"port\": \"next\", \"summary\": \"Pushed.\", \"pullRequest\": \"https://example.invalid/pr/1\", \"head\": \"abc\"}\n```";
                default: return "What the decision is about.";
            }
        }
        foreach (var task in new[] { "First", "Second", "Third" })
        {
            var worked = await factory.Start("work", task);
            await factory.Until(worked.Id, r => r.Status == RunStatus.Finished, "a run of the workflow finishes");
        }

        var definition = factory.Load("retrospective");
        var run = await factory.Core.Engine.Start(definition, factory.Request("retrospective", "Weekly retrospective") with { Inputs = new() { ["workflow"] = "work" } }, "alta-1");
        run = await factory.Until(run.Id, r => r.Waiting.Contains("decide") || r.Status == RunStatus.Blocked || played != null, "the retrospective waits for the decision");
        Assert.Null(played);
        Assert.True(run.Status == RunStatus.Running, run.Error?.En);

        // The counts reached the agent that diagnoses: three runs, three ways back from the review.
        var counted = JsonNode.Parse(run.Blocks.Single(b => b.Block == "collect").Output!)!["stats"]!;
        Assert.Equal(3, counted["counts"]!["runs"]!.GetValue<int>());
        Assert.Equal(3, counted["rework"]!.AsArray().Single()!["runs"]!.GetValue<int>());
        Assert.Contains("\"rework\"", prompts["diagnose"]);
        // The check without a model sent the broken change back once, and the person sees the change that passed it.
        Assert.Equal(["fail", "pass"], run.Blocks.Where(b => b.Block == "check").Select(b => b.Port));
        var diff = JsonNode.Parse(run.Blocks.Single(b => b.Block == "diff").Output!)!["stdout"]!.GetValue<string>();
        Assert.Contains("Do it, and write a test.", diff);
        Assert.Contains("CHANGES.md", diff);

        // Only a person lets the change go on.
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Decide(run.Id, "decide", "approve", null, by: new RunOrigin("agent", "session-of-the-run")));
        await factory.Core.Engine.Decide(run.Id, "decide", "approve", null, by: new RunOrigin("canvas"));
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the change is published");
        Assert.Equal("next", run.Blocks.Single(b => b.Block == "publish").Port);
        // What was approved is what was committed, without an agent: the index as the person saw it.
        Assert.Equal("pass", run.Blocks.Single(b => b.Block == "commit").Port);
        Assert.Contains("Retrospective of work", JsonNode.Parse(run.Blocks.Single(b => b.Block == "commit").Output!)!["stdout"]!.GetValue<string>());
        Assert.Contains(run.Events!, e => e is { Kind: "decide", Detail: "approve", By.Kind: "canvas" });
    }
}
