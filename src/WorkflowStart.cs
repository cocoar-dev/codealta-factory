using CodeAlta.Plugins.Abstractions;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using XenoAtom.CommandLine;
using AltaCommand = XenoAtom.CommandLine.Command;

public sealed record GithubIssue(int Number,string Url,string Title,string? Description,string? State,string[] Labels,JsonElement[] Comments);
internal sealed record StartReceipt(Run Run,bool Reused);

internal static class TargetRepository
{
    internal static string IssueUrl(string origin,int number)
    {
        if (number<1) throw new InvalidDataException("Eine positive GitHub-Issue-Nummer angeben.");
        var match=Regex.Match(origin.Trim(),@"\A(?:git@github\.com:|https://github\.com/|ssh://git@github\.com/)([a-z0-9._-]+)/([a-z0-9._-]+?)(?:\.git)?/?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) throw new InvalidDataException("Für einen Issue-Start muss origin auf ein GitHub-Repository zeigen.");
        return $"https://github.com/{match.Groups[1].Value}/{match.Groups[2].Value}/issues/{number.ToString(CultureInfo.InvariantCulture)}";
    }

    internal static async Task<string> FetchCommit(string directory,string branch,CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(branch) || branch.StartsWith('-') || branch.StartsWith("refs/",StringComparison.Ordinal) || branch=="HEAD")
            throw new InvalidDataException("Den Namen des Zielbranches angeben, beispielsweise main.");
        string source = "refs/heads/"+branch, local = "refs/remotes/origin/"+branch;
        await GatewayInput.Git(directory,token,"check-ref-format",source);
        await GatewayInput.Git(directory,token,"fetch","--quiet","--no-tags","--no-recurse-submodules","origin","+"+source+":"+local);
        return GatewayInput.CommitId(await GatewayInput.Git(directory,token,"rev-parse","--verify","--end-of-options",local+"^{commit}"));
    }
}

public sealed partial class FactoryPlugin
{
    private AltaCommand ListCommand(PluginAltaCommandContext context)
    {
        var cmd=new AltaCommand("list","Listet gespeicherte Workflows im Projekt der aufrufenden Session.") {new CommandUsage(),new HelpOption()};
        cmd.Add(async (_,_)=>{
            try
            {
                if (context.SourceProjectId is not string project)
                    throw new InvalidOperationException("factory list in einer Projekt-Session aufrufen.");
                var host=new FactoryHost(Services.Alta,project,context.CancellationToken);
                string directory=await host.DirectoryPath();
                var workflows=WorkflowFiles.Names(directory);
                context.Stdout.WriteLine(JsonSerializer.Serialize(new{type="factory.workflows",project,workflows},Run.Json));
                return 0;
            }
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                context.Stderr.WriteLine(JsonSerializer.Serialize(new{type="factory.list.error",message=ex.Message}));
                return 1;
            }
        });
        return cmd;
    }

    private AltaCommand StartCommand(PluginAltaCommandContext context)
    {
        string workflow="import";
        string? issue=null, target=null, baseRef=null, headRef=null;
        bool stdin=false;
        var cmd=new AltaCommand("start","Startet einen gespeicherten Projekt-Workflow für ein GitHub-Issue oder einen Arbeitsauftrag.") {new CommandUsage(),new HelpOption()};
        cmd.Add("workflow=","Dateiname des Workflows ohne .json (Standard: import).",s=>workflow=s??"");
        cmd.Add("issue=","Issue-Nummer im GitHub-Repository des Projekts.",s=>issue=s);
        cmd.Add("target-branch=","Zielbranch auf origin. Für Issues standardmäßig der konfigurierte Standardbranch.",s=>target=s);
        cmd.Add("base-ref=","Lokale PR-Basis für einen expliziten Git-Vergleich.",s=>baseRef=s);
        cmd.Add("head-ref=","Lokaler PR-Head für einen expliziten Git-Vergleich.",s=>headRef=s);
        cmd.Add("stdin","Arbeitsauftrag bzw. zusätzliche Aufgabenbeschreibung aus stdin lesen.",_=>stdin=true);
        cmd.Add(async (_,_)=>{
            try
            {
                if (context.SourceProjectId is not string project || context.SourceSessionId is not string session)
                    throw new InvalidOperationException("factory start in einer Projekt-Session aufrufen.");
                if (context.HasSourceToolGuardAsync != null && await context.HasSourceToolGuardAsync(context.CancellationToken))
                    throw new InvalidOperationException("Die Toolfreigaben dieses automatisierten Laufs können nicht an die Factory-Sessions übertragen werden.");
                if (context.ResolveSourceCommandRefusalAsync != null &&
                    await context.ResolveSourceCommandRefusalAsync("einen Factory-Workflow starten",context.CancellationToken) is string refusal)
                    throw new InvalidOperationException(refusal);
                var token=context.CancellationToken;
                int? number=null;
                if(issue!=null)
                {
                    if(!int.TryParse(issue.TrimStart('#'),NumberStyles.None,CultureInfo.InvariantCulture,out var parsed) || parsed<=0)
                        throw new InvalidDataException("--issue erwartet eine positive Issue-Nummer.");
                    number=parsed;
                }
                var space=context.ResolveSourceSpaceIdAsync==null?null:await context.ResolveSourceSpaceIdAsync(token);
                var host=new FactoryHost(Services.Alta,project,token,space);
                var directory=await host.DirectoryPath();
                await host.CheckStartCaller(session);
                var store=new Store(Path.Combine(directory,".alta","factory","state"));
                var request=new Request(Task:stdin?await context.Stdin.ReadToEndAsync(token):null,BaseRef:baseRef,HeadRef:headRef,
                    Workflow:workflow,IssueNumber:number,TargetBranch:target);
                var receipt=await Launch(directory,project,space,host,store,request,token);
                var run=receipt.Run;
                var args=new List<string>{"canvas","open","factory","--project",project,"--key",run.Id,"--stdin"};
                if(space!=null) args.AddRange(["--space",space]);
                context.Stdout.WriteLine(JsonSerializer.Serialize(new{type="factory.run",runId=run.Id,receipt.Reused,run.Workflow,run.Status,
                    issue=run.Issue?.Url,run.TargetBranch,run.TargetCommit,open=new{args,stdin=JsonSerializer.Serialize(new{runId=run.Id,run.Workflow},Run.Json)}},Run.Json));
                return 0;
            }
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                context.Stderr.WriteLine(JsonSerializer.Serialize(new{type="factory.start.error",message=ex.Message}));
                return 1;
            }
        });
        return cmd;
    }

    private async Task<StartReceipt> Launch(string directory,string project,string? space,FactoryHost host,Store store,Request req,CancellationToken token)
    {
        var workflow=req.Workflow??"import";
        var files=new WorkflowFiles(directory,workflow);
        string? target=req.TargetBranch?.Trim();
        string? commit=null;
        var task=req.Task?.Trim();
        if (File.Exists(files.Archived)) throw new InvalidDataException("Der Workflow ist archiviert.");
        GithubIssue? issue=null;
        if(req.IssueNumber is int number)
        {
            var origin=await GatewayInput.Git(directory,token,"remote","get-url","origin");
            var url=TargetRepository.IssueUrl(origin,number);
            var prior=store.ExistingIssue(project,workflow,url,space,elsaOwner);
            if(prior!=null)
            {
                Attach(project,space,store);
                return new(prior,true);
            }
            issue=await host.ReadIssue(number,url);
            target=string.IsNullOrEmpty(target)?host.DefaultBranch:target;
            if(string.IsNullOrEmpty(target)) throw new InvalidDataException("Kein Projekt-Standardbranch konfiguriert. Zielbranch angeben.");
            task=string.IsNullOrEmpty(task)?$"Bearbeite GitHub-Issue #{number}: {issue.Title} ({url}).":task;
        }
        if (req.Graph==null && !File.Exists(files.Draft))
            throw new InvalidDataException($"Workflow '{workflow}' fehlt. factory list zeigt die gespeicherten Workflows.");
        var learning=new Learning(directory,project,space,workflow);
        var snapshot=learning.Read();
        var graph=req.Graph??snapshot.Graph;
        if (graph.Nodes.Length==0) throw new InvalidDataException($"Workflow '{workflow}' enthält keinen gespeicherten Ablauf.");
        if (graph.ToolsOnly && string.IsNullOrWhiteSpace(task)) task=workflow;
        if (string.IsNullOrWhiteSpace(task)) throw new InvalidDataException("Arbeitsauftrag über --stdin oder ein Issue angeben.");
        if (!string.IsNullOrWhiteSpace(target)) commit=await TargetRepository.FetchCommit(directory,target,token);
        var profiles=graph.ToolsOnly?[]:await host.Profiles(true);
        var presets=new ModelPresetStore(Services.State.GetDirectory(PluginStateScope.User)).List();
        if(graph.UsesElsa) await RegisterElsaProject(project,space,directory,token);
        var engine=new Engine(store,host,elsa,elsaOwner);
        StartReceipt? receipt=null;
        learning.WithDraft(req.Graph==null?snapshot.Version:req.DraftVersion,()=>
            receipt=engine.StartWorkflow(project,graph,task,profiles,space,req.BaseRef,req.HeadRef,presets,workflow,issue,target,commit));
        Attach(project,space,store);
        return receipt!;
    }
}
