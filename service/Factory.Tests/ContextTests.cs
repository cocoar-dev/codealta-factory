using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// What an agent's prompt holds of the run: as much of the source as its role needs, the results it reads within a
// budget, and in which language it writes for people.
public class ContextTests
{
    private static readonly RunSource Issue = new("issue", "7", "Tooltip bleibt offen", "https://github.com/acme/ui/issues/7", "Der lange Text des Issues.", ["bug"],
        ["anna, 2026-12-05T09:00:00Z: Auch auf iOS."]);

    private static string PromptOf(TestFactory factory, string block) => factory.Alta.Sent.Select(s => s.Request).First(r => r.Title.Contains(" · " + block + " · ")).Prompt;

    [Fact]
    public async Task A_block_that_reads_the_summary_of_the_source_gets_what_it_is_and_where_but_not_its_text()
    {
        await using var factory = new TestFactory();
        factory.Alta.Issue = Issue;
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("roles", [Agent("implement", "Setze um."), new { id = "publish", type = "agent", prompt = "Veröffentliche.", source = "summary" }],
            ["start.next -> implement", "implement.next -> publish", "publish.next -> end"]);
        var run = await factory.Core.Engine.Start(factory.Load("roles"), factory.Request("roles") with { Source = Issue }, "alta-1");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var implement = PromptOf(factory, "implement");
        Assert.Contains("Der lange Text des Issues.", implement);
        Assert.Contains("Auch auf iOS.", implement);
        Assert.Contains("factory:plan", implement);
        var publish = PromptOf(factory, "publish");
        Assert.Contains("\"title\":\"Tooltip bleibt offen\"", publish);
        Assert.Contains(Issue.Url!, publish);
        Assert.DoesNotContain("Der lange Text des Issues.", publish);
        Assert.DoesNotContain("Auch auf iOS.", publish);
        Assert.DoesNotContain("factory:plan", publish);
    }

    [Fact]
    public async Task A_block_reads_the_results_it_names_or_else_all()
    {
        await using var factory = new TestFactory();
        factory.Alta.Answer = request => Result("next", request.Title.Contains(" · first · ") ? "erstes" : request.Title.Contains(" · second · ") ? "zweites" : "drittes");
        factory.Workflow("reads", [Agent("first", "Eins."), Agent("second", "Zwei."), new { id = "third", type = "agent", prompt = "Drei.", reads = new[] { "second" } }],
            ["start.next -> first", "first.next -> second", "second.next -> third", "third.next -> end"]);
        var run = await factory.Start("reads");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var third = PromptOf(factory, "third");
        Assert.Contains("- second (round 1, next): {\"summary\":\"zweites\"}", third);
        Assert.DoesNotContain("erstes", third);
        // A block that names none reads every result.
        Assert.Contains("- first (round 1, next): {\"summary\":\"erstes\"}", PromptOf(factory, "second"));
    }

    [Fact]
    public async Task Results_that_do_not_fit_into_the_budget_are_left_out_from_the_oldest_and_named()
    {
        await using var factory = new TestFactory();
        // Each command prints 7,000 characters: with the line around it three fit into 24 KiB, the two oldest do not.
        var blocks = Enumerable.Range(1, 5).Select(i => Command("log" + i, TestShell.Of($"printf '%07000d' {i}", $"powershell -NoProfile -Command \"'{i}'.PadLeft(7000, '0')\""))).Append(Agent("judge", "Urteile.")).ToArray();
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("budget", blocks, ["start.next -> log1", "log1.pass -> log2", "log2.pass -> log3", "log3.pass -> log4", "log4.pass -> log5", "log5.pass -> judge", "judge.next -> end"]);
        var run = await factory.Start("budget");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var prompt = PromptOf(factory, "judge");
        Assert.Contains("Left out for room, older: log1, log2.", prompt);
        Assert.DoesNotContain("- log2 (", prompt);
        Assert.Contains("- log3 (round 1, pass)", prompt);
        Assert.Contains("- log5 (round 1, pass)", prompt);
    }

    [Fact]
    public async Task The_prompt_says_the_language_for_people_and_names_the_fields_of_a_preset_once_in_the_example()
    {
        await using var factory = new TestFactory();
        var agents = Path.Combine(factory.Project, ".alta", "factory", "agents");
        Directory.CreateDirectory(agents);
        File.WriteAllText(Path.Combine(agents, "triage.md"), "---\nports: next\noutputs: criteria, notes\nsource: summary\n---\nOrdne ein.");
        factory.Alta.Answer = _ => Result("next");
        factory.Workflow("lang", [new { id = "triage", type = "agent", use = "triage" }], ["start.next -> triage", "triage.next -> end"]);
        Assert.Equal("summary", factory.Load("lang").Block("triage").Source);
        var run = await factory.Core.Engine.Start(factory.Load("lang"), factory.Request("lang") with { Language = "de" }, "alta-1");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the run finishes");

        var prompt = PromptOf(factory, "triage");
        Assert.Contains("{\"port\": \"next\", \"summary\": \"…\", \"criteria\": \"…\", \"notes\": \"…\"}", prompt);
        Assert.Contains("Schreib, was Menschen lesen (`summary`, Fragen, Texte für Kommentare), auf Deutsch; JSON-Schlüssel und Ports bleiben, wie sie sind.", prompt);
        Assert.DoesNotContain("Besides the summary", prompt);
    }

    [Fact]
    public async Task Faults_of_source_and_reads_are_named()
    {
        await using var factory = new TestFactory();
        factory.Workflow("faults", [new { id = "a", type = "agent", prompt = "A.", source = "short", reads = new[] { "nowhere" } }, new { id = "b", type = "command", command = "exit 0", source = "full" }],
            ["start.next -> a", "a.next -> b", "b.pass -> end"]);
        var errors = Assert.Throws<WorkflowException>(() => factory.Load("faults")).Message;
        Assert.Contains("a: 'source' is full or summary.", errors);
        Assert.Contains("a: 'reads' names 'nowhere', which there is not.", errors);
        Assert.Contains("b: 'source' and 'reads' are for agents and the summary of a wait block.", errors);
    }
}
