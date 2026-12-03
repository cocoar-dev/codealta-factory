using System.Text.Json;

internal sealed record ReportSection(string Heading,string[] Lines);

internal sealed record CompletionReport(string Title,List<ReportSection> Sections)
{
    internal static string Instructions(bool english) => english
        ? "For the completion report, include relevant optional JSON fields: rootCause, fixLocation (repository/component and local workaround versus upstream fix), upstreamFollowUp, changedFiles, checks (what was observed versus simulated), and missingPrerequisites. Report committed and pushed as booleans only when known."
        : "Für den Abschlussbericht ergänze zutreffende JSON-Felder: rootCause, fixLocation (Repository/Komponente und lokaler Workaround oder Upstream-Fix), upstreamFollowUp, changedFiles, checks (beobachtet oder simuliert) und missingPrerequisites. Gib committed und pushed nur bei bekanntem Stand als Boolean an.";

    internal static Dictionary<string,string[]> Facts(JsonElement result)
    {
        var facts=new Dictionary<string,string[]>();
        foreach(var key in new[]{"rootCause","fixLocation","changedFiles","checks","missingPrerequisites","upstreamFollowUp"})
        {
            if (!result.TryGetProperty(key,out var field)) continue;
            var lines=field.ValueKind switch {
                JsonValueKind.String => new[]{field.GetString()},
                JsonValueKind.Array => field.EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString()).ToArray(),
                _ => []
            };
            var text=lines.OfType<string>().Where(s=>!string.IsNullOrWhiteSpace(s)).ToArray();
            if(text.Length>0) facts.Add(key,text);
        }
        foreach(var key in new[]{"committed","pushed"})
            if(result.TryGetProperty(key,out var field) && field.ValueKind is JsonValueKind.True or JsonValueKind.False)
                facts.Add(key,[field.GetBoolean()?"true":"false"]);
        return facts;
    }

    private static JsonElement? ReadResult(string? json)
    {
        if(string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc=AgentResult.Parse(json);
            return doc.RootElement.ValueKind==JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch(JsonException) { return null; }
    }

    internal static CompletionReport For(Run run,string project,string? space)
    {
        if(run.Project!=project || run.Space!=space || run.Status!="done")
            throw FactoryLanguage.InvalidOperation("Für diesen Lauf ist hier kein Abschlussbericht verfügbar.", "No completion report is available here for this run.");
        string T(string de,string en)=>FactoryLanguage.Text(de,en);
        string title=run.WorkItem is {} work ? $"{work.ShortId} · {work.Title}" :
            run.Issue is {} issue ? $"#{issue.Number} · {issue.Title}" : run.Task.Split('\n',2)[0].Trim();
        var report=new CompletionReport(title,[]);
        void Add(string heading,params string[] lines)
        {
            if(lines.Length>0) report.Sections.Add(new(heading,lines));
        }
        void AddFacts(Dictionary<string,string[]>? facts,string suffix)
        {
            if(facts==null) return;
            foreach(var (key,heading) in new[]{
                ("rootCause",T("Ursache","Root cause")), ("fixLocation",T("Ort und Art des Fixes","Fix location and scope")),
                ("changedFiles",T("Geänderte Dateien","Changed files")), ("checks",T("Vom Agenten gemeldete Prüfungen","Agent-reported checks")),
                ("missingPrerequisites",T("Offene Prüfungen und Voraussetzungen","Outstanding checks and prerequisites")),
                ("upstreamFollowUp",T("Upstream-Nacharbeit","Upstream follow-up"))})
                if(facts.TryGetValue(key,out var lines)) Add(heading+suffix,lines);
            var git=new List<string>();
            foreach(var (key,label) in new[]{("committed","Commit"),("pushed","Push")})
                if(facts.TryGetValue(key,out var value) && value.Length==1)
                    git.Add(label+": "+(value[0]=="true"?T("ja","yes"):T("nein","no")));
            Add(T("Git-Stand laut Agent","Agent-reported Git status")+suffix,git.ToArray());
        }
        Add(T("Workflow","Workflow"),run.Graph.DisplayName ?? run.Workflow);
        if(run.TargetCommit!=null) Add(T("Geprüfte Basis","Base revision"),$"{run.TargetBranch} · {run.TargetCommit}");
        foreach(var item in run.PoolResults)
        {
            var suffix=run.PoolResults.Count>1?" · "+item.Package.Id:"";
            var worker=item.Attempts.LastOrDefault(a=>a.Role=="worker" && a.Phase=="completed");
            if(item.Summary!=null) Add(T("Ergebnis","Outcome")+suffix,item.Summary);
            if(worker!=null)
            {
                var facts=worker.ReportFacts;
                if(facts==null && ReadResult(run.SubmittedResults.GetValueOrDefault(worker.Id)) is {} result)
                    facts=Facts(result);
                AddFacts(facts,suffix);
            }
            if(item.Attempts.LastOrDefault(a=>a.Role=="reviewer" && a.Phase=="completed") is {Summary:{} review})
                Add(T("Paket-Review","Package review")+suffix,review);
        }
        foreach(var entry in run.History.Where(e=>e.Port!=null))
        {
            var kind=run.Graph.Nodes.FirstOrDefault(n=>n.Id==entry.Node)?.Kind;
            if(kind=="implement" && ReadResult(entry.Detail) is {} result)
            {
                if(result.TryGetProperty("summary",out var summary) && summary.ValueKind==JsonValueKind.String)
                    Add(T("Implementierung","Implementation")+" · "+entry.Node,summary.GetString()!);
                AddFacts(Facts(result)," · "+entry.Node);
            }
            if(kind is "check" or "decision") Add(entry.Node,entry.Display(FactoryLanguage.Current).Detail);
            if(kind=="review") Add(T("Review-Urteil","Review verdict")+" · "+entry.Node,entry.Port!);
        }
        if(run.ElsaOutput!=null) Add(T("Modellergebnis","Model output"),run.ElsaOutput);
        if(run.PoolResults.Count==0 && run.AnalysisSummary!=null) Add(T("Analyse","Analysis"),run.AnalysisSummary);
        foreach(var gate in run.GateExecutions)
        {
            var detail=gate.Display(FactoryLanguage.Current);
            string outcome=detail.Error ?? (detail.Result==null?T("Kein Ergebnis","No result"):$"Exit {detail.Result.ExitCode}");
            Add("Quality Gate · "+gate.Node,$"{gate.Program} {string.Join(" ",gate.Arguments)} → {outcome}");
        }
        return report;
    }
}
