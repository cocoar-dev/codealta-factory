using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class WorkflowExtractionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Extraction_rolls_back_its_own_child_but_never_removes_someone_elses_edit(bool editChild)
    {
        await using var factory = new TestFactory();
        var (path, original, version) = Parent(factory);
        var child = Path.Combine(WorkflowFiles.FolderOf(factory.Project, "child"), "workflow.json");
        var contemporary = original + "\n";
        var fault = Assert.Throws<WorkflowException>(() => WorkflowFiles.Extract(factory.Project, "parent", "child", version, Outer, Inner,
            sharedRoot: factory.Core.SharedWorkflowsRoot,
            beforeParent: () =>
            {
                Assert.True(File.Exists(child));
                File.WriteAllText(path, contemporary);
                if (editChild) File.AppendAllText(child, " \n");
            }));
        Assert.Equal(contemporary, File.ReadAllText(path));
        if (editChild)
        {
            Assert.EndsWith(" \n", File.ReadAllText(child));
            Assert.Contains("inspect", Assert.Single(fault.Errors).En);
        }
        else
        {
            Assert.False(Directory.Exists(Path.GetDirectoryName(child)));
            Assert.Contains("not kept", Assert.Single(fault.Errors).En);
        }
    }

    [Fact]
    public async Task Interrupted_extraction_leaves_a_distinguishable_child_that_cannot_start()
    {
        await using var factory = new TestFactory();
        var (parent, original, version) = Parent(factory);
        Assert.Throws<InvalidOperationException>(() => WorkflowFiles.Extract(factory.Project, "parent", "child", version, Outer, Inner,
            sharedRoot: factory.Core.SharedWorkflowsRoot, beforeParent: () => throw new InvalidOperationException("simulated process interruption")));
        Assert.Equal(original, File.ReadAllText(parent));
        Assert.Contains("incomplete extraction", Assert.Throws<WorkflowException>(() => factory.Load("child")).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_parent_move_is_discovered_without_replacing_a_concurrent_parent(bool anotherEditor)
    {
        await using var factory = new TestFactory();
        var (path, original, version) = Parent(factory);
        var changed = original.Replace("\"parent\"", "\"other\"", StringComparison.Ordinal) + "\n";
        Assert.Throws<InvalidOperationException>(() => WorkflowFiles.Extract(factory.Project, "parent", "child", version, Outer, Inner,
            sharedRoot: factory.Core.SharedWorkflowsRoot, parentAside: () =>
            {
                Assert.False(File.Exists(path));
                if (anotherEditor) File.WriteAllText(path, changed);
                throw new InvalidOperationException("simulated process interruption after move-aside");
            }));

        // Listing must see the Parent again even if no caller already knows its path.
        Assert.Contains("parent", WorkflowFiles.Names(factory.Project));
        Assert.Equal(anotherEditor ? changed : original, File.ReadAllText(path));
        Assert.Contains("incomplete extraction", Assert.Throws<WorkflowException>(() => factory.Load("child")).Message);
        var backups = Directory.GetFiles(WorkflowFiles.Root(factory.Project), "original.json", SearchOption.AllDirectories);
        if (anotherEditor) Assert.Equal(original, File.ReadAllText(Assert.Single(backups)));
        else Assert.Empty(backups);
    }

    [Fact]
    public async Task A_committed_child_stays_runnable_after_interrupted_cleanup_and_parent_edit()
    {
        await using var factory = new TestFactory();
        var (parent, _, version) = Parent(factory);
        Assert.Throws<InvalidOperationException>(() => WorkflowFiles.Extract(factory.Project, "parent", "child", version, Outer, Inner,
            sharedRoot: factory.Core.SharedWorkflowsRoot, afterCommit: () => throw new InvalidOperationException("simulated interruption after commit")));
        var committed = File.ReadAllText(parent);
        File.WriteAllText(parent, committed.Replace("\"version\": 4,", "\"version\": 4,\n  \"displayName\": \"Another editor\",", StringComparison.Ordinal));
        Assert.NotEqual(committed, File.ReadAllText(parent));
        Assert.Equal(["pass"], Subflows.ExitsOf(factory.Load("child")));
        Assert.Equal("child", factory.Load("parent").ResolvedFlows!["call"].Source);
    }

    [Fact]
    public async Task Extraction_validates_and_installs_both_definitions_without_overwriting_an_existing_child()
    {
        await using var factory = new TestFactory();
        var (parent, original, version) = Parent(factory);
        var child = Path.Combine(WorkflowFiles.FolderOf(factory.Project, "child"), "workflow.json");
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Extract(factory.Project, "parent", "child", version, Outer,
            Inner.Replace("exit 0", "echo {input.private}", StringComparison.Ordinal), sharedRoot: factory.Core.SharedWorkflowsRoot));
        Assert.Equal(original, File.ReadAllText(parent));
        Assert.False(File.Exists(child));
        factory.Workflow("child", [Wait("other", "done")], ["start.next -> other", "other.done -> end"]);
        var foreign = File.ReadAllText(child);
        Assert.Throws<WorkflowException>(() => WorkflowFiles.Extract(factory.Project, "parent", "child", version, Outer, Inner,
            sharedRoot: factory.Core.SharedWorkflowsRoot));
        Assert.Equal(original, File.ReadAllText(parent));
        Assert.Equal(foreign, File.ReadAllText(child));
        // Use another name rather than replacing that workflow.
        Assert.False(WorkflowFiles.Extract(factory.Project, "parent", "new-child", version,
            Outer.Replace("\"child\"", "\"new-child\"", StringComparison.Ordinal), Inner, sharedRoot: factory.Core.SharedWorkflowsRoot).Conflict);
        Assert.Equal("new-child", factory.Load("parent").ResolvedFlows!["call"].Source);
        Assert.Equal(foreign, File.ReadAllText(child));
    }

    private static (string Path, string Original, string Version) Parent(TestFactory factory)
    {
        factory.Workflow("parent", [Command("work", "exit 0")], ["start.next -> work", "work.pass -> end"]);
        var folder = WorkflowFiles.FolderOf(factory.Project, "parent");
        var (_, _, version, text) = WorkflowFiles.Read(folder, sharedRoot: factory.Core.SharedWorkflowsRoot);
        return (Path.Combine(folder, "workflow.json"), text, version);
    }

    private const string Outer = """
        {"version":4,"blocks":[{"id":"call","type":"flow","flow":"child","ports":["pass"]}],
         "connections":[{"from":"start","port":"next","to":"call"},{"from":"call","port":"pass","to":"end"}]}
        """;
    private const string Inner = """
        {"version":4,"blocks":[{"id":"work","type":"command","command":"exit 0"},{"id":"pass","type":"exit"}],
         "connections":[{"from":"start","port":"next","to":"work"},{"from":"work","port":"pass","to":"pass"}]}
        """;
}
