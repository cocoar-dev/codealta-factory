using Factory.Contracts;

namespace Factory.Plugin.Tests;

public class UpdateTests
{
    private const string Feed = """
        {"data":[{"id":"other","version":"9.0.0"},{"id":"Cocoar.CodeAlta.Factory","version":"1.0.0-beta.1"},
        {"id":"cocoar.codealta.factory","version":"0.10.0"},{"id":"Cocoar.CodeAlta.Factory","version":"0.9.9"}]}
        """;

    [Fact]
    public void Only_stable_newer_versions_of_this_package_are_offered()
    {
        Assert.Equal("0.10.0", FactoryPlugin.LatestStable(Feed));
        var now = DateTimeOffset.UtcNow;
        var check = new FactoryPlugin.ReleaseCheck(now, now, "0.10.0");
        Assert.True(FactoryPlugin.UpdateFor("0.9.9", check).Available);
        Assert.True(FactoryPlugin.UpdateFor("0.10.0-beta.1", check).Available);
        Assert.False(FactoryPlugin.UpdateFor("0.10.0", check).Available);
        Assert.False(FactoryPlugin.UpdateFor("0.11.0", check).Available);
        Assert.False(FactoryPlugin.UpdateFor("0.0.0-dev", check).Available);
        Assert.Null(FactoryPlugin.UpdateFor("0.1.0", check with { Latest = "1.0.0 --other" }).Latest);
    }

    private const string Manifest = """
        {"factoryVersion":"0.10.0","current":2,"readable":[2],"executable":[2],"writable":[2],"migratable":[]}
        """;

    [Fact]
    public async Task A_package_without_matching_release_metadata_is_not_advertised()
    {
        await using var bridge = await Bridge.Start();
        string? asset = null;
        Task<string> Fetch(string url, CancellationToken _)
        {
            if (url.Contains("nuget.org")) return Task.FromResult(Feed);
            Assert.EndsWith("/releases/download/v0.10.0/workflow-formats.json", url);
            return Task.FromResult(asset ?? throw new HttpRequestException());
        }
        var missing = await bridge.Plugin.CheckUpdates(false, default, "0.9.0", Fetch);
        Assert.False(missing.Available);
        Assert.Null(missing.Latest);
        asset = Manifest.Replace("0.10.0", "0.9.0");
        Assert.False((await bridge.Plugin.CheckUpdates(true, default, "0.9.0", Fetch)).Available);
        asset = Manifest;
        Assert.True((await bridge.Plugin.CheckUpdates(true, default, "0.9.0", Fetch)).Available);
    }

    [Fact]
    public async Task The_check_survives_reload_and_offline_attempts_do_not_erase_a_release()
    {
        await using var bridge = await Bridge.Start();
        var count = 0;
        Task<string> Fetch(string url, CancellationToken _)
        {
            if (url.Contains("nuget.org")) { count++; return Task.FromResult(Feed); }
            return Task.FromResult(Manifest);
        }
        var dev = await bridge.Plugin.CheckUpdates(false, default, "0.0.0-dev", Fetch);
        Assert.True(dev.Development);
        Assert.Equal(0, count);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => bridge.Plugin.CheckUpdates(false, default, "0.9.0", Fetch)));
        Assert.All(results, info => Assert.True(info.Available));
        Assert.Equal(1, count);
        await bridge.Reload();
        Assert.True((await bridge.Plugin.CheckUpdates(false, default, "0.9.0", Fetch)).Available);
        Assert.Equal(1, count);
        var offline = await bridge.Plugin.CheckUpdates(true, default, "0.9.0", (_, _) => throw new HttpRequestException());
        Assert.True(offline.Offline);
        Assert.True(offline.Available);
        Assert.Equal(results[0].Checked, offline.Checked);
        Assert.True((await bridge.Plugin.CheckUpdates(false, default, "0.9.0", Fetch)).Offline);
        Assert.Equal(1, count);
        Assert.False((await bridge.Plugin.CheckUpdates(true, default, "0.9.0", Fetch)).Offline);
        Assert.Equal(2, count);
    }

    [Fact]
    public void A_future_release_must_support_read_write_and_run_or_the_update_stops()
    {
        const string manifest = """
            {"factoryVersion":"1.0.0","current":3,"readable":[2,3],"writable":[3],"executable":[2,3],"migratable":[2]}
            """;
        var target = FactoryPlugin.TargetFormats("1.0.0", manifest);
        Assert.Null(FactoryPlugin.FormatRisk(target, 3));
        Assert.Equal("migration", FactoryPlugin.FormatRisk(target, 2));
        Assert.Equal("manual", FactoryPlugin.FormatRisk(target, 1));
        Assert.Equal("unknown", FactoryPlugin.FormatRisk(target, null));
        Assert.Equal("manual", FactoryPlugin.FormatRisk(target with { Executable = [3], Writable = [2,3], Migratable = [] }, 2));
        Assert.Null(FactoryPlugin.FormatRisk(target with { Writable = [2,3] }, 2));
        var executable = target with { Readable = [2, 3, 4], Executable = [2, 3, 4], Writable = [2, 3, 4], Migratable = [2, 3] };
        Assert.Equal("migration", FactoryPlugin.FileFormatRisk(executable, new("legacy-caller", 3, true, false, true, 4, "migration-required")));
        var known = FactoryPlugin.UpdateIssue(executable, new("legacy-caller", 3, true, false, true, 4, "migration-required"), "project/");
        Assert.Equal(new FactoryPlugin.FormatIssue("project/legacy-caller", 3, "migration", NeedsCurrentMigration: true), known);
        Assert.False(FactoryPlugin.UpdateIssue(target, new("old", 2, true, true, true, 3, "supported"), "")!.NeedsCurrentMigration);
        Assert.Null(FactoryPlugin.FileFormatRisk(executable, new("flat", 3, true, true, true, 4, "supported")));
        Assert.Null(FactoryPlugin.FileFormatRisk(executable, new("caller", 4, true, true, true, null, "supported")));
        Assert.Throws<System.Text.Json.JsonException>(() => FactoryPlugin.TargetFormats("1.0.1", manifest));
        Assert.Throws<System.Text.Json.JsonException>(() => FactoryPlugin.TargetFormats("1.0.0", "{}"));
        Assert.Throws<System.Text.Json.JsonException>(() => FactoryPlugin.TargetFormats("1.0.0", manifest.Replace("[3]", "[]")));
    }

    [Fact]
    public void Active_includes_waiting_runs_and_agents_in_any_project()
    {
        var idle = new ServiceStatus("0.2.0", "", 1, 0, "", 0, [new("one", "", 0, 0, 5, 1, null)]);
        Assert.False(FactoryPlugin.ActiveRuns(idle));
        Assert.True(FactoryPlugin.ActiveRuns(idle with { AgentRequests = 1 }));
        Assert.True(FactoryPlugin.ActiveRuns(idle with { Projects = [.. idle.Projects, new("two", "", 1, 0, 0, 0, null)] }));
        Assert.True(FactoryPlugin.ActiveRuns(idle with { Projects = [new("two", "", 0, 1, 0, 0, null)] }));
    }

    [Fact]
    public void A_service_of_another_version_than_the_plugin_is_told_with_both_versions()
    {
        var apart = FactoryPlugin.VersionsApart("0.3.0");
        Assert.NotNull(apart);
        Assert.Contains("version 0.3.0, the plugin " + FactoryVersion.Value, apart.En);
        Assert.Contains("Restart the service", apart.En);
        Assert.Contains("Version 0.3.0, das Plugin " + FactoryVersion.Value, apart.De);
        Assert.Null(FactoryPlugin.VersionsApart(FactoryVersion.Value));
        Assert.Null(FactoryPlugin.VersionsApart(null));
    }
}
