using CodeAlta.Plugins.Abstractions;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using XenoAtom.CommandLine;
using AltaCommand = XenoAtom.CommandLine.Command;

public sealed record GithubIssue(int Number,string Url,string Title,string? Description,string? State,string[] Labels,JsonElement[] Comments);
public sealed record ProjectWorkItem(string Id,string ShortId,string Title,string? Summary,string? Markdown);
internal sealed record StartReceipt(Run Run,bool Reused);

internal static class TargetRepository
{
    internal static string IssueUrl(string origin,int number)
    {
        if (number<1) throw FactoryLanguage.InvalidData("Eine positive GitHub-Issue-Nummer angeben.", "Enter a positive GitHub issue number.");
        var match=Regex.Match(origin.Trim(),@"\A(?:git@github\.com:|https://github\.com/|ssh://git@github\.com/)([a-z0-9._-]+)/([a-z0-9._-]+?)(?:\.git)?/?\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) throw FactoryLanguage.InvalidData("Für einen Issue-Start muss origin auf ein GitHub-Repository zeigen.", "To start from an issue, origin must point to a GitHub repository.");
        return $"https://github.com/{match.Groups[1].Value}/{match.Groups[2].Value}/issues/{number.ToString(CultureInfo.InvariantCulture)}";
    }

    internal static async Task<string> FetchCommit(string directory,string branch,CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(branch) || branch.StartsWith('-') || branch.StartsWith("refs/",StringComparison.Ordinal) || branch=="HEAD")
            throw FactoryLanguage.InvalidData("Den Namen des Zielbranches angeben, beispielsweise main.", "Enter the target branch name, for example main.");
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
        var cmd=new AltaCommand("list",FactoryLanguage.Text("Listet gespeicherte Workflows im Projekt der aufrufenden Session.", "List saved workflows in the calling session's project.")) {new CommandUsage(),new HelpOption()};
        cmd.Add(async (_,_)=>{
            try
            {
                using var language = FactoryLanguage.Use(FactoryLanguage.Host);
                if (context.SourceProjectId is not string project)
                    throw FactoryLanguage.InvalidOperation("factory list in einer Projekt-Session aufrufen.", "Run factory list from a project session.");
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
        string? issue=null, workItemId=null, target=null, baseRef=null, headRef=null;
        bool stdin=false;
        string? locale=null;
        var cmd=new AltaCommand("start",FactoryLanguage.Text("Startet einen gespeicherten Projekt-Workflow für ein GitHub-Issue oder einen Arbeitsauftrag.", "Start a saved project workflow for a GitHub issue or task.")) {new CommandUsage(),new HelpOption()};
        cmd.Add("locale=",FactoryLanguage.Text("Laufsprache: de oder en.", "Run language: de or en."),s=>locale=s);
        cmd.Add("workflow=",FactoryLanguage.Text("Dateiname des Workflows ohne .json (Standard: import).", "Workflow filename without .json (default: import)."),s=>workflow=s??"");
        cmd.Add("work-item=",FactoryLanguage.Text("CodeAlta-Aufgabe: ID oder Kurz-ID im Projekt.", "CodeAlta task ID or short ID in this project."),s=>workItemId=s);
        cmd.Add("issue=",FactoryLanguage.Text("Issue-Nummer im GitHub-Repository des Projekts.", "Issue number in the project's GitHub repository."),s=>issue=s);
        cmd.Add("target-branch=",FactoryLanguage.Text("Zielbranch auf origin. Für Issues standardmäßig der konfigurierte Standardbranch.", "Target branch on origin. For issues this defaults to the configured default branch."),s=>target=s);
        cmd.Add("base-ref=",FactoryLanguage.Text("Lokale PR-Basis für einen expliziten Git-Vergleich.", "Local pull request base for an explicit Git comparison."),s=>baseRef=s);
        cmd.Add("head-ref=",FactoryLanguage.Text("Lokaler PR-Head für einen expliziten Git-Vergleich.", "Local pull request head for an explicit Git comparison."),s=>headRef=s);
        cmd.Add("stdin",FactoryLanguage.Text("Arbeitsauftrag bzw. zusätzliche Aufgabenbeschreibung aus stdin lesen.", "Read the task or additional issue instructions from stdin."),_=>stdin=true);
        cmd.Add(async (_,_)=>{
            try
            {
                using var language = FactoryLanguage.Use(FactoryLanguage.Host);
                if (locale != null && locale is not ("de" or "en"))
                    throw FactoryLanguage.InvalidData("--locale erwartet de oder en.", "--locale expects de or en.");
                using var startLanguage = FactoryLanguage.Use(locale ?? FactoryLanguage.Host);
                if (context.SourceProjectId is not string project || context.SourceSessionId is not string session)
                    throw FactoryLanguage.InvalidOperation("factory start in einer Projekt-Session aufrufen.", "Run factory start from a project session.");
                if (context.HasSourceToolGuardAsync != null && await context.HasSourceToolGuardAsync(context.CancellationToken))
                    throw FactoryLanguage.InvalidOperation("Die Toolfreigaben dieses automatisierten Laufs können nicht an die Factory-Sessions übertragen werden.", "The tool permissions for this automated run cannot be transferred to the Factory sessions.");
                if (context.ResolveSourceCommandRefusalAsync != null &&
                    await context.ResolveSourceCommandRefusalAsync(FactoryLanguage.Text("einen Factory-Workflow starten", "start a Factory workflow"),context.CancellationToken) is string refusal)
                    throw new InvalidOperationException(refusal);
                var token=context.CancellationToken;
                int? number=null;
                if(issue!=null)
                {
                    if(!int.TryParse(issue.TrimStart('#'),NumberStyles.None,CultureInfo.InvariantCulture,out var parsed) || parsed<=0)
                        throw FactoryLanguage.InvalidData("--issue erwartet eine positive Issue-Nummer.", "--issue requires a positive issue number.");
                    number=parsed;
                }
                var space=context.ResolveSourceSpaceIdAsync==null?null:await context.ResolveSourceSpaceIdAsync(token);
                var host=new FactoryHost(Services.Alta,project,token,space);
                var directory=await host.DirectoryPath();
                await host.CheckStartCaller(session);
                var store=new Store(Path.Combine(directory,".alta","factory","state"));
                var request=new Request(Task:stdin?await context.Stdin.ReadToEndAsync(token):null,BaseRef:baseRef,HeadRef:headRef,
                    Workflow:workflow,IssueNumber:number,WorkItemId:workItemId,TargetBranch:target,Locale:FactoryLanguage.Current);
                var receipt=await Launch(directory,project,space,host,store,request,token);
                var run=receipt.Run;
                var args=new List<string>{"canvas","open","factory","--project",project,"--key",run.Id,"--stdin"};
                if(space!=null) args.AddRange(["--space",space]);
                context.Stdout.WriteLine(JsonSerializer.Serialize(new{type="factory.run",runId=run.Id,receipt.Reused,run.Workflow,run.Status,
                    issue=run.Issue?.Url,workItem=run.WorkItem?.Id,run.TargetBranch,run.TargetCommit,open=new{args,stdin=JsonSerializer.Serialize(new{runId=run.Id,run.Workflow},Run.Json)}},Run.Json));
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
        if (File.Exists(files.Archived)) throw FactoryLanguage.InvalidData("Der Workflow ist archiviert.", "The workflow is archived.");
        ProjectWorkItem? workItem=null;
        if(req.WorkItemId is string itemId)
        {
            if(req.IssueNumber!=null) throw FactoryLanguage.InvalidData("Genau eine Auftragsquelle wählen.", "Choose one task source.");
            workItem=await host.ReadWorkItem(itemId.Trim());
            var prior=store.ExistingWorkItem(project,workflow,workItem.Id,space,elsaOwner);
            if(prior!=null)
            {
                Attach(project,space,store);
                return new(prior,true);
            }
            if(string.IsNullOrWhiteSpace(task)) task=$"{workItem.ShortId} · {workItem.Title}";
        }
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
            if(string.IsNullOrEmpty(target)) throw FactoryLanguage.InvalidData("Kein Projekt-Standardbranch konfiguriert. Zielbranch angeben.", "No project default branch is configured. Specify a target branch.");
            task=string.IsNullOrEmpty(task)?FactoryLanguage.Text($"Bearbeite GitHub-Issue #{number}: {issue.Title} ({url}).", $"Work on GitHub issue #{number}: {issue.Title} ({url})."):task;
        }
        if (req.Graph==null && !File.Exists(files.Draft))
            throw FactoryLanguage.InvalidData($"Workflow '{workflow}' fehlt. factory list zeigt die gespeicherten Workflows.", $"Workflow '{workflow}' is missing. Run factory list to see saved workflows.");
        var learning=new Learning(directory,project,space,workflow);
        var snapshot=learning.Read();
        var graph=req.Graph??snapshot.Graph;
        if (graph.Nodes.Length==0) throw FactoryLanguage.InvalidData($"Workflow '{workflow}' enthält keinen gespeicherten Ablauf.", $"Workflow '{workflow}' has no saved steps.");
        if (graph.ToolsOnly && string.IsNullOrWhiteSpace(task)) task=workflow;
        if (string.IsNullOrWhiteSpace(task)) throw FactoryLanguage.InvalidData("Arbeitsauftrag über --stdin oder ein Issue angeben.", "Provide a task via --stdin or specify an issue.");
        if (!string.IsNullOrWhiteSpace(target)) commit=await TargetRepository.FetchCommit(directory,target,token);
        var profiles=graph.ToolsOnly?[]:await host.Profiles(true);
        var presets=new ModelPresetStore(Services.State.GetDirectory(PluginStateScope.User)).List();
        if(graph.UsesElsa) await RegisterElsaProject(project,space,directory,token);
        var engine=new Engine(store,host,elsa,elsaOwner);
        StartReceipt? receipt=null;
        learning.WithDraft(req.Graph==null?snapshot.Version:req.DraftVersion,()=>
            receipt=engine.StartWorkflow(project,graph,task,profiles,space,req.BaseRef,req.HeadRef,presets,workflow,issue,target,commit,workItem));
        Attach(project,space,store);
        return receipt!;
    }
}
