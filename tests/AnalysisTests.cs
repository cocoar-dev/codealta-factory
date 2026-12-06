using System.Text.Json;

internal static class AnalysisTests
{
    internal static void Run()
    {
        var graph=JsonSerializer.Deserialize<Graph>(File.ReadAllText("demo/.alta/factory/workflows/teamarbeit.json"),global::Run.Json)!;
        string[] profiles=["factory-analysis","factory-ui","factory-data","factory-review","default"];
        var errors=graph.Errors(profiles);
        if(errors.Length>0) throw new Exception(string.Join("\n",errors));
        var run=new Run {Project="p",Graph=graph,Task="Import",Profiles=[],Node="analyse",Attempt="abc"};
        var job=new {id="ui",profile="factory-ui",task="Fehlerpfad prüfen",expected="UI-Befund",dependsOn=Array.Empty<string>(),writes=false};
        Engine.Apply(run,"```json\n"+JsonSerializer.Serialize(new{attempt="abc",summary="UI erforderlich",packages=new[]{job}})+"\n```");
        if(run.Node!="team" || run.Packages?.Single().Profile!="factory-ui" || run.AnalysisSummary!="UI erforderlich")
            throw new Exception("Analyse muss die Liste an den verbundenen Pool übergeben.");
        var unassigned=graph with {Edges=graph.Edges.Select(e=>e.From=="s"?e with {To="team"}:e).ToArray()};
        if(unassigned.Errors(profiles).Length==0) throw new Exception("Pool darf ohne Analyse nicht erreichbar sein.");
        var second=graph with {
            Nodes=[..graph.Nodes,new("pool2","pool",0,0,Members:[new("factory-data")])],
            Edges=[..graph.Edges.Select(e=>e.From=="qualitaet"?e with {To="pool2"}:e),new("pool2","next","e")]
        };
        if(second.Errors(profiles).Length!=0) throw new Exception("Zweite Analyse mit anderem Pool muss gültig sein.");
        var after=graph with { Nodes=[..graph.Nodes,new("test","check",0,0,"factory-review",Prompt:"Tests")],
            Edges=[..graph.Edges.Select(e=>e.From=="syntax"?e with {To="test"}:e),new("test","next","qualitaet")] };
        if(after.Errors(profiles).Length!=0 || after.HasCheckBeforePool()) throw new Exception("Quality Gate nach dem Pool muss den gemeinsamen Worktree verwenden können.");
        FailedGateReachesAnalysis(graph,profiles);
    }

    private static void FailedGateReachesAnalysis(Graph graph,string[] profiles)
    {
        var rework=graph with { Edges=[..graph.Edges,new("syntax","fail","analyse")] };
        var output=new string('.',5000)+"WebKit navigation timeout in checkout.spec.ts";
        var run=new Run {Project="p",Graph=rework,Task="Import",Node="analyse",Attempt="second",
            Profiles=profiles.Select(p=>new Profile(p,"Briefing "+p,"")).ToArray()};
        if(global::Engine.Prompt(run).Contains("failedGate\":{")) throw new Exception("Erste Analyse hat keinen Gate-Beleg.");
        run.GateExecutions.Add(new GateExecution("syntax","old","python3",["-m","py_compile","importer.py"],"/w",DateTimeOffset.UtcNow,5,
            new ToolResult(0,"stale","",false),null));
        run.GateExecutions.Add(new GateExecution("syntax","gate","python3",["-m","py_compile","importer.py"],"/w",DateTimeOffset.UtcNow,5,
            new ToolResult(23,"",output,false),null));
        run.History.Add(new Entry("syntax","fail","gate",null,"python3: exit code 23.",null,null));
        var prompt=global::Engine.Prompt(run);
        if(!prompt.Contains("\"exitCode\":23") || !prompt.Contains("\"py_compile\"") || !prompt.Contains("WebKit navigation timeout") ||
            prompt.Contains(output[..4000]) || !prompt.Contains("\"truncated\":true") || prompt.Contains("stale"))
            throw new Exception("Analyse nach Fehlerkante braucht Kommando, Exit-Code und begrenzte Ausgabe des auslösenden Gates.");
    }
}
