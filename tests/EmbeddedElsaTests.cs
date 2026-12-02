using System.Text.Json;

internal static class EmbeddedElsaTests
{
    internal static async Task Run()
    {
        const string runId = "reload-test";
        string[] steps = ["design", "implement"];
        const string firstAnswer = "Review complete\n\u2713";
        ElsaCheckpoint first;
        await using (var runtime = EmbeddedElsa.Create())
        {
            first = await runtime.Advance(runId, steps, null, null, null, default);
            Check(first is { Done: false, Bookmark: not null, Step: "design" }, "Expected the design prompt.");
            using var state = JsonDocument.Parse(first.State);
            Check(state.RootElement.GetProperty("id").GetString() == runId, "Elsa instance ID changed.");
            Check(!state.RootElement.GetProperty("output").EnumerateObject().Any(), "Prompt produced output before resume.");
        }

        ElsaCheckpoint second;
        await using (var runtime = EmbeddedElsa.Create())
        {
            Task<ElsaCheckpoint> Resume(string id, string[] nodes, string? bookmark, string? answer) =>
                runtime.Advance(id, nodes, first.State, bookmark, answer, default);
            await Reject(() => Resume(runId, steps, "wrong-bookmark", firstAnswer));
            await Reject(() => Resume(runId, steps, null, firstAnswer));
            await Reject(() => Resume(runId, steps, first.Bookmark, null));
            await Reject(() => Resume("another-run", steps, first.Bookmark, firstAnswer));
            await Reject(() => Resume(runId, ["implement", "design"], first.Bookmark, firstAnswer));

            second = await Resume(runId, steps, first.Bookmark, firstAnswer);
            Check(second is { Done: false, Bookmark: not null, Step: "implement" } &&
                  second.Bookmark != first.Bookmark, "Expected a new bookmark for implementation.");
            using var state = JsonDocument.Parse(second.State);
            var output = state.RootElement.GetProperty("output");
            Check(output.GetProperty("design").GetString() == firstAnswer && !output.TryGetProperty("implement", out _),
                "Expected only the resumed design result.");
        }

        await using (var runtime = EmbeddedElsa.Create())
        {
            await Reject(() => runtime.Advance(runId, steps, second.State, first.Bookmark, "stale", default));
            var final = await runtime.Advance(runId, steps, second.State, second.Bookmark, "", default);
            Check(final is { Done: true, Bookmark: null, Step: null }, "Elsa did not finish after both prompts.");
            using var state = JsonDocument.Parse(final.State);
            var output = state.RootElement.GetProperty("output");
            Check(state.RootElement.GetProperty("subStatus").GetString() == "Finished" &&
                  output.GetProperty("design").GetString() == firstAnswer && output.GetProperty("implement").GetString() == "",
                "Finished workflow must retain both answers, including an empty answer.");
            await Reject(() => runtime.Advance(runId, steps, final.State, second.Bookmark, "late", default));

            async Task RunIndependent(string id)
            {
                var pending = await runtime.Advance(id, ["shared-node"], null, null, null, default);
                var done = await runtime.Advance(id, ["shared-node"], pending.State, pending.Bookmark, id, default);
                using var result = JsonDocument.Parse(done.State);
                Check(done.Done && result.RootElement.GetProperty("output").GetProperty("shared-node").GetString() == id,
                    "Concurrent workflow answers crossed runs.");
            }

            await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() => RunIndependent($"concurrent-{i}"))));
        }
    }

    private static async Task Reject(Func<Task<ElsaCheckpoint>> advance)
    {
        try { await advance(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Invalid Elsa resume was accepted.");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }
}
