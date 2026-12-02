using CodeAlta.Plugins.Abstractions;
using System.Text.Json;

[Plugin("factory", DisplayName = "Factory", Description = "Planfreigabe, Implementierung und Review im Projekt-Canvas.", Icon = "workflow", Version = "0.11.0")]
public sealed partial class FactoryPlugin : PluginBase
{
    private readonly Dictionary<(string Project,string? Space,string Run),PluginTaskHandle> workers = new();
    private readonly Dictionary<(string Project,string? Space,string Run),string> failures = new();

    private string? WorkerError(string project,string? space)
    {
        lock (workers)
            return failures.FirstOrDefault(e=>e.Key.Project==project && e.Key.Space==space).Value;
    }

    // A long-running deterministic tool holds its own run, while other runs can
    // still receive session results and advance on their respective worktrees.
    private void Attach(string project,string? space,Store store,bool restoreElsa=false)
    {
        lock (workers)
        {
            foreach (var run in store.List().Where(r=>r.Project==project && r.Space==space && (!restoreElsa || r.Graph.UsesElsa) &&
                (!r.Graph.UsesElsa || r.ElsaOwner==elsaOwner) && r.Status is "active" or "uncertain"))
            {
                var key=(project,space,run.Id);
                if (workers.ContainsKey(key)) continue;
                failures.Remove(key);
                workers[key]=Tasks.Run($"factory-{run.Id}",async token=>{
                    try
                    {
                        var host=new FactoryHost(Services.Alta,project,token,space);
                        // During startup the plugin can activate before the in-process dispatcher.
                        while(true)
                        {
                            try { await host.DirectoryPath(); break; }
                            catch(IOException ex) when (restoreElsa && ex.Message.StartsWith("service.unavailable:",StringComparison.Ordinal))
                            { await Task.Delay(TimeSpan.FromSeconds(1),token); }
                        }
                        var engine=new Engine(store,host,elsa,elsaOwner);
                        var checkedUncertain=new HashSet<string>();
                        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(2));
                        while (true)
                        {
                            token.ThrowIfCancellationRequested();
                            lock(workers)
                            {
                                var current=store.Read(run.Id);
                                if(current.Status!="active" && !(current.Status=="uncertain" && checkedUncertain.Add(current.Attempt)))
                                {
                                    workers.Remove(key);
                                    return;
                                }
                            }
                            try { await engine.Tick(run.Id,token); }
                            catch(RevisionConflict) { /* Another instance committed this step. */ }
                            await timer.WaitForNextTickAsync(token);
                        }
                    }
                    catch(Exception ex)
                    {
                        lock(workers)
                        {
                            workers.Remove(key);
                            if(!token.IsCancellationRequested) failures[key]="Factory-Worker beendet: "+ex.Message;
                        }
                        throw;
                    }
                });
            }
        }
    }
    public record Request(string? Id = null, int Revision = 0, Graph? Graph = null, string? Task = null, bool Approve = false,
        string? Reason = null, string? ImplementProfile = null, string? ReviewProfile = null, string? Session = null, string? BaseRef = null, string? HeadRef = null, ModelPreset? Preset = null,
        string? DraftVersion = null, string? ProposalId = null, string? Workflow = null, int? IssueNumber = null, string? TargetBranch = null, string? Name = null);
    public override IEnumerable<PluginCanvasContribution> GetCanvases()
    {
        yield return new PluginCanvasContribution {
            Id = "factory", Scope = PluginCanvasScope.Project, Title = "Factory", Icon = "workflow",
            InputSchema = """{"type":"object","properties":{"runId":{"type":"string"},"workflow":{"type":"string"}}}""",
            Open = async (canvas,token) => {
                var project = canvas.ProjectId ?? throw new InvalidDataException("Projekt-ID fehlt.");
                var host = new FactoryHost(Services.Alta,project,canvas.Closed,canvas.SpaceId);
                var directory = await host.DirectoryPath();
                var root = Path.Combine(directory,".alta","factory");
                var store = new Store(Path.Combine(root,"state"));
                var engine = new Engine(store,host,elsa,elsaOwner);
                var migrationErrors = new List<string>();
                if (canvas.SpaceId != null)
                {
                    foreach (var legacy in store.List().Where(r => r.Project == project && r.Space == null))
                    {
                        try
                        {
                            legacy.Space = await host.LegacySpace(legacy);
                            store.Write(legacy);
                        }
                        catch (RevisionConflict) { /* Another open tab bound the run. */ }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        { migrationErrors.Add($"Lauf {legacy.Id}: Space-Zuordnung prüfen ({ex.Message})."); }
                    }
                }
                Attach(project,canvas.SpaceId,store);
                var presets = new ModelPresetStore(Services.State.GetDirectory(PluginStateScope.User));
                canvas.Rpc.Handle<Request,ModelPreset[]>("factory.model-profiles",(_,_) => ValueTask.FromResult(presets.List()));
                canvas.Rpc.Handle<Request,ModelPreset[]>("factory.model-profile-save",(req,_) =>
                {
                    presets.Save(req.Preset ?? throw new InvalidDataException("Modellprofil fehlt."));
                    return ValueTask.FromResult(presets.List());
                });
                canvas.Rpc.Handle<Request,ModelPreset[]>("factory.model-profile-delete",(req,_) =>
                {
                    presets.Delete(req.Id ?? throw new InvalidDataException("Modellprofil-ID fehlt."),req.Revision);
                    return ValueTask.FromResult(presets.List());
                });
                canvas.Rpc.Handle<Request,FactoryHost.CatalogModel[]>("factory.model-catalog",async (_,_) => await host.ModelCatalog());
                canvas.Rpc.Handle<Request,string[]>("factory.validate",async (req,_) =>
                    req.Graph!.Errors((await host.Profiles(false)).Select(p => p.Id),presets.List()));
                async ValueTask<JsonElement> Handle(string action,Request req)
                {
                    var workflow=req.Workflow;
                    Learning Selected() => new(directory,project,canvas.SpaceId,
                        workflow ?? throw new InvalidOperationException("Zuerst einen Workflow wählen."));
                    string? startedRunId=null;
                    if (req.Id != null)
                    {
                        var target = store.Read(req.Id);
                        if(target.Graph.UsesElsa && target.ElsaOwner!=elsaOwner) throw new InvalidOperationException("Der Elsa-Lauf gehört zu einer anderen CodeAlta-Instanz.");
                        if (target.Project != project || target.Space != canvas.SpaceId) throw new InvalidDataException("Projekt oder Space des Laufs stimmt nicht überein.");
                    }
                    var profiles = action is "state" or "save" or "create" or "restore" or "archive" ? await host.Profiles(false) : null;
                    var modelProfiles = profiles == null ? null : presets.List();
                    switch (action)
                    {
                        case "create":
                            workflow=Learning.Create(directory,project,canvas.SpaceId,req.Name,req.Graph);
                            break;
                        case "rename": Selected().Rename(req.Name,req.DraftVersion); break;
                        case "archive":
                            Selected().Archive(req.DraftVersion);
                            workflow=null;
                            break;
                        case "restore": Selected().Restore(); break;
                        case "save":
                            Selected().Save(req.Graph!,req.DraftVersion);
                            break;
                        case "accept-proposal": Selected().Review(req.ProposalId!,true); break;
                        case "reject-proposal": Selected().Review(req.ProposalId!,false); break;
                        case "start":
                            startedRunId=(await Launch(directory,project,canvas.SpaceId,host,store,req,canvas.Closed)).Run.Id;
                            break;
                        case "tick": await engine.Tick(req.Id!); break;
                        case "bind": await engine.Bind(req.Id!,req.Revision,req.Session!); break;
                        case "resume": engine.Resume(req.Id!,req.Revision); break;
                        case "decide": engine.Decide(req.Id!,req.Revision,req.Approve,req.Reason,req.ImplementProfile,req.ReviewProfile); break;
                    }
                    if (action is "decide" or "resume" or "bind" or "restart" or "tick")
                        Attach(project,canvas.SpaceId,store);
                    var catalog = WorkflowFiles.Catalog(directory);
                    var workflows = catalog.Where(item => !item.Archived).Select(item => item.Id).ToArray();
                    if (workflow == null || !workflows.Contains(workflow))
                        workflow = workflows.Contains("import") ? "import" : workflows.FirstOrDefault();
                    var snapshot = workflow == null ? null : Selected().Read();
                    var graph = snapshot?.Graph;
                    return JsonSerializer.SerializeToElement(new { graph, workflow,workflows,catalog,startedRunId,draftVersion = snapshot?.Version, proposals = snapshot?.Proposals ?? [], migrationErrors, modelProfiles, workerError = WorkerError(project,canvas.SpaceId), profiles = profiles?.Select(p => p.Id),
                        errors = profiles == null ? null : graph?.Errors(profiles.Select(p => p.Id),modelProfiles),
                        runs = store.List().Where(r => r.Project == project && r.Space == canvas.SpaceId).Select(r => new { r.Workflow,issue=r.Issue==null?null:new {r.Issue.Number,r.Issue.Url,r.Issue.Title},r.TargetBranch,r.TargetCommit,runtime=r.Graph.UsesElsa?"Elsa":null,r.ElsaOutput,r.Id,r.Revision,r.Status,r.Phase,r.Node,r.Attempt,r.Plan,r.Reason,r.Round,r.Worktree,
                            actorSession = r.Actor?.Session,r.AnalysisSummary,r.Packages,r.Pool,r.PoolResults,r.GateExecutions,r.Task,r.Candidates,r.Graph,r.History,r.ApprovedRevision,r.Sessions,r.Turn }) },Run.Json);
                }
                foreach (var action in new[]{"state","refresh","restart","create","rename","archive","restore","save","start","tick","decide","resume","bind","accept-proposal","reject-proposal"})
                    canvas.Rpc.Handle<Request,JsonElement>("factory."+action,(req,_) => Handle(action,req));
                return PluginCanvasView.Html("<p>Factory wird geöffnet …</p>") with { Script = PluginScript.File("ui/factory.js") };
            }
        };
    }
}
