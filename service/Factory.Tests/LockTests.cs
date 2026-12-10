using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// Blocks of one project that name the same lock run one after the other, such as tests that need a fixed port.
public class LockTests
{
    // Writes "<name> start" to log.txt, waits a while, and writes "<name> end".
    private static string Logged(string name, int seconds) => TestShell.Of(
        $"echo {name} start >> log.txt; sleep {seconds}; echo {name} end >> log.txt",
        $"echo {name} start>> log.txt & ping -n {seconds + 1} 127.0.0.1 > nul & echo {name} end>> log.txt");

    [Fact]
    public async Task Blocks_with_the_same_lock_run_one_after_the_other_and_the_waiting_one_says_so()
    {
        await using var factory = new TestFactory();
        factory.Workflow("first", [new { id = "tests", type = "command", command = Logged("first", 2), @lock = "tests" }], ["start.next -> tests", "tests.pass -> end"]);
        factory.Workflow("second", [new { id = "tests", type = "command", command = Logged("second", 0), @lock = "tests" }], ["start.next -> tests", "tests.pass -> end"]);

        var first = await factory.Start("first");
        await factory.Until(() => File.Exists(factory.File("log.txt")), "the first holds the lock");
        var second = await factory.Start("second");
        second = await factory.Until(second.Id, r => r.Blocks.Single().Reason?.En.Contains("Waits for the lock 'tests'") == true, "the second waits for the lock");

        await factory.Until(first.Id, r => r.Status == RunStatus.Finished, "the first finishes");
        second = await factory.Until(second.Id, r => r.Status == RunStatus.Finished, "the second finishes");
        Assert.Null(second.Blocks.Single().Reason);
        Assert.Equal(["first start", "first end", "second start", "second end"], File.ReadAllLines(factory.File("log.txt")).Select(l => l.Trim()));
    }

    [Fact]
    public async Task A_lock_belongs_on_blocks_that_run_something()
    {
        await using var factory = new TestFactory();
        factory.Workflow("bad", [new { id = "hold", type = "wait", ports = new[] { "go" }, @lock = "tests" }, new { id = "run", type = "command", command = "exit 0", @lock = "two words" }],
            ["start.next -> hold", "hold.go -> run", "run.pass -> end"]);
        var errors = WorkflowFiles.Read(WorkflowFiles.Folder("projects/test/bad", factory.Project), null).Errors.Select(e => e.En).ToArray();

        Assert.Contains("hold: 'lock' is not for wait, end and exit blocks; for a subflow, put it on its blocks.", errors);
        Assert.Contains("run: the lock is letters, digits, '-' and '_', starting with a letter.", errors);
    }
}
