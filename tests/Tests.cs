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
        public string Response = "normal";
        public string? Lose;
        public bool Ambiguous;
        public TaskCompletionSource? HoldNextReport;
        public Task<Created> Create(Node n,string title,string? worktree)
        {
            var a = new Created($"session-{Actors.Count}",n.Kind == "implement" ? "/demo/worktree" : worktree);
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
        public Task CheckActor(Node n, Created a) => Task.CompletedTask;
        public Task<string?> Send(string session,string prompt)
        {
            Messages.Add((session,prompt));
            if (Lose == "send") { Lose = null; throw new IOException("Sendebeleg verloren"); }
            return Task.FromResult<string?>("turn-"+Messages.Count);
        }
        public async Task<Observation> Observe(string session,string requested,string? turn)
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
            var report = Response switch {
                "failed" => new Observation("failed",null,"Provider abgebrochen"),
                "unknown" => new Observation("unknown",null,"Zuordnung prüfen"),
                "running" => new Observation("running",null,null),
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
        public Engine Engine => new(new Store(root),Host);
        public string Id = "";
        public Run Run => new Store(root).Read(Id);
        public void Start(Graph? graph=null) => Id=Engine.Start("project",graph??Graph,"Importpfad",Profiles).Id;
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
    public static async Task Main()
    {
        await HostTests.Run(); Console.WriteLine("PASS 4.5.3-JSONL, Projektbindung, Modell, Tier, Worktree- und Turnbelege");
        await Cycle(); Console.WriteLine("PASS Planänderung, konkurrierende Freigaben, Review, Nacharbeit, Abschluss");
        await Errors(); Console.WriteLine("PASS Validierung, Rundenlimit, veraltete/ungültige Ergebnisse, Turnabbruch");
        await VersionAndRace(); Console.WriteLine("PASS verspätetes Ergebnis und geänderte Kante zwischen zwei Läufen");
        await Recovery(); Console.WriteLine("PASS SQLite-Wiederaufnahme, verlorene Start- und Sendebelege, Zuordnung");
    }
}
