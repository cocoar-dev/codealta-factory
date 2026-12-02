using CodeAlta.Plugins.Abstractions;
using System.Text.Json;

[Plugin("factory", DisplayName = "Factory", Description = "Planfreigabe, Implementierung und Review im Projekt-Canvas.", Icon = "workflow", Version = "0.8.0")]
public sealed partial class FactoryPlugin : PluginBase
{
    private readonly Dictionary<(string,string?),PluginTaskHandle> workers = new();
    private readonly Dictionary<(string,string?),string> failures = new();

    private string? WorkerError(string project,string? space)
    {
        lock (workers) return failures.GetValueOrDefault((project,space));
    }

    // Only hold the host's default session-retention protection while the worker has
    // actionable work. Open/resume/approval wake it after the DB transition commits.
    private void Attach(string project,string? space,Store store)
    {
        var key = (project,space);
        bool Owns(Run r) => r.Project == project && r.Space == space;
        lock (workers)
        {
            if (workers.ContainsKey(key)) return;
            if (!store.List().Any(r => Owns(r) && r.Status is "active" or "uncertain")) return;
            failures.Remove(key);
            workers[key] = Tasks.Run($"factory-{project}-{space}",async token => {
                try
                {
                    var host = new FactoryHost(Services.Alta,project,token,space);
                    await host.DirectoryPath();
                    var engine = new Engine(store,host);
                    var checkedUncertain = new HashSet<(string,string)>();
                    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        Run[] actionable;
                        lock (workers)
                        {
                            actionable = store.List().Where(r => Owns(r) && (r.Status == "active" ||
                                r.Status == "uncertain" && checkedUncertain.Add((r.Id,r.Attempt)))).ToArray();
                            if (actionable.Length == 0) { workers.Remove(key); return; }
                        }
                        foreach (var run in actionable)
                        {
                            token.ThrowIfCancellationRequested();
                            try { await engine.Tick(run.Id); }
                            catch (RevisionConflict) { /* Another instance committed this step. */ }
                        }
                        await timer.WaitForNextTickAsync(token);
                    }
                }
                catch (Exception ex)
                {
                    lock (workers)
                    {
                        workers.Remove(key);
                        if (!token.IsCancellationRequested)
                            failures[key] = "Factory-Worker beendet: "+ex.Message;
                    }
                    throw;
                }
            });
        }
    }
    public record Request(string? Id = null, int Revision = 0, Graph? Graph = null, string? Task = null, bool Approve = false,
        string? Reason = null, string? ImplementProfile = null, string? ReviewProfile = null, string? Session = null, string? BaseRef = null, string? HeadRef = null, ModelPreset? Preset = null,
        string? DraftVersion = null, string? ProposalId = null, string? Workflow = null, int? IssueNumber = null, string? TargetBranch = null);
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
                var engine = new Engine(store,host);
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
                    var workflow=req.Workflow??"import";
                    var learning=new Learning(directory,project,canvas.SpaceId,workflow);
                    string? startedRunId=null;
                    if (req.Id != null)
                    {
                        var target = store.Read(req.Id);
                        if (target.Project != project || target.Space != canvas.SpaceId) throw new InvalidDataException("Projekt oder Space des Laufs stimmt nicht überein.");
                    }
                    var profiles = action is "state" or "save" ? await host.Profiles(false) : null;
                    var modelProfiles = profiles == null ? null : presets.List();
                    switch (action)
                    {
                        case "save":
                            learning.Save(req.Graph!,req.DraftVersion);
                            break;
                        case "accept-proposal": learning.Review(req.ProposalId!,true); break;
                        case "reject-proposal": learning.Review(req.ProposalId!,false); break;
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
                    var snapshot = learning.Read();
                    var graph = snapshot.Graph;
                    return JsonSerializer.SerializeToElement(new { graph, workflow,workflows=WorkflowFiles.Names(directory),startedRunId,draftVersion = snapshot.Version, snapshot.Proposals, migrationErrors, modelProfiles, workerError = WorkerError(project,canvas.SpaceId), profiles = profiles?.Select(p => p.Id),
                        errors = profiles == null ? null : graph.Errors(profiles.Select(p => p.Id),modelProfiles),
                        runs = store.List().Where(r => r.Project == project && r.Space == canvas.SpaceId).Select(r => new { r.Workflow,issue=r.Issue==null?null:new {r.Issue.Number,r.Issue.Url,r.Issue.Title},r.TargetBranch,r.TargetCommit,r.Id,r.Revision,r.Status,r.Phase,r.Node,r.Attempt,r.Plan,r.Reason,r.Round,r.Worktree,
                            actorSession = r.Actor?.Session,r.AnalysisSummary,r.Packages,r.Pool,r.PoolResults,r.Task,r.Candidates,r.Graph,r.History,r.ApprovedRevision,r.Sessions,r.Turn }) },Run.Json);
                }
                foreach (var action in new[]{"state","refresh","restart","save","start","tick","decide","resume","bind","accept-proposal","reject-proposal"})
                    canvas.Rpc.Handle<Request,JsonElement>("factory."+action,(req,_) => Handle(action,req));
                return PluginCanvasView.Html("<p>Factory wird geöffnet …</p>") with { Script = PluginScript.File("ui/factory.js") };
            }
        };
    }
}
