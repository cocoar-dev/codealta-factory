using CodeAlta.Plugins.Abstractions;
using System.Text.Json;
using System.Text.Json.Nodes;
using XenoAtom.CommandLine;
using AltaCommand = XenoAtom.CommandLine.Command;

public sealed partial class FactoryPlugin
{
    public override IEnumerable<PluginAltaCommandContribution> GetAltaCommands()
    {
        yield return new PluginAltaCommandContribution {
            Path = "factory",
            Description = "Projekt-Workflow starten, einen Agentenschritt anhalten, sein Ergebnis übermitteln oder eine Änderung zur Freigabe vorschlagen.",
            Policy = new PluginAltaCommandPolicy { IsMutating = true },
            CreateCommandNode = CreateFactoryCommands
        };
    }

    private AltaCommand CreateFactoryCommands(PluginAltaCommandContext context)
    {
        var root = new AltaCommand("factory","Steuert den Factory-Lauf der aufrufenden Session.") { new CommandUsage(),new HelpOption() };
        root.Add(ListCommand(context));
        root.Add(StartCommand(context));
        root.Add(Action("decide","Übermittelt die endgültige Ja/Nein-Entscheidung."));
        root.Add(Action("block","Hält den eigenen Schritt für ein Gespräch an."));
        root.Add(Action("complete","Übermittelt das geprüfte Schrittergebnis als JSON."));
        root.Add(Action("propose","Schlägt eine Änderung der Schrittanweisung oder des Workflow-Kontexts vor."));
        return root;

        AltaCommand Action(string action,string description)
        {
            string? attempt = null, value = null, reason = null, scope = null;
            bool stdin = false;
            var command = new AltaCommand(action,description) { new CommandUsage(),new HelpOption() };
            command.Add("attempt=", "Versuchskennung aus dem Auftrag.", input => attempt = input);
            if (action == "decide") command.Add("value=", "Entscheidung: true oder false.", input => value = input);
            if (action is "block" or "propose") command.Add("reason=", "Grund für den Halt oder den Vorschlag.", input => reason = input);
            if (action == "propose") command.Add("scope=", "step oder workflow.", input => scope = input);
            if (action is "complete" or "propose") command.Add("stdin","JSON-Ergebnis bzw. vollständiger neuer Text aus der Standardeingabe.",_=>stdin=true);
            command.Add(async (_,_) =>
            {
                try
                {
                    if (context.SourceSessionId is not string session || context.SourceProjectId is not string project)
                        throw new InvalidOperationException("Eine zugewiesene Agenten-Session muss diesen Befehl aufrufen.");
                    if (!Guid.TryParseExact(attempt,"N",out var attemptId)) throw new InvalidDataException("Gültige Versuchskennung angeben.");
                    if (action is "complete" or "propose" && !stdin) throw new InvalidDataException("--stdin angeben.");
                    var token = context.CancellationToken;
                    string id = attemptId.ToString("N");
                    var space = context.ResolveSourceSpaceIdAsync == null ? null : await context.ResolveSourceSpaceIdAsync(token);
                    var host = new FactoryHost(Services.Alta,project,token,space);
                    var directory = await host.DirectoryPath();
                    var folder = Path.Combine(directory,".alta","factory","state");
                    if (!File.Exists(Path.Combine(folder,"runs.db"))) throw new InvalidOperationException("Kein Factory-Lauf in diesem Projekt.");
                    var store = new Store(folder);
                    object response;
                    if (action == "propose")
                    {
                        if (scope is not ("step" or "workflow") || string.IsNullOrWhiteSpace(reason))
                            throw new InvalidDataException("--scope step oder workflow und --reason angeben.");
                        var owned = SessionStep.Owned(store,project,space,session,id);
                        string text = await context.Stdin.ReadToEndAsync(token);
                        var proposal = Learning.Propose(directory,owned.Run,owned.Step,session,id,scope,reason,text);
                        response = new {type="factory.proposal",proposal,run=owned.Run.Id,step=owned.Step,attempt=id};
                    }
                    else
                    {
                        var receipt = action switch {
                            "decide" => SessionDecision.Submit(store,project,space,session,id,value ?? ""),
                            "block" => SessionStep.Block(store,project,space,session,id,reason ?? ""),
                            _ => SessionStep.Complete(store,project,space,session,id,await context.Stdin.ReadToEndAsync(token))
                        };
                        Attach(project,space,store);
                        response = new {type=action=="decide"?"factory.decision":"factory."+action,receipt.Run,receipt.Step,attempt=id,value,receipt.Replayed};
                    }
                    context.Stdout.WriteLine(JsonSerializer.Serialize(response,Run.Json));
                    return 0;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    context.Stderr.WriteLine(JsonSerializer.Serialize(new {type=action=="decide"?"factory.decision.error":"factory."+action+".error",message=ex.Message}));
                    return 1;
                }
            });
            return command;
        }
    }
}

public static class SessionDecision
{
    public sealed record Receipt(string Run,string Step,bool Replayed);
    public static Receipt Submit(Store store,string project,string? space,string session,string attempt,string value)
    {
        if (value is not ("true" or "false")) throw new InvalidDataException("Gültige Entscheidungen sind true und false.");
        return SessionStep.Change(store,project,space,session,attempt,(run,step) =>
        {
            var prior = run.History.FirstOrDefault(e=>e.ViaSessionCommand && e.Attempt==attempt && e.Session==session && e.Port is "true" or "false");
            if (prior != null)
            {
                if (prior.Port != value) throw new InvalidOperationException("Für diesen Versuch wurde bereits anders entschieden.");
                return true;
            }
            SessionStep.RequireCurrent(run,session,attempt);
            if (run.Block.Kind != "decision" || run.Block.Mode != "agent" || run.Changes?.Diff == null)
                throw new InvalidOperationException("Dieser Versuch ist kein Agenten-Gateway mit vollständigem Diff.");
            run.Reason = null;
            run.Follow(value,$"Entscheidung aus der Gateway-Session: {value}",viaSessionCommand:true);
            return false;
        });
    }
}

public static class SessionStep
{
    internal static (Run Run,string Step) Owned(Store store,string project,string? space,string session,string attempt)
    {
        var run = store.FindSessionAttempt(attempt,session);
        if (!string.IsNullOrWhiteSpace(session) && run != null && run.Project==project && run.Space==space)
        {
            if (run.Attempt==attempt && run.Actor?.Session==session && run.Block.UsesAgent)
                return (run,run.Node);
            var package=(run.Pool?.Items ?? []).Concat(run.PoolResults)
                .FirstOrDefault(i=>i.Attempts.Any(a=>a.Id==attempt && a.Session==session));
            if (package!=null) return (run,package.Node);
            var prior=run.History.FirstOrDefault(e=>e.Attempt==attempt && e.Session==session);
            if (prior!=null && run.Graph.Nodes.Any(n=>n.Id==prior.Node && n.UsesAgent)) return (run,prior.Node);
        }
        throw new InvalidOperationException("Kein zugehöriger Agentenversuch im Projekt und Space dieser Session.");
    }

    internal static void RequireCurrent(Run run,string session,string attempt)
    {
        if (run.Attempt!=attempt || run.Actor?.Session!=session || !run.Block.UsesAgent ||
            run.Status is not ("active" or "invalid" or "failed" or "blocked") || run.Phase is not ("sending" or "waiting"))
            throw new InvalidOperationException("Dieser Versuch nimmt von dieser Session kein Ergebnis mehr an.");
    }

    internal static SessionDecision.Receipt Change(Store store,string project,string? space,string session,string attempt,Func<Run,string,bool> apply)
    {
        for(int retry=0;;retry++)
        {
            var (run,step)=Owned(store,project,space,session,attempt);
            if (apply(run,step)) return new(run.Id,step,true);
            try { store.Write(run); }
            catch (RevisionConflict) when (retry<3) { continue; }
            return new(run.Id,step,false);
        }
    }

    public static SessionDecision.Receipt Block(Store store,string project,string? space,string session,string attempt,string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new InvalidDataException("Hindernis angeben.");
        return Change(store,project,space,session,attempt,(run,_)=>{
            if (run.Block.Kind=="pool") return PoolRuntime.FromSession(run,session,attempt,reason,null);
            RequireCurrent(run,session,attempt);
            if (run.Status=="blocked" && run.Reason==reason) return true;
            run.Status="blocked";
            run.Reason=reason;
            run.Log(reason);
            return false;
        });
    }

    public static SessionDecision.Receipt Complete(Store store,string project,string? space,string session,string attempt,string json)
    {
        var body=JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("Ein JSON-Objekt im Ergebnisformat des Schritts angeben.");
        if (body.ContainsKey("attempt") && body["attempt"]?.GetValue<string>()!=attempt)
            throw new InvalidDataException("Ergebnis gehört zu einem anderen Versuch.");
        body["attempt"]=attempt;
        string answer=body.ToJsonString(Run.Json);
        return Change(store,project,space,session,attempt,(run,_)=>{
            if (run.SubmittedResults.TryGetValue(attempt,out var prior) && JsonNode.DeepEquals(body,JsonNode.Parse(prior))) return true;
            if (run.Block.Kind=="pool")
            {
                bool replayed=PoolRuntime.FromSession(run,session,attempt,null,answer);
                run.SubmittedResults[attempt]=answer;
                return replayed;
            }
            RequireCurrent(run,session,attempt);
            if (run.Block.Kind=="decision") throw new InvalidOperationException("Für ein Gateway factory decide verwenden.");
            run.Reason=null;
            Engine.Apply(run,answer,viaSessionCommand:true);
            run.SubmittedResults[attempt]=answer;
            return false;
        });
    }
}
