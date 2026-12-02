using System.Text.Json;
using XenoAtom.CommandLine;
using AltaCommand = XenoAtom.CommandLine.Command;

public sealed partial class FactoryPlugin
{
    public override IEnumerable<PluginAltaCommandContribution> GetAltaCommands()
    {
        yield return new PluginAltaCommandContribution {
            Path = "factory decide",
            Description = "Übermittelt die endgültige Ja/Nein-Entscheidung aus der zugewiesenen Gateway-Session.",
            Policy = new PluginAltaCommandPolicy { IsMutating = true },
            CreateCommandNode = CreateDecisionCommand
        };
    }

    private AltaCommand CreateDecisionCommand(PluginAltaCommandContext context)
    {
        string? attempt = null, value = null;
        var root = new AltaCommand("factory","Steuert den Factory-Lauf der aufrufenden Session.") { new CommandUsage(),new HelpOption() };
        var decide = new AltaCommand("decide","Übermittelt das Ergebnis des eigenen Gateway-Versuchs.") { new CommandUsage(),new HelpOption() };
        decide.Add("attempt=", "Versuchskennung aus dem Factory-Auftrag.", input => attempt = input);
        decide.Add("value=", "Endgültige Entscheidung: true oder false.", input => value = input);
        decide.Add(async (_,_) =>
        {
            try
            {
                if (context.SourceSessionId is not string session || context.SourceProjectId is not string project)
                    throw new InvalidOperationException("Eine zugewiesene Agenten-Session muss diesen Befehl aufrufen.");
                if (!Guid.TryParseExact(attempt,"N",out var attemptId) || value is not ("true" or "false"))
                    throw new InvalidDataException("--attempt aus dem Auftrag und --value true oder false angeben.");
                var token = context.CancellationToken;
                var space = context.ResolveSourceSpaceIdAsync == null ? null : await context.ResolveSourceSpaceIdAsync(token);
                var host = new FactoryHost(Services.Alta,project,token,space);
                var folder = Path.Combine(await host.DirectoryPath(),".alta","factory","state");
                if (!File.Exists(Path.Combine(folder,"runs.db"))) throw new InvalidOperationException("Kein Factory-Lauf in diesem Projekt.");
                var store = new Store(folder);
                var receipt = SessionDecision.Submit(store,project,space,session,attemptId.ToString("N"),value);
                Attach(project,space,store);
                context.Stdout.WriteLine(JsonSerializer.Serialize(new {type="factory.decision",receipt.Run,receipt.Step,attempt,value,receipt.Replayed},Run.Json));
                return 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Stderr.WriteLine(JsonSerializer.Serialize(new {type="factory.decision.error",message=ex.Message}));
                return 1;
            }
        });
        root.Add(decide);
        return root;
    }
}

public static class SessionDecision
{
    public sealed record Receipt(string Run,string Step,bool Replayed);

    public static Receipt Submit(Store store,string project,string? space,string session,string attempt,string value)
    {
        if (value is not ("true" or "false")) throw new InvalidDataException("Gültige Entscheidungen sind true und false.");
        for (int retry=0;;retry++)
        {
            var run = store.FindDecisionAttempt(attempt,session);
            if (string.IsNullOrWhiteSpace(session) || run == null || run.Project != project || run.Space != space)
                throw new InvalidOperationException("Kein zugehöriger Gateway-Versuch im Projekt und Space dieser Session.");

            // A reply may be lost after the transition commits. A retry acknowledges the
            // original receipt, including after reload, without dispatching a second step.
            var prior = run.History.FirstOrDefault(e=>e.ViaSessionCommand && e.Attempt==attempt && e.Session==session);
            if (prior != null)
            {
                if (prior.Port != value) throw new InvalidOperationException("Für diesen Versuch wurde bereits anders entschieden.");
                return new(run.Id,prior.Node,true);
            }
            if (run.Attempt != attempt || run.Block.Kind != "decision" || run.Block.Mode != "agent" ||
                run.Actor?.Session != session || run.Changes?.Diff == null ||
                run.Status is not ("active" or "invalid") || run.Phase is not ("waiting" or "sending"))
                throw new InvalidOperationException("Dieser Gateway-Versuch nimmt von dieser Session keine Entscheidung mehr an.");

            string step = run.Node;
            run.Reason = null;
            run.Follow(value,$"Entscheidung aus der Gateway-Session: {value}",viaSessionCommand:true);
            try { store.Write(run); }
            catch (RevisionConflict) when (retry < 3) { continue; }
            return new(run.Id,step,false);
        }
    }
}
