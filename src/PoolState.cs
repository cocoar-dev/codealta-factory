using System.Text.Json.Serialization;

public sealed record PoolMember(string Profile, string? Briefing = null);
public sealed record WorkPackage([property: JsonRequired] string Id, [property: JsonRequired] string Task,
    [property: JsonRequired] string Expected, string? Profile, [property: JsonRequired] string[] DependsOn,
    [property: JsonRequired] bool Writes = false, string? Specialty = null, bool NeedsReview = false);

public sealed record PoolState(List<PoolResult> Items)
{
    public HashSet<string> FinishingSessions { get; init; } = [];
}
public sealed class PoolResult
{
    public required string Node { get; init; }
    public required WorkPackage Package { get; init; }
    public string Status { get; set; } = "queued";
    public int Retries { get; set; }
    public int Rework { get; set; }
    public int AllowedExtra { get; set; }
    public string? Summary { get; set; }
    public string? Reason { get; set { field=value; ReasonMessage=null; } }
    [JsonPropertyOrder(1),JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public FactoryMessage? ReasonMessage { get; set; }

    internal PoolResult Display(string locale)
    {
        var copy=(PoolResult)MemberwiseClone();
        copy.Reason=ReasonMessage?.In(locale) ?? Reason;
        copy.Attempts=Attempts.Select(a=>a.Display(locale)).ToList();
        return copy;
    }
    public Created? Worker { get; set; }
    public Created? Reviewer { get; set; }
    public List<PoolAttempt> Attempts { get; set; } = [];
}

public sealed class PoolAttempt
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string Role { get; init; }
    public string Phase { get; set; } = "ready";
    public string? Session { get; set; }
    public string? Turn { get; set; }
    public bool DispatchStarted { get; set; }
    public string? Summary { get; set; }
    public string? Verdict { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public FactoryMessage? SummaryMessage { get; set; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string,string[]>? ReportFacts { get; set; }
    internal PoolAttempt Display(string locale)
    {
        if (SummaryMessage == null && ReportFacts == null) return this;
        var copy=(PoolAttempt)MemberwiseClone();
        copy.Summary=SummaryMessage?.In(locale) ?? Summary;
        copy.ReportFacts=null;
        copy.SummaryMessage=null;
        return copy;
    }
}
