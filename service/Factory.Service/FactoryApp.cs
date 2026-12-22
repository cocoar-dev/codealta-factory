using System.Security.Cryptography;
using Factory.Contracts;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Factory.Service;

// Where a CodeAlta finds the service and what lets it in. Only the user of this computer can read the file.
public static class ServiceFile
{
    // Proof: a second secret, which the service never sends; it answers a challenge with it at /hello, so that a
    // CodeAlta knows it reached this service, not whatever took its port, before it sends the token.
    public sealed record Content(string Url, string Token, int ProcessId, string? Proof = null);

    public static string PathIn(string home) => Path.Combine(home, "service.json");

    // The file is made readable by its user alone as it is created (mode 0600, or on Windows an access list with only
    // the user), written in full under another name, then moved into place: a reader never sees half a file, and no
    // one else ever could read the token. A folder the service makes itself is the user's alone too.
    public static void Write(string home, Content content)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(home);
        else Directory.CreateDirectory(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = PathIn(home);
        var written = path + "." + Environment.ProcessId + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(content, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        try
        {
            using (var stream = CreatePrivate(written)) stream.Write(bytes);
            File.Move(written, path, overwrite: true);
        }
        finally { File.Delete(written); }
    }

    internal static FileStream CreatePrivate(string path)
    {
        if (!OperatingSystem.IsWindows())
            return new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var security = new System.Security.AccessControl.FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(user, System.Security.AccessControl.FileSystemRights.FullControl,
            System.Security.AccessControl.AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, System.Security.AccessControl.FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, security);
    }
}

public static class FactoryApp
{
    public static string Address(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

    // port 0 lets the system choose one.
    public static WebApplication Create(string home, int port) => Create(home, port, "gh");

    internal static WebApplication Create(string home, int port, string gitHubExecutable)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var proof = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var builder = WebApplication.CreateBuilder();
        // The service is for this computer alone.
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSignalR();
        builder.Services.AddSignalARRR(options => options.AddServerMethodsFrom(typeof(FactoryHub).Assembly));
        builder.Services.AddSingleton<ConnectionRegistry>();
        builder.Services.AddSingleton<IClientTransport, SignalRClientTransport>();
        var options = FactoryOptions.Default with
        {
            QuestionPoll = builder.Configuration.GetValue<TimeSpan?>("Factory:QuestionPoll") ?? FactoryOptions.Default.QuestionPoll,
            KeepFacts = Math.Max(0, builder.Configuration.GetValue<int?>("Factory:KeepFacts") ?? FactoryOptions.Default.KeepFacts),
            GitHubExecutable = gitHubExecutable
        };
        builder.Services.AddSingleton(services => new FactoryCore(Path.Combine(home, "factory.db"), services.GetRequiredService<IClientTransport>(), options));

        var app = builder.Build();
        var expected = Encoding.UTF8.GetBytes(token);
        app.Use(async (context, next) =>
        {
            // The one request without the token: the service proves who it is, and learns nothing.
            if (context.Request.Path == "/hello" && !context.Request.Headers.ContainsKey("Origin")
                && context.Request.Query["challenge"].ToString() is { Length: >= 32 and <= 128 } challenge)
            {
                await context.Response.WriteAsJsonAsync(new { answer = ServiceProof.Answer(proof, challenge), processId = Environment.ProcessId });
                return;
            }
            var header = context.Request.Headers.Authorization.ToString();
            var given = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..] : context.Request.Query["access_token"].ToString();
            // A page in a browser sends an Origin; nothing but a CodeAlta of this user is meant to call.
            if (context.Request.Headers.ContainsKey("Origin") || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), expected))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await next();
        });
        app.UseRouting();
        app.MapSignalARRRHub<FactoryHub>("/hub");
        app.MapGet("/health", (FactoryCore core, ConnectionRegistry connections) =>
            new { ok = true, connections = connections.Count, openAgentRequests = core.Agents.Count });
        // Ends the service, as a stop of the system would; only for who holds the token, so never another process by a
        // process id that came back.
        app.MapPost("/stop", (IHostApplicationLifetime lifetime) => { lifetime.StopApplication(); return Results.Accepted(); });

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            _ = Resume(app, () => ServiceFile.Write(home, new ServiceFile.Content(Address(app), token, Environment.ProcessId, proof)));
        });
        // The file goes only while it is still this service's: a service started meanwhile keeps its own.
        app.Lifetime.ApplicationStopped.Register(() =>
        {
            try
            {
                var path = ServiceFile.PathIn(home);
                if (File.Exists(path) && File.ReadAllText(path).Contains(token, StringComparison.Ordinal)) File.Delete(path);
            }
            catch (IOException) { }
        });
        return app;
    }

    private static async Task Resume(WebApplication app, Action publish)
    {
        try
        {
            var engine = app.Services.GetRequiredService<FactoryCore>().Engine;
            var stopping = app.Lifetime.ApplicationStopping;
            for (var attempt = 1; ; attempt++)
            {
                try { await engine.PrepareRecovery(); break; }
                catch (Exception error) when (!stopping.IsCancellationRequested && attempt < 3)
                {
                    app.Logger.LogWarning(error, "Run protection could not be restored; retrying before publishing the service.");
                    await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), stopping);
                }
            }
            if (app.Lifetime.ApplicationStopping.IsCancellationRequested) return;
            publish();
            _ = RemoveOldRuns(app);
            await engine.ResumeAll();
        }
        catch (Exception error) { app.Logger.LogError(error, "The runs that were in progress could not be taken up again."); }
    }

    // Once when the service starts, then every hour: the runs past the days their workflow keeps them go.
    private static async Task RemoveOldRuns(WebApplication app)
    {
        var core = app.Services.GetRequiredService<FactoryCore>();
        var stop = app.Lifetime.ApplicationStopping;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try
                {
                    var outcome = await core.Retention.Sweep(token: stop);
                    if (outcome.Kept.Length > 0)
                        app.Logger.LogInformation("Kept runs past their days, since git did not remove their worktree: {Runs}", string.Join(", ", outcome.Kept));
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    app.Logger.LogWarning(error, "Removing old runs failed.");
                }
            }
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) { }
    }
}
