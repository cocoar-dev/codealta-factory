using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// A run keeps the workflow it started with: it says when the workflow reads otherwise now, so that a person knows a
// new run, not this one, has the change.
public class WorkflowChangeTests
{
    private static readonly string[] Connections = ["start.next -> check", "check.pass -> hold", "check.fail -> end", "hold.go -> end"];

    [Fact]
    public async Task A_run_on_its_way_says_when_its_workflow_has_changed_since_it_started()
    {
        await using var factory = new TestFactory();
        factory.Workflow("hold", [Command("check", "echo first"), Wait("hold", "go")], Connections);
        var run = await factory.Core.Engine.Start(await factory.Core.LoadWorkflow("projects/test/hold", factory.Project), factory.Request("hold"), "alta-1");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Block == "hold" && b.Status == BlockStatus.Waiting), "the run waits for the decision");
        Assert.False(await factory.Core.WorkflowChanged(run.Id));

        // A run kept by an older service, which wrote fields it works out, such as questionLabel, has not changed.
        await using (var db = factory.Core.Store.Open())
        {
            var row = db.Runs.Single(r => r.Id == run.Id);
            row.Definition = row.Definition.Insert(1, "\"questionLabel\":\"needs-info\",");
            await db.SaveChangesAsync();
        }
        Assert.False(await factory.Core.WorkflowChanged(run.Id));

        var file = Path.Combine(factory.Project, ".alta", "factory", "workflows", "hold", "workflow.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
        json["blocks"]![0]!["label"] = "Build";
        json["blocks"]![0]!["description"] = "Visible only on the card";
        json["blocks"]![0]!["appearance"] = System.Text.Json.Nodes.JsonNode.Parse("""{"width":300,"height":150,"color":"blue","icon":"bot"}""");
        var edge = json["connections"]![0]!;
        edge["fromSide"] = "bottom";
        edge["fromOffset"] = 0.3;
        edge["waypoints"] = System.Text.Json.Nodes.JsonNode.Parse("[[80,120],[200,120]]");
        File.WriteAllText(file, json.ToJsonString());
        Assert.False(await factory.Core.WorkflowChanged(run.Id));

        // The command of the check changes while the run waits.
        factory.Workflow("hold", [Command("check", "echo second"), Wait("hold", "go")], Connections);
        Assert.True(await factory.Core.WorkflowChanged(run.Id));

        // A workflow that no longer loads has changed too.
        File.WriteAllText(Path.Combine(factory.Project, ".alta", "factory", "workflows", "hold", "workflow.json"), "{ not json");
        Assert.True(await factory.Core.WorkflowChanged(run.Id));

        // Once the run has ended, there is nothing to tell.
        await factory.Core.Engine.Decide(run.Id, "hold", "go", null, by: Person);
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");
        Assert.False(await factory.Core.WorkflowChanged(run.Id));
    }
}
