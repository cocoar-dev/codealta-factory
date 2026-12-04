using Cocoar.SignalARRR.Contracts;

namespace Factory.Contracts;

// The bridge between the Factory service and CodeAlta. This file is compiled into both sides.

public sealed record AgentRequest(string Id, string Project, string Title, string Prompt, string? Profile, string? Tier);

public sealed record AgentResult(string Id, bool Ok, string? Text, string? Session, string? Error);

public sealed record StartRunRequest(string Workflow, string Project, string ProjectDirectory, string Task);

public sealed record BlockInfo(string Block, int Round, string Status, string? Port, string? Output, string? Reason);

public sealed record RunInfo(string Id, string Workflow, string Project, string Status, string? Error, string[] Waiting, BlockInfo[] Blocks, string CreatedAt);

// What the service asks of CodeAlta. A turn can take long and a connection can drop meanwhile,
// so the request only starts the work; its answer comes back with IFactoryService.AgentCompleted.
[SignalARRRContract]
public interface IAgentHost
{
    Task StartAgent(AgentRequest request);
}

// What CodeAlta asks of the service.
[SignalARRRContract]
public interface IFactoryService
{
    Task Register(string instance);
    Task AgentCompleted(AgentResult result);
    Task<RunInfo> StartRun(StartRunRequest request);
    Task<RunInfo[]> ListRuns(string project);
    Task<RunInfo> GetRun(string runId);
    Task<RunInfo> Decide(string runId, string block, string port, string? note);
    Task<RunInfo> Retry(string runId, string block);
}
