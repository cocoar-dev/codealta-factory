using CodeAlta.Plugins.Abstractions;

internal sealed record AttentionItem(string Attempt,string Session,string Step,string Status,string? Reason)
{
    internal static IEnumerable<AttentionItem> For(Run run,string locale)
    {
        if (run.Pool != null)
        {
            foreach (var item in run.Pool.Items.Where(i=>i.Status is "blocked" or "invalid"))
                if (item.Attempts.LastOrDefault() is { Session: {} session } attempt)
                    yield return new(attempt.Id,session,$"{run.Block.Label ?? run.Node} · {item.Package.Id} · {attempt.Role}",
                        item.Status,item.ReasonMessage?.In(locale) ?? item.Reason);
        }
        else if (run.Status is "blocked" or "invalid" && run.Actor is {} actor)
            yield return new(run.Attempt,actor.Session,run.Block.Label ?? run.Node,run.Status,run.DisplayReason(locale));
    }
}

public sealed partial class FactoryPlugin
{
    private async Task NotifyAttention(Store store,Run run,string directory,CancellationToken token)
    {
        try
        {
            foreach (var item in AttentionItem.For(run,run.Locale))
            {
                if (!store.ClaimNotice(run,item)) continue;
                string source=run.WorkItem?.ShortId ?? (run.Issue is {} issue ? $"#{issue.Number}" : run.Graph.DisplayName ?? run.Workflow);
                await Ui.NotifyAsync(new PluginNotification {
                    Title=$"{Path.GetFileName(directory)} · {source} · {item.Step}",
                    Body=(run.Locale=="en" ? "Needs input: " : "Klärung nötig: ")+item.Reason,
                    SessionId=item.Session, Tone=PluginNotificationTone.Warning
                },token);
            }
        }
        catch(Exception ex) when (!token.IsCancellationRequested)
        {
            // Notification transport is secondary to the persisted, actionable canvas entry.
            lock(workers) failures[(run.Project,run.Space,run.Id)]=new(
                "Benachrichtigung fehlgeschlagen: "+ex.Message,"Could not deliver notification: "+ex.Message);
        }
    }

    private async Task RestoreAttention(Store store,FactoryHost host,Run run,string directory,CancellationToken token)
    {
        // Releases before 0.14 saved only the parser diagnostic for a plain-text answer.
        if (!run.NamedSessions && run.Status=="invalid" && run.Actor is {} actor && run.ReasonMessage==null &&
            run.Reason?.Contains("BytePositionInLine:",StringComparison.Ordinal)==true)
        {
            try
            {
                var reply=await AgentResult.VerifiedReply(host,actor.Session,run.Attempt,run.Turn);
                if (reply!=null)
                {
                    run.SetReason(new("Antwort aus der Session: "+reply,"Session reply: "+reply));
                    store.Write(run);
                }
            }
            catch(RevisionConflict) { return; }
            catch(IOException) when(!token.IsCancellationRequested) { /* The session can be offline. */ }
        }
        await NotifyAttention(store,run,directory,token);
    }
}
