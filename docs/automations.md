# Automations

The Factory starts workflows by itself through the automations of CodeAlta: when an issue or a pull request gets a label, or on a schedule. The plugin brings the script `factory/start`, which an automation runs without a model: it starts the workflow for the issue or pull request of the event, or with a task on a schedule, as `alta factory start` would.

## Making an automation

In the canvas, select no block: the settings of the workflow have a group **Automations**. It lists the automations that start this workflow, each with its trigger and whether it is on, and **New automation…** makes one:

![The settings of the workflow issue-to-merge with the form of a new automation: Issue label, PR label or Schedule, the label, and whether it is kept in the repository](img/factory-editor-automations-dark.webp)

| When | Asks for | Trigger of the automation |
| --- | --- | --- |
| **Issue label** | The label, such as `factory` | `issue@labeled:<label>` |
| **PR label** | The label | `pull_request@labeled:<label>` |
| **Schedule** | A cron expression, such as `0 9 * * 1-5`, and the task of the run | `cron` |

**Keep it in the repository** writes the automation to `.alta/config.toml` of the project, for everyone who works in it; otherwise it is kept on this computer only. An automation is always made **off**: switch it on in the **Automations** tab of CodeAlta, where it can also be changed, run by hand and followed.

The same from a session of the project:

```text
alta automation create --name "Factory: issue-to-merge on the label factory-implement" --project my-app \
  --trigger issue@labeled:factory-implement --script factory/start --script-args '{"workflow":"issue-to-merge"}' \
  --script-mode direct --disabled
alta automation create --name "Factory: shared/dependency-check on a schedule" --project my-app \
  --trigger 'type = "cron", expression = "0 3 * * 1-5"' --script factory/start \
  --script-args '{"workflow":"shared/dependency-check","task":"Check pending security updates and sum them up."}' \
  --script-mode direct --disabled
```

The canvas finds an automation of a workflow by its script, `factory/start`, and by its name, `Factory: <workflow> …` with the workflow written as in its arguments (`shared/<name>` for a shared one), or `Factory: <workflow>, <workflow> …` with [routes](#what-the-script-does), since CodeAlta does not show the arguments of a script; keep that start when you rename one.

### What the script does

`factory/start` takes `workflow` (its name, or `shared/<name>`) and either the `event` of the automation or a `task`:

- for an issue or pull request event, it starts the workflow on that issue or pull request (`--issue` or `--pr`);
- on a schedule, it starts the workflow with the `task` as its text.

With `routes` instead of `workflow`, the labels of the issue or pull request choose the workflow: one label starts the work, another says which workflow does it.

```text
alta automation create --name "Factory: bugfix, feature on the label factory-implement" --project my-app \
  --trigger issue@labeled:factory-implement --script factory/start \
  --script-args '{"routes":{"bug":"bugfix","enhancement":"feature"}}' --script-mode direct --disabled
```

- An issue with `factory-implement` and `bug` starts `bugfix`; with `enhancement`, `feature`. Matching ignores case.
- With none of the labels of the routes, or with several, it starts no workflow, and the run of the automation fails with the reason, so that CodeAlta tells you. A `workflow` beside the routes is started when none fits.
- Name it with every workflow of its routes, `Factory: bugfix, feature …`: the canvas lists it under each of them.
- The labels themselves are set by a person or by another workflow, such as one that an automation on `issue@opened` starts to classify new issues with a `labels` block per port.

`inputs`, such as `{"workflow":"release","task":"Weekly release","inputs":{"environment":"staging"}}`, gives the [inputs](workflow-reference.md#inputs) of the workflow, as `--input` does (the script passes them as `--inputs '{…}'`). `repos`, such as `{"repos":{"service":"/src/service"}}`, gives the folders of its [further repositories](workflow-reference.md#repositories), as `--repo` does (passed as `--repos '{…}'`).

The run shows **alta command** as its origin in the Runs view. Its result names the run, and the run of the automation fails with the reason when the Factory refuses to start one, such as when another run holds the [concurrency key](#concurrency-keys).

### When a label starts a run

CodeAlta looks at the issues and pull requests of the repository and starts an automation when it sees a label present after it was absent; matching ignores case. To start the workflow again on the same issue, remove the label, wait until CodeAlta has seen it gone, and put it on again. Let one computer run label automations of a repository. The page **Automations** of the user guide of CodeAlta has the details.

### Schedules

A schedule is a cron expression of five fields:

```text
┌───────────── minute (0–59)
│ ┌─────────── hour (0–23)
│ │ ┌───────── day of month (1–31)
│ │ │ ┌─────── month (1–12)
│ │ │ │ ┌───── day of week (0–6, Sunday = 0)
* * * * *
```

What was due while CodeAlta was closed is skipped, unless the automation is set to catch up in its tab.

## Labels and comments as steps

A workflow marks its issue or pull request with steps of its own: a `labels` block at its start and at its end, and a `comment` block that posts what it found, with a `marker` so that a later run finds it. They work however the run started: from an automation, from the canvas, or by hand.

The samples do it so:

- `issue-triage` posts the summary, the acceptance criteria and notes for the implementation as a comment (marker `triage`) and adds the label `triaged`.
- `feature-plan` posts its plan (marker `plan`); a later `feature-plan` revises it from the newer comments, and `issue-to-merge` follows the latest one.
- `issue-to-merge` ends with a `summarize` block on the tier `quick` and a comment that tells the people on the issue what was done, in a few sentences rather than the whole report.

A comment block posts what it is given: to have a text written for people, put a block of the **Summarize** preset before it, and post `{summarize.text}`.

> [!TIP]
> A pattern in two stages:
> 1. The label `factory-plan` starts `feature-plan`: it posts the plan with the marker `factory:plan`.
> 2. When the issue is unclear, the agent asks, and the issue gets `needs-info`; once it is answered (in the canvas, or on the issue: remove the label or comment `/factory continue`), the same run goes on.
> 3. To revise the plan, comment on the issue and put `factory-plan` on again: the next run reads the latest plan and the newer comments.
> 4. The label `factory-implement` starts `issue-to-merge`, which reads the latest plan and every answered question, and carries it out.

The label of questions (`questionTag`) is a setting of the workflow, **Label for questions** in the canvas; use one that no automation starts on.

## Concurrency keys

The Factory admits one active run for each project, source and key. A run holds its key while it runs or is blocked, also while it waits for an answer or a decision; finishing or cancelling it frees the key.

- Issues, pull requests and work items use the key `default`, unless the workflow sets `concurrencyKey` (**Concurrency key** in its settings). A start by hand can give another one, in the dialog or with `--concurrency-key`.
- Give workflows that write to the same source the same key. Different keys, such as `analysis:opus` and `analysis:fable`, let separate analyses run at the same time. Keys are case-sensitive; spaces around them are dropped.
- Runs of text, such as those of a schedule, overlap unless the workflow sets a key, which then groups the runs of the project that have no source.
- With the key `default`, starting the same workflow again returns the run that is active. With a key the workflow sets, the same workflow, task, target branch, space, language, inputs and folders of repositories return the active run. Any other start on a key that is held is refused with the run that holds it.

To compare models on one pull request, give each workflow its model profile and a key of its own:

```text
alta factory start --workflow review-opus --pr 42 --concurrency-key analysis:opus
alta factory start --workflow review-fable --pr 42 --concurrency-key analysis:fable
```

## One run at a time, and locks

A concurrency key keeps runs of one source apart. Two more settings keep runs of a project apart where they would get in each other's way, as tests on a fixed port do:

- **A lock on blocks:** `"lock": "tests"` on a command, Quality gates, script, `git`, `gh`, merge or agent block (**Lock** in its inspector). Blocks of the project with the same lock run one after the other, also in different runs; one waits for it with a note, and the rest of its run goes on. For a subflow, put the lock on its blocks.
- **One run at a time in the project:** `{"oneRunAtATime": true}` in `.alta/factory/settings.json` of the project (**One run at a time in this project** in the settings of any workflow, under Runs). A run that starts while another one of the project is on its way, also one that waits for a decision or an answer, **waits in line** (`queued`) and starts once that one has ended; cancelling a run in line removes it. A run whose start fails when its turn comes ends as failed, with the reason, and the next one moves up. The line lasts across a restart of the service.

With one run at a time, a lock adds nothing. It is the coarser of the two: a run that waits for your decision holds up every other run of the project.

