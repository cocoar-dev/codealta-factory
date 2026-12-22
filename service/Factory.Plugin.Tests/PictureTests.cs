using System.Text.Json;

namespace Factory.Plugin.Tests;

public sealed class PictureTests
{
    private static readonly byte[] Bytes = [1, 2, 3];
    private static readonly string Data = "data:image/webp;base64," + Convert.ToBase64String(Bytes);

    [Fact]
    public async Task A_result_shows_only_pictures_of_the_repository_of_its_run()
    {
        await using var bridge = await Bridge.Start();
        bridge.IssueRepository("main");
        Directory.CreateDirectory(Path.Combine(bridge.Here.Path, "docs"));
        File.WriteAllBytes(Path.Combine(bridge.Here.Path, "docs", "tour one.webp"), Bytes);
        bridge.Workflow(bridge.Here, "ship", [Bridge.Wait("approval", "approve")], ["start.next -> approval", "approval.approve -> end"]);
        var run = await bridge.StartInvocationTrial("ship");
        var rpc = new InvocationCommandTests.CanvasRpc();
        bridge.Plugin.RegisterPictures(rpc, bridge.Here.Id);
        async Task<string?> Picture(string name, string? id = null)
        {
            var answer = await rpc.Invoke("runs.picture", new { runId = id ?? run.Id, name });
            return answer.ValueKind == JsonValueKind.Null ? null : answer.GetString();
        }

        Assert.Equal(Data, await Picture("docs/tour one.webp"));
        // The tag of the address does not exist yet: the file of the run is what it will show.
        Assert.Equal(Data, await Picture("https://raw.githubusercontent.com/Acme/shop/v9.9.9/docs/tour%20one.webp"));
        Assert.Null(await Picture("https://raw.githubusercontent.com/acme/other/v9.9.9/docs/tour%20one.webp"));
        Assert.Null(await Picture("https://example.com/acme/shop/v9.9.9/docs/tour%20one.webp"));
        Assert.Null(await Picture("https://raw.githubusercontent.com/acme/shop/v9.9.9/docs/%2e%2e/%2e%2e/secret.webp"));
        var other = new InvocationCommandTests.CanvasRpc();
        bridge.Plugin.RegisterPictures(other, "another-project");
        Assert.Equal(JsonValueKind.Null, (await other.Invoke("runs.picture", new { runId = run.Id, name = "docs/tour one.webp" })).ValueKind);
    }

    [Fact]
    public async Task A_picture_is_a_file_inside_the_folder_and_nothing_else()
    {
        var root = Directory.CreateTempSubdirectory("factory-picture").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "run")).FullName;
            File.WriteAllBytes(Path.Combine(root, "outside.webp"), Bytes);
            File.WriteAllBytes(Path.Combine(folder, "a.webp"), Bytes);
            File.WriteAllText(Path.Combine(folder, "secret.txt"), "no");
            File.WriteAllBytes(Path.Combine(folder, "large.png"), new byte[2 * 1024 * 1024 + 1]);
            Assert.Equal(Data, await FactoryPlugin.Picture(folder, "a.webp", default));
            foreach (var name in new[] { "missing.webp", "secret.txt", "large.png", "../outside.webp", "./../outside.webp", Path.Combine(root, "outside.webp"), ".git/a.webp", "" })
                Assert.Null(await FactoryPlugin.Picture(folder, name, default));
            if (OperatingSystem.IsWindows()) return;
            File.CreateSymbolicLink(Path.Combine(folder, "link.webp"), Path.Combine(root, "outside.webp"));
            Directory.CreateSymbolicLink(Path.Combine(folder, "up"), root);
            Assert.Null(await FactoryPlugin.Picture(folder, "link.webp", default));
            Assert.Null(await FactoryPlugin.Picture(folder, "up/outside.webp", default));
        }
        finally { Directory.Delete(root, true); }
    }
}
