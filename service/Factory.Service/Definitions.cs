using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Factory.Contracts;

namespace Factory.Service;

// Optional canvas metadata. Keep it out of prompts and execution comparisons.
public sealed record BlockAppearance(int? Width = null, int? Height = null, string? Color = null, string? Icon = null);

public sealed record BlockDefinition
{
    public string? Label { get; init; }
    public string? Description { get; init; }
    public BlockAppearance? Appearance { get; init; }
    public string Id { get; init; } = "";
    public string Type { get; init; } = "";
    public string? File { get; init; }
    public string? Command { get; init; }
    // The outputs of a script or wait block. A script without this list has the ports its connections name.
    public string[]? Ports { get; init; }
    public string? Join { get; init; }
    // The source of a script block: read from its file when the workflow is loaded, and kept with the run.
    public string? Script { get; init; }
    // An agent block: what to do, the agent prompt of CodeAlta it works with, and its model: the name of a
    // model profile, or directly a model (provider:model) or a tier, each with a reasoning effort.
    public string? Prompt { get; init; }
    public string? Profile { get; init; }
    public string? ModelProfile { get; init; }
    public string? Model { get; init; }
    public string? Tier { get; init; }
    public string? Reasoning { get; init; }
    // The agent is asked for what the completion report of the run says about its work.
    public bool? Report { get; init; }
    public bool? SubSessions { get; init; }
    // A block of type "flow": the workflow of the project it runs as a subflow. Its ports are the exits of that workflow.
    public string? Flow { get; init; }
    public Dictionary<string, string>? Arguments { get; init; }
    public Dictionary<string, string>? Returns { get; init; }
    // A human decision is manual unless its author delegates it or explicitly chooses an exit.
    public string? DecisionMode { get; init; }
    public string? SkipPort { get; init; }
    public string? DecisionInstructions { get; init; }
    [JsonIgnore] public bool ManualDecision => Type == "wait" && DecisionMode is null or "manual";
    // A wait block: an agent sums up for the person what the decision is about, from the run so far.
    public bool? Summarize { get; init; }
    // A wait block: the session of an agent may decide here too. Without it only a person decides, in the canvas or a terminal.
    public bool? AgentDecides { get; init; }
    // A wait block: the results the person decides on, shown in full: a block, or a field of its result as <block>.<field>.
    public string[]? Shows { get; init; }
    // A wait block: what follows from each of its ports, shown beside its button.
    public Dictionary<string, string>? PortDescriptions { get; init; }
    [JsonIgnore] public bool AllowsAgentDecision => ManualDecision && AgentDecides == true;
    // An agent block made from a preset (Presets.cs): its name, and in a run the version of the preset it started with.
    public string? Use { get; init; }
    public string? UseVersion { get; init; }
    // The fields the result of a block from a preset has besides its summary, as the preset declares them. Taken from
    // the preset when the workflow is read, never from the file.
    public string[]? Outputs { get; init; }
    // An agent block or a decision's agent: how much of the source of the run its prompt holds, full (the
    // default: body, labels and comments) or summary (what it is and where: kind, number, title, address, labels,
    // branches); and the blocks whose results it reads (a subflow block names all of its blocks), all when it names none.
    public string? Source { get; init; }
    public string[]? Reads { get; init; }
    public static readonly string[] SourceViews = ["full", "summary"];
    // A labels block: the labels it adds to and removes from the issue or pull request of the run.
    public string[]? Add { get; init; }
    public string[]? Remove { get; init; }
    // A comment block: its Markdown, with placeholders, and the marker that lets a later run find it.
    public string? Body { get; init; }
    public string? Marker { get; init; }
    // A git or github block: the arguments of git or gh, with placeholders.
    public string? Args { get; init; }
    // A merge block: the pull request (a number or an address, with placeholders), the commit a person approved,
    // how it merges (merge, squash or rebase; merge by default), and whether the branch goes on GitHub (it does).
    public string? PullRequest { get; init; }
    public string? Head { get; init; }
    public string? Method { get; init; }
    public bool? DeleteBranch { get; init; }
    // A block of a run that only one block of the project may run at a time: blocks that name the same lock run one
    // after the other, such as tests that need a fixed port.
    public string? Lock { get; init; }
    // An end block: how a run that reaches it ended, success (the default), stopped or failed.
    public string? Outcome { get; init; }
    // A checks block (Quality gates): its checks in order, and whether all run after one has failed.
    public CheckDefinition[]? Checks { get; init; }
    public bool? RunAll { get; init; }
    // A command, checks, git, gh or script block: the environment of its commands besides INPUT_<NAME> of every input,
    // each value text with references of CodeAlta (${secret:NAME}, ${var:NAME}, ${env:NAME}) that CodeAlta puts in when
    // the block runs. A secret is never kept: what a command prints of it is blacked out.
    public Dictionary<string, string>? Env { get; init; }
    // How long a command, a check, git or gh may run before it is ended and the block fails, or an agent may work on a
    // turn before the block fails (not while it waits for an answer of a person): seconds, or hh:mm:ss.
    public string? Timeout { get; init; }
    // A command, checks, git, github or merge block: the further repository of the run it works in, by its name; without
    // it, the repository of the run.
    public string? Repo { get; init; }
    public static bool CanHaveRepo(string type) => type is "command" or "checks" or "git" or "github" or "merge";

    // The time limit of the block, or null for none or a text that is no time.
    public TimeSpan? TimeLimit => Timeout is not { Length: > 0 } text ? null
        : int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0 ? TimeSpan.FromSeconds(seconds)
        : TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var span) && span > TimeSpan.Zero ? span : null;
}

// A check of a Quality gates block: a name and a command line, as a command block has one.
public sealed record CheckDefinition
{
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
}

public sealed record ConnectionDefinition(string From, string Port, string To)
{
    // Optional attachment sides on the canvas, not part of the execution graph.
    public string? FromSide { get; init; }
    public string? ToSide { get; init; }
    public double? FromOffset { get; init; }
    public double? ToOffset { get; init; }
    public double[][]? Waypoints { get; init; }
    // From format 3: how often this connection sends work back in one run, instead of what the workflow says for
    // every connection (WorkflowDefinition.MaxReturns). 0 is no limit.
    public int? MaxReturns { get; init; }

    internal bool ValidGeometry()
    {
        static bool Valid(string? side, double? offset) =>
            side is null ? offset is null : side is ("left" or "right" or "top" or "bottom") && offset is (null or >= 0 and <= 1);
        return Valid(FromSide, FromOffset) && Valid(ToSide, ToOffset)
            && (Waypoints == null || Waypoints.All(p => p is [var x, var y] && double.IsFinite(x) && double.IsFinite(y)));
    }
}

// A subflow put into a run when it started: the id of its flow block, its name, the blocks it became, and its
// workflow as its file says it, without scripts, for the run view to open.
public sealed record SubflowDefinition
{
    public string Id { get; init; } = "";
    public string? Label { get; init; }
    public string? DisplayLabel { get; init; }
    public string? Description { get; init; }
    public BlockAppearance? Appearance { get; init; }
    public string[] Blocks { get; init; } = [];
    public string? Flow { get; init; }
    public WorkflowDefinition? Definition { get; init; }
}

// Stored in the run snapshot only; Source records the resolved local or shared workflow address, not a file to reload.
public sealed record FlowSnapshot(string Source, WorkflowDefinition Definition);

// Something a caller asked for is not possible; the text says why and is meant for them.
public interface IHasText
{
    Message Text { get; }
}

public sealed class WorkflowException(IReadOnlyList<Message> errors) : Exception(string.Join("\n", errors.Select(e => e.En))), IHasText
{
    public IReadOnlyList<Message> Errors { get; } = errors;
    public Message Text => new(string.Join("\n", Errors.Select(e => e.De)), string.Join("\n", Errors.Select(e => e.En)));
}

public sealed partial record WorkflowDefinition
{
    public const string Start = "start", End = "end";
    // The port a block's failure follows when it is connected, instead of stopping the run.
    public const string ErrorPort = "error";
    public static readonly string[] Outcomes = ["success", "stopped", "failed"];

    // Whether a block can fail and so have an error port: every block but those that only wait or end.
    public static bool CanFail(BlockDefinition block) => block.Type is not ("wait" or "end" or "exit");
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static readonly JsonSerializerOptions FileJson = new(Json) { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public const int FormatVersion = WorkflowFormatsPolicy.Current;
    public int Version { get; init; }
    public string? DisplayName { get; init; }
    // What every agent of the workflow is told before its own prompt.
    public string? Context { get; init; }
    public string? DefaultModelProfile { get; init; }
    // Runs with the same key on the same project and source exclude one another.
    public string? ConcurrencyKey { get; init; }
    // A run works in a git worktree of its own instead of the folder of the project.
    public bool? Worktree { get; init; }
    // Format 2: how often a block starts in one run before the run stops there. 0 is no limit.
    public int? MaxRounds { get; init; }
    // From format 3: how often one connection sends work back in one run before the run stops there; a connection may
    // say its own number. A connection sends work back when it leads to a block that ran before the block it comes
    // from, or to that block itself. 0 is no limit.
    public int? MaxReturns { get; init; }
    // How many days a finished or cancelled run is kept before it is removed with its worktree. 0 keeps it.
    public int? KeepRuns { get; init; }
    // A run that finished keeps its worktree, and its sessions stay in the lists, instead of going at once.
    public bool? KeepWorktree { get; init; }
    public bool? KeepSessions { get; init; }
    // The label a question of an agent puts on the issue or pull request of the run, until it is answered.
    public string? QuestionTag { get; init; }
    // false: a question of an agent stays in CodeAlta (the canvas, its session, a notification) and is not put to the
    // issue or pull request of the run as a comment; no label either. Put there by default.
    public bool? QuestionsOnSource { get; init; }
    // What a run of the workflow may start from: text, issue, pr, workItem; any of them when it says nothing.
    public string[]? Sources { get; init; }
    public static readonly string[] SourceKinds = ["text", "issue", "pr", "workItem"];
    // The workflow runs the checks of the work itself, in its Quality gates blocks: every agent is told not to run them.
    public bool? RunsChecks { get; init; }
    // The named values a run starts with.
    public WorkflowInput[]? Inputs { get; init; }
    // What {input.<name>} refers to; no block may have this id when the workflow has inputs.
    public const string InputPrefix = "input";
    // The further repositories a run works in; where each lies is given when it starts. A subflow works in those of the
    // workflow that uses it.
    public WorkflowRepo[]? Repos { get; init; }
    // What {repos.<name>.<field>} refers to; no block may have this id when the workflow has repositories.
    public const string RepoPrefix = "repos";
    // The values of a repository: the folder of its worktree, its target branch, and the commit the run pinned.
    public static readonly string[] RepoFields = ["worktree", "target", "base"];
    public BlockDefinition[] Blocks { get; init; } = [];
    public ConnectionDefinition[] Connections { get; init; } = [];
    // Only in the definition of a run: the subflows put in when it started.
    public SubflowDefinition[]? Subflows { get; init; }
    public Dictionary<string, FlowSnapshot>? ResolvedFlows { get; init; }
    // Where the editor draws the blocks. The service does not read it.
    public Dictionary<string, double[]>? Layout { get; init; }

    // Ignore drawing-only edits even in the nested snapshots of a run.
    internal WorkflowDefinition WithoutDrawing() => this with
    {
        Layout = null,
        Blocks = Blocks.Select(b => b with { Label = null, Description = null, Appearance = null }).ToArray(),
        Connections = Connections.Select(c => new ConnectionDefinition(c.From, c.Port, c.To) { MaxReturns = c.MaxReturns }).ToArray(),
        Subflows = Subflows?.Select(s => s with { DisplayLabel = null, Description = null, Appearance = null, Definition = s.Definition?.WithoutDrawing() }).ToArray(),
        ResolvedFlows = ResolvedFlows?.ToDictionary(p => p.Key, p => p.Value with { Definition = p.Value.Definition.WithoutDrawing() })
    };

    // What the loader puts into a block, by the name the file gives what it comes from: the source of a script by its file,
    // the version of a preset and the fields it declares by use. The time limit is worked out of timeout and not named apart.
    private static readonly Dictionary<string, string?> Loaded = new() { ["script"] = "file", ["useVersion"] = "use", ["outputs"] = "use", ["timeLimit"] = null };

    // What differs between two versions in what a run does, as the two say it: a setting written anew with the value it
    // has without it counts as changed. Drawing is what WithoutDrawing leaves out, and the name of the workflow, as for its
    // fingerprint (Facts.Fingerprint); the order of blocks and connections is no change either. Legacy flats compare
    // their dotted blocks. A genuine child's changes are reported at its caller, not by exposing internal names.
    public static WorkflowChanges Changes(WorkflowDefinition before, WorkflowDefinition now)
    {
        static string Line(ConnectionDefinition c) => $"{c.From}.{c.Port} -> {c.To}" + (c.MaxReturns is { } limit ? $" (maxReturns {limit})" : "");
        var (then, current) = (before.WithoutDrawing(), now.WithoutDrawing());
        var old = then.Blocks.GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.First());
        var ids = current.Blocks.Select(b => b.Id).ToHashSet();
        var changed = current.Blocks.Where(b => old.ContainsKey(b.Id)).Select(b =>
        {
            var what = Differ(Fields(old[b.Id]), Fields(b));
            var oldChild = then.ResolvedFlows?.GetValueOrDefault(b.Id);
            var child = current.ResolvedFlows?.GetValueOrDefault(b.Id);
            if (oldChild?.Source != child?.Source || oldChild != null && child != null && Changes(oldChild.Definition, child.Definition).Any())
                what = [.. what, "subflow"];
            return new BlockChange(b.Id, what);
        }).Where(c => c.What.Length > 0).ToArray();
        var (from, to) = (then.Connections.Select(Line).ToArray(), current.Connections.Select(Line).ToArray());
        static WorkflowDefinition Settings(WorkflowDefinition d) => d with { Blocks = [], Connections = [], Subflows = null, ResolvedFlows = null, DisplayName = null };
        return new WorkflowChanges(current.Blocks.Where(b => !old.ContainsKey(b.Id)).Select(b => b.Id).ToArray(), then.Blocks.Where(b => !ids.Contains(b.Id)).Select(b => b.Id).Distinct().ToArray(),
            changed, to.Except(from).ToArray(), from.Except(to).ToArray(), Differ(Fields(Settings(then)), Fields(Settings(current))));
    }

    private static JsonObject Fields(object value) => JsonSerializer.SerializeToNode(value, Json)!.AsObject();

    private static string[] Differ(JsonObject a, JsonObject b) => a.Select(p => p.Key).Union(b.Select(p => p.Key)).Where(name => !JsonNode.DeepEquals(a[name], b[name]))
        .Select(name => Loaded.TryGetValue(name, out var said) ? said : name).OfType<string>().Distinct().ToArray();

    // The fields in which the block was of one version differs from the block id of another, as Changes names those of a
    // block of one id. The id is none of them: a block that only got another id is no change.
    public static string[] Changed(WorkflowDefinition before, string was, WorkflowDefinition now, string id) =>
        before.WithoutDrawing().Blocks.FirstOrDefault(b => b.Id == was) is { } then && now.WithoutDrawing().Blocks.FirstOrDefault(b => b.Id == id) is { } block
            ? Differ(Fields(then with { Id = id }), Fields(block)) : ["id"];

    public BlockDefinition Block(string id) => Blocks.Single(b => b.Id == id);
    public bool Connects(string block, string port) => Connections.Any(c => c.From == block && c.Port == port);

    public const int DefaultMaxRounds = 3;
    // The same as three rounds of a block: its first run, and twice more.
    public const int DefaultMaxReturns = 2;
    public const int DefaultKeepRuns = 30;
    public const string DefaultQuestionTag = "needs-info";
    [JsonIgnore]
    public string QuestionLabel => string.IsNullOrWhiteSpace(QuestionTag) ? DefaultQuestionTag : QuestionTag.Trim();
    public static readonly string[] Tiers = ["quick", "standard", "complex"];
    public static readonly string[] Efforts = ["minimal", "none", "low", "medium", "high", "xhigh", "max"];

    [JsonIgnore]
    public int RoundLimit => MaxRounds ?? DefaultMaxRounds;
    // Whether the run counts what a connection sends back (format 3) or how often a block ran (format 2).
    [JsonIgnore]
    public bool LimitsReturns => Version >= 3;
    // How often the connection of a port to a block may send work back; a connection that is not in the workflow, as
    // one a subflow was put in for, takes what the workflow says.
    public int ReturnLimit(string from, string port, string to) =>
        Connections.FirstOrDefault(c => c.From == from && c.Port == port && c.To == to)?.MaxReturns ?? MaxReturns ?? DefaultMaxReturns;

    // What a block names in braces that it cannot have: a name that is no placeholder, or a field that the output of a
    // block does not have, as far as its type or its preset says which fields it has.
    private IEnumerable<Message> Unknown(BlockDefinition block, string? text, bool comment)
    {
        foreach (var name in Placeholders.Unknown(text, comment, Blocks.Select(b => b.Id).ToHashSet(), (Inputs ?? []).Select(i => i.Name).ToHashSet(),
            (Repos ?? []).Select(r => r.Name).ToHashSet()))
            yield return M($"{block.Id}: {{{name}}} ist kein Platzhalter.", $"{block.Id}: {{{name}}} is not a placeholder.");
        foreach (var name in Placeholders.Names(text).Where(n => n.Contains('.')).Distinct())
        {
            var parts = name.Split('.');
            var source = Blocks.FirstOrDefault(b => b.Id == parts[0]);
            if (source?.Type == "exit") { yield return ExitRead(block, "{" + name + "}", source.Id); continue; }
            if (source == null || Placeholders.FieldsOf(source) is not { } fields || fields.Contains(parts[1])) continue;
            yield return M($"{block.Id}: {{{name}}}: Das Ergebnis von '{source.Id}' hat kein Feld '{parts[1]}' (es hat {string.Join(", ", fields)}).",
                $"{block.Id}: {{{name}}}: the result of '{source.Id}' has no field '{parts[1]}' (it has {string.Join(", ", fields)}).");
        }
    }

    // What 'shows' names and there is not: a block of the workflow, or a field its result can have.
    private IEnumerable<Message> Unshown(BlockDefinition block, string shown)
    {
        var parts = (shown ?? "").Split('.');
        var source = Blocks.FirstOrDefault(b => b.Id == parts[0]);
        if (source == null || source == block || parts.Length > 2 || parts.Any(string.IsNullOrWhiteSpace))
            yield return M($"{block.Id}: 'shows' nennt '{shown}': einen anderen Baustein angeben, oder ein Feld seines Ergebnisses als <Baustein>.<Feld>.",
                $"{block.Id}: 'shows' names '{shown}': name another block, or a field of its result as <block>.<field>.");
        else if (source.Type == "exit") yield return ExitRead(block, "'shows'", source.Id);
        else if (parts.Length == 2 && Placeholders.FieldsOf(source) is { } fields && !fields.Contains(parts[1]))
            yield return M($"{block.Id}: 'shows' nennt '{shown}': Das Ergebnis von '{source.Id}' hat kein Feld '{parts[1]}' (es hat {string.Join(", ", fields)}).",
                $"{block.Id}: 'shows' names '{shown}': the result of '{source.Id}' has no field '{parts[1]}' (it has {string.Join(", ", fields)}).");
    }

    // An exit is a port of the subflow: where it runs as one, the exit is no block, so nothing of it can be read.
    private static Message ExitRead(BlockDefinition block, string where, string exit) =>
        M($"{block.Id}: {where}: Vom Ausgang '{exit}' gibt es nichts zu lesen.", $"{block.Id}: {where}: there is nothing to read of the exit '{exit}'.");

    public static readonly string[] MergePorts = ["merged", "checks-failed", "refused"];

    // The repository and the field a placeholder {repos.<name>.<field>} names, or null for another placeholder.
    public static (string Repo, string Field)? RepoField(string name) =>
        name.Split('.') is [RepoPrefix, var repo, var field] ? (repo, field) : null;

    public string[] PortsOf(BlockDefinition block) => block.Type switch
    {
        "command" or "git" or "github" or "checks" => ["pass", "fail"],
        "merge" => MergePorts,
        "labels" or "comment" => ["next"],
        "wait" => block.Ports ?? [],
        "agent" => block.Ports ?? ["next"],
        "flow" => block.Ports ?? [],
        "exit" or "end" => [],
        _ => block.Ports ?? Connections.Where(c => c.From == block.Id).Select(c => c.Port).Distinct().ToArray()
    };

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*\.(ts|js)$")]
    internal static partial Regex ScriptFile();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex Variable();

    // A reference of CodeAlta in a value of the environment.
    [GeneratedRegex(@"\$\{(?!(?:secret|var|env):[A-Za-z0-9_.-]+\})")]
    private static partial Regex BadReference();

    // The name of the variable an input is in the environment of commands: INPUT_ and its name in capitals, '-' as '_'.
    public static string VariableOf(WorkflowInput input) => "INPUT_" + input.Name.ToUpperInvariant().Replace('-', '_');

    // The names of the variables of a repository start so: REPO_ and its name in capitals, '-' as '_', then '_'.
    public static string RepoVariablePrefix(string name) => "REPO_" + name.ToUpperInvariant().Replace('-', '_') + "_";

    // The variable of a value of a repository in the environment of commands, such as REPO_SERVICE_WORKTREE.
    public static string RepoVariable(string name, string field) => RepoVariablePrefix(name) + field.ToUpperInvariant();

    private static bool IsPattern(string pattern)
    {
        try { _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1)); return true; }
        catch (ArgumentException) { return false; }
    }

    // What is wrong with a value of an input, or null.
    public static Message? InputError(WorkflowInput input, string value)
    {
        var label = input.Label ?? input.Name;
        if (value.Length > 2000 || value.Any(char.IsControl))
            return M($"'{label}': Ein Wert hat höchstens 2000 Zeichen und keinen Zeilenumbruch.", $"'{label}': a value has at most 2000 characters and no line break.");
        if (input.Choices is { Length: > 0 } choices && !choices.Contains(value))
            return M($"'{label}' ist eines von: {string.Join(", ", choices)}.", $"'{label}' is one of: {string.Join(", ", choices)}.");
        if (input.Pattern is { Length: > 0 } pattern && IsPattern(pattern))
        {
            try
            {
                if (!Regex.IsMatch(value, "^(?:" + pattern + ")$", RegexOptions.None, TimeSpan.FromSeconds(1)))
                    return M($"'{label}' hat nicht die Form {pattern}.", $"'{label}' does not have the form {pattern}.");
            }
            catch (RegexMatchTimeoutException)
            {
                return M($"'{label}': Das Muster {pattern} braucht zu lange.", $"'{label}': the pattern {pattern} takes too long.");
            }
        }
        return null;
    }

    // The values of the inputs of a run: those given, else the defaults, every input of the workflow with one ("" for an
    // optional one without a value). A name the workflow does not have, a required input without a value, or a value
    // that does not fit, refuses the start.
    public Dictionary<string, string> InputsOf(IReadOnlyDictionary<string, string>? given)
    {
        var errors = new List<Message>();
        var values = new Dictionary<string, string>();
        foreach (var name in (given?.Keys ?? []).Where(name => Inputs?.Any(i => i.Name == name) != true))
            errors.Add(M($"Der Workflow hat keine Eingabe '{name}'.", $"The workflow has no input '{name}'."));
        foreach (var input in Inputs ?? [])
        {
            var value = given?.GetValueOrDefault(input.Name)?.Trim() is { Length: > 0 } set ? set : input.Default ?? "";
            if (value.Length == 0 && input.Required == true) errors.Add(M($"'{input.Label ?? input.Name}' eingeben.", $"Enter '{input.Label ?? input.Name}'."));
            else if (value.Length > 0 && InputError(input, value) is { } error) errors.Add(error);
            values[input.Name] = value;
        }
        return errors.Count == 0 ? values : throw new WorkflowException(errors);
    }

    // The folders of the further repositories of a run, by name, as the start gives them. A name the workflow does not
    // have, or a repository without a folder, refuses the start; whether a folder is a repository is checked with git.
    public Dictionary<string, string> ReposOf(IReadOnlyDictionary<string, string>? given)
    {
        var errors = new List<Message>();
        var folders = new Dictionary<string, string>();
        foreach (var name in (given?.Keys ?? []).Where(name => Repos?.Any(r => r.Name == name) != true))
            errors.Add(M($"Der Workflow hat kein Repository '{name}'.", $"The workflow has no repository '{name}'."));
        foreach (var repo in Repos ?? [])
        {
            if (given?.GetValueOrDefault(repo.Name)?.Trim() is { Length: > 0 } folder) folders[repo.Name] = folder;
            else errors.Add(M($"Den Ordner des Repositorys '{repo.Name}' angeben.", $"Give the folder of the repository '{repo.Name}'."));
        }
        return errors.Count == 0 ? folders : throw new WorkflowException(errors);
    }

    private static Message M(string de, string en) => new(de, en);

    internal static Message? ConcurrencyKeyError(string? value) =>
        value != null && (value.Trim().Length is 0 or > 128 || value.Any(char.IsControl))
            ? M("Der Schlüssel für parallele Läufe muss 1 bis 128 Zeichen ohne Steuerzeichen enthalten.",
                "The concurrency key must contain 1 to 128 characters without control characters.")
            : null;

    // A model as provider:model; the reasoning effort is named on its own.
    public static bool IsModel(string model)
    {
        var colon = model.IndexOf(':');
        return colon > 0 && colon < model.Length - 1 && !model.Contains('@') && !model.Any(char.IsWhiteSpace);
    }

    // modelProfiles: the names this computer has. Without the list, the names are not checked.
    public Message[] Errors(IReadOnlySet<string>? modelProfiles = null)
    {
        var errors = new List<Message>();
        if (!WorkflowFormatsPolicy.CanExecute(Version)) errors.Add(M($"Formatversion {FormatVersion} verwenden.", $"Use format version {FormatVersion}."));
        if (Version < 4 && Blocks.Any(b => b.Type == "flow")) errors.Add(WorkflowFormatsPolicy.MigrateFlows);
        if (ConcurrencyKeyError(ConcurrencyKey) is { } keyError) errors.Add(keyError);
        if (MaxRounds < 0) errors.Add(M("Das Rundenlimit ist 0 (kein Limit) oder größer.", "The round limit is 0 (no limit) or more."));
        if (MaxReturns < 0 || Connections.Any(c => c.MaxReturns < 0))
            errors.Add(M("Das Limit eines Rückwegs ist 0 (kein Limit) oder größer.", "The limit of a way back is 0 (no limit) or more."));
        // Each format has its own limit: one that is read and not applied would leave a loop with another limit than its file says.
        if (LimitsReturns && MaxRounds != null)
            errors.Add(M("maxRounds gibt es nur in Format 2. Ab Format 3 begrenzt maxReturns, wie oft eine Verbindung Arbeit zurückschickt.",
                "maxRounds is of format 2. From format 3, maxReturns limits how often a connection sends work back."));
        if (!LimitsReturns && (MaxReturns != null || Connections.Any(c => c.MaxReturns != null)))
            errors.Add(M("maxReturns gibt es ab Format 3. alta factory migrate stellt den Workflow um.",
                "maxReturns is of format 3. alta factory migrate converts the workflow."));
        if (QuestionTag != null && (QuestionTag.Trim().Length is 0 or > 50 || QuestionTag.Contains(',')))
            errors.Add(M("Das Label für Fragen ist 1 bis 50 Zeichen lang, ohne Komma.", "The label for questions is 1 to 50 characters, without a comma."));
        foreach (var input in Inputs ?? [])
        {
            if (input.Name is not { } name || !Identifier().IsMatch(name))
            {
                errors.Add(M($"Eingabe '{input.Name}': Buchstaben, Ziffern, '-' und '_' verwenden, mit einem Buchstaben beginnen.",
                    $"Input '{input.Name}': use letters, digits, '-' and '_', starting with a letter."));
                continue;
            }
            if (Inputs!.Count(i => i.Name == name) > 1) errors.Add(M($"Eingabe '{name}': Der Name kommt mehrfach vor.", $"Input '{name}': the name is used more than once."));
            if (input.Choices is { } choices && (choices.Length == 0 || choices.Any(string.IsNullOrWhiteSpace) || choices.Distinct().Count() != choices.Length))
                errors.Add(M($"Eingabe '{name}': Jede Wahl einmal nennen.", $"Input '{name}': name every choice once."));
            else if (input.Pattern is { Length: > 0 } pattern && !IsPattern(pattern))
                errors.Add(M($"Eingabe '{name}': Das Muster {pattern} ist kein regulärer Ausdruck.", $"Input '{name}': the pattern {pattern} is no regular expression."));
            else if (input.Default is { Length: > 0 } preset && InputError(input, preset) is { } wrong)
                errors.Add(M($"Eingabe '{name}', Vorgabe: {wrong.De}", $"Input '{name}', default: {wrong.En}"));
        }
        if ((Version >= 4 || Inputs is { Length: > 0 }) && Blocks.Any(b => b.Id == InputPrefix))
            errors.Add(M($"'{InputPrefix}' ist der Name der Eingaben des Laufs: Den Baustein anders nennen.", $"'{InputPrefix}' is the name of the inputs of the run: give the block another id."));
        foreach (var repo in Repos ?? [])
        {
            if (repo.Name is not { } name || !Identifier().IsMatch(name))
            {
                errors.Add(M($"Repository '{repo.Name}': Buchstaben, Ziffern, '-' und '_' verwenden, mit einem Buchstaben beginnen.",
                    $"Repository '{repo.Name}': use letters, digits, '-' and '_', starting with a letter."));
                continue;
            }
            if (Repos!.Count(r => r.Name == name) > 1) errors.Add(M($"Repository '{name}': Der Name kommt mehrfach vor.", $"Repository '{name}': the name is used more than once."));
            if (repo.Branch != null && (repo.Branch.Trim().Length == 0 || repo.Branch.StartsWith('-') || repo.Branch.Any(char.IsWhiteSpace)))
                errors.Add(M($"Repository '{name}': Den Zielbranch nennen, etwa main.", $"Repository '{name}': name the target branch, such as main."));
        }
        // Two names whose variables are the same, such as a-b and a_b, would give one command the values of the other.
        foreach (var same in (Repos ?? []).Select(r => r.Name).Where(n => n != null && Identifier().IsMatch(n)).Distinct().GroupBy(RepoVariablePrefix).Where(g => g.Count() > 1))
            errors.Add(M($"Die Repositorys {string.Join(" und ", same.Select(n => $"'{n}'"))} ergeben dieselben Variablen ({same.Key}…): Eines anders nennen.",
                $"Repositories {string.Join(" and ", same.Select(n => $"'{n}'"))} give the same variables ({same.Key}…): rename one."));
        if (Repos is { Length: > 0 } && Blocks.Any(b => b.Id == RepoPrefix))
            errors.Add(M($"'{RepoPrefix}' ist der Name der Repositorys des Laufs: Den Baustein anders nennen.", $"'{RepoPrefix}' is the name of the repositories of the run: give the block another id."));
        if (KeepRuns < 0) errors.Add(M("Die Tage, die ein Lauf bleibt, sind 0 (für immer) oder mehr.", "The days a run is kept are 0 (for good) or more."));
        if (DefaultModelProfile is { } standard && modelProfiles?.Contains(standard) == false)
            errors.Add(M($"Das Standard-Modellprofil '{standard}' gibt es auf diesem Rechner nicht.", $"This computer has no model profile '{standard}', the default of the workflow."));
        // The model an agent block, or the summary of a wait block, runs on: one choice at most, each one that exists.
        void ModelChoice(BlockDefinition block)
        {
            if (new[] { block.ModelProfile, block.Model, block.Tier }.Count(choice => !string.IsNullOrWhiteSpace(choice)) > 1)
                errors.Add(M($"{block.Id}: Ein Modellprofil, ein Modell oder einen Tier wählen, nicht mehrere.", $"{block.Id}: choose a model profile, a model or a tier, not several."));
            if (block.Model is { Length: > 0 } model && !IsModel(model))
                errors.Add(M($"{block.Id}: Das Modell als provider:modell angeben.", $"{block.Id}: name the model as provider:model."));
            if (block.Tier is { Length: > 0 } tier && !Tiers.Contains(tier))
                errors.Add(M($"{block.Id}: Der Tier ist quick, standard oder complex.", $"{block.Id}: the tier is quick, standard or complex."));
            if (block.Reasoning is { Length: > 0 } effort && !Efforts.Contains(effort))
                errors.Add(M($"{block.Id}: unbekannter Reasoning-Aufwand '{effort}'.", $"{block.Id}: unknown reasoning effort '{effort}'."));
            if (block.ModelProfile is { Length: > 0 } profile && modelProfiles?.Contains(profile) == false)
                errors.Add(M($"{block.Id}: Das Modellprofil '{profile}' gibt es auf diesem Rechner nicht.", $"{block.Id}: this computer has no model profile '{profile}'."));
        }
        foreach (var block in Blocks)
        {
            if (!Identifier().IsMatch(block.Id))
            {
                errors.Add(M($"Baustein-ID '{block.Id}': Buchstaben, Ziffern, '-' und '_' verwenden, mit einem Buchstaben beginnen.",
                    $"Block id '{block.Id}': use letters, digits, '-' and '_', starting with a letter."));
                continue;
            }
            if (block.Id is Start or End) errors.Add(M($"'{block.Id}' ist ein fester Name.", $"'{block.Id}' is a reserved name."));
            if (Blocks.Count(b => b.Id == block.Id) > 1) errors.Add(M($"{block.Id}: Die ID kommt mehrfach vor.", $"{block.Id}: the id is used more than once."));
            if (block.Type != "wait" && (block.DecisionMode != null || block.SkipPort != null || block.DecisionInstructions != null))
                errors.Add(M($"{block.Id}: 'decisionMode', 'skipPort' und 'decisionInstructions' sind nur für Entscheidungen.",
                    $"{block.Id}: 'decisionMode', 'skipPort' and 'decisionInstructions' are only for wait blocks."));
            if (block.Type != "wait" && (block.Shows != null || block.PortDescriptions != null))
                errors.Add(M($"{block.Id}: 'shows' und 'portDescriptions' sind nur für Entscheidungen.",
                    $"{block.Id}: 'shows' and 'portDescriptions' are only for wait blocks."));
            ContractMap("arguments", block.Arguments, "flow");
            ContractMap("returns", block.Returns, "exit");
            void ContractMap(string property, Dictionary<string, string>? map, string type)
            {
                if (map == null) return;
                if (Version < 4 || block.Type != type)
                    errors.Add(M($"{block.Id}: '{property}' gibt es ab Format 4 für '{type}'.", $"{block.Id}: '{property}' is for '{type}' in format 4 or later."));
                foreach (var (name, value) in map)
                {
                    if (!Identifier().IsMatch(name) || value == null)
                        errors.Add(M($"{block.Id}.{property}.{name}: Einen gültigen Namen und einen Textwert angeben.",
                            $"{block.Id}.{property}.{name}: use a valid name and a text value."));
                    errors.AddRange(Unknown(block, value, comment: false));
                }
            }
            switch (block.Type)
            {
                case "script":
                    if (string.IsNullOrWhiteSpace(block.File)) errors.Add(M($"{block.Id}: Skriptdatei angeben.", $"{block.Id}: name the script file."));
                    else if (!ScriptFile().IsMatch(block.File)) errors.Add(M($"{block.Id}: Die Skriptdatei ist ein Dateiname mit der Endung .ts oder .js.", $"{block.Id}: the script file is a file name ending in .ts or .js."));
                    else if (block.Script == null) errors.Add(M($"{block.Id}: Die Skriptdatei '{block.File}' fehlt.", $"{block.Id}: the script file '{block.File}' is missing."));
                    if (block.Ports is { } named && (named.Length == 0 || named.Any(string.IsNullOrWhiteSpace) || named.Distinct().Count() != named.Length))
                        errors.Add(M($"{block.Id}: Jeden Port einmal benennen.", $"{block.Id}: name every port once."));
                    break;
                case "command":
                    if (string.IsNullOrWhiteSpace(block.Command)) errors.Add(M($"{block.Id}: Kommando eingeben.", $"{block.Id}: enter a command."));
                    break;
                case "wait":
                    if (block.Ports is not { Length: > 0 } ports || ports.Any(string.IsNullOrWhiteSpace) || ports.Distinct().Count() != ports.Length)
                        errors.Add(M($"{block.Id}: Die Ports benennen, zwischen denen eine Person wählt.", $"{block.Id}: name the ports a person can choose."));
                    if (block.DecisionMode is not (null or "manual" or "agent" or "skip"))
                        errors.Add(M($"{block.Id}: Als 'decisionMode' manual, agent oder skip wählen.",
                            $"{block.Id}: 'decisionMode' must be manual, agent or skip."));
                    if (block.DecisionMode == "skip" && (string.IsNullOrWhiteSpace(block.SkipPort) || block.Ports?.Contains(block.SkipPort) != true))
                        errors.Add(M($"{block.Id}: Zum Überspringen einen der Ports als 'skipPort' wählen.",
                            $"{block.Id}: choose one of the block's ports as 'skipPort' to skip the decision."));
                    foreach (var shown in block.Shows ?? []) errors.AddRange(Unshown(block, shown));
                    foreach (var port in block.PortDescriptions?.Keys.Except(block.Ports ?? []) ?? [])
                        errors.Add(M($"{block.Id}: 'portDescriptions' nennt '{port}', der kein Port des Bausteins ist.",
                            $"{block.Id}: 'portDescriptions' names '{port}', which is no port of the block."));
                    // A skip never needs a local model, even if the previous selection is kept.
                    if (block.DecisionMode != "skip") ModelChoice(block);
                    break;
                case "agent":
                    // A block from a preset has the task of the preset; a preset that is missing is a fault of its own.
                    if (string.IsNullOrWhiteSpace(block.Prompt) && block.Use == null) errors.Add(M($"{block.Id}: Auftrag für den Agenten eingeben.", $"{block.Id}: enter what the agent is to do."));
                    if (block.Ports is { } offered && (offered.Length == 0 || offered.Any(string.IsNullOrWhiteSpace) || offered.Distinct().Count() != offered.Length))
                        errors.Add(M($"{block.Id}: Jeden Port einmal benennen.", $"{block.Id}: name every port once."));
                    ModelChoice(block);
                    break;
                case "flow":
                    if (string.IsNullOrWhiteSpace(block.Flow) || !WorkflowFiles.IsFlowReference(block.Flow))
                        errors.Add(M($"{block.Id}: Den Workflow wählen, der als Subflow läuft.", $"{block.Id}: choose the workflow that runs as the subflow."));
                    if (block.Ports is not { Length: > 0 } exits || exits.Any(string.IsNullOrWhiteSpace) || exits.Distinct().Count() != exits.Length || Version >= 4 && exits.Contains(ErrorPort))
                        errors.Add(M($"{block.Id}: Die Ports sind die Ausgänge des Subflows, jeder einmal.", $"{block.Id}: the ports are the exits of the subflow, each once."));
                    break;
                case "labels":
                    var labels = (block.Add ?? []).Concat(block.Remove ?? []).ToArray();
                    if (labels.Length == 0) errors.Add(M($"{block.Id}: Ein Label zum Hinzufügen oder Entfernen nennen.", $"{block.Id}: name a label to add or remove."));
                    else if (labels.Any(string.IsNullOrWhiteSpace)) errors.Add(M($"{block.Id}: Ein Label hat keinen Namen.", $"{block.Id}: a label has no name."));
                    break;
                case "comment":
                    if (string.IsNullOrWhiteSpace(block.Body)) errors.Add(M($"{block.Id}: Den Text des Kommentars eingeben.", $"{block.Id}: enter the text of the comment."));
                    if (block.Marker is { } marker && !Identifier().IsMatch(marker))
                        errors.Add(M($"{block.Id}: Die Marke besteht aus Buchstaben, Ziffern, '-' und '_' und beginnt mit einem Buchstaben.", $"{block.Id}: the marker is letters, digits, '-' and '_', starting with a letter."));
                    errors.AddRange(Unknown(block, block.Body, comment: true));
                    // A comment goes to the issue or pull request: a folder of this computer does not.
                    foreach (var folder in Placeholders.Names(block.Body).Where(n => RepoField(n) is (var repo, "worktree") && Repos?.Any(r => r.Name == repo) == true).Distinct())
                        errors.Add(M($"{block.Id}: Ein Kommentar kann den Ordner eines Repositorys nicht nennen ({{{folder}}}).",
                            $"{block.Id}: a comment cannot name the folder of a repository ({{{folder}}})."));
                    break;
                case "merge":
                    if (string.IsNullOrWhiteSpace(block.PullRequest))
                        errors.Add(M($"{block.Id}: Den Pull Request nennen, etwa {{publish.pullRequest}} oder {{number}}.", $"{block.Id}: name the pull request, such as {{publish.pullRequest}} or {{number}}."));
                    foreach (var (field, text) in new[] { ("pullRequest", block.PullRequest), ("head", block.Head) })
                    {
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        try
                        {
                            if (Placeholders.Words(text).Count() != 1)
                                errors.Add(M($"{block.Id}: '{field}' ist ein Wert, kein Satz.", $"{block.Id}: '{field}' is one value, not several words."));
                        }
                        catch (FactoryException quote) { errors.Add(M($"{block.Id}: {quote.Text.De}", $"{block.Id}: {quote.Text.En}")); }
                        errors.AddRange(Unknown(block, text, comment: false));
                    }
                    if (block.Method is { } method && method is not ("merge" or "squash" or "rebase"))
                        errors.Add(M($"{block.Id}: 'method' ist merge, squash oder rebase.", $"{block.Id}: 'method' is merge, squash or rebase."));
                    break;
                case "git":
                case "github":
                    var tool = block.Type == "git" ? "git" : "gh";
                    if (string.IsNullOrWhiteSpace(block.Args)) errors.Add(M($"{block.Id}: Die Argumente von {tool} eingeben.", $"{block.Id}: enter the arguments of {tool}."));
                    else if (block.Args.TrimStart().StartsWith(tool + " ", StringComparison.Ordinal))
                        errors.Add(M($"{block.Id}: Nur die Argumente eingeben, ohne '{tool}' davor.", $"{block.Id}: enter only the arguments, without '{tool}' in front."));
                    else
                    {
                        // The arguments go to the program without a shell: they must split into words.
                        try { Placeholders.Words(block.Args); }
                        catch (FactoryException quote) { errors.Add(M($"{block.Id}: {quote.Text.De}", $"{block.Id}: {quote.Text.En}")); }
                    }
                    errors.AddRange(Unknown(block, block.Args, comment: false));
                    break;
                case "checks":
                    if (block.Checks is not { Length: > 0 } list) errors.Add(M($"{block.Id}: Mindestens eine Prüfung angeben.", $"{block.Id}: name at least one check."));
                    else
                    {
                        foreach (var check in list)
                        {
                            if (!Identifier().IsMatch(check.Name))
                                errors.Add(M($"{block.Id}: Die Prüfung '{check.Name}' braucht einen Namen aus Buchstaben, Ziffern, '-' und '_', der mit einem Buchstaben beginnt.",
                                    $"{block.Id}: the check '{check.Name}' needs a name of letters, digits, '-' and '_', starting with a letter."));
                            if (string.IsNullOrWhiteSpace(check.Command)) errors.Add(M($"{block.Id}.{check.Name}: Befehl eingeben.", $"{block.Id}.{check.Name}: enter a command."));
                        }
                        if (list.Select(c => c.Name).Distinct().Count() != list.Length)
                            errors.Add(M($"{block.Id}: Jede Prüfung einmal benennen.", $"{block.Id}: name every check once."));
                    }
                    break;
                case "exit":
                    if (Version >= 4 && block.Id == ErrorPort)
                        errors.Add(M("'error' ist kein fachlicher Ausgang.", "'error' is reserved and cannot be a subflow exit."));
                    break;
                case "end":
                    if (block.Outcome != null && !Outcomes.Contains(block.Outcome))
                        errors.Add(M($"{block.Id}: Das Ergebnis ist success, stopped oder failed.", $"{block.Id}: the outcome is success, stopped or failed."));
                    break;
                default:
                    errors.Add(M($"{block.Id}: unbekannter Typ '{block.Type}'.", $"{block.Id}: unknown type '{block.Type}'."));
                    break;
            }
            if (block.Timeout != null && (block.Type is not ("agent" or "command" or "checks" or "git" or "github" or "merge")
                && !(Version >= 4 && block.Type == "flow") || block.TimeLimit == null))
                errors.Add(block.Type == "flow" && Version >= 4
                    ? M($"{block.Id}: 'timeout' ist eine positive Frist in Sekunden oder hh:mm:ss.",
                        $"{block.Id}: 'timeout' needs a positive duration in seconds or hh:mm:ss.")
                    : M($"{block.Id}: 'timeout' gibt es für Agenten, Befehle, Prüfungen, git, gh und Merge, in Sekunden oder hh:mm:ss.",
                        $"{block.Id}: 'timeout' is for agents, commands, checks, git, gh and merge, in seconds or hh:mm:ss."));
            if (block.Lock is { } lockName)
            {
                if (block.Type is "wait" or "end" or "exit" || block.Type == "flow" && Version < 4)
                    errors.Add(M($"{block.Id}: 'lock' gibt es nicht für Warten, Enden und Ausgänge; bei einem Subflow steht es an seinen Bausteinen.",
                        $"{block.Id}: 'lock' is not for wait, end and exit blocks; for a subflow, put it on its blocks."));
                else if (!Identifier().IsMatch(lockName))
                    errors.Add(M($"{block.Id}: Die Sperre besteht aus Buchstaben, Ziffern, '-' und '_' und beginnt mit einem Buchstaben.",
                        $"{block.Id}: the lock is letters, digits, '-' and '_', starting with a letter."));
            }
            if (block.Repo is { } repoName)
            {
                if (!BlockDefinition.CanHaveRepo(block.Type))
                    errors.Add(M($"{block.Id}: 'repo' gibt es für Befehle, Prüfungen, git, gh und Merge.", $"{block.Id}: 'repo' is for commands, checks, git, gh and merge."));
                else if (Repos?.Any(r => r.Name == repoName) != true)
                    errors.Add(M($"{block.Id}: Der Workflow hat kein Repository '{repoName}'.", $"{block.Id}: the workflow has no repository '{repoName}'."));
            }
            if (block.Env is { } env)
            {
                if (block.Type is not ("command" or "checks" or "git" or "github" or "script"))
                    errors.Add(M($"{block.Id}: 'env' gibt es für Befehle, Prüfungen, git, gh und Skripte.", $"{block.Id}: 'env' is for commands, checks, git, gh and scripts."));
                foreach (var (variable, value) in env)
                {
                    if (!Variable().IsMatch(variable) || variable.StartsWith("INPUT_", StringComparison.OrdinalIgnoreCase))
                        errors.Add(M($"{block.Id}: '{variable}' ist kein Name einer Umgebungsvariable (Buchstaben, Ziffern, '_'; INPUT_ gehört den Eingaben).",
                            $"{block.Id}: '{variable}' is no name of an environment variable (letters, digits, '_'; INPUT_ is for the inputs)."));
                    else if (Repos?.Any(r => r.Name != null && variable.StartsWith(RepoVariablePrefix(r.Name), StringComparison.OrdinalIgnoreCase)) == true)
                        errors.Add(M($"{block.Id}: '{variable}' ist die Variable eines Repositorys des Laufs; die Factory setzt sie.",
                            $"{block.Id}: '{variable}' is the variable of a repository of the run; the Factory sets it."));
                    else if (value == null || BadReference().IsMatch(value))
                        errors.Add(M($"{block.Id}.{variable}: Einen Verweis als ${{secret:NAME}}, ${{var:NAME}} oder ${{env:NAME}} schreiben.",
                            $"{block.Id}.{variable}: write a reference as ${{secret:NAME}}, ${{var:NAME}} or ${{env:NAME}}."));
                }
            }
            if ((block.Source != null || block.Reads != null) && block.Type is not ("agent" or "wait"))
                errors.Add(M($"{block.Id}: 'source' und 'reads' gibt es für Agenten und die Zusammenfassung eines Warte-Bausteins.",
                    $"{block.Id}: 'source' and 'reads' are for agents and the summary of a wait block."));
            if (block.Source != null && !BlockDefinition.SourceViews.Contains(block.Source))
                errors.Add(M($"{block.Id}: 'source' ist full oder summary.", $"{block.Id}: 'source' is full or summary."));
            foreach (var read in block.Reads ?? [])
                if (Blocks.FirstOrDefault(b => b.Id == read) is not { } named)
                    errors.Add(M($"{block.Id}: 'reads' nennt '{read}', den es nicht gibt.", $"{block.Id}: 'reads' names '{read}', which there is not."));
                else if (named.Type == "exit") errors.Add(ExitRead(block, "'reads'", read));
            if (block.Outcome != null && block.Type != "end")
                errors.Add(M($"{block.Id}: 'outcome' gibt es nur für einen End-Baustein.", $"{block.Id}: 'outcome' is only for an end block."));
            if (block.Join is not (null or "all")) errors.Add(M($"{block.Id}: 'join' kann nur \"all\" sein.", $"{block.Id}: 'join' can only be \"all\"."));
            // A subflow is put in place of its block when a run starts, so the block is not there to wait for its branches.
            else if (block.Join != null && block.Type == "flow" && Version < 4)
                errors.Add(M($"{block.Id}: Ein Subflow kann nicht auf alle eingehenden Zweige warten. Einen Baustein davor warten lassen.",
                    $"{block.Id}: a subflow cannot wait for all incoming branches. Let a block before it wait."));
        }
        errors = errors.Distinct().ToList();
        if (errors.Count > 0) return errors.ToArray();

        var ids = Blocks.Select(b => b.Id).ToHashSet();
        foreach (var connection in Connections)
        {
            var name = $"{connection.From}.{connection.Port} → {connection.To}";
            if (connection.From != Start && !ids.Contains(connection.From)) { errors.Add(M($"{name}: unbekannte Quelle.", $"{name}: unknown source.")); continue; }
            if (connection.To != End && !ids.Contains(connection.To)) { errors.Add(M($"{name}: unbekanntes Ziel.", $"{name}: unknown target.")); continue; }
            var source = connection.From == Start ? null : Block(connection.From);
            var ports = source == null ? ["next"] : source.Type == "script" && source.Ports == null ? null : PortsOf(source);
            // Any block that can fail may lead its failure on through its error port.
            var error = connection.Port == ErrorPort && source != null && CanFail(source);
            if (string.IsNullOrWhiteSpace(connection.Port) || ports != null && !ports.Contains(connection.Port) && !error)
                errors.Add(M($"{name}: '{connection.From}' hat keinen Port '{connection.Port}'.", $"{name}: '{connection.From}' has no port '{connection.Port}'."));
            if (!connection.ValidGeometry())
                errors.Add(M($"{name}: Ungültige Anschlussseite, Position oder Wegpunkte.", $"{name}: invalid side, offset or waypoints."));
            if (Connections.Count(c => c.From == connection.From && c.Port == connection.Port && c.To == connection.To) > 1) errors.Add(M($"{name}: Die Verbindung kommt mehrfach vor.", $"{name}: the connection is there more than once."));
            // A subflow is put in place of its block when a run starts: a line from it back to itself would lead nowhere.
            if (connection.From == connection.To && source?.Type == "flow" && Version < 4)
                errors.Add(M($"{name}: Ein Subflow kann nicht direkt zu sich selbst zurückführen. Über einen Baustein davor führen.",
                    $"{name}: a subflow cannot lead straight back to itself. Lead through a block before it."));
        }
        if (!Connects(Start, "next")) errors.Add(M("'start' mit einem Baustein verbinden.", "Connect 'start' to a block."));
        if (Sources is { } sources && (sources.Length == 0 || sources.Any(s => !SourceKinds.Contains(s))))
            errors.Add(M($"'sources' nennt, wovon ein Lauf startet: {string.Join(", ", SourceKinds)}.", $"'sources' names what a run starts from: {string.Join(", ", SourceKinds)}."));
        foreach (var block in Blocks)
        {
            // A command, git, gh or Quality gates block that fails without a connection stops the run with the reason;
            // so does a merge block whose checks fail or that GitHub refuses.
            var required = block.Type is "command" or "git" or "github" or "checks" ? ["pass"] : block.Type == "merge" ? ["merged"] : PortsOf(block);
            foreach (var port in required.Where(p => !Connects(block.Id, p)))
                errors.Add(M($"{block.Id}.{port}: Den Port verbinden.", $"{block.Id}.{port}: connect the port."));
            if (block.Type == "script" && required.Length == 0)
                errors.Add(M($"{block.Id}: Mindestens einen Port verbinden.", $"{block.Id}: connect at least one port."));
        }
        var reachable = new HashSet<string> { Start };
        while (true)
        {
            var before = reachable.Count;
            reachable.UnionWith(Connections.Where(c => reachable.Contains(c.From)).Select(c => c.To).ToArray());
            if (before == reachable.Count) break;
        }
        errors.AddRange(Blocks.Where(b => !reachable.Contains(b.Id)).Select(b => M($"{b.Id}: Kein Weg von 'start' führt hierher.", $"{b.Id}: no path from 'start' leads here.")));
        return errors.Distinct().ToArray();
    }
}

// Reads and writes the workflows of a project. They are folders of the repository: workflow.json and a file per script.
public static partial class WorkflowFiles
{
    private static Message M(string de, string en) => new(de, en);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]*$")]
    internal static partial Regex Name();

    public static bool IsFlowReference(string value) =>
        value.StartsWith("shared/", StringComparison.Ordinal) ? Name().IsMatch(value["shared/".Length..]) : Name().IsMatch(value);

    public static string DefaultSharedRoot()
    {
        var home = Environment.GetEnvironmentVariable("FACTORY_HOME") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".alta", "factory");
        return Path.Combine(home, "workflows");
    }

    public static string Root(string projectDirectory) => Path.Combine(projectDirectory, ".alta", "factory", "workflows");

    public static string FolderOf(string projectDirectory, string name, string? sharedRoot = null)
    {
        if (name.StartsWith("shared/", StringComparison.Ordinal))
        {
            var shortName = name["shared/".Length..];
            return Name().IsMatch(shortName)
                ? Path.Combine(sharedRoot ?? DefaultSharedRoot(), shortName)
                : throw new WorkflowException([M($"'{name}': Ein Workflow-Name besteht aus Buchstaben, Ziffern, '-' und '_'.", $"'{name}': a workflow name has letters, digits, '-' and '_'.")]);
        }
        return Name().IsMatch(name)
            ? Path.Combine(Root(projectDirectory), name)
            : throw new WorkflowException([M($"'{name}': Ein Workflow-Name besteht aus Buchstaben, Ziffern, '-' und '_'.", $"'{name}': a workflow name has letters, digits, '-' and '_'.")]);
    }

    // The address of a workflow is a tree path: projects/<project>/<name> (in the repo) or shared/<name> (shared on this machine).
    public static string Folder(string path, string projectDirectory, string? sharedRoot = null)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts is ["projects", _, var name]) return FolderOf(projectDirectory, name, sharedRoot);
        if (parts is ["shared", var shared]) return FolderOf(projectDirectory, "shared/" + shared, sharedRoot);
        throw new WorkflowException([M($"'{path}': Einen Workflow als projects/<projekt>/<name> oder shared/<name> angeben.", $"'{path}': name a workflow as projects/<project>/<name> or shared/<name>.")]);
    }

    public static string[] Names(string projectDirectory)
    {
        var root = Root(projectDirectory);
        RecoverExtractionParents(root);
        return !Directory.Exists(root) ? [] : Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, "workflow.json")))
            .Select(d => Path.GetFileName(d)!).Where(n => Name().IsMatch(n)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string[] SharedNames(string? sharedRoot = null)
    {
        var root = sharedRoot ?? DefaultSharedRoot();
        return !Directory.Exists(root) ? [] : Directory.GetDirectories(root).Where(d => File.Exists(Path.Combine(d, "workflow.json")))
            .Select(d => Path.GetFileName(d)!).Where(n => Name().IsMatch(n)).Order(StringComparer.OrdinalIgnoreCase).Select(n => "shared/" + n).ToArray();
    }

    public static string[] AllNames(string projectDirectory, string? sharedRoot = null) =>
        [.. Names(projectDirectory), .. SharedNames(sharedRoot)];

    private static string VersionOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content))[..16].ToLowerInvariant();

    // The workflow with its scripts, what is wrong with it and with the subflows it uses, and the version of its file.
    // A fault does not stop the reading.
    public static (WorkflowDefinition Definition, Message[] Errors, string Version, string Text) Read(string folder, IReadOnlySet<string>? modelProfiles = null, string? sharedRoot = null, string? localRoot = null)
    {
        var (definition, errors, version, text) = ReadFolder(folder, modelProfiles, Presets.Roots(folder, localRoot, sharedRoot));
        var (_, faults) = Subflows.Resolve(folder, definition, modelProfiles, sharedRoot, localRoot);
        return (definition, [.. errors, .. faults], version, text);
    }

    // The workflow of one folder and its own faults, without looking at its subflows. Its blocks that use a preset are
    // made whole from the preset (presets: where to look; by default beside the workflows of the folder, then shared).
    // A file or folder the Factory reads or changes, and the folders above it up to the folder of the workflows (levels),
    // must not be links: a link a repository brings could lead a read, a save, a move or a delete outside it.
    internal static void NotLinked(string path, int levels)
    {
        var current = Path.GetFullPath(path);
        for (var level = 0; level < levels && !string.IsNullOrEmpty(current); level++)
        {
            FileSystemInfo item = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (item.Exists && item.LinkTarget != null)
                throw new WorkflowException([M($"{current} ist ein Link; die Factory folgt ihm nicht.", $"{current} is a link; the Factory does not follow it.")]);
            current = Path.GetDirectoryName(current);
        }
    }

    // Inspect only the envelope: another format may not even have the same shape of blocks.
    internal static WorkflowDefinition ParseWorkflow(string text, bool writing = false)
    {
        try
        {
            using var json = JsonDocument.Parse(text);
            var root = json.RootElement;
            var version = WorkflowFormatsPolicy.VersionOf(root);
            if (WorkflowFormatsPolicy.CanRead(version) && (!writing || WorkflowFormatsPolicy.CanWrite(version)))
            {
                if (version >= 4) CheckContractSyntax(root);
                return root.Deserialize<WorkflowDefinition>(WorkflowDefinition.Json)!;
            }
        }
        catch (JsonException error) { throw new WorkflowException([Message.Same("workflow.json: " + error.Message)]); }
        var known = string.Join(", ", writing ? WorkflowFormatsPolicy.Writable : WorkflowFormatsPolicy.Readable);
        throw new WorkflowException([M(
            $"workflow.json: Unbekanntes Format. Diese Factory unterstützt die Formatversionen {known}.",
            $"workflow.json: Unknown format. This Factory supports the format versions {known}.")]);
    }

    private static void CheckContractSyntax(JsonElement root)
    {
        foreach (var list in root.EnumerateObject().Where(p => p.Name.Equals("blocks", StringComparison.OrdinalIgnoreCase)))
        {
            if (list.Value.ValueKind != JsonValueKind.Array || list.Value.EnumerateArray().Any(b => b.ValueKind != JsonValueKind.Object))
                throw new JsonException("'blocks' must be an array of objects.");
            foreach (var block in list.Value.EnumerateArray())
            foreach (var maps in block.EnumerateObject().Where(p => p.Name.Equals("arguments", StringComparison.OrdinalIgnoreCase)
                || p.Name.Equals("returns", StringComparison.OrdinalIgnoreCase)).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                var map = maps.First().Value;
                if (maps.Count() != 1 || map.ValueKind != JsonValueKind.Object
                    || map.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal).Any(g => g.Count() > 1 || g.First().Value.ValueKind != JsonValueKind.String))
                    throw new JsonException($"'{maps.Key}' must be an object with unique names and text values.");
            }
        }
    }

    internal static (WorkflowDefinition Definition, Message[] Errors, string Version, string Text) ReadFolder(string folder, IReadOnlySet<string>? modelProfiles = null,
        PresetRoots? presets = null)
    {
        var file = Path.Combine(folder, "workflow.json");
        if (!File.Exists(file)) RecoverExtractionParents(Path.GetDirectoryName(Path.GetFullPath(folder))!, Path.GetFileName(folder));
        if (!File.Exists(file)) throw new WorkflowException([M($"Unter {file} liegt kein Workflow.", $"There is no workflow at {file}.")]);
        NotLinked(file, 3);
        var content = File.ReadAllBytes(file);
        // An editor of Windows may write a byte order mark first; it is not part of the JSON.
        var text = Encoding.UTF8.GetString(content).TrimStart('\uFEFF');
        WorkflowDefinition definition;
        try { CheckExtractionMarker(folder); definition = ParseWorkflow(text); }
        catch (WorkflowException error) { return (new(), error.Errors.ToArray(), VersionOf(content), text); }
        var (resolved, errors) = ResolveFile(folder, definition, modelProfiles, presets);
        return (resolved, errors, VersionOf(content), text);
    }

    internal static (WorkflowDefinition Definition, Message[] Errors) ResolveFile(string folder, WorkflowDefinition definition,
        IReadOnlySet<string>? modelProfiles, PresetRoots? presets)
    {
        // What a run says about its subflows is never part of a file.
        definition = definition with
        {
            Subflows = null,
            ResolvedFlows = null,
            Blocks = definition.Blocks.Select(block =>
            {
                block = block with { UseVersion = null, Outputs = null };
                if (block.Type != "script" || block.File == null || !WorkflowDefinition.ScriptFile().IsMatch(block.File)) return block with { Script = null };
                var script = Path.Combine(folder, block.File);
                if (File.Exists(script)) NotLinked(script, 1);
                return block with { Script = File.Exists(script) ? File.ReadAllText(script) : null };
            }).ToArray()
        };
        var (resolved, faults) = Presets.Resolve(definition, presets ?? Presets.Roots(folder));
        return (resolved, [.. faults, .. resolved.Errors(modelProfiles)]);
    }

    // Capture the validated graph, its scripts and presets, and each referenced graph without inserting its blocks.
    public static WorkflowDefinition Load(string folder, IReadOnlySet<string>? modelProfiles = null, string? sharedRoot = null, string? localRoot = null)
    {
        var (definition, errors, _, _) = ReadFolder(folder, modelProfiles, Presets.Roots(folder, localRoot, sharedRoot));
        var (resolved, faults) = Subflows.Resolve(folder, definition, modelProfiles, sharedRoot, localRoot);
        if (errors.Length != 0 || faults.Length != 0) throw new WorkflowException([.. errors, .. faults]);
        var exits = Subflows.ExitsOf(resolved);
        // A workflow run on its own still finishes at an exit. A called graph retains its original exit nodes.
        return exits.Length == 0 ? resolved : resolved with
        {
            Connections = [.. resolved.Connections, .. exits.Select(exit => new ConnectionDefinition(exit, "next", WorkflowDefinition.End))]
        };
    }

    // Writes workflow.json, also when the workflow still has faults, and gives a new script block its file.
    // Scripts that exist are never touched.
    private static readonly Lock WorkflowWrites = new();

    public static SaveResult Save(string projectDirectory, string name, string definitionJson, string? expectedVersion, IReadOnlySet<string>? modelProfiles = null, string? sharedRoot = null)
    {
        lock (WorkflowWrites) return SaveCore(projectDirectory, name, definitionJson, expectedVersion, modelProfiles, sharedRoot);
    }

    private static SaveResult SaveCore(string projectDirectory, string name, string definitionJson, string? expectedVersion, IReadOnlySet<string>? modelProfiles, string? sharedRoot)
    {
        var folder = FolderOf(projectDirectory, name, sharedRoot);
        var file = Path.Combine(folder, "workflow.json");
        if (!File.Exists(file) && !name.StartsWith("shared/", StringComparison.Ordinal)) RecoverExtractionParents(Root(projectDirectory), name);
        NotLinked(file, 3);
        CheckExtractionMarker(folder);
        var definition = ParseWorkflow(definitionJson, writing: true);
        definition = definition with { Subflows = null, ResolvedFlows = null, Blocks = definition.Blocks.Select(b => b with { Script = null, UseVersion = null, Outputs = null }).ToArray() };
        if (definition.Version < 4 && definition.Blocks.Any(b => b.Arguments != null || b.Returns != null))
            throw new WorkflowException([M("'arguments' und 'returns' benötigen Format 4. Formatwechsel nur per Migration.",
                "'arguments' and 'returns' require format 4. Only a migration can change the workflow format.")]);

        // A save whose answer was lost is sent again: a file that already says the same is not a conflict.
        var text = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(definition, WorkflowDefinition.FileJson) + "\n");
        var written = File.Exists(file) ? File.ReadAllBytes(file) : null;
        // Force bypasses a stale content hash, never a format mismatch.
        if (written != null && ParseWorkflow(Encoding.UTF8.GetString(written).TrimStart('\uFEFF'), writing: true).Version != definition.Version)
            throw new WorkflowException([M("Formatwechsel nur per Migration.", "Only a migration can change the workflow format.")]);
        if (written == null || !written.AsSpan().SequenceEqual(text))
        {
            var current = written == null ? "" : VersionOf(written);
            if (expectedVersion != null && expectedVersion != current) return new SaveResult(current, [], true);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(file, text);
        }
        foreach (var block in definition.Blocks.Where(b => b.Type == "script" && b.File != null && WorkflowDefinition.ScriptFile().IsMatch(b.File)))
        {
            var script = Path.Combine(folder, block.File!);
            if (!File.Exists(script)) File.WriteAllText(script, ScriptTemplate(block, definition));
        }
        ModuleTypes.Write(Path.GetDirectoryName(Path.GetFullPath(folder))!);
        var (_, errors, version, _) = Read(folder, modelProfiles, sharedRoot, Root(projectDirectory));
        return new SaveResult(version, errors, false);
    }

    public static void Delete(string projectDirectory, string name, string? sharedRoot = null)
    {
        var folder = FolderOf(projectDirectory, name, sharedRoot);
        if (!Directory.Exists(folder))
            throw new FactoryException(M($"Den Workflow '{name}' gibt es nicht.", $"There is no workflow '{name}'."));
        NotLinked(folder, 2);
        if (!File.Exists(Path.Combine(folder, "workflow.json")))
            throw new FactoryException(M($"{folder} hat keine workflow.json; die Factory löscht nur Workflows.", $"{folder} has no workflow.json; the Factory deletes only workflows."));
        Directory.Delete(folder, recursive: true);
    }

    public static void Rename(string projectDirectory, string name, string newName, string? sharedRoot = null)
    {
        var from = FolderOf(projectDirectory, name, sharedRoot);
        var to = FolderOf(projectDirectory, newName, sharedRoot);
        if (!Directory.Exists(from))
            throw new FactoryException(M($"Den Workflow '{name}' gibt es nicht.", $"There is no workflow '{name}'."));
        if (string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase)) return;
        NotLinked(from, 2);
        NotLinked(Path.GetDirectoryName(to)!, 1);
        if (Directory.Exists(to))
            throw new FactoryException(M($"Den Workflow '{newName}' gibt es schon.", $"There is a workflow '{newName}' already."));
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from, to);
    }

    // A copy of a workflow beside it, with its scripts, under the first free name of name-copy, name-copy-2, …
    public static string Duplicate(string projectDirectory, string name, string? sharedRoot = null)
    {
        var from = FolderOf(projectDirectory, name, sharedRoot);
        if (!Directory.Exists(from))
            throw new FactoryException(M($"Den Workflow '{name}' gibt es nicht.", $"There is no workflow '{name}'."));
        NotLinked(from, 2);
        var copy = name + "-copy";
        for (var number = 2; Directory.Exists(FolderOf(projectDirectory, copy, sharedRoot)); number++) copy = name + "-copy-" + number;
        var to = FolderOf(projectDirectory, copy, sharedRoot);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        return copy;
    }

    private static string ScriptTemplate(BlockDefinition block, WorkflowDefinition definition) => $$"""
        import * as cli from 'cli';
        import * as agent from 'agent';
        import * as run from 'run';

        // {{block.Id}}: export `result` with the port to follow and the output that later blocks read.
        export const result = { port: "{{definition.PortsOf(block).FirstOrDefault() ?? "next"}}", output: null };

        """;
}
