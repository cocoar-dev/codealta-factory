using Factory.Service;
using Microsoft.AspNetCore.Builder;

namespace Factory.Plugin.Tests;

// Auto-start of the Factory service by the plugin when service.json is missing or stale.
public class AutoStartTests
{
    [Fact]
    public void The_service_starts_from_the_command_then_the_published_dll_then_the_native_program_then_the_checkout()
    {
        var root = Path.Combine(Path.GetTempPath(), "factory-command-" + Guid.NewGuid().ToString("N"));
        var home = Path.Combine(root, "home");
        var bin = Directory.CreateDirectory(Path.Combine(home, "bin")).FullName;
        // The plugin was installed from a checkout: plugin/factory beside service/Factory.Service.
        var package = Directory.CreateDirectory(Path.Combine(root, "checkout", "plugin", "factory")).FullName;
        var csproj = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "checkout", "service", "Factory.Service")).FullName, "Factory.Service.csproj");
        try
        {
            Assert.Null(FactoryPlugin.ServiceCommand(home, null, null, windows: false));
            File.WriteAllText(csproj, "");
            Is("dotnet", ["run", "--project", csproj], FactoryPlugin.ServiceCommand(home, null, package, windows: false));
            File.WriteAllText(Path.Combine(bin, "Factory.Service"), "");
            Is(Path.Combine(bin, "Factory.Service"), [], FactoryPlugin.ServiceCommand(home, null, package, windows: false));
            File.WriteAllText(Path.Combine(bin, "Factory.Service.exe"), "");
            Is(Path.Combine(bin, "Factory.Service.exe"), [], FactoryPlugin.ServiceCommand(home, null, package, windows: true));
            File.WriteAllText(Path.Combine(bin, "Factory.Service.dll"), "");
            Is("dotnet", [Path.Combine(bin, "Factory.Service.dll")], FactoryPlugin.ServiceCommand(home, null, package, windows: false));
            Is("/bin/sh", ["-c", "make serve"], FactoryPlugin.ServiceCommand(home, "make serve", package, windows: false));
            Is("cmd.exe", ["/d /s /c \"make serve \"quoted\"\""], FactoryPlugin.ServiceCommand(home, "make serve \"quoted\"", package, windows: true));
        }
        finally { Directory.Delete(root, true); }

        static void Is(string fileName, string[] args, (string FileName, string[] Args)? command)
        {
            Assert.Equal(fileName, command!.Value.FileName);
            Assert.Equal(args, command.Value.Args);
        }
    }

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

    [Fact]
    public async Task The_plugin_trusts_only_a_service_on_this_computer_that_proves_it_wrote_service_json()
    {
        var home = Path.Combine(Path.GetTempPath(), "factory-proof-" + Guid.NewGuid().ToString("N"));
        await using var app = Factory.Service.FactoryApp.Create(home, 0);
        await app.StartAsync();
        using var impostor = new System.Net.HttpListener();
        var port = System.Net.Sockets.TcpListener.Create(0) is var probe ? Port(probe) : 0;
        impostor.Prefixes.Add($"http://127.0.0.1:{port}/");
        impostor.Start();
        var answering = Task.Run(async () =>
        {
            var context = await impostor.GetContextAsync();
            var body = System.Text.Encoding.UTF8.GetBytes("{\"answer\":\"00\"}");
            context.Response.OutputStream.Write(body);
            context.Response.Close();
        });
        try
        {
            var real = System.Text.Json.JsonSerializer.Deserialize<Factory.Service.ServiceFile.Content>(File.ReadAllText(Factory.Service.ServiceFile.PathIn(home)),
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            Assert.True(await FactoryPlugin.Genuine(new FactoryPlugin.ServiceFile(real.Url, real.Token, real.ProcessId, real.Proof), CancellationToken.None));
            Assert.False(await FactoryPlugin.Genuine(new FactoryPlugin.ServiceFile($"http://127.0.0.1:{port}", real.Token, 1, real.Proof), CancellationToken.None));
            Assert.False(await FactoryPlugin.Genuine(new FactoryPlugin.ServiceFile("http://example.org:5187", real.Token, 1, real.Proof), CancellationToken.None));
            Assert.False(await FactoryPlugin.Genuine(new FactoryPlugin.ServiceFile(real.Url, real.Token, real.ProcessId), CancellationToken.None));
            await answering;
        }
        finally
        {
            impostor.Stop();
            await app.StopAsync();
            try { Directory.Delete(home, true); } catch (IOException) { }
        }

        static int Port(System.Net.Sockets.TcpListener listener)
        {
            listener.Start();
            var free = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return free;
        }
    }
}
