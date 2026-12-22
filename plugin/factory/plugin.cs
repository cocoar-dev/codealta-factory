#:package Cocoar.SignalARRR.Client@6.0.0-beta.4
#:include "Contracts.cs"
#:include "Canvas.cs"
#:include "Issues.cs"
#:include "Samples.cs"
#:include "Settings.cs"
#:include "Updates.cs"
#:include "Worker.cs"
#:include "InvocationUi.cs"
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cocoar.SignalARRR.Client;
using CodeAlta.Catalog.Secrets;
using CodeAlta.Plugins.Abstractions;
using Factory.Contracts;
using Microsoft.AspNetCore.SignalR.Client;
using XenoAtom.CommandLine;
using XenoAtom.Logging;
using AltaCommand = XenoAtom.CommandLine.Command;

// The bridge between CodeAlta and the Factory service, which runs in a process of its own.
// The service runs the workflows. This plugin gives it what belongs to CodeAlta: agent sessions with their
// worktrees, work items and issues, the agent prompts and the models. It lets sessions start and steer runs
// with the alta factory commands, and shows the editor and the runs in a canvas (Canvas.cs).
[Plugin("factory", DisplayName = "Factory", Description = "Builds and runs workflows of agents, scripts and commands with the local Factory service: the Factory canvas and the alta factory commands.")]
public sealed partial class FactoryPlugin : PluginBase
{
    // The relaxed encoder keeps quotes and umlauts readable in what the commands print.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly ConcurrentDictionary<string, Watch> working = new();

    // The answers sent from the canvas (or alta factory answer) by the session they went to: the turn they begin is
    // reported as coming from the canvas, and the copy in the issue says so.
    internal readonly ConcurrentDictionary<string, string> canvasAnswers = new();
    private volatile IFactoryService? service;
    private volatile string state = "not connected";
    // The version of the service connected, as it says it when the connection begins; null while none is, or when it
    // could not say.
    private volatile string? serviceVersion;

    // What the person is told when the service connected is of another version than this plugin: install and Update now
    // put both in place together, but a service started before, a plugin not reloaded or an install that could not
    // replace the files of a running service leave two versions, and a call one of them does not know fails. Null when
    // they are the same, or the version of the service is not known.
    internal static Message? VersionsApart(string? service) => service is { } other && other != FactoryVersion.Value
        ? new Message($"Der Factory-Service hat Version {other}, das Plugin {FactoryVersion.Value}: Was nur einer von beiden kennt, scheitert. Starte den Service auf der Einstellungsseite der Factory neu; hilft das nicht, installiere die Factory noch einmal.",
            $"The Factory service is version {other}, the plugin {FactoryVersion.Value}: what only one of them knows fails. Restart the service on the settings page of the Factory; if that does not help, install the Factory again.")
        : null;

    internal sealed record ServiceFile(string Url, string Token, int ProcessId = 0, string? Proof = null);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    // Whether the address of service.json is this computer and answers there as the service that wrote the file: the
    // token and the callbacks of CodeAlta go to nothing else, such as a process that took the port of a service that died.
    internal static async Task<bool> Genuine(ServiceFile file, CancellationToken token)
    {
        if (file.Proof is not { Length: > 0 } proof || !Uri.TryCreate(file.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttp
            || !(url.IsLoopback || System.Net.IPAddress.TryParse(url.Host, out var ip) && System.Net.IPAddress.IsLoopback(ip))) return false;
        var challenge = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        try
        {
            using var answer = await Http.GetAsync(new Uri(url, "/hello?challenge=" + challenge), token);
            if (!answer.IsSuccessStatusCode) return false;
            var said = JsonSerializer.Deserialize<JsonElement>(await answer.Content.ReadAsStringAsync(token));
            return said.TryGetProperty("answer", out var given) && given.GetString() is { } text
                && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(text),
                    System.Text.Encoding.ASCII.GetBytes(ServiceProof.Answer(proof, challenge)));
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException) { return false; }
    }

    // Overrideable in tests; null uses the default detached launcher.
    internal Func<string, CancellationToken, Task<bool>>? LaunchService { get; set; }
    internal bool? AutoStartEnabled { get; set; }

    // A session the plugin watches for the service. Request is the request as the service sent it last, and
    // Reported the last turn the service was told of: a request that comes again sets it back to the turn the
    // service has really seen.
    private sealed class Watch(AgentRequest request)
    {
        public volatile AgentRequest Request = request;
        public volatile string? Reported = request.After;
        public volatile string? Session;
        public readonly CancellationTokenSource Stopped = new();
    }

    private static string Home => Environment.GetEnvironmentVariable("FACTORY_HOME") is { Length: > 0 } custom
        ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".alta", "factory");

    public override ValueTask OnActivatedAsync(CancellationToken cancellationToken = default)
    {
        _ = Tasks.Run("factory-service", Connect);
        return ValueTask.CompletedTask;
    }

    // Stays connected: when the service is not there or goes away, it tries again every few seconds.
    private async ValueTask Connect(CancellationToken token)
    {
        // The name of this CodeAlta for the service. It stays the same over reloads and restarts,
        // so the runs it started find it again. The developer instance (alta --dev) runs beside the normal one on
        // the same profile, with sessions of its own: under one name, the agents of the runs of one would be asked
        // for in the other.
        var kept = Context.Host.IsDeveloper ? "instance-dev" : "instance";
        var instance = await Services.State.ReadJsonAsync<string>(PluginStateScope.User, kept, token);
        if (string.IsNullOrEmpty(instance))
        {
            instance = Guid.NewGuid().ToString("N");
            await Services.State.WriteJsonAsync(PluginStateScope.User, kept, instance, token);
        }
        var lastLaunch = DateTime.MinValue;
        while (!token.IsCancellationRequested)
        {
            var path = Path.Combine(Home, "service.json");
            ServiceFile? file = null;
            try
            {
                if (!File.Exists(path))
                {
                    if (await TryAutoStart(path, null, lastLaunch, token) is { Attempted: true } attempt)
                    {
                        lastLaunch = attempt.At;
                        if (attempt.Ready) continue;
                    }
                    throw new IOException("the service is not running (no " + path + ")");
                }
                file = JsonSerializer.Deserialize<ServiceFile>(await File.ReadAllTextAsync(path, token), Web)!;
                if (!await Genuine(file, token))
                    throw new IOException("the service at " + file.Url + " did not prove that it is the Factory service of service.json; restart it on the settings page");
                await using var connection = HARRRConnection.Create(builder => builder.WithUrl(file.Url + "/hub",
                    options => options.AccessTokenProvider = () => Task.FromResult<string?>(file.Token)));
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
                connection.RegisterInterface<IFactoryClient, Client>(new Client(this));
                await connection.StartAsync(token);
                var methods = connection.GetTypedMethods<IFactoryService>();
                await methods.Register(instance);
                try { serviceVersion = (await methods.Status()).Version; }
                catch (Exception error) when (error is not OperationCanceledException) { serviceVersion = null; }
                service = methods;
                workerChanged?.Invoke(null);
                state = "connected to " + file.Url;
                Announce("state.changed", null, new { });
                await closed.Task.WaitAsync(token);
                serviceVersion = null;
                state = "not connected (the service closed the connection)";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                serviceVersion = null;
                state = "not connected (" + error.Message + ")";
                if (file != null && !IsProcessAlive(file.ProcessId))
                {
                    var attempt = await TryAutoStart(path, file, lastLaunch, token);
                    if (attempt.Attempted) lastLaunch = attempt.At;
                    if (attempt.Ready) continue;
                }
            }
            finally
            {
                var was = service;
                service = null;
                if (was != null) Announce("state.changed", null, new { });
            }
            await Task.Delay(TimeSpan.FromSeconds(3), token);
        }
    }

    private bool ShouldAutoStart => !stoppedByHand && (AutoStartEnabled ?? !string.Equals(Environment.GetEnvironmentVariable("FACTORY_AUTOSTART"), "0", StringComparison.Ordinal));

    // Stop on the settings page holds until Start there: the plugin does not start the service again by itself meanwhile.
    private volatile bool stoppedByHand;

    private async Task<ServiceFile?> ReadServiceFile(CancellationToken token)
    {
        var path = Path.Combine(Home, "service.json");
        try { return File.Exists(path) ? JsonSerializer.Deserialize<ServiceFile>(await File.ReadAllTextAsync(path, token), Web) : null; }
        catch (Exception error) when (error is IOException or JsonException) { return null; }
    }

    // Ends the service as a stop of the system would: its runs go on where they were when it starts again.
    internal async Task StopService(CancellationToken token)
    {
        stoppedByHand = true;
        if (await ReadServiceFile(token) is not { ProcessId: > 0 } file || !IsProcessAlive(file.ProcessId)) return;
        // The service that proves itself is asked to end; a process id alone is killed only when it is a .NET process of
        // the service, never another program that came by the same number.
        var asked = false;
        if (await Genuine(file, token))
        {
            using var stop = new HttpRequestMessage(HttpMethod.Post, file.Url + "/stop");
            stop.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", file.Token);
            try { asked = (await Http.SendAsync(stop, token)).IsSuccessStatusCode; }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { }
        }
        if (!asked)
        {
            if (!IsServiceProcess(file.ProcessId)) return;
            if (OperatingSystem.IsWindows()) { using var process = Process.GetProcessById(file.ProcessId); process.Kill(); }
            else using (Process.Start("kill", ["-TERM", file.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)])) { }
        }
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (IsProcessAlive(file.ProcessId) && DateTime.UtcNow < deadline) await Task.Delay(200, token);
    }

    // Starts the service now, when it is not running; the connection follows within a few seconds.
    internal async Task StartService(CancellationToken token)
    {
        stoppedByHand = false;
        var path = Path.Combine(Home, "service.json");
        var file = await ReadServiceFile(token);
        if (file != null && IsProcessAlive(file.ProcessId)) return;
        var attempt = await TryAutoStart(path, file, DateTime.MinValue, token, byHand: true);
        if (!attempt.Ready) throw Refused("Der Factory-Service ist nicht gestartet. Das Log sagt warum.", "The Factory service did not start. Its log says why.");
    }

    internal async Task RestartService(CancellationToken token)
    {
        await StopService(token);
        await StartService(token);
    }

    private static bool IsServiceProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.ProcessName is "dotnet" or "Factory.Service" or "dotnet.exe" or "Factory.Service.exe";
        }
        catch (Exception) { return false; }
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception) { return false; }
    }

    // byHand: Start on the settings page, which starts the service whatever FACTORY_AUTOSTART says.
    private async Task<(bool Attempted, bool Ready, DateTime At)> TryAutoStart(string servicePath, ServiceFile? stale, DateTime lastLaunch, CancellationToken token, bool byHand = false)
    {
        if (!byHand && !ShouldAutoStart) return (false, false, lastLaunch);
        var now = DateTime.UtcNow;
        if (now - lastLaunch < TimeSpan.FromSeconds(15)) return (false, false, lastLaunch);

        Directory.CreateDirectory(Home);
        var lockPath = Path.Combine(Home, "service.lock");
        FileStream? lockStream = null;
        try
        {
            lockStream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            // Another CodeAlta instance is starting the service right now.
            await Task.Delay(TimeSpan.FromSeconds(1), token);
            return (false, File.Exists(servicePath), lastLaunch);
        }

        try
        {
            // Re-check under the lock: another process may have finished starting the service.
            if (File.Exists(servicePath))
            {
                try
                {
                    var current = JsonSerializer.Deserialize<ServiceFile>(await File.ReadAllTextAsync(servicePath, token), Web);
                    if (current != null && (stale == null || current.Url != stale.Url || current.Token != stale.Token) && IsProcessAlive(current.ProcessId))
                        return (false, true, lastLaunch);
                }
                catch (Exception) { }
                if (stale != null && !IsProcessAlive(stale.ProcessId))
                {
                    try { File.Delete(servicePath); } catch (IOException) { }
                }
            }

            state = "starting Factory service…";
            var launched = await (LaunchService ?? LaunchDetachedService)(Home, token);
            if (!launched) return (true, false, now);

            var deadline = DateTime.UtcNow.AddSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(servicePath)) return (true, true, now);
                await Task.Delay(200, token);
            }
            return (true, File.Exists(servicePath), now);
        }
        finally
        {
            lockStream.Dispose();
        }
    }

    // What starts the service, in this order: FACTORY_SERVICE_COMMAND, the published service in $FACTORY_HOME/bin (its dll,
    // then its native program), the service project of the checkout the plugin was installed from; null when there is none.
    // On Windows, the arguments of cmd.exe are one line, given as it is (see WindowsShell).
    internal static (string FileName, string[] Args)? ServiceCommand(string home, string? custom, string? packageDirectory, bool windows)
    {
        if (!string.IsNullOrWhiteSpace(custom)) return windows ? ("cmd.exe", [WindowsShell.Arguments(custom)]) : ("/bin/sh", ["-c", custom]);
        var bin = Path.Combine(home, "bin");
        var dll = Path.Combine(bin, "Factory.Service.dll");
        if (File.Exists(dll)) return ("dotnet", [dll]);
        var nativeExe = Path.Combine(bin, windows ? "Factory.Service.exe" : "Factory.Service");
        if (File.Exists(nativeExe)) return (nativeExe, []);
        return FindServiceProject(packageDirectory) is { } csproj ? ("dotnet", ["run", "--project", csproj]) : null;
    }

    // Starts the service as a detached process that survives plugin reload and CodeAlta restart.
    private Task<bool> LaunchDetachedService(string home, CancellationToken token)
    {
        if (ServiceCommand(home, Environment.GetEnvironmentVariable("FACTORY_SERVICE_COMMAND"), Context?.PackageDirectory, OperatingSystem.IsWindows())
            is not { } command) return Task.FromResult(false);
        var (fileName, args) = command;

        var logPath = Path.Combine(home, "service.log");
        ProcessStartInfo start;
        if (OperatingSystem.IsWindows())
        {
            start = new ProcessStartInfo(fileName) { UseShellExecute = false, CreateNoWindow = true };
            if (fileName == "cmd.exe") start.Arguments = args.Single();
            else foreach (var arg in args) start.ArgumentList.Add(arg);
        }
        else
        {
            // Detach from SIGHUP and redirect stdio to service.log so reload/exit does not kill the service.
            start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("nohup \"$@\" >>\"$FACTORY_SERVICE_LOG\" 2>&1 </dev/null &");
            start.ArgumentList.Add("factory-launch");
            start.ArgumentList.Add(fileName);
            foreach (var arg in args) start.ArgumentList.Add(arg);
            start.Environment["FACTORY_SERVICE_LOG"] = logPath;
        }
        start.Environment["FACTORY_HOME"] = home;
        using var launched = Process.Start(start);
        return Task.FromResult(launched != null);
    }

    private static string? FindServiceProject(string? packageDirectory)
    {
        if (string.IsNullOrEmpty(packageDirectory)) return null;
        var dir = new DirectoryInfo(packageDirectory);
        for (var i = 0; i < 4 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "service", "Factory.Service", "Factory.Service.csproj");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    internal sealed record ProjectEntry(string Id, string Name, string Directory, string? DefaultBranch);

    // The projects of this CodeAlta, in every space.
    internal async Task<ProjectEntry[]> Projects(CancellationToken token) =>
        (await Alta("", "alta.project.item", ["project", "list", "--detailed", "--all"], null, token))
            .Where(row => Field(row, "projectId") is { Length: > 0 } && Field(row, "projectPath") is { Length: > 0 })
            .Select(row => new ProjectEntry(Field(row, "projectId")!, Field(row, "displayName") ?? Field(row, "name") ?? Field(row, "slug") ?? "",
                Path.GetFullPath(Field(row, "projectPath")!), Field(row, "defaultBranch")))
            .DistinctBy(p => p.Id).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();

    private sealed class Client(FactoryPlugin bridge) : IFactoryClient
    {
        public Task RunChanged(string runId, string project)
        {
            bridge.workerChanged?.Invoke(runId);
            bridge.Announce("run.changed", project, new { runId });
            return Task.CompletedTask;
        }

        public async Task<string?> ReviewInHost(HumanReviewPrompt prompt)
        {
            if (!bridge.Ui.HasInteractiveUi || prompt.Ticket == null ||
                !bridge.localReviews.TryRemove(prompt.Ticket, out var local) || !local.Accepts(prompt)) return null;
            var german = HostLanguage == "de";
            var (title, instruction) = prompt.Action switch
            {
                "stop-work" when german => ("Factory-Stopp prüfen",
                    "Bestätige erst nach eigener Prüfung, dass alle aufgeführten Vorgänge und Agenten-Sessions tatsächlich beendet sind. Eine getrennte Verbindung beendet keine Arbeit. Die Prüfung gibt Ressourcen frei, aber schließt keinen Worker ab."),
                "stop-work" => ("Review stopped Factory work",
                    "Confirm only after personally checking that every listed operation and agent session has actually stopped. Losing the watch or connection does not stop work. This releases held resources; it does not settle the worker."),
                "merge-not-applied" when german => ("Factory-Merge prüfen: nicht ausgeführt",
                    "Prüfe genau diesen PR und Merge-Versuch auf GitHub: Der PR wurde nicht gemergt und es sind weder ein Merge noch Auto-Merge oder ein Warteschlangeneintrag offen. Brich bei Unsicherheit ab. Halte fest, was du geprüft hast."),
                "merge-not-applied" => ("Review a Factory merge: not applied",
                    "Confirm only if you verified this exact pull request and merge attempt at GitHub: it did not merge, and no merge operation, auto-merge, or queue entry remains pending. If you cannot establish that, cancel. Record what you checked."),
                "merge-applied" when german => ("Factory-Merge prüfen: ausgeführt",
                    "Bestätige nur, wenn du den Merge dieses PRs auf GitHub nachgewiesen hast. Halte den Nachweis fest. Factory wiederholt den Merge nicht und setzt den Lauf nicht automatisch fort."),
                "merge-applied" => ("Review a Factory merge: applied",
                    "Confirm only if you verified that this exact merge took effect at GitHub. Record where you checked the resulting merge. Factory will not repeat it or advance the run automatically."),
                "invocation-decision" when german => ("In einem Factory-Aufruf entscheiden",
                    "Bestätige nur, wenn du diesen Ausgang selbst wählen willst. Das aufrufende Kommando kann dir die Entscheidung nicht abnehmen."),
                "invocation-decision" => ("Decide in a Factory invocation",
                    "Confirm only if you intend to choose this port yourself. The invoking command cannot choose for you."),
                "invocation-answer" when german => ("Unklare Zustellung einer Factory-Antwort prüfen",
                    "Prüfe die Nachrichten und ausstehenden Prompts dieser Session. Die frühere Antwort darf weder zugestellt worden sein noch ausstehen. Gib bei erfolgter Zustellung oder Unsicherheit die Frage nicht für eine Wiederholung frei."),
                "invocation-answer" => ("Review an uncertain Factory answer",
                    "Confirm only after personally checking this session's turns and pending prompts. The earlier answer must not have been delivered or be in flight. If it was delivered or you are unsure, do not release this question for another answer."),
                _ => ("", "")
            };
            if (title.Length == 0) return null;
            var evidence = prompt.Evidence.Length == 0 ? "" : (german ? "\n\nGespeicherte Belege:\n" : "\n\nRecorded evidence:\n") + string.Join('\n', prompt.Evidence);
            var message = german ? $"{instruction}\n\nLauf: {prompt.RunId}\nAufruf: {prompt.Invocation ?? "Hauptlauf"}\n{prompt.Subject}{evidence}"
                : $"{instruction}\n\nRun: {prompt.RunId}\nInvocation: {prompt.Invocation ?? "root"}\n{prompt.Subject}{evidence}";
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(local.Closed);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            if (!await bridge.Ui.ConfirmAsync(title, message, timeout.Token)) return null;
            var reason = prompt.ReasonRequired ? await bridge.Ui.InputAsync(german ? "Festhalten, was du geprüft hast" : "Record what you checked",
                cancellationToken: timeout.Token) : "";
            return timeout.IsCancellationRequested ? null : reason;
        }

        public async Task<InvocationAnswerDelivery> SubmitInvocationAnswer(InvocationAnswerTarget target, string answer)
        {
            if (!bridge.working.TryGetValue(target.Request, out var watch) || watch.Session != target.Session ||
                watch.Request.Project != target.Project || watch.Stopped.IsCancellationRequested)
                return InvocationAnswerDelivery.Rejected;
            var token = watch.Stopped.Token;
            try
            {
                var turns = await bridge.Turns(target.Project, target.Session, token);
                var status = (await bridge.Alta(target.Project, "alta.session.status", ["session", "status", target.Session], null, token)).Single();
                if (Field(turns.LastOrDefault(), "runId") != target.QuestionTurn || Busy(status) ||
                    token.IsCancellationRequested || !bridge.working.TryGetValue(target.Request, out var current) || current != watch)
                    return InvocationAnswerDelivery.Rejected;
            }
            catch { return InvocationAnswerDelivery.Rejected; } // Only reads have run.
            bridge.canvasAnswers[target.Session] = answer;
            try
            {
                await bridge.Alta(target.Project, "alta.session.submitted", ["session", "send", target.Session, "--stdin", "--no-wait"], answer, token);
                return InvocationAnswerDelivery.Accepted;
            }
            catch (IOException error) when (error.Message.StartsWith("session.notFound:", StringComparison.Ordinal))
            {
                bridge.canvasAnswers.TryRemove(new KeyValuePair<string, string>(target.Session, answer));
                return InvocationAnswerDelivery.Rejected;
            }
            catch
            {
                // The host may have accepted the prompt before losing the response.
                return InvocationAnswerDelivery.Unknown;
            }
        }

        public Task StartAgent(AgentRequest request)
        {
            // The service sends a request again after a reconnect, and when it has read a turn and waits for
            // the next. The session that is watched goes on being watched, from the turn the request names.
            // A request with a new reply is watched anew: that sends the reply, or creates a session that is gone.
            if (bridge.working.TryGetValue(request.Id, out var running) && running.Request.Reply != request.Reply &&
                bridge.working.TryRemove(new KeyValuePair<string, Watch>(request.Id, running)))
                running.Stopped.Cancel();
            var watch = new Watch(request);
            if (bridge.working.TryAdd(request.Id, watch)) _ = bridge.Tasks.Run("factory-agent-" + request.Id, token => bridge.RunAgent(request, watch, token));
            else if (bridge.working.TryGetValue(request.Id, out running)) (running.Request, running.Reported) = (request, request.After);
            return Task.CompletedTask;
        }

        public Task StopAgent(string id)
        {
            if (bridge.working.TryRemove(id, out var watch)) watch.Stopped.Cancel();
            return Task.CompletedTask;
        }

        public async Task Notify(AgentNotice notice) => await bridge.Ui.NotifyAsync(new PluginNotification
        {
            Title = notice.Title, Body = notice.Body.In(HostLanguage), SessionId = notice.Session, Tone = PluginNotificationTone.Warning
        });

        public Task<RunSource?> ReadSource(RunSource source) => bridge.ReadSource(source);
        public Task<SourceQuestion?> PostQuestion(RunSource source, string runId, string block, string question, string language, string? questionTag = null) =>
            bridge.PostQuestion(source, runId, block, question, language, questionTag);
        public Task<SourceAnswer?> ReadAnswer(RunSource source, SourceQuestion question, string? questionTag = null, bool keepTag = false) =>
            bridge.ReadAnswer(source, question, questionTag, keepTag);
        public Task SettleQuestion(RunSource source, SourceQuestion question, string? answeredInSession, string? questionTag = null, bool keepTag = false) =>
            bridge.SettleQuestion(source, question, answeredInSession, questionTag, keepTag);
        public Task<bool> UpdateSourceTags(RunSource source, string[] add, string[] remove) =>
            bridge.UpdateSourceTags(source, add, remove);
        public Task<string?> PostSourceComment(RunSource source, string? marker, string body) =>
            bridge.PostSourceComment(source, marker, body);

        public Task<EnvironmentValues> ResolveEnvironment(string project, string? space, Dictionary<string, string> environment, string use) =>
            Task.FromResult(bridge.ResolveEnvironment(project, space, environment, use));

        // A session that is busy again, or gone, stays as it is; one that is not the Factory's, by its title, too.
        public async Task ArchiveSessions(string project, string[] sessions)
        {
            var ours = (await bridge.Alta(project, "alta.session.item", ["session", "list", "--project", project, "--state", "all", "--limit", "1000"], null, CancellationToken.None))
                .Where(row => FactoryTitle().IsMatch(Field(row, "title") ?? "")).Select(row => Field(row, "sessionId") ?? Field(row, "id")).ToHashSet();
            foreach (var session in sessions.Where(ours.Contains))
            {
                try { await bridge.Alta(project, "alta.session.archived", ["session", "archive", session], null, CancellationToken.None); }
                catch (Exception error) when (error is IOException or InvalidOperationException) { }
            }
        }
    }

    // The environment of a block of a run, with the references of CodeAlta put in as for a shell of the project: a secret
    // limited to other projects, kept for the host, or in a vault that is locked gives the problem instead. Every value
    // of a secret is masked by CodeAlta from now on, and named to the service, which blacks it out of what it keeps.
    internal EnvironmentValues ResolveEnvironment(string project, string? space, Dictionary<string, string> environment, string use)
    {
        var secrets = new List<string>();
        var resolver = SecretReferenceResolver.ForScope(Context.Host.UserDataDirectory, new SecretScope(space, project, null), shell: true, used: null,
            issued: value => { Services.Secrets.Mask(value); lock (secrets) secrets.Add(value); }, bound: Services.Secrets.BoundSecrets, use: use);
        var values = new Dictionary<string, string>();
        foreach (var (name, text) in environment)
        {
            if (!resolver.TryResolve(text, out var value, out var problem)) return new EnvironmentValues(null, [], name + ": " + problem);
            values[name] = value;
        }
        lock (secrets) return new EnvironmentValues(values, secrets.Distinct().ToArray());
    }

    // The label every session of an agent of a run gets, so that the window groups them and an archive policy of
    // CodeAlta can name them. It is made once, for every space; without it the session is made without a label.
    private const string SessionLabel = "factory";
    private bool labelled;

    private async Task<bool> Labelled(string project, CancellationToken token)
    {
        if (labelled) return true;
        try
        {
            var known = await Alta(project, "alta.label.item", ["label", "list", "--all", "--for", "sessions"], null, token);
            if (!known.Any(row => Field(row, "id") == SessionLabel || Field(row, "name") == SessionLabel))
                await Alta(project, "alta.label.created", ["label", "create", SessionLabel, "--for", "sessions", "--space", "",
                    "--description", "Sessions of the agents of CodeAlta Factory runs."], null, token);
            return labelled = true;
        }
        catch (IOException) { return false; }
    }

    private async Task<JsonElement[]> Alta(string? project, string type, string[] args, string? stdin, CancellationToken token)
    {
        var result = await Services.Alta.InvokeAsync(args, stdin, new PluginAltaInvocationOptions
        {
            SourceProjectId = project, Timeout = TimeSpan.FromSeconds(45), MaxOutputBytes = 1024 * 1024, MaxOutputRecords = 2048
        }, token);
        var rows = result.TranscriptJsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => JsonSerializer.Deserialize<JsonElement>(r)).ToArray();
        if (result.ExitCode != 0)
        {
            var problem = rows.FirstOrDefault(r => Field(r, "type") == "alta.error");
            throw new IOException(problem.ValueKind == JsonValueKind.Object
                ? Field(problem, "code") + ": " + Field(problem, "message")
                : result.Error ?? string.Join(' ', args.Take(2)) + " failed");
        }
        return rows.Where(r => Field(r, "type") == type).ToArray();
    }

    private static string? Field(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // The titles the Factory gives its sessions: what the run is about, the block and the id of the run; or Factory and
    // the id of a call, for a question of a script.
    [GeneratedRegex(@"( · [0-9a-f]{12}\z)|(\AFactory [0-9a-f]{12}[/-])|(\A[^\r\n]{1,44} · (?=[^\r\n]{1,64} · [0-9a-f]{12}/[0-9a-f]{32}\z)[A-Za-z][A-Za-z0-9_-]*(?:…|/[^\r\n]+)? · [0-9a-f]{12}/[0-9a-f]{32}\z)")]
    private static partial Regex FactoryTitle();

    private static bool Busy(JsonElement status) =>
        status.GetProperty("isRunning").GetBoolean() || status.GetProperty("queuedPromptCount").GetInt32() > 0;

    // How long after a turn that did not complete another model can take over.
    internal TimeSpan TakesOver { get; set; } = TimeSpan.FromSeconds(30);

    // The session of a request is found by its title, or created. The prompt goes into it once: its first line
    // names the request, which is how a prompt that was sent is found again after a reload. A reply goes into it
    // once in the same way. From then on every turn that ends in the session is reported, until the service says
    // that the conversation is over.
    private async ValueTask RunAgent(AgentRequest request, Watch watch, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, watch.Stopped.Token);
        string? session = null;
        try
        {
            // Only a session of the Factory, by the title it gives: a request never reaches a session of the person.
            // The block of the request fails with that, instead of waiting for a session that never comes.
            if (!FactoryTitle().IsMatch(request.Title))
                throw new InvalidOperationException("the request has a title the Factory does not give its sessions: " + request.Title);
            var known = (await Alta(request.Project, "alta.session.item", ["session", "list", "--project", request.Project, "--state", "all", "--limit", "1000"], null, stop.Token))
                .FirstOrDefault(r => Field(r, "title") == request.Title);
            // A session that is gone while its agent waits for an answer is created again by the answer, with a
            // prompt that holds the question and the answer.
            if (known.ValueKind != JsonValueKind.Object && request.After != null && request.Reply == null) return;
            var existed = known.ValueKind == JsonValueKind.Object;
            if (known.ValueKind != JsonValueKind.Object)
            {
                var create = new List<string> { "session", "create", "--project", request.Project, "--title", request.Title };
                if (!request.SubSessions) create.Add("--no-sub-sessions");
                if (await Labelled(request.Project, stop.Token)) create.AddRange(["--label", SessionLabel]);
                if (!string.IsNullOrEmpty(request.Space)) create.AddRange(["--space", request.Space]);
                if (!string.IsNullOrEmpty(request.Profile)) create.AddRange(["--prompt-id", request.Profile]);
                if (!string.IsNullOrEmpty(request.Model)) create.AddRange(["--model-ref", string.IsNullOrEmpty(request.Reasoning) ? request.Model : request.Model + "@" + request.Reasoning]);
                else
                {
                    if (!string.IsNullOrEmpty(request.Tier)) create.AddRange(["--tier", request.Tier]);
                    if (!string.IsNullOrEmpty(request.Reasoning)) create.AddRange(["--reasoning", request.Reasoning]);
                }
                if (request.Worktree == "new")
                {
                    create.Add("--worktree");
                    if (!string.IsNullOrEmpty(request.Base)) create.AddRange(["--base", request.Base]);
                }
                else if (request.Worktree.Length > 0) create.AddRange(["--worktree-path", request.Worktree]);
                else create.Add("--no-worktree");
                known = (await Alta(request.Project, "alta.session.created", create.ToArray(), null, stop.Token)).Single();
            }
            session = Field(known, "sessionId")!;
            watch.Session = session;
            var worktree = Field(known, "worktreeDirectory");
            await Tell(factory => factory.AgentStarted(new AgentSession(request.Id, session, worktree)));

            var marker = "Factory " + request.Id + "\n";
            (string? Turn, string? Status) seen = default;
            var since = DateTime.MinValue;
            var turns = await Turns(request.Project, session, stop.Token);
            bool Sent(string first) => turns.Any(turn => Field(turn, "prompt")?.StartsWith(first, StringComparison.Ordinal) == true);
            var send = !Sent(marker) ? (existed && request.Followup != null ? request.Followup : request.Prompt)
                : request.Reply is { } reply && !Sent(reply[..(reply.IndexOf('\n') + 1)]) ? reply : null;
            if (send != null)
            {
                // A session that works on something else gets the prompt when it is free.
                while (Busy((await Alta(request.Project, "alta.session.status", ["session", "status", session], null, stop.Token)).Single()))
                    await Task.Delay(TimeSpan.FromSeconds(2), stop.Token);
                await Alta(request.Project, "alta.session.submitted", ["session", "send", session, "--stdin", "--no-wait"], send, stop.Token);
            }
            while (true)
            {
                turns = await Turns(request.Project, session, stop.Token);
                var prompt = Array.FindIndex(turns, turn => Field(turn, "prompt")?.StartsWith(marker, StringComparison.Ordinal) == true);
                var last = turns.LastOrDefault();
                var status = Field(last, "status");
                var id = Field(last, "runId");
                // Since when the last turn stands as it does: another one can follow it.
                if ((id, status) != seen) (seen, since) = ((id, status), DateTime.UtcNow);
                string? text = null;
                var waits = false;
                if (status == "completed" && id != watch.Reported)
                {
                    // A session that ended its turn to wait for a command of its own has not answered yet:
                    // when that job ends, CodeAlta gives it another turn, and that one counts.
                    waits = (await Alta(request.Project, "alta.job", ["job", "list", "--session", session], null, stop.Token)).Any(job => Field(job, "state") == "running");
                    if (!waits)
                    {
                        var report = (await Alta(request.Project, "alta.session.report.item", ["session", "report", session, "--include", "result"], null, stop.Token)).Single();
                        text = report.TryGetProperty("finalAnswer", out var answer) ? Field(answer, "text") : null;
                        // The same holds while it waits for sessions it started, unless it gave a result: then one it
                        // left at work holds nothing up. The answer of a sub-session starts the next turn a moment
                        // after the sub-session ended, a few seconds at most.
                        if (text?.Contains("\"port\"", StringComparison.Ordinal) != true && await Below(request.Project, session, stop.Token) is { Length: > 0 } below)
                        {
                            if (await Working(request.Project, below, stop.Token)) since = DateTime.UtcNow;
                            waits = DateTime.UtcNow - since < TimeSpan.FromSeconds(10);
                        }
                    }
                }
                // When a provider fails (a quota, an outage), CodeAlta takes the session on with the next model of its
                // tier in a turn of its own. A turn that did not complete counts only when nothing follows it.
                else if (status != "completed") waits = DateTime.UtcNow - since < TakesOver;
                if (prompt >= 0 && id != null && id != watch.Reported && !waits && status is "completed" or "failed" or "cancelled" or "unfinished")
                {
                    // A turn that failed cost something too. CodeAlta reports the last turn or the whole session, and
                    // the turns before this one that were not told are only in the whole.
                    var usage = UsageOf((await Alta(request.Project, "alta.session.report.item", ["session", "report", session, "--scope", "session", "--include", "metrics"], null, stop.Token)).Single(),
                        await Alta(request.Project, "alta.session.turn", ["session", "turns", session], null, stop.Token));
                    var began = Field(last, "prompt");
                    var from = canvasAnswers.TryGetValue(session, out var sent) && began?.Trim() == sent ? "canvas" : null;
                    // The turns since the last one that was told: one that ended to wait for something can hold the card too.
                    var card = status == "completed" && text?.Contains("\"port\"", StringComparison.Ordinal) != true
                        ? await Card(request.Project, session, turns[Math.Max(prompt, Array.FindIndex(turns, turn => Field(turn, "runId") == watch.Reported) + 1)..], stop.Token) : null;
                    var turn = new AgentTurn(request.Id, session, id, status == "completed", text, status == "completed" ? null : "the turn ended as " + status, began, from, worktree, usage, await SubSessions(request.Project, session, stop.Token), card);
                    if (await Tell(factory => factory.AgentTurnEnded(turn))) watch.Reported = id;
                }
                await Task.Delay(TimeSpan.FromSeconds(2), stop.Token);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The conversation is over, or the plugin is being unloaded: then the service asks again when the next one connects.
        }
        catch (IOException error) when (watch.Request.After != null && error.Message.StartsWith("session.notFound:", StringComparison.Ordinal))
        {
            // The session was deleted while its agent waits for an answer: the answer creates it again.
        }
        catch (Exception error) { await Tell(factory => factory.AgentTurnEnded(new AgentTurn(request.Id, session, null, false, null, error.Message))); }
        finally { working.TryRemove(new KeyValuePair<string, Watch>(request.Id, watch)); }
    }

    // False when the service is not connected: what was to be told is found again when it asks anew.
    private async Task<bool> Tell(Func<IFactoryService, Task> say)
    {
        try
        {
            if (service is not { } connected) return false;
            await say(connected);
            return true;
        }
        catch (Exception) { return false; }
    }

    // What a session cost so far, from the report of CodeAlta for the whole session: the tokens and the cost of its
    // provider operations, the model that answered last and its tool calls. Null when CodeAlta gives none. How long
    // its turns took comes from the turns: the report counts the time between them too.
    internal static SessionUsage? UsageOf(JsonElement report, JsonElement[] turns)
    {
        if (report.ValueKind != JsonValueKind.Object || !report.TryGetProperty("metrics", out var metrics) || metrics.ValueKind != JsonValueKind.Object) return null;
        static JsonElement Part(JsonElement of, string name) => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var part) ? part : default;
        static long Number(JsonElement of, string name) => Part(of, name) is { ValueKind: JsonValueKind.Number } number ? (long)number.GetDouble() : 0;
        var operations = Part(metrics, "providerOperations");
        if (operations.ValueKind != JsonValueKind.Object) return null;
        var model = Field(Part(Part(metrics, "currentUsage"), "lastOperation"), "model") ?? Field(Part(report, "modelSelection"), "modelRef");
        static DateTimeOffset? Time(JsonElement of, string name) => DateTimeOffset.TryParse(Field(of, name), System.Globalization.CultureInfo.InvariantCulture, out var time) ? time : null;
        return new SessionUsage(model, Number(operations, "inputTokens"), Number(operations, "outputTokens"), Number(operations, "cachedInputTokens"), Number(operations, "reasoningTokens"),
            Part(operations, "cost") is { ValueKind: JsonValueKind.Number } cost ? cost.GetDouble() : null, Field(operations, "costUnit"),
            (int)Number(metrics, "toolCallCount"),
            (long)turns.Sum(turn => Time(turn, "endedAt") - Time(turn, "startedAt") is { } took ? took.TotalMilliseconds : 0), turns.Length);
    }

    // The sessions an agent started in its session, and those these started.
    private Task<JsonElement[]> Below(string project, string session, CancellationToken token) =>
        Alta(project, "alta.session.item", ["session", "children", session, "--recursive"], null, token);

    // Whether one of these sessions works, or waits for a command of its own, which goes on in a turn after it.
    private async Task<bool> Working(string project, JsonElement[] sessions, CancellationToken token)
    {
        if (sessions.Any(row => row.GetProperty("isRunning").GetBoolean())) return true;
        var ids = sessions.Select(row => Field(row, "sessionId")).ToHashSet();
        return (await Alta(project, "alta.job", ["job", "list", "--all"], null, token)).Any(job => Field(job, "state") == "running" && ids.Contains(Field(job, "sessionId")));
    }

    // What each session below this one cost so far, also one in the archive or one a sub-session started. CodeAlta reports
    // a session without them. When that fails, the turn still counts, and the next one brings what is missing.
    private async Task<Dictionary<string, SessionUsage>?> SubSessions(string project, string session, CancellationToken token)
    {
        try
        {
            var below = (await Below(project, session, token)).Select(row => Field(row, "sessionId")).OfType<string>().ToArray();
            if (below.Length == 0) return null;
            var costs = new Dictionary<string, SessionUsage>();
            foreach (var report in await Alta(project, "alta.session.report.item", ["session", "report", .. below, "--scope", "session", "--include", "metrics"], null, token))
                if (Field(report, "sessionId") is { } id && UsageOf(report, []) is { } usage) costs[id] = usage;
            return costs;
        }
        catch (IOException) { return null; }
    }

    // The questions of the cards the agent put into its session (alta ask) in these turns that still wait for their
    // answer, as Markdown: CodeAlta gives the answer as a prompt, so a card of a turn before that is answered. When the
    // calls of the session cannot be read, the turn counts as one without a card.
    private async Task<string?> Card(string project, string session, JsonElement[] turns, CancellationToken token)
    {
        var answered = Array.FindLastIndex(turns, turn => Field(turn, "prompt")?.StartsWith("# Ask response", StringComparison.Ordinal) == true);
        var open = turns[Math.Max(answered, 0)..].Select(turn => Field(turn, "runId")).ToHashSet();
        var questions = new List<string>();
        try
        {
            foreach (var call in await Alta(project, "alta.session.event", ["session", "tail", session, "--last", "200", "--kind", "activity.toolcall.completed", "--fields", "source,metadata"], null, token))
            {
                if (!call.TryGetProperty("source", out var source) || !open.Contains(Field(source, "runId")) || !call.TryGetProperty("metadata", out var metadata)
                    || Field(metadata, "subject")?.StartsWith("alta ask ", StringComparison.Ordinal) != true || Field(metadata, "activityId") is not { } activity) continue;
                var tool = (await Alta(project, "alta.session.tool", ["session", "tool", session, activity, "--max-text", "100000"], null, token)).FirstOrDefault();
                if (Asked(Field(tool, "arguments"), session) is { } asked) questions.Add(asked);
            }
        }
        catch (IOException) { }
        return questions.Count == 0 ? null : string.Join("\n\n", questions.Where(q => q.Length > 0));
    }

    // The questions of a call of alta ask, with their choices: empty when they cannot be read, null for a call that put
    // no card into this session, such as its help.
    internal static string? Asked(string? arguments, string session)
    {
        try
        {
            using var call = JsonDocument.Parse(arguments ?? "null");
            if (call.RootElement.ValueKind != JsonValueKind.Object || !call.RootElement.TryGetProperty("args", out var args) || args.ValueKind != JsonValueKind.Array) return "";
            var given = args.EnumerateArray().Select(a => a.ToString()).ToArray();
            var other = Array.FindIndex(given, a => a.StartsWith("--session", StringComparison.Ordinal));
            if (!given.Contains("--stdin") || other >= 0 && !given[other].EndsWith("=" + session, StringComparison.Ordinal) && given.ElementAtOrDefault(other + 1) != session) return null;
            using var card = JsonDocument.Parse(Field(call.RootElement, "stdin") ?? "null");
            if (card.RootElement.ValueKind != JsonValueKind.Object || !card.RootElement.TryGetProperty("questions", out var questions) || questions.ValueKind != JsonValueKind.Array) return "";
            return string.Join("\n\n", questions.EnumerateArray().Select(question => string.Join("\n\n", new[]
            {
                Field(question, "title") is { Length: > 0 } title ? "**" + title + "**" : null, Field(question, "question"), Field(question, "description"),
                question.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array
                    ? string.Join('\n', choices.EnumerateArray().Select(choice => "- " + Field(choice, "title") + (Field(choice, "description") is { Length: > 0 } more ? ": " + more : ""))) : null
            }.Where(part => !string.IsNullOrWhiteSpace(part)))));
        }
        catch (JsonException) { return ""; }
    }

    private async Task<JsonElement[]> Turns(string project, string session, CancellationToken token) =>
        await Alta(project, "alta.session.turn", ["session", "turns", session, "--last", "50"], null, token);

    // The skills that let agents build, run and migrate Factory workflows.
    public override IEnumerable<PluginResourceContribution> GetResources()
    {
        yield return Resources.SkillRoot("skills");
    }

    // The script an automation on issues or pull requests runs without a model to start a workflow.
    private const string StartScript = """
        // Starts a workflow of the Factory from an automation, without a model: for the issue or pull request that
        // started it, or, on a schedule, with the task of its arguments. With routes, the labels of the issue or pull
        // request choose the workflow; when none or several of them fit, it starts nothing and fails with the reason.
        export const meta = {
          name: "factory/start",
          title: "Start a Factory workflow",
          description: "Starts a workflow of the Factory for the issue or pull request that started the automation, or with a task on a schedule; with routes, the workflow its labels choose.",
          whenToUse: "In an automation on issues or pull requests (labeled or opened), or on a schedule with a task, run without a model.",
          params: {
            workflow: { type: "string", description: "The workflow to start: its name, or shared/<name>. With routes, the one for an issue or pull request none of whose labels has a route.", optional: true },
            routes: { type: "object", description: "The workflow by label of the issue or pull request, such as { \"bug\": \"bugfix\", \"enhancement\": \"feature\" }.", optional: true },
            task: { type: "string", description: "What the run is to do, for an automation on a schedule.", optional: true },
            event: { type: "object", description: "What started the run: the issue or pull request, as an automation gives it.", optional: true },
            inputs: { type: "object", description: "The values of the inputs of the workflow, by name.", optional: true },
            repos: { type: "object", description: "The folders of the further repositories of the workflow, by name: a full path, or the id or slug of a CodeAlta project.", optional: true },
          },
        };

        // A start the Factory refuses fails with its reason, not only with the exit code of the command.
        async function start(options) {
          try { return await alta.factory.start(options); }
          catch (error) {
            const reason = (error?.data?.records ?? []).map(r => r?.message).find(m => typeof m === "string" && m);
            throw new Error(reason ? `The Factory did not start ${options.workflow}: ${reason}` : String(error?.message ?? error));
          }
        }

        const event = args.event;
        // The inputs and the folders of the repositories go to alta factory start as JSON objects of texts.
        const texts = given => given && typeof given === "object" && Object.keys(given).length > 0
          ? JSON.stringify(Object.fromEntries(Object.entries(given).map(([name, value]) => [name, String(value)]))) : null;
        const values = { ...(texts(args.inputs) ? { inputs: texts(args.inputs) } : {}), ...(texts(args.repos) ? { repos: texts(args.repos) } : {}) };
        if (Number.isInteger(event?.number)) {
          const pull = /pull/i.test(event.kind ?? "");
          const source = (pull ? "PR #" : "issue #") + event.number;
          let workflow = args.workflow, label = event.label ?? null;
          if (args.routes && typeof args.routes === "object") {
            const labels = (event.labels ?? []).map(l => String(typeof l === "string" ? l : l?.name ?? "").toLowerCase());
            const fitting = Object.entries(args.routes).filter(([name]) => labels.includes(name.toLowerCase()));
            if (fitting.length > 1)
              throw new Error(`${source} has several of the labels ${fitting.map(([name]) => name).join(", ")}: no workflow started. Keep one, then set the label of the automation again.`);
            if (fitting.length === 1) [label, workflow] = fitting[0];
            else if (!workflow)
              throw new Error(`${source} has none of the labels ${Object.keys(args.routes).join(", ")}: no workflow started. Add one, then set the label of the automation again.`);
          }
          if (!workflow) throw new Error("factory/start needs a workflow, or routes from the labels of the issue or pull request to workflows.");
          const run = await start({ workflow, ...values, ...(pull ? { pr: String(event.number) } : { issue: String(event.number) }) });
          return { workflow, source, label, run };
        }
        if (!args.workflow) throw new Error("factory/start needs a workflow for a run on a schedule; routes choose one only for an issue or pull request.");
        if (typeof args.task !== "string" || !args.task.trim())
          throw new Error("factory/start needs an issue or pull request that started the automation, or a task in its arguments for a schedule.");
        const run = await start({ workflow: args.workflow, ...values, stdin: args.task });
        return { workflow: args.workflow, task: args.task, run };
        """;

    public override IEnumerable<PluginScriptContribution> GetScripts()
    {
        yield return new PluginScriptContribution { Name = "factory/start", Content = StartScript };
        yield return new PluginScriptContribution { Name = "factory/worker", Content = WorkerScript };
    }

    public override IEnumerable<PluginCommandContribution> GetCommands()
    {
        yield return CodeAlta.Plugins.Abstractions.Command.Prompt("factory-status", "Shows the connection to the Factory service.", (_, _) =>
            ValueTask.FromResult(PluginCommandResult.Message($"Factory service: {state}. Agent sessions watched: {working.Count}." + (VersionsApart(serviceVersion) is { } apart ? " " + apart.En : ""))));
    }

    private sealed record ProjectFacts(string Directory, string? DefaultBranch);

    private readonly ConcurrentDictionary<string, ProjectFacts> projects = new();

    // fresh: read them from CodeAlta again, as a start must: the default branch of a project can change while the
    // plugin stays loaded. The canvas, which needs the folder often, takes what was read before.
    private async Task<ProjectFacts> ProjectOf(string project, CancellationToken token, bool fresh = false)
    {
        if (!fresh && projects.TryGetValue(project, out var known)) return known;
        var detail = (await Alta(project, "alta.project.detail", ["project", "show", project], null, token)).Single();
        return projects[project] = Facts(detail);
    }

    // --project names a project by id, slug or path; the service knows projects by id.
    private async Task<string> ResolveProject(string? caller, string reference, CancellationToken token)
    {
        var detail = (await Alta(caller, "alta.project.detail", ["project", "show", reference], null, token)).Single();
        var id = Field(detail, "projectId") ?? throw new IOException("alta project show returned no project id.");
        projects[id] = Facts(detail);
        return id;
    }

    private static ProjectFacts Facts(JsonElement detail) =>
        new(Path.GetFullPath(detail.GetProperty("projectPath").GetString()!), Field(detail, "defaultBranch"));

    private async Task<string> ProjectDirectory(string project, CancellationToken token) => (await ProjectOf(project, token)).Directory;

    private static Exception Refused(string de, string en) => new InvalidOperationException(new Message(de, en).ToWire());

    // Answers the question a block of a run asks: the text goes to the agent's session as its next prompt, as if the
    // person wrote it there, and the run goes on as after an answer in the session (a run from an issue or pull request
    // gets the answer there too).
    // round: the round the person saw the question of; null for the block's latest (the CLI). by: who answers, the canvas
    // or the caller of alta factory answer, who also starts the block anew when its session is gone.
    internal async Task<RunInfo> AnswerQuestion(string runId, string block, string text, RunOrigin by, CancellationToken token, int? round = null)
    {
        var factory = service ?? throw Refused("Der Factory-Service ist nicht verbunden.", "The Factory service is not connected.");
        if (string.IsNullOrWhiteSpace(text)) throw Refused("Eine Antwort eingeben.", "Enter an answer.");
        var run = await factory.GetRun(runId, false);
        // The round that asks, which need not be the last of the block: one its limit stopped can follow it.
        var asking = run.Blocks.LastOrDefault(b => b.Block == block && b.Status == "asking");
        if (asking == null)
            throw Refused($"Der Baustein '{block}' wartet auf keine Antwort.", $"The block '{block}' does not wait for an answer.");
        if (round != null && asking.Round != round)
            throw Refused($"Die Frage von Runde {round + 1} von '{block}' ist nicht mehr offen. Den Lauf neu laden.",
                $"The question of round {round + 1} of '{block}' is no longer open. Load the run again.");
        if (asking.Session is not { } session)
            throw Refused($"Der Baustein '{block}' hat keine Session für die Antwort.", $"The block '{block}' has no session for the answer.");
        var card = asking.Dialog?.LastOrDefault()?.WaitsOnCard == true;
        try
        {
            if (card) await Alta(run.Project, "alta.session.status", ["session", "status", session], null, token);
            else
            {
                canvasAnswers[session] = text.Trim();
                await Alta(run.Project, "alta.session.submitted", ["session", "send", session, "--stdin", "--no-wait"], text.Trim(), token);
            }
        }
        catch (IOException error) when (error.Message.StartsWith("session.notFound:", StringComparison.Ordinal))
        {
            // The session is gone, as when a person deleted it: the block starts again in a new one, and asks anew
            // if it still needs to.
            canvasAnswers.TryRemove(session, out _);
            await factory.Retry(runId, block, by: by, round: asking.Round);
            throw Refused($"Die Session des Bausteins '{block}' gibt es nicht mehr. Der Baustein startet in einer neuen Session und fragt, falls nötig, erneut.",
                $"The session of the block '{block}' is gone. The block starts again in a new session and asks again if it needs to.");
        }
        if (card) throw new InvalidOperationException(DialogEntry.AnswerOnCard.ToWire());
        return await factory.GetRun(runId, false);
    }

    [GeneratedRegex(@"\A(?:git@github\.com:|https://github\.com/|ssh://git@github\.com/)([a-z0-9._-]+)/([a-z0-9._-]+?)(?:\.git)?/?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GithubRemote();

    [GeneratedRegex(@"\A[a-zA-Z0-9][a-zA-Z0-9-]*\z")]
    private static partial Regex WorkItemId();

    private static async Task<string> Origin(string directory, CancellationToken token)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "remote", "get-url", "origin" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("git did not start.");
        var output = await process.StandardOutput.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        return process.ExitCode == 0 ? output.Trim() : "";
    }

    // What a start names as its source, read from CodeAlta: the task of a run and where it comes from.
    // An issue also gives the branch to work from when none is named: the default branch of the project.
    // language: the language of the run, for the task that is written when none was given.
    private async Task<(string Task, RunSource? Source, string? TargetBranch)> Source(string project, string? kind, string? id, string? task, string? targetBranch, string language, CancellationToken token)
    {
        task = task?.Trim();
        targetBranch = string.IsNullOrWhiteSpace(targetBranch) ? null : targetBranch.Trim();
        var german = language == "de";
        if (kind == "workItem")
        {
            if (id == null || !WorkItemId().IsMatch(id)) throw Refused("Die ID oder Kurz-ID des Workitems angeben.", "Give the id or short id of the work item.");
            var row = (await Alta(project, "alta.task", ["task", "show", id, "--project", project], null, token)).Single();
            string full = Field(row, "id")!, shortId = Field(row, "shortId") ?? full, title = Field(row, "title") ?? full;
            if (full != id && shortId != id) throw Refused("CodeAlta lieferte ein anderes Workitem.", "CodeAlta returned another work item.");
            var body = string.Join("\n\n", new[] { Field(row, "summary"), Field(row, "markdown") }.Where(part => !string.IsNullOrWhiteSpace(part)));
            return (string.IsNullOrEmpty(task) ? $"{shortId} · {title}" : task, new RunSource("workItem", shortId, title, null, body, [], []), targetBranch);
        }
        if (kind == "issue")
        {
            if (!int.TryParse(id?.TrimStart('#'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number <= 0)
                throw Refused("Eine positive Issue-Nummer angeben.", "Give a positive issue number.");
            var facts = await ProjectOf(project, token, fresh: true);
            var remote = GithubRemote().Match(await Origin(facts.Directory, token));
            if (!remote.Success) throw Refused("Für einen Start aus einem Issue muss origin auf ein GitHub-Repository zeigen.", "To start from an issue, origin must point to a GitHub repository.");
            var url = $"https://github.com/{remote.Groups[1].Value}/{remote.Groups[2].Value}/issues/{number}";
            var row = (await Alta(project, "alta.issue", ["issue", "show", number.ToString(), "--project", project, "--tracker", "github", "--kind", "issue"], null, token)).Single();
            if (!string.Equals(Field(row, "url"), url, StringComparison.OrdinalIgnoreCase))
                throw Refused("Das gelesene Issue gehört nicht zum GitHub-Repository von origin.", "The issue that was read does not belong to the GitHub repository of origin.");
            var title = Field(row, "title") ?? "#" + number;
            var labels = row.TryGetProperty("labels", out var named) && named.ValueKind == JsonValueKind.Array
                ? named.EnumerateArray().Select(label => label.ValueKind == JsonValueKind.String ? label.GetString()! : label.GetRawText()).ToArray() : [];
            var comments = row.TryGetProperty("comments", out var said) && said.ValueKind == JsonValueKind.Array
                ? said.EnumerateArray().Select(comment => Field(comment, "body") is { } text
                    ? Said(Field(comment, "author"), Field(comment, "createdAt") ?? Field(comment, "created_at"), text) : comment.GetRawText()).ToArray() : [];
            targetBranch ??= facts.DefaultBranch ?? throw Refused("Das Projekt hat keinen Standardbranch. Den Zielbranch angeben.", "The project has no default branch. Name the target branch.");
            return (string.IsNullOrEmpty(task) ? (german ? $"Bearbeite GitHub-Issue #{number}: {title} ({url})." : $"Work on GitHub issue #{number}: {title} ({url}).") : task,
                new RunSource("issue", number.ToString(), title, url, Field(row, "description"), labels, comments), targetBranch);
        }
        if (kind == "pr")
        {
            if (!int.TryParse(id?.TrimStart('#'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || number <= 0)
                throw Refused("Eine positive Pull-Request-Nummer angeben.", "Give a positive pull request number.");
            var facts = await ProjectOf(project, token, fresh: true);
            var remote = GithubRemote().Match(await Origin(facts.Directory, token));
            if (!remote.Success) throw Refused("Für einen Start aus einem Pull Request muss origin auf ein GitHub-Repository zeigen.", "To start from a pull request, origin must point to a GitHub repository.");
            var repository = $"{remote.Groups[1].Value}/{remote.Groups[2].Value}";
            var url = $"https://github.com/{repository}/pull/{number}";
            var pr = JsonSerializer.Deserialize<JsonElement>(await RunGh(["api", $"repos/{repository}/pulls/{number}"], null, token));
            var title = Field(pr, "title") ?? "#" + number;
            var headRef = pr.TryGetProperty("head", out var head) ? Field(head, "ref") : null;
            var baseRef = pr.TryGetProperty("base", out var @base) ? Field(@base, "ref") : null;
            var stub = new RunSource("pr", number.ToString(), title, url, Field(pr, "body"), [], [], headRef, baseRef);
            var full = (await ReadSource(stub)) ?? stub;
            targetBranch ??= full.BaseBranch ?? facts.DefaultBranch;
            return (string.IsNullOrEmpty(task) ? (german ? $"Prüfe Pull Request #{number}: {title} ({url})." : $"Review pull request #{number}: {title} ({url}).") : task,
                full, targetBranch);
        }
        if (string.IsNullOrEmpty(task)) throw Refused("Auftrag eingeben.", "Enter a task.");
        return (task, null, targetBranch);
    }

    // A bare name is the project's workflow when it has one, else the shared one of that name, as for presets and
    // subflows; when neither is there it stays the project's, so the fault names the project.
    private static string WorkflowName(string projectDirectory, string workflow) =>
        workflow.Contains('/') || File.Exists(Path.Combine(projectDirectory, ".alta", "factory", "workflows", workflow, "workflow.json"))
            || !File.Exists(Path.Combine(Home, "workflows", workflow, "workflow.json"))
            ? workflow : "shared/" + workflow;

    // The address of a workflow of a project a person names: projects/<project>/<name>, or shared/<name>.
    private async Task<string> WorkflowAddress(string project, string workflow, CancellationToken token)
    {
        var directory = await ProjectDirectory(project, token);
        var named = WorkflowName(directory, workflow);
        return named.Contains('/') ? named : $"projects/{Path.GetFileName(directory)}/{named}";
    }

    // The folders of the further repositories a start names: a full path is taken as it is, anything else is read as the
    // id or slug of a project of CodeAlta. The service checks that each is a repository.
    private async Task<Dictionary<string, string>?> RepoFolders(string project, Dictionary<string, string>? repos, CancellationToken token)
    {
        if (repos is not { Count: > 0 }) return null;
        var folders = new Dictionary<string, string>();
        foreach (var (name, value) in repos)
        {
            var given = value.Trim();
            if (given.Length == 0 || Path.IsPathFullyQualified(given)) { folders[name] = given; continue; }
            try { folders[name] = Facts((await Alta(project, "alta.project.detail", ["project", "show", given], null, token)).Single()).Directory; }
            catch (Exception error) when (error is IOException or InvalidOperationException or KeyNotFoundException)
            {
                throw Refused($"Repository '{name}': '{given}' ist kein voller Pfad und kein Projekt von CodeAlta.", $"Repository '{name}': '{given}' is no full path and no project of CodeAlta.");
            }
        }
        return folders;
    }

    private async Task<RunInfo> StartRun(IFactoryService factory, string project, string? space, string language, string workflow,
        string? kind, string? id, string? task, string? targetBranch, string? concurrencyKey, RunOrigin origin, CancellationToken token, Dictionary<string, string>? inputs = null,
        Dictionary<string, string>? repos = null, string? restartOf = null, bool replaceActive = false)
    {
        var directory = await ProjectDirectory(project, token);
        var name = Path.GetFileName(directory);
        if (workflow.StartsWith("projects/", StringComparison.Ordinal) && workflow.Split('/')[1] != name)
            throw Refused($"Der Workflow {workflow} gehört nicht zum Projekt {name}. Das Projekt mit --project wählen.",
                $"The workflow {workflow} does not belong to the project {name}. Choose the project with --project.");
        var source = await Source(project, kind, id, task, targetBranch, language, token);
        var named = WorkflowName(directory, workflow);
        var address = named.Contains('/') ? named : $"projects/{name}/{named}";
        var request = new StartRunRequest(address, project, directory, source.Task, space, language, source.Source, source.TargetBranch, concurrencyKey, origin, inputs,
            await RepoFolders(project, repos, token), restartOf);
        return replaceActive ? await factory.Cancel(restartOf!, replacement: request) : await factory.StartRun(request);
    }

    // Cancels a run on its way and starts its workflow again, as the workflow is now, from the same source, with the
    // same task, inputs and folders of repositories: a run keeps the workflow it started with, so a change to the
    // workflow needs a new run.
    // The target branch of an issue or pull request is read again, as at any start; a run of text keeps its own.
    private async Task<RunInfo> Restart(IFactoryService factory, string project, string? space, string language, string runId, RunOrigin origin, CancellationToken token)
    {
        var run = await factory.GetRun(runId, false);
        if (run.Project != project) throw Refused("Der Lauf gehört zu einem anderen Projekt.", "The run belongs to another project.");
        var kind = run.Source?.Kind ?? "text";
        // The new run says which one it replaces.
        return await StartRun(factory, project, space, language, run.Workflow, kind, run.Source?.Id, run.Task,
            kind is "issue" or "pr" ? null : run.TargetBranch, null, origin, token, run.Inputs is { Count: > 0 } inputs ? inputs : null,
            run.Repos is { Length: > 0 } repos ? repos.ToDictionary(r => r.Name, r => r.Directory) : null, runId,
            replaceActive: run.Status is "running" or "blocked" or "queued");
    }

    private static string Markdown(RunReport report, string language)
    {
        var text = new StringBuilder("# " + report.Title + "\n");
        foreach (var section in report.Sections)
        {
            text.Append("\n## ").Append(section.Heading.In(language)).Append('\n');
            foreach (var line in section.Lines) text.Append(section.Lines.Length == 1 ? "" : "- ").Append(line).Append('\n');
        }
        return text.ToString();
    }

    public override IEnumerable<PluginAltaCommandContribution> GetAltaCommands()
    {
        yield return new PluginAltaCommandContribution
        {
            Path = "factory",
            Description = "Start a workflow of the Factory service for this project, or another one with --project, from text, a work item, a GitHub issue, or a pull request; inspect runs and reports; decide at a wait block, retry a block, cancel a run, or clean up its worktree; check a workflow; install samples.",
            Policy = new PluginAltaCommandPolicy { IsMutating = true },
            CreateCommandNode = CreateCommands
        };
    }

    private AltaCommand CreateCommands(PluginAltaCommandContext context)
    {
        var root = new AltaCommand("factory", "Workflows of the Factory service for the project of the calling session, or for the project of --project.") { new CommandUsage(), new HelpOption() };

        string? workflow = null, issue = null, pr = null, workItem = null, target = null, projectRef = null, concurrencyKey = null; var stdin = false;
        var start = new AltaCommand("start", "Start a workflow of the project. The task comes from stdin, a work item, a GitHub issue, or a pull request.") { new CommandUsage(), new HelpOption() };
        start.Add("workflow=", "The address of the workflow: projects/<project>/<name>, shared/<name>, or only <name>.", value => workflow = value);
        start.Add("project=", "The project to start in: its id, slug or path. Defaults to the project of the calling session.", value => projectRef = value);
        start.Add("work-item=", "A task of CodeAlta in this project: its id or short id.", value => workItem = value);
        start.Add("issue=", "The number of an issue in the GitHub repository of the project.", value => issue = value);
        start.Add("pr=", "The number of a pull request in the GitHub repository of the project.", value => pr = value);
        start.Add("target-branch=", "The branch of origin to work from. For an issue it defaults to the default branch of the project.", value => target = value);
        start.Add("concurrency-key=", "Override the workflow's key. Only one active run may hold the key per project and source.", value => concurrencyKey = value);
        start.Add("stdin", "Read the task, or what to add to the issue, PR or work item, from standard input.", _ => stdin = true);
        var inputs = new Dictionary<string, string>();
        start.Add("input=", "A value of an input of the workflow, as name=value; once per input.", value =>
        {
            var equals = value?.IndexOf('=') ?? -1;
            if (value == null || equals <= 0) throw new InvalidOperationException("Give an input as name=value.");
            inputs[value[..equals].Trim()] = value[(equals + 1)..];
        });
        start.Add("inputs=", "The values of inputs of the workflow as one JSON object of names and texts, as a script gives them.", value =>
        {
            Dictionary<string, string>? given;
            try { given = JsonSerializer.Deserialize<Dictionary<string, string>>(value ?? ""); }
            catch (JsonException) { given = null; }
            foreach (var (name, text) in given ?? throw new InvalidOperationException("Give --inputs as a JSON object of names and texts, such as {\"version\":\"1.2.0\"}."))
                inputs[name] = text;
        });
        // A malformed value is reported when the command runs, as the fault of the start, rather than while its options are read.
        var repos = new Dictionary<string, string>();
        string? reposFault = null;
        start.Add("repo=", "Where a further repository of the workflow lies, as name=folder: a full path, or the id or slug of a project of CodeAlta; once per repository.", value =>
        {
            var equals = value?.IndexOf('=') ?? -1;
            if (value == null || equals <= 0) reposFault ??= "Give a repository as name=folder.";
            else repos[value[..equals].Trim()] = value[(equals + 1)..];
        });
        start.Add("repos=", "The folders of the further repositories of the workflow as one JSON object of names and folders, as a script gives them.", value =>
        {
            Dictionary<string, string>? given;
            try { given = JsonSerializer.Deserialize<Dictionary<string, string>>(value ?? ""); }
            catch (JsonException) { given = null; }
            if (given == null) reposFault ??= "Give --repos as a JSON object of names and folders, such as {\"service\":\"/src/service\"}.";
            else foreach (var (name, folder) in given) repos[name] = folder;
        });
        start.Add((_, _) => Run(context, "start", async (factory, project, token) =>
        {
            if (string.IsNullOrWhiteSpace(workflow)) throw new InvalidOperationException("Name the workflow with --workflow.");
            if (reposFault != null) throw new InvalidOperationException(reposFault);
            var sources = new[] { issue, pr, workItem }.Count(v => v != null);
            if (sources > 1) throw new InvalidOperationException("Give one source: --issue, --pr or --work-item.");
            if (sources == 0 && !stdin) throw new InvalidOperationException("Give the task with --stdin, or a source with --issue, --pr or --work-item.");
            var (space, origin) = await MayStart(context, project, token);
            var task = stdin ? await context.Stdin.ReadToEndAsync(token) : null;
            var sourceKind = issue != null ? "issue" : pr != null ? "pr" : workItem != null ? "workItem" : "text";
            return Shown(await StartRun(factory, project, space, HostLanguage, workflow, sourceKind, issue ?? pr ?? workItem, task, target, concurrencyKey, origin, token,
                inputs.Count == 0 ? null : inputs, repos.Count == 0 ? null : repos));
        }, projectRef));
        root.Add(start);

        string? restarted = null;
        var restart = new AltaCommand("restart", "Cancel a run on its way and start its workflow again as it is now, from the same source, with the same task, inputs and folders of repositories: a run keeps the workflow it started with, so a changed workflow needs a new run.") { new CommandUsage(), new HelpOption() };
        restart.Add("<run-id>", "The id of the run.", value => restarted = value);
        restart.Add((_, _) => Run(context, "restart", async (factory, project, token) =>
        {
            var (space, origin) = await MayStart(context, project, token);
            return Shown(await Restart(factory, project, space, HostLanguage, Required(restarted, "the id of the run"), origin, token));
        }));
        root.Add(restart);

        string? kept = null, keptLabel = null;
        var checkpoint = new AltaCommand("checkpoint", "Keep the files of a run as they are now, as a checkpoint: a commit under refs/factory/<run-id>/<number> of its repositories, in no branch and no push, which changes nothing in the worktree. The answer says whether it is complete and what it leaves out.") { new CommandUsage(), new HelpOption() };
        checkpoint.Add("<run-id>", "The id of the run.", value => kept = value);
        checkpoint.Add("label=", "A few words that say what this state is.", value => keptLabel = value);
        checkpoint.Add((_, _) => Run(context, "checkpoint", async (factory, _, _) => Shown(await factory.CreateCheckpoint(Required(kept, "the id of the run"), keptLabel, Caller(context))), needsProject: false));
        root.Add(checkpoint);

        string? continued = null, continueWorkflow = null, confirmed = null;
        var dryRun = false; var allowEffects = false; var allowSkippedGates = false; var fresh = false; var migrating = false;
        var continueInputs = new Dictionary<string, string>();
        var continueFrom = new List<string>();
        var continueReset = new List<string>();
        var continueMap = new List<BlockMap>();
        var go = new AltaCommand("continue", "Continue a run in its worktree as a new run, with the version of the workflow the run started with; --migrate takes the workflow as it is now instead. The run ends as continued, and the new one goes on at the blocks where it stood, with the latest result of each of its blocks carried over; one that had finished begins at the start. --from names other blocks to go on at, a block alone (the token before it) or with a port as <block>.<port> (the token behind it, on every connection of that port, which counts for maxReturns); --map gives a result whose block got another id to the block it is now; --fresh begins at the start and carries nothing, every check and review anew. --dry-run shows what would happen and gives the confirmation; --confirm with it continues, and --stdin gives the new run a task of its own.") { new CommandUsage(), new HelpOption() };
        go.Add("<run-id>", "The id of the run to continue.", value => continued = value);
        go.Add("migrate", "Go on with the workflow as it is now instead of the version the run started with: a corrected workflow is taken up only so. The preview names the changes either way. Give the same as with --dry-run.", _ => migrating = true);
        go.Add("workflow=", "With --migrate, another workflow to go on with: projects/<project>/<name>, shared/<name>, or only <name>. Defaults to the workflow of the run.", value => continueWorkflow = value);
        go.Add("dry-run", "Show what would happen, and change nothing: the files that would be kept, what lies between the project and the worktree, what acts outward.", _ => dryRun = true);
        go.Add("confirm=", "The confirmation of the preview. Continuing is refused when anything it showed has changed since.", value => confirmed = value);
        go.Add("allow-effects", "Continue although the run acted outward already and the workflow has blocks that can do so again.", _ => allowEffects = true);
        go.Add("allow-skipped-gates", "Continue although the token passes a Quality gates block without a result of its own that took the port it takes: a merge of the new run does not check it. A person gives this, not the session of an agent.", _ => allowSkippedGates = true);
        go.Add("from=", "Where to go on instead of where the run stood: a block (the token before it), or <block>.<port> (the token behind the block, on every connection of that port: they count as ways back where they send work back); once each. Give the same as with --dry-run.", value => continueFrom.Add(value ?? ""));
        go.Add("reset=", "A port as <block>.<port> whose connections count their ways back anew in the new run: their counters run on across continued runs otherwise. A person gives this, not the session of an agent; once each. Give the same as with --dry-run.", value => continueReset.Add(value ?? ""));
        go.Add("fresh", "Begin at the start of the workflow and carry nothing over: every check and review runs anew, and the results of the run are history in the prompts. Give the same as with --dry-run.", _ => fresh = true);
        go.Add("map=", "A block of the run whose id changed, as old=new: its result, and where the run stood at it, go on as those of the block new; once per block. Give the same as with --dry-run.", value =>
        {
            // As written: the preview says what is wrong with a side that is empty, or with one id given twice.
            var equals = value?.IndexOf('=') ?? -1;
            if (value == null || equals < 0) throw new InvalidOperationException("Give a mapping as old=new.");
            continueMap.Add(new BlockMap(value[..equals], value[(equals + 1)..]));
        });
        go.Add("stdin", "Read what the new run is to do from standard input; without it the new run keeps the task of the run, unless it begins at the start.", _ => { });
        go.Add("input=", "A value of an input of the workflow, as name=value, instead of the one the run had; once per input.", value =>
        {
            var equals = value?.IndexOf('=') ?? -1;
            if (value == null || equals <= 0) throw new InvalidOperationException("Give an input as name=value.");
            continueInputs[value[..equals].Trim()] = value[(equals + 1)..];
        });
        go.Add((_, _) => Run(context, "continue", async (factory, _, token) =>
        {
            if (dryRun == (confirmed != null)) throw new InvalidOperationException("Give --dry-run for the preview, or --confirm with the confirmation it gave.");
            if (continueWorkflow != null && !migrating)
                throw new InvalidOperationException("--workflow names the workflow to migrate to: give it with --migrate. Without --migrate the run goes on with the version of its own workflow.");
            var run = await factory.GetRun(Required(continued, "the id of the run"), false);
            var address = continueWorkflow == null ? run.Workflow : await WorkflowAddress(run.Project, continueWorkflow, token);
            var inputs = continueInputs.Count > 0 ? continueInputs : null;
            string[]? from = continueFrom.Count > 0 ? continueFrom.ToArray() : null;
            var map = continueMap.Count > 0 ? continueMap.ToArray() : null;
            string[]? reset = continueReset.Count > 0 ? continueReset.ToArray() : null;
            if (dryRun) return Shown(await factory.PreviewContinue(run.Id, address, inputs, Caller(context), from, fresh, map, reset, migrating));
            var (_, origin) = await MayStart(context, run.Project, token);
            return Shown(await factory.ContinueRun(new ContinueRunRequest(run.Id, address, await context.Stdin.ReadToEndAsync(token), confirmed!, allowEffects, inputs, origin, HostLanguage,
                from, fresh, map, allowSkippedGates, reset, migrating)));
        }, needsProject: false));
        root.Add(go);

        string? resetRun = null, resetPort = null;
        var returns = new AltaCommand("returns", "The counters of the ways back of a run: how often each connection with maxReturns sent work back, counted across the runs that continue one another (alta factory show gives them as returns).") { new CommandUsage(), new HelpOption() };
        var returnsReset = new AltaCommand("reset", "Count the ways back of the connections of a port anew from now on, at a run that runs or stands, as an event of the run with who did it. A block the limit had stopped goes on once retried: the answer names it (retry, next). A person resets a counter: from the session of an agent the command is refused, as an agent that lifts its own limit would have none.") { new CommandUsage(), new HelpOption() };
        returnsReset.Add("<run-id>", "The id of the run.", value => resetRun = value);
        returnsReset.Add("<block.port>", "The port, as <block>.<port>, such as owner.rework.", value => resetPort = value);
        returnsReset.Add((_, _) => Run(context, "returns.reset", async (factory, _, _) =>
        {
            var reset = await factory.ResetReturns(Required(resetRun, "the id of the run"), Required(resetPort, "the port as <block>.<port>"), Caller(context));
            // A block the limit had stopped stays stopped until it is retried: the answer says which, as its event does.
            var retry = reset.Retry;
            return new
            {
                reset.Block, reset.Port, Retry = retry, Next = retry.Length == 0 ? null : string.Join("; ", retry.Select(block => $"alta factory retry {reset.Run.Id} --block {block}"))
                    + (retry.Length == 1 ? $" lets '{retry[0]}', which the limit stopped, go on." : $" let {string.Join(", ", retry.Select(b => $"'{b}'"))}, which the limit stopped, go on."),
                Run = Shown(reset.Run)
            };
        }, needsProject: false));
        returns.Add(returnsReset);
        root.Add(returns);

        string? stopped = null, why = null;
        var cancel = new AltaCommand("cancel", "End a run that is on its way: its commands are stopped and nothing more starts. The sessions of its agents and its worktrees stay, those of its further repositories too.") { new CommandUsage(), new HelpOption() };
        cancel.Add("<run-id>", "The id of the run.", value => stopped = value);
        cancel.Add("note=", "Why the run is ended, in a few words: it is kept with the run and counted with it.", value => why = value);
        cancel.Add((_, _) => Run(context, "cancel", async (factory, _, _) => Shown(await factory.Cancel(Required(stopped, "the id of the run"), why, Caller(context))), needsProject: false));
        root.Add(cancel);

        string? paused = null, pauseNote = null;
        var pause = new AltaCommand("pause", "Pause a run that is on its way: nothing new of it begins. What works finishes, and its result is kept; the blocks that come next wait. The run keeps its place in the line of its project, and the runs behind it wait too. It stands once no block works (pause.state: paused), and goes on with alta factory resume, or is continued or cancelled.") { new CommandUsage(), new HelpOption() };
        pause.Add("<run-id>", "The id of the run.", value => paused = value);
        pause.Add("note=", "Why the run is paused, in a few words: it is kept with the run.", value => pauseNote = value);
        pause.Add((_, _) => Run(context, "pause", async (factory, _, _) => Shown(await factory.Pause(Required(paused, "the id of the run"), pauseNote, Caller(context))), needsProject: false));
        root.Add(pause);

        string? resumed = null;
        var resume = new AltaCommand("resume", "Let a paused run go on: the blocks it held begin now. A person lifts the pause of a person: from the session of an agent the command is refused then.") { new CommandUsage(), new HelpOption() };
        resume.Add("<run-id>", "The id of the run.", value => resumed = value);
        resume.Add((_, _) => Run(context, "resume", async (factory, _, _) => Shown(await factory.Unpause(Required(resumed, "the id of the run"), Caller(context))), needsProject: false));
        root.Add(resume);

        string? listed = null;
        var list = new AltaCommand("list", "List the runs of the project, the newest first.") { new CommandUsage(), new HelpOption() };
        list.Add("project=", "The project whose runs to list: its id, slug or path. Defaults to the project of the calling session.", value => listed = value);
        list.Add((_, _) => Run(context, "list", async (factory, project, _) => (await factory.ListRuns(project)).Select(Summary).ToArray(), listed));
        root.Add(list);

        string? runId = null, shownInvocation = null;
        var show = new AltaCommand("show", "Show a run: where it stands and the output of every block.") { new CommandUsage(), new HelpOption() };
        show.Add("<run-id>", "The id of the run.", value => runId = value);
        show.Add("invocation=", "Show only the selected invocation attempt, including its private steps.", value => shownInvocation = value);
        show.Add((_, _) => Run(context, "show", async (factory, _, _) => shownInvocation == null
            ? Shown(await factory.GetRun(Required(runId, "the id of the run"), true))
            : await factory.GetInvocation(Required(runId, "the id of the run"), shownInvocation), needsProject: false));
        root.Add(show);

        var report = new AltaCommand("report", "Show the completion report of a run that has finished, as Markdown.") { new CommandUsage(), new HelpOption() };
        report.Add("<run-id>", "The id of the run.", value => runId = value);
        report.Add((_, _) => Run(context, "report", async (factory, _, _) => Markdown(await factory.GetReport(Required(runId, "the id of the run")), HostLanguage), needsProject: false));
        root.Add(report);

        string? block = null, port = null, note = null;
        var decisionAt = new InvocationOptions();
        var decide = new AltaCommand("decide", "Choose the port of a block that waits for a person. A person decides there: from the session of an agent the command is refused, unless the block says that an agent may decide (agentDecides).") { new CommandUsage(), new HelpOption() };
        decide.Add("<run-id>", "The id of the run.", value => runId = value);
        decide.Add("block=", "The block that waits.", value => block = value);
        decide.Add("port=", "The port to follow.", value => port = value);
        decide.Add("note=", "A note for the blocks that come after.", value => note = value);
        decisionAt.AddTo(decide);
        decide.Add((_, _) => Run(context, "decide", async (factory, _, _) =>
        {
            var id = Required(runId, "the id of the run");
            var name = Required(block, "the block with --block");
            var choice = Required(port, "the port with --port");
            if (decisionAt.Id == null) return Shown(await factory.Decide(id, name, choice, note, decisionAt.RootRound(), Caller(context)));
            var step = decisionAt.Step(name);
            return Shown(FromAgent(context) ? await factory.DecideInInvocation(id, step, choice, note)
                : await LocalInvocationDecision(factory, id, step, choice, note, context.CancellationToken));
        }, needsProject: false));
        root.Add(decide);

        string? asked = null; var answerStdin = false;
        var answerAt = new InvocationOptions();
        var answer = new AltaCommand("answer", "Answer the question a block of a run asks, with the text from standard input. The answer goes to the agent's session; a run from an issue or pull request gets it there too.") { new CommandUsage(), new HelpOption() };
        answer.Add("<run-id>", "The id of the run.", value => runId = value);
        answer.Add("block=", "The block that asks.", value => asked = value);
        answer.Add("stdin", "Read the answer from standard input.", _ => answerStdin = true);
        answerAt.AddTo(answer);
        answer.Add((_, token) => Run(context, "answer", async (factory, _, cancellation) =>
        {
            if (!answerStdin) throw new InvalidOperationException("Give the answer with --stdin.");
            var id = Required(runId, "the id of the run");
            var name = Required(asked, "the block with --block");
            var text = await context.Stdin.ReadToEndAsync(cancellation);
            return Shown(answerAt.Id == null
                ? await AnswerQuestion(id, name, text, Caller(context), cancellation, answerAt.RootRound())
                : await factory.AnswerInInvocation(id, answerAt.Step(name), text));
        }, needsProject: false));
        root.Add(answer);

        string? unsettledAnswer = null;
        var reviewAnswerAt = new InvocationOptions();
        var reviewAnswer = new AltaCommand("review-answer", "Review an uncertain answer in the CodeAlta window. Do not retry until you have checked its session.") { new CommandUsage(), new HelpOption() };
        reviewAnswer.Add("<run-id>", "The root run.", value => runId = value);
        reviewAnswer.Add("block=", "The block whose answer is uncertain.", value => unsettledAnswer = value);
        reviewAnswerAt.AddTo(reviewAnswer);
        reviewAnswer.Add((_, _) => Run(context, "review-answer", async (factory, _, _) =>
        {
            RequireLocalReviewer(context);
            var id = Required(runId, "the id of the run");
            var step = reviewAnswerAt.Step(Required(unsettledAnswer, "the block with --block"));
            return Shown(await LocalAnswerReview(factory, id, step, context.CancellationToken));
        }, needsProject: false));
        root.Add(reviewAnswer);

        string? failed = null, retryConfirmation = null;
        var fromStart = false;
        var retryPreview = false;
        var retryAt = new InvocationOptions();
        var retry = new AltaCommand("retry", "Run a block again that failed or was interrupted, or let a block its limit stopped run once more. What the block did before it failed, such as a comment it posted, is not done again. A person lets a block past its limit: from the session of an agent that retry is refused, as an agent that lifts its own limit would have none.") { new CommandUsage(), new HelpOption() };
        retry.Add("<run-id>", "The id of the run.", value => runId = value);
        retry.Add("block=", "The block to run again.", value => failed = value);
        retry.Add("from-start", "Run every step of the block again, also those that had a result.", _ => fromStart = true);
        retryAt.AddTo(retry);
        retry.Add("preview", "Inspect effects before retrying an invocation (without --block), or one of its blocks.", _ => retryPreview = true);
        retry.Add("confirm=", "The confirmation returned by a current invocation retry preview.", value => retryConfirmation = value);
        retry.Add((_, _) => Run(context, "retry", async (factory, _, _) =>
        {
            var id = Required(runId, "the id of the run");
            if (retryAt.Id == null)
            {
                if (retryPreview || retryConfirmation != null) throw new InvalidOperationException("Give --invocation to review an invocation retry.");
                return Shown(await factory.Retry(id, Required(failed, "the block with --block"), fromStart, Caller(context), retryAt.RootRound()));
            }
            if (fromStart || retryPreview && retryConfirmation != null) throw new InvalidOperationException("Use --preview or --confirm for an invocation retry, not --from-start.");
            var step = failed == null ? retryAt.Whole() : retryAt.Step(failed);
            if (retryPreview) return await factory.PreviewRetryInInvocation(id, retryAt.Id, step);
            return Shown(await factory.RetryInInvocation(id, retryAt.Id, step, Required(retryConfirmation, "--preview first and then --confirm"), Caller(context)));
        }, needsProject: false));
        root.Add(retry);

        string? stopInvocation = null; var stopPreview = false;
        var reviewStop = new AltaCommand("review-stop", "Review an uncertain stop in the CodeAlta window; no work or worker is settled by this review.") { new CommandUsage(), new HelpOption() };
        reviewStop.Add("<run-id>", "The root run.", value => runId = value);
        reviewStop.Add("invocation=", "The stopped invocation attempt; omit it to review the root stop.", value => stopInvocation = value);
        reviewStop.Add("preview", "Show the open calls and any unsettled child attempts without requesting confirmation.", _ => stopPreview = true);
        reviewStop.Add((_, _) => Run(context, "review-stop", async (factory, _, _) =>
        {
            var id = Required(runId, "the id of the run");
            if (stopPreview) return await factory.PreviewStopReview(id, stopInvocation);
            RequireLocalReviewer(context);
            return Shown(await InLocalReview("stop-work", id, stopInvocation, null,
                ticket => factory.ReviewStop(id, stopInvocation, ticket), context.CancellationToken));
        }, needsProject: false));
        root.Add(reviewStop);

        string? mergeCall = null, mergeOutcome = null;
        var reviewMerge = new AltaCommand("review-merge", "Inspect uncertain merge calls or verify one in the CodeAlta window.") { new CommandUsage(), new HelpOption() };
        reviewMerge.Add("<run-id>", "The root run of the journaled merge.", value => runId = value);
        reviewMerge.Add("call=", "The exact call key; omit it to list uncertain merges.", value => mergeCall = value);
        reviewMerge.Add("outcome=", "applied or not-applied, after inspecting GitHub; confirmed separately in the CodeAlta window.", value => mergeOutcome = value);
        reviewMerge.Add((_, _) => Run(context, "review-merge", async (factory, _, _) =>
        {
            var id = Required(runId, "the id of the run");
            if (mergeCall == null && mergeOutcome == null) return await factory.ListMergeReviews(id);
            RequireLocalReviewer(context);
            if (mergeOutcome is not ("applied" or "not-applied")) throw new InvalidOperationException("Give --outcome applied or not-applied.");
            var call = Required(mergeCall, "the exact --call");
            return Shown(await InLocalReview("merge-" + mergeOutcome, id, null, call,
                ticket => factory.ReviewMerge(id, call, mergeOutcome == "applied", ticket), context.CancellationToken));
        }, needsProject: false));
        root.Add(reviewMerge);

        var samples = new AltaCommand("samples", "The samples of the plugin: agent presets, workflows, and an automation that starts issue-triage when an issue gets a label. Installed, they are copies of your own; what exists is kept.") { new CommandUsage(), new HelpOption() };
        string? sampleProject = null, sampleLabel = null; bool presets = false, flows = false, withAutomation = false, updateSamples = false;
        void SampleOptions(AltaCommand command)
        {
            command.Add("project=", "Install into this project (its .alta/factory): its id, slug or path. Without it, shared, for every project.", value => sampleProject = value);
            command.Add("automation", "The automation too, in --project or the project of the calling session. It is made off: you switch it on in the Automations tab.", _ => withAutomation = true);
            command.Add("label=", "The label of an issue that starts the automation; factory by default.", value => sampleLabel = value);
        }
        var sampleList = new AltaCommand("list", "List the samples and whether each is already there.") { new CommandUsage(), new HelpOption() };
        SampleOptions(sampleList);
        sampleList.Add((_, _) => Run(context, "samples.list", async (_, project, token) =>
            await ListSamples(sampleProject == null ? null : await ProjectDirectory(project, token), withAutomation ? project : null, sampleLabel ?? SampleLabel, token), sampleProject));
        var sampleInstall = new AltaCommand("install", "Install samples: --presets, --workflows, --automation, or all three when none is given.") { new CommandUsage(), new HelpOption() };
        sampleInstall.Add("presets", "The agent presets.", _ => presets = true);
        sampleInstall.Add("workflows", "The workflows.", _ => flows = true);
        sampleInstall.Add("update", "Also replace the copies that differ from their samples (outdated in list); each is backed up to $FACTORY_HOME/backups first.", _ => updateSamples = true);
        SampleOptions(sampleInstall);
        sampleInstall.Add((_, _) => Run(context, "samples.install", async (_, project, token) =>
        {
            string[] kinds = !presets && !flows && !withAutomation ? ["preset", "workflow", "automation"]
                : [.. new[] { presets ? "preset" : null, flows ? "workflow" : null, withAutomation ? "automation" : null }.OfType<string>()];
            return await InstallSamples(sampleProject == null ? null : await ProjectDirectory(project, token), kinds, project, sampleLabel ?? SampleLabel, token, update: updateSamples);
        }, sampleProject));
        samples.Add(sampleList);
        samples.Add(sampleInstall);
        root.Add(samples);

        // The model profiles of this computer, as the settings page and the canvas edit them: every project uses them.
        var models = new AltaCommand("models", "The model profiles of this computer: names that agent blocks, presets and workflows choose a model or a tier by. Every project of this computer uses them.") { new CommandUsage(), new HelpOption() };
        var modelList = new AltaCommand("list", "List the model profiles.") { new CommandUsage(), new HelpOption() };
        modelList.Add((_, _) => Run(context, "models.list", async (factory, _, _) => await factory.ListModelProfiles(), needsProject: false));
        string? profileName = null, profileModel = null, profileTier = null, profileReasoning = null, profileFrom = null;
        var modelSet = new AltaCommand("set", "Create a model profile, or change one: exactly one of --model and --tier, and --reasoning if wanted. Ask the person first: every project of this computer uses it.") { new CommandUsage(), new HelpOption() };
        modelSet.Add("<name>", "The name of the profile.", value => profileName = value);
        modelSet.Add("model=", "The model, as provider:model.", value => profileModel = value);
        modelSet.Add("tier=", "A tier instead of a model: quick, standard or complex.", value => profileTier = value);
        modelSet.Add("reasoning=", "The reasoning effort, such as low, medium or high.", value => profileReasoning = value);
        modelSet.Add("rename-from=", "The profile this one replaces under its new name; workflows that name the old name are not changed.", value => profileFrom = value);
        modelSet.Add((_, _) => Run(context, "models.set", async (factory, _, _) =>
            await factory.SaveModelProfile(new ModelProfile(Required(profileName, "the name of the profile"), profileModel, profileTier, profileReasoning), profileFrom), needsProject: false));
        string? deletedProfile = null;
        var modelDelete = new AltaCommand("delete", "Delete a model profile. Ask the person first: workflows that name it no longer start until it is there again.") { new CommandUsage(), new HelpOption() };
        modelDelete.Add("<name>", "The name of the profile.", value => deletedProfile = value);
        modelDelete.Add((_, _) => Run(context, "models.delete", async (factory, _, _) => await factory.DeleteModelProfile(Required(deletedProfile, "the name of the profile")), needsProject: false));
        models.Add(modelList);
        models.Add(modelSet);
        models.Add(modelDelete);
        root.Add(models);

        string? checkedName = null, checkProject = null;
        var check = new AltaCommand("check", "Check a workflow as a run would start it: its faults, none when it can start. Run it after changing a workflow, a preset or a subflow.") { new CommandUsage(), new HelpOption() };
        check.Add("<workflow>", "The name of the workflow, or shared/<name>.", value => checkedName = value);
        check.Add("project=", "The project of the workflow: its id, slug or path. Defaults to the project of the calling session.", value => checkProject = value);
        check.Add(async (_, _) =>
        {
            // Like any command that checks, it ends with an error when it found faults; they are in its answer.
            var faulty = false;
            var code = await Run(context, "check", async (factory, project, token) =>
            {
                var directory = await ProjectDirectory(project, token);
                var document = await factory.ReadWorkflow(directory, WorkflowName(directory, Required(checkedName, "the workflow")));
                faulty = document.Errors.Length > 0;
                return new { document.Name, Ok = !faulty, Faults = document.Errors.Select(e => e.In(HostLanguage)).ToArray(), document.Folder };
            }, checkProject);
            return code == 0 && faulty ? 1 : code;
        });
        root.Add(check);

        string? schemaName = null, schemaProject = null, schemaVersion = null;
        var schema = new AltaCommand("schema", "Show workflow format capabilities, not the semantic checks of a workflow.") { new CommandUsage(), new HelpOption() };
        schema.Add("workflow=", "Inspect the format of a workflow, or shared/<name>.", value => schemaName = value);
        schema.Add("json-schema=", "Print only the JSON Schema of this format number.", value => schemaVersion = value);
        schema.Add("project=", "The project of the workflow.", value => schemaProject = value);
        schema.Add((_, _) => Run(context, "schema", async (factory, project, token) =>
        {
            if (schemaVersion != null)
            {
                if (schemaName != null || !int.TryParse(schemaVersion, out var version))
                    throw new InvalidOperationException("Give --json-schema <number> without --workflow.");
                return await factory.GetWorkflowSchema(version);
            }
            if (schemaName == null) return await factory.GetWorkflowFormats("", null);
            var directory = await ProjectDirectory(project, token);
            return await factory.GetWorkflowFormats(directory, WorkflowName(directory, schemaName));
        }, schemaProject, needsProject: schemaName != null));
        root.Add(schema);

        string? migration = null, migrationProject = null, confirmation = null, destination = null;
        bool allLocal = false, preview = false, migrationStdin = false, migrationNeeded = false;
        var reviewedSites = new List<string>();
        var migrate = new AltaCommand("migrate", "Preview a workflow migration. Apply only a single confirmed preview.") { new CommandUsage(), new HelpOption() };
        migrate.Add("<workflow>?", "Local workflow name or explicitly shared/<name>.", value => migration = value);
        migrate.Add("all", "Preview all local workflows.", _ => allLocal = true);
        migrate.Add("needed", "List saved local and shared workflows that need migration for format-4 calls; does not write.", _ => migrationNeeded = true);
        migrate.Add("dry-run", "Show changes and validation errors without writing.", _ => preview = true);
        migrate.Add("stdin", "Read the complete, manually reconciled target workflow from stdin. Give the same draft for preview and confirmation.", _ => migrationStdin = true);
        migrate.Add("reviewed=", "One site ID from this exact draft's preview. Repeat for each site; requires --stdin.", value =>
            reviewedSites.Add(value ?? ""));
        migrate.Add("confirm=", "The confirmation token from the preview.", value => confirmation = value);
        migrate.Add("to=", "The target format from the preview.", value => destination = value);
        migrate.Add("project=", "The project of the workflow.", value => migrationProject = value);
        migrate.Add(async (_, _) =>
        {
            var failed = false;
            var code = await Run(context, "migrate", async (factory, project, token) =>
            {
                if (migrationNeeded)
                {
                    if (migration != null || allLocal || preview || migrationStdin || confirmation != null || destination != null || reviewedSites.Count != 0)
                        throw new InvalidOperationException("Use --needed without migration or preview arguments.");
                    var inventory = await factory.ListWorkflowMigrationNeeds(await ProjectDirectory(project, token));
                    failed = inventory.Unchecked.Length > 0;
                    return inventory;
                }
                int? target = null;
                if (allLocal == (migration != null) || allLocal && (!preview || migrationStdin) || preview && (confirmation != null || destination != null))
                    throw new InvalidOperationException("Preview <workflow> or --all with --dry-run. Only a single workflow can be confirmed.");
                if (!migrationStdin && reviewedSites.Count > 0) throw new InvalidOperationException("--reviewed requires --stdin.");
                if (!preview)
                {
                    Required(confirmation, "--dry-run first, then --confirm <token> --to <format>");
                    if (!int.TryParse(destination, out var version)) throw new InvalidOperationException("Give --to <format>.");
                    target = version;
                }
                var directory = await ProjectDirectory(project, token);
                var results = migrationStdin
                    ? await factory.MigrateWorkflowDraft(directory, migration!, await context.Stdin.ReadToEndAsync(token), confirmation, target, reviewedSites.ToArray())
                    : await factory.MigrateWorkflows(directory, migration, confirmation, target);
                failed = results.Any(r => r.Errors.Length != 0);
                if (results.Any(r => r.Backup != null))
                    Announce("workflows.changed", migration?.StartsWith("shared/", StringComparison.Ordinal) == true ? null : project, new { });
                return results;
            }, migrationProject);
            return code == 0 && failed ? 1 : code;
        });
        root.Add(migrate);

        string? counted = null, countedProject = null, countedGroup = null, countedFrom = null, countedTo = null, countedRun = null; var countedDays = 0;
        var stats = new AltaCommand("stats", "Count the runs of the project, per workflow: how they ended, which block sent work back to which and how often, which checks fail, what was decided at each wait block and by whom, time and waiting, tokens and cost, by version of the workflow and by label or input. No model is used. Runs that a clean-up removed still count, by the facts kept of them.") { new CommandUsage(), new HelpOption() };
        stats.Add("workflow=", "Only this workflow: its name, or shared/<name>.", value => counted = value);
        stats.Add("days=", "Only the runs that started in the last days; all that are kept by default.", value => countedDays = int.TryParse(value, out var days) && days > 0 ? days : 0);
        stats.Add("from=", "Only the runs that started from this day or moment on: 2026-12-11, or 2026-12-11T08:30 (the time of this computer without a zone).", value => countedFrom = value);
        stats.Add("to=", "Only the runs that started up to this moment; a day alone includes that day.", value => countedTo = value);
        stats.Add("run=", "Only this run: its id.", value => countedRun = value);
        stats.Add("group=", "Only the runs of one group, as `groups` of the answer names them: label:bug, source:issue, input:environment=staging.", value => countedGroup = value);
        stats.Add("project=", "The project whose runs to count: its id, slug or path. Defaults to the project of the calling session.", value => countedProject = value);
        stats.Add((_, _) => Run(context, "stats", async (factory, project, _) =>
            JsonSerializer.Deserialize<JsonElement>(await factory.GetStats(project, counted, countedDays, countedGroup, countedFrom, countedTo, countedRun)), countedProject));
        root.Add(stats);

        string? judged = null, verdict = null, verdictNote = null;
        var verdictCommand = new AltaCommand("verdict", "Say how the result of a run turned out: good, acceptable or bad. It is kept with the run and counted with the runs of its workflow.") { new CommandUsage(), new HelpOption() };
        verdictCommand.Add("<run-id>", "The id of the run.", value => judged = value);
        verdictCommand.Add("as=", "The verdict: good, acceptable or bad.", value => verdict = value);
        verdictCommand.Add("note=", "Why, in a few words.", value => verdictNote = value);
        verdictCommand.Add((_, _) => Run(context, "verdict", async (factory, _, _) =>
            Shown(await factory.SetVerdict(Required(judged, "the id of the run"), Required(verdict, "the verdict with --as").Trim().ToLowerInvariant(), verdictNote, Caller(context))), needsProject: false));
        root.Add(verdictCommand);

        string? cleaned = null;
        var cleanup = new AltaCommand("cleanup", "Remove the git worktrees of a finished or cancelled run, its own and those of its further repositories (each only when clean), and the branch of each when the target branch of origin has its work. A worktree git keeps does not keep the others; the message names it.") { new CommandUsage(), new HelpOption() };
        cleanup.Add("<run-id>", "The id of the run.", value => cleaned = value);
        cleanup.Add((_, _) => Run(context, "cleanup", async (factory, _, _) => Shown(await factory.CleanupWorktree(Required(cleaned, "the id of the run"))), needsProject: false));
        root.Add(cleanup);
        return root;
    }

    // A run starts sessions of its own: a caller that may not do that itself must not do it this way. The space of the
    // caller's session holds the sessions of the run; a call from a session is an agent's, without one it comes from
    // a terminal or from a script of an automation.
    private async Task<(string? Space, RunOrigin Origin)> MayStart(PluginAltaCommandContext context, string project, CancellationToken token)
    {
        if (context.HasSourceToolGuardAsync != null && await context.HasSourceToolGuardAsync(token))
            throw new InvalidOperationException("The tool permissions of this automated run cannot be passed on to the sessions of a workflow.");
        if (context.ResolveSourceCommandRefusalAsync != null && await context.ResolveSourceCommandRefusalAsync("start a Factory workflow", token) is { } refusal)
            throw new InvalidOperationException(refusal);
        if (context.SourceSessionId is { } caller)
        {
            var status = (await Alta(project, "alta.session.status", ["session", "status", caller], null, token)).Single();
            if (status.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Object &&
                options.TryGetProperty("subSessions", out var sub) && sub.ValueKind == JsonValueKind.False)
                throw new InvalidOperationException("This session may not start further sessions, so it cannot start a workflow.");
        }
        var space = context.ResolveSourceSpaceIdAsync == null ? null : await context.ResolveSourceSpaceIdAsync(token);
        return (space, context.SourceSessionId is { } session ? new RunOrigin("agent", session) : new RunOrigin("alta"));
    }

    // Who calls a command on a run: the session of an agent, or a terminal or a script of an automation without one.
    private static RunOrigin Caller(PluginAltaCommandContext context) =>
        context.SourceSessionId is { } session ? new RunOrigin("agent", session) : new RunOrigin("alta");

    private sealed class InvocationOptions
    {
        public string? Id { get; private set; }
        private int? round, attempt, generation;

        public void AddTo(AltaCommand command)
        {
            command.Add("invocation=", "The exact invocation attempt id from show.", value => Id = value);
            command.Add("round=", "The zero-based round of the block.", value => round = Number(value, "round"));
            command.Add("attempt=", "The zero-based attempt of this invocation.", value => attempt = Number(value, "attempt"));
            command.Add("generation=", "The work generation from show (0 before a local retry).", value => generation = Number(value, "generation"));
        }

        public InvocationBlockRef Step(string block) => new(Required(Id, "--invocation"), block,
            round ?? throw new InvalidOperationException("Give --round from the invocation detail."),
            attempt ?? throw new InvalidOperationException("Give --attempt from the invocation detail."), generation ?? 0);

        public int? RootRound()
        {
            if (attempt != null || generation != null) throw new InvalidOperationException("Use --attempt and --generation with --invocation.");
            return round;
        }

        public InvocationBlockRef? Whole()
        {
            if (round != null || attempt != null || generation != null)
                throw new InvalidOperationException("For a whole invocation retry, use the exact --invocation id without block coordinates.");
            return null;
        }

        private static int Number(string? value, string name) =>
            int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
                ? number : throw new InvalidOperationException($"Give --{name} as a nonnegative integer.");
    }

    private static string Required(string? value, string what) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException("Give " + what + ".") : value;

    // The commands answer in the language of the host. The canvas chooses the language of its window itself.
    private static string HostLanguage => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de" : "en";

    private static object Summary(RunInfo run) => new { run.Id, run.Workflow, run.Status, run.Outcome, Pause = run.Pause?.State, run.Waiting, Error = run.Error?.In(HostLanguage), run.CreatedAt };

    private static object Shown(Checkpoint kept) => new
    {
        kept.Number, kept.At, kept.Kind, kept.State, kept.Label, kept.AfterBlock, kept.AfterRound, kept.By, Problem = kept.Problem?.In(HostLanguage), kept.Repos
    };

    private static object Shown(ContinuePreview preview) => new
    {
        preview.Run, preview.Workflow, preview.WorkflowFolder, preview.Migrate, Faults = preview.Faults.Select(f => f.In(HostLanguage)).ToArray(), Refused = preview.Refused?.In(HostLanguage),
        MigrateFaults = preview.MigrateFaults?.Select(f => f.In(HostLanguage)).ToArray(),
        preview.Worktree, preview.Branch, preview.Base, preview.CheckpointState, preview.Checkpoint, preview.Drift, preview.Done, preview.Possible, preview.Unclear, preview.UnclearRan,
        preview.Inputs, preview.DroppedInputs, preview.Changes, preview.NeedsEffects, preview.Fresh, preview.Entries, preview.Crossed, preview.Beside, preview.Passed, preview.Carried, preview.Skipped,
        preview.SkippedGates, preview.Returns,
        Left = preview.Left.Select(l => new { l.Block, l.Round, Why = l.Why.In(HostLanguage), l.Targets, l.Stood }).ToArray(), preview.Blocks, preview.Map,
        EntryFaults = preview.EntryFaults.Select(f => f.In(HostLanguage)).ToArray(), FaultsAt = preview.FaultsAt?.Select(f => new { f.At, Why = f.Why.In(HostLanguage) }).ToArray(), MapFaults = preview.MapFaults.Select(f => f.In(HostLanguage)).ToArray(), preview.Mapped, preview.Tokens, preview.Handover, preview.Confirmation
    };

    private static object Shown(RunInfo run) => new
    {
        run.Id, run.Workflow, run.Project, run.Status, run.Outcome, Error = run.Error?.In(HostLanguage), run.WorkflowChanged, run.Waiting, run.Task, run.Inputs, run.CreatedAt, run.EndedAt, run.ConcurrencyKey, run.Origin,
        run.RestartOf, run.RestartedBy, run.Cancellation, run.Verdict, run.Events, run.Continues, run.ContinuedBy, run.Invocations, run.StopReviewPending,
        run.InvocationMeasure,
        run.Walk, run.Tokens, run.Returns, run.Pause,
        Checkpoints = run.Checkpoints?.Select(Shown).ToArray(),
        Source = run.Source == null ? null : new { run.Source.Kind, run.Source.Id, run.Source.Title, run.Source.Url }, run.TargetBranch, run.TargetCommit, run.Worktree, run.Repos,
        Blocks = run.Blocks.Select(b => new { b.Block, b.Round, b.Status, b.Port, b.Output, Reason = b.Reason?.In(HostLanguage), b.Session, b.Question, b.QuestionUrl, b.Dialog, b.Brief,
            b.StartedAt, b.EndedAt, b.Cause, b.Usage, b.NotRun, b.Problem, b.Fault, b.Reasons, b.CarriedFrom, b.CarriedChanged, b.CarriedUnconfirmed, b.CarriedType, b.SentBack, b.CarriedWas, b.NeverBegan })
    };

    // The project of a command is the one --project names, else the one of the calling session. A command that needs
    // none, such as one on a run by its id, also runs where no session calls it, as from a terminal.
    private async ValueTask<int> Run(PluginAltaCommandContext context, string name, Func<IFactoryService, string, CancellationToken, Task<object>> action,
        string? projectRef = null, bool needsProject = true)
    {
        try
        {
            var caller = context.SourceProjectId;
            var factory = service ?? throw new InvalidOperationException("The Factory service is not connected: " + state + ".");
            var project = !string.IsNullOrWhiteSpace(projectRef) ? await ResolveProject(caller, projectRef, context.CancellationToken)
                : caller ?? (needsProject ? throw new InvalidOperationException("Name the project with --project, or run this command from a session of a project.") : "");
            var result = await action(factory, project, context.CancellationToken);
            context.Stdout.WriteLine(result is string text ? text : JsonSerializer.Serialize(new { type = "factory." + name, result }, Web));
            return 0;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A call the other version does not know fails here first: the message says why.
            var said = Message.FromWire(error.Message).In(HostLanguage) + (VersionsApart(serviceVersion) is { } apart ? " " + apart.In(HostLanguage) : "");
            context.Stderr.WriteLine(JsonSerializer.Serialize(new { type = "factory." + name + ".error", message = said }, Web));
            return 1;
        }
    }
}
