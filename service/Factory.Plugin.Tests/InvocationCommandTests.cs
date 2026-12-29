using System.Text.Json.Nodes;
using System.Text.Json;
using CodeAlta.Plugins.Abstractions;
using Factory.Contracts;
using Factory.Service;
using Factory.Tests;
using Microsoft.EntityFrameworkCore;

namespace Factory.Plugin.Tests;

public sealed class InvocationCommandTests
{
    [Fact]
    public async Task Private_escalation_is_visible_only_in_its_detail_and_only_the_host_can_confirm_it()
    {
        await using var bridge = await Bridge.Start();
        WriteTrial(bridge, """{"id":"owner","type":"wait","decisionMode":"agent","ports":["approve"]}""", "approve");
        bridge.Alta.Answer = _ => """{"escalate":true,"note":"PRIVATE CASE"}""";
        var run = await bridge.StartInvocationTrial("outer");
        var invocation = await Scope(bridge, run.Id, "first", "owner", "waiting");
        var root = await bridge.Show(run.Id);
        Assert.DoesNotContain("PRIVATE CASE", root.ToJsonString());
        var listed = Assert.Single(await bridge.Core.Engine.List(bridge.Here.Id));
        Assert.Contains(listed.Invocations!, i => i.Id == invocation && i.NeedsInput && i.InputStatus == "waiting");
        var detail = await bridge.Flow(bridge.Here.Id, "show", run.Id, "--invocation", invocation);
        Assert.Equal(0, detail.ExitCode);
        Assert.Contains("PRIVATE CASE", detail.Result.ToJsonString());
        Assert.DoesNotContain("PRIVATE CASE", (await bridge.Flow(bridge.Here.Id, "show", run.Id, "--invocation", "foreign")).Stderr);
        var command = new[] { "decide", run.Id, "--invocation", invocation, "--block", "owner", "--round", "0", "--port", "approve", "--attempt" };
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, [.. command, "0"])).ExitCode);
        var prompts = 0;
        bridge.Ui.Confirm = message =>
        {
            Assert.Contains(invocation, message);
            Assert.Contains("approve", message);
            prompts++;
            return Task.FromResult(true);
        };
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, [.. command, "1"])).ExitCode);
        Assert.Equal(1, (await bridge.Session(bridge.Here.Id, null, "session-fixture", [.. command, "0"])).ExitCode);
        Assert.Equal(1, (await bridge.Command(bridge.Here.Id, null, null, "agent-fixture", [.. command, "0"])).ExitCode);
        Assert.Equal(0, prompts);
        var decided = await bridge.Flow(bridge.Here.Id, [.. command, "0"]);
        Assert.True(decided.ExitCode == 0, decided.Stderr);
        Assert.Equal(1, prompts);
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, [.. command, "0"])).ExitCode);
        var sibling = await Scope(bridge, run.Id, "second", "owner", "waiting");
        Assert.NotEqual(invocation, sibling);
        Assert.NotEqual("finished", (await bridge.Show(run.Id))["status"]!.ToString());
    }

    [Fact]
    public async Task Canvas_routes_read_one_attempt_and_require_native_confirmation_for_its_decision()
    {
        await using var bridge = await Bridge.Start();
        WriteTrial(bridge, """{"id":"owner","type":"wait","ports":["approve"]}""", "approve", parallel: false);
        var run = await bridge.StartInvocationTrial("outer");
        var invocation = await Scope(bridge, run.Id, "first", "owner", "waiting");
        var rpc = new CanvasRpc();
        using var tab = new CancellationTokenSource();
        bridge.Plugin.RegisterInvocationControls(rpc, bridge.Here.Id, tab.Token);
        var input = new { runId = run.Id, invocation };
        var detail = await rpc.Invoke("runs.invocation", input);
        Assert.Equal(invocation, detail.GetProperty("invocation").GetProperty("id").GetString());
        Assert.Single(detail.GetProperty("steps").EnumerateArray());
        var foreign = new CanvasRpc();
        bridge.Plugin.RegisterInvocationControls(foreign, "other-project", tab.Token);
        await Assert.ThrowsAsync<PluginRpcException>(() => foreign.Invoke("runs.invocation", input));

        var decision = new { runId = run.Id, invocation, step = new InvocationBlockRef(invocation, "owner", 0, 0), port = "approve" };
        await Assert.ThrowsAsync<PluginRpcException>(() => rpc.Invoke("runs.invocation.decide", decision));
        bridge.Ui.Confirm = message => Task.FromResult(message.Contains(invocation) && message.Contains("approve"));
        await rpc.Invoke("runs.invocation.decide", decision);
        await Bridge.Until(async () => (await bridge.Show(run.Id))["status"]!.ToString() == "finished", "confirmed decision closes the root");
        tab.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rpc.Invoke("runs.invocation", input));
    }

    [Fact]
    public async Task Canvas_keeps_a_large_check_result_as_bounded_json_with_the_failure_tail()
    {
        await using var bridge = await Bridge.Start();
        var noise = new string('x', 5000);
        WriteTrial(bridge, JsonSerializer.Serialize(new
        {
            id = "gate", type = "checks", checks = new[]
            {
                new { name = "build", command = TestShell.Of("echo built", "echo built") },
                new { name = "format", command = TestShell.Of($"echo {noise}; echo last-diagnostic; exit 1", $"echo {noise} & echo last-diagnostic & exit /b 1") },
                new { name = "tests", command = TestShell.Of("echo skipped", "echo skipped") },
            }
        }), "fail", parallel: false, otherPort: "pass");
        var run = await bridge.StartInvocationTrial("outer");
        var invocation = await Scope(bridge, run.Id, "first", "gate", "done");
        var rpc = new CanvasRpc();
        bridge.Plugin.RegisterInvocationControls(rpc, bridge.Here.Id, default);
        var detail = await rpc.Invoke("runs.invocation", new { runId = run.Id, invocation });
        var step = detail.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("block").GetProperty("block").GetString() == "gate");
        Assert.True(step.GetProperty("outputShortened").GetBoolean());
        var output = step.GetProperty("block").GetProperty("output").GetString()!;
        Assert.True(output.Length <= 4096);
        using var result = JsonDocument.Parse(output);
        var checks = result.RootElement.GetProperty("checks");
        Assert.Equal(["pass", "fail", "skip"], checks.EnumerateArray().Select(c => c.GetProperty("status").GetString()));
        Assert.EndsWith("last-diagnostic", checks[1].GetProperty("output").GetString());
        Assert.DoesNotContain("last-diagnostic", (await bridge.Show(run.Id)).ToJsonString());

        // A decision inside the attempt shows it in full, of the exact execution named.
        async Task<JsonElement> Output(string scope, int attempt) => await rpc.Invoke("runs.invocation.output",
            new { runId = run.Id, invocation, step = new InvocationBlockRef(scope, "gate", 0, attempt) });
        var full = await Output(invocation, 0);
        Assert.False(full.GetProperty("shortened").GetBoolean());
        Assert.Contains(noise, full.GetProperty("text").GetString());
        Assert.Equal(JsonValueKind.Null, (await Output(invocation, 1)).GetProperty("text").ValueKind);
        await Assert.ThrowsAsync<PluginRpcException>(() => Output("another", 0));
    }

    internal sealed class CanvasRpc : IPluginCanvasRpc
    {
        private readonly Dictionary<string, Func<JsonElement, Task<JsonElement>>> handlers = new();
        public bool IsAvailable => true;
        public JsonSerializerOptions JsonOptions { get; set; } = new(JsonSerializerDefaults.Web);
        public void Handle<TRequest, TResult>(string name, PluginRpcHandler<TRequest, TResult> handler) =>
            handlers.Add(name, async input => JsonSerializer.SerializeToElement(await handler(input.Deserialize<TRequest>(JsonOptions)!, default), JsonOptions));
        public void Handle<TRequest>(string name, PluginRpcVoidHandler<TRequest> handler) => throw new NotSupportedException();
        public void Stream<TRequest, TItem>(string name, PluginRpcStreamHandler<TRequest, TItem> handler) => throw new NotSupportedException();
        public ValueTask PublishAsync<T>(string name, T value, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public Task<JsonElement> Invoke<T>(string name, T input) => handlers[name](JsonSerializer.SerializeToElement(input, JsonOptions));
    }

    [Fact]
    public async Task Scoped_answer_addresses_the_exact_question_and_not_its_namesake()
    {
        await using var bridge = await Bridge.Start();
        WriteTrial(bridge, """{"id":"ask","type":"agent","prompt":"Ask in this invocation."}""", "next");
        bridge.Alta.Answer = prompt => prompt.StartsWith("Factory ", StringComparison.Ordinal) ? "Which target?" : Bridge.Result("next");
        var run = await bridge.StartInvocationTrial("outer");
        var first = await Scope(bridge, run.Id, "first", "ask", "asking");
        var other = await Scope(bridge, run.Id, "second", "ask", "asking");
        var detail = (await bridge.Flow(bridge.Here.Id, "show", run.Id, "--invocation", first)).Result;
        var sessionId = detail["steps"]![0]!["block"]!["session"]!.GetValue<string>();
        var command = new[] { "answer", run.Id, "--invocation", first, "--block", "ask", "--attempt", "0", "--stdin", "--round" };
        Assert.Equal(1, (await bridge.Session(bridge.Here.Id, "target A", null, [.. command, "1"])).ExitCode);
        var answer = await bridge.Session(bridge.Here.Id, "target A", null, [.. command, "0"]);
        Assert.True(answer.ExitCode == 0, answer.Stderr);
        await Bridge.Until(() => bridge.Alta.Sessions.Single(s => s.Id == sessionId).Turns.Any(t => t.Prompt == "target A"),
            "reply reaches the named session");
        Assert.Equal(1, (await bridge.Session(bridge.Here.Id, "duplicate", null, [.. command, "0"])).ExitCode);
        Assert.Equal(other, await Scope(bridge, run.Id, "second", "ask", "asking"));
    }

    [Fact]
    public async Task The_questions_of_a_card_in_a_subflow_are_answered_on_the_card_alone()
    {
        await using var bridge = await Bridge.Start();
        WriteTrial(bridge, """{"id":"ask","type":"agent","prompt":"Ask in this invocation."}""", "next", parallel: false);
        var run = await bridge.StartInvocationTrial("outer");
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 1 && bridge.Alta.Sessions[0].Turns.Count == 1, "the prompt is sent");
        var session = bridge.Alta.Sessions[0];
        bridge.Alta.Runs(session, ["ask", "--stdin"], """{"questions":[{"title":"Target","question":"Which target?","choices":[{"title":"A"},{"title":"B"}]}]}""");
        bridge.Alta.Finish(session, "I wait for the answer.");
        var scope = await Scope(bridge, run.Id, "first", "ask", "asking");
        await using (var db = bridge.Core.Store.Open())
            Assert.Equal("**Target**\n\nWhich target?\n\n- A\n- B", (await db.Blocks.SingleAsync(b => b.RunId == run.Id && b.InvocationId == scope && b.BlockId == "ask")).Question);

        var beside = await bridge.Session(bridge.Here.Id, "A", null, "answer", run.Id, "--invocation", scope, "--block", "ask", "--round", "0", "--attempt", "0", "--generation", "0", "--stdin");
        Assert.Equal(1, beside.ExitCode);
        Assert.Contains("on a card in the session", beside.Error);
        Assert.Single(bridge.Alta.Sent(session.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Answer_submission_releases_the_run_gate_and_only_definite_nondelivery_releases_the_question(bool rejected)
    {
        await using var bridge = await Bridge.Start();
        WriteTrial(bridge, """{"id":"ask","type":"agent","prompt":"Ask in this invocation."}""", "next", parallel: false);
        bridge.Alta.Answer = prompt => prompt.StartsWith("Factory ", StringComparison.Ordinal) ? "Which target?" : Bridge.Result("next");
        var run = await bridge.StartInvocationTrial("outer");
        var scope = await Scope(bridge, run.Id, "first", "ask", "asking");
        var step = new InvocationBlockRef(scope, "ask", 0, 0);
        string connection;
        await using (var db = bridge.Core.Store.Open()) connection = (await db.Runs.SingleAsync(r => r.Id == run.Id)).Connection;
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge.Alta.BeforeCall = async call =>
        {
            if (call is not { Args: ["session", "send", ..], Stdin: "first reply" }) return null;
            held.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(15));
            if (!rejected) throw new IOException("Fixture: connection lost before a submission receipt.");
            return new PluginAltaCommandResult
            {
                ExitCode = 1, TranscriptJsonl = """{"type":"alta.error","code":"session.notFound","message":"Fixture: rejected before enqueue."}"""
            };
        };
        var coordinates = new[] { run.Id, "--invocation", scope, "--block", "ask", "--round", "0", "--attempt", "0" };
        var submitting = bridge.Session(bridge.Here.Id, "first reply", null, ["answer", .. coordinates, "--stdin"]);
        try
        {
            await held.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await Assert.ThrowsAsync<FactoryException>(() => bridge.Core.Engine.AnswerInInvocation(run.Id, step, "duplicate",
                connection, (_, _) => throw new InvalidOperationException("Duplicate escaped the reservation.")).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(submitting.IsCompleted);
        }
        finally { release.TrySetResult(); }
        Assert.Equal(1, (await submitting).ExitCode);
        await using (var db = bridge.Core.Store.Open())
        {
            var reservation = await db.Calls.SingleAsync(c => c.RunId == run.Id && c.Name == "invocation.answer");
            Assert.Equal(rejected, reservation.EndedAt != null);
            Assert.Equal(rejected ? "not-delivered" : null, reservation.Result);
        }
        if (!rejected)
        {
            Assert.Equal(1, (await bridge.Session(bridge.Here.Id, "blind retry", null, ["answer", .. coordinates, "--stdin"])).ExitCode);
            Assert.DoesNotContain(bridge.Alta.Calls, c => c.Stdin == "blind retry");
            bridge.Ui.Confirm = message => Task.FromResult(message.Contains("Question turn:"));
            bridge.Ui.ReviewReason = "Fixture: checked the turn history and pending prompts.";
            Assert.Equal(1, (await bridge.Command(bridge.Here.Id, null, null, "agent-fixture", ["review-answer", .. coordinates])).ExitCode);
            var reviewed = await bridge.Flow(bridge.Here.Id, ["review-answer", .. coordinates]);
            Assert.True(reviewed.ExitCode == 0, reviewed.Stderr);
        }
        var accepted = await bridge.Session(bridge.Here.Id, "replacement", null, ["answer", .. coordinates, "--stdin"]);
        Assert.True(accepted.ExitCode == 0, accepted.Stderr);
        await Bridge.Until(async () => (await bridge.Show(run.Id))["status"]!.ToString() == "finished", "replacement answer ends the scope");
        Assert.Equal(1, (await bridge.Session(bridge.Here.Id, "late", null, ["answer", .. coordinates, "--stdin"])).ExitCode);
        Assert.DoesNotContain(bridge.Alta.Calls, c => c.Stdin == "late");
    }

    [Fact]
    public async Task Retry_preview_binds_the_failed_block_generation_and_the_whole_failed_attempt()
    {
        await using var bridge = await Bridge.Start();
        var command = JsonSerializer.Serialize(new { id = "gate", type = "command", command = TestShell.Of("test -f allow", "if exist allow (exit /b 0) else (exit /b 1)") });
        WriteTrial(bridge, command, "pass", parallel: false);
        var run = await bridge.StartInvocationTrial("outer");
        var scope = await Scope(bridge, run.Id, "first", "gate", "failed");
        await Stopped();
        var block = new[] { "retry", run.Id, "--invocation", scope, "--block", "gate", "--round", "0", "--attempt", "0" };
        var preview = await bridge.Flow(bridge.Here.Id, [.. block, "--preview"]);
        Assert.True(preview.ExitCode == 0, preview.Stderr);
        Assert.NotEmpty(preview.Result["effects"]!.AsArray());
        var token = preview.Result["confirmation"]!.ToString();
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, [.. block, "--confirm", "stale"])).ExitCode);
        var retried = await bridge.Flow(bridge.Here.Id, [.. block, "--confirm", token]);
        Assert.True(retried.ExitCode == 0, retried.Stderr);
        Assert.Equal(scope, await Scope(bridge, run.Id, "first", "gate", "failed"));
        await Stopped();
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, [.. block, "--confirm", token])).ExitCode);
        var whole = new[] { "retry", run.Id, "--invocation", scope };
        var all = await bridge.Flow(bridge.Here.Id, [.. whole, "--preview"]);
        Assert.True(all.ExitCode == 0, all.Stderr);
        File.WriteAllText(Path.Combine(bridge.Here.Path, "allow"), "fixture");
        var repeated = await bridge.Flow(bridge.Here.Id, [.. whole, "--confirm", all.Result["confirmation"]!.ToString()]);
        Assert.True(repeated.ExitCode == 0, repeated.Stderr);
        await Bridge.Until(async () => (await bridge.Show(run.Id))["status"]!.ToString() == "finished", "new invocation succeeds");
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, [.. whole, "--preview"])).ExitCode);

        Task Stopped() => Bridge.Until(async () =>
        {
            await using var db = bridge.Core.Store.Open();
            return await db.Invocations.AnyAsync(i => i.Id == scope && i.StopState == "confirmed");
        }, "failed attempt stops");
    }

    [Fact]
    public async Task Root_stop_review_requires_each_child_and_a_fresh_interactive_confirmation()
    {
        await using var bridge = await Bridge.Start();
        WriteTrial(bridge, """{"id":"work","type":"agent","prompt":"Keep working."}""", "next", parallel: false);
        bridge.Alta.Answer = _ => null;
        var run = await bridge.StartInvocationTrial("outer");
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 1, "the work is live");
        var stop = await bridge.Flow(bridge.Here.Id, "cancel", run.Id);
        Assert.Equal("uncertain", stop.Result["cancellation"]!.ToString());
        var scope = stop.Result["invocations"]![0]!["id"]!.ToString();
        var child = new[] { "review-stop", run.Id, "--invocation", scope };
        var preview = await bridge.Flow(bridge.Here.Id, [.. child, "--preview"]);
        Assert.Equal(0, preview.ExitCode);
        Assert.Single(preview.Result["openCalls"]!.AsArray());
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, child)).ExitCode); // no native UI; also no session id
        bridge.Ui.Confirm = _ => Task.FromResult(true);
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, child)).ExitCode); // neither a click alone nor a missing reason suffices
        bridge.Ui.ReviewReason = "Fixture: verified the listed agent stopped.";
        Assert.Equal(1, (await bridge.Session(bridge.Here.Id, null, "session-fixture", child)).ExitCode);
        Assert.Equal(1, (await bridge.Command(bridge.Here.Id, null, null, "agent-fixture", child)).ExitCode);
        Assert.Equal(0, (await bridge.Command(bridge.Here.Id, null, null, "agent-fixture", [.. child, "--preview"])).ExitCode);
        bridge.Ui.Confirm = async message =>
        {
            Assert.Contains(scope, message);
            await using var db = bridge.Core.Store.Open();
            var stopped = await db.Invocations.SingleAsync(i => i.Id == scope);
            stopped.EndedAt = stopped.EndedAt!.Value.AddSeconds(1);
            await db.SaveChangesAsync();
            return true;
        };
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, child)).ExitCode); // evidence changed while reviewing
        bridge.Ui.Confirm = _ => Task.FromResult(true);
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, "review-stop", run.Id)).ExitCode);
        var reviewed = await bridge.Flow(bridge.Here.Id, child);
        Assert.True(reviewed.ExitCode == 0, reviewed.Stderr);
        var root = await bridge.Flow(bridge.Here.Id, "review-stop", run.Id);
        Assert.True(root.ExitCode == 0, root.Stderr);
        Assert.Equal("uncertain", root.Result["cancellation"]!.ToString()); // does not fabricate a Worker outcome
        await using var saved = bridge.Core.Store.Open();
        Assert.NotNull((await saved.Runs.SingleAsync(r => r.Id == run.Id)).StopReviewedAt);
        var reviews = await saved.Events.Where(e => e.RunId == run.Id && (e.Kind == "root-stop-reviewed" || e.Kind == "invocation-stop-confirmed-by-person")).ToListAsync();
        Assert.Equal(2, reviews.Count);
        Assert.All(reviews, e => Assert.Contains("Fixture: verified", e.Detail));
    }

    [Fact]
    public async Task Merge_uncertainty_can_only_be_released_by_reviewing_the_exact_call_in_the_host()
    {
        await using var bridge = await Bridge.Start();
        bridge.Workflow(bridge.Here, "landing", false, [new { id = "land", type = "merge", pullRequest = "42", deleteBranch = false }],
            ["start.next -> land", "land.merged -> end"]);
        var attempted = 0;
        bridge.Core.Runner.MergeCli = (_, args) => Task.FromResult(args is ["pr", "merge", ..] && Interlocked.Increment(ref attempted) == 1
            ? new CliResult(Cli.TimedOut, "", "The connection ended without a response.") : new CliResult(0, """{"state":"MERGED"}""", ""));
        var started = await bridge.Session(bridge.Here.Id, "Local fixture", null, "start", "--workflow", "landing", "--stdin");
        Assert.True(started.ExitCode == 0, started.Stderr);
        var id = started.Result["id"]!.ToString();
        await Bridge.Until(async () => (await bridge.Show(id))["status"]!.ToString() == "blocked", "merge needs review");
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, "retry", id, "--block", "land")).ExitCode);
        Assert.Equal(1, attempted);
        var listed = await bridge.Flow(bridge.Here.Id, "review-merge", id);
        var call = Assert.Single(listed.Result.AsArray())!["call"]!.ToString();
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, "review-merge", id, "--call", call, "--outcome", "not-applied")).ExitCode);
        bridge.Ui.Confirm = evidence =>
        {
            Assert.Contains("gh pr merge 42", evidence);
            Assert.Contains("queue entry remains pending", evidence);
            return Task.FromResult(true);
        };
        bridge.Ui.ReviewReason = "Fixture: verified PR history and empty merge queue.";
        var reviewCommand = new[] { "review-merge", id, "--call", call, "--outcome", "not-applied" };
        Assert.Equal(1, (await bridge.Session(bridge.Here.Id, null, "session-fixture", reviewCommand)).ExitCode);
        Assert.Equal(1, (await bridge.Command(bridge.Here.Id, null, null, "agent-fixture", reviewCommand)).ExitCode);
        Assert.Equal(0, (await bridge.Command(bridge.Here.Id, null, null, "agent-fixture", "review-merge", id)).ExitCode);
        var reviewed = await bridge.Flow(bridge.Here.Id, "review-merge", id, "--call", call, "--outcome", "not-applied");
        Assert.True(reviewed.ExitCode == 0, reviewed.Stderr);
        Assert.Equal(1, attempted);
        var retry = await bridge.Flow(bridge.Here.Id, "retry", id, "--block", "land");
        Assert.True(retry.ExitCode == 0, retry.Stderr);
        await Bridge.Until(async () => (await bridge.Show(id))["status"]!.ToString() == "finished", "explicit retry after review lands");
        Assert.Equal(2, attempted);
    }

    [Fact]
    public async Task A_legacy_done_refusal_with_an_uncertain_intent_can_be_reviewed_without_repeating_it()
    {
        await using var bridge = await Bridge.Start();
        bridge.Workflow(bridge.Here, "landing", false, [new { id = "land", type = "merge", pullRequest = "42", deleteBranch = false }],
            ["start.next -> land", "land.merged -> end"]);
        var attempts = 0;
        bridge.Core.Runner.MergeCli = (_, args) =>
        {
            if (args is ["pr", "merge", ..]) { Interlocked.Increment(ref attempts); return Task.FromResult(new CliResult(Cli.TimedOut, "", "")); }
            return Task.FromResult(new CliResult(0, "", ""));
        };
        var started = await bridge.Session(bridge.Here.Id, "Local fixture", null, "start", "--workflow", "landing", "--stdin");
        Assert.True(started.ExitCode == 0, started.Stderr);
        var id = started.Result["id"]!.ToString();
        await Bridge.Until(async () => (await bridge.Show(id))["status"]!.ToString() == "blocked", "the fixture has an uncertain intent");
        await bridge.Core.Engine.Settled();
        await using (var db = bridge.Core.Store.Open())
        {
            var row = await db.Blocks.SingleAsync(r => r.RunId == id);
            var run = await db.Runs.SingleAsync(r => r.Id == id);
            row.Status = BlockStatus.Done;
            row.Port = "refused";
            run.Status = RunStatus.Finished;
            run.EndedAt = row.EndedAt;
            await db.SaveChangesAsync();
        }
        var call = Assert.Single((await bridge.Flow(bridge.Here.Id, "review-merge", id)).Result.AsArray())!["call"]!.ToString();
        var args = new[] { "review-merge", id, "--call", call, "--outcome", "not-applied" };
        bridge.Ui.Confirm = _ => Task.FromResult(true);
        bridge.Ui.ReviewReason = "Fixture: the PR and queue were verified.";
        Assert.Equal(1, (await bridge.Command(bridge.Here.Id, null, null, "agent-fixture", args)).ExitCode);
        var reviewed = await bridge.Flow(bridge.Here.Id, args);
        Assert.True(reviewed.ExitCode == 0, reviewed.Stderr);
        Assert.Equal(1, attempts);
        Assert.Empty((await bridge.Flow(bridge.Here.Id, "review-merge", id)).Result.AsArray());
        Assert.Equal("refused", (await bridge.Show(id))["blocks"]![0]!["port"]!.ToString());
    }

    [Fact]
    public async Task A_reviewed_local_merge_retry_gets_fresh_checks_and_a_fresh_pr_observation()
    {
        await using var bridge = await Bridge.Start();
        WriteTrial(bridge, """{"id":"land","type":"merge","pullRequest":"42","deleteBranch":false}""", "merged", parallel: false);
        var checks = 0;
        var observed = 0;
        var mutations = 0;
        bridge.Core.Runner.MergeCli = (_, args) =>
        {
            if (args is ["pr", "checks", ..]) Interlocked.Increment(ref checks);
            if (args is ["pr", "merge", ..]) Interlocked.Increment(ref mutations);
            var output = args is ["pr", "view", ..]
                ? Interlocked.Increment(ref observed) == 1 ? """{"state":"OPEN"}""" : """{"state":"MERGED"}"""
                : "";
            return Task.FromResult(new CliResult(0, output, ""));
        };
        var run = await bridge.StartInvocationTrial("outer");
        var scope = await Scope(bridge, run.Id, "first", "land", "failed");
        await Bridge.Until(async () =>
        {
            await using var db = bridge.Core.Store.Open();
            return await db.Invocations.AnyAsync(i => i.Id == scope && i.StopState == "uncertain");
        }, "queued merge leaves an uncertain stop");
        var retry = new[] { "retry", run.Id, "--invocation", scope, "--block", "land", "--attempt", "0", "--round", "0" };
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, [.. retry, "--preview"])).ExitCode);
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, "review-stop", run.Id, "--invocation", scope, "--preview")).ExitCode);
        var listed = await bridge.Flow(bridge.Here.Id, "review-merge", run.Id);
        var call = Assert.Single(listed.Result.AsArray())!["call"]!.ToString();
        bridge.Ui.Confirm = _ => Task.FromResult(true);
        bridge.Ui.ReviewReason = "Fixture: the earlier request was not applied and nothing is pending.";
        var review = await bridge.Flow(bridge.Here.Id, "review-merge", run.Id, "--call", call, "--outcome", "not-applied");
        Assert.True(review.ExitCode == 0, review.Stderr);
        var stop = await bridge.Flow(bridge.Here.Id, "review-stop", run.Id, "--invocation", scope);
        Assert.True(stop.ExitCode == 0, stop.Stderr);
        var preview = await bridge.Flow(bridge.Here.Id, [.. retry, "--preview"]);
        Assert.True(preview.ExitCode == 0, preview.Stderr);
        Assert.Equal(3, preview.Result["effects"]!.AsArray().Count);
        var repeated = await bridge.Flow(bridge.Here.Id, [.. retry, "--confirm", preview.Result["confirmation"]!.ToString()]);
        Assert.True(repeated.ExitCode == 0, repeated.Stderr);
        await Bridge.Until(async () =>
        {
            await using var db = bridge.Core.Store.Open();
            var retried = await db.Blocks.SingleAsync(b => b.RunId == run.Id && b.InvocationId == scope && b.BlockId == "land");
            Assert.False(retried.WorkGeneration > 0 && retried.Status == BlockStatus.Failed, retried.Reason);
            return (await bridge.Show(run.Id))["status"]!.ToString() == "finished";
        }, "reviewed merge retry finishes");
        Assert.Equal((2, 2, 2), (checks, mutations, observed));
    }

    private static async Task<string> Scope(Bridge bridge, string run, string caller, string block, string status)
    {
        string? scopeId = null;
        await Bridge.Until(async () =>
        {
            await using var db = bridge.Core.Store.Open();
            scopeId = await db.Invocations.Where(i => i.RunId == run && i.BlockId == caller)
                .Where(i => db.Blocks.Any(b => b.RunId == run && b.InvocationId == i.Id && b.BlockId == block && b.Status == status))
                .Select(i => i.Id).SingleOrDefaultAsync();
            return scopeId != null;
        }, $"{caller}/{block} reaches {status}");
        return scopeId!;
    }

    private static void WriteTrial(Bridge bridge, string step, string pass, bool parallel = true, string? otherPort = null)
    {
        var id = JsonNode.Parse(step)!["id"]!.ToString();
        var other = otherPort == null ? "" : $$""",{"from":"{{id}}","port":"{{otherPort}}","to":"done"}""";
        Write("leaf", $$"""
            {"version":4,"blocks":[{{step}},{"id":"done","type":"exit"}],
             "connections":[{"from":"start","port":"next","to":"{{id}}"},{"from":"{{id}}","port":"{{pass}}","to":"done"}{{other}}]}
            """);
        var second = parallel ? """,{"id":"second","type":"flow","flow":"leaf","ports":["done"]}""" : "";
        var edges = parallel ? """,{"from":"start","port":"next","to":"second"},{"from":"second","port":"done","to":"end"}""" : "";
        Write("outer", $$"""
            {"version":4,"blocks":[{"id":"first","type":"flow","flow":"leaf","ports":["done"]}{{second}}],
             "connections":[{"from":"start","port":"next","to":"first"},{"from":"first","port":"done","to":"end"}{{edges}}]}
            """);

        void Write(string name, string json) =>
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows", name)).FullName, "workflow.json"), json);
    }
}
