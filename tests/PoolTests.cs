using System.Text.Json;

internal static class PoolTests
{
    private static readonly Node Pool = new("pool","pool",0,0, Members: [
        new("spec","pool briefing"),new("unused")], AllowTemporary: true, ReviewProfile: "review", ReviewMode: "adaptive");
    private static WorkPackage Job(string id, params string[] parents) => new(id,"task "+id,"expected "+id,"spec",parents);
    private static void Check(bool success, string detail)
    {
        if (!success) throw new Exception("Pool: "+detail);
    }

    private sealed record Dispatch(string Package, string Role, string Attempt, string Session, string Turn, string Prompt);
    private sealed class Fixture : IFactoryHost, IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(),"factory-pool-"+Guid.NewGuid());
        private readonly string id;
        public readonly List<(Node Node,string Title,Created Actor)> Actors = [];
        public readonly List<Dispatch> Sent = [];
        private readonly Dictionary<string,Observation> reports = [];
        public string? Lose;
        public Action<Dispatch>? DuringSend;
        public Store Store => new(root);
        public Run Snapshot => Store.Read(id);

        public Fixture(WorkPackage[] packages, Node? pool = null, int maxRework = 0)
        {
            var run = new Run {
                Graph = new(1,maxRework,[pool ?? Pool,new("end","end",0,0)],[new("pool","next","end")],"standard","project context"),
                ModelPresets = [new("standard",1,"Standard",null,"standard","high")], Profiles = [
                    new("spec","specialist briefing","worker memory"),new("unused","",""),
                    new("review","reviewer briefing","reviewer memory"),new("default","","temporary memory")],
                Task = "parent task", Project = "project", Node = "pool", TargetCommit = "base",
                Attempt = Guid.NewGuid().ToString("N"), Packages = packages
            };
            Store.Write(run);
            id = run.Id;
        }
        public Task Tick() => PoolRuntime.Tick(Store,this,Snapshot);
        public void Resume()
        {
            var run = Snapshot;
            PoolRuntime.Resume(run);
            Store.Write(run);
        }
        public Task<Created> Create(Node n, string title, string? tree, string? baseCommit = null)
        {
            var pending = Snapshot.Pool!.Items.SelectMany(i => i.Attempts)
                .Single(a => title.EndsWith(a.Id,StringComparison.Ordinal));
            Check(pending.Phase == "creating","create without durable intent");
            Check(n.Tier == "standard" && n.TierReasoning == "high","pool model resolution");
            Check(Actors.Count == 0 ? tree == null && baseCommit == "base" : tree == "/shared","shared checkout");
            var actor = new Created("actor-"+Actors.Count,tree ?? "/shared");
            Actors.Add((n,title,actor));
            if (Lose == "create") { Lose = null; throw new IOException("lost create receipt"); }
            return Task.FromResult(actor);
        }
        public Task<Created[]> Candidates(Node node, string title, string? tree) =>
            Task.FromResult(Actors.Where(a => a.Title == title && a.Node.Kind == node.Kind && a.Node.Profile == node.Profile).Select(a => a.Actor).ToArray());
        public bool TurnStillOpen;
        public Task<string> GateDirectory(Run run,CancellationToken token) => Task.FromResult(run.Worktree ?? Environment.CurrentDirectory);
        public Task<bool> IsWorking(string session) => Task.FromResult(TurnStillOpen);
        public Task CheckActor(Node n, Created a)
        {
            Check(Actors.Single(x => x.Actor.Session == a.Session).Node.Profile == n.Profile,"actor identity");
            return Task.CompletedTask;
        }
        public Task<string?> Send(string session,string prompt)
        {
            var attempt = prompt.Split('\n')[0]["Factory attempt ".Length..];
            var item = Snapshot.Pool!.Items.Single(i => i.Attempts.LastOrDefault()?.Id == attempt);
            var active = item.Attempts[^1];
            Check(active.Phase == "sending" && active.Session == session,"send without durable intent");
            string turn = "turn-"+Sent.Count;
            Sent.Add(new(item.Package.Id,active.Role,attempt,session,turn,prompt));
            DuringSend?.Invoke(Sent[^1]);
            if (Lose == "send") { Lose = null; throw new IOException("lost send receipt"); }
            return Task.FromResult<string?>(turn);
        }
        public void Answer(string package, string role = "worker", string summary = "complete", string verdict = "pass", bool blocked = false, string? fixLocation=null)
        {
            var send = Sent.Last(s => s.Package == package && s.Role == role);
            reports[send.Attempt] = new("completed",JsonSerializer.Serialize(new { attempt = send.Attempt, summary, verdict, blocked, fixLocation }),null,send.Turn);
        }
        public void Fail(string package)
        {
            var send = Sent.Last(s => s.Package == package);
            reports[send.Attempt] = new("failed",null,"failure",send.Turn);
        }
        public Task<Observation> Observe(string session, string attempt, string? turn, bool decision = false)
        {
            var sent = Sent.Single(s => s.Attempt == attempt);
            Check(session == sent.Session && (turn == null || turn == sent.Turn),"observed wrong actor/attempt");
            return Task.FromResult(reports.GetValueOrDefault(attempt) ?? new("running",null,null,sent.Turn));
        }
        public Task<GatewayInput> ReadChanges(string baseRef, string headRef, bool includePatch) => throw new NotSupportedException();
        public void Dispose() => Directory.Delete(root,true);
    }

    private static void Validation()
    {
        var a = Job("a");
        foreach (var packages in new WorkPackage[][] {
            [a,a],[a with { Id = " " }],[a with { Task = "" }],[a with { Expected = " " }],
            [a with { Profile = "intruder" }],[a with { Profile = null }],[Job("a","missing")],
            [Job("a","a")],[Job("a","b"),Job("b","a")],[a,Job("b","a","a")],[a with { DependsOn = null! }],
            [a with { Profile = null, Specialty = "" }],[null!] })
        {
            try { PoolRuntime.ValidatePackages(packages,Pool); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Invalid package passed validation");
        }
        var temporary = a with { Profile = null, Specialty = "Kryptografie" };
        PoolRuntime.ValidatePackages([temporary],Pool);
        try { PoolRuntime.ValidatePackages([temporary],Pool with { AllowTemporary = false }); }
        catch (InvalidDataException) { return; }
        throw new Exception("Disabled temporary worker accepted");
    }

    private static async Task Schedule()
    {
        using var f = new Fixture([Job("a"), Job("write") with { Writes = true },
            Job("b") with { NeedsReview = true }, Job("verify","write","a","b") with { Profile = null, Specialty = "messaging" }]);
        await f.Tick();
        Check(f.Sent.Select(s => s.Package).SequenceEqual(["a","b"]), "independent reads should overlap");
        Check(f.Sent.All(s => s.Prompt.Contains("project context") && s.Prompt.Contains("worker memory") &&
            s.Prompt.Contains("pool briefing") && s.Prompt.Contains("specialist briefing")),"worker context");
        f.Answer("a",summary:"first result"); f.Answer("b");
        await f.Tick();
        await f.Tick();
        Check(f.Sent.Count == 3 && f.Sent[^1].Role == "reviewer" && f.Sent[^1].Package == "b" &&
            f.Sent[^1].Prompt.Contains("reviewer memory"), "adaptive reader review holds writer");
        f.Answer("b","reviewer");
        await f.Tick();
        Check(f.Sent.Count == 4 && f.Sent[^1].Package == "write", "writer dispatched");
        await f.Tick();
        Check(f.Sent.Count == 4 && f.Snapshot.Node == "pool","writer excludes other jobs");
        f.Answer("write",summary:"shared change",fixLocation:"Application workaround");
        await f.Tick(); await f.Tick();
        Check(f.Sent[^1].Package == "write" && f.Sent[^1].Role == "reviewer","adaptive write mandatory review");
        f.Answer("write","reviewer");
        await f.Tick();
        var last = f.Sent[^1];
        Check(last.Package == "verify" && f.Actors[^1].Node.Profile == "default" &&
            last.Prompt.Contains("messaging") && last.Prompt.Contains("shared change") && last.Prompt.Contains("first result"),"temporary worker and dependency context");
        Check(f.Snapshot.Node == "pool","join advanced early");
        f.Answer("verify");
        await f.Tick();
        var run = f.Snapshot;
        Check(run.Status == "done" && run.Pool == null && run.PoolResults.Count == 4 &&
            run.PoolResults.All(i => i.Status == "done") && run.Worktree == "/shared", "completed join and retained worktree");
        var report=CompletionReport.For(run,run.Project,run.Space);
        Check(report.Sections.Any(section=>section.Lines.Contains("Application workaround")),"Retain observed worker evidence for report");
        var worker=run.PoolResults.Single(i=>i.Package.Id=="write").Attempts.Single(a=>a.Role=="worker");
        worker.ReportFacts=null;
        run.SubmittedResults[worker.Id]="""{"checks":["browser test"],"pushed":false,"missingPrerequisites":"No backend"}""";
        using(var language=FactoryLanguage.Use("en"))
        {
            var lines=CompletionReport.For(run,run.Project,run.Space).Sections.SelectMany(s=>s.Lines).ToArray();
            Check(lines.Contains("browser test") && lines.Contains("No backend") && lines.Contains("Push: no"),"Legacy report evidence");
            Check(!lines.Contains("Commit: no"),"Absence of evidence is not a negative result");
        }
        try { CompletionReport.For(run,"another-project",run.Space); throw new Exception("Leaked report"); }
        catch(InvalidOperationException) { }
        Check(f.Actors.All(a => a.Node.Profile != "unused") && f.Actors.Count == 6 &&
            f.Sent.Select(s => s.Session).Distinct().Count() == 6,"only required, distinct actors");
    }

    private static async Task ExclusiveWriter()
    {
        using var f = new Fixture([Job("first") with { Writes = true },Job("reader"),Job("second") with { Writes = true }]);
        await f.Tick(); await f.Tick();
        Check(f.Sent.Count == 1 && f.Sent[0].Package == "first","writer excludes independent reader and writer");
        f.Answer("first"); await f.Tick(); await f.Tick();
        Check(f.Sent.Count == 2 && f.Sent[^1].Package == "first" && f.Sent[^1].Role == "reviewer",
            "exclusive checkout held until writer review completes");
        f.Answer("first","reviewer"); await f.Tick();
        Check(f.Sent.Count == 3 && f.Sent[^1].Package == "reader","queued reader released after writer review");
        f.Answer("reader"); await f.Tick();
        Check(f.Sent.Count == 4 && f.Sent[^1].Package == "second","second writer waited for reader");
        f.Answer("second"); await f.Tick(); await f.Tick(); f.Answer("second","reviewer"); await f.Tick();
        Check(f.Snapshot.Status == "done","join after exclusive writers");
    }

    private static async Task ReviewLimit()
    {
        using var f = new Fixture([Job("a"),Job("b","a")],Pool with { ReviewMode = null },maxRework:1);
        await f.Tick(); f.Answer("a");
        await f.Tick(); await f.Tick();
        f.Answer("a","reviewer","missing coverage","rework");
        await f.Tick(); await f.Tick();
        Check(f.Sent[^1].Role == "worker" && f.Sent[^1].Prompt.Contains("missing coverage"),"worker receives reviewer findings");
        f.Answer("a"); await f.Tick(); await f.Tick();
        f.Answer("a","reviewer","still missing coverage","rework"); await f.Tick();
        await f.Tick();
        Check(f.Snapshot.Status == "limit" && f.Sent.Count == 4 && f.Actors.Count == 2, "rework budget holds join");
        f.Resume(); await f.Tick(); f.Answer("a",summary:"reworked result");
        await f.Tick(); await f.Tick(); f.Answer("a","reviewer"); await f.Tick();
        Check(f.Sent[^1].Package == "b" && f.Sent[^1].Prompt.Contains("reworked result"),"dependency gets approved revision");
        f.Answer("b"); await f.Tick(); await f.Tick(); f.Answer("b","reviewer"); await f.Tick();
        var completed = f.Snapshot.PoolResults.Single(i => i.Package.Id == "a");
        Check(completed.Rework == 2 && completed.Retries == 1 && completed.Attempts.Count == 6 &&
            completed.Attempts.Select(a => a.Id).Distinct().Count() == 6 &&
            completed.Attempts[3].Verdict == "rework" && completed.Attempts[3].Summary == "still missing coverage","review history");
    }

    private static async Task Recovery()
    {
        using var f = new Fixture([Job("a"),Job("b","a")],Pool with { ReviewMode = "off" });
        var stale = f.Snapshot;
        f.Lose = "create"; await f.Tick();
        Check(f.Snapshot.Status == "uncertain" && f.Sent.Count == 0,"lost create receipt");
        bool conflict = false;
        try { await PoolRuntime.Tick(f.Store,f,stale); } catch (RevisionConflict) { conflict = true; }
        Check(conflict && f.Actors.Count == 1,"outdated scheduler reached host");
        f.Lose = "send"; await f.Tick();
        Check(f.Snapshot.Status == "uncertain" && f.Sent.Count == 1,"lost send receipt");
        await f.Tick(); await f.Tick();
        Check(f.Sent.Count == 1 && f.Snapshot.Status == "active","duplicate dispatch after reload");
        f.Answer("a",blocked:true,summary:"need input"); await f.Tick(); await f.Tick();
        Check(f.Snapshot.Status == "blocked" && f.Sent.Count == 1,"blocked package holds join");
        f.Resume(); await f.Tick(); f.Fail("a"); await f.Tick(); await f.Tick();
        Check(f.Snapshot.Status == "failed" && f.Sent.Count == 2,"failed package holds join");
        f.Resume(); await f.Tick(); f.Answer("a"); await f.Tick(); f.Answer("b"); await f.Tick();
        Check(f.Snapshot.Status == "done" && f.Actors.Count == 2 && f.Sent.Count == 4 &&
            f.Snapshot.PoolResults[0].Retries == 2, "explicit retries reuse isolated actor");
    }

    private static async Task SessionCommands()
    {
        using var f = new Fixture([Job("a"), Job("b")], Pool with { ReviewProfile = "spec", ReviewMode = "all" });
        await f.Tick();
        var a = f.Sent[0];
        var b = f.Sent[1];
        var r = f.Snapshot;
        string Result(Dispatch d, string summary, string? verdict = null) =>
            JsonSerializer.Serialize(new { attempt = d.Attempt, summary, verdict });
        void Reject(Action action)
        {
            string before = JsonSerializer.Serialize(r,global::Run.Json);
            try { action(); }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or KeyNotFoundException)
            {
                Check(JsonSerializer.Serialize(r,global::Run.Json) == before,"invalid command mutated snapshot");
                return;
            }
            throw new Exception("Stale or malformed pool command accepted");
        }
        Reject(() => PoolRuntime.FromSession(r,b.Session,a.Attempt,"wrong session",null));
        Reject(() => PoolRuntime.FromSession(r,a.Session,a.Attempt,null,Result(b,"wrong attempt")));
        Reject(() => PoolRuntime.FromSession(r,a.Session,a.Attempt,null,Result(a," ")));
        Check(!PoolRuntime.FromSession(r,a.Session,a.Attempt,"need help",null) &&
            PoolRuntime.FromSession(r,a.Session,a.Attempt,"need help",null), "block replay");
        Check(!PoolRuntime.FromSession(r,b.Session,b.Attempt,null,Result(b,"ready")), "worker result command");
        Check(r.Status == "blocked" && r.Reason!.Contains("need help"), "sibling completion removed hold");
        Check(!PoolRuntime.FromSession(r,a.Session,a.Attempt,null,Result(a,"clarified")) && r.Status == "active","clarified package resumed");
        Reject(() => PoolRuntime.FromSession(r,a.Session,a.Attempt,"stale worker",null));
        f.Store.Write(r);
        await f.Tick();
        var reviewA = f.Sent.Single(d => d.Package == "a" && d.Role == "reviewer");
        var reviewB = f.Sent.Single(d => d.Package == "b" && d.Role == "reviewer");
        Check(reviewA.Session != a.Session && f.Actors.All(x => x.Node.Profile == "spec"), "independence uses distinct sessions");
        r = f.Snapshot;
        Reject(() => PoolRuntime.FromSession(r,reviewA.Session,reviewA.Attempt,null,Result(reviewA,"needs verdict")));
        PoolRuntime.FromSession(r,reviewA.Session,reviewA.Attempt,null,Result(reviewA,"fix this","rework"));
        PoolRuntime.FromSession(r,reviewB.Session,reviewB.Attempt,null,Result(reviewB,"approved","pass"));
        Check(r.Status == "limit" && r.Node == "pool", "command review limit holds join");
        PoolRuntime.Resume(r);
        f.Store.Write(r);
        await f.Tick(); f.Answer("a"); await f.Tick(); await f.Tick(); f.Answer("a","reviewer"); await f.Tick();
        Check(f.Snapshot.Status == "done","join after session commands and bounded rework");
    }

    private static async Task CommandDuringSend()
    {
        using var f = new Fixture([Job("a")],Pool with { ReviewMode = "off" });
        const string answer = """{"summary":"result supplied directly"}""";
        f.DuringSend = send =>
        {
            var blocked = SessionStep.Block(f.Store,"project",null,send.Session,send.Attempt,"need help");
            Check(!blocked.Replayed && f.Snapshot.Status == "blocked","command must own a sending attempt");
            var completed = SessionStep.Complete(f.Store,"project",null,send.Session,send.Attempt,answer);
            Check(!completed.Replayed && f.Snapshot.Status == "active","command may resolve blocked sending attempt");
        };
        bool conflict = false;
        try { await f.Tick(); } catch (RevisionConflict) { conflict = true; }
        Check(conflict,"stale send receipt overwrote command");
        f.TurnStillOpen = true;
        await f.Tick();
        Check(f.Snapshot.Node=="pool" && f.Snapshot.Status=="active","Pool advanced before submitting session finished");
        f.TurnStillOpen = false;
        await f.Tick();
        var sent = f.Sent.Single();
        var replay = SessionStep.Complete(f.Store,"project",null,sent.Session,sent.Attempt,answer);
        Check(replay.Replayed && f.Snapshot.Status == "done" && f.Snapshot.PoolResults.Single().Summary ==
            "result supplied directly","retained attempt binds identical command replay after join");
    }

    public static async Task Run()
    {
        Validation();
        using var empty = new Fixture([]);
        await empty.Tick();
        Check(empty.Snapshot.Status == "done" && empty.Actors.Count == 0 && empty.Sent.Count == 0,"empty join");
        await Schedule();
        await ExclusiveWriter();
        await ReviewLimit();
        await Recovery();
        await SessionCommands();
        await CommandDuringSend();
    }
}
