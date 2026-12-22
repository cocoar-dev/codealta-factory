using System.Text.Json;
using System.Text.Json.Nodes;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// Cross-project workflows under shared/<name> and subflow resolution across project and shared folders.
public class SharedWorkflowTests
{
    private static object Flow(string id, string flow, params string[] ports) => new { id, type = "flow", flow, ports };
    private static object Exit(string id) => new { id, type = "exit" };

    private static void WriteWorkflow(string root, string name, object[] blocks, string[] connections)
    {
        var folder = Path.Combine(root, name);
        Directory.CreateDirectory(folder);
        var definition = new JsonObject
        {
            ["version"] = 4,
            ["blocks"] = JsonSerializer.SerializeToNode(blocks),
            ["connections"] = JsonSerializer.SerializeToNode(connections.Select(c => c.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Select(p => new { from = p[0].Split('.')[0], port = p[0].Split('.')[1], to = p[2] }))
        };
        File.WriteAllText(Path.Combine(folder, "workflow.json"), definition.ToJsonString());
    }

    [Fact]
    public async Task A_shared_workflow_can_be_saved_listed_loaded_and_run_in_a_project()
    {
        await using var factory = new TestFactory();
        var shared = factory.Core.SharedWorkflowsRoot;
        var json = JsonSerializer.Serialize(new
        {
            version = 2,
            displayName = "Shared lint",
            blocks = new[] { Command("check", "echo shared-ok") },
            connections = new[]
            {
                new { from = "start", port = "next", to = "check" },
                new { from = "check", port = "pass", to = "end" }
            }
        });
        var saved = WorkflowFiles.Save(factory.Project, "shared/lint", json, "", null, shared);
        Assert.Empty(saved.Errors);
        Assert.Contains("shared/lint", WorkflowFiles.AllNames(factory.Project, shared));

        var loaded = WorkflowFiles.Load(WorkflowFiles.Folder("shared/lint", factory.Project, shared), null, shared);
        var run = await factory.Core.Engine.Start(loaded, new Factory.Contracts.StartRunRequest("shared/lint", "project-1", factory.Project, "check repo"), "alta-1");
        var finished = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "shared workflow finishes");
        Assert.Equal("pass", finished.Blocks.Single().Port);
    }

    [Fact]
    public async Task A_project_workflow_uses_a_shared_subflow_and_can_override_it_locally()
    {
        await using var factory = new TestFactory();
        var shared = factory.Core.SharedWorkflowsRoot;
        WriteWorkflow(shared, "quality-gates",
            [Command("build", "echo from-shared"), Exit("pass"), Exit("fail")],
            ["start.next -> build", "build.pass -> pass", "build.fail -> fail"]);
        factory.Workflow("bugfix",
            [Command("fix", "echo fixed"), Flow("gates", "quality-gates", "pass", "fail")],
            ["start.next -> fix", "fix.pass -> gates", "gates.pass -> end", "gates.fail -> fix"]);

        // Without local quality-gates, falls back to shared.
        var expanded = WorkflowFiles.Load(WorkflowFiles.Folder("projects/test/bugfix", factory.Project, shared), null, shared);
        Assert.Equal("shared/quality-gates", expanded.ResolvedFlows!["gates"].Source);
        Assert.Equal("echo from-shared", expanded.ResolvedFlows["gates"].Definition.Block("build").Command);

        // Local quality-gates overrides the shared one when referenced without "shared/".
        factory.Workflow("quality-gates",
            [Command("build", "echo from-project"), Exit("pass"), Exit("fail")],
            ["start.next -> build", "build.pass -> pass", "build.fail -> fail"]);
        var overridden = WorkflowFiles.Load(WorkflowFiles.Folder("projects/test/bugfix", factory.Project, shared), null, shared);
        Assert.Equal("quality-gates", overridden.ResolvedFlows!["gates"].Source);
        Assert.Equal("echo from-project", overridden.ResolvedFlows["gates"].Definition.Block("build").Command);

        // Explicit "shared/quality-gates" still targets the shared copy.
        factory.Workflow("explicit",
            [Command("fix", "echo fixed"), Flow("gates", "shared/quality-gates", "pass", "fail")],
            ["start.next -> fix", "fix.pass -> gates", "gates.pass -> end", "gates.fail -> fix"]);
        var explicitShared = WorkflowFiles.Load(WorkflowFiles.Folder("projects/test/explicit", factory.Project, shared), null, shared);
        Assert.Equal("shared/quality-gates", explicitShared.ResolvedFlows!["gates"].Source);
        Assert.Equal("echo from-shared", explicitShared.ResolvedFlows["gates"].Definition.Block("build").Command);
    }
}
