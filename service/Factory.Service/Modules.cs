using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Cocoar.JsEval;
using Factory.Contracts;

namespace Factory.Service;

public sealed record CliResult(int ExitCode, string Stdout, string Stderr);

public static class Cli
{
    private const int Limit = 256 * 1024;

    // Runs a command line through the shell of the system, in the folder of the project.
    public static async Task<CliResult> RunAsync(string directory, string command, CancellationToken cancellation)
    {
        var start = OperatingSystem.IsWindows() ? new ProcessStartInfo("cmd.exe") : new ProcessStartInfo("/bin/sh");
        start.ArgumentList.Add(OperatingSystem.IsWindows() ? "/c" : "-c");
        start.ArgumentList.Add(command);
        start.WorkingDirectory = directory;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.RedirectStandardInput = true;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The shell did not start.");
        process.StandardInput.Close();
        var stdout = Tail(process.StandardOutput, cancellation);
        var stderr = Tail(process.StandardError, cancellation);
        try { await process.WaitForExitAsync(cancellation); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        return new CliResult(process.ExitCode, await stdout, await stderr);
    }

    // Keeps the end of a stream: a long log must not fill the database.
    private static async Task<string> Tail(StreamReader reader, CancellationToken cancellation)
    {
        var text = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = await reader.ReadAsync(buffer, cancellation)) > 0)
        {
            text.Append(buffer, 0, read);
            if (text.Length > 2 * Limit) text.Remove(0, text.Length - Limit);
        }
        if (text.Length > Limit) text.Remove(0, text.Length - Limit);
        return text.ToString();
    }
}

// import * as cli from 'cli'
public sealed class CliModule(BlockContext block) : IJsModule
{
    [Description("Runs a command line through the shell, in the folder of the project. A command that has a result is not run again after a restart of the service.")]
    public Task<CliResult> Run(string command) =>
        block.Recorded("cli.run", command, _ => Cli.RunAsync(block.Directory, command, block.Cancellation));
}

public sealed record AgentAnswer(string? Text, string? NeedsInput);

// import * as agent from 'agent'
public sealed class AgentModule(BlockContext block) : IJsModule
{
    internal const string NeedsInputMarker = "NEEDS_INPUT:";
    private const string Contract =
        "\n\nIf you cannot do this without an answer from the person, do nothing else and reply with exactly one line: " +
        NeedsInputMarker + " <your question>";

    // Gives a prompt to an agent of CodeAlta. The answer is its text, or the question it needs answered first.
    // options: { profile, tier }. A parameter of type object would be handed the script's own value, not its content.
    [Description("Gives a prompt to an agent of CodeAlta. options: { profile?: string, tier?: \"quick\" | \"standard\" | \"complex\" }. The answer has text, or needsInput with the question the agent needs answered first.")]
    public Task<AgentAnswer> Ask(string prompt, IDictionary<string, object?>? options = null)
    {
        string? Setting(string name) => options?.FirstOrDefault(s => string.Equals(s.Key, name, StringComparison.OrdinalIgnoreCase)).Value?.ToString();
        var profile = Setting("profile");
        var tier = Setting("tier");
        return block.Recorded("agent.ask", JsonSerializer.Serialize(new { prompt, profile, tier }), async key =>
        {
            var id = key.Replace('/', '-');
            var result = await block.Agents.Ask(new AgentRequest(id, block.Project, "Factory " + id, prompt + Contract, profile, tier), block.Connection)
                .WaitAsync(block.Cancellation);
            if (!result.Ok) throw new InvalidOperationException("The agent turn failed: " + (result.Error ?? "no reason given"));
            return Answer(result.Text ?? "");
        }, resumable: true);
    }

    internal static AgentAnswer Answer(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim().Trim('`', '*')).FirstOrDefault(l => l.StartsWith(NeedsInputMarker, StringComparison.Ordinal));
        return line == null ? new AgentAnswer(text, null) : new AgentAnswer(null, line[NeedsInputMarker.Length..].Trim());
    }
}

// import * as run from 'run'
public sealed class RunModule(BlockContext block, IScriptEngine engine) : IJsModule
{
    [Description("The id of the run.")]
    public string Id => block.Execution.RunId;
    [Description("The task the run was started with.")]
    public string Task => block.Task;
    public string Project => block.Project;
    [Description("The folder of the project.")]
    public string Directory => block.Directory;
    [Description("The latest output of every block that is done, by block id.")]
    public object? Outputs => engine.JsonParse("{" + string.Join(",", block.Outputs.Select(o => JsonSerializer.Serialize(o.Key) + ":" + o.Value)) + "}");
}
