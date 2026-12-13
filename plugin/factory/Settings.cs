using System.Diagnostics;
using CodeAlta.Plugins.Abstractions;
using Factory.Contracts;

// The settings page of the Factory, in the Settings of CodeAlta: what is for the whole plugin and not for one project.
// The service and its restart, the samples to install, the runs of every project, the model profiles and the skill.
// Its script is ui/settings.js; a workflow and its runs stay in the Factory canvas of each project.
public sealed partial class FactoryPlugin
{
    // Target: "shared" or the id of a project; AutomationProject: the project an automation runs in; Items: the samples
    // chosen, as "kind/name".
    private sealed record SettingsRequest(string? Target = null, string? AutomationProject = null, string? Label = null, string[]? Kinds = null, string[]? Items = null,
        int Days = 0, ModelProfile? Profile = null, string? Previous = null, string? Name = null, string? Folder = null, string? RequestId = null, bool Update = false);

    // Service: null while the service is not connected. Skill: whether CodeAlta lists the skill of the plugin.
    private sealed record SettingsState(bool Connected, string State, bool StoppedByHand, string PluginVersion, string? Address, int ProcessId,
        string Home, string Log, ServiceStatus? Service, ProjectEntry[] Projects, bool Skill);

    internal const string SkillName = "codealta-factory";

    private async Task<SettingsState> ReadSettings(CancellationToken token)
    {
        var file = await ReadServiceFile(token);
        ServiceStatus? status = null;
        if (service is { } factory)
        {
            try { status = await factory.Status(); }
            catch (Exception error) when (error is not OperationCanceledException) { }
        }
        var projects = await Projects(token);
        bool skill;
        try { skill = (await Alta("", "alta.skill.detail", ["skill", "show", SkillName], null, token)).Length > 0; }
        catch (IOException) { skill = false; }
        return new SettingsState(service != null, state, stoppedByHand, FactoryVersion.Value, file?.Url, file?.ProcessId ?? 0,
            Home, Path.Combine(Home, "service.log"), status, projects, skill);
    }

    // Shows a folder or file of the Factory in the file manager of the system.
    private static void Reveal(string path)
    {
        var start = OperatingSystem.IsMacOS() ? new ProcessStartInfo("open", File.Exists(path) ? ["-R", path] : [path])
            : OperatingSystem.IsWindows() ? new ProcessStartInfo("explorer.exe", File.Exists(path) ? ["/select,", path] : [path])
            : new ProcessStartInfo("xdg-open", [File.Exists(path) ? Path.GetDirectoryName(path)! : path]);
        start.UseShellExecute = false;
        using var _ = Process.Start(start);
    }

    private async Task<string?> TargetDirectory(string? target, CancellationToken token) =>
        string.IsNullOrEmpty(target) || target == "shared" ? null
        : (await Projects(token)).FirstOrDefault(p => p.Id == target)?.Directory ?? throw Refused("Dieses Projekt gibt es nicht.", "There is no such project.");

    private PluginCanvasContribution SettingsCanvas() => new()
    {
        Id = "settings",
        Scope = PluginCanvasScope.Application,
        Placement = PluginCanvasPlacement.Settings,
        Title = "Factory",
        Icon = "factory",
        Description = "The service of the Factory, samples to install, the runs of every project, model profiles and the skill for agents.",
        Open = (canvas, _) =>
        {
            canvases[canvas.InstanceId] = canvas;
            canvas.Closed.Register(() => canvases.TryRemove(new KeyValuePair<string, PluginCanvasContext>(canvas.InstanceId, canvas)));

            void Local<T>(string name, Func<SettingsRequest, CancellationToken, Task<T>> call) =>
                canvas.Rpc.Handle<SettingsRequest, T>(name, async (request, token) =>
                {
                    try { return await Once("settings/" + name, (request ?? new SettingsRequest()).RequestId, once => call(request ?? new SettingsRequest(), once), token); }
                    catch (Exception error) when (error is not (OperationCanceledException or PluginRpcException))
                    {
                        throw new PluginRpcException("refused", error.Message);
                    }
                });
            IFactoryService Service() => service ?? throw new PluginRpcException("not_connected",
                new Message("Der Factory-Service ist nicht verbunden.", "The Factory service is not connected.").ToWire(), true);

            Local("state", (_, token) => ReadSettings(token));
            Local("updates.status", (_, token) => CheckUpdates(false, token));
            Local("updates.check", (_, token) => CheckUpdates(true, token));
            Local("updates.preview", (request, token) => PreviewUpdate(request.Name, token));
            Local("updates.install", (request, token) => InstallUpdate(request.Name, request.Update, token));
            Local("service.stop", async (_, token) => { await StopService(token); Announce("state.changed", null, new { }); return true; });
            Local("service.start", async (_, token) => { await StartService(token); Announce("state.changed", null, new { }); return true; });
            Local("service.restart", async (_, token) => { await RestartService(token); Announce("state.changed", null, new { }); return true; });
            Local("reveal", (request, _) =>
            {
                Reveal(request.Folder == "log" ? Path.Combine(Home, "service.log") : Home);
                return Task.FromResult(true);
            });
            Local("samples.list", async (request, token) =>
                await ListSamples(await TargetDirectory(request.Target, token), request.AutomationProject, request.Label ?? SampleLabel, token));
            Local("samples.install", async (request, token) =>
                await InstallSamples(await TargetDirectory(request.Target, token), request.Kinds ?? [], request.AutomationProject, request.Label ?? SampleLabel, token, request.Items, request.Update));
            Local("runs.clean", (request, _) => Service().CleanupRuns("", request.Days));
            Local("models.list", (_, _) => Service().ListModelProfiles());
            Local("models.save", (request, _) => Service().SaveModelProfile(request.Profile ?? new ModelProfile("", null, null, null), request.Previous));
            Local("models.delete", (request, _) => Service().DeleteModelProfile(request.Name ?? ""));
            Local("catalog", (_, token) => ReadModels("", token));

            return ValueTask.FromResult(PluginCanvasView.Html("<p>Factory …</p>") with { Script = PluginScript.File("ui/settings.js") });
        }
    };
}
