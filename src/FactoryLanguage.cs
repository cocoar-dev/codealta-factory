using System.Globalization;
using System.Threading;

// Each request and each background run has its own execution context, including across awaits.
internal static class FactoryLanguage
{
    private static readonly AsyncLocal<string?> active = new();
    internal static string Current => active.Value ?? "de";
    internal static string Host => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en";
    internal static string Text(string de,string en) => Current == "en" ? en : de;

    // A worker can persist either kind of exception as a run reason. Keep the
    // bilingual template attached only to errors raised by Factory itself.
    internal static InvalidDataException InvalidData(string de,string en) =>
        new(Text(de,en)) { Data = { [typeof(FactoryMessage)] = new FactoryMessage(de,en) } };
    internal static InvalidOperationException InvalidOperation(string de,string en) =>
        new(Text(de,en)) { Data = { [typeof(FactoryMessage)] = new FactoryMessage(de,en) } };
    internal static FactoryMessage? MessageOf(Exception exception) => exception.Data[typeof(FactoryMessage)] as FactoryMessage;

    internal static IDisposable Use(string? locale)
    {
        var scope = new Scope(active.Value);
        active.Value = locale == null || string.Equals(locale,"de",StringComparison.OrdinalIgnoreCase) ? "de" : "en";
        return scope;
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => active.Value = previous;
    }
}

// Only Factory-created messages carry display translations. Raw text in older snapshots,
// agent answers, stderr and user feedback is displayed verbatim.
public sealed record FactoryMessage(string De,string En)
{
    internal T AsException<T>(Func<string,T> create) where T : Exception
    {
        var exception=create(In(FactoryLanguage.Current));
        exception.Data[typeof(FactoryMessage)]=this;
        return exception;
    }
    internal string In(string locale) => locale == "en" ? En : De;
}
