using System.Text.Json;

public static class PoolRuntime
{
    public static void ValidatePackages(WorkPackage[] packages, Node pool)
    {
        if (packages == null) throw FactoryLanguage.InvalidData("Arbeitspakete fehlen.", "Work packages are missing.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var members = (pool.Members ?? []).Select(m => m.Profile).ToHashSet(StringComparer.Ordinal);
        foreach (var p in packages)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id))
                throw FactoryLanguage.InvalidData("Fehlende oder doppelte Paket-ID.", "Missing or duplicate package ID.");
            if (string.IsNullOrWhiteSpace(p.Task) || string.IsNullOrWhiteSpace(p.Expected))
                throw FactoryLanguage.InvalidData($"{p.Id}: Auftrag und erwartetes Ergebnis erforderlich.", $"{p.Id}: provide a task and an expected result.");
            if (p.Profile == null)
            {
                if (!pool.AllowTemporary || string.IsNullOrWhiteSpace(p.Specialty))
                    throw FactoryLanguage.InvalidData($"{p.Id}: Temporäres Fachgebiet fehlt oder ist nicht erlaubt.", $"{p.Id}: the temporary specialty is missing or is not allowed.");
            }
            else if (!members.Contains(p.Profile))
                throw FactoryLanguage.InvalidData($"{p.Id}: Profil '{p.Profile}' gehört nicht zum Pool.", $"{p.Id}: profile '{p.Profile}' does not belong to the pool.");
            if (p.DependsOn == null || p.DependsOn.Any(string.IsNullOrWhiteSpace) ||
                p.DependsOn.Distinct(StringComparer.Ordinal).Count() != p.DependsOn.Length)
                throw FactoryLanguage.InvalidData($"{p.Id}: Ungültige Abhängigkeiten.", $"{p.Id}: invalid dependencies.");
        }

        // Topological validation also catches a cycle in a disconnected component.
        var remaining = packages.ToDictionary(p => p.Id, p => p.DependsOn.Length);
        var children = packages.SelectMany(p => p.DependsOn.Select(parent => (parent, p.Id))).ToLookup(e => e.parent, e => e.Id);
        if (children.Any(group => !ids.Contains(group.Key)))
            throw FactoryLanguage.InvalidData("Abhängigkeit verweist auf ein unbekanntes Paket.", "A dependency references an unknown package.");
        var ready = new Queue<string>(packages.Where(p => remaining[p.Id] == 0).Select(p => p.Id));
        int visited = 0;
        while (ready.TryDequeue(out var id))
        {
            visited++;
            foreach (var child in children[id])
                if (--remaining[child] == 0) ready.Enqueue(child);
        }
        if (visited != packages.Length) throw FactoryLanguage.InvalidData("Zyklus in den Paketabhängigkeiten.", "Cycle in package dependencies.");
    }

    private static bool NeedsReview(Node pool, WorkPackage p) => pool.ReviewMode switch
    {
        null => pool.ReviewProfile != null,
        "off" => false,
        "all" => true,
        "adaptive" => p.Writes || p.NeedsReview,
        _ => throw new InvalidDataException(FactoryLanguage.Text("Unbekannte Review-Richtlinie.", "Unknown review policy."))
    };

    private static void Start(PoolResult item, string role)
    {
        item.Status = role;
        item.Reason = null;
        item.Attempts.Add(new PoolAttempt { Role = role, Session = Actor(item,role)?.Session });
    }

    private static Created? Actor(PoolResult item, string role) => role == "worker" ? item.Worker : item.Reviewer;

    public static void Resume(Run r)
    {
        var item = r.Pool?.Items.FirstOrDefault(i => i.Status == r.Status && i.Status is "failed" or "invalid" or "blocked" or "limit")
            ?? throw new InvalidOperationException(FactoryLanguage.Text("Kein Paket zur Wiederaufnahme.", "No package to resume."));
        string role = item.Attempts[^1].Role;
        if (item.Status == "limit")
        {
            item.AllowedExtra++;
            item.Rework++;
            role = "worker";
        }
        item.Retries++;
        Start(item,role);
        SetRunStatus(r);
        r.Log(new FactoryMessage($"Paket {item.Package.Id} wird erneut bearbeitet.", $"Retrying package {item.Package.Id}."));
    }

    public static async Task Tick(Store store, IFactoryHost host, Run r)
    {
        if (r.Status is not ("active" or "uncertain")) return;
        if (r.Pool == null)
        {
            var packages = r.Packages ?? throw FactoryLanguage.InvalidData("Der Pool benötigt die Pakete der Aufgabenanalyse.", "The pool requires work packages from the analysis step.");
            ValidatePackages(packages,r.Block);
            r.Pool = new(packages.Select(p => new PoolResult { Node = r.Node, Package = p }).ToList());
            r.Packages = null;
            r.Phase = "pool";
            store.Write(r);
        }

        // A completion command runs inside a still-live turn. Keep the checkout
        // and downstream edge closed until that session has actually finished.
        foreach (var session in r.Pool.FinishingSessions.ToArray())
        {
            if (await host.IsWorking(session)) return;
            r.Pool.FinishingSessions.Remove(session);
            store.Write(r);
        }

        // Advance active jobs before admitting more. A writer holds its exclusive
        // slot across both its review and any rework, until the package completes.
        var items = r.Pool.Items;
        foreach (var item in items.Where(i => i.Status is "worker" or "reviewer").OrderByDescending(i => i.Reason != null).ToArray())
        {
            await Advance(store,host,r,item);
            if (r.Status != "active") return;
        }
        var done = items.Where(i => i.Status == "done").Select(i => i.Package.Id).ToHashSet();
        if (done.Count == items.Count)
        {
            r.PoolResults.AddRange(items);
            r.Pool = null;
            r.Reason = null;
            r.Follow("next",new FactoryMessage($"{done.Count} Arbeitspakete abgeschlossen.", $"Completed {done.Count} work packages."));
            store.Write(r);
            return;
        }
        if (items.Any(i => i.Package.Writes && i.Status is "worker" or "reviewer")) return;
        foreach (var item in items.Where(i => i.Status == "queued" && i.Package.DependsOn.All(done.Contains)))
        {
            if (item.Package.Writes && items.Any(i => i.Status is "worker" or "reviewer")) continue;
            Start(item,"worker");
            await Advance(store,host,r,item);
            if (r.Status != "active" || item.Package.Writes) return;
        }
    }

    private static async Task Advance(Store store, IFactoryHost host, Run r, PoolResult item)
    {
        var attempt = item.Attempts[^1];
        var role = attempt.Role;
        bool worker = role == "worker";
        var profile = worker ? item.Package.Profile ?? "default" : r.Block.ReviewProfile;
        var node = r.Cast with { Kind = worker ? "pool-worker" : "pool-reviewer", Profile = profile };
        string title = r.SessionTitle(attempt.Id,$"{item.Package.Id} · {attempt.Role}");
        var actor = Actor(item,role);

        try
        {
            if (actor == null)
            {
                if (attempt.Phase == "creating")
                {
                    var found = await host.Candidates(node,title,r.Worktree);
                    if (found.Length != 1) throw FactoryLanguage.InvalidData($"{found.Length} passende Sessions gefunden.", $"Found {found.Length} matching sessions.");
                    actor = found[0];
                }
                else
                {
                    attempt.Phase = "creating";
                    store.Write(r);
                    actor = await host.Create(node,title,r.Worktree,r.Changes?.HeadCommit ?? r.TargetCommit);
                }
                if (string.IsNullOrWhiteSpace(actor.Session) || string.IsNullOrWhiteSpace(actor.Worktree) ||
                    r.Worktree != null && r.Worktree != actor.Worktree ||
                    r.Pool!.Items.Concat(r.PoolResults).Any(i => i.Worker?.Session == actor.Session || i.Reviewer?.Session == actor.Session) ||
                    r.Sessions.Values.Any(a => a.Session == actor.Session))
                    throw FactoryLanguage.InvalidData("Session oder Worktree passt nicht zum Poolauftrag.", "The session or worktree does not match the pool task.");
                if (worker) item.Worker = actor;
                else item.Reviewer = actor;
                r.Worktree ??= actor.Worktree;
                attempt.Session = actor.Session;
                attempt.Phase = "ready";
                item.Reason = null;
                SetRunStatus(r);
                store.Write(r);
            }
            if (attempt.Phase == "ready")
            {
                await host.CheckActor(node,actor);
                var prompt = Prompt(r,item,attempt,node);
                attempt.Phase = "sending";
                attempt.DispatchStarted = true;
                store.Write(r);
                attempt.Turn = await host.Send(actor.Session,prompt);
                attempt.Phase = "waiting";
            }
            else
            {
                var report = await host.Observe(actor.Session,attempt.Id,attempt.Turn,decision:true);
                if (attempt.Turn != null && report.RunId != null && attempt.Turn != report.RunId)
                    throw FactoryLanguage.InvalidData("Bericht gehört zu einem anderen Turn.", "The report belongs to another turn.");
                if (report.Status == "running")
                {
                    if (r.Status == "active" && (attempt.Turn != null || report.RunId == null)) return;
                    attempt.Turn ??= report.RunId;
                    if (attempt.Turn != null) attempt.Phase = "waiting";
                }
                else if (report.Status == "failed" && (attempt.Phase == "waiting" || report.RunId != null))
                {
                    attempt.Turn ??= report.RunId;
                    var message=report.Error == null ? new FactoryMessage("Turn fehlgeschlagen.", "Turn failed.") : report.ErrorMessage;
                    Stop(r,item,attempt,"failed",report.Error ?? message!.In(r.Locale),message);
                }
                else if (report.Status == "completed" && report.Answer != null)
                {
                    attempt.Turn ??= report.RunId;
                    try { Apply(r,item,attempt,report.Answer,fromCommand:false); }
                    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException)
                    {
                        if (ex is JsonException && AgentResult.PlainReply(report.Answer) != null &&
                            await AgentResult.VerifiedReply(host,attempt.Session!,attempt.Id,attempt.Turn) is string reply)
                        {
                            var message=new FactoryMessage("Antwort aus der Session: "+reply,"Session reply: "+reply);
                            Stop(r,item,attempt,"invalid",message.In(r.Locale),message);
                        }
                        else Stop(r,item,attempt,"invalid",ex.Message,FactoryLanguage.MessageOf(ex));
                    }
                }
                else
                {
                    var message=report.Error == null ? new FactoryMessage("Ausführung ist nicht nachweisbar.", "Cannot verify execution.") : report.ErrorMessage;
                    item.Reason=report.Error ?? message!.In(r.Locale);
                    item.ReasonMessage=message;
                    SetRunStatus(r);
                    store.Write(r);
                    return;
                }
            }
            if (item.Status is "worker" or "reviewer" or "done")
                item.Reason = null;
        }
        catch (Exception ex) when (ex is not RevisionConflict and not OperationCanceledException)
        {
            if (attempt.Phase == "ready" || ex is ModelSelectionException)
                Stop(r,item,attempt,"failed",ex.Message,FactoryLanguage.MessageOf(ex));
            else
            {
                item.Reason = ex.Message;
                item.ReasonMessage = FactoryLanguage.MessageOf(ex);
            }
        }
        SetRunStatus(r);
        store.Write(r);
    }

    private static void Stop(Run r, PoolResult item, PoolAttempt attempt, string status, string reason, FactoryMessage? message=null)
    {
        attempt.Phase = item.Status = status;
        item.Reason = attempt.Summary = reason;
        item.ReasonMessage = attempt.SummaryMessage = message;
        if (message != null) r.Log(PackageReason(item,message));
        else r.Log($"{item.Package.Id}: {reason}");
    }

    private static FactoryMessage PackageReason(PoolResult item,FactoryMessage message) =>
        new($"{item.Package.Id}: {message.De}", $"{item.Package.Id}: {message.En}");

    private static void SetRunStatus(Run r)
    {
        var items = r.Pool!.Items;
        var hold = items.FirstOrDefault(i => i.Status is "blocked" or "invalid" or "failed" or "limit")
            ?? items.FirstOrDefault(i => i.Reason != null && i.Status is "worker" or "reviewer");
        r.Status = hold?.Status switch
        {
            null => "active",
            "worker" or "reviewer" => "uncertain",
            _ => hold.Status
        };
        if (hold?.ReasonMessage is {} message) r.SetReason(PackageReason(hold,message));
        else r.Reason = hold == null ? null : $"{hold.Package.Id}: {hold.Reason}";
    }

    public static bool FromSession(Run r, string session, string attempt, string? blockReason, string? answer)
    {
        if (r.Block.Kind != "pool" || r.Pool == null || string.IsNullOrWhiteSpace(session) ||
            string.IsNullOrWhiteSpace(attempt) || (blockReason == null) == (answer == null))
            throw FactoryLanguage.InvalidOperation("Kein aktiver Poolauftrag für diese Aktion.", "No active pool task for this action.");
        var item = r.Pool.Items.SingleOrDefault(i => i.Node == r.Node && i.Attempts.LastOrDefault()?.Id == attempt);
        var current = item?.Attempts[^1];
        if (current == null || item == null || (item.Status != current.Role && item.Status is not ("blocked" or "failed" or "invalid")) ||
            (current.Phase is not ("sending" or "waiting" or "blocked") && !(current.DispatchStarted && current.Phase is "failed" or "invalid")) ||
            current.Session != session || Actor(item,current.Role)?.Session != session)
            throw FactoryLanguage.InvalidOperation("Kein aktueller Paketversuch dieser Session.", "No current package attempt for this session.");
        if (blockReason != null)
        {
            if (string.IsNullOrWhiteSpace(blockReason)) throw FactoryLanguage.InvalidData("Hindernis angeben.", "Describe the blocker.");
            if (item.Status == "blocked" && item.Reason == blockReason) return true;
            Stop(r,item,current,"blocked",blockReason);
        }
        else
        {
            Apply(r,item,current,answer!,fromCommand:true);
            r.Pool.FinishingSessions.Add(session);
            if (item.Status is "done" or "worker" or "reviewer") item.Reason = null;
        }
        SetRunStatus(r);
        return false;
    }

    private static void Apply(Run r, PoolResult item, PoolAttempt attempt, string answer, bool fromCommand)
    {
        using var doc = AgentResult.Parse(answer);
        var body = doc.RootElement;
        if (body.GetProperty("attempt").GetString() != attempt.Id)
            throw FactoryLanguage.InvalidData("Ergebnis gehört zu einem anderen Paketversuch.", "The result belongs to another package attempt.");
        var summary = body.GetProperty("summary").GetString();
        if (string.IsNullOrWhiteSpace(summary)) throw FactoryLanguage.InvalidData("Ergebnistext fehlt.", "Result text is missing.");
        if (body.TryGetProperty("blocked",out var blocked) && blocked.GetBoolean())
        {
            if (fromCommand) throw FactoryLanguage.InvalidData("Für ein Hindernis factory block verwenden.", "Use factory block to report a blocker.");
            Stop(r,item,attempt,"blocked",summary);
            return;
        }
        if (attempt.Role == "worker")
        {
            bool review = NeedsReview(r.Block,item.Package);
            var facts=CompletionReport.Facts(body);
            if(facts.Count>0) attempt.ReportFacts=facts;
            item.Summary = summary;
            if (review) Start(item,"reviewer");
            else item.Status = "done";
        }
        else
        {
            string? verdict = body.GetProperty("verdict").GetString();
            if (verdict is not ("pass" or "rework")) throw FactoryLanguage.InvalidData("Review erwartet pass oder rework.", "Review expects pass or rework.");
            attempt.Verdict = verdict;
            if (verdict == "pass") item.Status = "done";
            else
            {
                if (item.Rework >= r.Graph.MaxRework + item.AllowedExtra)
                {
                    Stop(r,item,attempt,"limit",summary);
                    return;
                }
                item.Rework++;
                Start(item,"worker");
            }
        }
        attempt.Phase = "completed";
        attempt.Summary = summary;
        attempt.SummaryMessage = null;
    }

    private static string Prompt(Run r, PoolResult item, PoolAttempt attempt, Node node)
    {
        var package = item.Package;
        var profile = r.Profiles.SingleOrDefault(p => p.Id == node.Profile);
        var member = r.Block.Members?.SingleOrDefault(m => m.Profile == node.Profile);
        var deps = r.Pool!.Items.Where(i => package.DependsOn.Contains(i.Package.Id))
            .Select(i => new { i.Package.Id, i.Package.Expected, i.Summary });
        var job = new { workflowTask = r.Task, workflowContext = r.Graph.Context, instructions = r.Block.Instructions,
            r.AnalysisSummary, r.Issue, r.WorkItem, r.Plan, r.Feedback, r.TargetBranch, r.TargetCommit, package, dependencies = deps,
            briefing = profile?.Briefing, memory = profile?.Memory, memberBriefing = member?.Briefing,
            previousAttempts = item.Attempts.Where(a => a.Id != attempt.Id).Select(a => new { a.Role, a.Phase, a.Summary, a.Verdict }) };
        if (r.Locale == "en")
        {
            string assignment = attempt.Role == "reviewer"
                ? "Review the package in the shared worktree without editing files. Return verdict (pass or rework) and specific evidence or rework instructions in summary."
                : "Work only on the assigned package. Provide evidence of completion in summary. " + CompletionReport.Instructions(true) + " " +
                    (package.Writes ? "Leave all changes in the shared worktree." : "Leave all worktree files untouched.");
            return $"Factory attempt {attempt.Id}\n{assignment}\nDo not start additional sessions. " +
                $"Respond only with a JSON object containing attempt = {attempt.Id} and the requested fields. " +
                $"If blocked, use alta factory block --attempt {attempt.Id} --reason \"<blocker>\". " +
                $"Resolve the issue in this session, then send the JSON result with alta factory complete --attempt {attempt.Id} --stdin. " +
                "You can also report the blocker in JSON using blocked = true and summary.\n" + JsonSerializer.Serialize(job,Run.Json);
        }
        string task = attempt.Role == "reviewer"
            ? "Prüfe das Paket am aktuellen Stand des gemeinsamen Worktrees. Verändere keine Dateien. Gib verdict (pass oder rework) sowie konkrete Belege oder Nacharbeitsaufträge in summary an."
            : "Bearbeite nur das zugewiesene Paket. Gib den Arbeitsnachweis in summary an. " + CompletionReport.Instructions(false) + " " +
                (package.Writes ? "Belasse alle Änderungen im gemeinsamen Worktree." : "Verändere keine Dateien im Worktree.");
        return $"Factory attempt {attempt.Id}\n{task}\nStarte keine weiteren Sessions. " +
            $"Antworte ausschließlich mit einem JSON-Objekt mit attempt = {attempt.Id} und den verlangten Feldern. " +
            $"Bei einem Hindernis nutze alta factory block --attempt {attempt.Id} --reason \"<Hindernis>\". " +
            $"Besprich die Klärung in dieser Session. Übermittle danach das JSON-Ergebnis mit alta factory complete --attempt {attempt.Id} --stdin. " +
            "Ohne Befehl kannst du das Hindernis im JSON mit blocked = true und summary melden.\n" + JsonSerializer.Serialize(job,Run.Json);
    }
}
