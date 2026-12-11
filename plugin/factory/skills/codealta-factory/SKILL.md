---
name: codealta-factory
description: Use this skill to build, change, check and run workflows of the CodeAlta Factory - workflow.json with agent, script, command, Quality gates, wait, git, GitHub, merge, labels, comment and subflow blocks; agent presets; automations that start a workflow when an issue or pull request gets a label, or on a schedule; samples to start from - and to start, follow, answer, decide and retry runs with `alta factory`.
---

# CodeAlta Factory

The Factory runs **workflows** of a project: blocks joined by ports, from `start` to `end`. Agent blocks run in CodeAlta sessions; the other blocks run in the Factory service. The person edits workflows in the **Factory** canvas of the project; you edit the files and check them.

## Where things are

| What | Project | Shared, for every project |
| --- | --- | --- |
| Workflow | `.alta/factory/workflows/<name>/workflow.json`, with its scripts beside it | `~/.alta/factory/workflows/<name>/` (`shared/<name>`) |
| Agent preset | `.alta/factory/agents/<name>.md` | `~/.alta/factory/agents/<name>.md` |

`"use": "review"` and `--workflow feature` look in the project first, then shared; `shared/<name>` takes only the shared one.

## Work in this order

1. **Look first.** `alta factory samples list` shows the presets and workflows of the samples and whether they are installed (`--automation` adds the automation); read the workflows and presets the project has before you add one. Reuse a preset instead of writing the same task into a block.
2. **No samples yet, and the person agrees:** `alta factory samples install` copies the presets, the workflows (shared, for every project; `--project <project>` for one) and an automation that is made off. `--presets`, `--workflows` and `--automation` choose some of them; with none of them, all three. What exists is kept; `samples list` says `outdated` for a copy that differs from the sample of this version (an older install, or the person's own changes), and `--update`, when the person agrees, replaces those after a backup in `~/.alta/factory/backups/`. A preset or workflow that lacks what the samples have, such as `head` of `publish`, is often such an outdated copy.
3. **Write or change** `workflow.json` (format below). Keep ids short, lowercase, unique.
4. **Check** with `alta factory check <workflow>`: `ok: true` or the faults, as the canvas shows them. Fix every fault and check again. A run cannot start with faults.
5. **Run** only when the person asks: `alta factory start --workflow <name> --issue 12` (or `--pr`, `--work-item`, `--stdin` for a task of text). Follow it with `alta factory show <run-id>`.

Ask the person before you: install samples, create an automation, change or delete a model profile (every project uses it), change a shared workflow or preset (it changes every project), delete a workflow, or start a run that pushes, comments on GitHub or opens a pull request.

## workflow.json

```json
{
  "version": 2,
  "displayName": "Feature → pull request",
  "context": "What every agent of this workflow is told first.",
  "worktree": true,
  "runsChecks": true,
  "blocks": [
    { "id": "implement", "type": "agent", "use": "implement" },
    { "id": "gates", "type": "checks", "checks": [
      { "name": "build", "command": "dotnet build" },
      { "name": "tests", "command": "dotnet test --no-build" } ] },
    { "id": "review", "type": "agent", "use": "review", "prompt": "Check against the acceptance criteria." },
    { "id": "publish", "type": "agent", "use": "publish" }
  ],
  "connections": [
    { "from": "start", "port": "next", "to": "implement" },
    { "from": "implement", "port": "next", "to": "gates" },
    { "from": "gates", "port": "pass", "to": "review" },
    { "from": "gates", "port": "fail", "to": "implement" },
    { "from": "review", "port": "pass", "to": "publish" },
    { "from": "review", "port": "rework", "to": "implement" },
    { "from": "publish", "port": "next", "to": "end" }
  ]
}
```

- Every port a block has must be connected, except `fail` of `command`, `git`, `github` and `checks`, and `checks-failed` and `refused` of `merge`: unconnected, they stop the run with the reason.
- `lock` on a command, checks, script, git, gh, merge or agent block: blocks of the project with the same lock run one after the other, also across runs, such as tests on a fixed port. For runs that must not overlap at all, the project setting `oneRunAtATime` in `.alta/factory/settings.json` puts later runs in line (status `queued`); ask the person before you set it.
- `error`: any block but `wait`, `end` and `exit` may connect it; a failure, or a port without a connection, goes on there instead of stopping the run (`{ summary }` with the reason). Use it for a rollback or a report, not to hide a failure a person must see.
- End a run with an `end` block when it did not succeed: `{ "id": "stopped", "type": "end", "outcome": "stopped" }` (or `failed`); `end` itself is `success`.
- Two connections from one port run both targets at once; `"join": "all"` on a block waits for all its incoming branches.
- A connection back to an earlier block is a loop: the block runs again, at most `maxRounds` times (default 3).
- Leave `layout` out: the canvas places the blocks.

### Workflow settings

| Field | Meaning |
| --- | --- |
| `displayName`, `context` | The title; what every agent is told before its task. |
| `worktree` | `true`: each run works in a git worktree of its own. Needed for agents that change code. The first block that needs it makes it: an agent through its session, any other block through the Factory, on the branch `factory/<run-id>` under `~/.alta/factory/worktrees/`. |
| `runsChecks` | `true`: the workflow runs the checks itself (its Quality gates blocks); every agent is told their commands and not to run them. Set it when the workflow has Quality gates. |
| `maxRounds` | How often one block may run in a run (default 3, 0 no limit). |
| `keepRuns` | Days a finished run is kept (default 30, 0 for good). |
| `sources` | What a run starts from: `text`, `issue`, `pr`, `workItem`; others are refused. Set it when the workflow needs an issue or a pull request. |
| `questionTag`, `questionsOnSource` | The label of a question on the issue or pull request (default `needs-info`); `false` keeps the questions of agents in CodeAlta, without a comment on GitHub. |
| `keepWorktree`, `keepSessions` | `true` keeps the worktree, or the agents' sessions in the lists, when a run finishes. A removed worktree takes its branch along once the target branch of origin has its work, squashed too. |
| `defaultModelProfile`, `concurrencyKey` | The model profile of agents that name none; runs of one source with one key never run at once. |
| `inputs` | `[{ "name", "label", "required", "pattern", "choices", "default", "description" }]`: values a run starts with (a version, an environment); `{input.<name>}` in args and comments, `INPUT_<NAME>` in commands, `run.Inputs` in scripts. Never for secrets. |
| `repos` | `[{ "name", "label", "description", "branch" }]`: further repositories a run works in besides its own, such as a service beside its plugin, or the packages of a release. Each gets a worktree of its own on `factory/<run-id>` at the commit of `branch` (else the default branch of `origin`), made by the first block that needs it, and cleaned up as the run's own. Where each lies is given at the start (`--repo <name>=<folder or project>`, the start dialog), never in the file. `repo` on a block works there; `{repos.<name>.worktree|target|base}` in args, `REPO_<NAME>_WORKTREE|TARGET|BASE` in commands, `run.Repos` in scripts, whose worktrees are there when a script starts. Agents stay in the repository of the run and are told the worktrees. |

### Blocks

| Type | Fields | Ports |
| --- | --- | --- |
| `agent` | `prompt` (the task; with `use` it is added under the preset's task), `use`, `ports`, `profile`, `modelProfile` or `model` (`provider:model`) or `tier` (`quick`, `standard`, `complex`), `reasoning`, `report`, `subSessions`; `source: "summary"` for a role that needs only what the source is (publish, merge, a decision); `reads: ["<block>", …]` for the results it needs (all by default) | `ports`, or the preset's, else `next`; the agent chooses |
| `checks` | **Quality gates**: `checks` `[{ "name", "command" }]`, any command lines, in order; `runAll: true` runs all after a failure; `repo` (also on `command`, `git`, `github`, `merge`): a repository of `repos` to work in | `pass`, `fail`; the block `fail` leads to gets the output of the check that failed |
| `command` | `command`: a command line, in the worktree or the project; `timeout` (also on `checks`, `git`, `github`, and on `agent` for each turn): seconds or `hh:mm:ss`, then it ends with 124 | `pass` on exit code 0, else `fail` |
| `script` | `file`: a `.ts` or `.js` file in the workflow folder; `ports` | as the script names them |
| `wait` (in the palette **Human decision**, German *Entscheidung*) | `ports`: what a person chooses; `prompt`: what they decide; `summarize: true` has an agent sum up the run for the decision, on `tier`, `model` or `modelProfile` | `ports`; the agent a port leads to gets the person's note, as for a `rework` |
| `git`, `github` | `args`: arguments of `git` or `gh`, with placeholders | `pass`, `fail` |
| `merge` (in the palette **Merge pull request**) | `pullRequest` (`{publish.pullRequest}`, or `{number}` in a run from a pull request), `head` (`{publish.head}`: only that commit merges), `method` (`merge`, `squash`, `rebase`), `deleteBranch`, `timeout` for the checks (default an hour). Waits for the checks, then merges with `gh`; use it instead of an agent to land an approved pull request | `merged`, `checks-failed` (`failed` with names and links, for `implement`), `refused` (`reason`) |
| `labels` | `add`, `remove`: labels of the issue or pull request of the run | `next` |
| `comment` | `body`: Markdown with placeholders; `marker`: finds the comment again | `next` |
| `flow` | `flow`: another workflow (`<name>` or `shared/<name>`) run as a subflow; `ports`: its exits | the `exit` blocks of the subflow |
| `exit` | none; its `id` is the port of the subflow | none |
| `end` | `outcome`: `success`, `stopped` or `failed`: how the run ended | none |

Placeholders in `args` and `body`: `{number}`, `{repo}`, `{url}` (the issue or pull request), `{base}`, `{target}`, `{input.<name>}`, `{repos.<name>.worktree}`, `{repos.<name>.target}`, `{repos.<name>.base}` (a comment cannot name the worktree), `{<block>.<field>}` (such as `{review.findings}`, `{fetch.stdout}`, `{publish.pullRequest}`; the field must be one the block gives); in a comment also `{report}`.

**Secrets:** a `command`, `checks`, `git`, `github` or `script` block gets variables with `env`, whose values reference CodeAlta: `"env": { "NODE_AUTH_TOKEN": "${secret:NPM_TOKEN}" }` (also `${var:NAME}`, `${env:NAME}`). CodeAlta puts the value in when the block runs; the service never keeps it and blacks it out of what commands print. Never write a token into a workflow, a prompt, an input or a task: ask the person to add it under **Settings > Secrets and environment** and reference it. Agents never get the environment.

Command lines, scripts, `git` and `gh` run with the person's rights, outside the sandbox of CodeAlta: never put a command into a workflow that deletes or pushes what the person did not ask for.

### An agent's result

An agent ends its turn with a fenced JSON block: `port` chooses the way on, the other fields are its output, which later blocks read (`{triage.criteria}`, `run.Outputs.triage`). An answer without that block is a question to the person; the run waits.

### Scripts

```ts
import * as cli from 'cli';
import * as run from 'run';
const r = await cli.Run("pnpm test");
export const result = { port: r.exitCode === 0 ? "pass" : "fail", output: { summary: r.stdout.slice(-2000) } };
```

Modules: `cli.Run` (`cli.Run(command, { repo: "<name>" })` in a further repository), `agent.Work` / `agent.Ask`, `run` (`Task`, `Source`, `Outputs`, `Worktree`, `Repos`, …), `source.Comment` / `source.UpdateTags`. Prefer a block (`command`, `labels`, `comment`, `checks`) to a script when one fits.

## Agent presets

A preset is a Markdown file: front matter and the task.

```markdown
---
displayName: Review
description: Reviews the diff in the worktree and passes it or sends it back with findings.
ports: pass, rework
outputs: findings
---
Review the diff in the worktree: … Choose `pass` if nothing essential is missing, otherwise `rework` with concrete `findings`.
```

Front matter: `displayName`, `description`, `ports`, `outputs`, `profile`, `modelProfile` / `model` / `tier`, `reasoning`, `report`, `subSessions`, `source`; lists separated by commas. A block with `"use"` gets the preset's ports and task; its own `prompt` is added for this workflow. Say in the task when to choose which port and what goes into each field of `outputs`; the Factory puts the fields into the example of the JSON block itself, and tells the agent the language of the run.

## Starting a workflow by itself

**Several repositories:** use `repos` when one run must change or release more than the repository of its project, not for a repository that only needs reading. Commit, push and open the pull request in each with blocks that name it (`git`, `github` with `repo`); land them by waiting for the checks of every pull request first, then one `merge` block with `repo` each. It is not atomic: a later merge that fails leaves the earlier ones merged, so connect its `checks-failed` and `refused` ports, such as to a `wait` block. Agents write in the other worktrees only where their sandbox lets them; otherwise let commands make those changes.

An **automation of CodeAlta** starts a workflow by itself, with the script `factory/start` that comes with the plugin, run without a model. The person also creates one under **Automations** in the workflow settings of the canvas.

- **On a label:** `alta automation create --name "Factory: issue-triage on the label factory" --project <project> --trigger issue@labeled:factory --script factory/start --script-args '{"workflow":"issue-triage"}' --script-mode direct --disabled`; `pull_request@labeled:<label>` for pull requests. Write the workflow in the name as in `--script-args` (`Factory: shared/<name> …` for a shared one): the canvas finds the automations of a workflow by that name.
- **On a schedule:** `--trigger ' type = "cron", expression = "0 9 * * 1-5" '` and `--script-args '{"workflow":"<name>","task":"What the run is to do"}'`.
- **Inputs:** `"inputs": {"environment": "staging"}` in `--script-args`, as `--input environment=staging` of `alta factory start`; `"repos": {"service": "/src/service"}` for the further repositories, as `--repo`.
- **The labels choose the workflow:** `--script-args '{"routes":{"bug":"bugfix","enhancement":"feature"}}'` on one trigger label, such as `factory-implement`, starts the workflow of the issue's other label; with none or several of them it starts nothing and the run of the automation fails with the reason. Name it `Factory: bugfix, feature on the label …`.
- Name it `Factory: <workflow> …`: the canvas finds the automations of a workflow by that name. `--store project` writes it to the `.alta/config.toml` of the project, for everyone of its repository. A shared workflow is `shared/<name>` in `--script-args`.
- An automation an agent creates is off: tell the person to switch it on in the Automations tab.
- What happens when the run starts or ends (a label, a comment) are blocks of the workflow (`labels`, `comment`), not part of the automation. The label for questions is the workflow's `questionTag` (default `needs-info`).

## Runs

A run keeps the workflow it started with: blocks, subflows, presets, scripts and the commands of its checks. When you change a workflow because a run of it fails, such as the command of a check, tell the person that the change holds only for a new run, and offer `alta factory restart <run-id>`: it cancels the run and starts the workflow as it is now, from the same source with the same task, inputs and repositories. A Retry repeats what the run started with; `alta factory show` says `workflowChanged: true` for a run whose workflow changed since it started. Model profiles are the exception: a block reads them when it runs.

| Command | Does |
| --- | --- |
| `alta factory start --workflow <name> [--issue N] [--input name=value …] [--repo name=folder …] --stdin` | starts a run; `--input` once per input of the workflow, `--repo` once per repository of `repos` (a full path, or the id or slug of a project) |
| `alta factory list` / `show <run-id>` | the runs of the project / one run with the output of every block and its `outcome` |
| `alta factory answer <run-id> --block <id> --stdin` | answers the question of an agent |
| `alta factory decide <run-id> --block <id> --port <port> [--note]` | decides at a `wait` block |
| `alta factory retry <run-id> --block <id> [--from-start]` | runs a failed block again from where it failed (calls that succeeded keep their result), or every call with `--from-start`; or a block at its round limit once more |
| `alta factory restart <run-id>` | cancels a run and starts its workflow as it is now, same source, task, inputs and repositories |
| `alta factory cancel <run-id>` / `cleanup <run-id>` | ends a run / removes the worktrees of a finished one, those of its repositories too, and each branch once landed; one git keeps is named, the others go |
| `alta factory report <run-id>` | the completion report as Markdown |
| `alta factory models list` / `set <name> --model <provider:model> \| --tier <tier> [--reasoning <effort>] [--rename-from <old>]` / `delete <name>` | the model profiles of this computer; ask the person before `set` and `delete`: every project uses them |

Decide, answer and retry only as the person says: they are the person's decisions.
