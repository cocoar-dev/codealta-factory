using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class GitHubAdapterTests
{
    public sealed class PosixFactAttribute : FactAttribute
    {
        public PosixFactAttribute() { if (OperatingSystem.IsWindows()) Skip = "The executable fixture uses a POSIX shebang."; }
    }

    public sealed class PosixTheoryAttribute : TheoryAttribute
    {
        public PosixTheoryAttribute() { if (OperatingSystem.IsWindows()) Skip = "The executable fixture uses a POSIX shebang."; }
    }

    [PosixTheory]
    [InlineData("merged", "merged")]
    [InlineData("refused", "refused")]
    [InlineData("queued", null)]
    [InlineData("ambiguous", null)]
    [InlineData("timeout", null)]
    public async Task Isolated_executable_handles_recorded_refusal_unknown_queue_timeout_and_success(string mode, string? port)
    {
        using var fake = new FakeGh();
        await using var factory = new TestFactory(ghExecutable: fake.Executable);
        File.WriteAllText(factory.File("mode"), mode);
        factory.Workflow("leaf",
            [new { id = "land", type = "merge", pullRequest = "42", timeout = "2" }, Exit("merged"), Exit("refused")],
            ["start.next -> land", "land.merged -> merged", "land.refused -> refused"]);
        factory.Workflow("outer", [new { id = "child", type = "flow", flow = "leaf", ports = new[] { "merged", "refused" }, @lock = "landing" }],
            ["start.next -> child", "child.merged -> end", "child.refused -> end"]);
        var started = await factory.Start("outer");
        var stopped = await factory.Until(started.Id, r => r.Status == (port == null ? RunStatus.Blocked : RunStatus.Finished), "the offline PR outcome");
        Assert.Equal(port, stopped.Blocks.Single(b => b.Block == "child").Port);
        var calls = fake.Calls(factory);
        Assert.Single(calls, c => c.StartsWith("pr merge 42", StringComparison.Ordinal));
        Assert.Equal(mode is "merged" or "queued", calls.Any(c => c.StartsWith("pr view 42", StringComparison.Ordinal)));
        Assert.Equal(mode == "merged", calls.Any(c => c.StartsWith("api -X DELETE", StringComparison.Ordinal)));
        if (port == null)
            await factory.Until(started.Id, r => r.Invocations is [{ StopState: "uncertain" }], "uncertain external work keeps the stop unconfirmed");
        await using var db = factory.Core.Store.Open();
        var mutation = Assert.Single(await db.Calls.AsNoTracking().ToListAsync(), MergeModule.IsMergeIntent);
        Assert.NotNull(mutation.EndedAt);
        if (mode == "timeout") Assert.Equal(Cli.TimedOut, MergeModule.RecordedOutcome(mutation)?.ExitCode);
        Assert.Equal(port == null, (await db.Invocations.SingleAsync(i => i.RunId == started.Id)).LockHeld);
    }

    [PosixTheory]
    [InlineData("missing")]
    [InlineData("inconsistent")]
    [InlineData("changed-in-ci")]
    public async Task Local_proof_stops_the_real_adapter_before_its_mutation(string fault)
    {
        using var fake = new FakeGh();
        await using var factory = new TestFactory(ghExecutable: fake.Executable);
        File.WriteAllText(factory.File("mode"), "checks-hold");
        if (fault == "missing")
            factory.Workflow("leaf", [Wait("gate", "go"), Gate(), Exit("pass")],
                ["start.next -> gate", "gate.go -> test", "test.pass -> pass"]);
        else factory.Workflow("leaf", [Gate(), Exit("pass")], ["start.next -> test", "test.pass -> pass"]);
        factory.Workflow("outer", new { inputs = new[] { new { name = "head", required = true } } },
            [Call("child", "leaf", "pass"), new { id = "land", type = "merge", pullRequest = "42", head = "{input.head}", timeout = "15" }, Wait("review", "go")],
            fault == "missing"
                ? ["start.next -> land", "start.next -> child", "child.pass -> end", "land.merged -> end", "land.checks-failed -> review", "review.go -> end"]
                : ["start.next -> child", "child.pass -> land", "land.merged -> end", "land.checks-failed -> review", "review.go -> end"]);
        RepoTests.Git(factory.Project, "init", "--quiet", "-b", "main");
        File.WriteAllText(factory.File("tracked"), "revision");
        RepoTests.Commit(factory.Project, "fixture only");
        var head = RepoTests.Output(factory.Project, "rev-parse", "HEAD");
        var engine = factory.Core.Engine;
        var held = new HoldMerge(factory.Core.Runner);
        if (fault == "inconsistent") engine.Runner = held;
        var started = await engine.Start(factory.Load("outer"), factory.Request("outer") with { Inputs = new() { ["head"] = head } }, "alta-1");
        if (fault == "inconsistent")
        {
            var execution = await held.Merge.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await using var db = factory.Core.Store.Open();
            var gate = await db.Blocks.SingleAsync(b => b.RunId == started.Id && b.BlockId == "test");
            gate.Output = """{"checks":[{"name":"test","status":"fail"}]}""";
            await db.SaveChangesAsync();
            factory.Core.Runner.Start(execution);
        }
        if (fault == "changed-in-ci")
        {
            try
            {
                await factory.Until(() => fake.Calls(factory).Any(c => c.StartsWith("pr checks ", StringComparison.Ordinal)), "the isolated check watcher is in flight");
                await using var db = factory.Core.Store.Open();
                var gate = await db.Blocks.SingleAsync(b => b.RunId == started.Id && b.BlockId == "test");
                gate.Output = """{"checks":[{"name":"test","status":"fail"}]}""";
                await db.SaveChangesAsync();
            }
            finally { File.WriteAllText(factory.File("release"), "go"); }
        }
        await factory.Until(started.Id, r => r.Blocks.Any(b => b.Block == "review" && b.Status == BlockStatus.Waiting), "the required local gate still blocks");
        var calls = fake.Calls(factory);
        if (fault == "changed-in-ci") Assert.Single(calls);
        else Assert.Empty(calls);
        Assert.DoesNotContain(calls, c => c.StartsWith("pr merge", StringComparison.Ordinal));
    }

    [PosixFact]
    public async Task An_admitted_merge_leaves_the_run_gate_free_until_the_local_process_returns()
    {
        using var fake = new FakeGh();
        await using var factory = new TestFactory(ghExecutable: fake.Executable);
        File.WriteAllText(factory.File("mode"), "merge-hold");
        factory.Workflow("leaf", [new { id = "land", type = "merge", pullRequest = "42", timeout = "15" }, Exit("done")],
            ["start.next -> land", "land.merged -> done"]);
        factory.Workflow("outer", [Call("child", "leaf", "done"), Wait("owner", "ok")],
            ["start.next -> child", "start.next -> owner", "child.done -> end", "owner.ok -> end"]);
        var started = await factory.Start("outer");
        try
        {
            await factory.Until(() => fake.Calls(factory).Any(c => c.StartsWith("pr merge ", StringComparison.Ordinal)), "the merge process entered after admission");
            await using var db = factory.Core.Store.Open();
            Assert.Null(Assert.Single(await db.Calls.AsNoTracking().ToListAsync(), MergeModule.IsMergeIntent).Result);
            var decided = await factory.Core.Engine.Decide(started.Id, "owner", "ok", null, by: new("canvas")).WaitAsync(TimeSpan.FromSeconds(4));
            Assert.Equal(BlockStatus.Done, decided.Blocks.Single(b => b.Block == "owner").Status);
            Assert.NotEqual(RunStatus.Finished, decided.Status);
        }
        finally { File.WriteAllText(factory.File("release"), "go"); }
        await factory.Until(started.Id, r => r.Status == RunStatus.Finished, "the admitted merge completes normally");
        Assert.Single(fake.Calls(factory), c => c.StartsWith("pr merge", StringComparison.Ordinal));
    }

    [PosixTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Regular_recovery_never_reissues_an_interrupted_merge_intent(bool observed)
    {
        using var fake = new FakeGh();
        await using var factory = new TestFactory(ghExecutable: fake.Executable);
        File.WriteAllText(factory.File("mode"), "ambiguous");
        factory.Workflow("leaf", [new { id = "land", type = "merge", pullRequest = "42" }, Exit("done")], ["start.next -> land", "land.merged -> done"]);
        factory.Workflow("outer", [Call("child", "leaf", "done")], ["start.next -> child", "child.done -> end"]);
        var held = new HoldMerge(factory.Core.Runner);
        factory.Core.Engine.Runner = held;
        var started = await factory.Start("outer");
        var execution = await held.Merge.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await using (var db = factory.Core.Store.Open())
        {
            db.Calls.Add(Journal(1, ["gh", "pr", "merge", "42", "--merge"], observed ? new CliResult(0, "", "") : null));
            if (observed)
                db.Calls.Add(Journal(2, ["gh", "pr", "view", "42", "--json", "state,mergeCommit,headRefName"],
                    new(0, """{"state":"MERGED","headRefName":"fixture"}""", "")));
            await db.SaveChangesAsync();
        }
        await factory.Restart();
        var run = await factory.Until(started.Id, r => r.Status == (observed ? RunStatus.Finished : RunStatus.Blocked), "resume settles the journal without gh");
        Assert.Equal(observed ? "done" : null, run.Blocks.Single(b => b.Block == "child").Port);
        Assert.Empty(fake.Calls(factory));

        CallRow Journal(int i, string[] arguments, CliResult? result) => new()
        {
            Key = $"{execution.Key}/{i}", RunId = started.Id, InvocationId = execution.InvocationId, Name = "cli.run",
            Argument = JsonSerializer.Serialize(arguments), StartedAt = DateTime.UtcNow,
            Result = result == null ? null : JsonSerializer.Serialize(result, WorkflowDefinition.Json),
            EndedAt = result == null ? null : DateTime.UtcNow
        };
    }

    private static object Call(string id, string flow, params string[] ports) => new { id, type = "flow", flow, ports };
    private static object Exit(string id) => new { id, type = "exit" };
    private static object Gate() => new { id = "test", type = "checks", checks = new[] { new { name = "test", command = "exit 0" } } };

    private sealed class HoldMerge(IBlockRunner inner) : IBlockRunner
    {
        public readonly TaskCompletionSource<BlockExecution> Merge = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Start(BlockExecution step)
        {
            if (step.BlockId == "land") Merge.TrySetResult(step);
            else inner.Start(step);
        }
        public void Stop(BlockExecution step) => inner.Stop(step);
        public Task Stop(string runId) => inner.Stop(runId);
    }

    private sealed class FakeGh : IDisposable
    {
        private readonly string folder = TestFolders.New("fake-gh");
        public string Executable => Path.Combine(folder, "fake-gh");
        public FakeGh()
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Executable, """
                #!/bin/sh
                printf '%s\n' "$*" >> gh-trace
                mode=$(cat mode)
                await_release() { while [ ! -f release ]; do sleep .05; done; }
                case "$1 $2" in
                  'pr checks') if [ "$mode" = checks-hold ]; then await_release; fi ;;
                  'pr merge')
                    case "$mode" in
                      refused) echo 'GraphQL: Pull Request is not mergeable (mergePullRequest)' >&2; exit 1 ;;
                      ambiguous) echo 'response lost after dispatch' >&2; exit 1 ;;
                      timeout) sleep 5 ;;
                      merge-hold) await_release ;;
                    esac ;;
                  'pr view')
                    if [ "$mode" = queued ]; then printf '%s\n' '{"state":"OPEN","headRefName":"fixture"}'
                    else printf '%s\n' '{"state":"MERGED","headRefName":"fixture","mergeCommit":{"oid":"fixture"}}'; fi ;;
                  'api -X') ;;
                  *) exit 99 ;;
                esac
                """.Replace("\r\n", "\n"));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        public string[] Calls(TestFactory factory) => File.Exists(factory.File("gh-trace")) ? File.ReadAllLines(factory.File("gh-trace")) : [];
        public void Dispose() => TestFolders.Delete(folder);
    }
}
