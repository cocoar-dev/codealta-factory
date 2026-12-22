using System.Text.Json.Nodes;
using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

public class DecisionTests
{
    private static readonly string[] Paths = ["start.next -> approval", "approval.approve -> end", "approval.stop -> stopped"];
    private static readonly object Stopped = new { id = "stopped", type = "end", outcome = "stopped" };
    private static readonly object Delegated = new { id = "approval", type = "wait", ports = new[] { "approve", "stop" }, decisionMode = "agent", agentDecides = true, summarize = true };

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Skip_follows_only_the_explicit_port_and_keeps_all_the_paths(int version)
    {
        await using var factory = new TestFactory();
        factory.Workflow("ship", new { version }, [new { id = "approval", type = "wait", ports = new[] { "approve", "stop" },
            decisionMode = "skip", skipPort = "stop", summarize = true, modelProfile = "unused" }, Stopped], Paths);
        var run = await factory.Start("ship");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "skip chooses stop");
        Assert.Equal("stopped", run.Outcome);
        Assert.Empty(factory.Alta.Sent);
        Assert.Empty(factory.Alta.Notices);
        Assert.Contains(run.Events!, e => e is { Kind: "decide", By.Kind: "skip", Detail: "stop" });
        Assert.Equal("skip", JsonNode.Parse(run.Blocks.First().Output!)!["by"]!["kind"]!.GetValue<string>());
        Assert.Contains((await factory.Core.Engine.Report(run.Id)).Sections.SelectMany(s => s.Lines), l => l.Contains("decision skipped"));
        var stats = JsonNode.Parse(await factory.Core.Engine.Stats("project-1"))!;
        Assert.Equal(1, stats["workflows"]![0]!["decisions"]![0]!["by"]!["skip"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("skip", null)]
    [InlineData("skip", "unknown")]
    [InlineData("automatic", "approve")]
    public async Task An_unknown_mode_or_a_missing_skip_port_cannot_start(string decisionMode, string? skipPort)
    {
        await using var factory = new TestFactory();
        factory.Workflow("ship", [new { id = "approval", type = "wait", ports = new[] { "approve", "stop" }, decisionMode, skipPort }, Stopped], Paths);
        Assert.Contains(decisionMode == "skip" ? "skipPort" : "decisionMode", Assert.Throws<WorkflowException>(() => factory.Load("ship")).Message);
    }

    [Theory]
    [InlineData("missing", "missing")]
    [InlineData("approval", "approval")]
    [InlineData("check.nothing", "no field 'nothing'")]
    [InlineData("check.stdout.line", "check.stdout.line")]
    public async Task What_a_decision_shows_must_exist(string shown, string fault)
    {
        await using var factory = new TestFactory();
        factory.Workflow("ship", [Command("check", "echo evidence"), new { id = "approval", type = "wait", ports = new[] { "approve" }, shows = new[] { shown } }],
            ["start.next -> check", "check.pass -> approval", "approval.approve -> end"]);
        Assert.Contains(fault, Assert.Throws<WorkflowException>(() => factory.Load("ship")).Message);
    }

    [Fact]
    public async Task A_port_description_belongs_to_a_port_of_a_decision()
    {
        await using var factory = new TestFactory();
        factory.Workflow("other", [new { id = "approval", type = "wait", ports = new[] { "approve" }, portDescriptions = new { publish = "Publishes it." } }],
            ["start.next -> approval", "approval.approve -> end"]);
        Assert.Contains("'publish'", Assert.Throws<WorkflowException>(() => factory.Load("other")).Message);
        factory.Workflow("ship", [new { id = "check", type = "command", command = "true", shows = new[] { "check" } }], ["start.next -> check", "check.pass -> end"]);
        Assert.Contains("only for wait blocks", Assert.Throws<WorkflowException>(() => factory.Load("ship")).Message);
    }

    [Fact]
    public async Task The_texts_of_a_decision_name_the_inputs_of_the_run()
    {
        await using var factory = new TestFactory();
        factory.Workflow("ship", new { inputs = new[] { new { name = "version" } } }, [new { id = "approval", type = "wait", ports = new[] { "approve", "stop" }, decisionMode = "agent",
            prompt = "Publish v{input.version}? Leave {input.other} and {braces} alone.", portDescriptions = new { approve = "Tags v{input.version}." } }, Stopped], Paths);
        factory.Alta.Answer = _ => """{"port":"approve","note":"Fine."}""";
        var run = await factory.Core.Engine.Start(factory.Load("ship"), factory.Request("ship", "Ship it.") with { Inputs = new() { ["version"] = "1.2.0" } }, "alta-1");
        await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the agent decides");
        var prompt = factory.Alta.Sent.Single().Request.Prompt;
        Assert.Contains("Publish v1.2.0? Leave {input.other} and {braces} alone.", prompt);
        Assert.Contains("Tags v1.2.0.", prompt);
    }

    [Fact]
    public async Task Acceptance_reads_the_request_and_incoming_evidence_and_passes_its_note_on()
    {
        await using var factory = new TestFactory();
        factory.Workflow("ship", [Command("check", "echo evidence"),
            new { id = "approval", type = "wait", ports = new[] { "approve", "rework" }, decisionMode = "agent", summarize = true,
                model = "local:judge", reasoning = "medium", reads = Array.Empty<string>(), prompt = "Ready for users?", decisionInstructions = "Check small screens." },
            Agent("implement", "Repair.", "next")],
            ["start.next -> check", "check.pass -> approval", "approval.approve -> end", "approval.rework -> implement", "implement.next -> end"]);
        factory.Alta.Issue = new RunSource("issue", "3", "Mobile", "https://github.com/acme/app/issues/3", "Support portrait mode.", [], ["Also landscape."]);
        factory.Alta.Answer = r => r.Title.Contains("approval/") ? "{\"port\":\"rework\",\"note\":\"Landscape is missing.\"}" : Result("next");
        var run = await factory.Core.Engine.Start(factory.Load("ship"), factory.Request("ship", "Make the shop responsive.") with { Source = factory.Alta.Issue }, "alta-1");
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the agent sends work back");
        var request = factory.Alta.Sent.First().Request;
        Assert.Equal(("local:judge", "medium", false), (request.Model, request.Reasoning, request.SubSessions));
        foreach (var text in new[] { "Ready for users?", "Check small screens.", "Make the shop responsive.", "Support portrait mode.", "Also landscape.", "evidence", "rework", "implement" })
            Assert.Contains(text, request.Prompt);
        Assert.Equal(2, factory.Alta.Sent.Count);
        Assert.Contains("An agent chose 'rework' at the block 'approval', which leads to you, and wrote: Landscape is missing.",
            factory.Alta.Sent.Last().Request.Prompt);
        Assert.Empty(factory.Alta.Notices);
        var decision = run.Blocks.Single(b => b.Block == "approval");
        Assert.NotNull(decision.Session);
        Assert.Equal(decision.Session, Assert.Single(run.Events!, e => e.Kind == "decide").By!.Id);
        Assert.Equal("delegated", JsonNode.Parse(decision.Output!)!["by"]!["kind"]!.GetValue<string>());
        Assert.Contains((await factory.Core.Engine.Report(run.Id)).Sections.SelectMany(s => s.Lines), l => l.Contains("delegated to an agent"));
    }

    [Fact]
    public async Task Restart_resumes_the_delegated_turn_without_an_extra_decision()
    {
        await using var factory = new TestFactory();
        factory.Workflow("ship", [Delegated, Stopped], Paths);
        var run = await factory.Start("ship");
        await factory.Until(run.Id, r => r.Blocks.Single().Session != null, "the acceptance agent started");
        factory.Alta.Answer = _ => """{"port":"approve","note":"The result matches the requirement."}""";
        await factory.Restart();
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "acceptance after reconnect");
        Assert.Single(factory.Alta.Ids);
        Assert.Single(factory.Alta.Sent.Select(s => s.Request.Id).Distinct());
        Assert.Single(run.Events!, e => e.Kind == "decide");
        Assert.DoesNotContain(run.Events!, e => e.Kind == "escalate");
    }

    [Fact]
    public async Task A_new_round_can_be_delegated_again_after_the_person_sent_it_back()
    {
        await using var factory = new TestFactory();
        await factory.Core.Models.Save(new ModelProfile("acceptance", null, "standard", "medium"), null);
        factory.Workflow("trial", [Command("check", "echo check"), new { id = "gate", type = "wait",
            ports = new[] { "approve", "revise" }, decisionMode = "agent", modelProfile = "acceptance" }],
            ["start.next -> check", "check.pass -> gate", "gate.revise -> check", "gate.approve -> end"]);
        factory.Alta.Answer = _ => """{"escalate":true,"note":"Need the device result"}""";
        var run = await factory.Start("trial");
        run = await factory.Until(run.Id, r => r.Blocks.Any(b => b.Status == BlockStatus.Waiting), "the first round needs a person");
        Assert.Contains("Need the device result", run.Blocks.Last().Reason!.En);
        Assert.Equal(("standard", "medium"), (factory.Alta.Sent.First().Request.Tier, factory.Alta.Sent.First().Request.Reasoning));
        factory.Alta.Answer = _ => "```json\n{\"port\":\"approve\",\"note\":\"Verified on the device\"}\n```";
        await factory.Core.Engine.Decide(run.Id, "gate", "revise", "Try again", by: new RunOrigin("canvas"));
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "the second round is delegated again");
        Assert.Equal(2, factory.Alta.Sent.Count);
        Assert.Equal(["canvas", "delegated"], run.Events!.Where(e => e.Kind == "decide").Select(e => e.By!.Kind));
        Assert.Single(run.Events!, e => e.Kind == "escalate");
    }

    [Theory]
    [InlineData("{\"escalate\":true,\"note\":\"Missing evidence\"}")]
    [InlineData("{\"port\":\"approve\"}")]
    [InlineData("{\"port\":\"invalid\",\"note\":\"No\"}")]
    [InlineData("{\"port\":\"stop\",\"port\":\"approve\",\"note\":\"Ambiguous\"}")]
    [InlineData("No answer")]
    [InlineData(null)]
    public async Task An_uncertain_invalid_or_failed_turn_hands_only_this_round_back_to_a_person(string? answer)
    {
        await using var factory = new TestFactory();
        factory.Workflow("ship", [Delegated, Stopped], Paths);
        var run = await factory.Start("ship");
        await factory.Until(run.Id, r => r.Blocks.Single() is { Session: not null, Status: BlockStatus.Running }, "agent at work");
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Decide(run.Id, "approval", "approve", null));
        factory.Alta.Say(factory.Alta.Ids.Single(), answer ?? "Provider down", ok: answer != null);
        run = await factory.Until(run.Id, r => r.Blocks.Single().Status == BlockStatus.Waiting, "human fallback");
        Assert.NotNull(run.Blocks.Single().Reason);
        Assert.Contains(run.Events!, e => e is { Kind: "escalate", By.Kind: "delegated" });
        Assert.Empty(factory.Alta.Posted);
        await factory.Restart();
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Decide(run.Id, "approval", "approve", null, by: new RunOrigin("agent")));
        await factory.Core.Engine.Decide(run.Id, "approval", "stop", "Not ready", by: new RunOrigin("canvas"));
        run = await factory.Until(run.Id, r => r.Status == RunStatus.Finished, "human chose stop");
        Assert.Equal("stopped", run.Outcome);
        Assert.Single(factory.Alta.Sent);
        Assert.Single(run.Events!, e => e.Kind == "escalate");
        Assert.Contains(run.Events!, e => e is { Kind: "decide", By.Kind: "canvas", Detail: "stop" });
    }
}
