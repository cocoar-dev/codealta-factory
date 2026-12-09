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

// A prompt for an agent session. The title names the session: the same title is the same session, so a block
// that runs again talks on where it worked. The prompt begins with "Factory <Id>" on a line of its own, which
// is how a prompt that was sent is found again. Model is provider:model, Tier is quick, standard or complex.
// Worktree is "" for the folder of the project, "new" for a worktree of its own (from Base, a commit, or from
// where the project stands), or the path of an existing one. After is the last turn the service has seen.
// Reply answers the question the agent asked in the turn After: it goes once into a session that is still there,
// its first line "Factory <Id> reply <After>" says that it was sent. A session that is gone is created anew and
// gets Prompt, which then holds the question and its answers.
public sealed record AgentRequest(string Id, string Project, string? Space, string Title, string Prompt,
    string? Profile, string? Model, string? Tier, string? Reasoning, string Worktree, string? Base, bool SubSessions, string? After, string? Reply = null);

public sealed record AgentSession(string Id, string Session, string? Worktree);

// A turn of the session ended, or the session could not be created or prompted (Session and Turn are null then).
// Prompt is what the turn began with, such as the answer a person wrote in the session; PromptFrom is "canvas" when
// the plugin sent that answer from the Factory canvas.
public sealed record AgentTurn(string Id, string? Session, string? Turn, bool Ok, string? Text, string? Error, string? Prompt = null, string? PromptFrom = null);

public sealed record AgentNotice(string Session, string Title, Message Body);

// Where the task of a run comes from: text (typed), workItem (a task of CodeAlta), issue (GitHub issue) or pr (GitHub pull request).
// A comment reads "author, time: text".
// HeadBranch and BaseBranch are those of a pull request: the branch it comes from and the one it goes to.
public sealed record RunSource(string Kind, string? Id, string? Title, string? Url, string? Body, string[] Labels, string[] Comments,
    string? HeadBranch = null, string? BaseBranch = null);

// Where a question of an agent was put to the source of its run: Url of the comment, its id, and when it was written (UTC).
public sealed record SourceQuestion(string Kind, string Url, string CommentId, string AskedAt);

// The question has been answered: the source as it is now, and the comments that answer it ("author, time: text").
public sealed record SourceAnswer(RunSource Source, string[] Replies);

// Language is the language of the texts the service writes for agents, de or en.
// How a run was started. Kind: canvas (a person in the Factory canvas), trigger (a rule of triggers.json; Id names it),
// agent (alta factory start in a session of CodeAlta; Id is the session) or alta (alta factory start with no session:
// from a terminal, or from a script of an automation that runs without a model).
public sealed record RunOrigin(string Kind, string? Id = null);

public sealed record StartRunRequest(string Workflow, string Project, string ProjectDirectory, string Task,
    string? Space = null, string Language = "en", RunSource? Source = null, string? TargetBranch = null, string? ConcurrencyKey = null,
    RunOrigin? Origin = null);

// Status is running, asking (an agent needs an answer: Question, in its Session, and at QuestionUrl when it was put
// to the source of the run), waiting (for a decision), failed, done, or cancelled (with its run).
// StartedAt and EndedAt are times in UTC.
public sealed record BlockInfo(string Block, int Round, string Status, string? Port, string? Output, Message? Reason,
    string? Session = null, string? Question = null, string? StartedAt = null, string? EndedAt = null, string? QuestionUrl = null,
    DialogEntry[]? Dialog = null, string? Brief = null);

// A question an agent of a block asked the person, and its answer once there is one. AnsweredIn: source (the issue
// or pull request of the run), session (the agent's session) or canvas (the Factory canvas or alta factory answer).
public sealed record DialogEntry(string Question, string? QuestionUrl, string AskedAt, string? Answer = null, string? AnsweredIn = null, string? AnsweredAt = null);

// Definition is the workflow as it was when the run started, without the text of its scripts; a list of runs leaves it out.
public sealed record RunInfo(string Id, string Workflow, string Project, string Status, Message? Error, string[] Waiting, BlockInfo[] Blocks,
    string CreatedAt, string Task, string? Definition, RunSource? Source = null, string? Worktree = null,
    string? TargetBranch = null, string? TargetCommit = null, string? EndedAt = null, string? ConcurrencyKey = null, string? QuestionTag = null,
    RunOrigin? Origin = null);

// The version of the plugin and of the service, which are built from one checkout: a service that says another one
// is older or newer than the plugin, and a restart brings the one that was installed with the plugin.
public static class FactoryVersion { public const string Value = "0.1.0"; }

// StartedAt in UTC, ISO 8601; DatabaseBytes the size of factory.db.
public sealed record ServiceStatus(string Version, string StartedAt, int Connections, int AgentRequests, string Home, long DatabaseBytes, ProjectRuns[] Projects);

// The runs of a project: NeedsYou counts the runs on their way with a block that asks, waits or failed.
public sealed record ProjectRuns(string Project, string Directory, int Running, int NeedsYou, int Finished, int Cancelled, string? Oldest);

// The runs a clean-up removed, and those it kept because git would not remove their worktree, as one with changes not committed.
public sealed record RunCleanup(string[] Removed, string[] Kept);

// A name for a model (provider:model) or a tier, with a reasoning effort. Workflows name the profile.
public sealed record ModelProfile(string Name, string? Model, string? Tier, string? Reasoning);

public sealed record ReportSection(Message Heading, string[] Lines);

public sealed record RunReport(string Title, ReportSection[] Sections);

// Exits: the blocks of type "exit" of a workflow, the ports it has as a subflow.
public sealed record WorkflowSummary(string Name, string? DisplayName, int Errors, string[]? Exits = null);

// An agent preset the editor offers: its name as a block uses it, where it lies (project or shared) and its file, the
// version of its file, and what it sets. Prompt is its task.
public sealed record PresetSummary(string Name, string Origin, string Path, string Version, string Prompt, string? DisplayName, string? Description,
    string[]? Ports, string[]? Outputs, string? Profile, string? ModelProfile, string? Model, string? Tier, string? Reasoning, bool? Report);

// Definition is the JSON of workflow.json. Version changes whenever the file does. Modules are the type declarations of what scripts import.
// Folder is the full path of the workflow's folder: a shared workflow is not in the project.
public sealed record WorkflowDocument(string Name, string Version, string Definition, Message[] Errors, string Modules, string Folder);

public sealed record SaveResult(string Version, Message[] Errors, bool Conflict);

// Trigger configuration (.alta/factory/triggers.json) — source-agnostic: each rule maps a tag or schedule
// to a workflow and optional tag transitions handled through the abstract source channel.
public sealed record TriggerActions(string[]? AddTags = null, string[]? RemoveTags = null, string? CommentMarker = null);

public sealed record TriggerRule(
    string Id,
    string Kind,
    string Workflow,
    string? Tag = null,
    string? Cron = null,
    string? Interval = null,
    string? Task = null,
    string? TargetBranch = null,
    TriggerActions? OnStart = null,
    TriggerActions? OnFinish = null,
    bool Enabled = true);

public sealed record TriggerConfig(int Version = 1, string? Poll = null, string? QuestionTag = null, TriggerRule[]? Triggers = null);

public sealed record TriggerDocument(string Version, string Definition, Message[] Errors);

public sealed record TriggerWatch(string Project, string ProjectDirectory, string? Space, string Language, string? DefaultBranch);

// Errors names what keeps a rule from firing; the Errors of the list are faults of the file, which stop every rule.
public sealed record TriggerStatus(string Project, string Id, string Kind, string Workflow, string? Tag, string? Schedule,
    string? LastTriggeredAt, string? LastRunId, bool Enabled, Message[] Errors);

public sealed record TriggerList(TriggerStatus[] Triggers, Message[] Errors);

// What the service tells a CodeAlta. A turn can take long and a connection can drop meanwhile, so StartAgent
// only starts the work: the session is reported with IFactoryService.AgentStarted, and every turn that ends
// from then on with AgentTurnEnded, until StopAgent. A request that comes again moves the watching to its After.
// The source of a run is also the channel its agents ask through: a question goes there as a comment, and its
// answer is read there. The service knows only these calls; which tracker is behind them is the plugin's.
[SignalARRRContract]
public interface IFactoryClient
{
    Task StartAgent(AgentRequest request);
    Task StopAgent(string id);
    Task Notify(AgentNotice notice);
    Task RunChanged(string runId, string project);
    // The source as it is now, with all its comments; null when it cannot be read.
    Task<RunSource?> ReadSource(RunSource source);
    // Puts the question of an agent to the source; null when that failed. language: the language of the run, de or en.
    Task<SourceQuestion?> PostQuestion(RunSource source, string runId, string block, string question, string language, string? questionTag = null);
    // The answer once a person has said that the question is answered; null while it is open.
    Task<SourceAnswer?> ReadAnswer(RunSource source, SourceQuestion question, string? questionTag = null);
    // The question was answered in the session: the source no longer waits, and keeps answeredInSession as a comment.
    Task SettleQuestion(RunSource source, SourceQuestion question, string? answeredInSession, string? questionTag = null);
    // Source-agnostic trigger polling & channel updates; the plugin dispatches by kind (github.issue, github.pr, ...).
    Task<RunSource[]> PollTaggedSources(string projectDirectory, string kind, string[] tags);
    Task<bool> UpdateSourceTags(RunSource source, string[] add, string[] remove);
    Task<string?> PostSourceComment(RunSource source, string? marker, string body);
    // Archives the sessions of a run that finished: they leave the lists of the window and keep their history.
    Task ArchiveSessions(string project, string[] sessions);
}

// What CodeAlta asks of the service.
[SignalARRRContract]
public interface IFactoryService
{
    Task Register(string instance);
    Task WatchProjects(TriggerWatch[] projects);
    Task AgentStarted(AgentSession session);
    Task AgentTurnEnded(AgentTurn turn);
    Task<RunInfo> StartRun(StartRunRequest request);
    Task<RunInfo[]> ListRuns(string project);
    Task<RunInfo> GetRun(string runId, bool includeOutputs);
    Task<string?> GetBlockOutput(string runId, string block, int round);
    Task<RunInfo> Decide(string runId, string block, string port, string? note);
    Task<RunInfo> Retry(string runId, string block);
    Task<RunInfo> Cancel(string runId);
    Task<RunInfo> CleanupWorktree(string runId);
    Task DeleteRun(string runId);
    // Removes the finished and cancelled runs of a project (every project when empty) that ended more than days ago
    // (0: all of them), with their worktrees.
    Task<RunCleanup> CleanupRuns(string project, int days);
    // How the service is: its version, since when it runs, what it holds and the runs of each project.
    Task<ServiceStatus> Status();
    Task<WorkflowSummary[]> ListWorkflows(string projectDirectory);
    Task<PresetSummary[]> ListAgentPresets(string projectDirectory);
    Task<WorkflowDocument> ReadWorkflow(string projectDirectory, string name);
    // expectedVersion: the version that was read; "" for a workflow that must not exist yet; null to write whatever is there.
    Task<SaveResult> SaveWorkflow(string projectDirectory, string name, string definition, string? expectedVersion);
    Task DeleteWorkflow(string projectDirectory, string name);
    Task RenameWorkflow(string projectDirectory, string name, string newName);
    // Copies a workflow with its scripts; the name of the copy.
    Task<string> DuplicateWorkflow(string projectDirectory, string name);
    Task<TriggerDocument> ReadTriggers(string projectDirectory);
    Task<SaveResult> SaveTriggers(string projectDirectory, string definition, string? expectedVersion);
    Task<TriggerList> ListTriggers(string project);
    Task<ModelProfile[]> ListModelProfiles();
    // previous: the name the profile had, to rename it; null for a new one or one that keeps its name.
    Task<ModelProfile[]> SaveModelProfile(ModelProfile profile, string? previous);
    Task<ModelProfile[]> DeleteModelProfile(string name);
    Task<RunReport> GetReport(string runId);
}
