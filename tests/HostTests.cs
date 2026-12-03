using CodeAlta.Plugins.Abstractions;
using System.Text.Json;

internal static class HostTests
{
    private sealed class Transcript : IPluginAltaService
    {
        public readonly Queue<(string[] Args,string[] Rows,string? Input,int Code)> Calls = new();
        private readonly JsonElement fixture = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText("tests/fixtures/4.5.3.json"));
        public void Add(string[] args, string[] rows, string? input=null,int code=0) => Calls.Enqueue((args,rows,input,code));
        public ValueTask<PluginAltaCommandResult> InvokeAsync(IReadOnlyList<string> args,string? stdin=null,
            PluginAltaInvocationOptions? options=null,CancellationToken cancellationToken=default)
        {
            var next=Calls.Dequeue();
            if (!args.SequenceEqual(next.Args) || next.Input!=stdin || options?.SourceProjectId!="project-1" ||
                (args[0]!="project" && options.WorkingDirectory!="/demo"))
                throw new Exception("Abweichender Hostaufruf: "+string.Join(" ",args));
            var header=JsonSerializer.Serialize(new{type="alta.result",exitCode=next.Code,truncated=false});
            return ValueTask.FromResult(new PluginAltaCommandResult {
                ExitCode=next.Code, TranscriptJsonl=string.Join("\n",next.Rows.Select(n=>JsonSerializer.Serialize(fixture.GetProperty(n))).Prepend(header))
            });
        }
    }
    public static async Task Run()
    {
        var api=new Transcript();
        var host=new FactoryHost(api,"project-1",CancellationToken.None,"space-1");
        api.Add(["project","show","project-1"],["project"]);
        if (await host.DirectoryPath()!="/demo") throw new Exception("Projektpfad");
        api.Add(["prompt","list","--project","project-1","--verbose"],["profile"]);
        if ((await host.Profiles(true)).Single().Briefing!="Implement the package.") throw new Exception("Briefing");
        api.Add(["model","list","--detailed"],["catalogModel"]);
        var catalog=(await host.ModelCatalog()).Single();
        if (catalog.Model!="p:m" || !catalog.Efforts.SequenceEqual(["low","high"])) throw new Exception("Modellkatalog");
        api.Add(["task","list","--project","project-1"],["workItem"]);
        var local=(await host.WorkItems()).Single();
        api.Add(["task","show","h474","--project","project-1"],["workItem"]);
        if((await host.ReadWorkItem("h474")).Markdown!="Acceptance criteria" || local.Id!="autofill-h474") throw new Exception("Work item snapshot");
        var issueArgs=new[]{"issue","show","3","--project","project-1","--tracker","github","--kind","issue"};
        const string issueUrl="https://github.com/demo/repo/issues/3";
        api.Add(issueArgs,["sampleIssue"]);
        var issue=await host.ReadIssue(3,issueUrl);
        if(issue.Title!="Test issue" || issue.Comments.Length!=1) throw new Exception("Issue-Startkontext");
        api.Add(issueArgs,["sampleIssue"]);
        try { await host.ReadIssue(3,"https://github.com/demo/other/issues/3"); throw new Exception("Issue-Zuordnung erwartet"); }
        catch(InvalidDataException){}
        var node=new Node("i","implement",0,0,"expert",Tier:"standard");
        api.Add(["session","create","--project","project-1","--prompt-id","expert","--title","Factory test","--space","space-1","--worktree","--tier","standard"],["created"]);
        var actor=await host.Create(node,"Factory test",null);
        api.Add(["session","create","--project","project-1","--prompt-id","expert","--title","pinned","--space","space-1","--worktree","--base","abc123","--tier","standard"],["created"]);
        await host.Create(node,"pinned",null,"abc123");
        foreach(var kind in new[]{"pool-worker","pool-reviewer","analysis"})
        {
            api.Add(["session","create","--project","project-1","--prompt-id","expert","--title",kind,"--space","space-1","--worktree-path","/wt","--no-sub-sessions","--tier","standard"],["created"]);
            await host.Create(node with {Kind=kind},kind,"/wt");
        }
        api.Add(["session","status","s-1"],["busyStatus"]);
        if(!await host.IsWorking("s-1")) throw new Exception("Ein Pool muss auf aktive Turns warten");
        var fixedModel=new ModelPreset("fixed",1,"Prüfen","p:m",null,"high").Apply(node);
        api.Add(["session","create","--project","project-1","--prompt-id","expert","--title","fixed","--space","space-1","--worktree","--model-ref","p:m@high"],["createdHigh"]);
        await host.Create(fixedModel,"fixed",null);
        var tierModel=new ModelPreset("tier",1,"Prüfen",null,"standard","high").Apply(node);
        api.Add(["session","create","--project","project-1","--prompt-id","expert","--title","tier","--space","space-1","--worktree-path","/wt","--tier","standard","--reasoning","high"],["createdHigh"]);
        await host.Create(tierModel,"tier","/wt");
        var legacy=new Run {Project="project-1",Task="legacy",Profiles=[],Graph=new(1,1,[],[]),Node="i"};
        if (await host.LegacySpace(legacy)!="space-1") throw new Exception("Leerer Projektlauf ohne Space");
        legacy.Sessions["implement"]=actor;
        api.Add(["session","status","s-1"],["status"]);
        if (await host.LegacySpace(legacy)!="space-1") throw new Exception("Space des gespeicherten Laufs");
        api.Add(["session","status","s-1"],["status"]);
        await host.CheckActor(node,actor);
        api.Add(["session","send","s-1","--stdin","--no-wait"],["sent"],"Factory attempt abc");
        var turn=await host.Send(actor.Session,"Factory attempt abc");
        api.Add(["session","send","s-1","--stdin","--no-wait"],["detached"],"Factory attempt next");
        if (await host.Send(actor.Session,"Factory attempt next") != null) throw new Exception("Abgekoppelte Übergabe ohne Turn-ID");
        foreach (var (last,expectedId) in new[]{("runningTurn","r-2"),("quotedMarker",(string?)null)})
        {
            api.Add(["session","status","s-1"],["busyStatus"]);
            api.Add(["session","turns","s-1","--last","1"],[last,"turnSummary"]);
            var observed=await host.Observe(actor.Session,"next",null);
            if(observed.Status!="running" || observed.RunId!=expectedId) throw new Exception("Zuordnung eines laufenden Turns");
        }
        foreach (var runId in new[]{turn,null,"old"})
        {
            api.Add(["session","status","s-1"],["status"]);
            api.Add(["session","turns","s-1","--last","1"],["turn","turnSummary"]);
            if (runId!="old") api.Add(["session","report","s-1","--include","result"],["report"]);
            var report=await host.Observe(actor.Session,"abc",runId);
            if (report.Status!=(runId=="old"?"unknown":"completed")) throw new Exception("Turn-Zuordnung");
        }
        foreach (var (answer,latest,expected) in new[]{("booleanReport","turn","completed"),("booleanReport","failedSecondTurn","unknown"),("truncatedBoolean","turn","unknown")})
        {
            api.Add(["session","status","s-1"],["status"]);
            api.Add(["session","turns","s-1","--last","1"],["turn","turnSummary"]);
            api.Add(["session","report","s-1","--include","result"],[answer]);
            if (answer != "truncatedBoolean") api.Add(["session","turns","s-1","--last","1"],[latest,"turnSummary"]);
            if ((await host.Observe(actor.Session,"abc",turn,decision:true)).Status != expected) throw new Exception("Bool-Antwort vollständig und korreliert");
        }
        // The last-turn report in the fixture still belongs to r-1. Once turns shows
        // the failed r-2 (zero assistant messages), reading that report would be wrong.
        foreach (var terminal in new[]{"failedSecondTurn","cancelledSecondTurn"})
        foreach (var receipt in new string?[]{"r-2",null})
        {
            api.Add(["session","status","s-1"],["status"]);
            api.Add(["session","turns","s-1","--last","1"],[terminal,"turnSummary"]);
            var aborted=await host.Observe(actor.Session,"def",receipt);
            if (aborted.Status!="failed" || aborted.RunId!="r-2" || aborted.Answer!=null)
                throw new Exception("Abgebrochener zweiter Turn muss einen neuen technischen Versuch erlauben");
        }
        api.Add(["session","create","--project","project-1","--prompt-id","expert","--title","Factory test","--space","space-1","--worktree-path","/wt","--model-ref","p:m"],["created"]);
        await host.Create(node with {Kind="review",Tier=null,Model="p:m"},"Factory test",actor.Worktree);
        api.Add(["project","show","project-1"],["error"],code:3);
        try { await host.DirectoryPath(); throw new Exception("Hostfehler erwartet"); }
        catch(IOException ex) when (ex.Message.Contains("project.notFound")) {}
        if (api.Calls.Count!=0) throw new Exception("Hostaufruf fehlt");
    }
}
