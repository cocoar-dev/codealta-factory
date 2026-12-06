using System.Diagnostics;

public sealed record GateExecution(string Node,string Attempt,string Program,string[] Arguments,string? Directory,
    DateTimeOffset StartedAt,long DurationMs,ToolResult? Result,string? Error)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FactoryMessage? ErrorMessage { get; init; }
    internal GateExecution Display(string locale) => ErrorMessage == null ? this : this with { Error=ErrorMessage.In(locale), ErrorMessage=null };
}

internal static class QualityGate
{
    internal static async Task<string> ResolveDirectory(string root,Run run,CancellationToken cancellation)
    {
        if (run.Worktree!=null)
        {
            if (!Directory.Exists(run.Worktree)) throw new FactoryMessage("Arbeitskopie fehlt: " + run.Worktree,
                "Worktree missing: " + run.Worktree).AsException(m=>new DirectoryNotFoundException(m));
            return run.Worktree;
        }
        var commit=run.Changes?.HeadCommit ?? run.TargetCommit;
        if (commit==null && !string.IsNullOrWhiteSpace(run.BaseRef) && !string.IsNullOrWhiteSpace(run.HeadRef))
            commit=GatewayInput.CommitId(await GatewayInput.Git(root,cancellation,"rev-parse","--verify","--end-of-options",run.HeadRef+"^{commit}"));
        if (commit==null) return root;

        var checkout=Path.Combine(root,".alta","factory","state","worktrees",Guid.ParseExact(run.Id,"N").ToString("N"));
        if (!Directory.Exists(checkout))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(checkout)!);
            await GatewayInput.Git(root,cancellation,"worktree","add","--quiet","--detach",checkout,commit);
        }
        // A restart can leave the checkout on disk before its path reached SQLite.
        var common=await GatewayInput.Git(root,cancellation,"rev-parse","--path-format=absolute","--git-common-dir");
        if (!File.Exists(Path.Combine(checkout,".git")) ||
            await GatewayInput.Git(checkout,cancellation,"rev-parse","--path-format=absolute","--git-common-dir")!=common ||
            GatewayInput.CommitId(await GatewayInput.Git(checkout,cancellation,"rev-parse","HEAD"))!=commit)
            throw FactoryLanguage.InvalidData("Quality-Gate-Worktree gehört nicht zum erwarteten Zielstand.", "The quality gate worktree does not match the expected target revision.");
        run.Worktree=checkout;
        return checkout;
    }

    internal static async Task Tick(Store store,IFactoryHost host,Run run,CancellationToken token)
    {
        using var lease=store.TryGateLease(run.Id);
        if (lease==null) return;
        // A different worker may have finished between reading the run and taking the lease.
        if (store.Read(run.Id).Revision!=run.Revision) return;
        if (run.Phase=="executing")
        {
            run.SetReason(new("Für den unterbrochenen Toolaufruf fehlt der Abschlussbeleg. Vor einem neuen Versuch den Arbeitsstand prüfen.",
                "The interrupted tool call has no completion receipt. Check the worktree before retrying."));
            Stop(run);
            store.Write(run);
            return;
        }
        var node=run.Block;
        var started=DateTimeOffset.UtcNow;
        var clock=Stopwatch.StartNew();
        var args=node.Arguments ?? [];
        string? cwd=null;
        ToolResult? result=null;
        string? error=null;
        try
        {
            cwd=await host.GateDirectory(run,token);
            // Separate runs may address the same project checkout. Avoid two tools
            // restoring/building/formatting it concurrently.
            using var checkoutLease=store.TryCheckoutLease(cwd);
            if (checkoutLease==null) return;
            run.Phase="executing";
            store.Write(run);
            result=await QualityTool.ExecuteAsync(cwd,node.Program!,args,node.TimeoutSeconds,token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            run.SetReason(new("Toolausführung abgebrochen.", "Tool execution cancelled."));
            error=run.Reason;
        }
        catch (Exception ex) when (ex is not RevisionConflict) { error=ex.Message; run.SetReason(error,FactoryLanguage.MessageOf(ex)); }

        run.GateExecutions.Add(new GateExecution(node.Id,run.Attempt,node.Program!,args,cwd,started,clock.ElapsedMilliseconds,result,error)
            { ErrorMessage = error == null ? null : run.ReasonMessage });
        if (error!=null) Stop(run);
        else if (result!.ExitCode==0)
        {
            run.Reason=null;
            run.Follow("pass",ExitMessage(node.Program!,0));
        }
        else
        {
            var reason=ExitMessage(node.Program!,result.ExitCode);
            run.SetReason(reason);
            if (!run.Graph.Edges.Any(e=>e.From==node.Id && e.Port=="fail")) Stop(run);
            else
            {
                run.Feedback=run.Reason+"\n"+result.Stdout+"\n"+result.Stderr;
                if (run.Round>=run.Graph.MaxRework+run.AllowedExtra)
                {
                    run.Status="limit";
                    run.Phase="finished";
                    run.Log(reason);
                }
                else
                {
                    run.Round++;
                    run.Follow("fail",reason);
                }
            }
        }
        store.Write(run);
    }

    private const int EvidenceChars = 4000;

    // An analysis reached over a gate's fail edge gets that gate's evidence as data, so it
    // need not guess which command failed and why.
    internal static object? FailureEvidence(Run run)
    {
        var arrival=run.History.LastOrDefault(e=>e.Port!=null);
        if (arrival?.Port!="fail") return null;
        var execution=run.GateExecutions.LastOrDefault(g=>g.Node==arrival.Node && g.Attempt==arrival.Attempt);
        if (execution?.Result is not {} result) return null;
        var (stdout,stdoutCut)=Tail(result.Stdout);
        var (stderr,stderrCut)=Tail(result.Stderr);
        return new { gate=execution.Node, execution.Program, execution.Arguments, result.ExitCode, stdout, stderr,
            truncated=result.Truncated || stdoutCut || stderrCut };
    }

    private static (string Text,bool Cut) Tail(string text) =>
        text.Length<=EvidenceChars ? (text,false) : (text[^EvidenceChars..],true);

    private static FactoryMessage ExitMessage(string program,int code) =>
        new($"{program}: Exit-Code {code}.", $"{program}: exit code {code}.");

    private static void Stop(Run run)
    {
        run.Status="failed";
        run.Phase="finished";
        run.LogReason();
    }
}
