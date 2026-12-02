using System.Text.Json;

public static class PoolRuntime
{
    public static void ValidatePackages(WorkPackage[] packages, Node pool)
    {
        if (packages == null) throw new InvalidDataException("Arbeitspakete fehlen.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var members = (pool.Members ?? []).Select(m => m.Profile).ToHashSet(StringComparer.Ordinal);
        foreach (var p in packages)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id))
                throw new InvalidDataException("Fehlende oder doppelte Paket-ID.");
            if (string.IsNullOrWhiteSpace(p.Task) || string.IsNullOrWhiteSpace(p.Expected))
                throw new InvalidDataException($"{p.Id}: Auftrag und erwartetes Ergebnis erforderlich.");
            if (p.Profile == null)
            {
                if (!pool.AllowTemporary || string.IsNullOrWhiteSpace(p.Specialty))
                    throw new InvalidDataException($"{p.Id}: Temporäres Fachgebiet fehlt oder ist nicht erlaubt.");
            }
            else if (!members.Contains(p.Profile))
                throw new InvalidDataException($"{p.Id}: Profil '{p.Profile}' gehört nicht zum Pool.");
            if (p.DependsOn == null || p.DependsOn.Any(string.IsNullOrWhiteSpace) ||
                p.DependsOn.Distinct(StringComparer.Ordinal).Count() != p.DependsOn.Length)
                throw new InvalidDataException($"{p.Id}: Ungültige Abhängigkeiten.");
        }

        // Topological validation also catches a cycle in a disconnected component.
        var remaining = packages.ToDictionary(p => p.Id, p => p.DependsOn.Length);
        var children = packages.SelectMany(p => p.DependsOn.Select(parent => (parent, p.Id))).ToLookup(e => e.parent, e => e.Id);
        if (children.Any(group => !ids.Contains(group.Key)))
            throw new InvalidDataException("Abhängigkeit verweist auf ein unbekanntes Paket.");
        var ready = new Queue<string>(packages.Where(p => remaining[p.Id] == 0).Select(p => p.Id));
        int visited = 0;
        while (ready.TryDequeue(out var id))
        {
            visited++;
            foreach (var child in children[id])
                if (--remaining[child] == 0) ready.Enqueue(child);
        }
        if (visited != packages.Length) throw new InvalidDataException("Zyklus in den Paketabhängigkeiten.");
    }

    private static bool NeedsReview(Node pool, WorkPackage p) => pool.ReviewMode switch
    {
        null => pool.ReviewProfile != null,
        "off" => false,
        "all" => true,
        "adaptive" => p.Writes || p.NeedsReview,
        _ => throw new InvalidDataException("Unbekannte Review-Richtlinie.")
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
            ?? throw new InvalidOperationException("Kein Paket zur Wiederaufnahme.");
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
        r.Log($"Paket {item.Package.Id} wird erneut bearbeitet.");
    }

    public static async Task Tick(Store store, IFactoryHost host, Run r)
    {
        if (r.Status is not ("active" or "uncertain")) return;
        if (r.Pool == null)
        {
            var packages = r.Packages ?? throw new InvalidDataException("Der Pool benötigt die Pakete der Aufgabenanalyse.");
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
            r.Follow("next",$"{done.Count} Arbeitspakete abgeschlossen.");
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
        string title = $"Factory {r.Id} {attempt.Id}";
        var actor = Actor(item,role);

        try
        {
            if (actor == null)
            {
                if (attempt.Phase == "creating")
                {
                    var found = await host.Candidates(node,title,r.Worktree);
                    if (found.Length != 1) throw new InvalidDataException($"{found.Length} passende Sessions gefunden.");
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
                    throw new InvalidDataException("Session oder Worktree passt nicht zum Poolauftrag.");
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
                    throw new InvalidDataException("Bericht gehört zu einem anderen Turn.");
                if (report.Status == "running")
                {
                    if (r.Status == "active" && (attempt.Turn != null || report.RunId == null)) return;
                    attempt.Turn ??= report.RunId;
                    if (attempt.Turn != null) attempt.Phase = "waiting";
                }
                else if (report.Status == "failed" && (attempt.Phase == "waiting" || report.RunId != null))
                {
                    attempt.Turn ??= report.RunId;
                    Stop(r,item,attempt,"failed",report.Error ?? "Turn fehlgeschlagen.");
                }
                else if (report.Status == "completed" && report.Answer != null)
                {
                    attempt.Turn ??= report.RunId;
                    try { Apply(r,item,attempt,report.Answer,fromCommand:false); }
                    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException)
                    {
                        Stop(r,item,attempt,"invalid",ex.Message);
                    }
                }
                else throw new IOException(report.Error ?? "Ausführung ist nicht nachweisbar.");
            }
            if (item.Status is "worker" or "reviewer" or "done")
                item.Reason = null;
        }
        catch (Exception ex) when (ex is not RevisionConflict and not OperationCanceledException)
        {
            if (attempt.Phase == "ready" || ex is ModelSelectionException)
                Stop(r,item,attempt,"failed",ex.Message);
            else
            {
                item.Reason = ex.Message;
            }
        }
        SetRunStatus(r);
        store.Write(r);
    }

    private static void Stop(Run r, PoolResult item, PoolAttempt attempt, string status, string reason)
    {
        attempt.Phase = item.Status = status;
        item.Reason = attempt.Summary = reason;
        r.Log($"{item.Package.Id}: {reason}");
    }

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
        r.Reason = hold == null ? null : $"{hold.Package.Id}: {hold.Reason}";
    }

    public static bool FromSession(Run r, string session, string attempt, string? blockReason, string? answer)
    {
        if (r.Block.Kind != "pool" || r.Pool == null || string.IsNullOrWhiteSpace(session) ||
            string.IsNullOrWhiteSpace(attempt) || (blockReason == null) == (answer == null))
            throw new InvalidOperationException("Kein aktiver Poolauftrag für diese Aktion.");
        var item = r.Pool.Items.SingleOrDefault(i => i.Node == r.Node && i.Attempts.LastOrDefault()?.Id == attempt);
        var current = item?.Attempts[^1];
        if (current == null || item == null || (item.Status != current.Role && item.Status is not ("blocked" or "failed" or "invalid")) ||
            (current.Phase is not ("sending" or "waiting" or "blocked") && !(current.DispatchStarted && current.Phase is "failed" or "invalid")) ||
            current.Session != session || Actor(item,current.Role)?.Session != session)
            throw new InvalidOperationException("Kein aktueller Paketversuch dieser Session.");
        if (blockReason != null)
        {
            if (string.IsNullOrWhiteSpace(blockReason)) throw new InvalidDataException("Hindernis angeben.");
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
            throw new InvalidDataException("Ergebnis gehört zu einem anderen Paketversuch.");
        var summary = body.GetProperty("summary").GetString();
        if (string.IsNullOrWhiteSpace(summary)) throw new InvalidDataException("Ergebnistext fehlt.");
        if (body.TryGetProperty("blocked",out var blocked) && blocked.GetBoolean())
        {
            if (fromCommand) throw new InvalidDataException("Für ein Hindernis factory block verwenden.");
            Stop(r,item,attempt,"blocked",summary);
            return;
        }
        if (attempt.Role == "worker")
        {
            bool review = NeedsReview(r.Block,item.Package);
            item.Summary = summary;
            if (review) Start(item,"reviewer");
            else item.Status = "done";
        }
        else
        {
            string? verdict = body.GetProperty("verdict").GetString();
            if (verdict is not ("pass" or "rework")) throw new InvalidDataException("Review erwartet pass oder rework.");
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
    }

    private static string Prompt(Run r, PoolResult item, PoolAttempt attempt, Node node)
    {
        var package = item.Package;
        var profile = r.Profiles.SingleOrDefault(p => p.Id == node.Profile);
        var member = r.Block.Members?.SingleOrDefault(m => m.Profile == node.Profile);
        var deps = r.Pool!.Items.Where(i => package.DependsOn.Contains(i.Package.Id))
            .Select(i => new { i.Package.Id, i.Package.Expected, i.Summary });
        var job = new { workflowTask = r.Task, workflowContext = r.Graph.Context, instructions = r.Block.Instructions,
            r.AnalysisSummary, r.Issue, r.Plan, r.Feedback, r.TargetBranch, r.TargetCommit, package, dependencies = deps,
            briefing = profile?.Briefing, memory = profile?.Memory, memberBriefing = member?.Briefing,
            previousAttempts = item.Attempts.Where(a => a.Id != attempt.Id).Select(a => new { a.Role, a.Phase, a.Summary, a.Verdict }) };
        string task = attempt.Role == "reviewer"
            ? "Prüfe das Paket am aktuellen Stand des gemeinsamen Worktrees. Verändere keine Dateien. Gib verdict (pass oder rework) sowie konkrete Belege oder Nacharbeitsaufträge in summary an."
            : "Bearbeite nur das zugewiesene Paket. Gib den Arbeitsnachweis in summary an. " +
                (package.Writes ? "Belasse alle Änderungen im gemeinsamen Worktree." : "Verändere keine Dateien im Worktree.");
        return $"Factory attempt {attempt.Id}\n{task}\nStarte keine weiteren Sessions. " +
            $"Antworte ausschließlich mit einem JSON-Objekt mit attempt = {attempt.Id} und den verlangten Feldern. " +
            $"Bei einem Hindernis nutze alta factory block --attempt {attempt.Id} --reason \"<Hindernis>\". " +
            $"Besprich die Klärung in dieser Session. Übermittle danach das JSON-Ergebnis mit alta factory complete --attempt {attempt.Id} --stdin. " +
            "Ohne Befehl kannst du das Hindernis im JSON mit blocked = true und summary melden.\n" + JsonSerializer.Serialize(job,Run.Json);
    }
}
