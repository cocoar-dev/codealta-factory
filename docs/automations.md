# Automations

The Factory starts workflows by itself through the automations of CodeAlta: when an issue or a pull request gets a label, on a schedule, or [as a worker for ready issues](#trial-a-ready-issue-without-an-ai-model-for-the-worker). For label events and schedules the plugin brings the script `factory/start`, which an automation runs without a model: it starts the workflow for the issue or pull request of the event, or with a task on a schedule, as `alta factory start` would.

## Making an automation

In the canvas, select no block: the settings of the workflow have a group **Automations**. It lists the automations that start this workflow, each with its trigger and whether it is on, and **New automation…** makes one:

![The automation form for issue-to-merge with Issue label selected, the worker switch and the option to keep a label automation in the repository](img/factory-editor-automations-dark.webp)

| When | Asks for | Trigger of the automation |
| --- | --- | --- |
| **Issue label** | The label, such as `factory` | `issue@labeled:<label>` |
| **Issue label** → **Take ready issues as a worker** | The label of the [ready GitHub issues](#trial-a-ready-issue-without-an-ai-model-for-the-worker) | `issue@ready:<label>` |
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

The canvas finds an automation of a workflow by its script, `factory/start` or [`factory/worker`](#trial-a-ready-issue-without-an-ai-model-for-the-worker), and by its name, `Factory: <workflow> …` with the workflow written as in its arguments (`shared/<name>` for a shared one), or `Factory: <workflow>, <workflow> …` with [routes](#what-the-script-does), since CodeAlta does not show the arguments of a script; keep that start when you rename one.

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

### Trial: a ready issue without an AI model for the worker

The Factory plugin offers the provider type **Factory worker (no AI)**. It keeps the CodeAlta session required by `issue@ready`, but makes no model request. Use it **only for the automation**, not as the default provider or for agent blocks. The agents of the workflow still use their own models.

> [!WARNING]
> **Known issue: restarting CodeAlta 5.3 while a worker holds an issue can exceed `max_runs`.** CodeAlta marks the automation run `interrupted` and stops counting its place. The Factory workflow can keep running and the issue can remain claimed, but the original worker can no longer report completion. CodeAlta may take another issue on the same machine.
>
> Before a planned restart, pause the automation and let active work finish. After an interruption, [check the runs and the claim](#recovering-a-worker) before cleanup. Restarting only the Factory service does not cause this issue.

By default, CodeAlta labels worker sessions with the automation's name. To [group several automations' sessions together in the Explorer](workflow-reference.md#agents), set **More options > Label of its runs** to `Factory Workers` on each automation.

In CodeAlta Desktop with issue workers (tested against 5.3), add a provider of type `factory-worker` in **Settings > Providers**, or put this in your user configuration:

```toml
[providers.factory-worker]
type = "factory-worker"
model = "worker"
```

In the canvas, open **Automations > New automation… > Issue label**, enter the label and turn on **Take ready issues as a worker**. This creates a disabled automation on this computer using `factory-worker:worker`. In CodeAlta's **Automations** tab set **Runs at once on a machine** for this computer before enabling it. Don't use a second label automation on the same label.

CodeAlta claims the issue and sets the working labels **before** starting the session. The provider reads the JSON arguments from CodeAlta 5.3's prompt for `factory/worker`, not arbitrary JavaScript. The script checks the automation and issue and calls `factory/start` once. The session waits in the background with the plugin's script-only `factory_wait` tool. It reads the run when the wait starts, on notifications for that run and when the Factory service reconnects. After five minutes without a notification it checks again in case a message was lost.

The worker session calls `automation work complete` for success and `fail` for a failed or stopped outcome or a confirmed cancellation. CodeAlta then updates the labels and releases the claim and the place. If the prompt format changes or the wait tool isn't available, check the worker session before retrying.

**Cancel and Restart.** The status `cancelled` means no new blocks will start. Read `cancellation` in `alta factory show <run-id>` to tell what happened to the work already started:

- `pending`: the worker keeps its place while Factory waits for the work to end.
- `confirmed`: the commands ended and no call is still open. The worker reports failure, not success. The note on the cancellation has no effect on this decision.
- `restarted`: the worker keeps the claim and follows `restartedBy`. The new run must name the old one in `restartOf` and match its project, workflow and source.
- `uncertain` or missing: check both runs manually. A timeout, an interrupted handover or an agent call without a result is not proof of termination. Factory stops watching agent sessions; it does not abort their turns.

**Offline regression test.** Run `dotnet test service/Factory.Plugin.Tests --filter FullyQualifiedName~WorkerTrialTests`. The test adds a controlled command to temporary copies of the trial workflow and sets **Human decision** to **Skip**. It runs the provider, both scripts in Code Mode, the plugin and the service. It simulates two automation slots and the issue tracker, with no network calls to GitHub or manual approvals. It checks success, failure, a stopped outcome, withdrawal, slot reuse, cancellation and restart. It also restarts the Factory service during a command and tests a cancellation confirmed while the worker is disconnected.

**Live test.** Use a disposable GitHub repository with no other automation acting on its issues. The trial changes real labels and claim refs. Copy the [test workflow](../.alta/factory/workflows/worker-trial/workflow.json) to the same path in the registered project on each computer. Check `alta script check factory/worker` and `alta factory check worker-trial`. Instead of using the canvas, you can create the automation locally on each computer:

```text
alta automation create --name "Factory: worker-trial on ready issues" --project <project> \
  --trigger issue@ready:factory-trial --script factory/worker --model factory-worker:worker \
  --script-args '{"workflow":"worker-trial"}' --disabled
```

- For an existing trial, change both the script from `factory-worker` to `factory/worker` and the model to `factory-worker:worker` instead of adding a second automation. The script accepts `workflow` or `routes` as above. For comparison, it also runs with a regular model.
- In CodeAlta Automations, use **one** ready trigger, leave **Run without a model** off, and choose a session allowed to start other sessions. Factory refuses a session whose automation tool guard cannot be passed on. Use only a trusted test project. Do not combine this with the project's one-run-at-a-time queue.
- Start with one place on one computer. Enable the automation and label two open, unassigned issues of a trusted author. Leave the first at **decision** for at least one minute. Check that the session can end its turn without releasing the issue and that the second issue is untouched. Remove its label before choosing **pass**: it should not start. Add it again and choose **fail** or **stop**. Expect `agent-done` for pass, `agent-failed` for both other choices.
- Repeat on two computers with different instance IDs, limits of one and two, and four issues. Expect three distinct active runs and one untouched issue. Record the issue, automation and Factory run IDs, model turns and cost of the extra session, time to release the slot, duplicate completion attempts and manual interventions. The trial workflow itself starts no agents and changes no code.

#### Recovering a worker

Compare `alta automation runs <automation-id>` with `alta factory show <factory-run-id>` and the issue. The automation run ID and the Factory run ID are different. Do not start a second workflow or free an active claim.

- **Factory service restarted:** the original worker rechecks its run on reconnect, including any completion it missed. A blocked run keeps its place. A command interrupted by a crash may still be running outside Factory. Check the process and its effects before using **Retry** on the block. The worker follows **Continue** to its linked successor.
- **CodeAlta restarted:** check whether the Factory workflow is still active. Stop all workers before manually clearing an abandoned claim. See **Take ready issues** in CodeAlta's Automations guide.
- **Missing start or completion response:** the worker does not resend either command. Check the automation, Factory and the claim first. If CodeAlta explicitly says the ownership check failed and nothing changed, the worker keeps its place. Once the outcome and ownership are clear, the user can repeat the same `alta automation work complete <automation-run-id>` or `fail` command. An unconfirmed write can leave a claim even when the automation says `failed`; do not repeat it or touch another worker's claim.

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

The Factory admits one active run for each project, source and key. A run holds its key while it runs or is blocked, also while it waits for an answer or a decision; finishing or cancelling it frees the key. When a cancelled run with format-4 subflows cannot say whether the work of an agent has ended, the key stays held until a person [reviews the stop](operations.md#reviewing-uncertain-work).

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
- **One run at a time in the project:** `{"oneRunAtATime": true}` in `.alta/factory/settings.json` of the project (**One run at a time in this project** in the settings of any workflow, under Runs). A run that starts while another one of the project is on its way, also one that waits for a decision or an answer, **waits in line** (`queued`) and starts once that one has ended; one whose stop is [unconfirmed](operations.md#reviewing-uncertain-work) still holds the line. Cancelling a run in line removes it. A run whose start fails when its turn comes ends as failed, with the reason, and the next one moves up. The line lasts across a restart of the service.

With one run at a time, a lock adds nothing. It is the coarser of the two: a run that waits for your decision holds up every other run of the project.

