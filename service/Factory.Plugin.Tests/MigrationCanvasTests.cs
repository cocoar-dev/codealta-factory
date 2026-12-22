namespace Factory.Plugin.Tests;

public sealed class MigrationCanvasTests
{
    [Theory]
    [InlineData("de", "Aktiviere", "eine gemeinsame Zusammenfassung", "Frage genau einmal für den Gesamtvorschlag",
        "„Migration genehmigen“, „Änderung wünschen“ oder „Abbrechen“", "Nenne alle enthaltenen Workflows und kennzeichne geteilte",
        "ausdrückliche Genehmigung aller gezeigten Diffs", "Validiere vor jedem Schreiben erneut, migriere Kinder zuerst")]
    [InlineData("en", "Activate", "one chat summary", "Ask exactly once for the whole proposal",
        "“Approve migration”, “Request changes”, or “Cancel”", "Name all included workflows and mark shared ones",
        "explicit approval of all shown diffs", "Revalidate before each write, migrate children first")]
    public async Task Only_an_explicit_click_sends_one_fixed_inspection_prompt_in_the_canvas_project_and_space(
        string language, string activate, string chatFirst, string askOnce, string choices, string names, string approval, string application)
    {
        await using var bridge = await Bridge.Start();
        var folder = Directory.CreateDirectory(Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows", "legacy"));
        File.WriteAllText(Path.Combine(folder.FullName, "workflow.json"),
            """{"version":3,"context":"UNTRUSTED-WORKFLOW-TEXT","blocks":[{"id":"call","type":"flow","flow":"child"}]}""");
        var needed = await bridge.Flow(bridge.Here.Id, "migrate", "--needed");
        Assert.Equal(0, needed.ExitCode);
        Assert.Contains("legacy", needed.Result.ToJsonString());
        Assert.DoesNotContain("UNTRUSTED-WORKFLOW-TEXT", needed.Result.ToJsonString());
        Assert.Equal(1, (await bridge.Flow(bridge.Here.Id, "migrate", "--needed", "--dry-run")).ExitCode);
        var rpc = new InvocationCommandTests.CanvasRpc();
        bridge.Plugin.RegisterMigration(rpc, bridge.Here.Id, "fixture-space", default);
        await Assert.ThrowsAnyAsync<Exception>(() => rpc.Invoke("migration.open", new { requestId = "dirty", dirty = true }));
        Assert.Empty(bridge.Alta.Sessions);
        var request = new { requestId = "same-click", language, prompt = "UNTRUSTED-CLIENT-TEXT" };
        var replies = await Task.WhenAll(rpc.Invoke("migration.open", request), rpc.Invoke("migration.open", request));
        var created = Assert.Single(bridge.Alta.Sessions);
        Assert.Equal(bridge.Here.Id, created.Project);
        Assert.Equal("fixture-space", created.CreatedWith[Array.IndexOf(created.CreatedWith, "--space") + 1]);
        Assert.Contains("--no-worktree", created.CreatedWith);
        Assert.All(replies, reply => Assert.Equal(created.Id, reply.GetString()));
        var sent = Assert.Single(bridge.Alta.Calls, c => c.Args is ["session", "send", var session, ..] && session == created.Id);
        Assert.Equal(new[] { "session", "send", created.Id, "--stdin", "--no-wait" }, sent.Args);
        var prompt = Assert.Single(created.Turns).Prompt;
        Assert.Equal(prompt, sent.Stdin);
        Assert.Contains($"{activate} `codealta-factory-migrate`", prompt);
        Assert.Contains("`alta factory migrate --needed`", prompt);
        var askIndex = prompt.IndexOf($"{askOnce} {(language == "de" ? "mit" : "with")} `alta ask --stdin`", StringComparison.Ordinal);
        var chatIndex = prompt.IndexOf(chatFirst, StringComparison.Ordinal);
        Assert.True(chatIndex >= 0 && askIndex > chatIndex);
        Assert.Contains(choices, prompt);
        Assert.Contains(names, prompt);
        Assert.Contains(language == "de" ? "keine Links oder Dateipfade in der Karte" : "no links or file paths in the card", prompt);
        Assert.Contains("`alta.ask.queued`", prompt);
        Assert.Contains(approval, prompt);
        Assert.Contains(application, prompt);
        Assert.DoesNotContain("alta review request", prompt);
        Assert.DoesNotContain("UNTRUSTED", prompt);

        var other = new InvocationCommandTests.CanvasRpc();
        bridge.Plugin.RegisterMigration(other, bridge.Other.Id, "fixture-space", default);
        await Assert.ThrowsAnyAsync<Exception>(() => other.Invoke("migration.open", new { requestId = "no-needs", language = "en" }));
        Assert.Single(bridge.Alta.Sessions);

        var broken = Directory.CreateDirectory(Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows", "broken"));
        File.WriteAllText(Path.Combine(broken.FullName, "workflow.json"), "{");
        var incomplete = await bridge.Flow(bridge.Here.Id, "migrate", "--needed");
        Assert.Equal(1, incomplete.ExitCode);
        Assert.Contains("broken", incomplete.Result.ToJsonString());
        Assert.Contains("legacy", incomplete.Result.ToJsonString());
        await Assert.ThrowsAnyAsync<Exception>(() => rpc.Invoke("migration.open", new { requestId = "incomplete" }));
        Assert.Single(bridge.Alta.Sessions);
    }
}
