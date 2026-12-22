using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using Microsoft.EntityFrameworkCore;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public sealed class InvocationFactsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Checks_stay_local_and_only_a_proven_return_attributes_failures_to_rework(bool directCause)
    {
        await using var factory = new TestFactory();
        var checks = new { id = "gate", type = "checks", checks = new[] {
            new { name = "format", command = "echo formatting" }, new { name = "stale", command = "echo other check" } } };
        factory.Workflow("leaf", [checks, new { id = "fail", type = "exit" }, new { id = "pass", type = "exit" }],
            ["start.next -> gate", "gate.fail -> fail", "gate.pass -> pass"]);
        factory.Workflow("outer", [new { id = "work", type = "command", command = "echo work" },
            new { id = "call", type = "flow", flow = "leaf", ports = new[] { "pass", "fail" } }],
            ["start.next -> work", "work.pass -> call", "call.fail -> work", "call.pass -> end"]);
        var root = factory.Load("outer");
        var leaf = root.ResolvedFlows!["call"].Definition;
        var now = DateTime.UtcNow;
        var run = new RunRow { Id = "checked", Workflow = "outer", Definition = JsonSerializer.Serialize(root, WorkflowDefinition.Json),
            CreatedAt = now.AddMinutes(-2), EndedAt = now, Status = RunStatus.Finished };
        var rows = new[]
        {
            Row("", "work", 0, "pass"),
            Row("", "call", 0, "fail", attempt: 1, output: """{"checks":[{"name":"PRIVATE-RETURN","status":"fail"}]}"""),
            Row("", "work", 1, "pass", cause: new("call", "fail", 0)),
            Row("", "call", 1, "pass"),
            Row("abandoned", "gate", 0, "fail", """{"checks":[{"name":"stale","status":"fail","seconds":9}]}"""),
            Row("abandoned", "fail", 0, "next", cause: new("gate", "fail", 0)),
            Row("returned", "gate", 0, "fail", """
                {"summary":"PRIVATE DETAILS","checks":[{"name":"format","status":"fail","seconds":2,"output":"PRIVATE LOG"},
                 {"name":"stale","status":"unknown"},{"name":"PRIVATE-INVENTED","status":"fail","seconds":1}]}
                """),
            Row("returned", "fail", 0, "next", cause: directCause ? new("gate", "fail", 0) : new("gate", "fail", 9)),
            Row("passed", "gate", 0, "pass", """{"checks":[{"name":"format","status":"pass","seconds":-1}]}"""),
            Row("passed", "pass", 0, "next", cause: new("gate", "pass", 0)),
        };
        var facts = Facts.Of(run, rows, [], [Attempt("abandoned", 0, 0), Attempt("returned", 0, 1), Attempt("passed", 1, 0)]);
        var retained = JsonSerializer.Serialize(facts, Facts.Json);
        Assert.DoesNotContain("PRIVATE", retained);
        var old = JsonSerializer.Deserialize<InvocationFact>("""{"workflow":"old","fingerprint":"v1","status":"finished","ended":true,"measure":{"seconds":1}}""", Facts.Json);
        Assert.Null(old!.Checks);
        Assert.Null(old.Decisions);
        var reread = JsonSerializer.Deserialize<RunFact>(retained, Facts.Json)!;
        using var stats = JsonDocument.Parse(Stats.Of([reread with { Invocations = [.. reread.Invocations!, old] }], null, 0, now));
        var document = stats.RootElement;
        var workflow = document.GetProperty("workflows")[0];
        Assert.Empty(workflow.GetProperty("checks").EnumerateArray());
        var back = Assert.Single(workflow.GetProperty("rework").EnumerateArray());
        Assert.Equal(directCause, back.TryGetProperty("failedChecks", out var failed));
        if (directCause)
        {
            Assert.Equal(1, failed.GetProperty("format").GetInt32());
            Assert.False(failed.TryGetProperty("stale", out _));
        }
        var group = document.GetProperty("invocations").EnumerateArray().Single(i => i.GetProperty("workflow").GetString() == "leaf");
        var format = group.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("check").GetString() == "format");
        Assert.Equal(2, format.GetProperty("ran").GetInt32());
        Assert.Equal(1, format.GetProperty("failedInFirstRound").GetInt32());
        Assert.Equal(2, format.GetProperty("medianSeconds").GetDouble());
        Assert.DoesNotContain("PRIVATE", stats.RootElement.GetRawText());

        BlockRow Row(string scope, string block, int round, string port, string? output = null, BlockCause? cause = null, int attempt = 0) =>
            new() { RunId = run.Id, InvocationId = scope, BlockId = block, Round = round, Port = port, Status = BlockStatus.Done,
                StartedAt = now.AddMinutes(-1).AddSeconds(block == "call" ? 1 : 0), EndedAt = now, Output = output, CallAttempt = attempt,
                Cause = cause == null ? null : JsonSerializer.Serialize(cause, WorkflowDefinition.Json) };

        FlowInvocationRow Attempt(string id, int round, int attempt) => new() { Id = id, RunId = run.Id, BlockId = "call", Round = round,
            Attempt = attempt, StartedAt = now.AddMinutes(-1), EndedAt = now, Status = RunStatus.Finished,
            Definition = JsonSerializer.Serialize(leaf, WorkflowDefinition.Json) };
    }

    [Fact]
    public async Task Decisions_of_repeated_attempts_count_by_subflow_version_apart_from_the_root_and_survive_cleanup()
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [new { id = "owner", type = "wait", ports = new[] { "good", "bad" } },
            new { id = "delegate", type = "wait", agentDecides = true, ports = new[] { "good" } },
            new { id = "pass", type = "exit" }, new { id = "fail", type = "exit" }],
            ["start.next -> owner", "owner.good -> delegate", "owner.bad -> fail", "delegate.good -> pass"]);
        // The wait of the root has the name of the one in the subflow.
        factory.Workflow("outer", [new { id = "owner", type = "wait", ports = new[] { "go" } },
            new { id = "call", type = "flow", flow = "leaf", ports = new[] { "pass", "fail" } }],
            ["start.next -> owner", "owner.go -> call", "call.fail -> call", "call.pass -> end"]);
        var root = factory.Load("outer");
        var leaf = root.ResolvedFlows!["call"].Definition;
        var start = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        const string id = "decided";
        await using (var db = factory.Core.Store.Open())
        {
            db.Runs.Add(new RunRow { Id = id, Connection = "alta-1", Project = factory.Request("outer").Project, ProjectDirectory = factory.Project,
                Workflow = factory.Request("outer").Workflow, Task = "Decide", Definition = JsonSerializer.Serialize(root, WorkflowDefinition.Json),
                CreatedAt = start, EndedAt = start.AddMinutes(40), Status = RunStatus.Finished, Outcome = "success", Language = "en" });
            db.Invocations.AddRange(Attempt("first", 0, 0, 10), Attempt("again", 1, 10, 20), Attempt("last", 2, 20, 40), Attempt("open", 3, 38, 40));
            db.Blocks.AddRange(
                Decided("", "owner", "go", 0, 1, "canvas"),
                Call(0, "fail", 0, 10), Call(1, "fail", 10, 20), Call(2, "pass", 20, 40),
                Decided("first", "owner", "bad", 1, 3, "canvas", "PRIVATE NOTE"),
                Decided("again", "owner", "bad", 11, 15, "PRIVATE ACTOR"),
                Decided("last", "owner", "good", 21, 27, "canvas"),
                Decided("last", "delegate", "good", 27, 37, "agent"),
                new BlockRow { RunId = id, InvocationId = "open", BlockId = "owner", Status = BlockStatus.Waiting, StartedAt = start.AddMinutes(38) });
            await db.SaveChangesAsync();
        }

        var before = await factory.Core.Engine.Stats(factory.Request("outer").Project, days: 0);
        await factory.Core.Engine.DeleteRun(id, keepFacts: true);
        var after = await factory.Core.Engine.Stats(factory.Request("outer").Project, days: 0);
        Assert.Equal(before, after);
        Assert.DoesNotContain("PRIVATE", after);

        using var stats = JsonDocument.Parse(after);
        var atRoot = Assert.Single(stats.RootElement.GetProperty("workflows")[0].GetProperty("decisions").EnumerateArray());
        Assert.Equal(("owner", 1), (atRoot.GetProperty("block").GetString(), atRoot.GetProperty("decisions").GetInt32()));
        var subflow = Assert.Single(stats.RootElement.GetProperty("invocations").EnumerateArray());
        Assert.Equal(Facts.Fingerprint(leaf), subflow.GetProperty("fingerprint").GetString());
        var inside = subflow.GetProperty("decisions").EnumerateArray().ToDictionary(d => d.GetProperty("block").GetString()!);
        Assert.Equal(["delegate", "owner"], inside.Keys.Order());
        var owner = inside["owner"];
        // The round that still waits is no decision.
        Assert.Equal(3, owner.GetProperty("decisions").GetInt32());
        Assert.Equal((2, 1), (owner.GetProperty("ports").GetProperty("bad").GetInt32(), owner.GetProperty("ports").GetProperty("good").GetInt32()));
        Assert.Equal(1, owner.GetProperty("withNote").GetInt32());
        Assert.Equal((2, 1), (owner.GetProperty("by").GetProperty("canvas").GetInt32(), owner.GetProperty("by").GetProperty("other").GetInt32()));
        Assert.Equal(("good", 1), (owner.GetProperty("latest").GetString(), owner.GetProperty("latestInARow").GetInt32()));
        Assert.Equal(4, owner.GetProperty("medianWaitedMinutes").GetDouble());
        Assert.Equal(1, inside["delegate"].GetProperty("by").GetProperty("agent").GetInt32());

        FlowInvocationRow Attempt(string scope, int round, int from, int end) =>
            new() { Id = scope, RunId = id, BlockId = "call", Round = round, Definition = JsonSerializer.Serialize(leaf, WorkflowDefinition.Json),
                StartedAt = start.AddMinutes(from), EndedAt = start.AddMinutes(end), Status = RunStatus.Finished };

        BlockRow Call(int round, string port, int from, int end) =>
            new() { RunId = id, BlockId = "call", Round = round, Status = BlockStatus.Done, Port = port,
                StartedAt = start.AddMinutes(from), EndedAt = start.AddMinutes(end), Output = "{}" };

        BlockRow Decided(string scope, string block, string port, int from, int end, string by, string? note = null) =>
            new() { RunId = id, InvocationId = scope, BlockId = block, Status = BlockStatus.Done, Port = port,
                StartedAt = start.AddMinutes(from), EndedAt = start.AddMinutes(end),
                Output = JsonSerializer.Serialize(new { note, by = new { kind = by } }) };
    }

    // The decision as the engine itself saves it, not a row written by the test.
    [Fact]
    public async Task A_decision_taken_in_a_subflow_is_counted_with_who_took_it()
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [new { id = "owner", type = "wait", ports = new[] { "good" } }, new { id = "pass", type = "exit" }],
            ["start.next -> owner", "owner.good -> pass"]);
        factory.Workflow("outer", [new { id = "call", type = "flow", flow = "leaf", ports = new[] { "pass" } }], ["start.next -> call", "call.pass -> end"]);
        var run = await factory.Start("outer");
        BlockRow? row = null;
        await factory.Until(() =>
        {
            using var db = factory.Core.Store.Open();
            row = db.Blocks.AsNoTracking().SingleOrDefault(b => b.RunId == run.Id && b.BlockId == "owner" && b.Status == BlockStatus.Waiting);
            return row != null;
        }, "the owner is asked");
        await factory.Core.Engine.DecideInvocation(BlockExecution.Of(row!), "good");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run ends");
        using var stats = JsonDocument.Parse(await factory.Core.Engine.Stats(run.Project, days: 0));
        Assert.Empty(stats.RootElement.GetProperty("workflows")[0].GetProperty("decisions").EnumerateArray());
        var decision = Assert.Single(Assert.Single(stats.RootElement.GetProperty("invocations").EnumerateArray()).GetProperty("decisions").EnumerateArray());
        Assert.Equal(1, decision.GetProperty("ports").GetProperty("good").GetInt32());
        Assert.Equal(1, decision.GetProperty("by").GetProperty("canvas").GetInt32());
    }

    [Fact]
    public async Task The_list_says_where_a_subflow_stands_and_how_its_round_before_ended()
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [new { id = "owner", type = "wait", ports = new[] { "good", "bad" } }, new { id = "pass", type = "exit" }, new { id = "fail", type = "exit" }],
            ["start.next -> owner", "owner.good -> pass", "owner.bad -> fail"]);
        factory.Workflow("middle", [new { id = "work", type = "command", command = "echo work" }, new { id = "check", type = "flow", flow = "leaf", ports = new[] { "pass", "fail" } },
            new { id = "after", type = "command", command = "echo after" }, new { id = "done", type = "exit" }],
            ["start.next -> work", "work.pass -> check", "check.fail -> work", "check.pass -> after", "after.pass -> done"]);
        factory.Workflow("outer", [new { id = "call", type = "flow", flow = "middle", ports = new[] { "done" } }], ["start.next -> call", "call.done -> end"]);
        var run = await factory.Start("outer");
        async Task<BlockExecution> Owner(int round)
        {
            BlockRow? row = null;
            await factory.Until(() =>
            {
                using var db = factory.Core.Store.Open();
                var waiting = db.Blocks.AsNoTracking().Where(b => b.RunId == run.Id && b.BlockId == "owner").ToList();
                row = waiting.Count == round + 1 ? waiting.SingleOrDefault(b => b.Status == BlockStatus.Waiting) : null;
                return row != null;
            }, "the owner is asked in round " + round);
            return BlockExecution.Of(row!);
        }
        async Task<RunSubflow[]> Listed() => Assert.Single(await factory.Core.Engine.List(run.Project)).Subflows!;

        var first = await Owner(0);
        var shown = await Listed();
        Assert.Equal([("call", "waiting", 0, null), ("check", "waiting", 0, null)], shown.Select(s => (s.Block, s.Status, s.Round, s.Before)));
        // What it reached comes first, then the rest of its workflow; an exit is no step.
        Assert.Equal([("work", "done"), ("check", "waiting"), ("after", null)], shown[0].Blocks.Select(b => (b.Block, b.Status)));

        await factory.Core.Engine.DecideInvocation(first, "bad");
        var second = await Owner(1);
        shown = await Listed();
        Assert.Equal([("call", "waiting", 0, null), ("check", "waiting", 1, "fail")], shown.Select(s => (s.Block, s.Status, s.Round, s.Before)));
        Assert.Equal(second.InvocationId, shown[1].Path[^1]);

        await factory.Core.Engine.DecideInvocation(second, "good");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run ends");
        Assert.Equal([("call", "done", "done"), ("check", "done", "pass")], (await Listed()).Select(s => (s.Block, s.Status, s.Port)));
    }

    [Theory]
    [InlineData("USD")]
    [InlineData("EUR")]
    public async Task Parallel_subflow_intervals_and_agent_usage_are_projected_once_and_survive_cleanup(string secondUnit)
    {
        await using var factory = new TestFactory();
        factory.Workflow("leaf", [Agent("private", "Unpublished child context."), new { id = "done", type = "exit" }],
            ["start.next -> private", "private.next -> done"]);
        factory.Workflow("middle",
            [new { id = "left", type = "flow", flow = "leaf", @lock = "alpha", ports = new[] { "done" } },
             new { id = "right", type = "flow", flow = "leaf", @lock = "beta", ports = new[] { "done" } },
             new { id = "done", type = "exit", join = "all" }],
            ["start.next -> left", "start.next -> right", "left.done -> done", "right.done -> done"]);
        factory.Workflow("outer", [new { id = "call", type = "flow", flow = "middle", ports = new[] { "done" } }],
            ["start.next -> call", "call.done -> end"]);
        var root = factory.Load("outer");
        var mid = root.ResolvedFlows!["call"].Definition;
        var leaf = mid.ResolvedFlows!["left"].Definition;
        var start = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        const string id = "measured";
        await using (var db = factory.Core.Store.Open())
        {
            db.Runs.Add(new RunRow { Id = id, Connection = "alta-1", Project = factory.Request("outer").Project, ProjectDirectory = factory.Project,
                Workflow = factory.Request("outer").Workflow, Task = "Public root work", Definition = JsonSerializer.Serialize(root, WorkflowDefinition.Json),
                CreatedAt = start, EndedAt = start.AddSeconds(60), Status = RunStatus.Finished, Outcome = "success", Language = "en" });
            db.Invocations.AddRange(
                Attempt("middle", "", "call", mid, 0, 0, 60), Attempt("left", "middle", "left", leaf, 2, 12, 55),
                Attempt("right", "middle", "right", leaf, 5, 14, 57));
            db.Blocks.AddRange(
                new BlockRow { RunId = id, BlockId = "call", Status = BlockStatus.Done, Port = "done", StartedAt = start, EndedAt = start.AddSeconds(60), Output = "{}" },
                new BlockRow { RunId = id, InvocationId = "middle", BlockId = "left", Status = BlockStatus.Done, Port = "done", StartedAt = start.AddSeconds(2), EndedAt = start.AddSeconds(55) },
                new BlockRow { RunId = id, InvocationId = "middle", BlockId = "right", Status = BlockStatus.Done, Port = "done", StartedAt = start.AddSeconds(5), EndedAt = start.AddSeconds(57) },
                Work("left", 15, 45, 55, 11, 0.1, null),
                Work("right", 20, 50, 57, 19, 0.25, secondUnit));
            await db.SaveChangesAsync();
        }

        var engine = factory.Core.Engine;
        var run = await engine.Get(id, true);
        var parent = Assert.Single(run.Blocks);
        Assert.Equal("call", parent.Block);
        Assert.Equal((60d, 35d, 12d), (parent.Invocation!.Seconds, parent.Invocation.HumanWaitSeconds, parent.Invocation.LockWaitSeconds));
        Assert.Equal(30, parent.Usage!.InputTokens);
        Assert.Equal(2, parent.Usage.Turns);
        Assert.Equal(secondUnit == "USD" ? 0.35 : (double?)null, parent.Usage.Cost);
        Assert.Equal(secondUnit == "USD" ? 1 : 2, parent.Usage.Costs!.Count);
        var listed = Assert.Single(await engine.List(run.Project));
        Assert.Equal(parent.Usage.Costs, Assert.Single(listed.Blocks).Usage!.Costs);
        // The list names the subflows under their run, those inside another after it, each with what it cost.
        Assert.Equal([("middle", "call", 1, 60d, 30L), ("leaf", "left", 2, 53d, 11L), ("leaf", "right", 2, 52d, 19L)],
            listed.Subflows!.Select(s => (s.Workflow, s.Block, s.Path.Length, s.Seconds, s.Usage!.InputTokens)));
        Assert.Equal(["middle", "left"], listed.Subflows![1].Path);
        var detail = await engine.InvocationDetails(id, "left", "alta-1");
        Assert.Contains("PRIVATE QUESTION", JsonSerializer.Serialize(detail));
        Assert.Equal(11, detail.Invocation.Measure!.Usage!.InputTokens);

        var report = await engine.Report(id);
        Assert.Single(report.Sections, section => section.Heading.En == "Subflow · call");
        Assert.Contains("60 s elapsed", CompletionReport.Markdown(report, "en"));
        Assert.DoesNotContain("PRIVATE", CompletionReport.Markdown(report, "en"));
        var before = await Stats();
        await engine.DeleteRun(id, keepFacts: true);
        var after = await Stats();
        Assert.Equal(before, after);
        Assert.DoesNotContain("PRIVATE", after);
        using var facts = JsonDocument.Parse(after);
        var overview = facts.RootElement;
        Assert.Equal(1, overview.GetProperty("runs").GetInt32());
        var usage = overview.GetProperty("workflows")[0].GetProperty("counts").GetProperty("usage");
        Assert.Equal(30, usage.GetProperty("inputTokens").GetInt64());
        var leafFact = overview.GetProperty("invocations").EnumerateArray().Single(i => i.GetProperty("workflow").GetString() == "leaf");
        Assert.Equal(2, leafFact.GetProperty("attempts").GetInt32());
        Assert.Equal(30, leafFact.GetProperty("usage").GetProperty("inputTokens").GetInt64());

        Task<string> Stats() => engine.Stats(run.Project, days: 0);

        FlowInvocationRow Attempt(string scope, string parent, string caller, WorkflowDefinition definition, int from, int acquired, int end) =>
            new() { Id = scope, RunId = id, ParentId = parent, BlockId = caller, Definition = JsonSerializer.Serialize(definition, WorkflowDefinition.Json),
                StartedAt = start.AddSeconds(from), AcquiredAt = start.AddSeconds(acquired), EndedAt = start.AddSeconds(end),
                LockName = from == 0 ? null : caller, Status = RunStatus.Finished };

        BlockRow Work(string scope, int from, int answered, int end, long tokens, double cost, string? unit) =>
            new() { RunId = id, InvocationId = scope, BlockId = "private", Status = BlockStatus.Done, Port = "next",
                StartedAt = start.AddSeconds(from), EndedAt = start.AddSeconds(end),
                Dialog = JsonSerializer.Serialize(new[] { new DialogEntry("PRIVATE QUESTION", null, start.AddSeconds(from).ToString("O"), "PRIVATE ANSWER",
                    "canvas", start.AddSeconds(answered).ToString("O")) }, WorkflowDefinition.Json),
                Usage = JsonSerializer.Serialize(new BlockUsage(1, ["private:model"], tokens, 3, 0, 0, cost, unit, 0, 1, 42, "PRIVATE turn"), WorkflowDefinition.Json),
                Output = """{"summary":"PRIVATE OUTPUT","problem":"PRIVATE PROBLEM"}""" };
    }
}
