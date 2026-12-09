# Triggers & Schedules

With `.alta/factory/triggers.json`, a project can trigger workflows automatically — either when a tag (label) is applied to an issue or pull request, or on a recurring cron/interval schedule.

## Source-Agnostic Architecture

A trigger only detects an event and passes a neutral `RunSource` (or runs without a source for schedules):

- The **Factory service** has no GitHub-specific code. It owns trigger rules, conflict protection, cron/interval evaluation, and question state through abstract channel calls.
- The **`factory` plugin** maps each trigger `kind` (`github.issue`, `github.pr`, …) to the concrete tracker — currently GitHub via `gh`.
- **Workflows and scripts** stay tracker-neutral: they read `run.Source` and act through the `source` module (`source.Comment`, `source.UpdateTags`).

```mermaid
flowchart LR
  T[".alta/factory/triggers.json"] --> E["TriggerEngine (Service)"]
  E -- "PollTaggedSources(kind, tags)" --> P["Plugin Channel (gh)"]
  P -- "RunSource (issue / pr)" --> E
  E -- "onStart: update tags" --> P
  E -- "StartRun" --> W["Workflow"]
  W -- "source.Comment / UpdateTags" --> P
  W -- "Finished -> onFinish" --> E
```

## Schema of `.alta/factory/triggers.json`

The file lives at `.alta/factory/triggers.json` in a project and can be edited directly or through the **Triggers** panel in the **Factory** canvas. See [triggers.json](../plugin/factory/samples/triggers.json) of the samples for a full template.

```json
{
  "version": 1,
  "questionTag": "needs-info",
  "triggers": [
    {
      "id": "plan-issue",
      "kind": "github.issue",
      "tag": "factory-plan",
      "workflow": "feature-plan",
      "onStart": { "removeTags": ["factory-plan"], "addTags": ["planning"] },
      "onFinish": { "removeTags": ["planning"], "addTags": ["plan-ready"] }
    },
    {
      "id": "implement-issue",
      "kind": "github.issue",
      "tag": "factory-implement",
      "workflow": "issue-to-merge",
      "onStart": { "removeTags": ["factory-implement"] },
      "onFinish": { "addTags": ["in-review"] }
    },
    {
      "id": "nightly-audit",
      "kind": "schedule",
      "cron": "0 3 * * 1-5",
      "workflow": "shared/dependency-check",
      "task": "Check pending security updates and summarize findings."
    }
  ]
}
```

### Top-Level Fields

| Field | Default | Meaning |
| --- | --- | --- |
| `version` | `1` | Format version; must be `1`. |
| `poll` | — | Validated `TimeSpan` (minimum `00:00:10`), not used yet: every project is polled at the interval of `Factory__TriggerPoll` (default `00:02:00`, see [Operations](operations.md#environment-variables)). |
| `questionTag` | `"needs-info"` | Project-specific label used when an agent asks a question. Must **not** also be used as a trigger `tag`. |
| `triggers` | `[]` | List of trigger rules. |

### Rule Fields

| Field | Required | Meaning |
| --- | --- | --- |
| `id` | yes | Unique rule identifier (`^[A-Za-z][A-Za-z0-9_-]*$`). |
| `kind` | yes | Trigger kind: `github.issue`, `github.pr`, or `schedule`; any other kind is a validation error. |
| `workflow` | yes | Target workflow: local name (`feature-plan`), `projects/<project>/<name>`, or cross-project `shared/<name>`. |
| `tag` | for tag triggers | Tag/label on the source that starts the workflow (case-insensitive). |
| `cron` | for `schedule` | 5-field **UTC** cron expression (provide either `cron` or `interval`, never both). |
| `interval` | for `schedule` | `TimeSpan` duration, minimum `00:01:00` (e.g. `"06:00:00"` or `"1.00:00:00"`). |
| `targetBranch` | no | Target branch for worktree runs. If omitted on a workflow with `"worktree": true`, a `github.pr` run targets the base branch of the pull request and a `github.issue` run the project's default branch. |
| `task` | no | Custom task prompt. If omitted, the service generates a default prompt referencing the source or schedule rule ID. |
| `onStart` | no | Source actions executed right after the run starts (`addTags`, `removeTags`). |
| `onFinish` | no | Source actions executed when the run finishes cleanly (`addTags`, `removeTags`, `commentMarker`). |
| `enabled` | no (`true`) | Set to `false` to disable a rule temporarily without deleting it. |

> [!NOTE]
> When `onFinish` sets `commentMarker` (e.g. `"summary"`), the service automatically posts the run's completion report to the source with an invisible `<!-- factory:<marker> run=<run-id> -->` header.

## Cron Expressions & Schedules

Schedules (`"kind": "schedule"`) are evaluated in **UTC**:

```text
┌───────────── minute (0–59)
│ ┌─────────── hour (0–23)
│ │ ┌───────── day of month (1–31)
│ │ │ ┌─────── month (1–12)
│ │ │ │ ┌───── day of week (0–6, Sunday = 0 or 7)
* * * * *
```

Supported syntax per field: `*`, `*/n`, single values (`5`), ranges (`1-5`), stepped ranges (`0-30/10`), and comma-separated lists (`1,15`).

- **No overlap:** While the previous run started by a schedule rule is still `running` or `blocked`, the rule does not fire. When that run ends, the rule fires at the next poll if a scheduled time passed meanwhile — once, not once per missed time.
- **Restart catch-up cap:** If the service was offline, `CronSchedule` looks back at most **7 days** and fires once rather than queuing a backlog.
- **Intervals (`interval`):** Fires on the first poll and then whenever at least the configured `TimeSpan` has elapsed since the previous start.

## Concurrency keys

Factory admits one active run for each combination of project, source and key. A run holds its key in the `running` and `blocked` states, including while it waits for an answer or approval. Finishing or cancelling the run releases the key.

- Issues, PRs and work items use the key `default` unless the workflow sets `concurrencyKey` in `workflow.json`. Set it in the canvas workflow settings as well. A manual start can override it with the key field in the canvas or with `--concurrency-key`.
- Use the same key for workflows that write to the same source. Distinct keys such as `analysis:opus` and `analysis:fable` allow separate analyses to run in parallel. Keys are case-sensitive and surrounding spaces are trimmed.
- Free-text and scheduled runs can overlap by default, subject to the schedule rule's own limit. An explicitly configured key groups source-free runs within the project.
- For the implicit `default` key, a manual start of the same workflow returns the active run. For an explicitly configured key, the same workflow, task, target branch, space and language return the active run. Other manual starts on an occupied key report which run holds it. If several tags match, the first rule for each key takes precedence. A trigger on an occupied key can try again on a later poll while its tag is still present.

![The Start a run dialog of the canvas: a workflow, GitHub issue 9 as the task source, additional instructions, the target branch, and the concurrency key field with default as its placeholder](img/factory-start-dialog-dark.webp)

For a model comparison, configure each workflow's model profile and use a separate key on the same PR.

```text
alta factory start --workflow review-opus --pr 42 --concurrency-key analysis:opus
alta factory start --workflow review-fable --pr 42 --concurrency-key analysis:fable
```

## Labels and Comments as Steps

What `onStart` and `onFinish` do can also be steps of the workflow: a `labels` block at its start (`"add": ["planning"], "remove": ["factory-plan"]`) and at its end, and a `comment` block with a `marker` for what `commentMarker` posts. For the people on the issue, post a short text rather than the whole report. A comment block only posts what it is given; to have the text written, put a block of the **Summarize** preset before it: on the `quick` tier, it reads the outputs of the blocks before it and returns `text` for people (the root cause of a bug, what was done, what is left open). Its additional instructions say what matters in this project, such as "At most 200 characters, in English"; for a local model, give the block a model profile that names it. The comment then posts `Ready for review: {publish.pullRequest}` and `{summarize.text}`; the Publish preset returns the address of its pull request in `pullRequest`. Such steps work however the run started: from a rule here, by hand, or from a CodeAlta automation with an `issue@labeled:<label>` trigger that calls `alta factory start --issue <number>`. See [Building Blocks](../README.md#building-blocks).

## Safeguards & Interaction with Questions

- **Paused while `questionTag` is present.** The poller skips the source until the question is settled and the tag is removed.
- **Remove the trigger tag in `onStart`.** Removing it via `onStart.removeTags` prevents a cancelled run from restarting on the next poll. Comment on a posted plan and reapply `factory-plan` to start another round.
- **Use distinct question and trigger tags.** A rule with a validation error (such as its tag being the `questionTag`, a missing workflow, an unknown `kind` or an invalid cron) does not fire until it is fixed; the other rules of the project keep firing. An error of the file itself (invalid JSON, a `version` other than 1, an invalid `poll`) pauses every rule of the project.

> [!TIP]
> Recommended two-stage feature pattern:
> 1. Apply `factory-plan` → `feature-plan` removes `factory-plan`, adds `planning`, posts the plan with marker `factory:plan`, and swaps to `plan-ready` on completion.
> 2. If requirements are ambiguous, Factory sets `needs-info`; once answered (in the Factory canvas, or on the issue: remove the label or comment `/factory continue`), the same run continues.
> 3. Want revisions? Comment feedback on the issue and re-apply `factory-plan` — the next run reads the latest `factory:plan` comment and updates it.
> 4. Ready to build? Apply `factory-implement` → `issue-to-merge` reads the latest `factory:plan` plus all settled `factory:question` answers and implements it.

## Managing Triggers in the Canvas & CLI

- **Canvas:** Click **Triggers** in the **Factory** canvas to edit `questionTag` and rules (`id`, `kind`, `workflow`, `tag` / `cron`, `onStart`/`onFinish` tags, `enabled`) with live validation. Advanced fields (`interval`, `task`, `targetBranch`, `onFinish.commentMarker`, `poll`) are edited directly in `.alta/factory/triggers.json`; saving a rule in the panel keeps them. A schedule with an `interval` keeps it until a cron is entered. On connect, the plugin automatically registers all CodeAlta projects that contain `.alta/factory/triggers.json`.
- **CLI:** Run `alta factory triggers` (optionally with `--project <id|slug|path>`) to inspect every configured rule, its `enabled` state, `lastTriggeredAt`, `lastRunId`, and the `errors` that keep it from firing; the top-level `errors` are faults of the file, which pause every rule.
