using Factory.Service;

namespace Factory.Tests;

public class DefinitionTests
{
    [Fact]
    public async Task A_workflow_folder_is_read_with_its_scripts()
    {
        await using var factory = new TestFactory();
        factory.Workflow("ok", [TestFactory.Script("review"), TestFactory.Command("lint", "echo ok")],
            ["start.next -> review", "review.next -> lint", "lint.pass -> end"], ("review.ts", "export const result = { port: 'next' };"));
        var definition = factory.Load("ok");
        Assert.Equal("export const result = { port: 'next' };", definition.Block("review").Script);
    }

    [Fact]
    public async Task Faults_of_a_workflow_are_named()
    {
        await using var factory = new TestFactory();
        factory.Workflow("unknown", [new { id = "a", type = "magic" }], ["start.next -> a"]);
        factory.Workflow("no-script", [TestFactory.Script("a")], ["start.next -> a", "a.next -> end"]);
        factory.Workflow("open-port", [TestFactory.Command("lint", "echo ok")], ["start.next -> lint"]);
        factory.Workflow("island", [TestFactory.Command("lint", "echo ok"), TestFactory.Command("lost", "echo ok")],
            ["start.next -> lint", "lint.pass -> end", "lost.pass -> end"]);
        factory.Workflow("wrong-port", [TestFactory.Wait("approval", "approve")], ["start.next -> approval", "approval.approve -> end", "approval.reject -> end"]);

        Assert.Contains("unknown type 'magic'", Errors("unknown"));
        Assert.Contains("the script file 'a.ts' is missing", Errors("no-script"));
        Assert.Contains("lint.pass: connect the port", Errors("open-port"));
        Assert.Contains("lost: no path from 'start' leads here", Errors("island"));
        Assert.Contains("'approval' has no port 'reject'", Errors("wrong-port"));
        Assert.Contains("no workflow", Errors("missing"));

        string Errors(string name) => Assert.Throws<WorkflowException>(() => factory.Load(name)).Message;
    }

    [Fact]
    public void Project_and_shared_workflows_have_valid_addresses()
    {
        Assert.EndsWith(Path.Combine(".alta", "factory", "workflows", "review"), WorkflowFiles.Folder("projects/shop/review", "/repo"));
        Assert.EndsWith(Path.Combine("shared-root", "review"), WorkflowFiles.Folder("shared/review", "/repo", "/shared-root"));
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Folder("other/review", "/repo"));
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Folder("shared/..", "/repo", "/shared-root"));
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Folder("projects/shop/..", "/repo"));
    }
}