using System.Text.Json;
using Cocoar.SignalARRR.Contracts;

namespace Factory.Contracts;

// The bridge between the Factory service and CodeAlta. This file is compiled into both sides.

// A text of the service in both languages of the interface. What a script or a tool wrote is the same in both.
public sealed record Message(string De, string En)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Message Same(string text) => new(text, text);
    public string In(string language) => language == "de" ? De : En;

    // An error carries one string: both languages travel in it as JSON.
    public string ToWire() => JsonSerializer.Serialize(this, Json);

    public static Message FromWire(string text)
    {
        if (text.StartsWith('{'))
        {
            try
            {
                if (JsonSerializer.Deserialize<Message>(text, Json) is { De: not null, En: not null } message) return message;
            }
            catch (JsonException) { }
        }
        return Same(text);
    }
}

public sealed record AgentRequest(string Id, string Project, string Title, string Prompt, string? Profile, string? Tier);

public sealed record AgentResult(string Id, bool Ok, string? Text, string? Session, string? Error);

public sealed record StartRunRequest(string Workflow, string Project, string ProjectDirectory, string Task);

public sealed record BlockInfo(string Block, int Round, string Status, string? Port, string? Output, Message? Reason);

// Definition is the workflow as it was when the run started, without the text of its scripts; a list of runs leaves it out.
public sealed record RunInfo(string Id, string Workflow, string Project, string Status, Message? Error, string[] Waiting, BlockInfo[] Blocks,
    string CreatedAt, string Task, string? Definition);

public sealed record WorkflowSummary(string Name, string? DisplayName, int Errors);

// Definition is the JSON of workflow.json. Version changes whenever the file does. Modules are the type declarations of what scripts import.
public sealed record WorkflowDocument(string Name, string Version, string Definition, Message[] Errors, string Modules);

public sealed record SaveResult(string Version, Message[] Errors, bool Conflict);

// What the service tells a CodeAlta. A turn can take long and a connection can drop meanwhile,
// so StartAgent only starts the work; its answer comes back with IFactoryService.AgentCompleted.
[SignalARRRContract]
public interface IFactoryClient
{
    Task StartAgent(AgentRequest request);
    Task RunChanged(string runId, string project);
}

// What CodeAlta asks of the service.
[SignalARRRContract]
public interface IFactoryService
{
    Task Register(string instance);
    Task AgentCompleted(AgentResult result);
    Task<RunInfo> StartRun(StartRunRequest request);
    Task<RunInfo[]> ListRuns(string project);
    Task<RunInfo> GetRun(string runId, bool includeOutputs);
    Task<string?> GetBlockOutput(string runId, string block, int round);
    Task<RunInfo> Decide(string runId, string block, string port, string? note);
    Task<RunInfo> Retry(string runId, string block);
    Task<WorkflowSummary[]> ListWorkflows(string projectDirectory);
    Task<WorkflowDocument> ReadWorkflow(string projectDirectory, string name);
    // expectedVersion: the version that was read; "" for a workflow that must not exist yet; null to write whatever is there.
    Task<SaveResult> SaveWorkflow(string projectDirectory, string name, string definition, string? expectedVersion);
}
