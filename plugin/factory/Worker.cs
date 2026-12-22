using System.Text.Json;
using CodeAlta.Agent;
using CodeAlta.Agent.Runtime;
using CodeAlta.Plugins.Abstractions;
using Factory.Contracts;

public sealed partial class FactoryPlugin
{
    // A ready issue belongs to a CodeAlta session. Let the host run its one tool call with that
    // session's permissions and identity, without asking a language model to copy the script call.
    public override IEnumerable<PluginModelProviderContribution> GetModelProviders()
    {
        yield return new PluginModelProviderContribution
        {
            ProviderType = "factory-worker",
            DisplayName = "Factory worker (no AI)",
            CreateRuntime = context => WorkerRuntime(context.Descriptor)
        };
    }

    internal static AgentModelProviderRuntime WorkerRuntime(ModelProviderDescriptor descriptor) =>
        new(descriptor, new ModelProviderRuntimeDescriptor
        {
            ProtocolFamily = "factory-worker",
            ProviderKey = descriptor.ProviderId.Value,
            DisplayName = descriptor.DisplayName,
            TransportKind = AgentTransportKind.OpenAIResponses
        }, new WorkerExecutor());

    private sealed class WorkerExecutor : IModelProviderTurnExecutor, IModelProviderModelCatalog
    {
        public Task<IReadOnlyList<AgentModelInfo>> ListModelsAsync(ModelProviderRuntimeDescriptor provider, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgentModelInfo>>([new AgentModelInfo("worker", DisplayName: "Factory worker (no AI)",
                Capabilities: new Dictionary<string, object?> { ["supportsTools"] = true })]);

        public Task<AgentTurnResponse> ExecuteTurnAsync(AgentTurnRequest request, Func<AgentTurnDelta, CancellationToken, ValueTask> onUpdate,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new AgentTurnResponse
            {
                AssistantMessage = new AgentConversationMessage(AgentConversationRole.Assistant, [Reply(request)])
            });
        }

        private static AgentMessagePart Reply(AgentTurnRequest request)
        {
            // The tool result and the later background notification must never start another run.
            var last = request.Conversation.LastOrDefault();
            if (last is { Role: AgentConversationRole.Tool, Parts: [AgentMessagePart.ToolResult result] })
                return new AgentMessagePart.Text(result.Result.Success ? "See the Factory worker script for progress and results."
                    : "Factory worker script failed: " + result.Result.Error);
            if (last is { Role: AgentConversationRole.User, Parts: [AgentMessagePart.Text text], IsInteractiveUserInput: false })
            {
                if (text.Value.StartsWith("Script run-", StringComparison.Ordinal))
                    return new AgentMessagePart.Text("Factory worker script ended. See its result above.");
                if (request.Conversation.Count == 1 && request.Tools.Any(tool => tool.Spec.Name == "exec")
                    && Arguments(text.Value) is { } json)
                {
                    // A long wait belongs to the background script, not to the session's first turn.
                    var code = "// @exec: {\"title\": \"factory/worker\", \"yield_ms\": 1}\nreturn await workflow(\"factory/worker\", JSON.parse(" + JsonSerializer.Serialize(json) + "));";
                    return new AgentMessagePart.ToolCall(Guid.NewGuid().ToString("N"), "exec", JsonSerializer.SerializeToElement(new { code }));
                }
            }
            return new AgentMessagePart.Text("Factory worker requires an issue@ready automation running factory/worker with exec. No work started.");
        }

        // CodeAlta 5.3 gives the provider a script prompt, not structured arguments. Accept just
        // the JSON of that one library call. Never execute the supplied JavaScript. The script
        // itself verifies the actual automation and issue via alta.automation.current().
        private static string? Arguments(string prompt)
        {
            const string prefix = "return await workflow(\"factory/worker\", ";
            var lines = prompt.ReplaceLineEndings("\n").Split('\n');
            if (lines is not [var header, "", "```js", "// @exec: {\"title\": \"factory/worker\"}", var call, "```", var finish]
                || !header.StartsWith("Run the script `factory/worker` ", StringComparison.Ordinal)
                || !finish.StartsWith("This run holds the issue ", StringComparison.Ordinal)
                || !call.StartsWith(prefix, StringComparison.Ordinal) || !call.EndsWith(");", StringComparison.Ordinal)) return null;
            var json = call[prefix.Length..^2];
            try
            {
                using var args = JsonDocument.Parse(json);
                return args.RootElement.ValueKind == JsonValueKind.Object ? json : null;
            }
            catch (JsonException) { return null; }
        }
    }

    // A script tool, rather than a long-running alta command (the session limits those to two
    // minutes). Only the owning session can wait for a run. Never send block outputs to it.
    public override IEnumerable<PluginAgentToolContribution> GetAgentTools()
    {
        var input = JsonSerializer.SerializeToElement(new
        {
            type = "object", properties = new { runId = new { type = "string" } }, required = new[] { "runId" }, additionalProperties = false
        });
        yield return AgentTool.Create(new AgentToolDefinition(
            new AgentToolSpec("factory_wait", "Wait for the Factory run started by this session to end.", input)
            {
                Exposure = AgentToolExposure.Scripts, ReadOnly = true, Idempotent = true,
                OutputSchema = JsonSerializer.SerializeToElement(new { type = "object" })
            }, WaitForWorker));
    }

    private event Action<string?>? workerChanged;
    private readonly CancellationTokenSource workerShutdown = new();

    public override ValueTask OnDeactivatingAsync(CancellationToken cancellationToken = default)
    {
        workerShutdown.Cancel();
        return ValueTask.CompletedTask;
    }

    private static bool OwnedRun(RunInfo run, string session, RunInfo? previous)
    {
        if (previous == null) return run.Origin is { Kind: "agent" } && run.Origin.Id == session;
        if (run.Project != previous.Project || run.Source?.Kind != previous.Source?.Kind ||
            run.Source?.Id != previous.Source?.Id || !string.Equals(run.Source?.Url, previous.Source?.Url, StringComparison.OrdinalIgnoreCase))
            return false;
        return previous is { Status: "cancelled", Cancellation: "restarted" }
            ? previous.RestartedBy == run.Id && run.RestartOf == previous.Id && run.Workflow == previous.Workflow
            : previous.ContinuedBy == run.Id && run.Continues == previous.Id;
    }

    private async Task<AgentToolResult> WaitForWorker(AgentToolInvocation invocation, CancellationToken cancellation)
    {
        var id = Field(invocation.Arguments, "runId");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(invocation.SessionId))
            return new(false, [], "A Factory run and its session are required.");

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, workerShutdown.Token);
        var token = stop.Token;
        RunInfo? previous = null;
        var checks = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            // Subscribe before reading: a run can finish during the read, or even before the
            // worker first waits. A reconnect (null) wakes every waiter to catch missed events.
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var watched = id;
            void Wake(string? runId)
            {
                if (runId == null || runId == watched) changed.TrySetResult();
            }
            workerChanged += Wake;
            try
            {
                if (service is { } factory)
                {
                    RunInfo run;
                    try { run = await factory.GetRun(id, false).WaitAsync(TimeSpan.FromSeconds(30), token); }
                    catch (Exception error) when (!token.IsCancellationRequested &&
                        (service != factory || error is IOException or TimeoutException or OperationCanceledException or ObjectDisposedException))
                    {
                        // The read can fail before the connection reports its close. Retry the
                        // read after reconnecting, never the start or the completion command.
                        if (service == factory) await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromSeconds(5), token));
                        continue;
                    }
                    checks++;
                    if (run.Id != id || !OwnedRun(run, invocation.SessionId, previous))
                        return new(false, [], "This session does not own the Factory run.");

                    var next = run switch
                    {
                        { Status: "finished", Outcome: "continued" } => run.ContinuedBy,
                        { Status: "cancelled", Cancellation: "restarted" } => run.RestartedBy,
                        _ => null
                    };
                    if (next != null)
                    {
                        previous = run;
                        id = next;
                        continue;
                    }
                    if (run.Status is not ("running" or "queued" or "blocked") &&
                        run is not { Status: "cancelled", Cancellation: "pending" })
                    {
                        var result = new
                        {
                            run.Id, run.Project, run.Status, run.Outcome, run.Cancellation, checks,
                            Source = run.Source is { } source ? new { source.Kind, source.Id, source.Url } : null
                        };
                        return new(true, [new AgentToolResultItem.Text($"Factory run {id}: {run.Status}")])
                            { Structured = JsonSerializer.SerializeToElement(result, Web) };
                    }
                }
                // SignalR notifications are best effort. A lost one must not hold the issue forever.
                try { await changed.Task.WaitAsync(TimeSpan.FromMinutes(5), token); }
                catch (TimeoutException) { }
            }
            finally { workerChanged -= Wake; }
        }
    }

    private const string WorkerScript = """
        // Experiment: this runs in the issue worker's own session, not in direct mode.
        export const meta = {
            name: "factory/worker",
            description: "Start one Factory workflow for a ready GitHub issue; keep the worker until the workflow ends.",
            whenToUse: "Only as the session script of an issue@ready automation. Do not finish the worker separately.",
            params: {
                event: { type: "object", description: "The issue event supplied by CodeAlta." },
                workflow: { type: "string", optional: true, description: "Workflow name or fallback for routes." },
                routes: { type: "object", optional: true, description: "Issue labels to workflow names, as in factory/start." }
            }
        };

        const issue = args.event;
        const current = await alta.automation.current();
        const records = Array.isArray(current) ? current : [current];
        const worker = records.find(r => r?.type === "alta.automation.run");
        const automation = records.find(r => r?.type === "alta.automation");
        if (worker?.trigger !== "issue" || worker.status !== "running" || !worker.id || !worker.sessionId ||
            automation?.script !== "factory/worker" || automation.triggers?.length !== 1 || !/^issue@ready(?:$|:)/.test(automation.triggers[0]) ||
            issue?.kind !== "issue" || issue.event !== "ready" || !Number.isInteger(issue.number) ||
            !issue.repository || issue.url?.toLowerCase() !== `https://github.com/${issue.repository}/issues/${issue.number}`.toLowerCase() ||
            worker.detail?.split(" ")[0] !== "#" + issue.number) {
            throw new Error("Expected the running session of a single issue@ready trigger for this issue. Do not start a run.");
        }

        const review = reason => {
            throw new Error(`Worker ${worker.id}, issue #${issue.number}: ${reason}. Check both runs manually; do not restart or settle automatically.`);
        };

        if (typeof tools.factory_wait !== "function") review("The Factory wait tool is unavailable");

        // Record only the ID for replay, not an entire run with potentially large block outputs.
        const first = await step("start", async () => {
            let started;
            try {
                const {run} = await workflow("factory/start", args);
                started = run?.result;
            } catch (error) {
                review(`Factory start not confirmed: ${error.message}`);
            }
            if (!started?.id || started.origin?.kind !== "agent" || started.origin.id !== worker.sessionId)
                review("Factory returned no run owned by this session");
            return started.id;
        });

        log(`Worker ${worker.id}, issue #${issue.number}: waiting for Factory run ${first}`);
        let run;
        try {
            run = await tools.factory_wait({runId: first});
        } catch (error) {
            review(`Cannot follow Factory run ${first}: ${error.message}`);
        }
        if (!run?.id || run.project !== worker.projectId || run.source?.kind !== "issue" ||
            run.source.id !== String(issue.number) || run.source.url?.toLowerCase() !== issue.url.toLowerCase())
            review(`Unexpected source for Factory run ${first}`);

        const {id: runId, checks} = run;
        const cancelled = run.status === "cancelled" && run.cancellation === "confirmed";
        if (cancelled || (run.status === "finished" && ["success", "failed", "stopped"].includes(run.outcome))) {
            const outcome = cancelled ? "cancelled" : run.outcome;
            await step("finish", async () => {
                const target = {runId: worker.id};
                try {
                    const end = outcome === "success" ? await alta.automation.work.complete(target) : await alta.automation.work.fail(target);
                    const expected = outcome === "success" ? "completed" : "failed";
                    if (end?.type === "alta.automation.work.ended" && end.runId === worker.id && end.status === expected) return end.status;
                } catch (error) {
                    review(`Completion of Factory run ${runId} not confirmed: ${error.message}`);
                }
                review(`Missing or inconsistent confirmation for Factory run ${runId}`);
            });
            return {issue: issue.number, worker: worker.id, runId, outcome, checks, message: "Worker already settled. Do not issue another completion command."};
        }
        // A cancellation without proof that the work ended still holds the claim.
        review(`Factory run ${runId} is ${run.status}`);
        """;
}
