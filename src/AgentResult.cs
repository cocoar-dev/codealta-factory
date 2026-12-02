using System.Text.Json;

internal static class AgentResult
{
    // Providers sometimes wrap a complete structured result in a single Markdown
    // JSON fence. Keep all attempt, schema and verdict checks on the object inside.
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
