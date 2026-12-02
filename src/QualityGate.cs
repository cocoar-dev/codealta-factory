using System.Diagnostics;

public sealed record GateExecution(string Node,string Attempt,string Program,string[] Arguments,string? Directory,
    DateTimeOffset StartedAt,long DurationMs,ToolResult? Result,string? Error);

internal static class QualityGate
{
    internal static async Task<string> ResolveDirectory(string root,Run run,CancellationToken cancellation)
    {
        if (run.Worktree!=null)
        {
            if (!Directory.Exists(run.Worktree)) throw new DirectoryNotFoundException("Arbeitskopie fehlt: "+run.Worktree);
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
            throw new InvalidDataException("Quality-Gate-Worktree gehört nicht zum erwarteten Zielstand.");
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
            Stop(run,"Für den unterbrochenen Toolaufruf fehlt der Abschlussbeleg. Vor einem neuen Versuch den Arbeitsstand prüfen.");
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
            error="Toolausführung abgebrochen.";
        }
        catch (Exception ex) when (ex is not RevisionConflict) { error=ex.Message; }

        run.GateExecutions.Add(new(node.Id,run.Attempt,node.Program!,args,cwd,started,clock.ElapsedMilliseconds,result,error));
        if (error!=null) Stop(run,error);
        else if (result!.ExitCode==0)
        {
            run.Reason=null;
            run.Follow("pass",$"{node.Program}: Exit-Code 0.");
        }
        else
        {
            string reason=$"{node.Program}: Exit-Code {result.ExitCode}.";
            if (!run.Graph.Edges.Any(e=>e.From==node.Id && e.Port=="fail")) Stop(run,reason);
            else
            {
                run.Reason=reason;
                run.Feedback=reason+"\n"+result.Stdout+"\n"+result.Stderr;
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

    private static void Stop(Run run,string reason)
    {
        run.Status="failed";
        run.Phase="finished";
        run.Reason=reason;
        run.Log(reason);
    }
}
