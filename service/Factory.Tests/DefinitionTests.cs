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
    public async Task A_group_holds_blocks_that_exist_once_and_changes_nothing_of_the_run()
    {
        await using var factory = new TestFactory();
        object[] blocks = [TestFactory.Command("lint", "echo ok"), TestFactory.Command("tests", "echo ok")];
        string[] connections = ["start.next -> lint", "lint.pass -> tests", "tests.pass -> end"];
        factory.Workflow("grouped", new { groups = new[] { new { id = "gates", label = "Gates", blocks = new[] { "lint", "tests" }, collapsed = true } } }, blocks, connections);
        factory.Workflow("bad", new
        {
            groups = new object[]
            {
                new { id = "lint", blocks = new[] { "lint" } },
                new { id = "gates", blocks = new[] { "tests", "missing" } },
                new { id = "more", blocks = new[] { "tests" } },
                new { id = "empty", blocks = Array.Empty<string>() },
            }
        }, blocks, connections);

        var group = Assert.Single(factory.Load("grouped").Groups!);
        Assert.Equal(["lint", "tests"], group.Blocks);
        Assert.True(group.Collapsed);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("bad")).Message;
        Assert.Contains("Group 'lint': use letters", errors);
        Assert.Contains("Group 'gates': there is no block 'missing'", errors);
        Assert.Contains("The block 'tests' is in more than one group", errors);
        Assert.Contains("Group 'empty': put blocks in it", errors);
    }

    [Fact]
    public void Only_project_workflows_have_an_address_yet()
    {
        Assert.EndsWith(Path.Combine(".alta", "factory", "workflows", "review"), WorkflowFiles.Folder("projects/shop/review", "/repo"));
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Folder("shared/review", "/repo"));
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Folder("projects/shop/..", "/repo"));
    }
}
