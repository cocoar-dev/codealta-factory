using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// Agent presets: special agent blocks kept once, used with "use", and kept by a run at the version it started with.
public class PresetTests
{
    private static string Local(TestFactory factory) => Path.Combine(factory.Project, ".alta", "factory", "agents");
    private static string Shared(TestFactory factory) => Path.Combine(Path.GetDirectoryName(factory.Core.SharedWorkflowsRoot)!, "agents");

    private static void Preset(string root, string name, string text)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, name + ".md"), text);
    }

    private const string Triage = """
        ---
        displayName: Triage
        description: Reproduces the bug and states acceptance criteria.
        ports: next, unclear
        outputs: criteria, affected
        tier: standard
        report: true
        ---
        Reproduce the reported problem in the code.
        """;

    private static object Uses(string id, string use, string? prompt = null, object? more = null) =>
        more == null ? new { id, type = "agent", use, prompt } : more;

    [Fact]
    public async Task A_workflow_and_a_preset_with_a_byte_order_mark_are_read_as_without()
    {
        await using var factory = new TestFactory();
        var bom = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        Directory.CreateDirectory(Local(factory));
        File.WriteAllText(Path.Combine(Local(factory), "triage.md"), Triage.Replace("\n", "\r\n"), bom);
        factory.Workflow("fix", [Uses("triage", "triage")], ["start.next -> triage", "triage.next -> end", "triage.unclear -> end"]);
        var file = Path.Combine(factory.Project, ".alta", "factory", "workflows", "fix", "workflow.json");
        File.WriteAllText(file, File.ReadAllText(file), bom);

        var triage = factory.Load("fix").Block("triage");
        Assert.Equal("standard", triage.Tier);
        Assert.Equal(["next", "unclear"], triage.Ports!);
    }

    [Fact]
    public async Task A_field_of_a_block_from_a_preset_is_one_the_preset_declares()
    {
        await using var factory = new TestFactory();
        Preset(Local(factory), "triage", Triage);
        factory.Workflow("fix", [Uses("triage", "triage"), new { id = "post", type = "comment", body = "{triage.criteria} {triage.summary} {triage.steps}" }],
            ["start.next -> triage", "triage.next -> post", "triage.unclear -> end", "post.next -> end"]);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("fix")).Message;
        Assert.Contains("post: {triage.steps}: the result of 'triage' has no field 'steps' (it has summary, criteria, affected)", errors);
        Assert.DoesNotContain("triage.criteria", errors);
        // The fields come from the preset, never from the file.
        Assert.DoesNotContain("outputs", File.ReadAllText(Path.Combine(factory.Project, ".alta", "factory", "workflows", "fix", "workflow.json")));
    }

    [Fact]
    public async Task A_block_that_uses_a_preset_is_made_whole_from_it_and_keeps_what_it_sets_itself()
    {
        await using var factory = new TestFactory();
        Preset(Local(factory), "triage", Triage);
        factory.Workflow("fix", [Uses("triage", "triage", "Also look at the iOS app."), new { id = "review", type = "agent", use = "triage", tier = "complex", ports = new[] { "next" } }],
            ["start.next -> triage", "triage.next -> review", "triage.unclear -> end", "review.next -> end"]);

        var definition = factory.Load("fix");
        var triage = definition.Block("triage");
        Assert.Equal("agent", triage.Type);
        Assert.Equal("Reproduce the reported problem in the code.\n\nBesides the summary, your result block has the fields: criteria, affected.\n\nAdditionally for this workflow:\nAlso look at the iOS app.", triage.Prompt);
        Assert.Equal(["next", "unclear"], triage.Ports!);
        Assert.Equal(("standard", true, "triage"), (triage.Tier, triage.Report, triage.Use));
        Assert.Matches("^[0-9a-f]{12}$", triage.UseVersion);
        // What the block sets itself goes before the preset.
        var review = definition.Block("review");
        Assert.Equal(["next"], review.Ports!);
        Assert.Equal("complex", review.Tier);
    }

    [Fact]
    public async Task The_project_preset_goes_before_the_shared_one_and_shared_names_only_the_shared_one()
    {
        await using var factory = new TestFactory();
        Preset(Shared(factory), "triage", "Shared triage.");
        Preset(Local(factory), "triage", "Project triage.");
        factory.Workflow("fix", [Uses("local", "triage"), Uses("shared", "shared/triage")], ["start.next -> local", "local.next -> shared", "shared.next -> end"]);

        var definition = factory.Load("fix");
        Assert.Equal("Project triage.", definition.Block("local").Prompt);
        Assert.Equal("Shared triage.", definition.Block("shared").Prompt);
        // The editor offers each name once: the project's, which the shared one does not override.
        var offered = Presets.List(Presets.ForProject(factory.Project, factory.Core.SharedWorkflowsRoot));
        Assert.Equal(("triage", "project", "Project triage."), Assert.Single(offered) is var p ? (p.Name, p.Origin, p.Prompt) : default);
    }

    [Fact]
    public async Task A_missing_or_broken_preset_is_a_fault_with_its_file_and_line()
    {
        await using var factory = new TestFactory();
        Preset(Local(factory), "broken", "---\nports: next\ncolour: blue\n---\nDo it.");
        factory.Workflow("fix", [Uses("missing", "triage"), Uses("broken", "broken"), new { id = "script", type = "command", command = "true", use = "triage" }],
            ["start.next -> missing", "missing.next -> broken", "broken.next -> script", "script.pass -> end"]);

        var (_, errors, _, _) = WorkflowFiles.Read(Path.Combine(factory.Project, ".alta", "factory", "workflows", "fix"), null, factory.Core.SharedWorkflowsRoot);
        Assert.Contains(errors, e => e.En.StartsWith("missing: There is no preset 'triage'"));
        Assert.Contains(errors, e => e.En.Contains("broken.md:3: 'colour: blue' is no known field"));
        Assert.Contains(errors, e => e.En == "script: only an agent block uses a preset.");
        Assert.DoesNotContain(errors, e => e.En.Contains("enter what the agent is to do"));
    }

    [Fact]
    public async Task A_run_keeps_the_preset_it_started_with_and_a_new_run_gets_the_current_one()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = _ => "Which version?";
        Preset(Local(factory), "triage", "Triage, version A.");
        factory.Workflow("fix", [Uses("triage", "triage")], ["start.next -> triage", "triage.next -> end"]);
        var first = await factory.Start("fix");
        await factory.Until(first.Id, r => r.Blocks.Single().Status == BlockStatus.Asking, "the first run asks");

        Preset(Local(factory), "triage", "Triage, version B.");
        await factory.Restart();
        var kept = JsonSerializer.Deserialize<WorkflowDefinition>((await factory.Core.Engine.Get(first.Id, false)).Definition!, WorkflowDefinition.Json)!.Block("triage");
        Assert.Equal("Triage, version A.", kept.Prompt);
        Assert.Contains("Triage, version A.", factory.Alta.Sent.Last().Request.Prompt);

        var second = await factory.Start("fix");
        var current = JsonSerializer.Deserialize<WorkflowDefinition>((await factory.Core.Engine.Get(second.Id, false)).Definition!, WorkflowDefinition.Json)!.Block("triage");
        Assert.Equal("Triage, version B.", current.Prompt);
        Assert.NotEqual(kept.UseVersion, current.UseVersion);
    }

    [Fact]
    public async Task A_subflow_resolves_its_presets_in_the_project_that_uses_it()
    {
        await using var factory = new TestFactory();
        Preset(Local(factory), "review", "Review the change.");
        factory.Workflow("gates", [Uses("check", "review"), new { id = "ok", type = "exit" }], ["start.next -> check", "check.next -> ok"]);
        factory.Workflow("fix", [new { id = "gates", type = "flow", flow = "gates", ports = new[] { "ok" } }], ["start.next -> gates", "gates.ok -> end"]);

        Assert.Equal("Review the change.", factory.Load("fix").Block("gates.check").Prompt);
    }
}
