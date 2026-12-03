using System.Text.Json;

internal static class AgentResult
{
    // Providers sometimes wrap a complete structured result in a single Markdown
    // JSON fence. Keep all attempt, schema and verdict checks on the object inside.
    internal static string? PlainReply(string? response)
    {
        var text=response?.Trim();
        if (string.IsNullOrEmpty(text) || text[0] is '{' or '[' or '`') return null;
        return text.Length <= 2000 ? text : text[..1999] + "…";
    }

    internal static async Task<string?> VerifiedReply(IFactoryHost host,string session,string attempt,string? turn)
    {
        if (turn == null) return null;
        var report=await host.Observe(session,attempt,turn,true);
        return report.Status=="completed" && report.RunId==turn ? PlainReply(report.Answer) : null;
    }

    internal static JsonDocument Parse(string response)
    {
        var text=response.AsSpan().Trim();
        int newline=text.IndexOf('\n');
        if (newline>=0 && text[..newline].TrimEnd().Equals("```json",StringComparison.OrdinalIgnoreCase) &&
            text[(newline+1)..].EndsWith("\n```",StringComparison.Ordinal))
            return JsonDocument.Parse(text[(newline+1)..^3].Trim().ToString());
        return JsonDocument.Parse(response);
    }
}
