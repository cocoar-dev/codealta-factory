using Factory.Tests;
using static Factory.Plugin.Tests.Bridge;

namespace Factory.Plugin.Tests;

// An agent block of a run, from the service over the connection into a session of CodeAlta and back: the plugin
// creates the session, sends the prompt once and reports the turns that end there.
public class AgentSessionTests
{
    private static async Task<(Bridge Bridge, string Run)> Running(Func<string, string?> answer, bool? worktree = null, object? agent = null)
    {
        var bridge = await Start();
        bridge.Alta.Answer = answer;
        bridge.Workflow(bridge.Here, "triage", worktree, [agent ?? Agent("triage", "Ordne ein.", "next")], ["start.next -> triage", "triage.next -> end"]);
        var started = await bridge.Session(bridge.Here.Id, "Tooltip bleibt offen", null, "start", "--workflow", "triage", "--stdin");
        Assert.Equal(0, started.ExitCode);
        return (bridge, started.Result["id"]!.GetValue<string>());
    }

    private static async Task<System.Text.Json.Nodes.JsonNode> Until(Bridge bridge, string run, string status)
    {
        System.Text.Json.Nodes.JsonNode shown = null!;
        try { await Bridge.Until(async () => (shown = await bridge.Show(run))["status"]!.GetValue<string>() == status, "the run is " + status); }
        catch (TimeoutException) { throw new TimeoutException($"The run is not {status}: {shown}\nCalls: {string.Join("\n", bridge.Alta.Calls.Select(c => string.Join(' ', c.Args)))}"); }
        return shown;
    }

    [Fact]
    public async Task The_agent_works_in_a_session_of_its_own_and_its_answer_ends_the_block()
    {
        var (bridge, run) = await Running(_ => Result("next", "Touch-Handler"));
        await using var _ = bridge;
        var shown = await Until(bridge, run, "finished");

        var session = Assert.Single(bridge.Alta.Sessions);
        Assert.Equal(bridge.Here.Id, session.Project);
        Assert.Equal("Tooltip bleibt offen · triage · " + run, session.Title);
        Assert.Contains("--no-worktree", session.CreatedWith);
        Assert.Contains("--no-sub-sessions", session.CreatedWith);
        var prompt = Assert.Single(session.Turns).Prompt;
        Assert.StartsWith("Factory ", prompt);
        Assert.Contains("Ordne ein.", prompt);
        Assert.Single(bridge.Alta.Sent(session.Id));
        var block = shown["blocks"]!.AsArray().Single()!;
        Assert.Equal(session.Id, block["session"]!.GetValue<string>());
        Assert.Equal("""{"summary":"Touch-Handler"}""", block["output"]!.GetValue<string>());
        // What the turn cost comes with it: the model that answered, its tokens, its cost.
        var usage = block["usage"]!;
        Assert.Equal((1, 1200L, 300L, 1000L, 0.02, "USD", 4), (usage["turns"]!.GetValue<int>(), usage["inputTokens"]!.GetValue<long>(), usage["outputTokens"]!.GetValue<long>(),
            usage["cachedInputTokens"]!.GetValue<long>(), usage["cost"]!.GetValue<double>(), usage["costUnit"]!.GetValue<string>(), usage["toolCalls"]!.GetValue<int>()));
        Assert.Equal("fake-answered", usage["models"]!.AsArray().Single()!.GetValue<string>());
        Assert.Equal(prompt.Length, usage["promptChars"]!.GetValue<long>());
        Assert.Equal(1500, usage["durationMs"]!.GetValue<long>());
    }

    [Fact]
    public async Task The_turns_an_agent_ended_to_wait_for_a_command_of_its_own_count_in_what_its_round_cost()
    {
        var (bridge, run) = await Running(_ => null);
        await using var _ = bridge;
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 1 && bridge.Alta.Sessions[0].Turns.Count == 1, "the prompt is sent");
        var session = bridge.Alta.Sessions[0];
        // It starts a command in the background, ends its turn, and goes on when the command has ended; twice.
        bridge.Alta.Jobs[session.Id] = true;
        bridge.Alta.Finish(session, "The tests run.");
        int Asked() => bridge.Alta.Calls.Count(c => c.Args is ["job", "list", ..]);
        await Bridge.Until(() => Asked() > 0, "the plugin sees that a command runs");
        // A plugin that is loaded anew did not see the turn before.
        await bridge.Reload();
        bridge.Alta.Say(session, "[CodeAlta background job] 1", "The build runs.");
        var asked = Asked();
        await Bridge.Until(() => Asked() > asked, "the plugin sees that another command runs");
        bridge.Alta.Say(session, "[CodeAlta background job] 2", Result("next", "Touch-Handler"));
        bridge.Alta.Jobs.Clear();
        var block = (await Until(bridge, run, "finished"))["blocks"]!.AsArray().Single()!;

        Assert.Equal("""{"summary":"Touch-Handler"}""", block["output"]!.GetValue<string>());
        var usage = block["usage"]!;
        Assert.Equal((3, 3600L, 900L, 3000L, 0.06, 12, 4500L), (usage["turns"]!.GetValue<int>(), usage["inputTokens"]!.GetValue<long>(), usage["outputTokens"]!.GetValue<long>(),
            usage["cachedInputTokens"]!.GetValue<long>(), Math.Round(usage["cost"]!.GetValue<double>(), 6), usage["toolCalls"]!.GetValue<int>(), usage["durationMs"]!.GetValue<long>()));
        // What the Factory keeps to count the next turn is its own matter.
        Assert.Null(usage["sessions"]);
    }

    [Fact]
    public async Task A_turn_that_failed_after_a_while_still_leaves_another_model_time_to_take_over()
    {
        var (bridge, run) = await Running(_ => null);
        await using var _ = bridge;
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 1 && bridge.Alta.Sessions[0].Turns.Count == 1, "the prompt is sent");
        bridge.Plugin.TakesOver = TimeSpan.FromSeconds(6);
        int Looked() => bridge.Alta.Calls.Count(c => c.Args is ["session", "turns", ..]);
        await Task.Delay(bridge.Plugin.TakesOver + TimeSpan.FromSeconds(1));
        var session = bridge.Alta.Sessions[0];
        bridge.Alta.Finish(session, null, "failed");
        var looked = Looked();
        await Bridge.Until(() => Looked() > looked + 1, "the plugin sees the turn that failed");
        bridge.Alta.Say(session, "Go on.", Result("next", "Touch-Handler"));
        var block = (await Until(bridge, run, "finished"))["blocks"]!.AsArray().Single()!;
        Assert.Equal("done", block["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_agent_that_waits_for_a_session_it_started_asks_nothing()
    {
        var (bridge, run) = await Running(_ => null);
        await using var _ = bridge;
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 1 && bridge.Alta.Sessions[0].Turns.Count == 1, "the prompt is sent");
        var session = bridge.Alta.Sessions[0];
        var child = bridge.Alta.Add(session.Project, "Read the code");
        (child.Parent, child.Busy) = (session.Id, true);
        bridge.Alta.Finish(session, "I handed that on and wait for the answer.");
        int Looked(string what) => bridge.Alta.Calls.Count(c => what == "session" ? c.Args is ["session", "children", ..] : c.Args is ["job", "list", "--all"]);
        async Task Stands() => Assert.Equal("running", (await bridge.Show(run))["blocks"]!.AsArray().Single()!["status"]!.GetValue<string>());
        await Bridge.Until(() => Looked("session") > 1, "the plugin sees that the session below works");
        await Stands();
        // The session below waits for a command of its own.
        (bridge.Alta.Jobs[child.Id], child.Busy) = (true, false);
        await Bridge.Until(() => Looked("job") > 1, "the plugin sees that the command of the session below runs");
        await Stands();
        // It is done, and its answer has not started the next turn of the agent yet.
        bridge.Alta.Jobs.Clear();
        var looked = Looked("job");
        await Bridge.Until(() => Looked("job") > looked + 1, "the plugin sees that nothing runs any more");
        await Stands();
        bridge.Alta.Say(session, "[CodeAlta child-session answer update]", "One question: which one?");
        // Nothing follows this one: then it is a question.
        await Bridge.Until(async () => (await bridge.Show(run))["blocks"]!.AsArray().Single()!["status"]!.GetValue<string>() == "asking", "the agent asks");
        // A result counts at once, also when a session below still works.
        child.Busy = true;
        bridge.Alta.Say(session, "The first one.", Result("next", "Touch-Handler"));
        var block = (await Until(bridge, run, "finished"))["blocks"]!.AsArray().Single()!;
        Assert.Equal("One question: which one?", block["dialog"]!.AsArray().Single()!["question"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_sessions_an_agent_starts_count_in_what_its_round_cost()
    {
        var (bridge, run) = await Running(_ => null);
        await using var _ = bridge;
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 1 && bridge.Alta.Sessions[0].Turns.Count == 1, "the prompt is sent");
        var session = bridge.Alta.Sessions[0];
        // One it starts, which starts another one, and one of somebody else.
        var child = bridge.Alta.Add(session.Project, "Read the code");
        var grandchild = bridge.Alta.Add(session.Project, "Read the tests");
        var other = bridge.Alta.Add(session.Project, "Something else");
        (child.Parent, grandchild.Parent, child.Archived) = (session.Id, child.Id, true);
        bridge.Alta.Say(child, "Read it.", "Read.");
        bridge.Alta.Say(child, "And that.", "Read too.");
        bridge.Alta.Say(grandchild, "Read them.", "Read.");
        bridge.Alta.Say(other, "Hello.", "Hello.");
        bridge.Alta.Finish(session, Result("next", "Touch-Handler"));
        var usage = (await Until(bridge, run, "finished"))["blocks"]!.AsArray().Single()!["usage"]!;

        // The tokens, the cost and the calls of four turns; the turns and how long they took are those of the agent.
        Assert.Equal((4800L, 1200L, 0.08, 16), (usage["inputTokens"]!.GetValue<long>(), usage["outputTokens"]!.GetValue<long>(),
            Math.Round(usage["cost"]!.GetValue<double>(), 6), usage["toolCalls"]!.GetValue<int>()));
        Assert.Equal((1, 1500L), (usage["turns"]!.GetValue<int>(), usage["durationMs"]!.GetValue<long>()));
    }

    [Fact]
    public async Task A_delegated_human_decision_uses_its_own_model_and_the_implementation_worktree()
    {
        await using var bridge = await Start();
        bridge.Workflow(bridge.Here, "deliver", true, [
            Agent("implement", "Build it.", "next"),
            new { id = "gate", type = "wait", decisionMode = "agent", ports = new[] { "approve" }, model = "local:judge", reasoning = "medium" }
        ], ["start.next -> implement", "implement.next -> gate", "gate.approve -> end"]);
        bridge.Alta.Answer = prompt => prompt.Contains("block gate,")
            ? """{"port":"approve","note":"The shop meets the requirement."}""" : Result("next");
        var started = await bridge.Session(bridge.Here.Id, "Shop", null, "start", "--workflow", "deliver", "--stdin");
        var shown = await Until(bridge, started.Result["id"]!.GetValue<string>(), "finished");

        Assert.Equal(2, bridge.Alta.Sessions.Count);
        var judge = bridge.Alta.Sessions.Last();
        Assert.Equal(bridge.Alta.Sessions.First().Worktree, judge.Worktree);
        Assert.Contains("--worktree-path", judge.CreatedWith);
        Assert.Equal("local:judge@medium", judge.CreatedWith[Array.IndexOf(judge.CreatedWith, "--model-ref") + 1]);
        var gate = shown["blocks"]!.AsArray().Single(b => b!["block"]!.GetValue<string>() == "gate")!;
        Assert.Equal("approve", gate["port"]!.GetValue<string>());
        Assert.Equal(judge.Id, gate["session"]!.GetValue<string>());
        Assert.Equal("fake-answered", gate["usage"]!["models"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task The_agent_of_a_run_works_in_the_CodeAlta_of_the_run_while_the_developer_instance_runs_beside_it()
    {
        var bridge = await Start();
        await using var _ = bridge;
        // The developer instance connects later, with what the plugin keeps for the profile: it is another CodeAlta.
        var (developer, close) = await bridge.Beside(developer: true);
        bridge.Alta.Answer = _ => Result("next");
        bridge.Workflow(bridge.Here, "triage", [Agent("triage", "Ordne ein.", "next")], ["start.next -> triage", "triage.next -> end"]);

        var first = (await bridge.Session(bridge.Here.Id, "Tooltip", null, "start", "--workflow", "triage", "--stdin")).Result["id"]!.GetValue<string>();
        await Until(bridge, first, "finished");
        // And it stays reachable when the developer instance has closed.
        await close();
        var second = (await bridge.Session(bridge.Here.Id, "Tooltip", null, "start", "--workflow", "triage", "--stdin")).Result["id"]!.GetValue<string>();
        await Until(bridge, second, "finished");

        Assert.Equal(2, bridge.Alta.Sessions.Count);
        Assert.Empty(developer.Sessions);
    }

    [Fact]
    public async Task A_request_that_went_to_a_second_CodeAlta_of_the_same_name_comes_to_the_first_when_the_second_goes()
    {
        var bridge = await Start();
        await using var _ = bridge;
        // A second CodeAlta on the same profile bears the name of the first; the one that connected last is asked.
        var (second, close) = await bridge.Beside(developer: false);
        bridge.Alta.Answer = _ => Result("next");
        bridge.Workflow(bridge.Here, "triage", [Agent("triage", "Ordne ein.", "next")], ["start.next -> triage", "triage.next -> end"]);
        var run = (await bridge.Session(bridge.Here.Id, "Tooltip", null, "start", "--workflow", "triage", "--stdin")).Result["id"]!.GetValue<string>();
        await Bridge.Until(() => second.Sessions.Count == 1, "the second CodeAlta is asked for the agent");

        await close();
        await Until(bridge, run, "finished");
        Assert.Single(bridge.Alta.Sessions);
    }

    [Theory]
    [InlineData("Meine Session")]
    [InlineData("Meine Session · 0123456789ab/0123456789abcdef0123456789abcdef")]
    [InlineData("Meine Session · agent · 0123456789ab/0123456789abcdef")]
    [InlineData("Meine Session · no block ID · 0123456789ab/0123456789abcdef0123456789abcdef")]
    public async Task A_request_with_a_title_the_Factory_does_not_give_fails_and_reaches_no_session_of_the_person(string title)
    {
        var bridge = await Start();
        await using var _ = bridge;
        var own = bridge.Alta.Add(bridge.Here.Id, title);

        var turn = await bridge.Ask(new Factory.Contracts.AgentRequest("r-1", bridge.Here.Id, null, own.Title, "Factory r-1\nprompt", null, null, null, null, "", null, false, null));
        Assert.False(turn.Ok);
        Assert.Contains("a title the Factory does not give its sessions: " + title, turn.Error);
        Assert.Empty(own.Turns);
        Assert.Empty(bridge.Alta.Sent(own.Id));
    }

    [Fact]
    public async Task Namesake_agents_in_parallel_calls_get_distinct_sessions_and_the_root_archives_both()
    {
        await using var bridge = await Start();
        bridge.Alta.Answer = _ => Result("next", "published");
        var workflowRoot = Path.Combine(bridge.Here.Path, ".alta", "factory", "workflows");
        Workflow("leaf", """
            {"version":4,"blocks":[{"id":"same","type":"agent","prompt":"Child work."},{"id":"done","type":"exit"}],
             "connections":[{"from":"start","port":"next","to":"same"},{"from":"same","port":"next","to":"done"}]}
            """);
        Workflow("outer", """
            {"version":4,"blocks":[{"id":"first","type":"flow","flow":"leaf","ports":["done"]},{"id":"second","type":"flow","flow":"leaf","ports":["done"]}],
             "connections":[{"from":"start","port":"next","to":"first"},{"from":"start","port":"next","to":"second"},
              {"from":"first","port":"done","to":"end"},{"from":"second","port":"done","to":"end"}]}
            """);
        var run = await bridge.StartInvocationTrial("outer");
        await Until(bridge, run.Id, "finished");
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 2 && bridge.Alta.Sessions.All(s => s.Archived), "the root archives both child sessions");
        var sessions = bridge.Alta.Sessions.ToArray();
        Assert.Equal(2, sessions.Select(s => s.Title).Distinct().Count());
        Assert.All(sessions, session =>
        {
            Assert.Matches(@"^Trial · same · " + run.Id + @"/[0-9a-f]{32}$", session.Title);
            Assert.Single(bridge.Alta.Sent(session.Id));
            Assert.Contains("Child work.", Assert.Single(session.Turns).Prompt);
        });

        void Workflow(string name, string json) =>
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(workflowRoot, name)).FullName, "workflow.json"), json);
    }

    [Fact]
    public async Task Insights_asks_an_agent_in_a_session_of_the_project_with_the_counts_to_read()
    {
        var bridge = await Start();
        await using var _ = bridge;
        // The agent is at work; what it is asked is what counts here.
        bridge.Alta.Answer = _ => null;

        var session = await bridge.Plugin.AskAboutRuns(bridge.Here.Id, null, "issue-to-merge", 30, "label:bug", "en", CancellationToken.None);
        var asked = Assert.Single(bridge.Alta.Sessions);
        Assert.Equal((session, bridge.Here.Id, "issue-to-merge · Insights"), (asked.Id, asked.Project, asked.Title));
        var prompt = Assert.Single(asked.Turns).Prompt;
        Assert.Contains("alta factory stats --workflow issue-to-merge --days 30 --group \"label:bug\"", prompt);
        Assert.Contains("Change nothing yet", prompt);
        // It is no session of a run: its title is not one the Factory gives the agents of its runs, which it archives.
        Assert.DoesNotContain("--label", asked.CreatedWith);

        // A name that is no workflow, or a group that could carry a command, starts nothing.
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.Plugin.AskAboutRuns(bridge.Here.Id, null, "x`; rm -rf ~", 0, null, "en", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.Plugin.AskAboutRuns(bridge.Here.Id, null, "issue-to-merge", 0, "bug\"; rm -rf ~", "en", CancellationToken.None));
        Assert.Single(bridge.Alta.Sessions);
        Assert.Contains("Schau dir", (await bridge.Plugin.AskAboutRuns(bridge.Here.Id, null, "shared/pr-review", 0, null, "de", CancellationToken.None)) is { } german
            ? bridge.Alta.Sessions.Single(s => s.Id == german).Turns.Single().Prompt : "");

        // The period and the run the view counted go into the command; a text that is neither a moment nor an id does not.
        foreach (var (from, run) in new (string?, string?)[] { ("2026-12-11; rm -rf ~", null), ("2026-12-11\n", null), (null, "0123456789ab; id"), (null, "abc") })
            await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.Plugin.AskAboutRuns(bridge.Here.Id, null, "issue-to-merge", 0, null, "en", CancellationToken.None, from: from, run: run));
        Assert.Equal(2, bridge.Alta.Sessions.Count);
        var between = await bridge.Plugin.AskAboutRuns(bridge.Here.Id, null, "issue-to-merge", 0, "label:bug", "en", CancellationToken.None,
            from: "2026-12-11T07:30:00.000Z", to: "2026-12-14", run: "0123456789ab");
        Assert.Contains("`alta factory stats --workflow issue-to-merge --from 2026-12-11T07:30:00.000Z --to 2026-12-14 --run 0123456789ab --group \"label:bug\"`",
            bridge.Alta.Sessions.Single(s => s.Id == between).Turns.Single().Prompt);
    }

    [Fact]
    public async Task A_later_round_goes_into_the_same_session_with_the_shorter_prompt()
    {
        var bridge = await Start();
        await using var _ = bridge;
        bridge.Alta.Answer = _ => Result("next", "done");
        bridge.Workflow(bridge.Here, "loop", [Agent("work", "Ordne ein.", "next"), new { id = "gate", type = "command", command = TestShell.Of("test -f ok || { touch ok; exit 1; }", "if exist ok (exit 0) else (type nul > ok & exit 1)") }],
            ["start.next -> work", "work.next -> gate", "gate.pass -> end", "gate.fail -> work"]);
        var run = (await bridge.Session(bridge.Here.Id, "Tooltip", null, "start", "--workflow", "loop", "--stdin")).Result["id"]!.GetValue<string>();
        await Until(bridge, run, "finished");

        var session = Assert.Single(bridge.Alta.Sessions);
        Assert.Equal(2, session.Turns.Count);
        Assert.Contains("Ordne ein.", session.Turns[0].Prompt);
        Assert.DoesNotContain("Ordne ein.", session.Turns[1].Prompt);
        Assert.Contains("because 'gate' chose 'fail'", session.Turns[1].Prompt);
        // Each round costs its own turn, though CodeAlta reports what the whole session cost.
        var rounds = (await bridge.Show(run))["blocks"]!.AsArray().Where(b => b!["block"]!.GetValue<string>() == "work").Select(b => b!["usage"]!).ToArray();
        Assert.Equal([(1, 1200L, 0.02), (1, 1200L, 0.02)], rounds.Select(u => (u["turns"]!.GetValue<int>(), u["inputTokens"]!.GetValue<long>(), Math.Round(u["cost"]!.GetValue<double>(), 6))));
    }

    [Fact]
    public async Task An_answer_from_the_canvas_goes_to_the_session_and_the_run_keeps_it_as_answered_in_the_canvas()
    {
        var (bridge, run) = await Running(prompt => prompt.StartsWith("Factory ") ? "Welche iOS-Version?" : Result("next", "iOS 18: " + prompt));
        await using var _ = bridge;
        await Bridge.Until(async () => (await bridge.Show(run))["blocks"]!.AsArray().Single()!["status"]!.GetValue<string>() == "asking", "the agent asks");

        var wrong = await bridge.Session(bridge.Here.Id, "iOS 18", null, "answer", run, "--block", "fix", "--stdin");
        Assert.Equal(1, wrong.ExitCode);
        Assert.Equal("The block 'fix' does not wait for an answer.", wrong.Error);
        var empty = await bridge.Session(bridge.Here.Id, "  ", null, "answer", run, "--block", "triage", "--stdin");
        Assert.Equal("Enter an answer.", empty.Error);
        // An answer the canvas wrote for another round of the block goes nowhere.
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() => bridge.Plugin.AnswerQuestion(run, "triage", "iOS 17", new Factory.Contracts.RunOrigin("canvas"), CancellationToken.None, round: 3));
        Assert.Contains("The question of round 4 of 'triage' is no longer open", stale.Message);

        var answered = await bridge.Session(bridge.Here.Id, "iOS 18, auf dem iPhone 15\n", null, "answer", run, "--block", "triage", "--stdin");
        Assert.Equal(0, answered.ExitCode);
        var shown = await Until(bridge, run, "finished");

        var session = Assert.Single(bridge.Alta.Sessions);
        Assert.Equal("iOS 18, auf dem iPhone 15", session.Turns.Last().Prompt);
        var block = shown["blocks"]!.AsArray().Single()!;
        Assert.Equal("""{"summary":"iOS 18: iOS 18, auf dem iPhone 15"}""", block["output"]!.GetValue<string>());
        var said = Assert.Single(block["dialog"]!.AsArray())!;
        Assert.Equal(("Welche iOS-Version?", "iOS 18, auf dem iPhone 15", "canvas"),
            (said["question"]!.GetValue<string>(), said["answer"]!.GetValue<string>(), said["answeredIn"]!.GetValue<string>()));
    }

    private const string Card = """
        {"questions":[
          {"title":"Formulas","question":"How are formulas made safe?","description":"Excel runs them.","choices":[{"title":"Quote them","description":"They stay readable."},{"title":"Drop them"}]},
          {"title":"BOM","question":"Does the file start with a BOM?","choices":[{"title":"Yes"},{"title":"No"}],"freeform":{"title":"Notes"}}]}
        """;

    [Fact]
    public async Task The_questions_of_a_card_in_the_session_are_shown_with_their_choices_and_answered_on_the_card_alone()
    {
        var (bridge, run) = await Running(prompt => prompt.StartsWith("Factory ") ? null : Result("next", "from the canvas: " + prompt));
        await using var _ = bridge;
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 1 && bridge.Alta.Sessions[0].Turns.Count == 1, "the prompt is sent");
        var session = bridge.Alta.Sessions[0];
        // The agent puts the card into its session, and ends its turn a while later: a session it started worked on.
        bridge.Alta.Runs(session, ["ask", "--help"]);
        bridge.Alta.Runs(session, ["ask", "--stdin"], Card);
        bridge.Alta.Runs(session, ["session", "list"]);
        var child = bridge.Alta.Add(session.Project, "Read the code");
        (child.Parent, child.Busy) = (session.Id, true);
        bridge.Alta.Finish(session, "I wait for the answer to the two open questions.");
        await Bridge.Until(() => bridge.Alta.Calls.Any(c => c.Args is ["session", "children", ..]), "the plugin sees that the session below works");
        bridge.Alta.Say(session, "[CodeAlta child-session answer update]", "I still wait for the answer.");
        child.Busy = false;

        async Task<System.Text.Json.Nodes.JsonNode> Block() => (await bridge.Show(run))["blocks"]!.AsArray().Single()!;
        await Bridge.Until(async () => (await Block())["status"]!.GetValue<string>() == "asking", "the agent asks");
        const string Questions = """
            **Formulas**

            How are formulas made safe?

            Excel runs them.

            - Quote them: They stay readable.
            - Drop them

            **BOM**

            Does the file start with a BOM?

            - Yes
            - No
            """;
        var asked = await Block();
        Assert.Equal(Questions.ReplaceLineEndings("\n"), asked["question"]!.GetValue<string>());
        Assert.True(Assert.Single(asked["dialog"]!.AsArray())!["card"]!.GetValue<bool>());
        Assert.Contains("on a card in the session", asked["reason"]!.GetValue<string>());

        // An answer beside the card would leave the card open: it goes nowhere.
        var beside = await bridge.Session(bridge.Here.Id, "Quote them", null, "answer", run, "--block", "triage", "--stdin");
        Assert.Equal((1, "The questions are on a card in the session of the agent. Answer them there."), (beside.ExitCode, beside.Error));
        Assert.Single(bridge.Alta.Sent(session.Id));

        // The answer of the card is a prompt of the session. What the agent asks after it is a question as any other.
        bridge.Alta.Say(session, "# Ask response\n\n## Answers\n\n1. How are formulas made safe?\n\nQuote them", "And which separator?");
        await Bridge.Until(async () => (await Block())["question"]?.GetValue<string>() == "And which separator?", "the agent asks again");
        var answered = await bridge.Session(bridge.Here.Id, "A comma", null, "answer", run, "--block", "triage", "--stdin");
        Assert.Equal(0, answered.ExitCode);
        var dialog = (await Until(bridge, run, "finished"))["blocks"]!.AsArray().Single()!["dialog"]!.AsArray();
        Assert.Equal(["session", "canvas"], dialog.Select(d => d!["answeredIn"]!.GetValue<string>()));
        Assert.Contains("Quote them", dialog[0]!["answer"]!.GetValue<string>());
        Assert.Null(dialog[1]!["card"]);
    }

    [Fact]
    public async Task A_result_counts_also_when_a_card_is_left_in_the_session()
    {
        var (bridge, run) = await Running(_ => null);
        await using var _ = bridge;
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 1 && bridge.Alta.Sessions[0].Turns.Count == 1, "the prompt is sent");
        var session = bridge.Alta.Sessions[0];
        bridge.Alta.Runs(session, ["ask", "--stdin"], Card);
        bridge.Alta.Finish(session, Result("next", "Touch-Handler"));
        Assert.Null((await Until(bridge, run, "finished"))["blocks"]!.AsArray().Single()!["dialog"]);
    }

    [Theory]
    [InlineData("""{"args":["ask","--help"]}""", null)]
    [InlineData("""{"args":["ask","--session=other","--stdin"],"stdin":"{\"questions\":[{\"title\":\"A\",\"question\":\"B?\"}]}"}""", null)]
    [InlineData("""{"args":["ask","--session","mine","--stdin"],"stdin":"{\"questions\":[{\"title\":\"A\",\"question\":\"B?\"}]}"}""", "**A**\n\nB?")]
    [InlineData("""{"args":["ask","--stdin"],"stdin":"{\"questions\":[{\"title\":\"cut o"}""", "")]
    [InlineData("""{"args":["ask","--stdin"],"stdin":"{\"questions\":[{\"ti""", "")]
    [InlineData(null, "")]
    public void A_card_counts_only_in_its_own_session_and_also_when_its_questions_cannot_be_read(string? arguments, string? questions) =>
        Assert.Equal(questions, FactoryPlugin.Asked(arguments, "mine"));

    [Fact]
    public async Task The_session_gets_the_agent_prompt_the_model_and_a_worktree_of_its_own()
    {
        var (bridge, run) = await Running(_ => Result("next"), worktree: true,
            agent: Agent("triage", "Ordne ein.", "factory-review", "anthropic:opus", null, "high"));
        await using var _ = bridge;
        await Until(bridge, run, "finished");

        var created = Assert.Single(bridge.Alta.Sessions).CreatedWith;
        Assert.Equal("factory-review", created[Array.IndexOf(created, "--prompt-id") + 1]);
        Assert.Equal("anthropic:opus@high", created[Array.IndexOf(created, "--model-ref") + 1]);
        Assert.Contains("--worktree", created);
        Assert.DoesNotContain("--tier", created);
    }

    [Fact]
    public async Task A_reloaded_plugin_finds_the_session_and_does_not_send_the_prompt_again()
    {
        var (bridge, run) = await Running(_ => null);
        await using var _ = bridge;
        await Bridge.Until(() => bridge.Alta.Sessions.Count == 1 && bridge.Alta.Sessions[0].Turns.Count == 1, "the prompt is sent");

        await bridge.Reload();
        var session = bridge.Alta.Sessions[0];
        bridge.Alta.Finish(session, Result("next", "nach dem Reload"));
        var shown = await Until(bridge, run, "finished");

        Assert.Single(bridge.Alta.Sessions);
        Assert.Single(bridge.Alta.Sent(session.Id));
        Assert.Equal("""{"summary":"nach dem Reload"}""", shown["blocks"]!.AsArray().Single()!["output"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_question_of_the_agent_is_announced_and_the_answer_in_the_session_ends_the_block()
    {
        var (bridge, run) = await Running(_ => "Welche iOS-Version ist betroffen?");
        await using var _ = bridge;
        await Bridge.Until(async () => (await bridge.Show(run))["blocks"]!.AsArray().Single()!["status"]!.GetValue<string>() == "asking", "the agent asks");
        var session = bridge.Alta.Sessions.Single();
        await Bridge.Until(() => !bridge.Ui.Notifications.IsEmpty, "CodeAlta announces the question");
        var notice = Assert.Single(bridge.Ui.Notifications);
        Assert.Equal(session.Id, notice.SessionId);
        Assert.Contains("Welche iOS-Version ist betroffen?", notice.Body);

        bridge.Alta.Say(session, "iOS 18", Result("next", "iOS 18, Touch-Handler"));
        var shown = await Until(bridge, run, "finished");
        Assert.Equal("""{"summary":"iOS 18, Touch-Handler"}""", shown["blocks"]!.AsArray().Single()!["output"]!.GetValue<string>());
        Assert.Single(bridge.Alta.Sent(session.Id));
    }
}
