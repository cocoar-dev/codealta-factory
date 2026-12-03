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
            Description = new FactoryMessage("Projekt-Workflow starten, einen Agentenschritt anhalten, sein Ergebnis übermitteln oder eine Änderung zur Freigabe vorschlagen.", "Start a project workflow, pause an agent step, submit its result or propose a change for approval.").In(FactoryLanguage.Host),
            Policy = new PluginAltaCommandPolicy { IsMutating = true },
            CreateCommandNode = CreateFactoryCommands
        };
    }

    private AltaCommand CreateFactoryCommands(PluginAltaCommandContext context)
    {
        using var language = FactoryLanguage.Use(FactoryLanguage.Host);
        var root = new AltaCommand("factory",FactoryLanguage.Text("Steuert den Factory-Lauf der aufrufenden Session.", "Control the Factory run of the calling session.")) { new CommandUsage(),new HelpOption() };
        root.Add(ListCommand(context));
        root.Add(StartCommand(context));
        root.Add(Action("decide",FactoryLanguage.Text("Übermittelt die endgültige Ja/Nein-Entscheidung.", "Submit the final yes/no decision.")));
        root.Add(Action("block",FactoryLanguage.Text("Hält den eigenen Schritt für ein Gespräch an.", "Pause the current step for discussion.")));
        root.Add(Action("complete",FactoryLanguage.Text("Übermittelt das geprüfte Schrittergebnis als JSON.", "Submit the verified step result as JSON.")));
        root.Add(Action("propose",FactoryLanguage.Text("Schlägt eine Änderung der Schrittanweisung oder des Workflow-Kontexts vor.", "Propose a change to the step instructions or workflow context.")));
        return root;

        AltaCommand Action(string action,string description)
        {
            string? attempt = null, value = null, reason = null, scope = null;
            bool stdin = false;
            var command = new AltaCommand(action,description) { new CommandUsage(),new HelpOption() };
            command.Add("attempt=", FactoryLanguage.Text("Versuchskennung aus dem Auftrag.", "Attempt ID from the task."), input => attempt = input);
            if (action == "decide") command.Add("value=", FactoryLanguage.Text("Entscheidung: true oder false.", "Decision: true or false."), input => value = input);
            if (action is "block" or "propose") command.Add("reason=", FactoryLanguage.Text("Grund für den Halt oder den Vorschlag.", "Reason for pausing or proposing a change."), input => reason = input);
            if (action == "propose") command.Add("scope=", FactoryLanguage.Text("step oder workflow.", "step or workflow."), input => scope = input);
            if (action is "complete" or "propose") command.Add("stdin",FactoryLanguage.Text("JSON-Ergebnis bzw. vollständiger neuer Text aus der Standardeingabe.", "Read the JSON result or full replacement text from standard input."),_=>stdin=true);
            command.Add(async (_,_) =>
            {
                try
                {
                    using var language = FactoryLanguage.Use(FactoryLanguage.Host);
                    if (context.SourceSessionId is not string session || context.SourceProjectId is not string project)
                        throw FactoryLanguage.InvalidOperation("Eine zugewiesene Agenten-Session muss diesen Befehl aufrufen.", "Run this command from the assigned agent session.");
                    if (!Guid.TryParseExact(attempt,"N",out var attemptId)) throw FactoryLanguage.InvalidData("Gültige Versuchskennung angeben.", "Enter a valid attempt ID.");
                    if (action is "complete" or "propose" && !stdin) throw FactoryLanguage.InvalidData("--stdin angeben.", "Specify --stdin.");
                    var token = context.CancellationToken;
                    string id = attemptId.ToString("N");
                    var space = context.ResolveSourceSpaceIdAsync == null ? null : await context.ResolveSourceSpaceIdAsync(token);
                    var host = new FactoryHost(Services.Alta,project,token,space);
                    var directory = await host.DirectoryPath();
                    var folder = Path.Combine(directory,".alta","factory","state");
                    if (!File.Exists(Path.Combine(folder,"runs.db"))) throw FactoryLanguage.InvalidOperation("Kein Factory-Lauf in diesem Projekt.", "No Factory run in this project.");
                    var store = new Store(folder);
                    object response;
                    if (action == "propose")
                    {
                        if (scope is not ("step" or "workflow") || string.IsNullOrWhiteSpace(reason))
                            throw FactoryLanguage.InvalidData("--scope step oder workflow und --reason angeben.", "Specify --scope step or workflow and --reason.");
                        var owned = SessionStep.Owned(store,project,space,session,id);
                        using var runLanguage = FactoryLanguage.Use(owned.Run.Locale);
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
                        if(action=="block") await NotifyAttention(store,store.Read(receipt.Run),directory,token);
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
        if (value is not ("true" or "false")) throw FactoryLanguage.InvalidData("Gültige Entscheidungen sind true und false.", "Valid decisions are true and false.");
        return SessionStep.Change(store,project,space,session,attempt,(run,step) =>
        {
            var prior = run.History.FirstOrDefault(e=>e.ViaSessionCommand && e.Attempt==attempt && e.Session==session && e.Port is "true" or "false");
            if (prior != null)
            {
                if (prior.Port != value) throw FactoryLanguage.InvalidOperation("Für diesen Versuch wurde bereits anders entschieden.", "A different decision was already submitted for this attempt.");
                return true;
            }
            SessionStep.RequireCurrent(run,session,attempt);
            if (run.Block.Kind != "decision" || run.Block.Mode != "agent" || run.Changes?.Diff == null)
                throw FactoryLanguage.InvalidOperation("Dieser Versuch ist kein Agenten-Gateway mit vollständigem Diff.", "This attempt is not an agent gateway with a complete diff.");
            run.Reason = null;
            run.Follow(value,new FactoryMessage($"Entscheidung aus der Gateway-Session: {value}", $"Decision from the gateway session: {value}"),viaSessionCommand:true);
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
        throw FactoryLanguage.InvalidOperation("Kein zugehöriger Agentenversuch im Projekt und Space dieser Session.", "No matching agent attempt in the project and space of this session.");
    }

    internal static void RequireCurrent(Run run,string session,string attempt)
    {
        if (run.Attempt!=attempt || run.Actor?.Session!=session || !run.Block.UsesAgent ||
            run.Status is not ("active" or "invalid" or "failed" or "blocked") || run.Phase is not ("sending" or "waiting"))
            throw FactoryLanguage.InvalidOperation("Dieser Versuch nimmt von dieser Session kein Ergebnis mehr an.", "This attempt no longer accepts results from this session.");
    }

    internal static SessionDecision.Receipt Change(Store store,string project,string? space,string session,string attempt,Func<Run,string,bool> apply)
    {
        for(int retry=0;;retry++)
        {
            var (run,step)=Owned(store,project,space,session,attempt);
            using var language = FactoryLanguage.Use(run.Locale);
            if (apply(run,step)) return new(run.Id,step,true);
            try { store.Write(run); }
            catch (RevisionConflict) when (retry<3) { continue; }
            return new(run.Id,step,false);
        }
    }

    public static SessionDecision.Receipt Block(Store store,string project,string? space,string session,string attempt,string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw FactoryLanguage.InvalidData("Hindernis angeben.", "Describe the blocker.");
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
        var body=JsonNode.Parse(json) as JsonObject ?? throw FactoryLanguage.InvalidData("Ein JSON-Objekt im Ergebnisformat des Schritts angeben.", "Provide a JSON object in the result format for this step.");
        if (body.ContainsKey("attempt") && body["attempt"]?.GetValue<string>()!=attempt)
            throw FactoryLanguage.InvalidData("Ergebnis gehört zu einem anderen Versuch.", "The result belongs to another attempt.");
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
            if (run.Block.Kind=="decision") throw FactoryLanguage.InvalidOperation("Für ein Gateway factory decide verwenden.", "Use factory decide for a gateway.");
            run.Reason=null;
            Engine.Apply(run,answer,viaSessionCommand:true);
            run.SubmittedResults[attempt]=answer;
            return false;
        });
    }
}
