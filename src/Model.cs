using System.Text.Json;
using System.Text.RegularExpressions;

public record Node(string Id, string Kind, double X, double Y, string? Profile = null, string? Model = null, string? Tier = null,
    string? Mode = null, string? Prompt = null, string? Patterns = null, string? Label = null, string? ModelProfileId = null, bool? FallbackDecision = null, string? Instructions = null,
    PoolMember[]? Members = null, bool AllowTemporary = false, string? ReviewProfile = null, string? ReviewMode = null,
    string? Program = null, string[]? Arguments = null, int TimeoutSeconds = 600)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? TierReasoning { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesAgent => Kind is "prompt" or "plan" or "implement" or "review" or "check" or "analysis" || Kind == "decision" && Mode == "agent";
}
public record Edge(string From, string Port, string To);
public record Graph(int Version, int MaxRework, Node[] Nodes, Edge[] Edges, string? DefaultModelProfileId = null, string? Context = null, string? DisplayName = null)
{
    // Preserve the plan/approval/implementation contract of the classic workflow.
    // Analysis/pool pairs can also run as an independent workflow.
    public static readonly Dictionary<string, Dictionary<string,string>> Routes = new()
    {
        ["start"] = new() { ["next"] = "plan" }, ["plan"] = new() { ["next"] = "gate" },
        ["gate"] = new() { ["approve"] = "implement", ["revise"] = "plan" },
        ["implement"] = new() { ["next"] = "review" },
        ["prompt"] = new() { ["next"] = "" }, ["analysis"] = new() { ["next"] = "" }, ["pool"] = new() { ["next"] = "" },
        ["decision"] = new() { ["true"] = "", ["false"] = "" }, ["check"] = new() { ["next"] = "" },
        ["quality"] = new() { ["pass"] = "", ["fail"] = "" },
        ["review"] = new() { ["pass"] = "end", ["rework"] = "implement" }, ["end"] = new()
    };
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ToolsOnly => Nodes.Any(n=>n.Kind=="quality") && Nodes.All(n=>n.Kind is "start" or "quality" or "end");

    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesElsa => Nodes.Any(n=>n.Kind=="prompt");

    // Traverse the saved edges; the visual position and JSON array order are irrelevant.
    internal string[] ElsaSequence()
    {
        if(Nodes.Any(n=>n.Kind is not ("start" or "prompt" or "end")))
            throw new InvalidDataException("Ein Elsa-Ablauf verbindet Start, Modell-Prompts und Ende. Andere Blocktypen benötigen einen eigenen Ablauf.");
        var node=Nodes.Single(n=>n.Kind=="start");
        var byId=Nodes.ToDictionary(n=>n.Id);
        var next=Edges.ToDictionary(e=>e.From,e=>e.To);
        var visited=new HashSet<string>{node.Id};
        var prompts=new List<string>();
        while(node.Kind!="end")
        {
            node=byId[next[node.Id]];
            if(!visited.Add(node.Id)) throw new InvalidDataException("Die Elsa-Promptfolge enthält einen Zyklus.");
            if(node.Kind=="prompt") prompts.Add(node.Id);
        }
        if(visited.Count!=Nodes.Length || prompts.Count==0)
            throw new InvalidDataException("Alle Blöcke müssen in einer durchgehenden Elsa-Promptfolge liegen.");
        return prompts.ToArray();
    }

    public bool HasCheckBeforePool()
    {
        var nodes=Nodes.ToDictionary(n=>n.Id);
        var exits=Edges.ToLookup(e=>e.From);
        var seen=new HashSet<string>();
        var pending=new Stack<Node>(Nodes.Where(n=>n.Kind=="start"));
        while(pending.TryPop(out var node))
        {
            if(!seen.Add(node.Id) || node.Kind=="pool") continue;
            if(node.Kind=="check") return true;
            foreach(var edge in exits[node.Id]) pending.Push(nodes[edge.To]);
        }
        return false;
    }

    public string? EffectivePresetId(Node node)
    {
        if (!node.UsesAgent && node.Kind!="pool") return null;
        if (!string.IsNullOrEmpty(node.ModelProfileId)) return node.ModelProfileId;
        return string.IsNullOrWhiteSpace(node.Model) && string.IsNullOrWhiteSpace(node.Tier) ? DefaultModelProfileId : null;
    }

    public string[] Errors(IEnumerable<string> profiles, ModelPreset[]? presets = null)
    {
        var errors = new List<string>();
        if (Version != 1 || MaxRework < 0) errors.Add("Formatversion 1 und ein nichtnegatives Rundenlimit erforderlich.");
        if (Nodes == null || Edges == null || Edges.Any(e => e == null || e.Port == null) || Nodes.Any(n => n == null || n.Kind == null || string.IsNullOrWhiteSpace(n.Id)) ||
            Nodes.DistinctBy(n => n.Id).Count() != Nodes.Length) return ["Ungültige oder doppelte Block-ID."];
        if (Nodes.Count(n => n.Kind == "start") != 1) errors.Add("Genau ein Startblock erforderlich.");
        var presetIds = (presets ?? []).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        if (!ToolsOnly && !string.IsNullOrEmpty(DefaultModelProfileId) && !presetIds.Contains(DefaultModelProfileId))
            errors.Add("Das Standard-Modellprofil fehlt. In den Workflow-Einstellungen ein gültiges Profil wählen.");
        foreach (var n in Nodes)
        {
            if (!Routes.TryGetValue(n.Kind, out var ports)) { errors.Add($"Unbekannter Block {n.Id}"); continue; }
            if (n.Kind == "decision" && n.Mode is not ("agent" or "paths"))
                errors.Add($"{n.Id}: Entscheidungsart fehlt.");
            if ((n.Kind is "prompt" or "analysis" or "check" || n.Kind == "decision" && n.Mode == "agent") && string.IsNullOrWhiteSpace(n.Prompt))
                errors.Add($"{n.Id}: Prompt fehlt.");
            if (n.Kind == "decision" && n.Mode == "paths" && string.IsNullOrWhiteSpace(n.Patterns))
                errors.Add($"{n.Id}: Mindestens ein Pfadmuster eingeben.");
            if (n.UsesAgent && !profiles.Contains(n.Profile))
                errors.Add($"{n.Id}: Profil '{n.Profile}' fehlt.");
            if (!string.IsNullOrWhiteSpace(n.Model) && !string.IsNullOrWhiteSpace(n.Tier))
                errors.Add($"{n.Id}: Modell oder Tier wählen.");
            if (n.Kind=="pool")
            {
                var members=n.Members ?? [];
                if (members.Any(m=>m==null || string.IsNullOrWhiteSpace(m.Profile) || !profiles.Contains(m.Profile)) ||
                    members.DistinctBy(m=>m.Profile).Count()!=members.Length)
                    errors.Add($"{n.Id}: Vorhandene Spezialisten jeweils einmal auswählen.");
                if (members.Length==0 && !n.AllowTemporary) errors.Add($"{n.Id}: Spezialisten auswählen oder temporäre Rollen erlauben.");
                if (n.ReviewMode is not (null or "off" or "all" or "adaptive"))
                    errors.Add($"{n.Id}: Unbekannte Review-Einstellung.");
                if ((n.ReviewMode is "all" or "adaptive" || n.ReviewMode==null && n.ReviewProfile!=null) && !profiles.Contains(n.ReviewProfile))
                    errors.Add($"{n.Id}: Reviewprofil fehlt.");
            }
            if ((n.UsesAgent || n.Kind=="pool") && !string.IsNullOrEmpty(n.ModelProfileId))
            {
                if (!presetIds.Contains(n.ModelProfileId)) errors.Add($"{n.Id}: Das gewählte Modellprofil fehlt.");
                if (!string.IsNullOrWhiteSpace(n.Model) || !string.IsNullOrWhiteSpace(n.Tier))
                    errors.Add($"{n.Id}: Modellprofil oder direkte Modellauswahl wählen.");
            }
            if (n.Kind=="quality")
            {
                if (string.IsNullOrWhiteSpace(n.Program) || n.Program.Any(char.IsControl))
                    errors.Add($"{n.Id}: Ausführbares Programm angeben.");
                if (n.Arguments?.Any(a=>a==null || a.Contains('\0'))==true)
                    errors.Add($"{n.Id}: Ungültiges Programmargument.");
                if (n.TimeoutSeconds<=0 || n.TimeoutSeconds>4294967)
                    errors.Add($"{n.Id}: Ungültiges Zeitlimit in Sekunden.");
            }
            foreach (var port in ports.Keys)
            {
                int count=Edges.Count(e=>e.From==n.Id && e.Port==port);
                if (n.Kind=="quality" && port=="fail" && count==0) continue;
                if (count!=1) errors.Add($"{n.Id}.{port}: genau eine Kante erforderlich.");
            }
        }
        foreach (var edge in Edges)
        {
            var source = Nodes.FirstOrDefault(n => n.Id == edge.From);
            if (source == null || !Routes.TryGetValue(source.Kind, out var ports) || !ports.ContainsKey(edge.Port) ||
                !Nodes.Any(n => n.Id == edge.To))
                errors.Add($"Ungültige Kante {edge.From}.{edge.Port} → {edge.To}");
            else
            {
                var target=Nodes.Single(n=>n.Id==edge.To);
                if (target.Kind=="pool" && source.Kind!="analysis")
                    errors.Add($"{target.Id}: Der Eingang eines Agentenpools benötigt eine Analyse.");
                if (source.Kind=="analysis" && target.Kind is not ("pool" or "end"))
                    errors.Add($"{source.Id}: Analyse mit Agentenpool oder Ende verbinden.");
            }
        }
        var reachable = Nodes.Where(n => n.Kind == "start").Select(n => n.Id).ToHashSet();
        while (true)
        {
            int before = reachable.Count;
            reachable.UnionWith(Edges.Where(e => reachable.Contains(e.From)).Select(e => e.To).ToArray());
            if (before == reachable.Count) break;
        }
        errors.AddRange(Nodes.Where(n => !reachable.Contains(n.Id)).Select(n => $"Unerreichbarer Block {n.Id}"));
        if (errors.Count != 0) return errors.ToArray();

        if (UsesElsa)
        {
            try { ElsaSequence(); } catch(InvalidDataException ex) {errors.Add(ex.Message);}
            return errors.ToArray();
        }

        // A decision or a test may be inserted between existing stages. Follow both
        // arms to check that no path enters implementation without an approved plan.
        var byId = Nodes.ToDictionary(n => n.Id);
        var exits = Edges.ToLookup(e => e.From);
        static bool Intermediate(string kind) => kind is "decision" or "check" or "analysis" or "pool" or "quality";
        var complete=new HashSet<string>();
        var visiting=new HashSet<string>();
        bool UnboundedCycle(string id)
        {
            if (!Intermediate(byId[id].Kind) || complete.Contains(id)) return false;
            if (!visiting.Add(id)) return true;
            bool cycle=exits[id].Any(e=>!(byId[id].Kind=="quality" && e.Port=="fail") && UnboundedCycle(e.To));
            visiting.Remove(id);
            complete.Add(id);
            return cycle;
        }
        if (Nodes.Any(n=>UnboundedCycle(n.Id))) errors.Add("Zyklus ohne begrenzte Nacharbeitskante.");
        foreach (var origin in Nodes.Where(n=>!Intermediate(n.Kind)))
        foreach (var edge in exits[origin.Id])
        {
            string required=Routes[origin.Kind][edge.Port];
            var visited=new HashSet<(string,bool)>();
            bool ValidTarget(string id,bool conditional,bool repairing)
            {
                var kind=byId[id].Kind;
                if (!Intermediate(kind))
                    return kind==required || conditional && kind=="end" || repairing && kind=="implement" &&
                        (origin.Kind is "implement" or "review" || origin.Kind=="gate" && edge.Port=="approve");
                if (!visited.Add((id,repairing))) return true;
                return exits[id].All(next=>ValidTarget(next.To,true,repairing || kind=="quality" && next.Port=="fail"));
            }
            if (!ValidTarget(edge.To,false,false))
                errors.Add($"Ungültiger Pfad ab {origin.Id}.{edge.Port}: {required} erwartet.");
        }
        return errors.ToArray();
    }
}

public record Profile(string Id, string Briefing, string Memory);
public record Created(string Session, string? Worktree);
public record Plan(string Goal, string[] Criteria, string ImplementProfile, string ReviewProfile);
public record Finding(string Criterion, string Detail);
public record Entry(string Node, string? Port, string Attempt, string? Session, string Detail, string? Turn, string? Worktree, bool ViaSessionCommand = false);
public record Observation(string Status, string? Answer, string? Error, string? RunId = null);
public interface IFactoryHost
{
    Task<Created> Create(Node node, string title, string? worktree, string? baseCommit = null);
    Task<GatewayInput> ReadChanges(string baseRef, string headRef, bool includePatch);
    Task<Created[]> Candidates(Node node, string title, string? worktree);
    Task CheckActor(Node node, Created actor);
    Task<bool> IsWorking(string session);
    Task<string> GateDirectory(Run run,CancellationToken token);
    Task<string?> Send(string session, string prompt);
    Task<Observation> Observe(string session,string attempt,string? runId,bool decision = false);
}

public class Run
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public required string Project { get; init; }
    public string? Space { get; set; }
    public string? ElsaOwner { get; init; }
    public string? ElsaState { get; set; }
    public string? ElsaBookmark { get; set; }
    public string? ElsaAnswer { get; set; }
    public string? ElsaOutput { get; set; }
    public string Workflow { get; init; } = "import";
    public GithubIssue? Issue { get; init; }
    public string? TargetBranch { get; init; }
    public string? TargetCommit { get; init; }
    public required Graph Graph { get; init; }
    public required string Task { get; init; }
    public required Profile[] Profiles { get; init; }
    public WorkPackage[]? Packages { get; set; }
    public string? AnalysisSummary { get; set; }
    public PoolState? Pool { get; set; }
    public List<PoolResult> PoolResults { get; set; } = [];
    public bool PerStepSessions { get; init; }
    public ModelPreset[] ModelPresets { get; init; } = [];
    public required string Node { get; set; }
    public int Revision { get; set; }
    public string Status { get; set; } = "active";
    public string Phase { get; set; } = "ready";
    public string Attempt { get; set; } = "";
    public string? Turn { get; set; }
    public string? BaseRef { get; init; }
    public string? HeadRef { get; init; }
    public GatewayInput? Changes { get; set; }
    public string? Feedback { get; set; }
    public string? Reason { get; set; }
    public string? Worktree { get; set; }
    public int Round { get; set; }
    public int ApprovedRevision { get; set; }
    public int AllowedExtra { get; set; }
    public Plan? Plan { get; set; }
    public Finding[] Findings { get; set; } = [];
    public Created[] Candidates { get; set; } = [];
    public List<GateExecution> GateExecutions { get; set; } = [];
    public List<Entry> History { get; set; } = [];
    public Dictionary<string,string> SubmittedResults { get; set; } = new();
    public Dictionary<string,Created> Sessions { get; set; } = new();
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    [System.Text.Json.Serialization.JsonIgnore]
    public Node Block => Graph.Nodes.Single(n => n.Id == Node);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Title => $"Factory {Id} {Attempt}";
    [System.Text.Json.Serialization.JsonIgnore]
    public string RoleKey => SessionKey(Block);
    public string SessionKey(Node node) => !PerStepSessions && node.Kind == "implement" ? "implement" : node.Id;
    [System.Text.Json.Serialization.JsonIgnore]
    public Created? Actor => Sessions.GetValueOrDefault(RoleKey);
    [System.Text.Json.Serialization.JsonIgnore]
    public Node Cast
    {
        get
        {
            var node = Block with { Profile = Block.Kind switch
                { "implement" => Plan!.ImplementProfile, "review" => Plan!.ReviewProfile, _ => Block.Profile } };
            var id = Graph.EffectivePresetId(node);
            return string.IsNullOrEmpty(id) ? node : ModelPresets.Single(p => p.Id == id).Apply(node);
        }
    }
    public void Log(string detail, string? port = null, bool viaSessionCommand = false) => History.Add(new(Node, port, Attempt, Actor?.Session, detail, Turn, Actor?.Worktree, viaSessionCommand));
    public void Follow(string port, string detail, bool viaSessionCommand = false)
    {
        Log(detail, port, viaSessionCommand);
        Node = Graph.Edges.Single(e => e.From == Node && e.Port == port).To;
        Attempt = Guid.NewGuid().ToString("N");
        Turn = null;
        Phase = "ready";
        Status = Block.Kind switch { "end" => "done", "gate" => "approval", _ => "active" };
    }
}
