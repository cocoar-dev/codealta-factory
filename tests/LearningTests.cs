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

    public static void Run()
    {
        var dir = Directory.CreateTempSubdirectory("factory-learning-").FullName;
        try
        {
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
        }
        finally { Directory.Delete(dir,true); }
    }
}
