using System.Text.Json;
using System.Text.Json.Serialization;
using Cocoar.SignalARRR.Contracts;

namespace Factory.Contracts;

// The bridge between the Factory service and CodeAlta. This file is compiled into both sides.

// How the service proves who it is before a CodeAlta sends it the token: it answers a challenge at /hello with the
// proof of service.json, which only this user can read.
public static class ServiceProof
{
    public static string Answer(string proof, string challenge) => Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes(proof), System.Text.Encoding.UTF8.GetBytes(challenge)));
}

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
// gets Prompt, which then holds the question and its answers. Followup: a shorter Prompt for a session that is there
// already, such as in a later round of the block; it has the same first line, and a session made anew gets Prompt.
public sealed record AgentRequest(string Id, string Project, string? Space, string Title, string Prompt,
    string? Profile, string? Model, string? Tier, string? Reasoning, string Worktree, string? Base, bool SubSessions, string? After, string? Reply = null,
    string? Followup = null);

public sealed record AgentSession(string Id, string Session, string? Worktree);

// A turn of the session ended, or the session could not be created or prompted (Session and Turn are null then).
// Prompt is what the turn began with, such as the answer a person wrote in the session; PromptFrom is "canvas" when
// the plugin sent that answer from the Factory canvas.
// Worktree: the worktree of the session, again with every turn, so that the service knows it even when the message
// that the session started was lost.
// Usage: what the session has cost up to the end of this turn, as CodeAlta reports it; null when it reports none.
// SubSessions: the same of each session the agent started, and of those these started, by id; their turns and how long
// they took are left out, as they run beside those of the agent.
// Card: the questions the agent put on a card of its session with alta ask, as Markdown, while that card waits for its
// answer; empty when they could not be read, null without a card.
public sealed record AgentTurn(string Id, string? Session, string? Turn, bool Ok, string? Text, string? Error, string? Prompt = null, string? PromptFrom = null,
    string? Worktree = null, SessionUsage? Usage = null, Dictionary<string, SessionUsage>? SubSessions = null, string? Card = null);

// What all turns of a session cost together so far: the model that answered last, the tokens, the cost the provider
// reported (null when it reports none) with its unit, the calls of tools, and how long the turns took. The whole
// session, as not every turn is reported: one that ends to wait for a command of its own is not, nor one that another
// model of the tier takes over.
public sealed record SessionUsage(string? Model, long InputTokens, long OutputTokens, long CachedInputTokens, long ReasoningTokens, double? Cost, string? CostUnit,
    int ToolCalls, long DurationMs, int Turns)
{
    // What came on top of what was counted before. Never less than nothing: a person can rewind a session.
    public SessionUsage Since(SessionUsage? before) => before == null ? this : this with
    {
        InputTokens = Math.Max(0, InputTokens - before.InputTokens), OutputTokens = Math.Max(0, OutputTokens - before.OutputTokens),
        CachedInputTokens = Math.Max(0, CachedInputTokens - before.CachedInputTokens), ReasoningTokens = Math.Max(0, ReasoningTokens - before.ReasoningTokens),
        Cost = Cost is { } cost ? Math.Max(0, cost - (before.CostUnit == CostUnit ? before.Cost ?? 0 : 0)) : null,
        ToolCalls = Math.Max(0, ToolCalls - before.ToolCalls), DurationMs = Math.Max(0, DurationMs - before.DurationMs), Turns = Math.Max(0, Turns - before.Turns)
    };
}

// What the agents of one round of a block cost together, over its turns, with the sessions they started. Turns and
// DurationMs are those of the agents alone. PromptChars: the size of what the Factory sent them. Models: every model
// that answered, such as a second one of a tier that took over, or that of a session an agent started.
// LastTurn: the turn counted last, so that a turn reported again after a restart is not counted twice.
// Sessions: what each session had cost when it was counted last, so that the next turn, also one of a later round in
// the same session, adds only what came since. Kept with the round, and not shown.
public sealed record BlockUsage(int Turns, string[] Models, long InputTokens, long OutputTokens, long CachedInputTokens, long ReasoningTokens, double? Cost,
    string? CostUnit, int ToolCalls, long DurationMs, long PromptChars, string? LastTurn = null, Dictionary<string, double>? Costs = null,
    Dictionary<string, SessionUsage>? Sessions = null);

// The block and port whose result started a round of a block: why it ran, and in a later round why it ran again.
// Crossed: a person, or the session of an agent, put the token behind Block by Port when continuing a run
// (RunWalk.Crossed); Round is then the round of Block the run carries when its result took Port, else -1.
public sealed record BlockCause(string Block, string Port, int Round, bool? Crossed = null);

// Something that happened to a run besides the results of its blocks, kept in the order it happened: failed (a block
// failed; Detail is the reason), round-limit, retry (Detail: the reason of the failure that was retried), decide
// (Detail: the port), cancel (Detail: the note; Restart: true when the run was cancelled to start it again, which has no
// note), restart (on the new run; Detail: the run it replaces), verdict (Detail: the verdict). By: who did it, as far as
// it is known.
public sealed record RunEvent(string At, string Kind, string? Block = null, int? Round = null, RunOrigin? By = null, string? Detail = null,
    bool? Restart = null);

// How the result of a run was judged afterwards: good, acceptable or bad, by whom, and a note.
public sealed record RunVerdict(string Value, string? Note = null, RunOrigin? By = null, string? At = null)
{
    public static readonly string[] Values = ["good", "acceptable", "bad"];
}

// Session: the session a click opens, or null to bring CodeAlta to the front.
public sealed record AgentNotice(string? Session, string Title, Message Body);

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
// How a run was started. Kind: canvas (a person in the Factory canvas), agent (alta factory start in a session of
// CodeAlta; Id is the session) or alta (alta factory start with no session: from a terminal, or from a script of an
// automation that runs without a model). Runs of earlier versions may say trigger, for a rule of triggers.json.
public sealed record RunOrigin(string Kind, string? Id = null);

// Inputs: the values of the inputs the workflow names, by name. Repos: the folder of each further repository the
// workflow names, by name. RestartOf: the run this one replaces.
public sealed record StartRunRequest(string Workflow, string Project, string ProjectDirectory, string Task,
    string? Space = null, string Language = "en", RunSource? Source = null, string? TargetBranch = null, string? ConcurrencyKey = null,
    RunOrigin? Origin = null, Dictionary<string, string>? Inputs = null, Dictionary<string, string>? Repos = null, string? RestartOf = null);

// A named value a run of a workflow starts with: asked for in the start dialog, given with --input name=value, and in
// the run {input.name} in arguments and comments, INPUT_NAME in the environment of its commands, run.Inputs in scripts.
// Pattern: a regular expression the whole value matches; Choices: the values it can have.
public sealed record WorkflowInput(string Name, string? Label = null, string? Description = null, bool? Required = null, string? Pattern = null,
    string[]? Choices = null, string? Default = null);

// A further repository the runs of a workflow work in besides the repository of the run. Where it lies on the computer
// is given when a run starts. Branch: its target branch on origin; without it, the default branch origin names then.
// In the run {repos.name.worktree|target|base} in arguments, REPO_NAME_WORKTREE|TARGET|BASE in the environment of its
// commands, run.Repos in scripts.
public sealed record WorkflowRepo(string Name, string? Label = null, string? Description = null, string? Branch = null);

// A further repository of a run: the folder it was started with, the branch and commit it is pinned to (null while the
// run waits in line), and its worktree once a block has made it. HandedTo: the run that took that worktree over when it
// continued this one; the worktree is that run's then, and this one only names where it worked.
public sealed record RunRepo(string Name, string Directory, string? TargetBranch, string? TargetCommit, string? Worktree, string? HandedTo = null);

// The environment a block gives its commands, with the references of CodeAlta in its values put in (${secret:NAME},
// ${var:NAME}, ${env:NAME}); null with the problem when one has no value here. Secrets: the values of the secrets among
// them, which the service blacks out of what it keeps.
public sealed record EnvironmentValues(Dictionary<string, string>? Values, string[] Secrets, string? Problem = null);

// Why an agent sent work back, for one of its findings. Why: missing (the requirement was written nowhere), unclear (it could
// be read in more than one way), unmet (it was clear, and the work does not meet it), untested (no test proves it) or
// defect (a technical fault no requirement speaks of). Criterion: the number of the acceptance criterion, such as AC-2.
public sealed record ReturnReason(string Why, string? Criterion = null);

// Status is running, asking (an agent needs an answer: Question, in its Session, and at QuestionUrl when it was put
// to the source of the run), waiting (for a decision), failed, done, or cancelled (with its run).
// StartedAt and EndedAt are times in UTC.
// Cause: what led to this round. Usage: what its agents cost. NotRun: the round did not start, as the round limit was
// reached. NeverBegan: a pause held the round, and its run ended before it began. Problem and Fault: what the block said was wrong, in a sentence, and where the fault lay (work, check or
// environment). Reasons: why its agent sent the work back, one for each finding. A list of runs leaves all three out.
// CarriedFrom: the run this round comes from, carried over into a run
// that continues it; it counts for no limit, cost or time of this run. CarriedChanged, CarriedUnconfirmed: as the preview
// said them when the round was carried (CarriedResult). CarriedType: the type of the block that made the round, which
// its output is of, whatever type the block of that id has now. SentBack: the run ran this round because work was sent
// back, as its limits and the counts of Insights take it, and as its agent is told it; a round at an entry also when its
// open round in the run before was. CarriedWas: the id the block had that made a carried round, when it was another one
// (a person mapped it to this block when continuing the run).
public sealed record BlockInfo(string Block, int Round, string Status, string? Port, string? Output, Message? Reason,
    string? Session = null, string? Question = null, string? StartedAt = null, string? EndedAt = null, string? QuestionUrl = null,
    DialogEntry[]? Dialog = null, string? Brief = null, BlockCause? Cause = null, BlockUsage? Usage = null, bool NotRun = false,
    string? Problem = null, string? Fault = null, InvocationMeasure? Invocation = null,
    string? CarriedFrom = null, bool CarriedChanged = false, bool CarriedUnconfirmed = false, string? CarriedType = null, bool SentBack = false,
    string? CarriedWas = null, bool NeverBegan = false, ReturnReason[]? Reasons = null)
{
    // The same evidence for the person in the decision dialog and the delegated agent.
    public const int ShownOutput = 200 * 1024;
}

// A question an agent of a block asked the person, and its answer once there is one. AnsweredIn: source (the issue
// or pull request of the run), session (the agent's session) or canvas (the Factory canvas or alta factory answer).
// Card: the question stands on a card of the session (alta ask), and only that card takes its answer: another prompt
// would leave it open beside the answer.
public sealed record DialogEntry(string Question, string? QuestionUrl, string AskedAt, string? Answer = null, string? AnsweredIn = null, string? AnsweredAt = null, bool? Card = null)
{
    [JsonIgnore] public bool WaitsOnCard => Card == true && Answer == null;
    public static readonly Message AnswerOnCard = new("Die Fragen stehen auf einer Karte in der Session des Agenten. Beantworte sie dort.",
        "The questions are on a card in the session of the agent. Answer them there.");
}

// Definition is the workflow as it was when the run started, without the text of its scripts; a list of runs leaves it out.
// Outcome: how a finished run ended, success, stopped or failed, as its end blocks say.
// RestartOf: the run this one replaced. Verdict: how its result was judged afterwards. Events: what happened to it
// besides the results of its blocks. Cancellation: pending until the runner drains, then confirmed, restarted
// (only with a verified RestartedBy), or uncertain. A missing value is never confirmation.
// besides the results of its blocks. Tokens: where the run stands, as the canvas draws it. Returns: for each connection
// that counted, was crossed as the run began, has its port reset in the run, or has a limit and is a way back as the run
// went (its target was visited before its source), how often it sent work back, counted
// across the runs this one continues since the last that began at the start or the last reset of its port; for a
// workflow of format 3 on. Pause: the run is paused and on its way; null otherwise.
public sealed record RunInfo(string Id, string Workflow, string Project, string Status, Message? Error, string[] Waiting, BlockInfo[] Blocks,
    string CreatedAt, string Task, string? Definition, RunSource? Source = null, string? Worktree = null,
    string? TargetBranch = null, string? TargetCommit = null, string? EndedAt = null, string? ConcurrencyKey = null, string? QuestionTag = null,
    RunOrigin? Origin = null, string? Outcome = null, Dictionary<string, string>? Inputs = null, bool WorkflowChanged = false, RunRepo[]? Repos = null,
    string? RestartOf = null, RunVerdict? Verdict = null, RunEvent[]? Events = null,
    string? Continues = null, string? ContinuedBy = null, Checkpoint[]? Checkpoints = null,
    string? Cancellation = null, string? RestartedBy = null, InvocationSummary[]? Invocations = null, bool? StopReviewPending = null,
    InvocationMeasure? InvocationMeasure = null, RunWalk? Walk = null, RunToken[]? Tokens = null, LineCount[]? Returns = null, RunPause? Pause = null,
    RunSubflow[]? Subflows = null);

// A subflow a run reached, as the list of the runs shows it under its run: one for each block that calls one, at its
// latest round and attempt, followed by those inside it. Path: the ids of its invocation and of those around it, the
// outermost first. Status: as of its block, or asking or waiting while something inside needs a person, or queued while
// it waits for its lock. Port: how that round ended; Before: how the round before it did. Seconds and Usage: over all
// of its rounds. Blocks: those of its workflow it reached, in that order, then the others, without a status.
public sealed record RunSubflow(string[] Path, string Block, string Workflow, int Round, string Status, string? Port, string? Before,
    double Seconds, BlockUsage? Usage, SubflowBlock[] Blocks);
public sealed record SubflowBlock(string Block, string? Status, int Round);

public sealed record InvocationMeasure(double Seconds, double HumanWaitSeconds, double LockWaitSeconds, BlockUsage? Usage);
public sealed record InvocationSummary(string Id, string? Parent, string Block, int Round, int Attempt, string Status,
    string? StopState, DateTime StartedAt, DateTime? EndedAt, DateTime? Deadline, bool NeedsInput = false, InvocationMeasure? Measure = null,
    string? InputStatus = null);
public sealed record InvocationStep(BlockInfo Block, int Generation, bool OutputShortened = false);
public sealed record InvocationDetail(string RunId, InvocationSummary Invocation, InvocationStep[] Steps, InvocationSummary[] Children,
    RunEvent[] Events, MergeReviewItem[] UncertainMerges, string Definition, Dictionary<string, string> Inputs);
public sealed record InvocationBlockRef(string Invocation, string Block, int Round, int Attempt, int Generation = 0);
public sealed record InvocationRetryPreview(string Invocation, int Attempt, string? Block, int Round, string[] Effects, string Confirmation);
public sealed record StopReviewPreview(string RunId, string? Invocation, DateTime EndedAt, string[] OpenCalls, string[] UnsettledChildren);
public sealed record MergeReviewItem(string Call, string? Invocation, string[] Command, DateTime StartedAt, DateTime? EndedAt, int? ExitCode);
public sealed record HumanReviewPrompt(string Action, string RunId, string? Invocation, string Subject, string[] Evidence, bool ReasonRequired,
    string? Ticket = null);
public sealed record InvocationAnswerTarget(string Project, string Session, string Request, string QuestionTurn);
public enum InvocationAnswerDelivery { Unknown, Rejected, Accepted }
// A pause of a run: no new round of it begins; what works finishes, and its result moves the run on as always, to the
// rounds that come next, which wait (BlockInfo.Status paused). State: requested while a block of the run still works or
// asks, paused once none does; WaitsFor: the blocks that still work or ask. By, At, Note: who paused it, when, and why.
// The run keeps its status (running or blocked) and its place in the line of its project.
public sealed record RunPause(string State, RunOrigin? By, string At, string? Note, string[] WaitsFor)
{
    public const string Requested = "requested", Paused = "paused";
}

// How often one connection of a workflow (From.Port -> To) sent work back. Limit: its maxReturns, 0 for none; null where
// it is not said, as in RunWalk.Returns.
public sealed record LineCount(string From, string Port, string To, int Count, int? Limit = null);

// What resetting the counters of a port (Block.Port) did: Retry, the blocks its limit had stopped, which go on once
// retried; Run, the run as it is after the reset.
public sealed record ReturnsReset(string Block, string Port, string[] Retry, RunInfo Run);

// A connection a run that continues another crossed as it began, as a person put its token behind From by Port
// (--from <block>.<port>): the token went on every connection of that port. Back: the connection sends work back by the
// rule of the limits and Insights, so that it counts. Count: how often it did with this crossing, across the runs since
// the last that began at the start or the last reset of its port; Limit: its maxReturns, 0 for none; both null for a
// connection that sends nothing back, or of a workflow before format 3.
public sealed record CrossedLine(string From, string Port, string To, bool Back, int? Count = null, int? Limit = null);

// A token of a run: the block it is at (a block of a subflow by its dotted id), and the round of that block it belongs
// to; From and Port, the block and port whose result led it there, null where nothing did, as after the start or at an
// entry of a run that continues another. State: working (the block works), waiting (a person decides, or an agent asks
// and waits for the answer), stopped (the run stands there and does nothing: the block failed, a limit was reached, or
// the run was cancelled), paused (the run is paused, and the round of At has not begun: the token has left From by Port)
// or held (the token lies on the connection From.Port into At, which waits for its other branches:
// a join, or a block another branch is still on its way to; Round is the round At will run). A block that branches of
// different lengths lead to can have two open rounds, a token each. A run that finished, or that another run continues,
// has none. Place: of a token of a preview of continuing (ContinuePreview.Tokens), the entry or exit of the request it
// belongs to, as the request names it (<block>, or <block>.<port> for one that crossed that port), or for a preview that
// goes on where the run stood, the block it stands at; null for one the service puts of its own, beside the way or held
// for another branch, and for every token of a run.
public sealed record RunToken(string At, int Round, string? From, string? Port, string State, string? Place = null)
{
    public const string Working = "working", Waiting = "waiting", Stopped = "stopped", Paused = "paused", Held = "held";
}

// Where a run that continues another began: its entries, the blocks its token passed on the way there from the start of
// the workflow, in order, each with its port, and the blocks that got a token of their own beside the entries.
// SentBack: the entries whose open round in the run before ran because work was sent back to it, as that run said it.
// Took: for each block that held a token at the end of the walk, how many tokens of the engine lay on the connections
// into it when it began to wait: the round it began with took them, and a token that came after lies on its connection.
// Crossed: the connections the token was put on at their beginning, as the preview said them. SkippedGates: the Quality
// gates blocks the token passed without a result of their own that took the port it took, which a person agreed to: a
// merge does not check them, unless the run runs them itself. Returns: how often each connection had sent work back when
// the run began, across the runs it continues (since the last that began at the start); the connections that had not
// are left out.
public sealed record RunWalk(string[] Entries, PassedBlock[] Passed, string[] Beside, string[]? SentBack = null, Dictionary<string, int>? Took = null,
    CrossedLine[]? Crossed = null, string[]? SkippedGates = null, LineCount[]? Returns = null);

// A block the token passed on its way to the entries, without working, and the port it took. Rerouted: the block
// carries a result whose port was another one.
public sealed record PassedBlock(string Block, string Port, bool Rerouted = false);

// The files of a run at one moment, kept in git under a reference outside the branches (refs/factory/<run>/<number>),
// so that they are in no branch and no push. State: pending while it is written, complete, incomplete (kept, with what
// it leaves out named in the gaps of its repositories) or failed (nothing kept; Problem says why).
// Kind: manual, wait (a wait block began to wait) or continue (what a run handed over).
public sealed record Checkpoint(int Number, string At, string Kind, string State, string? Label, string? AfterBlock, int? AfterRound, CheckpointRepo[] Repos,
    RunOrigin? By = null, Message? Problem = null);

// A repository in a checkpoint: Name "" for that of the run. Ref and Commit: null in a preview, which keeps nothing.
// Tree identifies the files; Head is the commit they stand on; Files and Bytes: what differs from it. Ignored: the
// first ignored paths, which are never in a checkpoint, and IgnoredCount how many there are. Changed: the first of the
// files that differ from Head.
public sealed record CheckpointRepo(string Name, string? Ref, string? Commit, string Tree, string? Head, int Files, long Bytes, CheckpointGap[] Gaps,
    string[] Ignored, int IgnoredCount, string[]? Changed = null);

// What lies between the folder of the project and a worktree a run takes over, as paths: Project, what the project
// committed since the commit both have (Base); Uncommitted, what is changed in the folder of the project and committed
// nowhere; Worktree, what the worktree changed, new files included; Overlap, the paths changed on both sides, where
// bringing the two together would meet a conflict. The workflow of the run comes from the folder of the project;
// what agents and commands read while they work comes from the worktree.
public sealed record ProjectDrift(string? ProjectHead, string? WorktreeHead, string? Base, string[] Project, string[] Uncommitted, string[] Worktree, string[] Overlap);

// Something a block does outside the repository of the run: a push, a pull request, a merge, a comment, labels.
public sealed record OutwardEffect(string Block, string Type, string? Summary = null);

// What continuing a run would do, without doing it. Faults: why the run cannot be continued with this workflow: it
// cannot start, it works in no worktree, or it names a further repository the run did not work in. Refused: why this
// run cannot be continued now. Checkpoint: the files that would be kept, with what they leave out. Done: what the run did outward.
// Possible: the blocks of the workflow that act outward. Only blocks made for it are recognised: Unclear names the
// agents, commands, checks and scripts of the workflow, and UnclearRan those that began in the run, finished or not, of which the Factory cannot
// say whether they act outward. For a run that goes on where it stood, both name only the blocks its tokens can still
// reach. NeedsEffects: both Done and Possible hold something, so continuing asks for a word of its own. Inputs: the values the
// new run starts with. Changes: how the workflow differs from the one the run started with; null when it cannot be loaded.
// Fresh: the new run begins at the start and carries nothing, as for a run that had finished. Otherwise Entries are the
// blocks it goes on at (where the run stood, or those the caller named), Beside the blocks that get a token of their own
// as the way to the entries cannot pass them, Passed every block the token passes on its way with the port it takes,
// Carried the results it brings as its own, Skipped the blocks passed on the way without a result, and Left the results
// it does not bring. Blocks: the blocks of the workflow the preview was read with, each with its label and type, for a
// person to choose where to go on in the same state of the workflow. EntryFaults: those of Faults that are about where
// the new run goes on. Confirmation: binds the files, the workflow and these values, the project, where the run stands and
// all of the above; continuing takes it back and refuses when any of them changed. Map: the blocks of the run before
// whose id changed, given to the blocks they are now, as the preview was asked; Faults say when that cannot be done,
// and then nothing is mapped and the confirmation continues nothing. MapFaults: those of EntryFaults that are about the
// mapping, for the canvas to say them where the person maps. Mapped: the mapping as the preview took it, none when it
// refuses the mapping or cannot load the workflow, each with what it could be given to instead.
// Definition: the workflow the preview read, without the texts of its scripts, as RunInfo.Definition gives that of a run;
// null when it cannot be loaded. Tokens: where the new run would stand as it begins, as its RunInfo.Tokens would say it: at
// the blocks the walk to the entries leaves waiting, or at the start for one that begins afresh, each waiting or working as
// that block would be, with the connection that led there as continuing gives it; also when the preview has faults, as far
// as the walk came. None when the workflow cannot be loaded.
// Crossed: the connections the token goes on at their beginning, for a block named with one of its ports (from: <block>.<port>),
// each with its count; Entries then holds only the blocks named alone. SkippedGates: the Quality gates blocks the token
// passes without a result of their own that took the port it takes: continuing asks for a word of its own for them
// (AllowSkippedGates), which the session of an agent cannot give, and a merge of the new run does not check them.
// Returns: the counters the new run would begin with, as its RunInfo.Returns says them: what the runs before counted,
// the ports reset as asked and the connections crossed; null for a workflow before format 3, or one that cannot be
// loaded. FaultsAt: those of EntryFaults that are about entries, exits or resets of the request, once for each of them
// with its name as <block> or <block>.<port>, for the canvas to say them at that place of the graph.
// Migrate: as asked; without it the new run goes on with the version of the workflow the run has, and Definition,
// Blocks, Tokens and the rest are of that version. Changes: how the workflow as it is now differs from the version of
// the run, whether it migrates or not; null when it does not load. MigrateFaults: why migrating would not do now (the
// workflow does not load, or does not fit the run); empty when it migrates, as they are Faults then.
public sealed record ContinuePreview(string Run, string Workflow, string WorkflowFolder, Message[] Faults, Message? Refused, string? Worktree, string? Branch, string? Base,
    string CheckpointState, CheckpointRepo[] Checkpoint, ProjectDrift? Drift, OutwardEffect[] Done, OutwardEffect[] Possible, string[] Unclear, string[] UnclearRan,
    ContinueInput[] Inputs, string[] DroppedInputs, WorkflowChanges? Changes, bool NeedsEffects, bool Fresh, string[] Entries, string[] Beside, PassedBlock[] Passed, CarriedResult[] Carried,
    SkippedBlock[] Skipped, LeftResult[] Left, ContinueBlock[] Blocks, Message[] EntryFaults, BlockMap[] Map, Message[] MapFaults, MappedResult[] Mapped, string Handover, string Confirmation,
    string? Definition, RunToken[] Tokens, CrossedLine[] Crossed, string[] SkippedGates, LineCount[]? Returns = null, EntryFault[]? FaultsAt = null, bool Migrate = false,
    Message[]? MigrateFaults = null, bool ScopedFresh = false);

// A fault of where a run that continues goes on, and the entry, exit or reset it is about, as the request named it.
public sealed record EntryFault(string At, Message Why);

// A result of the run before that the preview gives to the block it is now (From, To, as asked): Round, the round of its
// result, or the round the run stood at it without one; Stood, the round the run stood at it; Targets, the blocks it may
// be given to, To first and then those a LeftResult names, in the workflow the preview read.
public sealed record MappedResult(string From, string To, int Round, int? Stood, string[] Targets);

// A block of the run before whose id changed (From), given to the block of the workflow it is now (To).
public sealed record BlockMap(string From, string To);

// A block of the workflow a run would continue with, as the preview read it: those of its subflows as <flow block>.<id>.
public sealed record ContinueBlock(string Id, string? Label, string Type);

// The latest result of a block of the run before, which the run that continues brings as a round of its own. Changed:
// the workflow changed that block since the result was made, or gives it other values of the inputs, in this continue or
// one before. From: the run that made it. Unconfirmed: a later round of that block in a run before did not end as done,
// so that nothing confirmed the result again; a merge does not take such a gate. Was: the id of the block that made it,
// when it was another one; Changed then compares that block with this one, the id left out. Type: the type of the block
// that made it, which its output is of, whatever type the block of that id has now (BlockInfo.CarriedType once carried).
public sealed record CarriedResult(string Block, int Round, string? Port, bool Changed, string From, bool Unconfirmed = false, string? Was = null, string? Type = null);

// A block the token passes on its way to the entries without a result of the run before: it does not run, and
// ReadBy, the blocks that read it (by reads or a placeholder), find nothing of it.
public sealed record SkippedBlock(string Block, string[] ReadBy);

// The latest result of a block of the run before that the run that continues does not bring, and why; also a block the
// run stood at that the workflow no longer has, then with its open round as Round. Stood: the open round of the block
// when the run stood at it, with or without a result. Targets: for one whose id the workflow no longer has, but an end
// block, the blocks it may be mapped to (blocks of the workflow with no round in the run before, but end blocks); the
// Factory guesses no best one.
public sealed record LeftResult(string Block, int Round, Message Why, string[]? Targets = null, int? Stood = null);

// How one version of a workflow differs from another in what a run does, as the two say it. Added, Removed: blocks by id,
// those of a subflow as <flow block>.<id>. Changed: a block of the same id with the fields that differ, as workflow.json
// names them; file for the content of the script file of a script block, use for the preset of an agent block (another
// preset, or the preset changed: its version and the fields it declares; what it gives the block, such as its prompt,
// is named by that field too). ConnectionsAdded, ConnectionsRemoved: as from.port -> to, with the limit of the connection
// when it has one; one out of a subflow from the block in it that leads to its exit. Settings: the settings of the workflow that differ, by name. Where the canvas draws, what it calls
// things and their order is no change.
public sealed record WorkflowChanges(string[] Added, string[] Removed, BlockChange[] Changed, string[] ConnectionsAdded, string[] ConnectionsRemoved, string[] Settings)
{
    public bool Any() => Added.Length + Removed.Length + Changed.Length + ConnectionsAdded.Length + ConnectionsRemoved.Length + Settings.Length > 0;
}

public sealed record BlockChange(string Block, string[] What);

// A value the run that continues starts with. From: given (with this continue), run (the run before had it), default (of the workflow).
public sealed record ContinueInput(string Name, string Value, string From);

// Task: what the run that continues is to do; empty keeps the task of the run it continues, unless it begins afresh.
// Inputs: values that replace those of the run it continues. From: the blocks to go on at instead of where the run stood.
// From: the blocks to go on at instead of where the run stood, a block alone (the token before it) or with one of its
// ports, as <block>.<port> (the token behind it, on every connection of that port).
// Fresh: begin at the start and carry nothing. Map: blocks of the run before whose id changed, each given to the block
// it is now: the result and the open round of the old id go on as those of the new one. AllowSkippedGates: the word for
// ContinuePreview.SkippedGates. Reset: ports as <block>.<port> whose connections count anew from this run on.
// Migrate: go on with the workflow as it is now, which Workflow names, instead of the version the run has; without it
// Workflow is the workflow of the run.
public sealed record ContinueRunRequest(string RunId, string Workflow, string Task, string Confirmation, bool AllowEffects = false,
    Dictionary<string, string>? Inputs = null, RunOrigin? Origin = null, string Language = "en", string[]? From = null, bool Fresh = false,
    BlockMap[]? Map = null, bool AllowSkippedGates = false, string[]? Reset = null, bool Migrate = false);

// What a checkpoint leaves out. Kind: large (a new file over the size limit), confidential (a new file whose name says
// it may hold a secret), nested (a repository inside the working tree), submodule (only its commit is kept, not its
// changes), lfs (the pointer is kept, the content only in the local LFS store).
public sealed record CheckpointGap(string Kind, string Path);

// The version of the plugin and of the service, which are built from one checkout: a service that says another one
// is older or newer than the plugin, and a restart brings the one that was installed with the plugin.
// A release has the version of its tag: release.yml writes it here before it packs, and nothing in the repository
// holds it. What stands here is the version of a build from a checkout.
public static class FactoryVersion { public const string Value = "0.0.0-dev"; }

// The arguments of cmd.exe that run a command line as it is written, for the service and the plugin. They are given
// whole, as ProcessStartInfo.Arguments: through ArgumentList the quotes of the line would come as \", which cmd.exe
// does not read. /s /c "…" runs what is between the outer quotes; /d leaves out the AutoRun commands of the registry.
// The settings of the Factory for one project, in its .alta/factory/settings.json, shared with its repository.
// OneRunAtATime: a run starts only when no other run of the project is on its way (running, or waiting for a person);
// the others wait in line and start one after the other.
public sealed record ProjectSettings(bool OneRunAtATime = false)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string PathIn(string projectDirectory) => Path.Combine(projectDirectory, ".alta", "factory", "settings.json");

    public static ProjectSettings Read(string projectDirectory)
    {
        try { return File.Exists(PathIn(projectDirectory)) ? JsonSerializer.Deserialize<ProjectSettings>(File.ReadAllText(PathIn(projectDirectory)), Json) ?? new() : new(); }
        catch (Exception error) when (error is JsonException or IOException) { return new(); }
    }

    public static void Write(string projectDirectory, ProjectSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathIn(projectDirectory))!);
        File.WriteAllText(PathIn(projectDirectory), JsonSerializer.Serialize(settings, Json) + "\n");
    }
}

public static class WindowsShell
{
    public static string Arguments(string command) => "/d /s /c \"" + command + "\"";
}

// StartedAt in UTC, ISO 8601; DatabaseBytes the size of factory.db.
public sealed record ServiceStatus(string Version, string StartedAt, int Connections, int AgentRequests, string Home, long DatabaseBytes, ProjectRuns[] Projects);

// The runs of a project: NeedsYou counts the runs on their way with a block that asks, waits or failed.
public sealed record ProjectRuns(string Project, string Directory, int Running, int NeedsYou, int Finished, int Cancelled, string? Oldest);

// The runs a clean-up removed, and those it kept because git would not remove a worktree, as one with changes not
// committed; Reasons says why, by run.
public sealed record RunCleanup(string[] Removed, string[] Kept, Dictionary<string, Message>? Reasons = null);

// A name for a model (provider:model) or a tier, with a reasoning effort. Workflows name the profile.
public sealed record ModelProfile(string Name, string? Model, string? Tier, string? Reasoning);

public sealed record ReportSection(Message Heading, string[] Lines);

public sealed record RunReport(string Title, ReportSection[] Sections);

// Exits: the blocks of type "exit" of a workflow, the ports it has as a subflow.
public sealed record WorkflowSummary(string Name, string? DisplayName, int Errors, string[]? Exits = null, string[]? Sources = null, WorkflowInput[]? Inputs = null,
    WorkflowRepo[]? Repos = null);

// An agent preset the editor offers: its name as a block uses it, where it lies (project or shared) and its file, the
// version of its file, and what it sets. Prompt is its task.
public sealed record PresetSummary(string Name, string Origin, string Path, string Version, string Prompt, string? DisplayName, string? Description,
    string[]? Ports, string[]? Outputs, string? Profile, string? ModelProfile, string? Model, string? Tier, string? Reasoning, bool? Report, string? Source = null);

// Definition is the JSON of workflow.json. Version changes whenever the file does. Modules are the type declarations of what scripts import.
// Folder is the full path of the workflow's folder: a shared workflow is not in the project.
public sealed record WorkflowDocument(string Name, string Version, string Definition, Message[] Errors, string Modules, string Folder, bool ReadOnly);

public sealed record WorkflowFormats(string FactoryVersion, int Current, int[] Readable, int[] Executable, int[] Writable, int[] Migratable,
    WorkflowFormat? Workflow = null, int? SubflowFormat = null);
public sealed record WorkflowFormat(string Name, int? Version, bool CanRead, bool CanExecute, bool CanWrite, int? MigrationTarget, string Reason);
public sealed record WorkflowMigrationNeed(string Name, int Version, bool LegacyCaller, string[] RequiredBy);
public sealed record WorkflowMigrationInventory(WorkflowMigrationNeed[] Needed, string[] Unchecked);
public sealed record MigrationResult(string Name, int? Source, int Target, string Status, string? Hash, string[] Steps,
    string[] Diff, string[] Errors, string? Confirmation = null, string? Backup = null);

public sealed record SaveResult(string Version, Message[] Errors, bool Conflict);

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
    Task<string?> ReviewInHost(HumanReviewPrompt prompt);
    Task<InvocationAnswerDelivery> SubmitInvocationAnswer(InvocationAnswerTarget target, string answer);
    // The source as it is now, with all its comments; null when it cannot be read.
    Task<RunSource?> ReadSource(RunSource source);
    // Puts the question of an agent to the source; null when that failed. language: the language of the run, de or en.
    Task<SourceQuestion?> PostQuestion(RunSource source, string runId, string block, string question, string language, string? questionTag = null);
    // The answer once a person has said that the question is answered; null while it is open.
    // keepTag: another question of the Factory on the same issue or pull request is still open, so its label stays.
    Task<SourceAnswer?> ReadAnswer(RunSource source, SourceQuestion question, string? questionTag = null, bool keepTag = false);
    // The question was answered in the session: the source no longer waits, and keeps answeredInSession as a comment.
    Task SettleQuestion(RunSource source, SourceQuestion question, string? answeredInSession, string? questionTag = null, bool keepTag = false);
    // Changes the labels of the issue or pull request of a run; false when that failed.
    Task<bool> UpdateSourceTags(RunSource source, string[] add, string[] remove);
    Task<string?> PostSourceComment(RunSource source, string? marker, string body);
    // Archives the sessions of a run that finished: they leave the lists of the window and keep their history.
    Task ArchiveSessions(string project, string[] sessions);
    // Puts the references of CodeAlta into the environment of a block of a run in project and space, for its commands.
    // use: what gets the values, as CodeAlta records their use.
    Task<EnvironmentValues> ResolveEnvironment(string project, string? space, Dictionary<string, string> environment, string use);
}

// What CodeAlta asks of the service.
[SignalARRRContract]
public interface IFactoryService
{
    Task Register(string instance);
    Task AgentStarted(AgentSession session);
    Task AgentTurnEnded(AgentTurn turn);
    Task<RunInfo> StartRun(StartRunRequest request);
    Task<RunInfo[]> ListRuns(string project);
    Task<RunInfo> GetRun(string runId, bool includeOutputs);
    Task<InvocationDetail> GetInvocation(string runId, string invocation);
    Task<RunInfo> DecideInInvocation(string runId, InvocationBlockRef step, string port, string? note, string? ticket = null);
    Task<RunInfo> AnswerInInvocation(string runId, InvocationBlockRef step, string answer);
    Task<RunInfo> ReviewInvocationAnswer(string runId, InvocationBlockRef step, string ticket);
    Task<InvocationRetryPreview> PreviewRetryInInvocation(string runId, string invocation, InvocationBlockRef? step);
    Task<RunInfo> RetryInInvocation(string runId, string invocation, InvocationBlockRef? step, string confirmation, RunOrigin? by = null);
    Task<StopReviewPreview> PreviewStopReview(string runId, string? invocation);
    Task<RunInfo> ReviewStop(string runId, string? invocation, string ticket);
    Task<MergeReviewItem[]> ListMergeReviews(string runId);
    Task<RunInfo> ReviewMerge(string runId, string call, bool applied, string ticket);
    Task<string?> GetBlockOutput(string runId, string block, int round);
    // round: the round the person saw; null for the round that waits longest (the CLI). by: who decides; a wait block
    // takes no decision from the session of an agent unless it says so (agentDecides).
    Task<RunInfo> Decide(string runId, string block, string port, string? note, int? round = null, RunOrigin? by = null);
    // fromStart: every call of the block runs again; else those with a result keep it. round: the round to run again;
    // null for the round that failed while it ran, else the one its limit stopped, which a person retries.
    Task<RunInfo> Retry(string runId, string block, bool fromStart = false, RunOrigin? by = null, int? round = null);
    // note: why the run is ended, for whoever reads its record later.
    // With a replacement, returns the new run instead. The note is never a restart instruction.
    Task<RunInfo> Cancel(string runId, string? note = null, RunOrigin? by = null, StartRunRequest? replacement = null);
    // No new round of a run on its way begins: what works finishes, and the rounds that come next wait. note: why. by: who
    // pauses; a caller that does not say is taken for the session of an agent.
    Task<RunInfo> Pause(string runId, string? note = null, RunOrigin? by = null);
    // Lifts the pause of a run: the rounds it held begin. The session of an agent does not lift the pause of a person.
    Task<RunInfo> Unpause(string runId, RunOrigin? by = null);
    // How the result of a run was judged afterwards: good, acceptable or bad.
    Task<RunInfo> SetVerdict(string runId, string verdict, string? note = null, RunOrigin? by = null);
    // The counts of the runs of a project, as JSON: per workflow (all, or the one named) over the runs that started in
    // the last days (0: all that are kept), also those whose record has gone and whose facts are kept. group: only the
    // runs of one group, as the counts name them, such as label:bug, source:issue or input:environment=staging.
    // from, to: only the runs that began between two moments (2026-12-14, or with a time; a day alone as "to" includes it). run: only this run.
    Task<string> GetStats(string project, string? workflow = null, int days = 0, string? group = null, string? from = null, string? to = null, string? run = null);
    Task<RunInfo> CleanupWorktree(string runId);
    // Keeps the files of a run as a checkpoint now. by: who asks; a caller that does not say is taken for the session of an agent.
    Task<Checkpoint> CreateCheckpoint(string runId, string? label = null, RunOrigin? by = null);
    // What continuing a run would do (workflow: the address of the workflow of the run, as a start gives it, or with
    // migrate of a workflow of its project). Nothing changes. from: the blocks to go on at instead of where the run stood,
    // alone or as <block>.<port>; fresh: begin at the start and carry nothing. map: blocks of the run before whose id
    // changed, each given to the block it is now. reset: ports as <block>.<port> whose connections are to count anew in
    // the new run. migrate: go on with the workflow as it is now instead of the version the run has.
    Task<ContinuePreview> PreviewContinue(string runId, string workflow, Dictionary<string, string>? inputs = null, RunOrigin? by = null, string[]? from = null, bool fresh = false,
        BlockMap[]? map = null, string[]? reset = null, bool migrate = false);
    // Continues a run in its worktree, as a new run that the calling CodeAlta owns: with the version of the workflow the
    // run has, or with the workflow as it is now when the request migrates.
    Task<RunInfo> ContinueRun(ContinueRunRequest request);
    // The connections of a port (<block>.<port>) of a run that runs or stands count their ways back anew from now on, as
    // an event of the run with who did it. A person does it: the session of an agent is refused.
    Task<ReturnsReset> ResetReturns(string runId, string port, RunOrigin? by = null);
    Task DeleteRun(string runId);
    // Removes the finished and cancelled runs of a project (every project when empty) that ended more than days ago
    // (0: all of them), with their worktrees.
    Task<RunCleanup> CleanupRuns(string project, int days);
    // How the service is: its version, since when it runs, what it holds and the runs of each project.
    Task<ServiceStatus> Status();
    Task<WorkflowSummary[]> ListWorkflows(string projectDirectory);
    Task<PresetSummary[]> ListAgentPresets(string projectDirectory);
    Task<WorkflowFormat[]> ListWorkflowFormats(string? projectDirectory);
    Task<WorkflowMigrationInventory> ListWorkflowMigrationNeeds(string projectDirectory);
    Task<WorkflowFormats> GetWorkflowFormats(string projectDirectory, string? name);
    Task<string> GetWorkflowSchema(int version);
    Task<MigrationResult[]> MigrateWorkflows(string projectDirectory, string? name, string? confirmation, int? target);
    Task<MigrationResult[]> MigrateWorkflowDraft(string projectDirectory, string name, string draft, string? confirmation, int? target, string[] reviewed);
    Task<WorkflowDocument> ReadWorkflow(string projectDirectory, string name);
    // expectedVersion: the version that was read; "" for a workflow that must not exist yet; null to write whatever is there.
    Task<SaveResult> SaveWorkflow(string projectDirectory, string name, string definition, string? expectedVersion);
    Task<SaveResult> ExtractWorkflow(string projectDirectory, string parent, string child, string expectedVersion, string parentDraft, string childDraft);
    Task DeleteWorkflow(string projectDirectory, string name);
    Task RenameWorkflow(string projectDirectory, string name, string newName);
    // Copies a workflow with its scripts; the name of the copy.
    Task<string> DuplicateWorkflow(string projectDirectory, string name);
    Task<ModelProfile[]> ListModelProfiles();
    // previous: the name the profile had, to rename it; null for a new one or one that keeps its name.
    Task<ModelProfile[]> SaveModelProfile(ModelProfile profile, string? previous);
    Task<ModelProfile[]> DeleteModelProfile(string name);
    Task<RunReport> GetReport(string runId);
}
