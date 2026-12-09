using System.Text.Json;
using Factory.Contracts;
using Factory.Service;
using static Factory.Tests.TestFactory;

namespace Factory.Tests;

// Source-agnostic triggers (tag map + schedules), question-tag protection, single-active-run per source,
// and the source script module (source.Comment / source.UpdateTags).
public class TriggerTests
{
    private sealed class FakeClock(DateTime start) : TimeProvider
    {
        public DateTime Now { get; set; } = DateTime.SpecifyKind(start, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    [Fact]
    public async Task Trigger_config_validates_unknown_workflows_question_tag_collisions_and_cron()
    {
        await using var factory = new TestFactory();
        factory.Workflow("plan", [Command("ok", "echo ok")], ["start.next -> ok", "ok.pass -> end"]);

        var bad = new TriggerConfig(1, "00:00:05", "waiting", [
            new TriggerRule("plan-1", "github.issue", "missing", Tag: "create Plan"),
            new TriggerRule("plan-1", "github.issue", "plan", Tag: "waiting"),
            new TriggerRule("sched", "schedule", "plan", Cron: "bad cron"),
        ]);
        var errors = TriggerFiles.Validate(factory.Project, bad, factory.Core.SharedWorkflowsRoot);

        Assert.Contains(errors, e => e.En.Contains("00:00:10"));
        Assert.Contains(errors, e => e.En.Contains("no workflow 'missing'"));
        Assert.Contains(errors, e => e.En.Contains("more than once"));
        Assert.Contains(errors, e => e.En.Contains("cannot also be a trigger tag"));
        Assert.Contains(errors, e => e.En.Contains("invalid cron"));
    }

    [Theory]
    [InlineData("0 8 * * 5-7", "fri sat sun")]
    [InlineData("0 8 * * 1-7/2", "mon wed fri sun")]
    [InlineData("0 8 * * 0,7", "sun")]
    [InlineData("0 8 * * 1-5", "mon tue wed thu fri")]
    public void Sunday_is_both_0_and_7_in_cron_ranges(string cron, string days)
    {
        Assert.True(CronSchedule.TryParse(cron, out var schedule));
        // 2026-12-06 is a Sunday.
        var week = Enumerable.Range(0, 7).Select(day => new DateTime(2026, 12, 6, 8, 0, 0, DateTimeKind.Utc).AddDays(day));
        var names = week.Where(schedule!.Matches).Select(d => d.DayOfWeek.ToString()[..3].ToLowerInvariant());
        Assert.Equal(days.Split(' ').Order(), names.Order());
    }

    [Fact]
    public async Task A_rule_with_a_fault_stops_only_itself_and_a_fault_of_the_file_stops_every_rule()
    {
        await using var factory = new TestFactory();
        factory.Workflow("plan", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var rules = new TriggerConfig(Triggers:
        [
            new("plan", "github.issue", "plan", Tag: "plan"),
            new("typo", "github.issues", "plan", Tag: "plan"),
            new("gone", "github.issue", "missing", Tag: "plan"),
        ]);
        var saved = TriggerFiles.Save(factory.Project, JsonSerializer.Serialize(rules, WorkflowDefinition.Json), "", factory.Core.SharedWorkflowsRoot);
        Assert.Contains(saved.Errors, e => e.En.Contains("no trigger kind 'github.issues'"));
        Assert.Contains(saved.Errors, e => e.En.Contains("no workflow 'missing'"));
        factory.Alta.PolledSources = (_, kind, _) => kind == "github.issue"
            ? [new RunSource("issue", "42", "Dark mode", "https://github.com/acme/app/issues/42", null, ["plan"], [])] : [];
        factory.Core.Triggers.Watch("alta-1", [new TriggerWatch("project-1", factory.Project, null, "en", "main")]);

        Assert.Equal(1, await factory.Core.Triggers.PollOnceAsync());
        var run = Assert.Single(await factory.Core.Engine.List("project-1"));
        Assert.EndsWith("/plan", run.Workflow);
        var listed = await factory.Core.Triggers.List("project-1");
        Assert.Empty(listed.Errors);
        Assert.Empty(listed.Triggers.Single(t => t.Id == "plan").Errors);
        Assert.Contains(listed.Triggers.Single(t => t.Id == "typo").Errors, e => e.En.Contains("github.issues"));
        Assert.Contains(listed.Triggers.Single(t => t.Id == "gone").Errors, e => e.En.Contains("missing"));

        await factory.Core.Engine.Decide(run.Id, "hold", "go", null);
        TriggerFiles.Save(factory.Project, JsonSerializer.Serialize(rules with { Version = 2 }, WorkflowDefinition.Json), null, factory.Core.SharedWorkflowsRoot);
        Assert.Equal(0, await factory.Core.Triggers.PollOnceAsync());
        Assert.Contains((await factory.Core.Triggers.List("project-1")).Errors, e => e.En.Contains("version 1"));
    }

    [Fact]
    public async Task Tag_triggers_allow_different_keys_and_apply_only_the_first_matching_rule_for_each_key()
    {
        await using var factory = new TestFactory();
        factory.Workflow("plan", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        factory.Workflow("implement", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        factory.Workflow("analysis", new { concurrencyKey = "analysis" }, [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var rules = new TriggerConfig(Triggers:
        [
            new("plan", "github.issue", "plan", Tag: "plan"),
            new("implement", "github.issue", "implement", Tag: "implement"),
            new("analysis", "github.issue", "analysis", Tag: "analysis"),
        ]);
        var saved = TriggerFiles.Save(factory.Project, JsonSerializer.Serialize(rules, WorkflowDefinition.Json), "", factory.Core.SharedWorkflowsRoot);
        Assert.Empty(saved.Errors);
        factory.Alta.PolledSources = (_, _, _) => [new RunSource("issue", "42", "Dark mode", "https://github.com/acme/app/issues/42", null,
            ["plan", "implement", "analysis"], [])];
        factory.Core.Triggers.Watch("alta-1", [new TriggerWatch("project-1", factory.Project, null, "en", "main")]);

        Assert.Equal(2, await factory.Core.Triggers.PollOnceAsync());
        var runs = await factory.Core.Engine.List("project-1");
        Assert.Equal(["analysis", "default"], runs.Select(run => run.ConcurrencyKey).Order());
        Assert.DoesNotContain(runs, run => run.Workflow.EndsWith("/implement"));
        Assert.Equal(0, await factory.Core.Triggers.PollOnceAsync());
        Assert.Equal(2, (await factory.Core.Engine.List("project-1")).Length);
    }

    [Fact]
    public async Task Tag_trigger_starts_plan_protects_questions_runs_source_module_and_transitions_to_implement()
    {
        await using var factory = new TestFactory();
        // feature-plan: agent asks a question first, then finishes; script posts plan via source module.
        factory.Workflow("feature-plan",
            [Agent("plan", "Create a plan."), Script("post-plan")],
            ["start.next -> plan", "plan.next -> post-plan", "post-plan.next -> end"],
            ("post-plan.ts", """
                import * as run from 'run';
                import * as source from 'source';
                await source.Comment("Plan: " + run.Outputs.plan.summary, { marker: "plan" });
                export const result = { port: "next", output: { summary: "posted" } };
                """));
        factory.Workflow("feature-implement",
            [Agent("impl", "Implement the plan.")],
            ["start.next -> impl", "impl.next -> end"]);

        var triggers = new TriggerConfig(1, null, "waiting-for-user", [
            new TriggerRule("plan", "github.issue", "feature-plan", Tag: "create Plan",
                OnStart: new TriggerActions(AddTags: ["planning"], RemoveTags: ["create Plan"]),
                OnFinish: new TriggerActions(AddTags: ["plan-ready"], RemoveTags: ["planning"])),
            new TriggerRule("impl", "github.issue", "feature-implement", Tag: "implement",
                OnStart: new TriggerActions(RemoveTags: ["implement"]),
                OnFinish: new TriggerActions(AddTags: ["in-review"]))
        ]);
        var saved = TriggerFiles.Save(factory.Project, JsonSerializer.Serialize(triggers, WorkflowDefinition.Json), "", factory.Core.SharedWorkflowsRoot);
        Assert.Empty(saved.Errors);

        var url = "https://github.com/acme/app/issues/42";
        var labels = new List<string> { "create Plan" };
        var comments = new List<string>();
        RunSource CurrentIssue() => new("issue", "42", "Dark mode", url, "Add dark mode", labels.ToArray(), comments.ToArray());

        factory.Alta.Issue = CurrentIssue();
        factory.Alta.PolledSources = (_, kind, tags) =>
            kind == "github.issue" && labels.Any(l => tags.Contains(l, StringComparer.OrdinalIgnoreCase)) ? [CurrentIssue()] : [];

        // Agent asks a question on the first turn of feature-plan, then succeeds once answered.
        var asked = false;
        factory.Alta.Answer = req =>
        {
            if (req.Prompt.Contains("Create a plan.") && req.Reply == null && !asked)
            {
                asked = true;
                return "Should dark mode follow OS preference?";
            }
            return Result("next", req.Prompt.Contains("Create a plan.") ? "Use prefers-color-scheme" : "Implemented dark mode");
        };

        factory.Core.Triggers.Watch("alta-1", [new TriggerWatch("project-1", factory.Project, null, "en", "main")]);

        // 1. Poll triggers feature-plan and swaps create Plan -> planning.
        Assert.Equal(1, await factory.Core.Triggers.PollOnceAsync());
        var runs = await factory.Core.Engine.List("project-1");
        var planRun = Assert.Single(runs);
        var startTags = Assert.Single(factory.Alta.TagUpdates);
        Assert.Equal(["planning"], startTags.Add);
        Assert.Equal(["create Plan"], startTags.Remove);
        labels.Remove("create Plan");
        labels.Add("planning");

        // 2. Plan agent asks a question using the configured questionTag ("waiting-for-user").
        await factory.Until(() => !factory.Alta.Posted.IsEmpty, "plan agent posts question");
        Assert.Equal("waiting-for-user", Assert.Single(factory.Alta.PostedQuestionTags));
        // The canvas names the label to remove from what the run says.
        Assert.Equal("waiting-for-user", (await factory.Core.Engine.Get(planRun.Id, false)).QuestionTag);
        labels.Add("waiting-for-user");

        // 3. Even if someone sets "implement" while the question is open, poller does not start a second workflow.
        labels.Add("implement");
        Assert.Equal(0, await factory.Core.Triggers.PollOnceAsync());
        // Manual start of a second workflow on the same source is also refused while active.
        await Assert.ThrowsAsync<FactoryException>(() => factory.Core.Engine.Start(
            factory.Load("feature-implement"),
            new StartRunRequest("projects/test/feature-implement", "project-1", factory.Project, "impl", Source: CurrentIssue()),
            "alta-1"));

        // 4. Answer the question -> feature-plan posts plan via source.Comment and transitions planning -> plan-ready.
        labels.Remove("waiting-for-user");
        labels.Remove("implement");
        comments.Add("user, 2026-12-09: Yes, follow OS preference.");
        factory.Alta.Answered = new SourceAnswer(CurrentIssue(), ["user, 2026-12-09: Yes, follow OS preference."]);

        var finishedPlan = await factory.Until(planRun.Id, r => r.Status == RunStatus.Finished, "feature-plan finishes");
        Assert.Equal(RunStatus.Finished, finishedPlan.Status);
        var planComment = Assert.Single(factory.Alta.Comments);
        Assert.StartsWith("plan run=", planComment.Marker);
        Assert.Contains("Use prefers-color-scheme", planComment.Body);
        await factory.Until(() => factory.Alta.TagUpdates.Count == 2, "onFinish tags applied");
        var finishTags = factory.Alta.TagUpdates.Last();
        Assert.Equal(["plan-ready"], finishTags.Add);
        Assert.Equal(["planning"], finishTags.Remove);
        labels.Remove("planning");
        labels.Add("plan-ready");
        comments.Add($"bot, 2026-12-09: <!-- factory:{planComment.Marker} -->\n{planComment.Body}");

        // 5. Now user sets "implement" -> feature-implement starts and receives the plan hint & comments.
        labels.Add("implement");
        factory.Alta.Issue = CurrentIssue();
        Assert.Equal(1, await factory.Core.Triggers.PollOnceAsync());
        var implRun = (await factory.Core.Engine.List("project-1")).First(r => r.Id != planRun.Id);
        var finishedImpl = await factory.Until(implRun.Id, r => r.Status == RunStatus.Finished, "feature-implement finishes");
        Assert.Equal(RunStatus.Finished, finishedImpl.Status);
        Assert.Contains(factory.Alta.Prompts, p => p.Prompt.Contains("factory:plan") && p.Prompt.Contains("Use prefers-color-scheme"));
    }

    [Fact]
    public async Task Schedule_trigger_fires_on_cron_minute_and_does_not_double_fire()
    {
        var clock = new FakeClock(new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc));
        await using var factory = new TestFactory(clock);
        factory.Workflow("audit", [Command("check", "echo ok")], ["start.next -> check", "check.pass -> end"]);

        var triggers = new TriggerConfig(1, null, null, [
            new TriggerRule("morning-audit", "schedule", "audit", Cron: "0 8 * * *", Task: "Run daily audit")
        ]);
        Assert.Empty(TriggerFiles.Save(factory.Project, JsonSerializer.Serialize(triggers, WorkflowDefinition.Json), "", factory.Core.SharedWorkflowsRoot).Errors);
        factory.Core.Triggers.Watch("alta-1", [new TriggerWatch("project-1", factory.Project, null, "en", "main")]);

        // 08:00 matches "0 8 * * *" -> fires once.
        Assert.Equal(1, await factory.Core.Triggers.PollOnceAsync());
        var first = Assert.Single(await factory.Core.Engine.List("project-1"));
        await factory.Until(first.Id, r => r.Status == RunStatus.Finished, "first scheduled run finishes");

        // Same minute (08:00:30) -> does NOT fire again.
        clock.Now = clock.Now.AddSeconds(30);
        Assert.Equal(0, await factory.Core.Triggers.PollOnceAsync());

        // Next day 08:00 -> fires a second time.
        clock.Now = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
        Assert.Equal(1, await factory.Core.Triggers.PollOnceAsync());
        Assert.Equal(2, (await factory.Core.Engine.List("project-1")).Length);
    }

    [Fact]
    public async Task An_interval_schedule_fires_at_the_first_poll_then_once_the_interval_passed_and_never_beside_its_running_run()
    {
        var clock = new FakeClock(new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc));
        await using var factory = new TestFactory(clock);
        factory.Workflow("audit", [Wait("hold", "go")], ["start.next -> hold", "hold.go -> end"]);
        var triggers = new TriggerConfig(Triggers: [new TriggerRule("audit", "schedule", "audit", Interval: "06:00:00")]);
        Assert.Empty(TriggerFiles.Save(factory.Project, JsonSerializer.Serialize(triggers, WorkflowDefinition.Json), "", factory.Core.SharedWorkflowsRoot).Errors);
        factory.Core.Triggers.Watch("alta-1", [new TriggerWatch("project-1", factory.Project, null, "en", "main")]);

        Assert.Equal(1, await factory.Core.Triggers.PollOnceAsync());
        var first = Assert.Single(await factory.Core.Engine.List("project-1"));
        clock.Now = clock.Now.AddHours(5);
        Assert.Equal(0, await factory.Core.Triggers.PollOnceAsync());

        // Due, but its run still waits: nothing starts beside it.
        clock.Now = clock.Now.AddHours(2);
        Assert.Equal(0, await factory.Core.Triggers.PollOnceAsync());
        await factory.Core.Engine.Decide(first.Id, "hold", "go", null);
        await factory.Until(first.Id, r => r.Status == RunStatus.Finished, "the first run finishes");
        Assert.Equal(1, await factory.Core.Triggers.PollOnceAsync());
        Assert.Equal(2, (await factory.Core.Engine.List("project-1")).Length);
    }

    [Fact]
    public async Task A_disabled_rule_does_not_fire()
    {
        var clock = new FakeClock(new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc));
        await using var factory = new TestFactory(clock);
        factory.Workflow("audit", [Command("check", "echo ok")], ["start.next -> check", "check.pass -> end"]);
        var triggers = new TriggerConfig(Triggers: [new TriggerRule("audit", "schedule", "audit", Interval: "00:01:00", Enabled: false)]);
        Assert.Empty(TriggerFiles.Save(factory.Project, JsonSerializer.Serialize(triggers, WorkflowDefinition.Json), "", factory.Core.SharedWorkflowsRoot).Errors);
        factory.Core.Triggers.Watch("alta-1", [new TriggerWatch("project-1", factory.Project, null, "en", "main")]);

        Assert.Equal(0, await factory.Core.Triggers.PollOnceAsync());
        Assert.Empty(await factory.Core.Engine.List("project-1"));
    }
}
