using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Factory.Contracts;
using Factory.Service;

namespace Factory.Tests;

public class BridgeTests
{
    private static AgentRequest Request(string id) => new(id, "project-1", "Factory " + id, "prompt", null, null);

    [Fact]
    public void A_request_goes_only_to_the_connection_of_its_run()
    {
        var alta = new FakeCodeAlta();
        lock (alta.Connected) alta.Connected.Add("alta-2");
        var gateway = alta.Gateway = new AgentGateway(alta);
        _ = gateway.Ask(Request("a"), "alta-2");
        Assert.Equal([("alta-2", "a")], alta.Sent.Select(s => (s.Connection, s.Request.Id)));
    }

    [Fact]
    public async Task A_request_stays_open_until_its_connection_is_there_and_is_sent_again_after_a_reconnect()
    {
        var alta = new FakeCodeAlta();
        lock (alta.Connected) alta.Connected.Clear();
        var gateway = alta.Gateway = new AgentGateway(alta);
        var answer = gateway.Ask(Request("a"), "alta-1");
        Assert.Empty(alta.Sent);
        Assert.Equal(1, gateway.Count);

        lock (alta.Connected) alta.Connected.Add("alta-1");
        gateway.Connected("alta-2");
        Assert.Empty(alta.Sent);
        gateway.Connected("alta-1");
        gateway.Connected("alta-1");
        Assert.Equal(2, alta.Sent.Count);

        Assert.True(gateway.Complete(new AgentResult("a", true, "done", "s", null)));
        Assert.False(gateway.Complete(new AgentResult("a", true, "again", "s", null)));
        Assert.Equal("done", (await answer).Text);
        Assert.Equal(0, gateway.Count);
    }

    [Fact]
    public async Task A_call_without_the_token_is_refused()
    {
        var home = Path.Combine(Path.GetTempPath(), "factory-app-" + Guid.NewGuid().ToString("N"));
        await using var app = FactoryApp.Create(home, 0);
        await app.StartAsync();
        try
        {
            var service = JsonSerializer.Deserialize<ServiceFile.Content>(File.ReadAllText(ServiceFile.PathIn(home)), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Assert.StartsWith("http://127.0.0.1:", service.Url);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(ServiceFile.PathIn(home)));
            using var http = new HttpClient { BaseAddress = new Uri(service.Url) };

            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.PostAsync("/hub/negotiate?negotiateVersion=1", null)).StatusCode);

            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", service.Token);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/health")).StatusCode);

            using var fromBrowser = new HttpRequestMessage(HttpMethod.Get, "/health");
            fromBrowser.Headers.Add("Origin", "https://example.org");
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(fromBrowser)).StatusCode);
        }
        finally
        {
            await app.StopAsync();
            try { Directory.Delete(home, true); } catch (IOException) { }
        }
        Assert.False(File.Exists(ServiceFile.PathIn(home)));
    }
}
