using System.Text.Json;
using System.Text.RegularExpressions;

public record Node(string Id, string Kind, double X, double Y, string? Profile = null, string? Model = null, string? Tier = null);
public record Edge(string From, string Port, string To);
public record Graph(int Version, int MaxRework, Node[] Nodes, Edge[] Edges)
{
    // Legal targets keep human approval and the independent review on every path.
    public static readonly Dictionary<string, Dictionary<string,string>> Routes = new()
    {
        ["start"] = new() { ["next"] = "plan" }, ["plan"] = new() { ["next"] = "gate" },
        ["gate"] = new() { ["approve"] = "implement", ["revise"] = "plan" },
        ["implement"] = new() { ["next"] = "review" },
        ["review"] = new() { ["pass"] = "end", ["rework"] = "implement" }, ["end"] = new()
    };
    public string[] Errors(IEnumerable<string> profiles)
    {
        var errors = new List<string>();
        if (Version != 1 || MaxRework < 0) errors.Add("Formatversion 1 und ein nichtnegatives Rundenlimit erforderlich.");
        if (Nodes == null || Edges == null || Edges.Any(e => e == null || e.Port == null) || Nodes.Any(n => n == null || n.Kind == null || string.IsNullOrWhiteSpace(n.Id)) ||
            Nodes.DistinctBy(n => n.Id).Count() != Nodes.Length) return ["Ungültige oder doppelte Block-ID."];
        if (Nodes.Count(n => n.Kind == "start") != 1) errors.Add("Genau ein Startblock erforderlich.");
        foreach (var n in Nodes)
        {
            if (!Routes.TryGetValue(n.Kind, out var ports)) { errors.Add($"Unbekannter Block {n.Id}"); continue; }
            if (n.Kind is "plan" or "implement" or "review" && !profiles.Contains(n.Profile))
                errors.Add($"{n.Id}: Profil '{n.Profile}' fehlt.");
            if (!string.IsNullOrWhiteSpace(n.Model) && !string.IsNullOrWhiteSpace(n.Tier))
                errors.Add($"{n.Id}: Modell oder Tier wählen.");
            foreach (var port in ports.Keys)
                if (Edges.Count(e => e.From == n.Id && e.Port == port) != 1) errors.Add($"{n.Id}.{port}: genau eine Kante erforderlich.");
        }
        foreach (var e in Edges)
        {
            var n = Nodes.FirstOrDefault(n => n.Id == e.From);
            if (n == null || !Routes.TryGetValue(n.Kind, out var ports) || !ports.TryGetValue(e.Port, out var target) ||
                !Nodes.Any(n => n.Id == e.To && n.Kind == target)) errors.Add($"Ungültige Kante {e.From}.{e.Port} → {e.To}");
        }
        var reachable = Nodes.Where(n => n.Kind == "start").Select(n => n.Id).ToHashSet();
        while (true)
        {
            int before = reachable.Count;
            reachable.UnionWith(Edges.Where(e => reachable.Contains(e.From)).Select(e => e.To).ToArray());
            if (before == reachable.Count) break;
        }
        errors.AddRange(Nodes.Where(n => !reachable.Contains(n.Id)).Select(n => $"Unerreichbarer Block {n.Id}"));
        return errors.ToArray();
    }
}

public record Profile(string Id, string Briefing, string Memory);
public record Created(string Session, string? Worktree);
public record Plan(string Goal, string[] Criteria, string ImplementProfile, string ReviewProfile);
public record Finding(string Criterion, string Detail);
public record Entry(string Node, string? Port, string Attempt, string? Session, string Detail, string? Turn, string? Worktree);
public record Observation(string Status, string? Answer, string? Error, string? RunId = null);
public interface IFactoryHost
{
    Task<Created> Create(Node node, string title, string? worktree);
    Task<Created[]> Candidates(Node node, string title, string? worktree);
    Task CheckActor(Node node, Created actor);
    Task<string?> Send(string session, string prompt);
    Task<Observation> Observe(string session,string attempt,string? runId);
}

public class Run
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public required string Project { get; init; }
    public string? Space { get; set; }
    public required Graph Graph { get; init; }
    public required string Task { get; init; }
    public required Profile[] Profiles { get; init; }
    public required string Node { get; set; }
    public int Revision { get; set; }
    public string Status { get; set; } = "active";
    public string Phase { get; set; } = "ready";
    public string Attempt { get; set; } = "";
    public string? Turn { get; set; }
    public string? Feedback { get; set; }
    public string? Reason { get; set; }
    public string? Worktree { get; set; }
    public int Round { get; set; }
    public int ApprovedRevision { get; set; }
    public int AllowedExtra { get; set; }
    public Plan? Plan { get; set; }
    public Finding[] Findings { get; set; } = [];
    public Created[] Candidates { get; set; } = [];
    public List<Entry> History { get; set; } = [];
    public Dictionary<string,Created> Sessions { get; set; } = new();
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    [System.Text.Json.Serialization.JsonIgnore]
    public Node Block => Graph.Nodes.Single(n => n.Id == Node);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Title => $"Factory {Id} {Attempt}";
    [System.Text.Json.Serialization.JsonIgnore]
    public string RoleKey => Block.Kind == "implement" ? "implement" : Node;
    [System.Text.Json.Serialization.JsonIgnore]
    public Created? Actor => Sessions.GetValueOrDefault(RoleKey);
    [System.Text.Json.Serialization.JsonIgnore]
    public Node Cast => Block with { Profile = Block.Kind switch
        { "implement" => Plan!.ImplementProfile, "review" => Plan!.ReviewProfile, _ => Block.Profile } };
    public void Log(string detail, string? port = null) => History.Add(new(Node, port, Attempt, Actor?.Session, detail, Turn, Actor?.Worktree));
    public void Follow(string port, string detail)
    {
        Log(detail, port);
        Node = Graph.Edges.Single(e => e.From == Node && e.Port == port).To;
        Attempt = Guid.NewGuid().ToString("N");
        Turn = null;
        Phase = "ready";
        Status = Block.Kind switch { "end" => "done", "gate" => "approval", _ => "active" };
    }
}
