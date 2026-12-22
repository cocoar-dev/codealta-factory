using System.Text.Json;
using System.Text.Json.Nodes;
using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class SubflowContractTests
{
    [Fact]
    public async Task Repeated_calls_freeze_a_recursive_local_contract_and_only_publish_the_selected_exit()
    {
        await using var factory = new TestFactory();
        var presets = Directory.CreateDirectory(Path.Combine(factory.Project, ".alta", "factory", "agents")).FullName;
        var preset = Path.Combine(presets, "inspect.md");
        File.WriteAllText(preset, "Frozen inspection prompt");
        factory.Workflow("leaf", new { questionsOnSource = true },
            [new { id = "inspect", use = "inspect", source = "summary", reads = Array.Empty<string>() },
                Script("collect"), new { id = "out", type = "exit", returns = new { details = "{collect.items}", caption = "Suite {input.suite}", empty = "{collect.nil}" } },
                new { id = "fail", type = "exit" }],
            ["start.next -> inspect", "inspect.next -> collect", "collect.next -> out", "collect.fail -> fail"],
            ("collect.ts", "export const result = {port: 'next', output: {items: ['internal'], nil: null}};"));
        // Add the leaf's own declaration, so the two callers pass it explicitly rather than inheriting anything.
        var leafFile = Source(factory, "leaf");
        var leafJson = JsonNode.Parse(File.ReadAllText(leafFile))!;
        leafJson["inputs"] = JsonNode.Parse("""[{"name":"suite","required":true,"choices":["smoke","full"]},{"name":"mode","default":"safe"}]""");
        File.WriteAllText(leafFile, leafJson.ToJsonString());

        factory.Workflow("middle", new { inputs = new[] { new { name = "suite", required = true } } },
            [new { id = "inspect", type = "flow", flow = "leaf", ports = new[] { "out", "fail" }, arguments = new { suite = "{input.suite}" } },
                new { id = "out", type = "exit", returns = new { details = "{inspect.details}", caption = "{inspect.caption}" } },
                new { id = "fail", type = "exit" }],
            ["start.next -> inspect", "inspect.out -> out", "inspect.fail -> fail"]);
        factory.Workflow("top", new { questionsOnSource = false, inputs = new[] { new { name = "suite" }, new { name = "private-input" } } },
            [new { id = "inspect", type = "flow", flow = "middle", ports = new[] { "out", "fail" }, arguments = new { suite = "{input.suite}" } },
                new { id = "again", type = "flow", flow = "middle", ports = new[] { "out", "fail" }, arguments = new { suite = "full" } },
                new { id = "review", type = "agent", prompt = "Review.", reads = new[] { "inspect", "again" } }],
            ["start.next -> inspect", "inspect.out -> again", "inspect.fail -> end", "again.out -> review", "again.fail -> end", "review.next -> end"]);

        var snapshot = factory.Load("top");
        var frozen = JsonSerializer.Serialize(snapshot, WorkflowDefinition.Json);
        File.WriteAllText(preset, "Changed inspection prompt");
        var leafScript = Path.Combine(Path.GetDirectoryName(leafFile)!, "collect.ts");
        File.WriteAllText(leafScript, "export const result = {port: 'next'};");
        var original = JsonSerializer.Deserialize<WorkflowDefinition>(frozen, WorkflowDefinition.Json)!;
        Assert.Equal(["inspect", "again", "review"], original.Blocks.Select(b => b.Id));
        Assert.Equal(snapshot.Connections, original.Connections);
        Assert.Equal(["inspect", "again"], original.ResolvedFlows!.Keys);
        var middle = original.ResolvedFlows["inspect"].Definition;
        var leaf = middle.ResolvedFlows!["inspect"].Definition;
        Assert.Equal("leaf", middle.ResolvedFlows["inspect"].Source);
        Assert.Equal(leaf.Block("inspect").UseVersion, original.ResolvedFlows["again"].Definition.ResolvedFlows!["inspect"].Definition.Block("inspect").UseVersion);
        Assert.NotEqual(leaf.Block("inspect").UseVersion, factory.Load("top").ResolvedFlows!["inspect"].Definition.ResolvedFlows!["inspect"].Definition.Block("inspect").UseVersion);
        Assert.Contains("Frozen inspection prompt", leaf.Block("inspect").Prompt);
        Assert.Equal("summary", leaf.Block("inspect").Source);
        Assert.False(leaf.QuestionsOnSource);
        Assert.Contains("internal", leaf.Block("collect").Script);
        Assert.Null(WorkflowFiles.Read(SourceFolder(factory, "top"), sharedRoot: factory.Core.SharedWorkflowsRoot).Definition.ResolvedFlows);

        Dictionary<string, string> parentInputs = new() { ["suite"] = "smoke", ["private-input"] = "parent-secret" };
        var middleInputs = Subflows.Bind(original.Block("inspect"), middle, name => Placeholders.ContractValue(original, name, parentInputs, new Dictionary<string, string>()));
        var childInputs = Subflows.Bind(middle.Block("inspect"), leaf, name => Placeholders.ContractValue(middle, name, middleInputs, new Dictionary<string, string>()));
        Assert.Equal(new Dictionary<string, string> { ["suite"] = "smoke", ["mode"] = "safe" }, childInputs);
        Dictionary<string, string> local = new() { ["collect"] = """{"items":[{"ok":true}],"nil":null,"token":"child-secret"}""" };
        JsonElement? ChildValue(string name) => Placeholders.ContractValue(leaf, name, childInputs, local);
        Assert.Null(Placeholders.ContractValue(leaf, "input.private-input", parentInputs, local));
        var childResult = Subflows.Publish(leaf.Block("out"), ChildValue);
        Assert.Equal(JsonValueKind.Array, childResult.GetProperty("details").ValueKind);
        Assert.Equal("Suite smoke", childResult.GetProperty("caption").GetString());
        Assert.Equal(JsonValueKind.Null, childResult.GetProperty("empty").ValueKind);
        Assert.Equal("{}", Subflows.Publish(leaf.Block("fail"), ChildValue).GetRawText());
        Assert.Throws<FactoryException>(() => Subflows.Publish(leaf.Block("out"), _ => null));
        Assert.Throws<WorkflowException>(() => Subflows.Bind(middle.Block("inspect"), leaf, _ => JsonSerializer.SerializeToElement("bad-suite")));

        var outward = Subflows.Publish(middle.Block("out"), name => Placeholders.ContractValue(middle, name, middleInputs,
            new Dictionary<string, string> { ["inspect"] = childResult.GetRawText() }));
        Assert.Equal("""{"details":[{"ok":true}],"caption":"Suite smoke"}""", outward.GetRawText());
        Dictionary<string, string> visible = new() { ["inspect"] = outward.GetRawText() };
        Assert.Null(Placeholders.ContractValue(original, "inspect.collect.token", parentInputs, visible));
        visible["collect"] = local["collect"];
        Assert.Null(Placeholders.ContractValue(original, "collect.token", parentInputs, visible));
    }

    [Theory]
    [InlineData("unknown", "smoke", "{call.summary}", "unknown argument")]
    [InlineData("suite", "wrong", "{call.summary}", "is one of")]
    [InlineData("suite", "", "{call.summary}", "required argument")]
    [InlineData("suite", "{after.stdout}", "{call.summary}", "cannot produce an output before")]
    [InlineData("suite", "smoke", "{call.check.stdout}", "not a public return")]
    public async Task Invalid_contract_references_are_rejected(string argument, string value, string body, string error)
    {
        await using var factory = new TestFactory();
        factory.Workflow("inner", new { inputs = new[] { new { name = "suite", required = true, choices = new[] { "smoke" } } } },
            [Command("check", "echo private"), new { id = "done", type = "exit", returns = new { summary = "{check.stdout}" } }],
            ["start.next -> check", "check.pass -> done"]);
        factory.Workflow("outer", [new { id = "call", type = "flow", flow = "inner", ports = new[] { "done" }, arguments = new Dictionary<string, string> { [argument] = value } },
                Command("after", "echo ok"), new { id = "explain", type = "comment", body }],
            ["start.next -> call", "call.done -> after", "after.pass -> explain", "explain.next -> end"]);
        Assert.Contains(error, Assert.Throws<WorkflowException>(() => factory.Load("outer")).Message);
    }

    [Fact]
    public async Task The_check_names_both_endpoints_of_a_nested_lock_and_rejects_private_reads()
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [new { id = "work", type = "command", command = "echo test", @lock = "other" }, Exit()],
            ["start.next -> work", "work.pass -> done"]);
        factory.Workflow("middle", [Call("child", "leaf"), Exit()], ["start.next -> child", "child.done -> done"]);
        factory.Workflow("outer", [new { id = "owner", type = "flow", flow = "middle", ports = new[] { "done" }, @lock = "root", timeout = "00:20:00" },
            new { id = "review", type = "agent", prompt = "Review.", reads = new[] { "owner.child" } }],
            ["start.next -> owner", "owner.done -> review", "review.next -> end"]);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("outer")).Message;
        Assert.Contains("owner/child/work: lock 'other' is inside the lock at 'owner'", errors);
        Assert.Contains("'reads' names 'owner.child'", errors);
    }

    [Fact]
    public async Task Start_restart_and_continue_refuse_legacy_or_unresolved_calls_before_changing_runs()
    {
        await using var factory = new TestFactory();
        factory.Workflow("inner", [Exit()], ["start.next -> done"]);
        factory.Workflow("release", new { version = 3 }, [Wait("old", "approve")], ["start.next -> old", "old.approve -> end"]);
        var prior = await factory.Start("release");
        var request = factory.Request("release");

        foreach (var version in new[] { 3, 4 })
        {
            factory.Workflow("release", new { version }, [Call("check", "inner")], ["start.next -> check", "check.done -> end"]);
            var definition = WorkflowFiles.Read(SourceFolder(factory, "release")).Definition;
            var expected = version == 4 ? "not fully resolved" : "migrate";
            Assert.Contains(expected, (await Assert.ThrowsAsync<WorkflowException>(() =>
                factory.Core.Engine.Start(definition, request, "alta-1"))).Message);
            Assert.Contains(expected, (await Assert.ThrowsAsync<WorkflowException>(() => factory.Core.Engine.Restart(prior.Id, definition,
                request with { RestartOf = prior.Id }, "alta-1"))).Message);
            var preview = await factory.Core.Engine.ContinuePreview(prior.Id, request.Workflow, SourceFolder(factory, "release"), definition, [], migrate: true);
            Assert.Contains(preview.Faults, f => f.En.Contains(expected));
            Assert.Contains(expected, (await Assert.ThrowsAsync<WorkflowException>(() => factory.Core.Engine.Continue(
                new(prior.Id, request.Workflow, request.Task, preview.Confirmation, Migrate: true), definition, SourceFolder(factory, "release"), "alta-1"))).Message);
            Assert.Equal(prior.Id, Assert.Single(await factory.Core.Engine.List(request.Project)).Id);
            var unchanged = await factory.Core.Engine.Get(prior.Id, true);
            Assert.Equal(RunStatus.Running, unchanged.Status);
            Assert.Equal(["old"], unchanged.Waiting);
        }
    }

    [Fact]
    public async Task Save_does_not_change_the_format_and_discards_forged_snapshot_data()
    {
        await using var factory = new TestFactory();
        factory.Workflow("inner", [Exit()], ["start.next -> done"]);
        factory.Workflow("old", new { version = 3 }, [Call("check", "inner")], ["start.next -> check", "check.done -> end"]);
        var old = File.ReadAllText(Source(factory, "old"));
        var swapped = JsonNode.Parse(old)!;
        swapped["version"] = 4;
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Save(factory.Project, "old", swapped.ToJsonString(), null));
        Assert.Equal(old, File.ReadAllText(Source(factory, "old")));
        swapped["resolvedFlows"] = JsonNode.Parse("""{"check":{"source":"evil","definition":{"version":4}}}""");
        var saved = WorkflowFiles.Save(factory.Project, "draft", swapped.ToJsonString(), "", sharedRoot: factory.Core.SharedWorkflowsRoot);
        Assert.Empty(saved.Errors);
        Assert.DoesNotContain("resolvedFlows", File.ReadAllText(Source(factory, "draft")));
        Assert.Equal("inner", factory.Load("draft").ResolvedFlows!["check"].Source);

        var malformed = swapped.ToJsonString().Replace("\"flow\":\"inner\"", """ "flow":"inner", "arguments":{"suite":"one","suite":"two"} """);
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Save(factory.Project, "duplicate", malformed, ""));
        Assert.False(File.Exists(Source(factory, "duplicate")));
    }

    private static object Exit() => new { id = "done", type = "exit" };
    private static object Call(string id, string flow) => new { id, type = "flow", flow, ports = new[] { "done" } };
    private static string SourceFolder(TestFactory factory, string name) => WorkflowFiles.FolderOf(factory.Project, name);
    private static string Source(TestFactory factory, string name) => Path.Combine(SourceFolder(factory, name), "workflow.json");
}
