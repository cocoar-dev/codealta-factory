using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Factory.Service;

// Where a CodeAlta finds the service and what lets it in. Only the user of this computer can read the file.
public static class ServiceFile
{
    public sealed record Content(string Url, string Token, int ProcessId);

    public static string PathIn(string home) => Path.Combine(home, "service.json");

    public static void Write(string home, Content content)
    {
        Directory.CreateDirectory(home);
        var path = PathIn(home);
        File.WriteAllText(path, "");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.WriteAllText(path, JsonSerializer.Serialize(content, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
    }
}

public static class FactoryApp
{
    public static string Address(WebApplication app) =>
        app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

    // port 0 lets the system choose one.
    public static WebApplication Create(string home, int port)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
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
            TriggerPoll = builder.Configuration.GetValue<TimeSpan?>("Factory:TriggerPoll") ?? FactoryOptions.Default.TriggerPoll
        };
        builder.Services.AddSingleton(services => new FactoryCore(Path.Combine(home, "factory.db"), services.GetRequiredService<IClientTransport>(), options));

        var app = builder.Build();
        var expected = Encoding.UTF8.GetBytes(token);
        app.Use(async (context, next) =>
        {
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

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            ServiceFile.Write(home, new ServiceFile.Content(Address(app), token, Environment.ProcessId));
            _ = Resume(app);
            _ = PollTriggers(app);
            _ = RemoveOldRuns(app);
        });
        app.Lifetime.ApplicationStopped.Register(() => File.Delete(ServiceFile.PathIn(home)));
        return app;
    }

    private static async Task Resume(WebApplication app)
    {
        try { await app.Services.GetRequiredService<FactoryCore>().Engine.ResumeAll(); }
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

    private static async Task PollTriggers(WebApplication app)
    {
        var core = app.Services.GetRequiredService<FactoryCore>();
        var stop = app.Lifetime.ApplicationStopping;
        using var timer = new PeriodicTimer(core.Options.EffectiveTriggerPoll);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try { await core.Triggers.PollOnceAsync(stop); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    app.Logger.LogWarning(error, "Trigger poll failed.");
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
