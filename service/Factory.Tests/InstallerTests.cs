using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Factory.Installer;

namespace Factory.Tests;

// codealta-factory install: the plugin and the service go where CodeAlta and the plugin find them, a running service
// is stopped first, and the data of the Factory stays.
public sealed class InstallerTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(TestFolders.New("installer")).FullName;
    private readonly List<string> said = [];
    private string Payload => Path.Combine(root, "payload");
    private Places Places => new(Path.Combine(root, "plugins"), Path.Combine(root, "home"));

    public InstallerTests()
    {
        Write("payload/plugin/plugin.cs", "// plugin");
        Write("payload/plugin/ui/canvas.js", "// canvas");
        Write("payload/service/Factory.Service.dll", "service");
        Write("payload/service/runtimes/linux-x64/native/libe_sqlite3.so", "native");
    }

    public void Dispose() => TestFolders.Delete(root);

    private void Write(string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(root, relative));
    private bool Has(string relative) => File.Exists(Path.Combine(root, relative));

    [Fact]
    public async Task The_plugin_and_the_service_go_into_empty_folders()
    {
        await Installation.Install(Payload, Places, pluginOnly: false, said.Add);

        Assert.Equal("// canvas", Read("plugins/factory/ui/canvas.js"));
        Assert.Equal("service", Read("home/bin/Factory.Service.dll"));
        Assert.True(Has("home/bin/runtimes/linux-x64/native/libe_sqlite3.so"));
        Assert.Equal(["Installed the plugin to " + Places.Plugin + ".", "Installed the Factory service to " + Places.Bin + "."], said);
    }

    [Fact]
    public async Task Again_it_brings_what_changed_removes_what_is_gone_and_keeps_the_data()
    {
        await Installation.Install(Payload, Places, pluginOnly: false, said.Add);
        Write("plugins/factory/old.cs", "gone since");
        Write("plugins/factory/retired/view.js", "gone since");
        Write("home/bin/Old.Dependency.dll", "gone since");
        Write("home/factory.db", "runs");
        Write("home/workflows/release/workflow.json", "{}");
        Write("payload/plugin/ui/canvas.js", "// canvas 2");
        Write("payload/plugin/Contracts.cs", "// new version");
        var previousBuild = DateTime.UtcNow.AddDays(-1);
        foreach (var source in Directory.EnumerateFiles(Path.Combine(Payload, "plugin"), "*.cs"))
            File.SetLastWriteTimeUtc(source, previousBuild.AddDays(-1));

        await Installation.Install(Payload, Places, pluginOnly: false, said.Add);

        Assert.True(File.GetLastWriteTimeUtc(Path.Combine(Places.Plugin, "plugin.cs")) > previousBuild);
        Assert.True(File.GetLastWriteTimeUtc(Path.Combine(Places.Plugin, "Contracts.cs")) > previousBuild);
        Assert.Equal("// canvas 2", Read("plugins/factory/ui/canvas.js"));
        Assert.False(Has("plugins/factory/old.cs"));
        Assert.False(Directory.Exists(Path.Combine(root, "plugins/factory/retired")));
        Assert.False(Has("home/bin/Old.Dependency.dll"));
        Assert.Equal("runs", Read("home/factory.db"));
        Assert.Equal("{}", Read("home/workflows/release/workflow.json"));
    }

    [Fact]
    public async Task Plugin_only_leaves_the_service_as_it_is()
    {
        Write("home/bin/Factory.Service.dll", "the service that runs");

        await Installation.Install(Payload, Places, pluginOnly: true, said.Add);

        Assert.True(Has("plugins/factory/plugin.cs"));
        Assert.Equal("the service that runs", Read("home/bin/Factory.Service.dll"));
    }

    [Fact]
    public async Task A_tool_without_its_payload_says_so_and_installs_nothing()
    {
        File.Delete(Path.Combine(Payload, "service", "Factory.Service.dll"));

        var error = await Assert.ThrowsAsync<InstallException>(() => Installation.Install(Payload, Places, pluginOnly: false, said.Add));

        Assert.Contains("reinstall", error.Message);
        Assert.False(Directory.Exists(Places.Plugin));
    }

    [Fact]
    public async Task A_running_service_is_asked_to_stop_with_its_token_first()
    {
        // A process that stands for the service, and the address that ends it when the token is right.
        using var service = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "powershell" : "sleep",
            OperatingSystem.IsWindows() ? "-NoProfile -Command Start-Sleep 60" : "60") { UseShellExecute = false })!;
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        string? authorization = null;
        var answering = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            authorization = context.Request.Headers["Authorization"];
            context.Response.StatusCode = context.Request is { HttpMethod: "POST", Url.AbsolutePath: "/stop" } ? 202 : 404;
            context.Response.Close();
            service.Kill();
        });
        Write("home/service.json", JsonSerializer.Serialize(new { url = $"http://127.0.0.1:{port}", token = "secret-token", processId = service.Id }));

        await Installation.Install(Payload, Places, pluginOnly: false, said.Add);

        await answering;
        Assert.Equal("Bearer secret-token", authorization);
        Assert.True(service.HasExited);
        Assert.Equal($"Stopped the running Factory service ({service.Id}).", said[0]);
        Assert.True(Has("home/bin/Factory.Service.dll"));
    }

    [Fact]
    public async Task The_service_file_of_a_service_that_is_gone_stops_nothing()
    {
        using var gone = Process.Start(new ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd" : "true", OperatingSystem.IsWindows() ? "/c exit" : "") { UseShellExecute = false })!;
        await gone.WaitForExitAsync();
        Write("home/service.json", JsonSerializer.Serialize(new { url = "http://127.0.0.1:1", token = "t", processId = gone.Id }));

        await Installation.Install(Payload, Places, pluginOnly: false, said.Add);

        Assert.DoesNotContain(said, line => line.StartsWith("Stopped", StringComparison.Ordinal));
        Assert.True(Has("home/bin/Factory.Service.dll"));
    }

    private static int FreePort()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        return ((IPEndPoint)socket.LocalEndpoint).Port;
    }
}
