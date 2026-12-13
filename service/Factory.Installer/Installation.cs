using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Factory.Installer;

// Where the Factory goes: the plugin into the plugins of CodeAlta, the service into the bin folder of the Factory's home.
// plugins: $ALTA_PLUGINS, else ~/.alta/plugins; home: $FACTORY_HOME, else ~/.alta/factory, as the plugin reads it.
public sealed record Places(string Plugins, string Home)
{
    public string Plugin => Path.Combine(Plugins, "factory");
    public string Bin => Path.Combine(Home, "bin");

    public static Places FromEnvironment()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new Places(Given("ALTA_PLUGINS") ?? Path.Combine(user, ".alta", "plugins"), Given("FACTORY_HOME") ?? Path.Combine(user, ".alta", "factory"));
    }

    private static string? Given(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
}

public static class Installation
{
    // payload: the folder with plugin/ and service/, as the tool carries them. The plugin folder becomes what the payload
    // has, files that are gone there go here too; so does bin. Nothing else of the home is touched: its database, its
    // workflows and its log stay. A running service keeps the old build (and, on Windows, its files): it is stopped
    // first, and the plugin starts the new one when it needs it.
    public static async Task Install(string payload, Places places, bool pluginOnly, Action<string> say, TimeSpan? wait = null)
    {
        var plugin = Path.Combine(payload, "plugin");
        var service = Path.Combine(payload, "service");
        if (!File.Exists(Path.Combine(plugin, "plugin.cs")) || !pluginOnly && !File.Exists(Path.Combine(service, "Factory.Service.dll")))
            throw new InstallException($"The tool has no plugin or service in {payload}: reinstall it.");

        if (!pluginOnly && await StopService(places.Home, wait ?? TimeSpan.FromSeconds(15)) is { } stopped) say($"Stopped the running Factory service ({stopped}).");
        Mirror(plugin, places.Plugin);
        // File.Copy preserves package timestamps. When they predate the last local build, CodeAlta's
        // incremental build can reuse the old plugin even after reload. Mark the installed sources as new.
        foreach (var source in Directory.EnumerateFiles(places.Plugin, "*.cs"))
            File.SetLastWriteTimeUtc(source, DateTime.UtcNow);
        say($"Installed the plugin to {places.Plugin}.");
        if (pluginOnly) return;
        Mirror(service, places.Bin);
        say($"Installed the Factory service to {places.Bin}.");
    }

    // Asks a running service to end with its token; a process id alone is ended only when that process is the Factory
    // service. Returns the process id of the service it stopped, null when none ran.
    internal static async Task<int?> StopService(string home, TimeSpan wait)
    {
        var path = Path.Combine(home, "service.json");
        if (!File.Exists(path)) return null;
        ServiceFile? file;
        try { file = JsonSerializer.Deserialize<ServiceFile>(File.ReadAllText(path), JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
        if (file is not { ProcessId: > 0 } || Alive(file.ProcessId) is not { } process) return null;
        using (process)
        {
            if (!await AskToStop(file) && !Kill(process)) return null;
            using var timeout = new CancellationTokenSource(wait);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                throw new InstallException($"The Factory service ({file.ProcessId}) did not end; stop it on the settings page of the Factory and run this again.");
            }
            return file.ProcessId;
        }
    }

    private static Process? Alive(int id)
    {
        try
        {
            var process = Process.GetProcessById(id);
            if (!process.HasExited) return process;
            process.Dispose();
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        return null;
    }

    private static async Task<bool> AskToStop(ServiceFile file)
    {
        if (string.IsNullOrEmpty(file.Url) || string.IsNullOrEmpty(file.Token)) return false;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var request = new HttpRequestMessage(HttpMethod.Post, file.Url.TrimEnd('/') + "/stop");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", file.Token);
            using var response = await http.SendAsync(request);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
        catch (TaskCanceledException) { return false; }
    }

    // Ends a service that does not answer, when its command line says it is the Factory service: a process id may have
    // come back for another program since service.json was written.
    private static bool Kill(Process process)
    {
        if (CommandLine(process.Id) is not { } command || !command.Contains("Factory.Service", StringComparison.Ordinal)) return false;
        try { process.Kill(); return true; }
        catch (InvalidOperationException) { return false; }
    }

    private static string? CommandLine(int id)
    {
        try
        {
            var (program, arguments) = OperatingSystem.IsWindows()
                ? ("powershell", new[] { "-NoProfile", "-Command", $"(Get-CimInstance Win32_Process -Filter 'ProcessId = {id}').CommandLine" })
                : ("ps", new[] { "-p", id.ToString(), "-o", "command=" });
            var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var ps = Process.Start(start)!;
            var output = ps.StandardOutput.ReadToEnd();
            ps.WaitForExit(5000);
            return output;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    // target becomes a copy of source: what is new or changed is copied, what source no longer has is removed.
    internal static void Mirror(string source, string target)
    {
        Directory.CreateDirectory(target);
        var wanted = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(source, f)).ToHashSet();
        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories).ToList())
            if (!wanted.Contains(Path.GetRelativePath(target, file))) File.Delete(file);
        foreach (var relative in wanted)
        {
            var to = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(source, relative), to, overwrite: true);
        }
        foreach (var folder in Directory.EnumerateDirectories(target, "*", SearchOption.AllDirectories).OrderByDescending(f => f.Length))
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    private sealed record ServiceFile(string? Url, string? Token, int ProcessId);
}

public sealed class InstallException(string message) : Exception(message);
