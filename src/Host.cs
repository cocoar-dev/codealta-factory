using CodeAlta.Plugins.Abstractions;
using System.Text.Json;
using System.Text.RegularExpressions;

public sealed class ModelSelectionException(string message) : IOException(message);

public sealed class FactoryHost(IPluginAltaService alta, string project, CancellationToken token, string? space = null) : IFactoryHost
{
    private string? directory;
    public string? DefaultBranch { get; private set; }
    private static string? Field(JsonElement obj,string key) =>
        obj.TryGetProperty(key,out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private async Task<JsonElement[]> Call(string[] args, string type, string? input = null, bool lastTurn = false)
    {
        var result = await alta.InvokeAsync(args,input,new PluginAltaInvocationOptions {
            SourceProjectId = project, WorkingDirectory = directory, MaxOutputBytes = 1024*1024,
            Timeout = TimeSpan.FromSeconds(45), MaxOutputRecords = 2048 },token);
        var rows = result.TranscriptJsonl.Split('\n',StringSplitOptions.RemoveEmptyEntries)
            .Select(s => JsonSerializer.Deserialize<JsonElement>(s)).ToArray();
        if (result.ExitCode != 0 || result.Truncated || rows.Any(r => !(lastTurn && Field(r,"type") == "alta.session.turns.summary") && r.TryGetProperty("truncated",out var v) && v.ValueKind == JsonValueKind.True))
        {
            var diagnostic = rows.FirstOrDefault(r => Field(r,"type") == "alta.error");
            if (diagnostic.ValueKind == JsonValueKind.Object)
            {
                string? code = Field(diagnostic,"code");
                string message = $"{code}: {Field(diagnostic,"message")}";
                if (args is ["session","create",..] && code is ("model.notFound" or "provider.notFound" or "usage.noTier" or "tier.unavailable" or "usage.unsupportedReasoning" or "usage.invalidModelRef"))
                    throw new FactoryMessage("Sessionstart wegen der Modellauswahl abgelehnt. " + message,
                        "Session creation was refused because of the model selection. " + message).AsException(m=>new ModelSelectionException(m));
                throw new IOException(message);
            }
            if (result.Error != null) throw new IOException(result.Error);
            throw new FactoryMessage($"{args[0]} {args[1]}: Fehler oder unvollständige Antwort.",
                $"{args[0]} {args[1]}: command failed or returned an incomplete response.").AsException(m=>new IOException(m));
        }
        return rows.Where(r => Field(r,"type") == type).ToArray();
    }
    public async Task<string> DirectoryPath()
    {
        var row = (await Call(["project","show",project],"alta.project.detail")).Single();
        if (Field(row,"projectId") != project) throw FactoryLanguage.InvalidData("Projekt-ID stimmt nicht überein.", "Project ID mismatch.");
        DefaultBranch = Field(row,"defaultBranch");
        return directory = Path.GetFullPath(row.GetProperty("projectPath").GetString()!);
    }
    private ProjectWorkItem ParseWorkItem(JsonElement row)
    {
        if (Field(row,"projectId") != project || Field(row,"id") is not {Length:>0} id ||
            Field(row,"shortId") is not {Length:>0} shortId || Field(row,"title") is not {Length:>0} title)
            throw FactoryLanguage.InvalidData("Unpassendes CodeAlta-Workitem.", "Mismatched CodeAlta work item.");
        return new(id,shortId,title,Field(row,"summary"),Field(row,"markdown"));
    }
    public async Task<ProjectWorkItem[]> WorkItems() =>
        (await Call(["task","list","--project",project],"alta.task")).Select(ParseWorkItem).ToArray();

    public async Task<ProjectWorkItem> ReadWorkItem(string id)
    {
        if (!Regex.IsMatch(id,@"\A[a-zA-Z0-9][a-zA-Z0-9-]*\z"))
            throw FactoryLanguage.InvalidData("Ungültige Workitem-ID.", "Invalid work item ID.");
        var item=ParseWorkItem((await Call(["task","show",id,"--project",project],"alta.task")).Single());
        if (item.Id!=id && item.ShortId!=id)
            throw FactoryLanguage.InvalidData("Workitem-ID stimmt nicht überein.", "Work item ID mismatch.");
        return item;
    }

    public async Task<GithubIssue> ReadIssue(int number,string expectedUrl)
    {
        var row = (await Call(["issue","show",number.ToString(System.Globalization.CultureInfo.InvariantCulture),"--project",project,
            "--tracker","github","--kind","issue"],"alta.issue")).Single();
        if (Field(row,"tracker") != "github" || Field(row,"kind") != "issue" ||
            Field(row,"id") != number.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            !string.Equals(Field(row,"url"),expectedUrl,StringComparison.OrdinalIgnoreCase))
            throw FactoryLanguage.InvalidData("Das gelesene Issue gehört nicht zum erwarteten GitHub-Repository.", "The issue does not belong to the expected GitHub repository.");
        return new(number,expectedUrl,row.GetProperty("title").GetString()!,Field(row,"description"),Field(row,"state"),
            row.TryGetProperty("labels",out var labels) ? labels.Deserialize<string[]>() ?? [] : [],
            row.TryGetProperty("comments",out var comments) ? comments.Deserialize<JsonElement[]>() ?? [] : []);
    }

    public async Task CheckStartCaller(string session)
    {
        var row = (await Call(["session","status",session],"alta.session.status")).Single();
        if (Field(row,"projectId") != project || Field(row,"sessionId") != session || Field(row,"spaceId") != space)
            throw FactoryLanguage.InvalidOperation("Der Start muss aus einer Session dieses Projekts und Spaces kommen.", "Start the run from a session in this project and space.");
        if (row.TryGetProperty("options",out var options) && options.ValueKind == JsonValueKind.Object &&
            options.TryGetProperty("subSessions",out var sub) && sub.ValueKind == JsonValueKind.False)
            throw FactoryLanguage.InvalidOperation("Diese Session darf keine weiteren Sessions starten.", "This session cannot start additional sessions.");
    }

    public sealed record CatalogModel(string Model,string[] Efforts,string? Name);

    public async Task<CatalogModel[]> ModelCatalog()
    {
        var rows = await Call(["model","list","--detailed"],"alta.model.item");
        return rows.Select(row => new CatalogModel(
            row.GetProperty("providerKey").GetString() + ":" + row.GetProperty("modelId").GetString(),
            row.TryGetProperty("supportedReasoningEfforts",out var efforts) && efforts.ValueKind == JsonValueKind.Array
                ? efforts.EnumerateArray().Select(e => e.GetString()!).ToArray() : [],
            Field(row,"displayName")
        )).DistinctBy(entry => entry.Model).OrderBy(entry => entry.Model,StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<Profile[]> Profiles(bool full)
    {
        var args = new List<string> { "prompt","list","--project",project };
        if (full) args.Add("--verbose");
        var rows = await Call(args.ToArray(),"alta.prompt");
        return rows.Where(r => !r.TryGetProperty("shadowed",out var shadow) || shadow.ValueKind != JsonValueKind.True)
            .Select(r => {
                var id = r.GetProperty("id").GetString()!;
                var path = Path.Combine(directory!, ".alta","factory","memory",id+".md");
                var memory = full && Regex.IsMatch(id,@"\A[a-zA-Z0-9_.-]+\z") && File.Exists(path) ? File.ReadAllText(path) : "";
                return new Profile(id,Field(r,"content") ?? "",memory);
            }).DistinctBy(p => p.Id).ToArray();
    }
    private static Created Actor(JsonElement row) => new(row.GetProperty("sessionId").GetString()!,Field(row,"worktreeDirectory"));
    private bool Matches(JsonElement row,Node n,string? worktree)
    {
        if (Field(row,"projectId") != project || !row.TryGetProperty("modelSelection",out var choice) ||
            Field(choice,"promptId") != n.Profile || (space != null && Field(row,"spaceId") != space)) return false;
        if (!string.IsNullOrWhiteSpace(n.Model))
        {
            var resolved = Field(choice,"modelRef") ?? "";
            if (resolved != n.Model && !resolved.StartsWith(n.Model+"@",StringComparison.Ordinal)) return false;
        }
        if (n.TierReasoning != null && Field(choice,"reasoningEffort") != n.TierReasoning &&
            Field(choice,"modelRef")?.EndsWith("@"+n.TierReasoning,StringComparison.Ordinal) != true) return false;
        if (Field(row,"tier") is string tier && !string.IsNullOrEmpty(n.Tier) && tier != n.Tier) return false;
        var path = Field(row,"worktreeDirectory");
        return n.Kind switch { "prompt" or "pool-worker" or "implement" => !string.IsNullOrEmpty(path) && path != directory && (worktree == null || path == worktree),
            "analysis" => worktree == null || path == worktree,
            "pool-reviewer" or "review" => worktree != null && path == worktree,
            "check" => path != null && (worktree == null || path == worktree), _ => true };
    }
    public async Task<string> GateDirectory(Run run,CancellationToken cancellation) =>
        await QualityGate.ResolveDirectory(directory ?? await DirectoryPath(),run,cancellation);

    public async Task<GatewayInput> ReadChanges(string baseRef,string headRef,bool includePatch) =>
        await GatewayInput.ReadAsync(directory ?? await DirectoryPath(),baseRef,headRef,token,includePatch);

    public async Task<Created> Create(Node n,string title,string? worktree,string? baseCommit = null)
    {
        var args = new List<string> { "session","create","--project",project,"--prompt-id",n.Profile!,"--title",title };
        if (space != null) args.AddRange(["--space",space]);
        if (n.Kind is "implement" or "pool-worker" or "check" or "prompt")
        {
            if (worktree != null) args.AddRange(["--worktree-path",worktree]);
            else
            {
                args.Add("--worktree");
                if(baseCommit!=null) args.AddRange(["--base",baseCommit]);
            }
        }
        if (n.Kind is "review" or "pool-reviewer") args.AddRange(["--worktree-path",worktree!]);
        if (n.Kind=="analysis" && worktree!=null) args.AddRange(["--worktree-path",worktree]);
        if (n.Kind is "prompt" or "analysis" or "pool-worker" or "pool-reviewer") args.Add("--no-sub-sessions");
        if (!string.IsNullOrWhiteSpace(n.Model)) args.AddRange(["--model-ref",n.Model]);
        if (!string.IsNullOrWhiteSpace(n.Tier)) args.AddRange(["--tier",n.Tier]);
        if (n.TierReasoning != null) args.AddRange(["--reasoning",n.TierReasoning]);
        var row = (await Call(args.ToArray(),"alta.session.created")).Single();
        if (!Matches(row,n,worktree)) throw FactoryLanguage.InvalidData("Host lieferte anderes Projekt, Profil oder Worktree.", "The host returned a different project, profile or worktree.");
        return Actor(row);
    }
    public async Task<Created[]> Candidates(Node n,string title,string? worktree)
    {
        var rows = await Call(["session","list","--project",project,"--state","all","--limit","1000"],"alta.session.item");
        return rows.Where(r => Field(r,"title") == title && Matches(r,n,worktree)).Select(Actor).ToArray();
    }
    public async Task<string?> LegacySpace(Run run)
    {
        if (run.Sessions.Count != 0)
        {
            var id = run.Sessions.Values.First().Session;
            var row = (await Call(["session","status",id],"alta.session.status")).Single();
            if (Field(row,"sessionId") != id || Field(row,"projectId") != project)
                throw FactoryLanguage.InvalidData("Kein eindeutiger Projektbeleg.", "Cannot uniquely identify the project.");
            return Field(row,"spaceId") ?? throw FactoryLanguage.InvalidData("Session ohne Spacebeleg.", "No space recorded for this session.");
        }
        if (run.Phase == "creating")
        {
            var rows = await Call(["session","list","--project",project,"--state","all","--limit","1000"],"alta.session.item");
            var spaces = rows.Where(r => Field(r,"projectId") == project && Field(r,"title") == run.Title)
                .Select(r => Field(r,"spaceId")).Distinct().ToArray();
            if (spaces.Length > 0) return spaces.Single() ?? throw FactoryLanguage.InvalidData("Startbeleg ohne Space.", "No space on the start receipt.");
        }
        // The first package scoped runs by project. Before any evidenced session start,
        // bind the old run to the opening project canvas. Its outbox still prevents replay.
        return space;
    }
    public async Task CheckActor(Node node, Created actor)
    {
        var row = (await Call(["session","status",actor.Session],"alta.session.status")).Single();
        if (!Matches(row,node,actor.Worktree) || Field(row,"sessionId") != actor.Session ||
            Field(row,"worktreeDirectory") != actor.Worktree || row.GetProperty("isRunning").GetBoolean() ||
            row.GetProperty("queuedPromptCount").GetInt32() > 0)
            throw FactoryLanguage.InvalidData("Session belegt oder Projekt, Profil, Modell bzw. Worktree geändert.", "The session is busy or its project, profile, model or worktree has changed.");
    }
    public async Task<bool> IsWorking(string session)
    {
        var row=(await Call(["session","status",session],"alta.session.status")).Single();
        if (Field(row,"sessionId")!=session || Field(row,"projectId")!=project || space!=null && Field(row,"spaceId")!=space)
            throw FactoryLanguage.InvalidData("Sessionstatus außerhalb des laufenden Pools.", "The session status does not belong to this pool.");
        return row.GetProperty("isRunning").GetBoolean() || row.GetProperty("queuedPromptCount").GetInt32()>0 ||
            row.TryGetProperty("transitionInProgress",out var transition) && transition.ValueKind==JsonValueKind.True;
    }
    public async Task<string?> Send(string session,string prompt)
    {
        var row = (await Call(["session","send",session,"--stdin","--no-wait"],"alta.session.submitted",prompt)).Single();
        if (Field(row,"sessionId") != session) throw FactoryLanguage.InvalidData("Unerwarteter Sendebeleg.", "Unexpected send receipt.");
        return Field(row,"runId");
    }
    public async Task<Observation> Observe(string session,string attempt,string? runId,bool decision = false)
    {
        var status = (await Call(["session","status",session],"alta.session.status")).Single();
        if (Field(status,"projectId") != project || Field(status,"sessionId") != session) throw FactoryLanguage.InvalidData("Unpassende Session.", "Session mismatch.");
        bool busy = status.GetProperty("isRunning").GetBoolean() || status.GetProperty("queuedPromptCount").GetInt32() > 0;
        if (busy && runId != null) return new("running",null,null);

        // A detached handoff can succeed without returning a run ID. Bind it only
        // to our prompt's first line, never to an unrelated turn quoting the marker.
        var turn = (await Call(["session","turns",session,"--last","1"],"alta.session.turn",lastTurn:true)).SingleOrDefault();
        bool matches = turn.ValueKind == JsonValueKind.Object && Field(turn,"sessionId") == session &&
            (runId != null ? Field(turn,"runId") == runId : Field(turn,"prompt")?.StartsWith("Factory attempt "+attempt+"\n",StringComparison.Ordinal) == true);
        if (busy) return new("running",null,null,matches ? Field(turn,"runId") : null);
        if (!matches)
            return Observation.Unknown("Zuordnung prüfen: letzter Turn gehört nicht nachweislich zu diesem Auftrag.", "Check the session assignment. The last turn could not be linked to this task.");
        // 4.5.3 may still report the previous successful answer after an immediate
        // abort with zero assistant messages. The matched turn owns this decision.
        if (Field(turn,"status") is "failed" or "cancelled")
            return new("failed",null,$"Turn {Field(turn,"runId")}: {Field(turn,"status")}.",Field(turn,"runId"));
        var row = (await Call(["session","report",session,"--include","result"],"alta.session.report.item")).Single();
        if (Field(row,"sessionId") != session) throw FactoryLanguage.InvalidData("Unpassender Bericht.", "Report mismatch.");
        var state = Field(row,"status");
        var answer = row.TryGetProperty("finalAnswer",out var f) && f.ValueKind == JsonValueKind.Object ? Field(f,"text") : null;
        if (state == "completed" && Field(turn,"status") != "completed")
            return Observation.Unknown("Widersprüchliche Turn- und Berichtsstände.", "Conflicting turn and report statuses.");
        // Gateway answers (including abstentions) carry no attempt id. Bracket the
        // latest-answer query so a different turn cannot supply the decision.
        if (state == "completed" && decision)
        {
            if (f.ValueKind != JsonValueKind.Object || answer == null ||
                f.TryGetProperty("truncated",out var truncated) && truncated.ValueKind == JsonValueKind.True ||
                f.TryGetProperty("characters",out var length) && length.GetInt32() != answer.Length)
                return Observation.Unknown("Antwort wurde unvollständig übertragen.", "The answer was incomplete.");
            var latest = (await Call(["session","turns",session,"--last","1"],"alta.session.turn",lastTurn:true)).SingleOrDefault();
            if (latest.ValueKind != JsonValueKind.Object || Field(latest,"sessionId") != session || Field(latest,"runId") != Field(turn,"runId") ||
                Field(latest,"status") != "completed" || !latest.TryGetProperty("assistantMessages",out var count) || count.GetInt32() < 1)
                return Observation.Unknown("Antwort keinem abgeschlossenen Turn zugeordnet.", "The answer could not be linked to a completed turn.");
        }
        return new(state is "cancelled" or "failed" ? "failed" : state ?? "unknown",answer,Field(row,"finalError") ?? state,Field(turn,"runId"));
    }
}
