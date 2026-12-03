using System.Text.Json;

internal static class Tests
{
    private static readonly Graph Graph = JsonSerializer.Deserialize<Graph>(File.ReadAllText("demo/.alta/factory/workflows/import.json"),Run.Json)!;
    private static readonly Profile[] Profiles = Graph.Nodes.Where(n => n.Profile != null)
        .Select(n => new Profile(n.Profile!,"briefing "+n.Kind,"memory "+n.Kind)).ToArray();
    private const string Criterion = "Pfad erhalten";
    private const string Detail = "Auswahl wurde zurückgesetzt";
    private static void Check(bool ok,string message)
    {
        if (!ok) throw new Exception(message);
    }
    private static void Reject(Action action)
    {
        try { action(); } catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) { return; }
        throw new Exception("Ablehnung erwartet");
    }
    private sealed class Fake : IFactoryHost
    {
        public readonly List<(Node Node,string Title,Created Actor)> Actors = [];
        public readonly List<(string Session,string Prompt)> Messages = [];
        public string? ImplementBase;
        public string Response = "normal";
        public string? Lose;
        public bool Ambiguous;
        public TaskCompletionSource? HoldNextReport;
        public GatewayInput? Diff = new("base","head",["src/service.cs"],"+permission changed");
        public string Decision = "true";
        public int Reads;
        public Task<GatewayInput> ReadChanges(string baseRef,string headRef,bool includePatch)
        {
            Reads++;
            var result=Diff ?? throw new IOException("Diff fehlt");
            return Task.FromResult(includePatch ? result : result with {Diff=null});
        }
        public Task<Created> Create(Node n,string title,string? worktree,string? baseCommit = null)
        {
            if(n.Kind=="implement") ImplementBase=baseCommit;
            var a = new Created($"session-{Actors.Count}",n.Kind is "implement" or "prompt" ? worktree ?? "/demo/worktree" : worktree);
            Actors.Add((n,title,a));
            if (Lose == "create") { Lose = null; throw new IOException("Startbeleg verloren"); }
            return Task.FromResult(a);
        }
        public Task<Created[]> Candidates(Node n,string title,string? tree)
        {
            var matches = Actors.Where(a => a.Title == title).Select(a => a.Actor).ToList();
            if (Ambiguous) matches.Add(new("ambiguous",tree));
            return Task.FromResult(matches.ToArray());
        }
        public string GateFolder = Environment.CurrentDirectory;
        public Task<string> GateDirectory(Run run,CancellationToken token) => Task.FromResult(run.Worktree ?? GateFolder);
        public bool Working;
        public Task<bool> IsWorking(string session) => Task.FromResult(Working);
        public Task CheckActor(Node n, Created a) => Task.CompletedTask;
        public Task<string?> Send(string session,string prompt)
        {
            Messages.Add((session,prompt));
            if (Lose == "send") { Lose = null; throw new IOException("Sendebeleg verloren"); }
            return Task.FromResult<string?>("turn-"+Messages.Count);
        }
        public async Task<Observation> Observe(string session,string requested,string? turn,bool decision = false)
        {
            var message = Messages.Last(m => m.Session == session);
            var attempt = message.Prompt.Split('\n')[0].Split(' ')[^1];
            var kind = Actors.Single(a => a.Actor.Session == session).Node.Kind;
            object result = kind switch {
                "plan" => new { attempt,goal="Import",criteria=new[]{Criterion},implementProfile="factory-implement",reviewProfile="factory-review" },
                "implement" => new { attempt,implemented=true,summary="Tests grün" },
                _ => new { attempt = Response == "stale" ? "alter Versuch" : attempt,verdict = Response == "reject" ? "rework" : "pass",
                    findings = Response == "reject" ? new[]{new Finding(Criterion,Detail)} : Array.Empty<Finding>() }
            };
            if (kind == "decision" && Response != "failed")
                return new("completed",Decision,null,Response=="wrongTurn" ? "unrelated" : "turn-"+Messages.Count);
            if (kind == "check") result = new {attempt,passed=Response!="red",summary="Playwright exit "+(Response=="red"?"1":"0")};
            if (kind == "prompt" && Response=="normal")
                return new("completed","Antwort "+Messages.Count,null,"turn-"+Messages.Count);
            var report = Response switch {
                "failed" => new Observation("failed",null,"Provider abgebrochen"),
                "question" => new Observation("completed","Which login page?",null,"turn-"+Messages.Count),
                "unknown" => new Observation("unknown",null,"Zuordnung prüfen"),
                "running" => new Observation("running",null,null),
                "identified" => new Observation("running",null,null,"turn-"+Messages.Count),
                _ => new Observation("completed",Response == "invalid" ? "{}" : JsonSerializer.Serialize(result,Run.Json),null,"turn-"+Messages.Count)
            };
            var barrier = Interlocked.Exchange(ref HoldNextReport,null);
            if (barrier != null) await barrier.Task;
            return report;
        }
    }
    // A new engine and DB connection on every step mimics a reload, including after approvals.
    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(),"factory-test-"+Guid.NewGuid());
        public readonly Fake Host = new();
        public Store Store => new(root);
        public Engine Engine => new(Store,Host);
        public string Id = "";
        public Run Run => new Store(root).Read(Id);
        public void Start(Graph? graph=null) => Id=Engine.Start("project",graph??Graph,"Importpfad",Profiles,baseRef:"main",headRef:"HEAD").Id;
        public async Task Until(string status)
        {
            for (int i=0;i<24 && Run.Status!=status;i++) await Engine.Tick(Id);
            Check(Run.Status==status,$"{status} erwartet, erhalten {Run.Status}: {Run.Reason}");
        }
        public void Approve() => Engine.Decide(Id,Run.Revision,true,null,null,null);
        public void Dispose() => Directory.Delete(root,true);
    }
    private static async Task Cycle()
    {
        using var f = new Fixture();
        f.Start(); await f.Until("approval");
        f.Engine.Decide(f.Id,f.Run.Revision,false,"Erfolgsfall ergänzen",null,null);
        await f.Until("approval");
        var planMessages = f.Host.Messages;
        Check(planMessages.Count==2 && planMessages[1].Session==planMessages[0].Session && planMessages[1].Prompt.Contains("Erfolgsfall"),"Planrückgabe");
        var revision = f.Run.Revision;
        int approvals=0;
        await Task.WhenAll(Enumerable.Range(0,2).Select(_ => Task.Run(()=>{
            try { f.Engine.Decide(f.Id,revision,true,null,null,null); Interlocked.Increment(ref approvals); }
            catch(InvalidOperationException) {}
        })));
        Check(approvals==1 && f.Run.ApprovedRevision==revision,"Doppelte Freigabe");
        Reject(()=>f.Engine.Decide(f.Id,revision,true,null,null,null));
        f.Host.Response="reject";
        while(f.Run.Round==0 && f.Run.Status=="active") await f.Engine.Tick(f.Id);
        f.Host.Response="normal"; await f.Until("done");
        var impl = f.Host.Actors.Single(a=>a.Node.Kind=="implement").Actor;
        var review = f.Host.Actors.Single(a=>a.Node.Kind=="review").Actor;
        var prompts = f.Host.Messages.Where(m=>m.Session==impl.Session).ToArray();
        Check(review.Session!=impl.Session && review.Worktree==impl.Worktree && f.Run.Worktree==impl.Worktree,"Worktree und getrennte Sessions");
        Check(prompts.Length==2 && prompts[1].Prompt.Contains(Detail) && prompts[1].Prompt.Contains(Criterion),"Befund und Kriterium");
        Check(f.Host.Messages.Any(m=>m.Session==review.Session && m.Prompt.Contains("memory review")),"Reviewer-Memory");
        Check(f.Run.History.Where(h=>h.Port!=null).Select(h=>h.Port).SequenceEqual(
            new[]{"next","next","revise","next","approve","next","rework","next","pass"}),"Kantenfolge");
        var final=f.Run.Revision;
        await f.Engine.Tick(f.Id); Check(f.Run.Revision==final,"Doppelte Abschlussverarbeitung");
    }
    private static async Task Errors()
    {
        using var f=new Fixture(); f.Start(Graph with {MaxRework=0});
        Reject(()=>f.Engine.Start("p",Graph,"a",Profiles.Skip(1).ToArray()));
        Check((Graph with {Edges=Graph.Edges.Skip(1).ToArray()}).Errors(Profiles.Select(p=>p.Id)).Length>1,"unerreichbare Blöcke und Pflichtausgang");
        await f.Until("approval");
        Reject(()=>f.Engine.Decide(f.Id,f.Run.Revision,true,null,"missing",null));
        f.Approve(); f.Host.Response="reject"; await f.Until("limit");
        f.Engine.Resume(f.Id,f.Run.Revision); f.Host.Response="stale"; await f.Until("invalid");
        f.Engine.Resume(f.Id,f.Run.Revision); f.Host.Response="invalid"; await f.Until("invalid");
        f.Engine.Resume(f.Id,f.Run.Revision); f.Host.Response="failed"; await f.Until("failed");
        Check(f.Run.Round==1,"technische Versuche zählen nicht zur Nacharbeit");
        f.Engine.Resume(f.Id,f.Run.Revision); f.Host.Response="normal"; await f.Until("done");
    }
    private static async Task Recovery()
    {
        using var f=new Fixture(); f.Start();
        f.Host.Lose="create"; await f.Until("uncertain"); f.Host.Ambiguous=true;
        await f.Engine.Tick(f.Id);
        Check(f.Run.Candidates.Length==2 && f.Run.Status=="uncertain","Mehrdeutige Zuordnung");
        await f.Engine.Bind(f.Id,f.Run.Revision,f.Run.Candidates[0].Session);
        f.Host.Lose="send"; await f.Until("uncertain"); f.Host.Response="unknown";
        await f.Engine.Tick(f.Id); Check(f.Run.Status=="uncertain","Unklarer Sendebeleg");
        f.Host.Response="running"; await f.Engine.Tick(f.Id);
        Check(f.Run.Status=="active" && f.Run.Phase=="sending" && f.Run.Turn==null,"Unbelegten Versand weiter beobachten");
        f.Host.Response="identified"; await f.Engine.Tick(f.Id);
        Check(f.Run.Phase=="waiting" && f.Run.Turn=="turn-1" && f.Run.Reason==null,"Abgleich des laufenden Turns gespeichert");
        var revision=f.Run.Revision;
        await f.Engine.Tick(f.Id);
        Check(f.Run.Revision==revision && f.Host.Messages.Count==1,"Kein doppelter Versand während des Turns");
        f.Host.Response="normal"; await f.Until("approval");
        Check(f.Host.Actors.Count==1 && f.Host.Messages.Count==1 && f.Run.Turn==null,"Keine Doppelarbeit");
        f.Approve(); f.Host.Lose="create"; f.Host.Ambiguous=false;
        await f.Until("uncertain"); await f.Until("done");
        Check(f.Host.Actors.Count==3 && f.Host.Messages.Count==3,"Eindeutiger Abgleich nach Neustart");
    }
    private static async Task VersionAndRace()
    {
        using var f=new Fixture();
        var editable=Graph with {Nodes=[..Graph.Nodes],Edges=[..Graph.Edges]};
        f.Start(editable);
        var first=f.Id;
        editable.Edges[Array.FindIndex(editable.Edges,e=>e.Port=="pass")]=new("review","pass","delivery");
        editable.Nodes[Array.FindIndex(editable.Nodes,n=>n.Kind=="end")]=new("delivery","end",456,789);
        await f.Engine.Tick(first); // create
        await f.Engine.Tick(first); // send
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Host.HoldNextReport=hold;
        var delayed=f.Engine.Tick(first);
        await f.Engine.Tick(first); // the other reader consumes the same result
        await f.Until("approval");
        f.Engine.Decide(first,f.Run.Revision,false,"Ein weiteres Kriterium",null,null);
        var revised=f.Run.Revision;
        hold.SetResult();
        try { await delayed; throw new Exception("Verspäteter Übergang akzeptiert"); }
        catch(RevisionConflict) {}
        Check(f.Run.Revision==revised && f.Run.Node=="plan","Verspätetes Ereignis veränderte laufenden Versuch");
        await f.Until("approval"); f.Approve(); await f.Until("done");
        Check(f.Run.Node=="end","Ursprünglicher Graph blieb eingefroren");
        f.Start(editable); await f.Until("approval"); f.Approve(); await f.Until("done");
        Check(f.Run.Node=="delivery","Neuer Lauf folgt geänderter Kante");
    }
    private static async Task Gateways()
    {
        var decision = new Node("choice","decision",180,0,"factory-review",Mode:"agent",Prompt:"Browserablauf betroffen?");
        Graph Build(Node n) => new(1,1,[new("s","start",0,0),n,new("test","check",420,0,"factory-review",Prompt:"Playwright ausführen"),new("e","end",670,0)],
            [new("s","next","choice"),new("choice","true","test"),new("choice","false","e"),new("test","next","e")]);
        using (var f=new Fixture())
        {
            f.Host.Decision="Bitte den offenen Punkt klären.";
            f.Start(Build(decision)); await f.Until("invalid");
            var waiting=f.Run;
            string attempt=waiting.Attempt, session=waiting.Actor!.Session;
            Reject(()=>SessionDecision.Submit(f.Store,"project",null,"other",attempt,"true"));
            Reject(()=>SessionDecision.Submit(f.Store,"another",null,session,attempt,"true"));
            Reject(()=>SessionDecision.Submit(f.Store,"project","other-space",session,attempt,"true"));
            Reject(()=>SessionDecision.Submit(f.Store,"project",null,session,attempt,"yes"));
            Check(f.Run.Revision==waiting.Revision,"Zurückgewiesener Befehl verändert keinen Lauf");
            var receipts=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>
                SessionDecision.Submit(f.Store,"project",null,session,attempt,"true"))));
            Check(receipts.Count(r=>!r.Replayed)==1 && receipts.All(r=>r.Run==waiting.Id && r.Step=="choice"),"Genau eine Sessionentscheidung");
            await f.Until("done");
            Check(f.Run.History.Count(e=>e.ViaSessionCommand && e.Port=="true")==1 && f.Host.Actors.Count(a=>a.Node.Kind=="check")==1,"Folgeschritt einmal ausgeführt");
            Check(SessionDecision.Submit(f.Store,"project",null,session,attempt,"true").Replayed,"Bestätigung nach Wiederöffnung");
            Reject(()=>SessionDecision.Submit(f.Store,"project",null,session,attempt,"false"));
        }
        using (var f=new Fixture())
        {
            f.Host.Decision="unklar"; f.Start(Build(decision)); await f.Until("invalid");
            var old=f.Run; f.Engine.Resume(f.Id,old.Revision); await f.Until("invalid");
            Reject(()=>SessionDecision.Submit(f.Store,"project",null,old.Actor!.Session,old.Attempt,"false"));
            var current=f.Run;
            SessionDecision.Submit(f.Store,"project",null,current.Actor!.Session,current.Attempt,"false");
            Check(f.Run.Status=="done" && f.Host.Actors.Count==1,"Veralteter Versuch bleibt gesperrt, Nein beendet denselben Lauf");
        }
        foreach (var answer in new[]{"true","false","True","null","1","\"false\"","false, weil…","""{"decision":true}""","true false",""})
        {
            using var f=new Fixture();
            f.Host.Decision=answer;
            f.Start(Build(decision));
            bool valid=answer is "true" or "false";
            await f.Until(valid ? "done" : "invalid");
            var branch=f.Run.History.SingleOrDefault(h=>h.Node=="choice" && h.Port!=null);
            Check(valid ? branch?.Port==answer : branch==null && f.Run.Node=="choice","Bool-Vertrag: "+answer);
            Check(f.Host.Actors.Any(a=>a.Node.Kind=="check")==(answer=="true"),"Nur Ja startet Prüfung");
            var prompt=f.Host.Messages[0].Prompt;
            Check(prompt.EndsWith("true oder false.",StringComparison.Ordinal) &&
                prompt.LastIndexOf("gesamte Antwort",StringComparison.Ordinal)>prompt.LastIndexOf("+permission changed",StringComparison.Ordinal),
                "Antwortformat steht nach den PR-Daten");
            Check(f.Host.Reads==2 && prompt.Contains("+permission changed") && prompt.Contains("memory review") && prompt.Contains("Browserablauf betroffen?"),"Diff, Prompt, Memory");
        }
        foreach (bool fallback in new[]{true,false})
        foreach (string answer in new[]{"Unsicher","true","false",""})
        {
            using var f=new Fixture();
            f.Host.Decision=answer;
            f.Start(Build(decision with {FallbackDecision=fallback}));
            await f.Until("done");
            var branch=f.Run.History.Single(h=>h.Node=="choice" && h.Port!=null);
            bool valid=answer is "true" or "false";
            Check(branch.Port==(valid ? answer : fallback ? "true" : "false"),"Standardroute oder explizite Entscheidung");
            Check(branch.Detail.Contains("Standardroute")==!valid,"Standardroute im Verlauf");
            Check(f.Host.Actors.Any(a=>a.Node.Kind=="check")==(branch.Port=="true"),"Playwright nur auf Ja-Pfad");
        }
        foreach(var pattern in new[]{"src/**","frontend/**"})
        {
            using var f=new Fixture();
            f.Start(Build(decision with {Mode="paths",Profile=null,Patterns=pattern}));
            await f.Until("done");
            var branch=f.Run.History.Single(h=>h.Node=="choice" && h.Port!=null);
            Check(branch.Port==(pattern=="src/**"?"true":"false") && f.Host.Actors.All(a=>a.Node.Kind!="decision"),"Pfadregel");
            if(pattern=="src/**") Check(branch.Detail.Contains("src/service.cs"),"Beleg mit Pfad");
        }
        using (var f=new Fixture())
        {
            f.Host.Diff=null;
            f.Start(Build(decision with {FallbackDecision=true})); await f.Until("failed");
            Check(f.Run.Node=="choice" && f.Host.Messages.Count==0,"Fehlender Diff stoppt vor Versand");
            f.Host.Diff=new("B","H",[],""); f.Host.Response="failed";
            f.Engine.Resume(f.Id,f.Run.Revision); await f.Until("failed");
            Check(f.Run.Node=="choice" && f.Run.History.All(h=>h.Port!="false"),"Providerfehler ohne Nein-Kante");
        }
        using (var f=new Fixture())
        {
            f.Host.Response="wrongTurn"; f.Start(Build(decision with {FallbackDecision=true})); await f.Until("uncertain");
            Check(f.Run.Node=="choice","Falscher Turn darf nicht routen");
        }
        using (var f=new Fixture())
        {
            f.Host.Response="red";f.Start(Build(decision));await f.Until("failed");
            Check(f.Run.Node=="test" && f.Run.Reason=="Playwright exit 1","Fehlgeschlagener Test bleibt sichtbar");
        }
    }

    private static async Task BlockedAgentSteps()
    {
        using var f=new Fixture();
        var graph=Graph with {Context="Gemeinsam: eigenes SDK",Nodes=Graph.Nodes.Select(n=>n with {Instructions="Schritthinweis "+n.Id}).ToArray()};
        f.Start(graph);
        async Task<Run> WaitForAssignment(string kind)
        {
            for(int i=0;i<16;i++)
            {
                var run=f.Run;
                if(run.Block.Kind==kind && run.Phase=="waiting") return run;
                await f.Engine.Tick(f.Id);
            }
            throw new Exception("Keine Session für "+kind);
        }
        foreach(var kind in new[]{"plan","implement","review"})
        {
            var run=await WaitForAssignment(kind);
            var prompt=f.Host.Messages.Last().Prompt;
            Check(prompt.Contains(graph.Context!) && prompt.Contains("Schritthinweis "+run.Node),"Kontext und Anweisung für "+kind);
            var session=run.Actor!.Session;
            Reject(()=>SessionStep.Block(f.Store,"project",null,"other",run.Attempt,"Tool fehlt"));
            SessionStep.Block(f.Store,"project",null,session,run.Attempt,"Tool fehlt");
            var revision=f.Run.Revision;
            Check(SessionStep.Block(f.Store,"project",null,session,run.Attempt,"Tool fehlt").Replayed,"Wiederholter Halt");
            await f.Engine.Tick(f.Id);
            Check(f.Run.Revision==revision && f.Run.Status=="blocked" && f.Run.Actor!.Session==session,"Halt bleibt erhalten");
            var payload=kind switch
            {
                "plan" => JsonSerializer.Serialize(new{goal="Test",criteria=new[]{Criterion},implementProfile="factory-implement",reviewProfile="factory-review"}),
                "implement" => """{"implemented":true,"summary":"Reparatur und Test erfolgreich"}""",
                _ => """{"verdict":"pass","findings":[]}"""
            };
            Reject(()=>SessionStep.Complete(f.Store,"project","other",session,run.Attempt,payload));
            Reject(()=>SessionStep.Complete(f.Store,"project",null,session,run.Attempt,"{\"attempt\":\"old\"}"));
            Check(f.Run.Revision==revision,"Zurückgewiesener Abschluss bleibt ohne Wirkung");
            var receipts=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>
                SessionStep.Complete(f.Store,"project",null,session,run.Attempt,payload))));
            Check(receipts.Count(r=>r.Replayed)==1 && f.Run.History.Count(e=>e.ViaSessionCommand && e.Attempt==run.Attempt)==1,"Ein Abschluss trotz Wiederholung");
            if(kind=="plan") { Check(f.Run.Status=="approval","Planfreigabe bleibt erforderlich"); f.Approve(); }
        }
        Check(f.Run.Status=="done" && f.Host.Actors.Count==3,"Mehrere geklärte Schritte ohne erneutes Dispatch");

        using var g=new Fixture();
        var check=new Node("suite","check",100,0,"factory-review",Prompt:"Tests ausführen");
        var checks=new Graph(1,1,[new("start","start",0,0),check,new("end","end",200,0)],
            [new("start","next","suite"),new("suite","next","end")]);
        g.Host.Response="red"; g.Start(checks); await g.Until("failed");
        var stopped=g.Run;
        string actor=stopped.Actor!.Session;
        SessionStep.Block(g.Store,"project",null,actor,stopped.Attempt,"Test-Binary fehlt");
        SessionStep.Complete(g.Store,"project",null,actor,stopped.Attempt,"""{"passed":false,"summary":"Test rot"}""");
        Check(g.Run.Node=="suite" && g.Run.Status=="failed","Echter Testfehler hält den Lauf an");
        SessionStep.Complete(g.Store,"project",null,actor,stopped.Attempt,"""{"passed":true,"summary":"Test erfolgreich im selben Worktree"}""");
        Check(g.Run.Status=="done" && g.Host.Actors.Count==1,"Erneute Prüfung nach Klärung");
    }

    private static async Task ModelProfileRuns()
    {
        string userDirectory = Path.Combine(Path.GetTempPath(),"factory-models-"+Guid.NewGuid());
        try
        {
            var first = new ModelPresetStore(userDirectory);
            var second = new ModelPresetStore(userDirectory);
            first.Save(new(null,0,"Planung","p:plan",null,"high"));
            var planning = second.List().Single();
            second.Save(new(null,0,"Umsetzung",null,"quick","low"));
            var implementing = first.List().Single(p => p.Name=="Umsetzung");
            Reject(()=>second.Save(new(null,0,"planung","p:other",null,null)));
            Reject(()=>second.Save(new(null,0,"ungültig","p:x","standard",null)));
            Reject(()=>second.Save(new(null,0,"ungültig",null,"adaptive",null)));

            var graph = Graph with { DefaultModelProfileId = planning.Id, Nodes = Graph.Nodes.Select(n => n.Kind switch
            {
                "implement" => n with {ModelProfileId=implementing.Id},
                "review" => n with {Model="p:legacy@medium"},
                _ => n
            }).ToArray() };
            using var f = new Fixture();
            f.Id = f.Engine.Start("A",graph,"Profilbindung",Profiles,modelProfiles:first.List()).Id;
            second.Save(planning with {Name="Analyse",Model="p:replacement",Reasoning="max"});
            Reject(()=>first.Save(planning with {Name="Veraltete Bearbeitung"}));
            Reject(()=>first.Delete(planning.Id!,planning.Revision));
            var changed = first.List().Single(p => p.Id==planning.Id);
            Check(changed.Name=="Analyse" && changed.Revision==2,"Globale Umbenennung mit stabiler ID");
            using var g = new Fixture();
            g.Id = g.Engine.Start("B",graph,"Neuer Lauf",Profiles,modelProfiles:second.List()).Id;
            Check(f.Run.Cast.Model=="p:plan@high" && g.Run.Cast.Model=="p:replacement@max","Start-Snapshot über Projekte");
            await f.Until("approval"); f.Approve(); await f.Until("done");
            var actors = f.Host.Actors;
            Check(actors[0].Node.Model=="p:plan@high" && actors[1].Node.Tier=="quick" && actors[1].Node.TierReasoning=="low" &&
                actors[2].Node.Model=="p:legacy@medium","Standard, Schrittprofil und ältere Direktwahl");
            second.Delete(changed.Id!,changed.Revision);
            Reject(()=>g.Engine.Start("B",graph,"Fehlendes Standardprofil",Profiles,modelProfiles:first.List()));
            var missingOverride = graph with {DefaultModelProfileId=null};
            first.Delete(implementing.Id!,implementing.Revision);
            Reject(()=>g.Engine.Start("B",missingOverride,"Fehlendes Schrittprofil",Profiles,modelProfiles:second.List()));
            Check(g.Run.Cast.Model=="p:replacement@max","Lauf bleibt nach Löschung wiederaufnehmbar");
            Check(graph.Nodes.All(n=>n.Model!="p:plan@high") && first.List().Length==0,"Entwurf hält nur Referenz");

            var nextImpl=Graph.Nodes.Single(n=>n.Kind=="implement") with {Id="fix",Model="p:repair"};
            var reworkGraph=Graph with {Nodes=[..Graph.Nodes,nextImpl],Edges=[
                ..Graph.Edges.Select(e=>e.Port=="rework"?e with {To="fix"}:e),new("fix","next","review")]};
            using var repair=new Fixture();
            repair.Start(reworkGraph); await repair.Until("approval"); repair.Approve(); repair.Host.Response="reject";
            while(repair.Run.Round==0 && repair.Run.Status=="active") await repair.Engine.Tick(repair.Id);
            repair.Host.Response="normal"; await repair.Until("done");
            var writers=repair.Host.Actors.Where(a=>a.Node.Kind=="implement").ToArray();
            Check(writers.Length==2 && writers[1].Node.Model=="p:repair" && writers[0].Actor.Session!=writers[1].Actor.Session &&
                writers[0].Actor.Worktree==writers[1].Actor.Worktree,"Unterschiedliche Implementierungsschritte im gleichen Worktree");
        }
        finally { Directory.Delete(userDirectory,true); }
    }

    private static async Task IssueStarts()
    {
        using var f=new Fixture();
        var url=TargetRepository.IssueUrl("git@github.com:Owner/Project.git",3);
        Check(url=="https://github.com/Owner/Project/issues/3","SSH-Origin in Issue-URL umwandeln");
        Check(url==TargetRepository.IssueUrl("https://github.com/Owner/Project.git",3),"HTTPS-Origin");
        Reject(()=>TargetRepository.IssueUrl("https://github.com.example/Owner/Project",3));
        var issue=new GithubIssue(3,url,"Checkout-Bug","Beschreibung","open",["bug"],[]);
        const string sha="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        StartReceipt Start(string flow,string? space="A",GithubIssue? item=null,string branch="main") =>
            f.Engine.StartWorkflow("project",Graph,"Beheben",Profiles,space,null,null,null,flow,item??issue,branch,sha);
        var parallel=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>Task.Run(()=>Start("bugfix"))));
        var original=parallel.Single(r=>!r.Reused).Run;
        f.Id=original.Id;
        Check(parallel.All(r=>r.Run.Id==f.Id) && f.Store.List().Length==1,"Parallele Zustellung startet genau einen Lauf");
        var local=new ProjectWorkItem("test-h474","h474","Autofill","Zusammenfassung","Akzeptanzkriterien");
        StartReceipt Local(string space)=>f.Engine.StartWorkflow("project",Graph,local.Title,Profiles,space,null,null,null,"bugfix",null,null,null,local);
        var tasks=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Task.Run(()=>Local("A"))));
        var stored=tasks.Single(r=>!r.Reused).Run;
        Check(stored.Id!=original.Id && tasks.All(r=>r.Run.Id==stored.Id) && f.Store.Read(stored.Id).WorkItem==local,"Work item deduplication and snapshot");
        Reject(()=>Local("B"));
        var replay=Start("bugfix",branch:"other");
        Check(replay.Reused && replay.Run.TargetBranch=="main" && replay.Run.TargetCommit==sha,"Wiederholung behält ursprüngliches Ziel");
        Reject(()=>Start("bugfix",space:"B"));
        using var suite=new Fixture();
        var checkGraph=new Graph(1,1,[new("s","start",0,0),new("c","check",100,0,"factory-review",Prompt:"Tests"),new("e","end",200,0)],
            [new("s","next","c"),new("c","next","e")]);
        suite.Id=suite.Engine.StartWorkflow("project",checkGraph,"Test",Profiles,"A",null,null,null,"issue-tests",issue,"main",sha).Run.Id;
        await suite.Until("done");
        Check(suite.Host.Reads==0,"Prüfauftrag am Issue-Zielstand braucht keinen PR-Diff");
        await f.Until("approval");
        Check(f.Host.Messages.Single().Prompt.Contains(sha) && f.Host.Messages.Single().Prompt.Contains(url),"Analyse kennt Basis und Issue");
        f.Approve(); await f.Until("done");
        Check(f.Host.ImplementBase==sha && Start("bugfix").Run.Status=="done","Worktree-Basis und Replay nach Abschluss");
        Check(!Start("triage").Reused && !Start("bugfix",item:issue with {Url="https://github.com/Other/Project/issues/3"}).Reused,
            "Unterschiedliche Workflows und Repositorys sind unabhängige Aufträge");
    }

    private static async Task DeterministicGate()
    {
        var dir=Directory.CreateTempSubdirectory("factory-gate-");
        try
        {
            using var f=new Fixture();
            f.Host.GateFolder=dir.FullName;
            string tool=OperatingSystem.IsWindows()?"python":"python3";
            var gate=new Node("q","quality",0,0,Program:tool,Arguments:["-c",
                "import os,sys,time;open('calls','a').write('x');time.sleep(.15);print('check');sys.exit(0 if os.path.exists('ok') else 23)"]);
            var graph=new Graph(1,1,[new("s","start",0,0),gate,new("e","end",0,0)],
                [new("s","next","q"),new("q","pass","e")]);
            f.Id=f.Engine.Start("p",graph,"Werkzeugtest",[]).Id;
            using(var lease=f.Store.TryCheckoutLease(dir.FullName))
            {
                Check(lease!=null,"Test benötigt Checkout-Sperre");
                await f.Engine.Tick(f.Id);
                Check(f.Run.Phase=="ready" && f.Run.GateExecutions.Count==0,"Belegter Checkout wartet ohne Start");
            }
            await f.Until("failed");
            Check(f.Run.Node=="q" && f.Run.GateExecutions.Single().Result?.ExitCode==23 && f.Run.GateExecutions[0].Directory==dir.FullName,
                "Exit-Code und Checkout bei Fehler");
            File.WriteAllText(Path.Combine(dir.FullName,"ok"),"");
            f.Engine.Resume(f.Id,f.Run.Revision);
            await Task.WhenAll(f.Engine.Tick(f.Id),f.Engine.Tick(f.Id));
            Check(f.Run.Status=="done" && f.Run.GateExecutions.Count==2 && f.Run.GateExecutions[1].Result?.Stdout.Trim()=="check" &&
                File.ReadAllText(Path.Combine(dir.FullName,"calls"))=="xx" && f.Host.Actors.Count==0,"Erfolg und konkurrierender Tick");
            File.Delete(Path.Combine(dir.FullName,"ok"));
            f.Start(graph with {Edges=[..graph.Edges,new("q","fail","q")]});
            await f.Until("limit"); Check(f.Run.Round==1 && f.Run.GateExecutions.Count==2,"Begrenzte Fehlerkante");
            File.WriteAllText(Path.Combine(dir.FullName,"ok"),"");
            f.Engine.Resume(f.Id,f.Run.Revision); await f.Until("done");
            Check(f.Run.GateExecutions.Last().Result?.ExitCode==0,"Fortsetzung am Rundenlimit");
            f.Start(graph);
            var interrupted=f.Run; interrupted.Phase="executing"; f.Store.Write(interrupted);
            await f.Until("failed"); Check(f.Run.GateExecutions.Count==0,"Unbelegten Aufruf nicht wiederholen");
            f.Start(graph with {Nodes=[graph.Nodes[0],gate with {Program=Path.Combine(dir.FullName,"missing-tool")},graph.Nodes[2]],
                Edges=[..graph.Edges,new("q","fail","e")]});
            await f.Until("failed"); Check(f.Run.Node=="q" && f.Run.GateExecutions.Single().Error!=null,"Startfehler ist kein Toolurteil");
            var failure=f.Run;
            Check(failure.DisplayReason("en")!.StartsWith("Could not start") &&
                failure.GateExecutions.Single().Display("en").Error==failure.DisplayReason("en") &&
                failure.History[^1].Display("en").Detail==failure.DisplayReason("en"),"Tool launch diagnostics follow display language");
        }
        finally {dir.Delete(true);}
    }

    private static async Task ElsaModelSessions()
    {
        var graph = JsonSerializer.Deserialize<Graph>(File.ReadAllText("demo/.alta/factory/workflows/modellfolge.json"),Run.Json)!;
        graph = graph with { Nodes = graph.Nodes.Reverse().ToArray() };
        var profiles = new Profile[]{new("default","Briefing","Memory")};
        using var f = new Fixture();
        string bookmark;
        await using (var runtime = EmbeddedElsa.Create())
        {
            var engine = new Engine(f.Store,f.Host,runtime,"desktop");
            f.Id = engine.Start("project",graph,"Schreibe einen Entwurf",profiles).Id;
            using var stopped = new CancellationTokenSource();
            stopped.Cancel();
            try { await engine.Tick(f.Id,stopped.Token); throw new Exception("Abbruch erwartet"); }
            catch (OperationCanceledException) { }
            Check(f.Run is {Status:"active",Phase:"elsa-start"},"Shutdown muss den Start wiederaufnehmbar lassen");
            await engine.Tick(f.Id);
            bookmark = f.Run.ElsaBookmark!;
            Check(bookmark!=null && f.Run.Node=="entwurf" && f.Host.Actors.Count==0,"Bookmark vor Sessionstart persistieren");
            await engine.Tick(f.Id);
            await engine.Tick(f.Id);
            Check(f.Run is {Phase:"waiting",Turn:"turn-1"} && f.Host.Messages.Count==1,"Ersten Versand belegen");
        }
        await using var reloaded = EmbeddedElsa.Create();
        var resumed = new Engine(f.Store,f.Host,reloaded,"desktop");
        var other = new Engine(f.Store,f.Host,reloaded,"anderer-host");
        var revision = f.Run.Revision;
        try { await other.Tick(f.Id); throw new Exception("Falscher Host akzeptiert"); }
        catch (InvalidOperationException) { }
        Check(f.Run.Revision==revision,"Fremder Host darf den Laufzustand nicht ändern");
        await resumed.Tick(f.Id);
        Check(f.Run is {Phase:"elsa-resume",ElsaAnswer:"Antwort 1"} && f.Run.ElsaBookmark==bookmark,"Antwort vor Elsa-Fortsetzung speichern");
        await resumed.Tick(f.Id);
        Check(f.Run.Node=="redaktion" && f.Run.ElsaBookmark!=null && f.Run.ElsaBookmark!=bookmark,"Elsa bestimmt Folgeschritt");
        await resumed.Tick(f.Id);
        await resumed.Tick(f.Id);
        var last=f.Run;
        var session=last.Actor!.Session;
        SessionStep.Block(f.Store,"project",null,session,last.Attempt,"Rückfrage");
        const string answer="""{"result":"Im Gespräch geklärt"}""";
        SessionStep.Complete(f.Store,"project",null,session,last.Attempt,answer);
        f.Host.Working=true;
        await resumed.Tick(f.Id);
        Check(f.Run is {Status:"active",Phase:"elsa-resume"},"Eine aktive Session kann noch im gemeinsamen Worktree arbeiten");
        f.Host.Working=false;
        await resumed.Tick(f.Id);
        Check(SessionStep.Complete(f.Store,"project",null,session,last.Attempt,answer).Replayed,"Bestätigung wiederholbar");
        Reject(()=>SessionStep.Complete(f.Store,"project",null,session,last.Attempt,"""{"result":"zu spät"}"""));
        var done=f.Run;
        using var state=JsonDocument.Parse(done.ElsaState!);
        var output=state.RootElement.GetProperty("output");
        Check(done is {Node:"ende",Status:"done",ElsaBookmark:null,ElsaOutput:"Im Gespräch geklärt"} &&
              output.GetProperty("entwurf").GetString()=="Antwort 1" && output.GetProperty("redaktion").GetString()==done.ElsaOutput,
              "Beide Antworten müssen im abgeschlossenen Elsa-Zustand stehen");
        Check(f.Host.Actors.Count==2 && f.Host.Messages.Count==2 && f.Host.Messages[1].Prompt.Contains("Antwort 1") &&
              done.Sessions.Values.Select(s=>s.Worktree).Distinct().Single()=="/demo/worktree","Genau eine Session und ein Auftrag pro Schritt im gemeinsamen Worktree");
    }

    private static async Task LocalizedRuns()
    {
        const string userText="Auftrag gesendet.";
        var graph=new Graph(1,1,[new("s","start",0,0),
            new("choice","decision",0,0,"factory-review",Mode:"agent",Prompt:userText),new("e","end",0,0)],
            [new("s","next","choice"),new("choice","true","e"),new("choice","false","e")]);

        async Task VerifyLanguage(string locale)
        {
            using var f=new Fixture();
            var request=JsonSerializer.Deserialize<FactoryPlugin.Request>("{\"locale\":\""+locale+"\"}",Run.Json)!;
            using (FactoryLanguage.Use(request.Locale))
            {
                await Task.Yield();
                var invalid=graph with { Nodes=[graph.Nodes[0],graph.Nodes[1] with {Profile=userText},graph.Nodes[2]] };
                string expected=locale=="en" ? $"choice: profile '{userText}' is missing." : $"choice: Profil '{userText}' fehlt.";
                Check(invalid.Errors(Profiles.Select(p=>p.Id)).Contains(expected),"Interpolated request validation");
                f.Id=f.Engine.Start("project",graph,userText,Profiles,baseRef:"main",headRef:"HEAD").Id;
            }

            // A reloaded engine receives the tick in a different request language.
            using var otherRequest=FactoryLanguage.Use(locale=="en"?"de":"en");
            f.Host.Decision=userText;
            await f.Until("invalid");
            var run=f.Run;
            Check(run.Locale==locale && run.Status=="invalid" && run.Task==userText,"Run language survives reload");
            var prompt=f.Host.Messages.Single().Prompt;
            Check(prompt.StartsWith("Factory attempt "+run.Attempt+"\n") && prompt.Contains(userText) &&
                prompt.EndsWith(locale=="en"?"true or false.":"true oder false."),"Prompt language, marker and user input");
            foreach (var display in new[]{"de","en"})
            {
                var view=JsonSerializer.SerializeToElement(FactoryPlugin.DisplayRun(run,display),Run.Json);
                var reason=view.GetProperty("reason").GetString()!;
                Check(reason.StartsWith(display=="en"?"Gateway expects":"Gateway erwartet") && reason.EndsWith(userText),
                    "Gateway reason must translate its own text and preserve the answer");
                var details=view.GetProperty("history").EnumerateArray().Select(e=>e.GetProperty("detail").GetString()).ToArray();
                Check(details[0]==userText && details.Contains(display=="en"?"Task sent.":"Auftrag gesendet.") &&
                    details[^1]==reason && view.GetProperty("task").GetString()==userText,"History provenance");
            }
            SessionStep.Block(f.Store,"project",null,run.Actor!.Session,run.Attempt,userText);
            Check(f.Run.DisplayReason("en")==userText && f.Run.History[^1].Display("en").Detail==userText,
                "User reason supersedes Factory reason even when it matches a translation");

            var legacy=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(f.Run,Run.Json))!.AsObject();
            legacy.Remove("locale");
            foreach (var entry in legacy["history"]!.AsArray()) entry!.AsObject().Remove("detailMessage");
            var restored=legacy.Deserialize<Run>(Run.Json)!;
            Check(restored.Locale=="de" && restored.History[0].Display("en").Detail==userText,"Legacy free text");
        }
        await Task.WhenAll(VerifyLanguage("de"),VerifyLanguage("en"));
    }

    private static async Task AttentionTests()
    {
        using var f=new Fixture();
        f.Host.Response="question";
        f.Start();
        await f.Until("invalid");
        var run=f.Run;
        var entry=AttentionItem.For(run,"en").Single();
        Check(entry.Session==run.Actor!.Session && entry.Reason=="Session reply: Which login page?", "Show the assigned question");
        Check(f.Store.ClaimNotice(run,entry) && !f.Store.ClaimNotice(run,entry),"No duplicate after reopening the store");
        Check(run.Title.Contains(run.Task) && run.Title.Contains(run.Node),"Readable dispatch title");
        SessionStep.Block(f.Store,run.Project,run.Space,entry.Session,run.Attempt,"Which browser?");
        var blocked=f.Run;
        var updated=AttentionItem.For(blocked,"en").Single();
        Check(updated.Reason=="Which browser?" && f.Store.ClaimNotice(blocked,updated),"Notify on a changed blocker");
        Check(!f.Store.ClaimNotice(run,entry with {Reason="stale"}),"Ignore stale revisions");
        SessionStep.Complete(f.Store,run.Project,run.Space,entry.Session,run.Attempt,
            """{"goal":"Fix login","criteria":["Check autofill"],"implementProfile":"factory-implement","reviewProfile":"factory-review"}""");
        Check(!AttentionItem.For(f.Run,"en").Any() && f.Host.Actors.Count==1,"Resolve in the same session");
    }

    public static async Task Main()
    {
        await AttentionTests();
        Console.WriteLine("PASS session clarification, readable titles and durable notification deduplication");
        await LocalizedRuns(); Console.WriteLine("PASS concurrent DE/EN requests, persisted run language and raw history");
        await EmbeddedElsaTests.Run(); Console.WriteLine("PASS eingebettete Elsa-Sequenz, Bookmarks, parallele Instanzen und Reload");
        await ElsaModelSessions(); Console.WriteLine("PASS Elsa mit Modell-Sessions, Ergebnisübergabe und geklärtem Blocker nach Reload");
        await QualityToolTests.Run(); await DeterministicGate(); Console.WriteLine("PASS deterministische Quality Gates, Fehlerkanten, Wiederaufnahme und Prozessausgaben");
        AnalysisTests.Run(); await PoolTests.Run(); Console.WriteLine("PASS Analyse, Poolauswahl, Paketabhängigkeiten und Reviews");
        await IssueStarts(); Console.WriteLine("PASS parallele Issue-Starts, Wiederzustellung, Ziel-SHA und Projektscope");
        LearningTests.Run(); Console.WriteLine("PASS Lernvorschläge, Freigabe und Entwurfskonflikte");
        await BlockedAgentSteps(); Console.WriteLine("PASS Blockieren und Fortsetzen für Planung, Implementierung, Prüfung und Review");
        await ModelProfileRuns(); Console.WriteLine("PASS globale Modellprofile, Umbenennen, Snapshot, Konflikte, Schrittmodell und Altbestände");
        await HostTests.Run(); Console.WriteLine("PASS 4.5.3-JSONL, Projektbindung, Modell, Tier, Worktree- und Turnbelege");
        await GatewayInputTests.Run();
        await Gateways(); Console.WriteLine("PASS Gateway-Regel, striktes Boolean, Turnbindung, Fehlerfälle und Prüfauftrag");
        await Cycle(); Console.WriteLine("PASS Planänderung, konkurrierende Freigaben, Review, Nacharbeit, Abschluss");
        await Errors(); Console.WriteLine("PASS Validierung, Rundenlimit, veraltete/ungültige Ergebnisse, Turnabbruch");
        await VersionAndRace(); Console.WriteLine("PASS verspätetes Ergebnis und geänderte Kante zwischen zwei Läufen");
        await Recovery(); Console.WriteLine("PASS SQLite-Wiederaufnahme, verlorene Start- und Sendebelege, Zuordnung");
    }
}
