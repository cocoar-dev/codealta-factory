using System.Diagnostics;
using System.Text.Json;
using CodeAlta.Plugins.Abstractions;
using Factory.Contracts;

public sealed partial class FactoryPlugin
{
    private const string Package = "Cocoar.CodeAlta.Factory";
    private const string Feed = "https://azuresearch-usnc.nuget.org/query?q=packageid:" + Package + "&prerelease=false&semVerLevel=2.0.0";
    private readonly SemaphoreSlim updateCheck = new(1, 1);
    private readonly SemaphoreSlim updateInstall = new(1, 1);
    private const string UpdateKey = "verified-stable-release";
    internal sealed record ReleaseCheck(DateTimeOffset Attempted, DateTimeOffset? Checked, string? Latest);
    internal sealed record UpdateInfo(string? Latest, DateTimeOffset? Checked, bool Available, bool Offline, bool Development);

    // Release tags have three numeric components. Never pass arbitrary feed or RPC text to the installer.
    private static Version? Stable(string? text) => Version.TryParse(text, out var version) && version.Build >= 0 &&
        version.Revision < 0 && version.ToString() == text ? version : null;

    internal static string? LatestStable(string response)
    {
        using var json = JsonDocument.Parse(response);
        return json.RootElement.GetProperty("data").EnumerateArray()
            .Where(item => string.Equals(item.GetProperty("id").GetString(), Package, StringComparison.OrdinalIgnoreCase))
            .Select(item => Stable(item.GetProperty("version").GetString())).Max()?.ToString();
    }

    internal static UpdateInfo UpdateFor(string installed, ReleaseCheck? check)
    {
        var development = installed == "0.0.0-dev";
        var current = Stable(installed.Split('-')[0]);
        var latest = Stable(check?.Latest);
        var available = !development && current != null && latest != null &&
            (latest > current || latest == current && installed.Contains('-'));
        return new(latest?.ToString(), check?.Checked, available, check?.Attempted != check?.Checked, development);
    }

    private static string ManifestUrl(string version) =>
        $"https://github.com/cocoar-dev/codealta-factory/releases/download/v{version}/workflow-formats.json";

    // One user-wide check across all canvases, including offline attempts. Do not delay loading the workflow.
    internal async Task<UpdateInfo> CheckUpdates(bool manual, CancellationToken token, string installed = FactoryVersion.Value,
        Func<string, CancellationToken, Task<string>>? fetch = null)
    {
        await updateCheck.WaitAsync(token);
        try
        {
            var previous = await Services.State.ReadJsonAsync<ReleaseCheck>(PluginStateScope.User, UpdateKey, token);
            var now = DateTimeOffset.UtcNow;
            if (!manual && (installed == "0.0.0-dev" || previous != null && now - previous.Attempted < TimeSpan.FromDays(1)))
                return UpdateFor(installed, previous);
            string? latest = null;
            try
            {
                fetch ??= Http.GetStringAsync;
                var candidate = LatestStable(await fetch(Feed, token));
                // NuGet can index a package before its release assets are public. Cache only verified offers.
                if (candidate != null && UpdateFor(installed, new(now, now, candidate)).Available)
                    TargetFormats(candidate, await fetch(ManifestUrl(candidate), token));
                latest = candidate;
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { }
            var check = latest == null ? new ReleaseCheck(now, previous?.Checked, previous?.Latest) : new ReleaseCheck(now, now, latest);
            await Services.State.WriteJsonAsync(PluginStateScope.User, UpdateKey, check, token);
            var info = UpdateFor(installed, check);
            Announce("updates.changed", null, info);
            return info;
        }
        finally { updateCheck.Release(); }
    }

    internal sealed record FormatIssue(string Name, int? Version, string Reason, bool NeedsCurrentMigration = false);
    internal sealed record UpdatePreview(string Version, int Target, int Count, List<FormatIssue> Issues, int? SubflowFormat = null);

    internal static WorkflowFormats TargetFormats(string version, string json)
    {
        var target = JsonSerializer.Deserialize<WorkflowFormats>(json, Web);
        if (target == null || target.FactoryVersion != version || target.Current <= 0 ||
            target.Readable?.Contains(target.Current) != true || target.Executable?.Contains(target.Current) != true ||
            target.Writable?.Contains(target.Current) != true || target.Migratable == null ||
            target.SubflowFormat is { } calls && (calls > target.Current || !target.Executable.Contains(calls)))
            throw new JsonException("Invalid release format manifest.");
        return target;
    }

    internal static string? FormatRisk(WorkflowFormats target, int? version)
    {
        if (version is not > 0) return "unknown";
        if (target.Readable.Contains(version.Value) && target.Executable.Contains(version.Value) &&
            target.Writable.Contains(version.Value)) return null;
        return target.Migratable.Contains(version.Value) ? "migration" : "manual";
    }

    internal static string? FileFormatRisk(WorkflowFormats target, WorkflowFormat file) =>
        file.Reason == "migration-required"
            ? file.Version is { } version && target.Migratable.Contains(version) ? "migration" : "manual"
            : FormatRisk(target, file.Version);

    internal static FormatIssue? UpdateIssue(WorkflowFormats target, WorkflowFormat file, string prefix) =>
        FileFormatRisk(target, file) is { } reason
            ? new(prefix + file.Name, file.Version, reason, file.Reason == "migration-required" && file.MigrationTarget != null)
            : null;

    private async Task<UpdatePreview> PreviewUpdate(string? requested, CancellationToken token)
    {
        var info = await CheckUpdates(false, token);
        if (!info.Available || requested == null || requested != info.Latest)
            throw Refused("Bitte erneut nach Updates suchen.", "Check for updates again.");
        var factory = service ?? throw Refused("Zuerst den Service starten.", "Start the service first.");
        WorkflowFormats target;
        try
        {
            target = TargetFormats(requested, await Http.GetStringAsync(ManifestUrl(requested), token));
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw Refused("Kompatibilitätsangaben der Zielversion nicht verfügbar oder ungültig. Update angehalten.",
                "The release format manifest is unavailable or invalid. Update paused.");
        }
        var issues = new List<FormatIssue>();
        var count = 0;
        async Task Inspect(string? directory, string prefix)
        {
            token.ThrowIfCancellationRequested();
            var files = await factory.ListWorkflowFormats(directory);
            count += files.Length;
            foreach (var file in files)
                if (UpdateIssue(target, file, prefix) is { } issue)
                    issues.Add(issue);
        }
        await Inspect(null, "");
        foreach (var project in (await Projects(token)).DistinctBy(p => p.Directory))
            await Inspect(project.Directory, project.Name + " / ");
        return new(requested, target.Current, count, issues, target.SubflowFormat);
    }

    internal static bool ActiveRuns(ServiceStatus status) => status.AgentRequests > 0 || status.Projects.Any(p => p.Running + p.NeedsYou > 0);

    private async Task<bool> InstallUpdate(string? requested, bool confirmedActive, CancellationToken token)
    {
        if (!await updateInstall.WaitAsync(0, token)) throw Refused("Update läuft bereits.", "An update is already running.");
        try
        {
            var info = await CheckUpdates(false, token);
            if (!info.Available || requested != info.Latest || Context is not { IsGlobalScope: true } context ||
                Path.GetFileName(context.PackageDirectory) != "factory" || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FACTORY_SERVICE_COMMAND")))
                throw Refused("Bitte Version und Installationsort prüfen.", "Check the version and installation location.");
            var plugins = Path.GetDirectoryName(context.PackageDirectory)!;
            var temp = Directory.CreateTempSubdirectory("factory-update-");
            try
            {
                // Download before interrupting the service. Neither the project's NuGet sources nor a global tool are used.
                await UpdateCommand(temp.FullName, plugins, "dotnet", ["tool", "install", Package, "--tool-path", temp.FullName,
                    "--source", "https://api.nuget.org/v3/index.json", "--version", "[" + info.Latest + "]"], token);
                var installer = Path.Combine(temp.FullName, OperatingSystem.IsWindows() ? "codealta-factory.exe" : "codealta-factory");
                if (await UpdateCommand(temp.FullName, plugins, installer, ["--version"], token) != requested)
                    throw Refused("Falsche Installationsversion.", "Unexpected installer version.");
                if (service is not { } factory) throw Refused("Zuerst den Service starten.", "Start the service first.");
                // The preview is not authority: files or the release may have changed during the download.
                if ((await PreviewUpdate(requested, token)).Issues.Count != 0)
                    throw Refused("Workflow-Kompatibilität erneut prüfen. Update angehalten.",
                        "Check workflow compatibility again. Update paused.");
                var status = await factory.Status();
                if (ActiveRuns(status) && !confirmedActive)
                    throw Refused("Es laufen jetzt Workflows. Bitte erneut prüfen.", "Workflows are now active. Check again before updating.");
                if (status.Connections > 1)
                    throw Refused("Andere CodeAlta-Instanzen zuerst schließen.", "Close other CodeAlta instances first.");
                await using var guard = new FileStream(Path.Combine(Home, "service.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                try
                {
                    await StopService(token);
                    await UpdateCommand(temp.FullName, plugins, installer, ["install"], token);
                }
                finally { stoppedByHand = false; }
            }
            finally
            {
                try { temp.Delete(true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            // A successful reload can itself close this RPC. A host that refuses it needs a manual reload.
            try
            {
                var rows = await Alta("", "alta.plugin.reload", ["plugin", "reload", "factory", "--global"], null, token);
                return rows.Any(row => Field(row, "state") == "running");
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or InvalidOperationException) { return false; }
        }
        finally { updateInstall.Release(); }
    }

    private static async Task<string> UpdateCommand(string folder, string plugins, string program, string[] arguments, CancellationToken token)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["ALTA_PLUGINS"] = plugins;
        start.Environment["FACTORY_HOME"] = Home;
        start.Environment["NUGET_PACKAGES"] = Path.Combine(folder, "packages");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var process = Process.Start(start) ?? throw new IOException("Cannot start the Factory installer.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw Refused("Zeitlimit beim Aktualisieren erreicht.", "The update timed out.");
        }
        await Task.WhenAll(stdout, stderr);
        if (process.ExitCode != 0) throw Refused("Update fehlgeschlagen. NuGet-Verbindung und .NET SDK prüfen.",
            "Update failed. Check access to NuGet and the .NET SDK.");
        return (await stdout).Trim();
    }
}
