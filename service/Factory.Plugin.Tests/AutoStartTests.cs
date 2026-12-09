using Factory.Service;
using Microsoft.AspNetCore.Builder;

namespace Factory.Plugin.Tests;

// Auto-start of the Factory service by the plugin when service.json is missing or stale.
public class AutoStartTests
{
    private static async Task<(string Home, TestServices Services, FactoryPlugin Plugin, FakeCodeAlta.Project Project)> Setup(
        Func<string, CancellationToken, Task<bool>> launcher, bool autoStart = true)
    {
        var home = Path.Combine(Path.GetTempPath(), "factory-autostart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("FACTORY_HOME", home);
        var alta = new FakeCodeAlta();
        var projectDir = Path.Combine(home, "projects", "demo");
        Directory.CreateDirectory(projectDir);
        var project = new FakeCodeAlta.Project("p-demo", "demo", projectDir);
        alta.Projects.Add(project);
        var services = new TestServices(alta);
        var plugin = new FactoryPlugin { LaunchService = launcher, AutoStartEnabled = autoStart };
        plugin.AttachRuntimeContext(new CodeAlta.Plugins.Abstractions.PluginRuntimeContext
        {
            Services = services, Logger = services.Logger, Plugin = plugin.Describe()!, PackageDirectory = home,
            Host = new CodeAlta.Plugins.Abstractions.PluginHostInfo { ApplicationName = "CodeAlta", Version = "test", HostApiVersion = "test", UserDataDirectory = home, CurrentWorkingDirectory = home }
        });
        await plugin.OnActivatedAsync();
        return (home, services, plugin, project);
    }

    private static async Task<int> ListExitCode(FactoryPlugin plugin, TestServices services, string projectId)
    {
        using StringWriter stdout = new(), stderr = new();
        var contribution = plugin.GetAltaCommands().Single();
        var context = new CodeAlta.Plugins.Abstractions.PluginAltaCommandContext
        {
            Plugin = plugin.Describe()!, CorrelationId = Guid.NewGuid().ToString("N"), Services = services, SourceProjectId = projectId,
            Stdin = new StringReader(""), Stdout = stdout, Stderr = stderr, CancellationToken = CancellationToken.None
        };
        var command = (XenoAtom.CommandLine.Command)contribution.CreateCommandNode(context);
        return await command.RunAsync(["list"], new XenoAtom.CommandLine.CommandRunConfig(120, 30) { Out = stdout, Error = stderr });
    }

    [Fact]
    public async Task Starts_the_service_when_service_json_is_missing_and_connects()
    {
        WebApplication? app = null;
        var launches = 0;
        var (home, services, plugin, project) = await Setup(async (dir, _) =>
        {
            Interlocked.Increment(ref launches);
            app = FactoryApp.Create(dir, 0);
            await app.StartAsync();
            return true;
        });
        try
        {
            await Bridge.Until(async () => await ListExitCode(plugin, services, project.Id) == 0, "plugin auto-starts and connects");
            Assert.Equal(1, launches);
        }
        finally
        {
            await services.TaskService.Unload();
            if (app != null) { await app.StopAsync(); await app.DisposeAsync(); }
            try { Directory.Delete(home, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Replaces_a_stale_service_json_with_a_dead_pid_and_connects()
    {
        WebApplication? app = null;
        var launches = 0;
        var home = Path.Combine(Path.GetTempPath(), "factory-stale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        // Write a stale service.json pointing at an unreachable port and an invalid PID.
        ServiceFile.Write(home, new ServiceFile.Content("http://127.0.0.1:1", "dead-token", 99999999));
        Environment.SetEnvironmentVariable("FACTORY_HOME", home);

        var alta = new FakeCodeAlta();
        var projectDir = Path.Combine(home, "projects", "demo");
        Directory.CreateDirectory(projectDir);
        var project = new FakeCodeAlta.Project("p-demo", "demo", projectDir);
        alta.Projects.Add(project);
        var services = new TestServices(alta);
        var plugin = new FactoryPlugin
        {
            AutoStartEnabled = true,
            LaunchService = async (dir, _) =>
            {
                Interlocked.Increment(ref launches);
                app = FactoryApp.Create(dir, 0);
                await app.StartAsync();
                return true;
            }
        };
        plugin.AttachRuntimeContext(new CodeAlta.Plugins.Abstractions.PluginRuntimeContext
        {
            Services = services, Logger = services.Logger, Plugin = plugin.Describe()!, PackageDirectory = home,
            Host = new CodeAlta.Plugins.Abstractions.PluginHostInfo { ApplicationName = "CodeAlta", Version = "test", HostApiVersion = "test", UserDataDirectory = home, CurrentWorkingDirectory = home }
        });
        await plugin.OnActivatedAsync();
        try
        {
            await Bridge.Until(async () => await ListExitCode(plugin, services, project.Id) == 0, "plugin recovers stale service.json and connects");
            Assert.Equal(1, launches);
        }
        finally
        {
            await services.TaskService.Unload();
            if (app != null) { await app.StopAsync(); await app.DisposeAsync(); }
            try { Directory.Delete(home, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Does_not_auto_start_when_disabled()
    {
        var launches = 0;
        var (home, services, plugin, project) = await Setup((_, _) =>
        {
            Interlocked.Increment(ref launches);
            return Task.FromResult(true);
        }, autoStart: false);
        try
        {
            await Task.Delay(350);
            Assert.Equal(0, launches);
            Assert.Equal(1, await ListExitCode(plugin, services, project.Id));
        }
        finally
        {
            await services.TaskService.Unload();
            try { Directory.Delete(home, true); } catch (IOException) { }
        }
    }
}
