using CodeAlta.Plugins.Abstractions;
using System.Text.Json;

[Plugin("factory", DisplayName = "Factory", Description = "Planfreigabe, Implementierung und Review / Plan approval, implementation and review.", Icon = "workflow", Version = "0.15.0")]
public sealed partial class FactoryPlugin : PluginBase
{
    private readonly Dictionary<(string Project,string? Space,string Run),PluginTaskHandle> workers = new();
    private readonly Dictionary<(string Project,string? Space,string Run),FactoryMessage> failures = new();

    private string? WorkerError(string project,string? space)
    {
        lock (workers)
            return failures.FirstOrDefault(e=>e.Key.Project==project && e.Key.Space==space).Value?.In(FactoryLanguage.Current);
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
                        using var language = FactoryLanguage.Use(run.Locale);
                        var host=new FactoryHost(Services.Alta,project,token,space);
                        // During startup the plugin can activate before the in-process dispatcher.
                        string directory;
                        while(true)
                        {
                            try { directory=await host.DirectoryPath(); break; }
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
                            await NotifyAttention(store,store.Read(run.Id),directory,token);
                            await timer.WaitForNextTickAsync(token);
                        }
                    }
                    catch(Exception ex)
                    {
                        lock(workers)
                        {
                            workers.Remove(key);
                            if(!token.IsCancellationRequested)
                            {
                                var cause=FactoryLanguage.MessageOf(ex);
                                failures[key]=new("Factory-Worker beendet: " + (cause?.De ?? ex.Message),
                                    "Factory worker stopped: " + (cause?.En ?? ex.Message));
                            }
                        }
                        throw;
                    }
                });
            }
        }
    }
    public record Request(string? Id = null, int Revision = 0, Graph? Graph = null, string? Task = null, bool Approve = false,
        string? Reason = null, string? ImplementProfile = null, string? ReviewProfile = null, string? Session = null, string? BaseRef = null, string? HeadRef = null, ModelPreset? Preset = null,
        string? DraftVersion = null, string? ProposalId = null, string? Workflow = null, int? IssueNumber = null, string? TargetBranch = null, string? Name = null, string? Locale = null, string? WorkItemId = null)
    {
        internal Graph RequireGraph() => Graph ?? throw new InvalidDataException(
            FactoryLanguage.Text("Workflow-Entwurf fehlt.", "Workflow draft is missing."));
        internal string RequireRunId() => Id ?? throw new InvalidDataException(
            FactoryLanguage.Text("Lauf-ID fehlt.", "Run ID is missing."));
    }
    internal static object DisplayRun(Run run,string locale) => new
    {
        run.Workflow, attention=AttentionItem.For(run,locale).ToArray(), workItem=run.WorkItem == null ? null : new { run.WorkItem.Id,run.WorkItem.ShortId,run.WorkItem.Title }, issue=run.Issue == null ? null : new { run.Issue.Number,run.Issue.Url,run.Issue.Title },
        run.TargetBranch,run.TargetCommit,runtime=run.Graph.UsesElsa ? "Elsa" : null,run.ElsaOutput,
        run.Id,run.Revision,run.Status,run.Phase,run.Node,run.Attempt,run.Plan,reason=run.DisplayReason(locale),
        run.Round,run.Worktree,actorSession=run.Actor?.Session,run.AnalysisSummary,run.Packages,
        pool=run.Pool == null ? null : run.Pool with { Items=run.Pool.Items.Select(i=>i.Display(locale)).ToList() },
        poolResults=run.PoolResults.Select(i=>i.Display(locale)),gateExecutions=run.GateExecutions.Select(g=>g.Display(locale)),
        run.Task,run.Candidates,run.Graph,history=run.History.Select(e=>e.Display(locale)),run.ApprovedRevision,run.Sessions,run.Turn
    };

    public override IEnumerable<PluginCanvasContribution> GetCanvases()
    {
        yield return new PluginCanvasContribution {
            Id = "factory", Scope = PluginCanvasScope.Project, Title = "Factory", Icon = "workflow",
            InputSchema = """{"type":"object","properties":{"runId":{"type":"string"},"workflow":{"type":"string"}}}""",
            Open = async (canvas,token) => {
                using var openingLanguage = FactoryLanguage.Use(FactoryLanguage.Host);
                var project = canvas.ProjectId ?? throw FactoryLanguage.InvalidData("Projekt-ID fehlt.", "Project ID is missing.");
                var host = new FactoryHost(Services.Alta,project,canvas.Closed,canvas.SpaceId);
                var directory = await host.DirectoryPath();
                var root = Path.Combine(directory,".alta","factory");
                var store = new Store(Path.Combine(root,"state"));
                var engine = new Engine(store,host,elsa,elsaOwner);
                var migrationErrors = new List<FactoryMessage>();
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
                        {
                            var cause=FactoryLanguage.MessageOf(ex);
                            migrationErrors.Add(new($"Lauf {legacy.Id}: Space-Zuordnung prüfen ({cause?.De ?? ex.Message}).",
                                $"Run {legacy.Id}: check the space assignment ({cause?.En ?? ex.Message})."));
                        }
                    }
                }
                foreach(var pending in store.List().Where(r=>r.Project==project && r.Space==canvas.SpaceId &&
                    (!r.Graph.UsesElsa || r.ElsaOwner==elsaOwner) && AttentionItem.For(r,r.Locale).Any()))
                    await RestoreAttention(store,host,pending,directory,canvas.Closed);
                Attach(project,canvas.SpaceId,store);
                var presets = new ModelPresetStore(Services.State.GetDirectory(PluginStateScope.User));
                void Rpc<T>(string method, Func<Request,ValueTask<T>> invoke)
                {
                    canvas.Rpc.Handle<Request,T>("factory." + method,async (request,_) =>
                    {
                        using var language = FactoryLanguage.Use(request.Locale);
                        return await invoke(request);
                    });
                }
                Rpc<ModelPreset[]>("model-profiles",_ => ValueTask.FromResult(presets.List()));
                Rpc<ModelPreset[]>("model-profile-save",req =>
                {
                    presets.Save(req.Preset ?? throw FactoryLanguage.InvalidData("Modellprofil fehlt.", "Model profile is missing."));
                    return ValueTask.FromResult(presets.List());
                });
                Rpc<ModelPreset[]>("model-profile-delete",req =>
                {
                    presets.Delete(req.Id ?? throw FactoryLanguage.InvalidData("Modellprofil-ID fehlt.", "Model profile ID is missing."),req.Revision);
                    return ValueTask.FromResult(presets.List());
                });
                Rpc<CompletionReport>("report",req => ValueTask.FromResult(CompletionReport.For(store.Read(req.RequireRunId()),project,canvas.SpaceId)));
                Rpc<ProjectWorkItem[]>("work-items",async _ => await host.WorkItems());
                Rpc<FactoryHost.CatalogModel[]>("model-catalog",async _ => await host.ModelCatalog());
                Rpc<string[]>("validate",async req =>
                    req.RequireGraph().Errors((await host.Profiles(false)).Select(p => p.Id),presets.List()));
                async ValueTask<JsonElement> Handle(string action,Request req)
                {
                    var workflow=req.Workflow;
                    Learning Selected() => new(directory,project,canvas.SpaceId,
                        workflow ?? throw FactoryLanguage.InvalidOperation("Zuerst einen Workflow wählen.", "Select a workflow first."));
                    string? startedRunId=null;
                    if (req.Id != null)
                    {
                        var target = store.Read(req.Id);
                        if(target.Graph.UsesElsa && target.ElsaOwner!=elsaOwner) throw FactoryLanguage.InvalidOperation("Der Elsa-Lauf gehört zu einer anderen CodeAlta-Instanz.", "This Elsa run belongs to another CodeAlta instance.");
                        if (target.Project != project || target.Space != canvas.SpaceId) throw FactoryLanguage.InvalidData("Projekt oder Space des Laufs stimmt nicht überein.", "The run belongs to a different project or space.");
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
                            Selected().Save(req.RequireGraph(),req.DraftVersion);
                            break;
                        case "accept-proposal": Selected().Review(req.ProposalId!,true); break;
                        case "reject-proposal": Selected().Review(req.ProposalId!,false); break;
                        case "start":
                            startedRunId=(await Launch(directory,project,canvas.SpaceId,host,store,req,canvas.Closed)).Run.Id;
                            break;
                        case "tick":
                            await engine.Tick(req.RequireRunId());
                            await NotifyAttention(store,store.Read(req.RequireRunId()),directory,canvas.Closed);
                            break;
                        case "bind": await engine.Bind(req.RequireRunId(),req.Revision,req.Session!); break;
                        case "resume": engine.Resume(req.RequireRunId(),req.Revision); break;
                        case "decide": engine.Decide(req.RequireRunId(),req.Revision,req.Approve,req.Reason,req.ImplementProfile,req.ReviewProfile); break;
                    }
                    if (action is "decide" or "resume" or "bind" or "restart" or "tick")
                        Attach(project,canvas.SpaceId,store);
                    var catalog = WorkflowFiles.Catalog(directory);
                    var workflows = catalog.Where(item => !item.Archived).Select(item => item.Id).ToArray();
                    if (workflow == null || !workflows.Contains(workflow))
                        workflow = workflows.Contains("import") ? "import" : workflows.FirstOrDefault();
                    var snapshot = workflow == null ? null : Selected().Read();
                    var graph = snapshot?.Graph;
                    return JsonSerializer.SerializeToElement(new { graph, workflow,workflows,catalog,startedRunId,draftVersion = snapshot?.Version, proposals = snapshot?.Proposals ?? [], migrationErrors=migrationErrors.Select(m => m.In(FactoryLanguage.Current)), modelProfiles, workerError = WorkerError(project,canvas.SpaceId), profiles = profiles?.Select(p => p.Id),
                        errors = profiles == null ? null : graph?.Errors(profiles.Select(p => p.Id),modelProfiles),
                        runs = store.List().Where(r => r.Project == project && r.Space == canvas.SpaceId).Select(r => DisplayRun(r,FactoryLanguage.Current)) },Run.Json);
                }
                foreach (var action in new[]{"state","refresh","restart","create","rename","archive","restore","save","start","tick","decide","resume","bind","accept-proposal","reject-proposal"})
                    Rpc<JsonElement>(action,req => Handle(action,req));
                return PluginCanvasView.Html("<p>Factory …</p>") with { Script = PluginScript.File("ui/factory.js") };
            }
        };
    }
}
