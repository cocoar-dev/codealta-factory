# Operations

Installing is in [INSTALL.md](../INSTALL.md). This page covers what comes after: the settings page, the service, the life of a run, the CLI, restarts, tests and troubleshooting.

## The settings page

**Settings › Extensions › Factory** in CodeAlta, or **Factory settings…** in the **⋯** menu beside the workflow in the Editor of the canvas, is the page for the whole plugin, every project included:

- **Service:** whether it runs, its version against the plugin's, since when, what it is doing and where its data is; **Restart**, **Stop** and **Start**, **Open log** and **Open folder**. If the service is older than the plugin, **Restart** starts the installed service. If the plugin still shows the old version after an update, restart CodeAlta. **Stop** holds until **Start**: the plugin does not start the service again by itself meanwhile.
- **Updates:** opening the canvas or Factory settings checks NuGet for a stable Factory release at most once per 24 hours per profile. Factory only offers a newer version after verifying its GitHub format manifest. No project data is sent. A small download arrow with a dot beside **Factory** opens these settings when a newer version is available. Nothing installs automatically. **Check for updates** bypasses the daily cache; offline, the last known result stays available. Development builds skip automatic checks and cannot update themselves. See [Updating](../INSTALL.md#updating).
- **Samples:** install presets, workflows and the automation, shared or into a project (see [Samples](samples.md#installing)).
- **Runs of every project:** how many each project has, how many need you, the oldest; **Open canvas** per project; **Clean up…** for all of them.
- **Model profiles:** the [model profiles](workflow-reference.md#model-profiles) of this computer.
- **Skill for agents:** whether the skill `codealta-factory` is there.

![The Factory page of the settings of CodeAlta: the service with its version, address and data, Restart, Stop, Open log and Open folder, and the samples to install](img/factory-settings-dark.webp)

`/factory-status` in a session says whether the plugin is connected to the service.

The plugin and the service are installed together, but a service started before an install, a plugin CodeAlta did not reload, or an install on Windows that could not replace the files of a running service leaves them at two versions, and a call only one of them knows fails. When the version the service says differs from the plugin's, the canvas shows a notice with both, and `/factory-status` and the errors of `alta factory` say it too. **Restart** on the settings page starts the installed service; when the versions still differ, install the Factory again.

## The service

The Factory runs one service per computer, on `127.0.0.1:5187`. When the plugin loads and finds none running (`service.json` is missing, or the process it names is gone), it starts it as a process of its own, detached, so that it goes on through plugin reloads and when CodeAlta closes. While CodeAlta is closed, commands, checks and scripts go on; agents, questions, and the steps that read or write issues and pull requests wait until CodeAlta connects again.

A run belongs to the CodeAlta that started it: its agents work in sessions there. The developer instance (`alta --dev`) shares the profile of the normal one and keeps sessions of its own, so it is a CodeAlta of its own for the service: each of the two gets the agents of its own runs, whichever is open beside it. When two CodeAlta are the same one for the service, the one that connected last gets the agents, and the other takes them on when it closes. A block that needs the CodeAlta of its run while that one is not connected says that it waits for it, in the canvas and in `alta factory show`.

It starts the first of:

1. `FACTORY_SERVICE_COMMAND`, when set (run with `/bin/sh -c`, or `cmd.exe /c`);
2. `dotnet ~/.alta/factory/bin/Factory.Service.dll`, what `codealta-factory install` puts there;
3. the executable `~/.alta/factory/bin/Factory.Service` (`.exe` on Windows);
4. `dotnet run --project service/Factory.Service/Factory.Service.csproj`, when the plugin is loaded from a checkout.

`service.lock` keeps two CodeAlta from starting it at once, and the plugin waits 15 seconds between two attempts. On macOS and Linux its output goes to `service.log`; on Windows it has no log file yet: to see why it does not start, run `dotnet %USERPROFILE%\.alta\factory\bin\Factory.Service.dll` in a PowerShell terminal.

To run it yourself while developing, turn the start off and run it from the checkout:

```sh
export FACTORY_AUTOSTART=0
dotnet run --project service/Factory.Service
```

### Files

Under `~/.alta/factory/` (`FACTORY_HOME`):

| Path | Contents |
| --- | --- |
| `bin/` | The published service. |
| `factory.db` | The runs, their blocks, outputs, recorded calls and events, the facts of runs that were cleaned up, and the model profiles (SQLite). It is upgraded when the service starts. |
| `backups/` | Readable only by your user. `database/`: a copy of `factory.db` as it was before the service upgraded its schema, the three newest (see [Going back to the version before](../INSTALL.md#going-back-to-the-version-before)); a start whose copy cannot be written fails, and the database stays as it was. `migrations/`: the workflow files before a [migration](#workflow-compatibility-and-migration). |
| `service.json` | The address of the service, a random bearer token, a second secret with which the service proves who it is, and its process id, readable only by your user (mode `0600`, or on Windows an access list of the user alone), written in one piece. Before CodeAlta sends the token, the service answers a challenge at `/hello` with that secret, so a process that took its port gets nothing; requests without the token, or with the `Origin` header of a browser, are refused. **Stop**, **Restart** and `codealta-factory install` end the service with its token; a process id alone is ended only when it is the Factory service. |
| `service.lock` | Held while the service is being started. |
| `service.log` | The output of the service, on macOS and Linux. |
| `workflows/<name>/` | Shared workflows (`shared/<name>`), with `modules.d.ts` and `tsconfig.json` for their scripts. |
| `agents/<name>.md` | Shared [agent presets](workflow-reference.md#agent-presets). |

### Environment variables

| Variable | Default | For | Meaning |
| --- | --- | --- | --- |
| `FACTORY_HOME` | `~/.alta/factory` | service, plugin, `codealta-factory install` | The folder of the service and its data. |
| `FACTORY_PORT` | `5187` | service | The port on `127.0.0.1` (`0`: one the system chooses). |
| `FACTORY_AUTOSTART` | on | plugin | `0`: the plugin does not start the service. |
| `FACTORY_SERVICE_COMMAND` | — | plugin | The command that starts the service. |
| `Factory__QuestionPoll` | `00:03:00` | service | How often the service looks for answers on GitHub. |
| `Factory__KeepFacts` | `365` | service | Days the [facts of a run](#what-a-run-leaves-behind) stay after a clean-up removed it (`0`: for good). |
| `ALTA_PLUGINS` | `~/.alta/plugins` | `codealta-factory install` | The folder of the plugins of CodeAlta. |
| `CodeAltaHome` | the `codealta` tool | `Factory.Plugin.Tests` | Another CodeAlta to test the plugin against. |

## The life of a run

```mermaid
stateDiagram-v2
  [*] --> running
  running --> blocked: a block failed or a loop reached its limit
  blocked --> running: Retry
  running --> finished
  running --> finished: Continue (ends as continued)
  blocked --> finished: Continue (ends as continued)
  running --> cancelled: Cancel
  blocked --> cancelled: Cancel
  finished --> [*]: after keepRuns days, or Clean up
  cancelled --> [*]: after keepRuns days, or Clean up
```

- **Starting:** the Factory fetches the target branch of the run, and of each [further repository](workflow-reference.md#repositories) of its workflow, from `origin`, and pins their commits. A start whose repository cannot be pinned is refused with its name, and nothing is made in any repository.
- **Running:** a run waits in `running` while an agent asks or a decision waits; the Runs view counts it under **Need you**.
- **Pausing:** **Pause** in the head of a run on its way, or `alta factory pause <run-id> [--note "…"]`, lets nothing new of it begin. What works finishes, and its result moves the run on as always; the blocks that come next wait (`paused`), each branch for itself, and a join once all its branches have come; `waiting` in the output of the run names them among the blocks it stands at. While a block still works or asks, the pause is requested (`pause.state: requested` in `alta factory show`, with the blocks it waits for in `pause.waitsFor`), which lasts as long as that agent works; then it holds (`paused`), a notification says so once, and the Runs view counts the run under **Need you**. The run stays `running` or `blocked`, and keeps its place in the line of a project with one run at a time: the runs behind it wait. A retry, an answer or a decision is still taken: what it lets work, works, and what comes after waits. The pause ends with **Let it run** or `alta factory resume <run-id>`, which begins the blocks that wait, their time only then; with [continuing](#continuing-a-run) the run, whose new run goes on at them and takes its place in the line; with **Cancel**; or when the last block that works leads to the end of the workflow, which ends the run (before an end block it waits). Anyone pauses a run. The session of an agent does not let a run go on that a person paused, neither with `resume` nor by continuing it; a person who pauses a run an agent paused makes the pause theirs.
- **When it finishes,** its worktree goes at once, unless the workflow keeps it (`keepWorktree`) or the worktree has changes not committed. Its branch goes with it once the target branch on `origin` has its work, merged in any way, a squash merge too: merging the branch there would change nothing. A `factory/<run-id>` branch, which the Factory makes for a run whose first block that needs the worktree is no agent, also goes when it has no commit of its own. A branch with more work stays. The worktree of each further repository goes the same way, each on its own: one that git keeps stays, the others go, and the run stays in the list until it can go too. The sessions of its agents are archived with their history, unless the workflow keeps them (`keepSessions`); **Open session** in the run brings one back to read it.
- **When it fails or is cancelled,** it keeps its worktrees, those of its further repositories too, and its sessions, to retry and to see what happened; **Retry** goes on in the worktrees that are there. **Cancel** (`alta factory cancel <run-id>`) stops its commands and starts nothing more. It stops watching agent sessions, not the agents themselves. For a ready issue, [the worker waits for confirmation](automations.md#trial-a-ready-issue-without-an-ai-model-for-the-worker) before releasing the claim.

  ![The dialog that cancels a run: the run, what stops and what stays, and a field for why, which is kept with the run](img/factory-cancel-dialog-dark.webp)
- **After `keepRuns` days** (30 unless the workflow says otherwise, `0` for good), a finished or cancelled run goes, with its worktree and its branch as above. The service checks when it starts and then every hour, with what the workflow file says now. A run with a worktree that has changes not committed stays.
- **By hand:** **Clean up…** in the Runs view (for the project) or on the settings page (for every project) removes the finished and cancelled runs that ended more than a number of days ago, by the same rules. In a run, **Remove worktree** (`alta factory cleanup <run-id>`) removes its worktrees, its own and those of its further repositories, each only when clean and with `git worktree remove` without `--force`; when git keeps one, the others still go, and the message names the repository that kept its worktree and why. The clean-up says the same for each run it kept. **Delete run** removes the run and its history.

  ![The Clean up dialog: the number of days after which finished and cancelled runs are removed, and how many runs that is](img/factory-clean-up-dark.webp)

Renaming or deleting a workflow does not touch its runs: each keeps the definition it started with.

### Continuing a run

A run keeps the workflow it started with. **Continue…** in the head of a run that ended, **Manipulate…** in the head of one that stands, or `alta factory continue` goes on with the work as a new run, **in the worktree of the run**, **at the blocks where the run stood**, with what its blocks gave, and the run ends with the outcome `continued`. Nothing has to be committed first.

For a run with genuine format-4 subflow invocations, **Continue…** takes over the worktree but begins at the start; it does not carry tokens, results or return counters across invocation boundaries. Its preview accounts for effects in child attempts without disclosing their private data. Saved flattened runs still continue with their own dotted graph without reloading or expanding it; switching to a new workflow uses the normal format checks.

The new run goes on **with the version of the workflow the run has**, whatever its file says now, and also when the file no longer loads. When a run shows that the workflow itself has to change, change it, then **migrate**: **Migrate to it** in the row *Workflow* of the preview, or `--migrate`, takes the workflow as it is now instead. The notice of a run whose workflow has a newer version leads there with **Manipulate…**.

- **When:** while no block of the run works or asks: it stands at its wait blocks, stopped at a failed block, paused, finished or was cancelled, and its worktree is still there; [pause](#the-life-of-a-run) one whose block works. A run without a worktree of its own has nothing to hand over; start that one again. In a project with one run at a time, the new run takes the place of a run on its way, and the runs that wait in line behind it go on waiting.
- **With which workflow:** without migrating, the version of the run. Migrating, the workflow of the run as it is now, or another of the project (`--workflow <name>`, only with `--migrate`), that works in a worktree (`worktree: true`, **Each run works in a git worktree of its own** in its settings): a workflow without would run its commands, checks and agents in the folder of the project, not in the worktree that is handed over. And one that names only further repositories the run worked in: where a repository lies is given when a run starts, so one the run did not have has no folder. Migrating, the preview names either, and a workflow that does not load, as a fault, and continuing is refused; without migrating it names them as why migrating would not do now (`migrateFaults`), and they keep nothing from going on.
- **Who:** some steps of continuing are a person's, and so is a step past a limit at any run, one in the canvas or with `alta` in a terminal, as at a wait block; anyone else, the session of an agent included, is refused them.
  - **What only a person does:**
    - go on where the run waits for a person, also when it stopped at a failed block of another branch meanwhile, and at a wait block a pause holds;
    - continue a run a person paused, also once it was cancelled by anyone else: only the cancel of a person ends the pause of a person;
    - pass a wait block on the way to the entries, unless that block has `agentDecides`: passing it decides there;
    - leave a block by another port than its result took, or by a port without a result (`--from <block>.<port>` on a block that has none): that makes the block's decision for it, whether the block is named with the port or the way to an entry after it goes so (`rerouted` in `passed`);
    - follow a result a later round of its block did not confirm: that is no decision to follow, since the run stood there;
    - reset a counter (`--reset`);
    - agree to skip a gate (`--allow-skipped-gates`);
    - go on at a block whose open round a limit stopped, where the run stood or named as an entry: the token before the block crosses nothing and counts nothing, and format 2 counts the rounds of the new run anew, so the block would go round once more;
    - retry a block a limit stopped, of a connection or the round limit of format 2 (**Retry**, `alta factory retry`), also in a run that was not continued: a retry would lift the limit one round at a time. A block that failed while it ran, or was interrupted, the session of an agent retries, also where the block has a round its limit stopped beside it.

    The session of an agent continues a run only on the ways the results took. A block the way passes that has no result at all, as one new in the workflow, decides nothing, so that way stays open to it; a gate among such blocks is skipped as below.
  - **Who counts as a person** is who the caller says it is, here as at a wait block and at a counter. The canvas says the canvas. `alta factory` says the session of an agent when CodeAlta names the session that calls it, and a terminal when it names none, so an automation that runs `alta` without a session counts as a person: CodeAlta tells the Factory no more of who calls it. A caller that says nothing is taken for the session of an agent.
  - **The boundary** is the token in [`service.json`](#files), which only your user can read: the service checks the connection by it, not who acts on it.
  - **What these rules are:** a guard that keeps the session of an agent from taking a shortcut. They are no boundary against a session that sets out to get past them, which can also begin a run afresh or change the workflow.
  - **For someone who sets up agents:** an agent with a shell on this computer as your user is inside that boundary. It can read the token, and a call of `alta` that CodeAlta does not tie to its session is a person's. Where an agent must not do what a person does, give it no such shell.
- **Where:** where the run stood, as below, in the preview of the canvas as with `alta factory continue`. **Go on at** in the preview, and the token dragged with **Move token** on its graph, name other places, as `--from` does, once each: before a block (`--from lead`) or behind it, by one of its ports (`--from owner.rework`, below); **Continue from here…** at a block of the graph of the run names that one. **Count anew** at the counter of a connection is `--reset` where a new run takes over; chosen alone in the view *Manipulate* of a run that stands, without migrating, it is `alta factory returns reset` in the run itself, **The block it is now** under the results it leaves is `--map`, and **From the start, carry nothing** is `--fresh`.
- **First a preview** (`--dry-run`, and in the canvas on the graph of the run, with what it says beside it: see [The canvas](canvas.md)), which changes nothing:
  - the **checkpoint** that would be kept, with what it leaves out;
  - **whether it migrates** (`migrate`), and when it does, **where the workflow comes from**: the folder of the project, as it is on the disk now, committed or not. That holds for `workflow.json`, its subflows, presets and scripts;
  - **how the workflow changed** since the run started (`changes`), whether it migrates or not, so that migrating can be offered: the blocks added and removed, by `id`; those of a subflow as `<flow block>.<id>`; for a block that changed, the fields that differ, as `workflow.json` names them (`prompt`, `command`, `model`, `reads`, `ports`, `checks`, `timeout` …), with `file` for the content of the script file of a script block and `use` for the preset of an agent block, when it is another or has changed (what the preset gives the block, such as its prompt, is named by that field too); the connections added and removed, as `from.port -> to` with their `maxReturns` when they have one (one out of a subflow from the block in it that leads to its exit, as the run follows it); and the settings of the workflow that differ, by name (`version`, `maxReturns`, `inputs` …). It compares what the two versions say: a setting written anew with the value it has without it counts as changed. Where the canvas draws a block or a connection, its `label`, `description` and `appearance`, the name of the workflow and the order of its blocks and connections are no change. `null` when the workflow cannot be loaded. The notice in the canvas, and `workflowChanged` of `alta factory show`, say that the workflow of a run that is running or blocked changed exactly when this names a change, or when the workflow no longer loads (then `changes` is `null`);
  - **where the new run goes on** (`entries`): the blocks at which the run stood, the latest round of each block that did not end as done (one that waits, failed, reached its limit, was held by a pause or was cancelled while it worked), several when branches stood side by side; `--from <block>`, once per block, names others. The new run begins at the start of the workflow and walks its token forward to them, and no block works on the way. The walk follows what happened: a block with a result goes on by the port of that result (so a branch beside the token that delivered hands its token on to the join), and only a block without one goes the way to an entry not reached yet. When an entry stays unreached so, the walk is taken again, and a block with a result goes such a way too; the preview lists every block passed with its port (`passed`), and `rerouted` marks one passed by another port than its result took. A block that cannot be passed, such as a branch beside the token that has no result, gets a token of its own (`beside`) and runs. Faults: an entry the walk does not reach, as one behind another entry, one only a way back leads to, or one the walk misses because it takes one way at each block and tries no other (name the entries one at a time then); one the workflow no longer has; and a block that would hold more than one token, as continuing does not choose which goes on where (begin at the start, or continue once the run has passed that point). The walk is kept with the new run (`walk` of `alta factory show`), with how many tokens lay on the connections into each block where the walk left one as that block began to wait (`took`);
  - **behind a block** (`crossed`): `--from <block>.<port>`, such as `--from owner.rework`, puts the token at the beginning of the connections of that port instead of before a block. The walk leaves the block by that port, also when its result took another one or it has none (as a wait block the run stood at), and stops at every block a connection of that port leads to: the engine lays a token on each of them, so a single one of several reaches you at its end, before its block. The id of a block comes first (ids of blocks in subflows have dots); otherwise the longest id that is a block, the rest its port. The preview lists each connection crossed with `back`, whether it sends work back by the rule of the limits and Insights, and for one that does its `count` with this crossing and its `limit`. A crossing that sends work back counts once, for `maxReturns` and in Insights, whichever round of the block behind it takes its token. That round, the first of its block in the new run, is told who put the token behind which block by which port, also when the token waits at a join until another branch completes it, and also in a later run that goes on with that round where it stood; what the block before gave comes with it only when its result took that port, as the work to do on a way back, and stays among the results on a way forward. `entries` then lists only the blocks named alone. Faults: a port the block does not have, one with no connection, the same block named before and behind, a block with two ports, a name that is both a block and the port of another, and a connection whose limit the crossing would pass (reset its counter, or go on at its end, which does not count). A fault about one of the places or resets asked is also said with it (`faultsAt`, by its name as asked), which the canvas shows at its point on the graph;
  - **where the new run would stand** (`tokens`): its tokens as it begins, as `tokens` of `alta factory show` says them of a run, each with the place of the request it belongs to (`place`: the entry, the exit whose crossing led to it, or where the run stood; none for one beside the way): at each entry and each block beside the way, working or waiting as that block would. A token there comes by the connection that led to the open round of its block in the run before, when the run before stood there and the new run carries the round that connection came from, as a block beside the way where branches stood side by side comes by the fork they share; else by none. One lies on a connection into a block that waits for its other branches; for a run that begins afresh, they stand at the start. With a fault, they stand as far as the walk came. The canvas draws them on the workflow the preview read (`definition`, without the texts of its scripts);
  - **what it carries** (`carried`): the latest result of every block of the run whose `id` the workflow still has, but of end blocks, with its round and port, the run that made it (`from`), `changed` when the workflow changed that block since the result was made, or gives a command, Quality gates, script, git or gh block other values of the inputs than its run had, in this continue or one before (the task reaches none of their environments), and `unconfirmed` when a later round of that block in a run before did not end as done, so that nothing confirmed the result again. A carried result keeps what its block was then, however often it is carried on: the report gives a command that changed since without the command of today, and what acted outward is what blocks of that type did then. In the new run these are results as its own, named as carried over: placeholders such as `{publish.pullRequest}`, `reads`, the summary at a wait block, the report and the merge check find them. A carried gate counts for a merge only when it was a Quality gates block of the same repository, has not changed since, is not unconfirmed and checked the same git tree. The costs, the sessions archived with the run, the counts of Insights and `maxRounds` of format 2 leave carried rounds out: they count what happens after continuing. `maxReturns` counts the ways back of each connection across the runs that continue one another, since the last that began at the start (`--fresh`, or a run that had finished) or the last reset of its port: a run continued where it stood has as many left as the run before had (`returns` of `alta factory show`: each connection that sent work back, was crossed as the run began or has its port reset, and each with a limit that is a way back as the run went, its target visited before its source, at nothing too, with its `count` and `limit`; `walk.returns` what the run began with). The preview says what the counters of the new run begin with (`returns`, as `returns` of `alta factory show` says them of a run). `--reset <block>.<port>` counts the connections of a port anew in the new run, as an event of it (`returns-reset`), and `alta factory returns reset <run-id> <block>.<port>` does so at a run that runs or stands, without continuing it; in the canvas, both are at the counter of the connection on the graph (see [The canvas](canvas.md)), the first in the preview, the second at the run. A person does either, the session of an agent is refused, as it would lift its own limit. A way back is decided by the order this run visited the blocks (those its token passed first, then those it ran). A block a limit stopped stays stopped after a reset: the answer of `returns reset` names it (`retry`, `next`), and `alta factory retry` lets it go on, as **Retry** beside the answer in the canvas does. A run continued before the counters were kept with the walk counts back through the runs it continues, up to twenty, within its project, while they are kept; otherwise it counts only its own ways back until it is continued again. A round at an entry goes on with the open round of the run before and learns why it runs, as that round did, from the round that led to it when the new run carries that round: a lead the owner sent back reads the owner's note, as far as it reads the owner, as what the owner was then (a person's decision stays one, though the block is an agent now). An entry a person moved has no such cause, and learns of none;
  - **what it passes without a result** (`skipped`): a block the token passes that has none, such as one new before the entries. It does not run, and the blocks that name it themselves (`readBy`: in their `reads` or a placeholder) find nothing of it; an agent without `reads` reads every result there is, and so none of it either. Go on at a block before it to run it;
  - **the gates it skips** (`skippedGates`): the Quality gates blocks the token passes without a result of their own that took the port it takes, as one that failed or has none, also at today's `--from <block>`. A merge would not see that they did not pass: continuing asks for a word of its own for them (`--allow-skipped-gates`), which the session of an agent cannot give. The new run keeps them (`walk.skippedGates`), its merge leaves out exactly those as long as it ran none of them itself, and its report names them;
  - **what it leaves** (`left`): the results of blocks the workflow no longer has, and those of end blocks, which the new run reaches itself, each with why, and a block the run stood at that the workflow no longer has; `stood` gives the round the run stood at for every block it names, with a result or without. The agents of the new run are told of the results as history of the run before;
  - **a block whose id changed** (`map`): the Factory knows a block by its `id`, not by what the canvas calls it, and cannot tell that `implement` is `lead` now. `left` names such a block with the blocks it can be mapped to (`targets`: those with no round in the run before, but end blocks), and `--map implement=lead` (once per block) gives its latest result, and where the run stood at it, to `lead`: placeholders, `reads`, the summary at a wait block, the report and the merge check find it under `lead`, and the run goes on at `lead` where it stood at `implement`. The result is carried with what made it and `was` (`implement`), and `changed` compares the block that made it with `lead`, the id left out: a block that only got another id is not changed. Faults: a side left empty, one id given to two blocks, a block the workflow still has, one with no result that the run did not stand at, an end block on either side, a block that has rounds of its own in the run before, two blocks mapped to one, and any mapping from the start (`--fresh`, where nothing is carried). The preview shows the mapping as it was asked (`map`), and as it took it (`mapped`, each with the round, `stood`, and `targets`: the block it goes to and the others it could go to instead), which is empty when it refuses the mapping or cannot load the workflow; one it refuses gives a confirmation that continues nothing, with the mapping or without it. A later continue carries the result on as one of `lead`;
  - **from the start** (`fresh`): `--fresh` begins at the start and carries nothing, every check and review anew, and all results of the run before are history in the prompts. It needs a task of its own (`--stdin`). That is the way for a run that had finished, which stood nowhere;
  - **the inputs** the new run starts with, each with where its value comes from: given with this continue (`--input name=value`), from the run, or the default of the workflow. An input the workflow no longer has is left out, and named;
  - **what lies between the project and the worktree**: what the project committed since the commit both have, what is changed there and not committed, and the paths changed on both sides. Agents and commands read the files of the worktree, such as prompts, skills, tools and reference files; the Factory copies nothing there. Bring over what the new run needs first, and read the preview again (**Refresh the preview** in the canvas, which keeps what you wrote). When the two have no commit in common, or git cannot read one of them, the preview says that they cannot be compared;
  - **what acts outward**: what the run did already (a push, a pull request, a merge, a comment, labels), and the blocks of the workflow that can do such things, of those the new run can still come to from where it goes on. Only blocks made for it are recognised. Agents, commands, checks and scripts can act outward too: the preview names those of the workflow (`unclear`) and those that began in the run, also one that failed or was stopped on its way (`unclearRan`), and nothing named is no all-clear.
- **Then the run itself**, with the confirmation the preview gave, the same `--from`, `--map` or `--fresh`, and what the new run is to do: without a task of its own it keeps the task of the run, unless it begins afresh. The confirmation holds for what the preview showed, and continuing is refused when any of it is another by then, so that the preview is read again:
  - whether it migrates, the workflow it goes on with (without migrating, the version of the run), and the values of its inputs;
  - the files that are kept, of every repository of the run, and what is left out. They are compared once more after the checkpoint is written, since nothing keeps an editor from the worktree meanwhile;
  - where the run stands: its state, and every round of its blocks with its result; and where the new run goes on, the ports its token passes by, and what it carries (by its content and what made it), passes and leaves;
  - the number of the checkpoint the handover names;
  - the commits of the project and of the worktree, the paths between them, and the content of the files the project has not committed, a workflow file saved and not committed included, whether it migrates or not;
  - what acts outward.

  What git ignores in the worktree, such as evidence beside the product, is in no checkpoint and not part of that. When the run acted outward already and the workflow can do so again, that asks for a word of its own (`--allow-effects`), and so do the gates the token skips (`--allow-skipped-gates`). The confirmation binds the ports reset (`--reset`), as it binds `--from`.
- **The new run** stands at its entries with the results it carries, and goes on from there as any run: when the work goes back, the blocks before run again and their new results replace the carried ones. Afresh it begins at the start, and every check and review runs anew. Each block runs in a session of its own. Its agents are told what the run before left: its task, the files changed, the checkpoint, what went outward, and the results it did not carry. Results reach a block only as far as its [`reads`](workflow-reference.md#what-an-agent-reads) names blocks of those names, carried ones as any: a reviewer that reads only the checks does not learn how the reviewer before it judged.
- **The run before** keeps its history: its results, its base commit, the worktree and branch it worked in, the checkpoint it handed over, and the run that continues it. One that had finished or was cancelled keeps how it ended; only a run on its way ends as `continued`. It no longer owns the worktree, nor those of the further repositories the new workflow names, which it hands over too; each says to which run (`handedTo` in its `repos`). **Remove worktree** and the clean-up after `keepRuns` days leave them alone, whichever run of the line is deleted first. One the new workflow no longer names stays the run's own, and goes with it.

Nothing changes in git but the reference of the checkpoint; the worktree and its branch stay where they are. Which run owns the worktree changes in one step of the database, together with the end of the one run, the beginning of the other and the results it carries. A service that ends before that step leaves the run as it stood, with a checkpoint more; one that ends after it leaves the new run, which goes on as any run does.

### Checkpoints

A checkpoint keeps the files of a run as they are at one moment: what git would commit of its worktree, edits and new files included, as a commit under `refs/factory/<run-id>/<number>` of its repository, and of each further repository of the run. It is in no branch and in no push, and nothing a person or an agent sees of the worktree changes: not `HEAD`, not the index, not a file.

- **When:** when a wait block begins to wait and the files differ from the checkpoint before; before a run is continued; and by hand, with **Keep a checkpoint** in the **Details** of a run or `alta factory checkpoint <run-id>`.
- **Complete, incomplete or failed:** `complete` means all the files git would commit, never what git ignores: a checkpoint is no copy of the evidence, caches or builds beside the product. It says what it leaves out of the rest, and is `incomplete` then:

  | Left out | Why |
  | --- | --- |
  | A new file over 50 MB | It would stay in the repository until the checkpoint goes. |
  | A new file whose name says it may hold a secret (`.env`, `*.pem`, `*.key`, `id_rsa`, `.npmrc`, `credentials*`, `secrets*` and the like) | Confidentiality comes before completeness. A file git tracks already stays in. |
  | A repository inside the worktree | Git does not look into it. |
  | The changes inside a submodule | Only its commit is kept. |
  | The content of a file under Git LFS | Its pointer is kept; the content stays in the local LFS store. |

  What git ignores is never in a checkpoint; the checkpoint names the first ignored paths, so that nobody takes them to be in it. A checkpoint that could not be written for one of the repositories is `failed` and keeps nothing.
- **Reading one:** `git diff refs/factory/<run-id>/2` in the worktree shows what changed since; `git show refs/factory/<run-id>/2:<path>` reads a file as it was.
- **How long:** as long as its run, or the run that continues it, is kept.

### What a run leaves behind

Besides the results of its blocks, a run keeps what happened to it, in the order it happened: a block that failed and why, a retry and who retried, a limit of a loop that was reached, a decision with the port and who decided, a pause with its note and who let the run go on, a cancel with its note (`detail`), or with `restart: true` and no note when the run was cancelled to start it again, the run it restarts, and a verdict on its result. A retry clears the failure of its block; the event keeps it. `alta factory show` gives them as `events`, and for each round of a block what led to it (`cause`: the block and port whose result started it) and what its agents cost (`usage`: the turns, the models that answered, tokens, the cost when the provider reports one, tool calls, and the size of what the Factory sent). It counts every turn of the session since its last count, also one the agent ended to wait for a command of its own, and one that failed. The sessions the agent started (`subSessions`), and those these started, count in the tokens, the cost, the models and the tool calls, up to the end of its last turn; the turns are those of the agent alone. Where the run stands now is `tokens`, as the graph of the canvas shows it: for each token the block it is at (`at`) and the round of that block it belongs to, the block and port whose result led it there (`from`, `port`; none after the start or at an entry of a run that continues another), and its `state`: `working`, `waiting` (for a person, or an agent for an answer), `stopped` (the block failed, reached its limit, or the run was cancelled), `paused` (the run is paused, and the round of the block has not begun: `from` and `port` say where the token left), or `held` on the connection `from.port` into a block that waits for its other branches: one with `join: all`, or any block another branch is still on its way to. A run that finished, or that another run continues, has none.

For a run in Git, `alta factory show` includes the checked tree in the output of each Quality gates round (`revision`) and the comparison with the PR head in the merge output (`verification`). See [which code passed](workflow-reference.md#blocks). The completion report summarizes the latest rounds.

When a clean-up removes a run that is past its days, its **facts** stay for a year (`Factory__KeepFacts`): how it ended, its rounds with their ports, causes, times and costs, its checks, who decided what, its events and its verdict, and the fingerprint of its workflow. They hold names, numbers and choices from fixed lists, and nothing that an agent, an issue or a person wrote: no output, no task, no note. The source of a run is kept as a hash, which tells that two runs had the same source without saying which; of its labels those that read as names; of the numbers a block reports those whose names are names. A run a person deletes (**Delete run**) goes with its facts.

### Counting the runs

`alta factory stats` counts the runs of a project per workflow, without a model, from the runs that are kept and from the facts of those that are gone. `--days` takes the runs that started in the last days; `--from` and `--to` those that started between two moments (`2026-12-11`, or `2026-12-11T08:30` in the time of this computer, or with a zone; a day alone as `--to` includes that day); `--run` one run alone; `--group` one group of them:

| Count | Says |
| --- | --- |
| `counts` | The runs and how they ended (`outcomes`), the verdicts on their results, how often work was sent back and in how many runs (`sentBack`, `runsWithRework`), why (`reasons`, as in `rework`), what a person had to do that the workflow did not plan (`unplanned`: questions, retries, cancels, restarts, round limits, failures), the median time of a run and of its waiting for a person, and tokens and cost. |
| `blocks` | Per block: the runs that reached it, its rounds, how often its first round was its last (`firstPass`), its time, its failures, and where its agents saw the fault that brought work back (`faults`). A round a pause holds has no time and is no round of its block until it begins, and one the run ended before it began (`neverBegan` in `alta factory show`) never is; the way back that sent the work there counts all the same, in `sentBack` and `rework` as at the counter of the connection. |
| `rework` | Which block and port sent work back to which block, in how many rounds and runs; [why](workflow-reference.md#why-work-comes-back), as the agent that sent it judged it (`reasons`, counted per finding: one return can have several); where the agents saw the fault (`faults`); which checks sent it back (`failedChecks`); and what the agents said the problem was (`problems`, the latest eight, each with its run and the block that said it). A subflow contributes failed checks only when the exact returned attempt links its exit directly to a failed checks round. The sentences come from the runs that are still kept, not from retained facts. |
| `checks` | Per check of a Quality gates block recorded at the root: how often it ran and failed, and how often in the first round. |
| `decisions` | Per wait block recorded at the root: the ports chosen, how many with a note, by whom, and how often the latest choice was made in a row. |
| `invocations[].checks` | Separate counts per saved subflow workflow and fingerprint, from defined checks with rounds local to each attempt. Check names, status and duration contribute to counts; output and returns do not. Older facts may not have these counts. |
| `invocations[].decisions` | The counts of `decisions`, separately per saved subflow workflow and fingerprint and its wait blocks, over all attempts. A note counts as given; its text does not stay. Older facts may not have these counts. |
| `versions` | The same counts per version of the workflow. The fingerprint of a version follows what a run does (blocks, connections, subflows, presets, scripts, the commands of checks), not where the canvas draws a block or what the workflow is called. |
| `groups` | The same counts per label of the source (`label:bug`), per kind of source (`source:issue`), and per value of an input that has `choices` (`input:environment=staging`). |

Every number is counted over the runs named beside it. With few runs, or with runs on different kinds of task, a difference between two versions says little: compare within a group (`--group label:bug`), and take a count as a place to look, not as a proof. The **Insights** view of the canvas shows the same counts (see [Insights](canvas.md#insights)).

## The CLI

From a session of a project, with the alta tool of the session, or from a terminal or a client of the MCP server of CodeAlta with `--project`:

```text
alta factory start --workflow feature-plan --stdin                          The task from standard input
alta factory start --workflow issue-to-merge --issue 12 --target-branch develop
alta factory start --workflow pr-review --pr 42                             From a pull request
alta factory start --workflow bugfix --work-item h474                       From a work item of CodeAlta
alta factory start --workflow shared/feature-plan --issue 1 --project my-app
alta factory list [--project my-app]                                        The runs, newest first
alta factory show <run-id>                                                  Where it stands, the output of every block
alta factory show <run-id> --invocation <id>                                Detail of one saved subflow attempt
alta factory answer <run-id> --block <id> --stdin                           Answer the question of a block
alta factory decide <run-id> --block approval --port merge --note "…"       Decide at a wait block
alta factory start --workflow release --input version=1.2.0 --stdin        With the inputs of the workflow
alta factory start --workflow release --repo service=/src/service --stdin   With the folder of a further repository (or a project: --repo service=my-service)
alta factory retry <run-id> --block build [--from-start]                    Run a failed root block again, from the failure or the start
alta factory retry <run-id> --invocation <id> --preview                     Review repeating a failed invocation
alta factory review-stop <run-id> [--invocation <id>] --preview             Inspect an uncertain stop
alta factory review-merge <run-id>                                          List merge attempts that need review
alta factory cancel <run-id> [--note "…"]                                   End it; the note says why, for whoever reads its record later
alta factory pause <run-id> [--note "…"]                                    Nothing new begins; what works finishes; the run keeps its place in the line
alta factory resume <run-id>                                                The blocks a pause held begin
alta factory restart <run-id>                                               Cancel it and start the workflow as it is now, same source, task, inputs and repositories
alta factory continue <run-id> --dry-run                                    What continuing would do, with the version of the run: where it goes on, what it carries, the confirmation
alta factory continue <run-id> --dry-run --migrate [--workflow <name>]      The same with the workflow as it is now, or another; --confirm takes the same --migrate
alta factory continue <run-id> --confirm <confirmation> [--stdin]           Go on where it stood, in its worktree; --stdin: a task of its own
alta factory continue <run-id> --dry-run --from lead [--from play]          Go on at other blocks; --confirm takes the same --from
alta factory continue <run-id> --dry-run --from owner.rework                Go on behind a block, on every connection of its port; --reset owner.rework counts them anew
alta factory returns reset <run-id> owner.rework                            Count the ways back of a port anew, at a run that runs or stands
alta factory continue <run-id> --dry-run --map implement=lead              A block whose id changed: its result and where the run stood go to lead; --confirm takes the same --map
alta factory continue <run-id> --dry-run --fresh                            From the start, carrying nothing; --confirm takes the same --fresh and a task
alta factory continue <run-id> --dry-run --input target=game                With another value of an input; --confirm takes the same --input
alta factory checkpoint <run-id> [--label "first playable"]                 Keep the files of the run as they are now
alta factory cleanup <run-id>                                               Remove the worktrees of a finished run
alta factory report <run-id>                                                The completion report as Markdown
alta factory stats [--workflow issue-to-merge] [--days 30] [--group label:bug]   The counts of the runs, per workflow
alta factory stats --from 2026-12-11 --to 2026-12-14 | --run <run-id>            Of the runs that started between two days, or of one run
alta factory verdict <run-id> --as good|acceptable|bad [--note "…"]         How the result of a run turned out
alta factory schema                                                        The installed version and supported workflow formats
alta factory schema --workflow issue-to-merge                              Format capabilities for this file
alta factory schema --json-schema 4                                        The offline JSON Schema, without a result wrapper
alta factory migrate issue-to-merge --dry-run                              Preview one local file (shared/<name> for a shared file)
alta factory migrate --all --dry-run                                       Preview each local file, never shared files
alta factory migrate issue-to-merge --dry-run --stdin < reviewed.json       Validate and preview a manually reconciled draft
alta factory check issue-to-merge                                           The faults of a workflow: ok and faults
alta factory samples list | install [--presets] [--workflows] [--automation] [--update] [--project …] [--label …]
alta factory models list                                                    The model profiles of this computer
alta factory models set fast --tier quick --reasoning low                   Make or change one: --model provider:model or --tier
alta factory models set quick-low --tier quick --rename-from fast           Under a new name
alta factory models delete fast
```

- `--workflow` takes a name, `projects/<project>/<name>` or `shared/<name>`. A bare name is the project's workflow when it has one, else the shared one.
- `start`, `list`, `check` and `samples` work on the project of the session; `--project` (id, slug or path) names another, with its workflows, its `origin` and its issues, and is needed where no session calls. The commands on a run by its id and `models` need no project.
- An issue, a pull request or a work item is read when the run starts and kept with it. `--stdin` gives a task instead of the default line ("Work on GitHub issue #…"); the source stays attached.
- The target branch is the default branch of the project for an issue, and the base branch for a pull request. The Factory fetches it from `origin` and pins its commit for the run.
- `--concurrency-key` gives a run another [concurrency key](automations.md#concurrency-keys).
- `models` changes the [model profiles](workflow-reference.md#model-profiles) of this computer for every project; a profile that is deleted or renamed is a fault of the workflows that still name it.
- `check` prints the name of the workflow, `ok` and its `faults`, and ends with 1 when there are faults, so that a command or a Quality gates block that runs it fails on a workflow that cannot start. `retry` takes the id of a block that failed. Dotted ids like `gates.checks` belong to older, flattened runs.
- `decide` is for a person: from the session of an agent it is refused, unless the block is manual and has `agentDecides`. A delegated decision that needs a person always waits for one (see [Decisions](workflow-reference.md#decisions)). The run keeps who decided, retried and cancelled: `canvas`, `agent` with its session, or `alta` for a terminal or a script of an automation. A person must also lift their own pause; an agent cannot retry a round held by its limit. Decisions can also record `delegated` or `skip`.
- `stats` and `verdict` are described under [What a run leaves behind](#what-a-run-leaves-behind) and [Counting the runs](#counting-the-runs).

### Reviewing uncertain work

New subflow calls require format 4 and resolved child workflows. Old formatted callers must be migrated explicitly; saved flat runs still resume without migration. `show <run-id>` lists the root's invocation attempts; `show <run-id> --invocation <id>` shows one attempt and its children. To address a step with `decide`, `answer`, or `retry`, give `--invocation`, `--block`, and the displayed `--round`, `--attempt`, and `--generation` (all zero-based; generation defaults to zero). An escalated or human-only invocation decision requires confirmation in the CodeAlta window.

For an invocation retry, use `--preview`, then pass the returned token to `--confirm` with the same target. Name just the invocation to repeat the whole failed call, or add the step coordinates to retry that block in the same attempt. An obsolete preview cannot start work.

`review-stop <run-id> --preview` lists unsettled work. Review each unsettled descendant before its parent (`--invocation <id>`), then the root. Without `--preview`, CodeAlta asks a person to confirm the exact stop in its window and record what they checked. The review does not choose a port, repeat the stopped work, mark it successful, or settle a worker. Confirming the root stop releases its hold on the project queue, so the next eligible run can start. Calls from an agent or agent session cannot request the confirmation, and no CLI command can supply it as a flag or JSON value.

`review-merge <run-id>` lists uncertain merge calls. Inspect the exact PR and whether anything is queued or still pending. If you can establish what happened, use `--call <key> --outcome applied|not-applied` and record the evidence in the CodeAlta window. Resolve an uncertain merge before reviewing its stop; the merge review itself does not run or repeat a merge.

If delivery of an invocation answer is uncertain, check the exact session's turns and pending prompts. Do not send the answer again. If it is proven not to have been delivered or queued, use `review-answer <run-id>` with the same invocation and step coordinates and confirm in the CodeAlta window. If submission was definitely rejected, no review is needed before trying again.

### Workflow compatibility and migration

Read [Updating to Format 4 subflows](format-4-upgrade.md) before upgrading an installation with saved runs or legacy callers.

Before deploying support for format-4 calls, review the update inventory for legacy `flow` callers. A file can be readable and writable but still need migration before a **new** run. The update preview flags legacy callers even when the target release supports their format number; it does not migrate them.

**Before an update:** **Update now** fetches the exact release’s `workflow-formats.json` from GitHub. The check runs locally on saved workflows in the projects known to this CodeAlta profile and on shared workflows, including subflows as individual files. It checks format support, not block behavior, unsaved edits or historical run snapshots. It sends no project names or workflow contents to GitHub. The check runs again after the package download, before stopping the service.

If the manifest is unavailable, invalid or for another release, or the inventory cannot be read, the settings update stops. A workflow must remain readable, writable and executable. Otherwise the page lists affected files and distinguishes an advertised migration path from a manual review or unknown format. Choose **Postpone update** and consult the release notes. A migration path is not a guarantee that a particular file can be converted. The updater never rewrites workflows. Preview and approve migrations separately with a Factory version that supports the path.

If Settings identifies a legacy subflow caller that this installation can migrate, postpone the update and use the migration notice in the current Factory canvas or the `codealta-factory-migrate` skill. You do not need to install the blocked update to review or apply that migration.

`schema` without a workflow needs no project. Its result lists `factoryVersion`, `current`, `readable`, `writable`, `executable` and `migratable` (source formats with a complete path to current). With `--workflow`, the `workflow` object adds the version, allowed actions, possible target and any execution restriction due to `flow`. This inspection does not validate the graph; use `check` for that.

`alta factory migrate --needed` lists saved local and shared workflows that need format 4 in this project under `needed`, with their current format and callers. It includes a legacy child even if its caller is already format 4. Unqualified calls look in the project first; `shared/` calls bypass local files. If any roots or files could not be inspected, `unchecked` lists them and the command exits with 1. Fix those before starting migration. The list does not validate workflows or change them.

`migrate` takes the project of the session or `--project`. Unlike `check`, a bare name **never falls back to a shared workflow**. A preview lists the source and target formats, the source hash, steps, a diff and any errors. Formats 2 and 3 migrate to format 4; format 2 first gets the format-3 loop limit (see [Format 2](workflow-reference.md#format-2)). Format 4 reports `current` without a rewrite. Errors, including a failed item in a batch, give exit code 1.

Workflows in formats 2 and 3 without `flow` can still start. Existing flat runs keep their stored graph and can resume. New subflow calls run in format 4 once the caller and its children are migrated and the graph passes validation. First migrate the referenced workflows, then preview the caller. The migrator rejects ambiguous uses such as a script that could read inline outputs, a prompt or report that used inline history, or unset child arguments. It never guesses an input or a return. A changed dependency invalidates a prior confirmation when it changes the resolved definition.

When a path exists, review the diff before using `alta factory migrate <name> --confirm <confirmation> --to <target>`. The migration agent can ask for approval of several proposed diffs together, but each CLI confirmation still requires a valid single-file preview. For a caller that depends on a legacy child, a draft can show its diff before it can be validated; validate it again after migrating the child. The token binds the path, original bytes and resulting file, including its target format. A change requires a fresh preview. No bulk write, downgrade or automatic migration on open, save or start. The operation changes only the named JSON file, not scripts, subflows or snapshots of runs.

If automatic migration cannot determine the data boundary, make a **separate, complete format-4 draft**. Review script accesses, reports and prompts; set `arguments` on each call (`{}` for no arguments), `returns` on exits that publish values, and `reads` on agents and decisions that use an agent or a summary (`[]` for no additional block results). A draft must match the format-4 schema, including its permitted fields, and pass the same reference checks. The preview shows additions, edits and removals; the migrator neither merges the draft with the old file nor invents mappings.

First run `alta factory migrate <name> --dry-run --stdin < reviewed.json`. It lists scripts, `{report}` placeholders and possible inherited `INPUT_*` use by child blocks that need individual review. After checking each site, repeat the preview with one `--reviewed <site-id>` for each item listed. A missing, unknown or stale ID prevents a confirmation token; a site review cannot make a broken reference valid. Then confirm with `alta factory migrate <name> --confirm <confirmation> --to 4 --stdin --reviewed <site-id> … < reviewed.json`, repeating the same IDs and sending the same draft, including whitespace. Site IDs and the confirmation bind the original file, draft and resolved dependencies, including children, scripts and presets. If any changes, preview again. A successful confirmation backs up the old file and writes only the named workflow; it does not start a run.

The service saves the original bytes under `$FACTORY_HOME/backups/migrations/`, checks the file again and replaces it atomically. The result names the backup. To restore, stop editing, verify that the file has no newer changes to keep, and copy that backup over the named `workflow.json`. Use a Factory that supports the restored format. Backups and previews may contain the workflow's private text.

## Restart and recovery

| What happens | What the Factory does |
| --- | --- |
| The plugin reloads, or CodeAlta restarts | The service goes on with the runs. When the plugin connects again, it finds the agent sessions at work by their title, and sends nothing twice. |
| The service restarts | The runs go on where they were. A call that finished returns what it returned, and an agent that works or asks is followed on. An interrupted command, comment or label change stops its block until **Retry**. A paused run stays paused: what it holds does not begin. For [Quality Gates](workflow-reference.md#blocks), Retry reuses a successful check only if its recorded Git tree and HEAD still match. Outside Git, all checks run again. |
| A script fails | **Retry** starts it over. |
| The service ends while a checkpoint is written | The checkpoint says that it failed, and what it left in the repository goes. The run stands where it stood. |
| The service ends while a run is continued | Before the one step that hands the worktree over: the run stands as it stood and can be continued again. After it: the new run goes on, with all it carries. Exactly one run owns the worktree at any time, and no run carries a part of the results. |

Open questions on GitHub are not posted again, and the service goes on looking for their answers.

## Tests

```sh
./scripts/verify.sh
```

1. `node --check` on every script of the canvas (`plugin/factory/ui/*.js`), read as a module.
2. The unit tests of the canvas (`plugin/factory/tests/*.mjs`): the graph, the Runs view, the outputs, and the texts in both languages.
3. `dotnet test service/Factory.slnx`:
   - `Factory.Tests` tests the service over a transport in memory: the engine, the blocks, agents, questions, decisions, subflows, shared workflows, the clean-up of runs, the samples, and restarts.
   - `Factory.Plugin.Tests` loads the real plugin from the source and connects it over SignalR to the real service: the CLI, starting the service, the sessions of agents, reloads, and the channel to GitHub. It builds against the installed `codealta` tool (`CodeAltaHome` names another).

GitHub Actions runs [`ci.yml`](../.github/workflows/ci.yml) on pushes to `main` and on pull requests: the canvas checks, `Factory.Tests` in Release, and the tool: packed, installed as a tool, installing the Factory into temporary folders, and the service started from there and asked its `/health`, on a machine with only .NET 11. `Factory.Plugin.Tests` needs CodeAlta and runs locally.

**A test that fails by chance** (a race in the test, a slow machine) does not stop the CI: [`ci-tests.sh`](../scripts/ci-tests.sh) runs a failed test once more, alone. When it passes then, the run goes on and a warning names the test, so that it gets fixed; a test that fails twice fails the run. `verify.sh` runs the tests once, and strictly. To find such tests before they get in the way, start the workflow [**Flaky tests**](../.github/workflows/flaky.yml) by hand: it runs the tests twenty times on Linux and on Windows and names those that failed, with how often.

Nothing in `verify.sh` renders the canvas. Before a change of the canvas is committed, and before a release, run its smoke test in a real CodeAlta Desktop. It stays out of `verify.sh` and of the CI: it needs CodeAlta Desktop, opens a window of its own and takes about a minute.

```sh
./scripts/canvas-smoke.py            # --alta <path> for another build, --keep to keep its folders, --agent for a real agent
```

It installs this checkout into a throwaway CodeAlta profile with a service of its own (nothing of `~/.alta` is used), starts CodeAlta Desktop beside the one you use (the `alta` on the `PATH`; give `--alta` the one you use when that is another build, since an older CodeAlta checks automations differently), and drives the canvas through the MCP server of its window: it opens and connects, starts a run, opens the preview of continuing it and moves, adds and takes away tokens there by the pointer and by the list **Go on at** (a step fails when the console of the window holds an error), decides at a wait block, reads the report and an output, adds blocks from presets, Git and GitHub, duplicates and deletes a workflow, creates an automation, starts a run with a further repository from the start dialog and reads it in the run, moves the canvas to a window of its own and back, cleans up runs, and opens the settings page. With `--agent`, a real agent (Claude Code, through the signed-in `claude` CLI) asks a question that is answered in the **Steps** tab, and its archived session is opened again; that costs a few cents. A page whose window is covered whole by others is hidden and draws no frames, so its window goes to a monitor where the pointer is not, and a step that follows what animates first brings it to the front when its page does not draw, and fails with "the page is hidden" when it is covered meanwhile, instead of failing on the canvas: with a single monitor, a click in a window of yours that covers it is enough. It prints a line per step and exits with 1 when a step fails.

After a change to [continuing a run](#continuing-a-run) or to checkpoints, run its smoke test, which starts the same way and always works with real agents (a few minutes, some cents):

```sh
./scripts/continue-smoke.py          # --alta <path>, --keep, --model <provider:model> as above
```

A lead agent builds a small product in the worktree of its run and commits nothing, a gate (a command) checks it and leaves evidence git ignores under an id of its own, a reviewer and a recorder follow, and the run waits for its owner. Then the project gets a stricter reviewer and one more, in the workflow format after, a changed tool, and a file at a path the worktree has too. The script checks that the preview names all of that and writes nothing, and that neither a confirmation of another state nor this one with another value of an input continues anything. The run is continued from the start (`--fresh`), with a small task, one label to change. It must go on in the same worktree and leave every other file as it was, with the gate and every review anew, up to its own owner. Its reviewers must have been told of no earlier result but the gate's, and judge by the evidence of this run, not by that of the run before. Then the recorder is told more, and that run is continued where it stood, at its owner, without a task: the preview must go on there and carry the result of every block before it, the recorder named as changed, and the new run must keep the task. The owner sends the work back with a note; the lead must have been told the note and the carried results. Each reviewer that follows must have been told, among the results, only the gate it reads, with the evidence of the latest gate, and the script finds nothing in its session of the results of the lead, the recorder and the other reviewer, neither those carried over nor those of this round, nor the note.

## The pictures of the docs

The pictures under `docs/img` are captures of the real canvas, taken by a script:

```sh
./scripts/doc-pictures.py            # --only editor,insights for some, --out <folder> to look at them first, --alta <path>
```

Like the smoke test, it starts CodeAlta Desktop on a throwaway profile with this checkout: a window opens beside the one you use, and nothing of `~/.alta` is used. It then writes the runs of a made-up project, `bookshelf`, into the database of that service: their steps, what they cost, what a review found, what a person decided. No agent runs and nothing is asked of a model, so a picture is the same each time it is taken. Each one is taken in the dark and in the light theme, 1680x1050, with the window zoomed to 125% so that its texts read in a page of the docs; the overview, which joins three of them, is 1680x640. The window goes to a screen of scale 1 whose work area holds a picture before the first is taken; with no such screen the script stops and lists the screens it found, and a capture of another size than the picture's, as on a Retina display, is refused before it is written, with the screen the window was on and its scale. It needs `cwebp` (the WebP tools) and takes about two minutes.

| Picture | Shows |
| --- | --- |
| `factory-editor` | The Editor with issue-to-merge and the inspector of its review block |
| `factory-settings` | The Factory service, versions, update controls and samples |
| `factory-editor-line` | Grip on a return path in the editor |
| `factory-editor-sides` | Choosing the sides of a connection in the editor |
| `factory-editor-limit` | The limit of a way back, under Ports & connections of a block |
| `factory-editor-appearance` | Title, description, color and icon of a selected block |
| `factory-editor-read-only` | Original workflow source when its format is unsupported |
| `factory-editor-gates` | The inspector of a Quality gates block, with its checks |
| `factory-editor-decision` | The inspector of a Human decision with the choice of mode |
| `factory-editor-delegated`, `factory-editor-skipped` | The Agent and Skip badges and the settings of each mode |
| `factory-editor-automations` | The settings of a workflow, with the form of a new automation |
| `factory-editor-retrospective` | The sample retrospective in the Editor |
| `factory-workflow-migration` | The format-4 migration notice, showing a legacy caller and child |
| `factory-model-profiles` | The model profiles of the computer |
| `factory-runs-waiting` | The list of the runs: one asks a question, two wait for a decision, one runs, those with a subflow show it under them, and the finished ones with their cost, how often work was sent back, and their verdict |
| `factory-run-running` | A run while its Quality gates run |
| `factory-run-token` | The tokens of a parallel review: two reviewers hold theirs before the synthesis, the third works |
| `factory-run-pausing` | The head of a run whose pause waits for its Quality gates |
| `factory-run-paused` | A paused run: the line under its head, its token at the port of the gates, and the review it holds |
| `factory-run-asking` | The question of an agent, with the field for the answer |
| `factory-run-waiting` | The decision at the approval block, with what it is about |
| `factory-run-decision` | A decision whose workflow names what it shows and what follows from each port |
| `factory-run-finished` | A finished run with its verdict and its cost, at the step that ran because the review sent the work back |
| `factory-run-step` | A step of that run opened to read: the review that sent the work back |
| `factory-run-checks` | A failed Quality gates result inside a subflow attempt, with its diagnostic visible |
| `factory-run-invocation` | The exact Format-4 attempt opened from its caller card |
| `factory-run-changed` | A run whose workflow has a newer version while it waits: the notice that it goes on with its own, with the two ways on |
| `factory-run-continue` | The view *Manipulate* of the waiting run with **Migrate to it** ticked, on its graph: the new and changed blocks, what it carries, where its token would stand, the band that says a new run takes over, and beside it what else happens |
| `factory-run-token-move` | The view *Manipulate* opened from the head of the waiting run, with **Move token** on: the points of the connections, the token put behind the review, at its port, on its way back to implement, and the counter of that connection |
| `factory-run-continue-map` | The same view migrating to a workflow in which a block got another id: its token moved before publish, and the result of that block given to the block it is now |
| `factory-run-carried` | A run that continues another: the blocks and steps it carried over, apart from those it ran |
| `factory-run-events` | The Events tab of that run |
| `factory-cancel-dialog` | The dialog that cancels a run, with a field for why |
| `factory-clean-up` | The Clean up dialog |
| `factory-insights` | The Insights view over the runs of two weeks, on two versions of the workflow |
| `factory-insights-more` | Its lower half: root checks and decisions, subflow checks and versions |
| `factory-insights-run` | Insights with the selected single-run filter and time range visible |
| `factory-start-dialog` | The Start a run dialog |
| `factory-start-inputs` | The Start a run dialog of a workflow with inputs |
| `factory-overview` | The three views in one picture, for the README: Runs in front, the Editor and Insights behind it, each with its name. It is joined from `factory-editor`, `factory-runs-waiting` and `factory-insights` |

- **Retake a picture in the pull request that changes what it shows**, with `--only`, and commit only the pictures that changed: every take differs a little in the times its runs show. Taking one of the three pictures of the overview takes the overview too, and `--only overview` takes it without writing the three. A new view gets a scene: a function in the script, a line in this table, and the picture where the docs describe the view.
- The script writes rows of the service's database as the service reads them. After a change of the database, run it: a picture that fails or shows nothing says which rows to write differently.

## Release

A release is the tool `Cocoar.CodeAlta.Factory` on nuget.org and a GitHub release with its notes. **The tag is the version:** a tag `v<version>` on `main` releases that version, and nothing in the repository holds it. `FactoryVersion` in [`Contracts.cs`](../plugin/factory/Contracts.cs), which the plugin, the service and the package share, says `0.0.0-dev` there, the version of a build from a checkout; the release run writes the version of its tag into it before it packs.

The release notes include the workflow format capabilities and the [upgrade cautions](format-4-upgrade.md). The attached `workflow-formats.json` records the capabilities, including `subflowFormat`, for that exact tag. Both come from the service built after stamping the version. The release job downloads the uploaded manifest and compares it with the original. If the upload or verification fails, rerun the release job for the same tag; the NuGet push skips duplicates. CI checks the packaged service, embedded schema and editor together. For the earlier tags `v0.1.0`, `v0.1.1`, `v0.1.2` and `v0.2.0`, the editor creates format 2 and the service validates only format 2 (see each tag’s `ui/graph.js` and `Definitions.cs`). This does not mean those editors preserve optional fields added later.

The project's `release` workflow checks the main commit and runs the quality gates. The read-only `release-preview` workflow can also use an unmerged branch. Both analyze **committed changes only**, between the previous tag and the exact commit printed by preflight. They use three agent blocks with the same model profile:

1. **Inventory** compares the complete Git diff with commits, PRs, tests, docs and pictures. One PR may contain several features. Direct commits and unmerged work use commit references.
2. **Notes** turns that inventory into a change list and, for feature releases, a public tour. Inventory IDs stay out of the tour.
3. **Audit** checks feature coverage, claims and links independently against the diff. Corrections go back to Notes and through Audit again, subject to the workflow's round limit. Unverifiable coverage stops the run before publication.

A preview ends after a successful audit. In `release`, a person decides before the tag: the step shows the verdict of the audit, open titles and pictures, and the tour as it will be published, with the pictures of the checked commit. A requested revision goes through the audit again. Only after approval does the workflow tag, wait for the release run and nuget.org, and put the tour above the generated notes. The generated list itself remains one line per PR or direct commit. By hand:

1. Before the tag: `./scripts/verify.sh`, the smoke test of the canvas with `--agent`, and `dotnet pack service/Factory.Installer -o <folder>` installed as a tool into a throwaway profile (`ALTA_PLUGINS`, `FACTORY_HOME`). A package on nuget.org cannot be deleted, only hidden.
2. Push the tag `v<version>` on `main`. [`release.yml`](../.github/workflows/release.yml) takes the version from the tag, runs the checks of CI, publishes the package to nuget.org and, last, makes the GitHub release with the package and its notes.

**The notes are generated**, by [dotnet-releaser](https://github.com/xoofx/dotnet-releaser) ([`dotnet-releaser.toml`](../dotnet-releaser.toml)): one line for each pull request merged since the release before, with its title, and one for each commit made on `main` without a pull request. How a title starts (`Add`, `Fix`, `Enhance`, …) decides its section; [`AGENTS.md`](../AGENTS.md) lists the words. How to install the version stands above the changes. To read the notes of a version that has its tag, without changing anything:

```sh
dotnet-releaser changelog --github-token "$(gh auth token)" dotnet-releaser.toml <version>
```

- What a release is about, in a few sentences for its users, is written above the generated notes afterwards (`gh release edit v<version> --notes-file …`), when the release deserves it.
- A version with a suffix, such as `0.2.0-beta.1`, is a pre-release. The notes of a version compare it with the tag before it, a pre-release included: the notes of `0.2.0` after `0.2.0-beta.1` list what changed since that beta.
- [`docs/release-notes/`](release-notes/) holds the notes of the versions up to 0.1.2, written by hand; later versions have theirs on GitHub only.

Only `cocoar-dev/codealta-factory` publishes to nuget.org. In a copy of the repository, such as a private sandbox to try a release in, the same tag runs the checks, packs, and makes the GitHub release of the copy with its notes and the package; nothing leaves for nuget.org.

The workflow signs in to nuget.org by trusted publishing: a policy of the owner of the package on nuget.org for this repository and `release.yml`, and the repository variable `NUGET_USER` with the name of the nuget.org account that holds the policy. No API key is kept in the repository.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| The canvas says that the service and the plugin are of different versions | **Restart** on the settings page (see [The settings page](#the-settings-page)), then install the Factory again if they still differ. After an install, restart CodeAlta if the settings page still shows the old version of the plugin. |
| `/factory-status` says not connected | Read `~/.alta/factory/service.log` (**Open log** on the settings page; on Windows, start the service in a terminal as under [The service](#the-service)). Check that `dotnet` is on the `PATH` and that `codealta-factory install` ran without `--plugin-only`. With `FACTORY_AUTOSTART=0`, start the service yourself; after **Stop**, click **Start**. |
| A block says that it waits for the CodeAlta that started the run | That CodeAlta is closed, or its plugin is not connected to the service (`/factory-status` there). Open it: the block goes on by itself. The developer instance (`alta --dev`) and the normal one each have their own runs. |
| `service.json` names a process that is gone | The plugin removes it before it starts the service. Without the start of the plugin, delete `~/.alta/factory/service.json`. |
| The canvas says **The canvas cannot reach the plugin** | CodeAlta shows the canvas and has it not open on the plugin's side, now and then after its tab moved between windows. **Retry** reads again; when that does not help, close the tab and open the Factory again. |
| Port `5187` is taken | Another service runs, or another program has the port: choose one with `FACTORY_PORT`, or stop the process `service.json` names. |
| Questions, labels or comments on GitHub do nothing | `gh auth status`: the plugin uses `gh` for issues, pull requests, comments and labels. `git remote get-url origin` must be a GitHub repository. |
| An automation does not start the workflow | In the **Automations** tab of CodeAlta: is it on, and what does its last run say? The Factory refuses a start while another run holds the [concurrency key](automations.md#concurrency-keys). A label starts it again only after it was seen absent. |
| `alta factory check` names faults | Each names its block and how to fix it; the canvas shows the same in its list of problems. A missing preset, subflow or model profile is a fault on this computer only. |
| A start is refused for a repository | The message names it: give its folder (`--repo <name>=<full path or project>`, or the field in the start dialog), check that the folder is a git repository with an `origin` that has the branch of the workflow (or names a default branch), and that it is not the repository of the run or one already named. |
| A worktree or branch stays after a run | The run failed or was cancelled, the workflow keeps it (`keepWorktree`), the worktree has changes not committed, or the target branch on `origin` does not have the work of the branch yet. |
| `alta factory cleanup` refuses | The run is still active (cancel it or let it finish), or its worktree has changes not committed: commit or drop them, then try again. |
| One repository kept its worktree | The message of the clean-up names the repository and what git said, such as changes not committed in that worktree: commit or drop them there, then **Remove worktree** again. The other worktrees of the run went already. |
| `Factory.Plugin.Tests` does not find CodeAlta | Install the `codealta` dotnet tool, or run `CodeAltaHome=/path/to/codealta dotnet test service/Factory.slnx`. |
