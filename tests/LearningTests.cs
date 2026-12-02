using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;

public static class LearningTests
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }

    private static void Conflict(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Expected a stale or out-of-scope proposal operation to fail.");
    }

    private static void UnsafePath(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Unsafe workflow path accepted.");
    }

    private static void NamedDrafts(string dir, Graph graph)
    {
        Learning Open(string name) => new(dir, "project", "space", name);
        var workflows = Path.Combine(dir, ".alta", "factory", "workflows");
        var state = Path.Combine(dir, ".alta", "factory", "state");
        var legacy = Open("import");
        var import = legacy.Read();
        var named = Open("release-2");
        Check(named.Read().Version == "missing", "New workflow inherited import draft");
        named.Save(graph, "missing");
        Check(WorkflowFiles.Names(dir).SequenceEqual(["import", "release-2"]), "Saved workflow IDs missing");

        var run = new Run { Project="project", Space="space", Graph=graph, Profiles=[], Task="Release", Node="plan",
            Workflow="release-2" };
        var id = Learning.Propose(dir,run,"plan","session","attempt","workflow","Grund","Releaseprozess");
        Check(named.Read().Proposals.Single().Id == id && legacy.Read().Proposals.Length == 0,
            "Named run submitted to wrong proposal queue");
        Conflict(()=>legacy.Review(id,true));
        named.Review(id,true);
        Check(named.Read().Graph.Context == "Releaseprozess" && legacy.Read().Version == import.Version,
            "Named approval crossed workflow boundary");

        // Simulate an interrupted write from the pre-workflow schema. Reading another workflow
        // must neither replay it there nor remove it before the default editor recovers it.
        var replacement = JsonSerializer.Serialize(import.Graph with {Context="Wiederhergestellt"},global::Run.Json);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource=Path.Combine(state,"learning.db"), Pooling=false }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT INTO draft_write VALUES(1,'old-approval',$expected,$replacement)";
            cmd.Parameters.AddWithValue("$expected",import.Version);
            cmd.Parameters.AddWithValue("$replacement",replacement);
            cmd.ExecuteNonQuery();
        }
        Check(Open("release-2").Read().Graph.Context == "Releaseprozess" &&
            File.ReadAllText(Path.Combine(workflows,"import.json")) != replacement,
            "Named workflow replayed a legacy pending write");
        Check(new Learning(dir,"project","space").Read().Graph.Context == "Wiederhergestellt",
            "Legacy pending write failed to recover on default workflow");

        foreach (var bad in new[] { "../import", "a/b", @"a\b", "Upper", "a..b", "-x", "x-", "a--b", "x.json", "x\n", "" })
            UnsafePath(()=>Open(bad));
        var external = Directory.CreateTempSubdirectory("factory-outside-").FullName;
        try
        {
            var target = Path.Combine(external,"external.json");
            File.WriteAllText(target,"sentinel");
            File.CreateSymbolicLink(Path.Combine(workflows,"linked.json"),target);
            File.CreateSymbolicLink(Path.Combine(workflows,"dangling.json"),Path.Combine(external,"absent"));
            Check(WorkflowFiles.Names(dir).SequenceEqual(["import","release-2"]), "Listed linked drafts");
            UnsafePath(()=>Open("linked"));
            UnsafePath(()=>Open("dangling"));
            File.CreateSymbolicLink(Path.Combine(state,"learning-linked-db.db"),target);
            UnsafePath(()=>Open("linked-db"));

            Directory.Move(workflows, workflows+"-original");
            Directory.CreateSymbolicLink(workflows,external);
            UnsafePath(()=>named.Read());
            UnsafePath(()=>WorkflowFiles.Names(dir));
            Check(File.ReadAllText(target) == "sentinel" && Directory.GetFiles(external).Length == 1,
                "Modified external path");
        }
        finally { Directory.Delete(external,true); }
    }

    public static void Run()
    {
        var dir = Directory.CreateTempSubdirectory("factory-learning-").FullName;
        try
        {
            Check(WorkflowFiles.Names(dir).Length==0, "Empty project listed a placeholder");
            var manager = new Learning(dir,"project",null);
            manager.Read();
            Check(WorkflowFiles.Names(dir).Length==0,"Opening a canvas created a phantom import");
            var created=Learning.Create(dir,"project",null,"UI prüfen",null);
            var flow=new Learning(dir,"project",null,created);
            Check(created=="ui-prufen" && flow.Read().Graph.DisplayName=="UI prüfen","Named creation");
            Conflict(()=>Learning.Create(dir,"project",null,"UI prüfen",null));
            var before=flow.Read();
            flow.Rename("UI Review",before.Version);
            Conflict(()=>flow.Archive(before.Version));
            flow.Archive(flow.Read().Version);
            Check(WorkflowFiles.Names(dir).Length==0 && WorkflowFiles.Catalog(dir).Single().Archived,"Archive listing");
            Conflict(()=>Learning.Create(dir,"project",null,"UI prüfen",null));
            Conflict(()=>flow.Save(before.Graph,"missing"));
            flow.Restore();
            Check(flow.Read().Graph.DisplayName=="UI Review","Restored name");
            var duplicate=Learning.Create(dir,"project",null,"Mobile UI",flow.Read().Graph);
            new Learning(dir,"project",null,duplicate).Archive(new Learning(dir,"project",null,duplicate).Read().Version);
            flow.Archive(flow.Read().Version);
            var root = Path.Combine(dir, ".alta", "factory");
            var file = Path.Combine(root, "workflows", "import.json");
            var store = new Store(Path.Combine(root, "state"));
            var graph = new Graph(1, 2, [
                new Node("plan","plan",0,0),
                new Node("check","check",20,10,Prompt:"Prüfen"),
                new Node("decision","decision",10,5,Mode:"agent",Prompt:"Prüfen?"),
                new Node("end","end",40,10)], []);
            var run = new Run { Project="project", Space="space", Graph=graph, Profiles=[], Task="Auftrag",
                Node="end", Status="done" };
            store.Write(run);
            Learning Open() => new(dir, run.Project, run.Space);
            var queue = Open();
            string Propose(string step, string scope, string text) =>
                Learning.Propose(dir,run,step,"session","attempt",scope,"Grund",text);
            var original = queue.Read();
            queue.Save(graph,original.Version);
            var saved = queue.Read();
            var stepProposal = Propose("check","step","Browser prüfen");
            var receipts = Enumerable.Range(0,4).AsParallel().Select(i=>Learning.Propose(dir,run,"check","session",
                "attempt","step","Wiederholte Anfrage " + i,"Browser prüfen")).ToArray();
            Check(receipts.All(id=>id==stepProposal),"Duplicate submission returned different receipts");
            var contextProposal = Propose("check","workflow","Projektkontext");
            var pending = Open().Read();
            Check(pending.Proposals.Length==2 && pending.Version==saved.Version,"Proposal did not survive reopen or changed draft");
            var proposal = pending.Proposals.Single(p=>p.Id==stepProposal);
            Check(proposal.StepId=="check" && proposal.Before=="Prüfen" && proposal.After=="Browser prüfen" &&
                proposal.Reason=="Grund" && proposal.RunId==run.Id,"Preview lost source or text");
            foreach (var other in new[] { new Learning(dir,"other","space"), new Learning(dir,"project",null), new Learning(dir,"project","other") })
            {
                Check(other.Read().Proposals.Length==0,"Proposal leaked across scope");
                Conflict(()=>other.Review(stepProposal,true));
                Conflict(()=>other.Review(stepProposal,false));
            }

            // Preserve a direct edit to this version-controlled file, including unknown fields.
            var changed = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            changed["maxRework"] = 7;
            changed["extension"] = "untouched";
            File.WriteAllText(file,changed.ToJsonString());
            queue.Review(stepProposal,true);
            var accepted = Open().Read();
            Check(accepted.Graph.Nodes[1].Prompt=="Browser prüfen" && accepted.Graph.MaxRework==7 &&
                (string?)JsonNode.Parse(File.ReadAllText(file))!["extension"]=="untouched","Approval overwrote unrelated fields");
            Conflict(()=>queue.Save(graph,saved.Version));
            Conflict(()=>queue.WithDraft(saved.Version,()=>throw new Exception("Started from stale editor")));
            Conflict(()=>queue.Review(stepProposal,false));
            Check(Propose("check","step","Browser prüfen")==stepProposal && Open().Read().Proposals.Length==1,
                "Retry reopened accepted proposal");
            queue.Review(contextProposal,false);
            Check(Open().Read().Version==accepted.Version && Open().Read().Proposals.Length==0,"Rejection changed draft");

            var stale = Propose("check","step","Noch genauer prüfen");
            Conflict(()=>queue.Review(stale,true));
            Check(Open().Read().Proposals.Single().Id==stale,"Stale proposal lost");
            queue.Review(stale,false);
            var plan = Propose("plan","step","Schritte begründen");
            queue.Review(plan,true);
            var decision = Propose("decision","step","Sind Änderungen sichtbar?");
            queue.Review(decision,true);
            var context = Propose("plan","workflow","Zukünftiger Kontext");
            queue.Review(context,true);
            var future = Open().Read().Graph;
            Check(future.Context=="Zukünftiger Kontext" && future.Nodes[0].Instructions=="Schritte begründen" &&
                future.Nodes[2].Prompt=="Sind Änderungen sichtbar?","Wrong learning targets");
            Check(JsonSerializer.Serialize(store.Read(run.Id).Graph,global::Run.Json)==JsonSerializer.Serialize(graph,global::Run.Json),
                "Approval mutated a run snapshot");

            var concurrent = Propose("plan","workflow","Anderer Kontext");
            queue.Save(future with { Context=null },queue.Read().Version);
            int succeeded = 0;
            Parallel.ForEach(new[]{true,false},accept=>{
                try { Open().Review(concurrent,accept); Interlocked.Increment(ref succeeded); }
                catch (InvalidOperationException) { }
            });
            Check(succeeded==1 && Open().Read().Proposals.Length==0,"Two decisions committed on one proposal");
            NamedDrafts(dir,graph);
        }
        finally { Directory.Delete(dir,true); }
    }
}
