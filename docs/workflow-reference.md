# Workflow reference

A workflow is a folder with a `workflow.json` and one file per script block:

- in a project: `.alta/factory/workflows/<name>/`, named `<name>`, or `projects/<project>/<name>` from elsewhere;
- shared by every project of the computer: `~/.alta/factory/workflows/<name>/` (`$FACTORY_HOME/workflows/`), named `shared/<name>`.

A bare name is the project's workflow when it has one, else the shared one of that name. Files are UTF-8; a byte order mark at the start is ignored.

The integer `version` describes the file format, not the Factory release or the content hash used to detect conflicting edits. Check support with [`alta factory schema`](operations.md#workflow-compatibility-and-migration). For completion and structural checks, save the output of `alta factory schema --json-schema 4` locally and associate that file with `**/workflows/*/workflow.json` in your editor. The [format 4 schema](../service/Factory.Service/workflow-4.schema.json) describes files, not resolved run snapshots.

This page describes format 4. A file of [format 2](#format-2) or 3 without `flow` is still read, run and saved as it is.

When changing the format, document the compatibility decision in the pull request. Optional additions can keep the number only if omission preserves behavior and older readers may safely ignore them. Older editors may still discard fields they do not recognize. Incompatible structures or execution semantics need a new format and a tested migration path.

The canvas writes it, an agent with the skill `codealta-factory` writes it, and it can be written by hand. `alta factory check <workflow>` names its faults, none when a run can start.

A run keeps the workflow as it was when the run started: its blocks and connections, its subflows, the presets its agents use, its scripts and the commands of its checks. A change to them holds for the runs that start afterwards; a run on its way, and a **Retry** in it, go on with what it started with. The run view of the canvas and `alta factory show` (`workflowChanged`) say when the workflow of a run on its way has changed; **Discard and start again…**, or `alta factory restart <run-id>`, cancels the run and starts the workflow as it is now, from the same source with the same task, inputs and folders of repositories. **Manipulate…** in that notice with **Migrate to it**, or `alta factory continue <run-id> --migrate`, goes on with the work instead: a new run with the workflow as it is now, in the worktree of the run, at the blocks where the run stood and with the results of its blocks (see [Continuing a run](operations.md#continuing-a-run)). Only the [model profiles](#model-profiles) are read when a block runs.

```json
{
  "version": 4,
  "displayName": "Fix and review",
  "worktree": true,
  "runsChecks": true,
  "blocks": [
    { "id": "implement", "type": "agent", "use": "implement" },
    { "id": "gates", "type": "flow", "flow": "quality-gates", "ports": ["pass", "fail"] },
    { "id": "review", "type": "agent", "use": "review" }
  ],
  "connections": [
    { "from": "start", "port": "next", "to": "implement" },
    { "from": "implement", "port": "next", "to": "gates" },
    { "from": "gates", "port": "fail", "to": "implement", "maxReturns": 4 },
    { "from": "gates", "port": "pass", "to": "review" },
    { "from": "review", "port": "rework", "to": "implement" },
    { "from": "review", "port": "pass", "to": "end" }
  ]
}
```

## Settings of a workflow

| Property | Meaning |
| --- | --- |
| `version` | Current format version: `4`. The Factory checks both the draft and the existing file before saving. A missing, ambiguous or unsupported version prevents saving and starting a run. Changing the number alone is not a migration. |
| `displayName` | The title in the canvas and the completion report. |
| `context` | What every agent of the workflow is told before its task, such as the rules of the repository. |
| `defaultModelProfile` | The [model profile](#model-profiles) of the agent blocks that choose no model of their own. |
| `worktree` | `true`: each run works in a git worktree of its own, at the commit of its target branch. Its agents, scripts and commands share it. |
| `maxReturns` | How often one connection may send work back before the run stops there (default `2`, `0` for no limit), counted across the runs that continue one another; a connection may say its own number. A person's **Retry** grants one more. See [Loops and their limit](#loops-and-their-limit). |
| `sources` | What a run may start from: `text`, `issue`, `pr`, `workItem`; any of them when it says nothing (**Starts from** in the canvas). A start of another source is refused, in the canvas, the CLI and automations. |
| `concurrencyKey` | Runs of one source with the same key never run at the same time (see [Concurrency keys](automations.md#concurrency-keys)). |
| `questionTag` | The label a question of an agent puts on the issue or pull request of the run until it is answered (default `needs-info`). |
| `questionsOnSource` | `false`: a question of an agent stays in CodeAlta (the canvas, its session, a notification) and is not put to the issue or pull request as a comment, nor labelled. By default it goes there too; see [Questions](#questions). |
| `runsChecks` | `true`: the workflow runs the checks of the work itself, and every agent is told not to run them (see [Agents](#agents)). |
| `inputs` | The named values a run starts with, such as a version (see [Inputs](#inputs)). |
| `repos` | Further repositories a run works in besides its own, each with a worktree of its own (see [Repositories](#repositories)). |
| `keepRuns` | Days a finished or cancelled run is kept (default `30`, `0` for good). |
| `keepWorktree` | `true`: a run that finished keeps its worktree, and its branch. |
| `keepSessions` | `true`: the sessions of the agents of a run that finished stay in the lists instead of being archived. |
| `layout` | Where the canvas draws the blocks, as `id: [x, y]`. The service does not read it; without it the canvas lays the blocks out by itself. |

What `keepRuns`, `keepWorktree` and `keepSessions` do is described in [The life of a run](operations.md#the-life-of-a-run).

## Blocks

Any entry in `blocks` can have a display title (`label`), a short `description` and an `appearance`, for example
`"appearance": {"width": 320, "height": 160, "color": "mint", "icon": "search"}`.
All are optional and affect only the canvas. Connections and placeholders still use `id`, and so does a run that continues another: a new `label` keeps the result of a block, a new `id` leaves it unless the person maps it (see [Continuing a run](operations.md#continuing-a-run)).
Give both dimensions in canvas pixels (minimum 144 by 60) or omit both for automatic sizing.
Colors are `blue`, `mint`, `violet`, `amber`, `rose` and `indigo`. Choose icons in **Appearance**.
Unknown colors and icons fall back to the block type.

| Type | Fields | Ports |
| --- | --- | --- |
| `agent` | `prompt`: the task; `use`: an [agent preset](#agent-presets), whose task `prompt` adds to; `ports`; `profile`: an agent prompt of CodeAlta; `modelProfile`, or `model` (`provider:model`), or `tier` (`quick`, `standard`, `complex`), each with an optional `reasoning`; `report`; `subSessions`; `source` and `reads` (see [What an agent reads](#what-an-agent-reads)) | `ports`, or the preset's, else `next`. The agent chooses |
| `checks` | **Quality gates.** `checks`: `[{ "name", "command" }]`, any command lines, run in order in the worktree of the run (or the project); `runAll: true` runs all of them after one failed; `repo`: a [further repository](#repositories) to run them in instead | `pass` when every check passes, else `fail`; the block `fail` leads to gets the output of the check that failed. A check that passed keeps the last lines of what it printed (up to 1,000 characters), for the blocks that [read](#what-an-agent-reads) the gate: let a check end with what it made, such as the folder of its evidence |
| `command` | `command`: a command line, run in the worktree of the run (or the project); `repo`: a [further repository](#repositories) to run it in instead | `pass` on exit code 0, else `fail` |
| `script` | `file`: a `.ts` or `.js` file in the folder of the workflow; `ports` | As the script names them (see [Scripts](#scripts)) |
| `wait` (Human decision) | `prompt`: what to decide; `shows` and `portDescriptions`: [what the person sees](#what-a-decision-shows); `decisionMode`: `manual` (default), `agent` with optional `decisionInstructions`, or `skip` with an explicit `skipPort` (see [Decisions](#decisions)) | `ports` |
| `git` | `args`: the arguments of `git`, run in the worktree of the run (or the project), with [placeholders](#placeholders); `repo`: a [further repository](#repositories) to run it in instead | `pass` on exit code 0, else `fail` |
| `github` | `args`: the arguments of the GitHub CLI `gh`, run like `git`; with `repo`, `gh` acts on the GitHub repository of that repository's `origin` | `pass` on exit code 0, else `fail` |
| `merge` (Merge pull request) | `pullRequest`: its number or address, such as `{publish.pullRequest}` or `{number}`; `head`: the approved commit, such as `{publish.head}` (GitHub refuses when the branch has moved past it); `method`: `merge` (default), `squash` or `rebase`; `deleteBranch`: `false` keeps the branch on GitHub; `timeout`: how long it waits for the checks, an hour by default; `repo`: a [further repository](#repositories) whose pull request it merges, as `gh` there reads it from `origin`. It waits for the checks of the pull request (for a while also when GitHub has not made them yet; a pull request that gets none merges), then merges with `gh`. Output: `pullRequest`, `head`, `mergeCommit`, `checks` (`passed` or `none`), `branchDeleted`; on `checks-failed` `failed` (name, state, link of each) and `summary`; on `refused` `reason` | `merged`, `checks-failed`, `refused`; only `merged` must be connected |
| `labels` | `add`, `remove`: labels of the issue or pull request of the run, on GitHub; both at once replace a label | `next`. A run without an issue or pull request goes on unchanged; when GitHub cannot be reached, the block fails and can be retried |
| `comment` | `body`: Markdown posted on the issue or pull request of the run, with placeholders; `marker`: optional, writes `<!-- factory:<marker> run=<id> -->` at its top, so that a later run finds it | `next`, as for `labels` |
| `flow` | `flow`: another [workflow](#subflows) (`<name>` or `shared/<name>`); `arguments`: child inputs; `ports`: its exits; optional `lock` and `timeout` | The `exit` blocks of the subflow |
| `exit` | `returns`: public results of this exit; its `id` is the port of the caller | none |
| `end` | `outcome`: `success` (the default), `stopped` or `failed`, what the run ended as (see [How a run ends](#how-a-run-ends)) | none |

**Which code passed?** In Git, each round of a Quality gates block records `revision.head` (the base commit, if any) and `revision.tree` (the Git tree of the files on disk). A private index and temporary object directory let the Factory include staged, unstaged and new non-ignored files without changing what is staged. This is Git content, not a byte-for-byte image of the build environment: Git filters apply, ignored build products are not included and submodules are represented by their commit. If the revision differs between checks or before and after a command, `revision.changed` is true and the gate takes `fail` even if every command exited with zero. Run formatters **before** the gate. A check that rewrites a tracked file or generates different unignored output each time will fail on every retry. Inspect `git status` and exclude only disposable, untracked build output in `.gitignore`. On a manual retry, the gate reuses a successful check only when its saved Git tree and HEAD still match. Outside a repository there is no `revision`, so all checks run again. Git must still be installed and on the service’s `PATH` to distinguish a project outside Git from an inaccessible repository.

On failure, `failureDetail` carries the first failed check's retained output (up to 7,600 characters, preserving tails from both stderr and stdout), or the snapshot error or gate summary if the check printed nothing.

**If the Git snapshot fails:** each snapshot has its own time limit (`timeout` of the block, otherwise one minute). The gate takes `fail` without claiming a checked tree and skips remaining commands even with `runAll`. If the command already ran, inspect its effects before retrying. Check worktree access, index conflicts and generated files. If **Retry** cannot verify a previous success, the run stays blocked until you fix the problem; cancelling the run interrupts the snapshot.

**Before merging**, when Quality gates have run for the same repository, give `merge.head` the full PR head SHA, available locally. The Factory compares that commit's tree with the latest relevant gate rounds for that repository. In a subflow graph this excludes unchosen alternatives and checks that can only follow the merge; a gate that a live parallel branch can still reach is required. A failed gate, missing or superseded proof, unknown head or different tree takes `checks-failed` before calling GitHub. Connect that port back through the checks, review and approval. A commit made after testing can pass if it has exactly the checked tree. GitHub still checks the head itself at merge time. This verifies the PR input, not the resulting merge commit. With no local gates for that repository the merge works as before.

**After an interruption**, a merge whose success was already verified in the journal resumes at `merged` with `checks: "recorded"`, even if the gate evidence has since changed. A definite refusal such as a merge conflict takes `refused` and permits a new attempt after a fix. An exit code of zero can mean that GitHub queued the merge; Factory checks the PR state before reporting it merged or deleting the branch. Without a recorded result that establishes what happened, it stops for [human review](operations.md#reviewing-uncertain-work), not `checks-failed` or another merge.

The merge output's `verification` records the head and tree, the gate ids, rounds and trees (`gates`), the transitions leading to the merge (`path`, including review and approval ports), and whether the local evidence matches (`matches`). Rounds in these fields start at zero. The path follows the recorded cause of each step back to the nearest gate for that repository; at a join it follows the triggering branch, not every parallel branch.

The command lines of `command` and `checks` blocks and of `cli.Run` run in `/bin/sh -c` on macOS and Linux and in `cmd.exe /c` on Windows, whatever shell you work in; `git` and `github` blocks start `git` and `gh` without a shell. The programs they call (`git`, `gh`, `dotnet`, `pnpm` …) must be on the `PATH` of CodeAlta, which starts the service.

A `command`, `checks`, `git` or `github` block may set `timeout`, in seconds or `hh:mm:ss`: past it the command and what it started are ended, and the block ends through `fail` with exit code 124 and the reason; in a Quality gates block it holds for each check. On an `agent` block it limits each turn of the agent: past it the session is no longer watched and the block fails, for a Retry; the time a person takes to answer a question does not count. Without it a command may run as long as it runs, which a run that no one watches, such as `gh pr checks --watch`, should not.

A block that runs something (command, checks, script, `git`, `github`, merge, agent) may set `lock`, a name such as `tests`: blocks of the project with the same lock run one after the other, also in different runs, and one that waits for it says so. See [One run at a time, and locks](automations.md#one-run-at-a-time-and-locks), also for the setting that lets a project run one run at a time.

A `command`, `checks`, `git`, `github` or `script` block may set `env`, the environment of its commands (see [Environment and secrets](#environment-and-secrets)).

### Ports and connections

- Every port of a block must lead somewhere, except `fail` of a `checks`, `command`, `git` or `github` block: one that fails with no `fail` connection stops the run with the reason, and keeps what it found.
- **The error port:** every block but `wait`, `end` and `exit` may connect the port `error`. A block that fails, or chooses a port without a connection, then goes on there instead of stopping the run; its output is `{ summary }` with the reason (and `port` and `output` for a port without a connection), and the agent it leads to is told that it handles that failure. A service that ended while a call was under way still stops the run, for a person to look at. In format 4 the `flow.error` connection belongs to the call, not to the child blocks.
- Optional `fromSide` and `toSide` on a connection fix the output and input on the canvas (`left`, `right`, `top` or `bottom`). Omit a side to let the editor choose it. With a side set, `fromOffset` or `toOffset` gives the fraction along the side (0–1, from the left or top). All branches of one output share its side and offset. Optional `waypoints` holds just the internal bends as `[[x, y], …]` in the same coordinates as `layout`. For example: `{"from":"review","port":"changes","to":"edit","fromSide":"left","fromOffset":0.4,"waypoints":[[230,130],[230,40]],"toSide":"right"}`. Omit drawing fields for automatic routing. They do not change what runs.
- Two connections from one port run both blocks at the same time. Where branches meet again at a block without `join`, the block waits while a block that leads straight to it still runs or waits, and then runs once. A branch that is further back (none of its blocks that lead to the block has begun) does not hold it: the block runs with what the other branch gave, and runs again when the longer branch reaches it, also while its first round is still open. `"join": "all"` makes a block wait for all its incoming branches, whatever their length: give it to a block that must run once with the results of all of them, such as a review after two builds that run side by side.
- `start` and `end` are reserved ids, `input` in a workflow with inputs, and `repos` in a workflow with repositories.
- A connection back to an earlier block makes a loop, such as `review.rework → implement`. Each time a block runs again is a round; how often a connection sends work back is [limited](#loops-and-their-limit).

### Loops and their limit

A loop that does not end by itself stops at a limit: `maxReturns` says how often **one connection** may send work back in a run (default `2`, `0` for no limit).

- **What counts:** a connection sends work back when it leads to a block that ran before the block it comes from, or to that block itself: `review.rework → implement`, or `gates.fail → implement`. The same rule counts the work that was sent back in [Insights](operations.md#counting-the-runs). In a run that [went on where another stood](operations.md#continuing-a-run), a block its token passed on the way there counts as one that ran before, and a round it carried over does not; a token a person put behind a block (`--from owner.rework`) crosses the connections of that port, and a crossing that sends work back counts as one. The blocks that follow in the loop, such as the checks after the reworked work, run again without counting, and so does a block that several connections lead to.
- **Each connection counts for itself.** With `gates.fail → implement` and `review.rework → implement`, the checks and the review may each send the work back twice by default.
- **A number of its own:** `"maxReturns"` on a connection replaces that of the workflow for it, such as `4` for checks that often need several attempts, or `0` where a person decides to send the work back. In the canvas: **Ports & connections** of the block the connection comes from.
- **Across continued runs:** a connection counts on in a run that continues another, from the last run of the chain that began at the start or the last reset of its port. `returns` of `alta factory show` gives each counter with its limit. A person counts a port anew at the counter of the connection on the graph of the run in the canvas, with `alta factory returns reset <run-id> <block>.<port>`, or `--reset <block>.<port>` when continuing (in the canvas, in the preview); the session of an agent cannot, as it would lift its own limit. Going on at the end of a connection, before its block (`--from implement`), crosses nothing and counts nothing.
- **At the limit** the block the connection leads to does not start, the run stops there and says which connection reached its limit and how often it sent the work back. **Retry** by a person grants one more, in the canvas or with `alta factory retry` in a terminal; the session of an agent is refused it, as a reset and continuing the run at that block, since it would lift its own limit one round at a time. A block that failed while it ran, or was interrupted, the session of an agent retries as anyone does.

### Format 2

A file with `"version": 2` has `maxRounds` instead: how often one **block** may run in a run (default `3`, `0` for no limit), whatever led to it. All the ways back to a block share that number, and a block that runs again as part of a loop counts too. Such a file is read, run and saved as it is, and the canvas shows its limit as **Round limit of a block**; `maxReturns` is a fault in it, as `maxRounds` is in format 3. A block at its round limit goes round once more by a person's **Retry**, as at the limit of a connection.

`alta factory migrate <name> --dry-run` previews both steps to format 4 (see [Workflow compatibility and migration](operations.md#workflow-compatibility-and-migration)). In the first step, `maxRounds: n` becomes `maxReturns: n - 1`, since the first run of a block is no return (`0` stays no limit; `1`, which let nothing come back, becomes `1`). The limit then holds for each way back rather than all of them together.

### Placeholders

`git` and `github` arguments and the `body` of a comment name values in braces. A name the workflow cannot have is a fault of the workflow, and so is a field that the type of a block, or the preset of an agent, does not give (`{build.output}` of a command, which has `exitCode`, `stdout` and `stderr`); one the run has no value for, such as `{number}` in a run without an issue or pull request, fails the block with the reason.

| Placeholder | Value |
| --- | --- |
| `{number}`, `{repo}`, `{url}` | The issue or pull request of the run: its number, `owner/name` and address |
| `{base}`, `{target}` | The commit the run started from, and its target branch |
| `{input.<name>}` | An [input](#inputs) of the run |
| `{repos.<name>.worktree}`, `{repos.<name>.target}`, `{repos.<name>.base}` | The worktree of a [further repository](#repositories), its target branch, and the commit the run pinned for it. A comment cannot name the worktree: a folder of this computer does not go to an issue |
| `{<block>.<field>}` | A field of the latest output of a block, such as `{review.findings}`, `{fetch-diff.stdout}` or `{publish.pullRequest}` |
| `{report}` | In a comment only: the completion report of the steps so far |

`{repo}` stays the `owner/name` of the issue or pull request of the run; the further repositories are `{repos.<name>.…}`.

`git` and `gh` run without a shell: their arguments are split into words as a shell splits them (`'…'` and `"…"` keep a word together), and a value goes into its word as it is, so that a branch name cannot run anything; a value that starts with `-` is refused, since it would be read as an option. Pipes, `&&` and redirection are not there: use a `command` block for those. `{"id": "fetch-diff", "type": "github", "args": "pr diff {number}"}` loads the diff of the pull request; `{"id": "mark", "type": "labels", "add": ["reviewing"], "remove": ["review"]}` marks it.

## Inputs

A workflow can name the values a run starts with, such as the version of a release:

![The Start a run dialog for the sample retrospective: beside the task it asks for the inputs the workflow names, Workflow and Days](img/factory-start-inputs-dark.webp)

```json
"inputs": [
  { "name": "version", "label": "Version", "required": true, "pattern": "\\d+\\.\\d+\\.\\d+" },
  { "name": "environment", "choices": ["staging", "production"], "default": "staging" }
]
```

- **Fields:** `name` (letters, digits, `-`, `_`), `label`, `description`, `required`, `pattern` (a regular expression the whole value matches), `choices`, `default`.
- **At the start:** the start dialog of the canvas has a field for each; `alta factory start --input version=1.2.0 --input environment=production` gives them, also from the script of an automation. A required input without a value, a value that does not fit, or a name the workflow does not have refuses the start. An optional input without a value is empty.
- **In the run:** `{input.version}` in arguments and comments, `INPUT_VERSION` in the environment of every command (the name in capitals, `-` as `_`), `run.Inputs` in scripts, a line of the prompt of every agent, and a section of the completion report. A run keeps the values it started with.
- **Not for secrets:** a run keeps its inputs and shows them. A token goes into the [environment](#environment-and-secrets) as a reference.

## Repositories

A run works in the repository of its project. A workflow can name further repositories, such as a service beside its plugin, or the packages of a release kept in repositories of their own:

```json
"repos": [
  { "name": "service", "label": "Service", "description": "The repository of the service.", "branch": "main" }
]
```

- **Fields:** `name` (letters, digits, `-`, `_`, starting with a letter; two names may not give the same variables, as `a-b` and `a_b` do), `label` and `description` for the start dialog, and `branch`, the target branch on `origin`; without it, the default branch `origin` names when the run starts. A workflow without `repos` runs as it always did.
- **Where it lies is given at the start**, not in `workflow.json`, which is part of the repository and may run on other computers: the start dialog of the canvas asks for each one, and offers what the latest run of the workflow used; `alta factory start --repo service=/src/service`, once per repository, takes a full path or the id or slug of a CodeAlta project, and `--repos` takes them as one JSON object, as the script of an automation gives them (`repos` beside `inputs`). `alta factory restart` starts again with the same folders.
- **A start is refused**, with the name of the repository, when its folder is not given, is not a full path, is not there or is no git repository, is the repository of the run, or is the same repository as another name; when a name is not the workflow's; and when its branch cannot be fetched from `origin`. Nothing is saved and nothing is made in any repository before all of them are pinned. A run that waits in line pins its repositories when it starts, and ends as `failed` with the name of one it cannot pin.
- **`repo` on a block:** `"repo": "service"` on a `command`, `checks`, `git`, `github` or `merge` block runs it in the worktree of that repository; in a script, `cli.Run(command, { repo: "service" })`. Without it the block works in the repository of the run.
- **The values:** `{repos.service.worktree}`, `{repos.service.target}` and `{repos.service.base}` in arguments, `pullRequest`, `head` and comments (but the worktree); `REPO_SERVICE_WORKTREE`, `REPO_SERVICE_TARGET` and `REPO_SERVICE_BASE` in the environment of every command (the name in capitals, `-` as `_`), which a block's `env` cannot set; `run.Repos.service` (`targetBranch`, `targetCommit`, `worktree`) in scripts.
- **The worktrees:** each repository gets one under the worktrees folder of the Factory (`~/.alta/factory/worktrees/<folder>-<run-id>-<name>`), on the branch `factory/<run-id>`, at the commit the run pinned. The first block that needs them makes them: one with `repo`, and any block that is given their folders, that is every command, check, `git`, `gh`, merge, script and agent. `wait`, `labels`, `comment` and `end` blocks make none. In the folder of the repository only `git fetch` of its branch and `git worktree add` run: its files and its checked-out branch stay as they are.
- **Agents** work in the repository of the run, as before. The first prompt of every agent session lists the further repositories with their target branch, pinned commit and worktree, and says that the agent may work there and that commits and pull requests there are the workflow's. An agent whose sandbox keeps it to its own folder can read those worktrees but not write there: let commands make the changes there, or give the agent a sandbox profile that allows the worktrees folder of the Factory.
- **Landing together** is not atomic: GitHub merges one pull request at a time. Let each repository get its pull request (a `github` block with `repo` and `pr create`), wait for the checks of all of them first (a `github` block per repository with `pr checks <number> --watch`), then merge each with a `merge` block with `repo`. When a later merge fails, the earlier ones stay merged; its `checks-failed` and `refused` ports decide what follows, such as a `wait` block where a person sets the repositories right. The Factory does not revert a merge.
- **What it does not do:** no agent session inside another repository, and no `repo` on an agent or script block; no folder in `workflow.json` or in the settings of the project; no target branch per start for a further repository; no clone (the repository must be on the computer, with an `origin`); no subflow that runs once per repository. `labels`, `comment` and the questions of agents stay with the issue or pull request of the run.
- **Failure, Retry and clean-up:** a run that fails or is cancelled keeps every worktree, and **Retry** goes on in the worktrees that are there. The worktrees go by the rules of the worktree of the run (see [The life of a run](operations.md#the-life-of-a-run)), each repository on its own.

## Environment and secrets

A `command`, `checks`, `git`, `github` or `script` block gives its commands variables of its own with `env`:

```json
{ "id": "publish", "type": "command", "command": "npm publish",
  "env": { "NODE_AUTH_TOKEN": "${secret:NPM_TOKEN}", "REGISTRY": "${var:NPM_REGISTRY}", "MODE": "release" } }
```

- **References, never values:** `${secret:NAME}`, `${var:NAME}` and `${env:NAME}` name the secrets, variables and environment of CodeAlta (**Settings > Secrets and environment**). Never write a secret into the workflow: `workflow.json` is part of the repository.
- **When the block runs**, the CodeAlta of the run puts the values in, as for a shell of the project: a secret limited to other projects, one for the host only, or one in a vault that is locked fails the block with the reason, and a **Retry** tries again.
- **Nothing is kept:** the service holds the values only while the command runs. What a command prints of a secret is blacked out (`***`) before its output is kept, and CodeAlta masks it in what its sessions show. An agent never gets the environment.
- `INPUT_` names are the inputs': a block's `env` cannot set them. Nor `REPO_<NAME>_` names of a repository of the workflow, which are the [repositories'](#repositories).

## How a run ends

A run that reaches `end` ended as `success`. An `end` block ends it as its `outcome` says: a workflow may have several, such as `stopped` after `approval.stop` and `failed` after a rollback. When parallel branches end differently, the run ended as the worst of them (`failed`, then `stopped`). The list of runs and the run show it beside `finished`, `alta factory show` gives it as `outcome`, the completion report names a `stopped` or `failed` one, and a run that ended as `failed` brings a notification, as one that stopped does.

## Subflows

Format 4 keeps a `flow` block in the caller's graph. The referenced graph is resolved separately, recursively, with its scripts and presets. New calls use that saved definition on start, retry and recovery. Formats 2 and 3 with `flow` require explicit migration before new starts, restarts or continuations into those definitions. Already-stored flat runs retain IDs such as `gates.build`, along with the old outputs, history and retry behavior.

- If the caller sets `"arguments": { "suite": "{input.suite}" }`, the child receives `suite` under its own `inputs` declaration. Check reports unknown names, missing required arguments and invalid literal values.
- A child's `exit` declares the public result at its port. `"returns": { "details": "{checks.checks}" }` keeps the JSON value of `checks.checks`; surrounding text makes it a string. An exit without `returns` publishes `{}`. `error` is reserved for technical failures, not an exit.
- Outside the call, `{gates.details}` and `reads: ["gates"]` refer to the public result. They cannot name the child's blocks. Inside the call, use local IDs: `{publish.head}` refers to the child's own `publish` step.
- Each child uses repositories declared by the root and names the ones it needs in its own definition. The root's restriction against putting questions on the source also applies to the child. Subflows nest up to five levels; cycles and locks inside an already locked call are invalid. A child started on its own still ends at its `exit`.

`"flow": "quality-gates"` takes the project's `quality-gates` and else the shared one; `"flow": "shared/quality-gates"` always the shared one (see [Shared workflows](samples.md#shared-workflows)).

## Agents

An agent block sends its prompt to a CodeAlta session: first a paragraph of the Factory, then the `context` of the workflow, the task of the block, and what the run is about: its task, its source with its comments, the base commit, and the latest outputs of the blocks done. Each of these sessions gets the label `factory`, which you can also use in a CodeAlta archive policy.

> [!TIP]
> In the Explorer, open the **⋯** menu beside the project and choose **Group sessions by labels**. Collapse the `factory` group to keep new agent sessions together in a single row. This groups sessions **within that project**, not projects in the space.

**What the Factory tells the agent.** That it works in a workflow of the CodeAlta Factory, which workflow, run, block and round, and that the workflow decides what happens before and after it: do its part, no more. The inspector of an agent block shows the paragraph.

**When the workflow runs the checks** (`runsChecks`, the switch **The workflow runs the checks** in its settings and in the inspector of a Quality gates block), every agent also gets the checks of its Quality gates blocks with their commands, or "its build, lint and test suites" when it has none of its own, such as a workflow that checks in a subflow. It is told not to run them, not even at the end to confirm, only the tests it writes or changes. That holds whichever way a run takes after the agent, since that is decided later. When `fail` of a Quality gates block leads back to the agent, it is told that it comes back with the output of the check that failed. So a project's `AGENTS.md` can list its gates for everyone, and a workflow still runs them once, in its own step.

**Why it runs.** Before the results of the run, the prompt says why the agent runs: when the port a person chose at a `wait` block leads to it, the note the person wrote ("A person chose 'rework' at the block 'approval', which leads to you, and wrote: …"); when the [error port](#ports-and-connections) of a block leads to it, that the block failed and why; in a later round, which block sent the work back with which port and what it gave, such as the findings of a review or the output of a check that failed. Only the last block that led to the agent counts; older notes and findings are in the results as history.

### What an agent reads

What a role needs differs: an implementer needs the acceptance criteria, the plan and the answers in the comments; a block that publishes, merges or sums up a decision needs to know what the source is, not its whole discussion.

- **`source`:** `full` (the default) gives the source with its text, labels and comments; `summary` only what it is and where: its kind, number, title, address, labels and branches. A preset can set it too (the sample `publish` does).
- **`reads`:** the local blocks whose latest result the agent reads, such as `["publish", "approval"]`. In format 4 a `flow` ID names just its public result. Without `reads` the agent reads the latest result of every finished block in its graph.
- **The results** come as one line each, the newest last, with the block, its round and the port it chose: `- review (round 2, rework): {…}`. For a result carried into a continued run, the line names the earlier run. A long text in a result keeps its end (8 KiB); all results together keep about 24 KiB, and what does not fit is left out from the oldest on and named. The result that is the reason the agent runs is in that reason and not repeated.
- `reads` and `source` also apply to a **Human decision**. For delegated acceptance, the direct inputs shown to the person are always included, with the same per-output display limit as in the canvas. `reads` selects additional results. Leave `source` at `full` when the requirement is in the issue body or comments.

### The result

The agent ends its turn with a fenced JSON block whose `port` chooses the way on; the other fields are the output of the block:

````text
The test reproduces the issue and the fix is minimal.
```json
{"port": "pass", "summary": "All acceptance criteria are met."}
```
````

- **The example** in the prompt is one valid object with the fields the preset declares (`outputs`), and the prompt says in which language to write what people read (`summary`, questions, text for comments): the language of the run, German or English; JSON keys and ports stay as they are.
- **A question:** an answer without a valid JSON block is a question for the person; the block waits in `asking` until a later turn ends with the JSON block (see [Questions](#questions)). A turn that ends while a command the agent started in the background still runs, or, without a JSON block, while a session it started still works, is no answer yet: the turn after it is read.
- **What the problem was:** when work goes back, both ends say so in one sentence, in `"problem"` of their JSON block. An agent with a port that leads back to an earlier block, such as `rework` of a review, is asked for what is wrong when it chooses that port, and for [why it comes back](#why-work-comes-back). An agent that runs because another block sent the work back, or because a block failed, is asked for what the problem actually was, now that it has dealt with it, and for `"fault"`, where it lay: `work` (in the work), `check` (the check or the review itself was wrong) or `environment` (the machine, or something outside the work). The [counts of the runs](operations.md#counting-the-runs) add up the faults per way back and show the sentences beside them: many faults in `check` or `environment` are a finding about the check, not about the work.
- **A verdict and numbers:** any block may put `"verdict"` (`good`, `acceptable` or `bad`) and `"metrics"` (an object of named numbers, such as `{"documents": 150, "rejected": 3}`) into its output, an agent in its JSON block and a script in what it exports. The Factory keeps them with the facts of the run and counts them; what they mean is the workflow's. A block that judges the result at the end of a workflow, on another model than the one that did the work or as a command that measures, is how a workflow says whether a run that passed every check was good.
- **One session per block:** when a loop comes back to the same agent block, its next prompt goes to the session it has.
- **Worktree:** with `"worktree": true`, the run works in a worktree of its own, at its pinned commit. The first block that needs it makes it: an agent through its session (branch `alta/…`), any other block through the Factory (branch `factory/<run-id>`, under `~/.alta/factory/worktrees/`). Later sessions and commands work in it. Its clean-up deletes a `factory/` branch that has no commit of its own. The worktrees of [further repositories](#repositories) come beside it, and the agent is told their folders.
- **Completion report (`report: true`):** the agent also gives `rootCause`, `fixLocation`, `changedFiles`, `checks`, `missingPrerequisites`, `upstreamFollowUp`, `committed` and `pushed`. The report lists every `summary`, the exit codes of commands, and the decisions of people.

### Why work comes back

An agent that sends work back also gives `"reasons"` in its JSON block, one entry for each finding. The Factory asks for them by itself; neither the workflow nor a preset has to.

```json
{"port": "rework", "summary": "…", "problem": "Returning a book twice is counted twice.", "reasons": [{"why": "unmet", "criterion": "AC-2"}, {"why": "untested"}]}
```

| `why` | The work comes back because | What prevents it |
| --- | --- | --- |
| `missing` | the requirement was written nowhere | a better specification |
| `unclear` | it was written, but could be read in more than one way | a better specification |
| `unmet` | it was clear, and the work does not meet it | an implementation that is given the requirement, or a check that shows it |
| `untested` | no test proves it, or a test does not check what its name says | better tests |
| `defect` | of a technical fault no requirement speaks of | a review, or a check once the fault repeats |

- **`criterion`** is the number of the acceptance criterion the finding is about. The sample preset `triage` numbers its criteria `AC-1`, `AC-2` and so on. It is shown in the run and not counted, since `AC-2` is another criterion in every run.
- **It is a judgement:** the agent that sent the work back decides, by what was written before the work. Read some of the findings before you change a workflow because of the counts.
- **What has none:** a failed check, a decision and a subflow that send work back give no reasons, and neither do runs from before the Factory asked. An entry with another `why` is left out.

[Insights](canvas.md) and [`alta factory stats`](operations.md#counting-the-runs) count the reasons per way back.

## Agent presets

An agent block used in many workflows, such as **Triage** or **Review**, is kept once as a preset and used with `"use"`. A preset is a Markdown file: simple front matter (`displayName`, `description`, `ports`, `outputs`, `profile`, `modelProfile` / `model` / `tier`, `reasoning`, `report`, `subSessions`, `source`; lists separated by commas) and the task of the agent as its text.

```markdown
---
displayName: Review
description: Reviews the diff in the worktree and passes it or sends it back with findings.
ports: pass, rework
outputs: findings
tier: standard
---
Review the diff in the worktree: is the behavior correct, do the tests prove it …
```

```json
{"id": "review", "type": "agent", "use": "review", "prompt": "Check against the acceptance criteria of the triage comment."}
```

- **Where presets lie:** `<project>/.alta/factory/agents/<name>.md`, or shared in `~/.alta/factory/agents/<name>.md`. `"use": "review"` looks in the project first, then in the shared ones; `"use": "shared/review"` only in the shared ones. A shared workflow finds its presets in the project that runs it.
- **What the block adds:** its `prompt` comes under the task of the preset ("Additionally for this workflow"); the fields of `outputs` are named once, in the example of the JSON block. What the block sets itself (`ports`, model, profile, `report` …) replaces the preset's.
- **Versions:** a run keeps every preset at the version it started with (`useVersion`); a change reaches new runs, in every workflow that uses the preset.
- **In the canvas:** the palette lists the presets beside the general **Agent** block. A block from a preset shows **PRESET** and its name, with **+** when the workflow adds instructions; its inspector opens the file of the preset or its whole task, and **Detach** makes the block an agent of its own with the task copied in. A missing or broken preset is a fault of the workflow.

## Decisions

A **Human decision** (`wait`) marks a choice the workflow author reserves for a person. The author can delegate it or choose a fixed path without removing the block or reconnecting its ports. The choice applies to new runs. Workflows of format 2 or 3 without `decisionMode` keep their manual behavior.

![The inspector of the approval block with the decision mode, the prompt and the settings of the summary](img/factory-editor-decision-dark.webp)

- **Manual** (`"decisionMode": "manual"` or omitted): a person chooses in the [canvas](canvas.md#answering-and-deciding) or with `alta factory decide <run-id> --block <id> --port <port> --note "…"`. They see the block's `prompt`, the latest outputs of its incoming blocks or [what the block shows](#what-a-decision-shows), a note field and one button per port. With `summarize: true` an agent prepares a brief while they decide. They need not wait for it. The optional `agentDecides: true` also permits an existing agent session to choose via the command; it does **not** start an agent.
- **Agent** (`"decisionMode": "agent"`): the Factory starts a separate acceptance session. It checks the actual result against the request, rather than just reviewing the code. Give the criteria in `prompt` and any additional instructions in `decisionInstructions`. The agent gets the task, source, inputs, incoming outputs and the ports with their destinations. It can inspect the run's worktree with its session permissions. It is instructed not to change anything; this is not a read-only sandbox. No separate summary runs.
- **Skip** (`"decisionMode": "skip"`): no session, summary or manual stop. Set `skipPort` to an existing connected port. The Factory never guesses which port means approval. Choosing a port that leads to a merge or release lets that action proceed without human inspection.

For the acceptance agent or a manual summary choose a `model` (`provider:model`), a `tier` or a `modelProfile`, or inherit the workflow default. For example:

```json
{
  "id": "approval", "type": "wait", "ports": ["approve", "rework", "stop"],
  "prompt": "Approve only if the checkout works for members and stays unavailable to guests.",
  "decisionMode": "agent", "modelProfile": "acceptance",
  "decisionInstructions": "Check the mobile layout too. Say what evidence you used."
}
```

The acceptance agent returns one JSON object such as `{"port":"rework","note":"The checkout button is hidden on mobile."}`. Its note goes to the next agent just like a person's note. If the agent needs help it returns `{"escalate":true,"note":"No mobile evidence available."}`. A failed turn or an invalid answer (including an unknown port or a missing reason) also hands **this round only** back to a person. Even `agentDecides: true` cannot authorize an agent to answer that escalation. The run keeps the reason in Events.

> [!TIP]
> To test a particular path, set **Skip** and choose its port in a test copy. To see which port an agent would choose, connect the ports to harmless end blocks in that copy and select **Agent**. This is a real decision, not a preview: the selected branch runs.

### What a decision shows

The result a person decides on often comes from an earlier block than the last one, such as release notes that a review checked afterwards. Name it in `shows`, and say in `portDescriptions` what follows from each port:

```json
{
  "id": "approval", "type": "wait", "ports": ["release", "rework", "stop"],
  "prompt": "Publish **v{input.version}** now?",
  "reads": ["gates", "notes", "audit"],
  "shows": ["audit.summary", "notes.tour"],
  "portDescriptions": {
    "release": "Tags v{input.version} and publishes the package. It cannot be taken back.",
    "rework": "Sends your note to the writer of the notes.",
    "stop": "Ends the run. Nothing is published."
  }
}
```

![A decision that shows what its workflow names: the question, one line for each result so far, the results in full, and beside each button what follows from it](img/factory-run-decision-dark.webp)

- **`shows`** lists blocks, or a field of the result of one as `<block>.<field>`. Each is shown in full, in this order, from the latest round of its block. A result that is not there, or whose latest round did not finish, is named as missing; an older one never takes its place.
- **The results so far** then stand in one line each, with their state and port, to open: those of `reads` and of the blocks that lead to the decision.
- **Pictures** on a line of their own in a shown Markdown text are drawn from the files of the run when they name a path in the repository, or an address of the GitHub repository of the project on `raw.githubusercontent.com`. So release notes show the pictures of a tag that is not there yet. PNG, JPEG, GIF and WebP up to 2 MB. Of any other picture the text shows its description.
- **`portDescriptions`** names ports of the block. An agent that decides (`"decisionMode": "agent"`) gets them with the destinations of the ports.
- **`{input.<name>}`** in `prompt` and `portDescriptions` is the value of an [input](#inputs) of the run. Other names in braces stay as they are.

The decision output keeps `port`, the optional `note` and the actor in `by`. A delegated choice has `by.kind: "delegated"` and the session id; a fixed choice has `by.kind: "skip"`. Both follow the same connections and loop limits as a manual choice. The report and Insights distinguish who decided.

## Questions

An agent asks when it needs an answer before it can go on. Where the question goes and how the answer comes back depends on the source of the run:

| Source | Where the question is | How to answer |
| --- | --- | --- |
| GitHub issue or pull request | In the canvas, in the session, and as a comment on the issue or pull request with the label of `questionTag` (default `needs-info`); with `"questionsOnSource": false` as for a work item | In the canvas; in the session; or on GitHub: remove the label, or write a comment with `/factory continue` on a line of its own |
| Work item, text | In the canvas and in the session, with a notification of CodeAlta | In the canvas, or in the session |
| Any, when the agent used `alta ask` | On a card in the session; the canvas shows its questions and choices | On the card: the canvas and `alta factory show` lead to the session |

- **On GitHub:** the comment starts with an invisible marker `<!-- factory:question run=<run-id> block=<block-id> -->`; the Factory finds its comments by the marker, not by their author. GitHub makes the label when it does not exist. Without `gh`, or when it is not signed in, the question stays in the session and the block says so.
- **The answer from GitHub:** while a block waits on a question there, the service looks every 3 minutes (`Factory__QuestionPoll`). The answer is every comment after the question by who opened the issue or pull request, or by someone who may triage the repository (the people GitHub lets remove the label); comments of others do not count, and neither does their `/factory continue`. On `/factory continue`, the Factory removes the label; `/factory continue <block>` goes on with the question of that block only, when several blocks ask at once.
- **The answer from the canvas or the session** goes to the agent's session as its next prompt (`alta factory answer <run-id> --block <id> --stdin` does the same). For a run from an issue or pull request, the label goes and the answer is copied there as a comment that says where it was given.
- **A card in the session:** agents are told to ask in their answer. One that puts its questions on a card of CodeAlta all the same (`alta ask`) is answered on that card alone, so that no second answer leaves it open: `alta factory answer` refuses, and the questions are not put to the issue or pull request.
- **The run goes on** in the same session and worktree. Every question of a block is kept with its answer, where and when it was given; the **Steps** tab and `alta factory show` list them.
- **Fresh comments:** before each agent block, the service reads the issue or pull request again, so a comment written during the run reaches the next agents. They are told that answered `factory:question` threads hold and that the latest `factory:plan` comment is the plan.
- **After a restart** open questions are not posted again, and the service goes on looking for answers.

## Model profiles

A model profile is a name on this computer for a model (`provider:model`) or a tier of CodeAlta (`quick`, `standard`, `complex`), each with an optional reasoning effort (`minimal`, `none`, `low`, `medium`, `high`, `xhigh`, `max`). Make them under **Model profiles** in the canvas or on the settings page, or with `alta factory models` (see [The CLI](operations.md#the-cli)).

![The model profiles of a computer beside the Editor: analyze, build, review and routine, each a tier of CodeAlta with its reasoning effort](img/factory-model-profiles-dark.webp)

- **One place to change a model:** every block and workflow that names the profile takes the new model from the next run.
- **Tiers fall back:** a block on a tier goes on with the next model of the tier when its provider fails (quota, outage).
- **Portable workflows:** `workflow.json` keeps only the name; a profile that does not exist on a computer is a fault of the workflow there.

An agent block names at most one of `modelProfile`, `model` and `tier`. The model of a block is, in this order:

1. what the block names: `model` or `tier` with its `reasoning`, or `modelProfile`;
2. for a block from a preset that names none, what the preset names;
3. `defaultModelProfile` of the workflow (of the subflow, for the agents inside it);
4. the default model of CodeAlta.

`agent.Work(prompt, { modelProfile, model, tier, reasoning })` in a script takes the same options.

## Scripts

A script block runs TypeScript or JavaScript in the Factory service and exports `result`, with the port and the output:

```ts
import * as cli from 'cli';
import * as agent from 'agent';

const r = await cli.Run("pnpm test");
const answer = await agent.Ask("Summarize the failure: " + r.stdout, { tier: "quick" });
export const result = { port: r.exitCode === 0 ? "pass" : "fail", output: { summary: answer.text } };
```

Saving a workflow writes the declarations of the modules to `modules.d.ts` and a `tsconfig.json` beside the workflow folders (`.alta/factory/workflows/` of the project, or `~/.alta/factory/workflows/` for a shared one); the canvas shows them under **Script API**. The methods are written in PascalCase (`cli.Run`); the fields of results read in camelCase or PascalCase (`r.exitCode` or `r.ExitCode`).

### `cli`

- `cli.Run(command, options?)` returns `{ exitCode, stdout, stderr }`. The command runs in the system shell (`/bin/sh -c`, or `cmd.exe /c`), with the `env` of the block and the inputs of the run, in the worktree of the run, which the Factory makes when no agent has made it yet; in a workflow without a worktree it runs in the project. `options`: `{ repo }` runs it in the worktree of that [further repository](#repositories); a name the run does not have fails the block.
- `stdout` and `stderr` keep their last 256 KiB.

### `agent`

- `agent.Work(prompt, options?)` starts or continues an agent session, reads its JSON block, and handles its questions like an agent block. `options`: `{ ports, profile, modelProfile, model, tier, reasoning, report, subSessions, name }`; calls with the same `name` share a session. Returns `{ port, output, text, session }`.
- `agent.Ask(prompt, options?)` asks one question in a session of its own, without ports. `options`: `{ profile, tier }`. Returns `{ text, needsInput }`.

### `run`

What the script knows of its run, to read:

| Property | Value |
| --- | --- |
| `run.Id`, `run.Task` | The id of the run and the task it started with |
| `run.Project`, `run.Directory` | The id of the CodeAlta project and its folder |
| `run.Worktree` | The worktree of the run, or `null` |
| `run.TargetBranch`, `run.TargetCommit` | The target branch and the commit the run started from, or `null` |
| `run.Source` | `{ kind, id, title, url, body, labels, comments }` with `kind` `text`, `workItem`, `issue` or `pr`, or `null` |
| `run.Inputs` | The values of the [inputs](#inputs) of the run, by name |
| `run.Repos` | The [further repositories](#repositories) of the run, by name: `{ targetBranch, targetCommit, worktree }`; their worktrees are made before the script starts |
| `run.Outputs` | The latest output by local block ID. Existing flat runs still use dotted IDs such as `gates.test`. |

### `source`

Comments and labels on the source of the run, whatever tracker it comes from:

```ts
import * as run from 'run';
import * as source from 'source';

const url = await source.Comment(run.Outputs.plan?.plan ?? '', { marker: 'plan' });
await source.UpdateTags({ add: ['plan-ready'], remove: ['planning'] });
export const result = { port: 'next', output: { summary: url ? `Plan posted: ${url}` : 'No source to post to' } };
```

- `source.Comment(body, { marker })` posts a comment, with `<!-- factory:<marker> run=<run-id> -->` at its top when a marker is given. Returns its address, or `null` for a run without an issue or pull request.
- `source.UpdateTags({ add, remove })` adds and removes labels. Returns whether it did.

### `factory`

What the Factory knows of the runs and workflows of the project of the run, for a workflow that looks at how the others do, such as the sample [`retrospective`](samples.md#the-workflows). It changes nothing and uses no model:

```ts
import * as run from 'run';
import * as factory from 'factory';

const stats = await factory.Stats({ workflow: run.Inputs.workflow, days: 30 });
const checked = await factory.Check(run.Inputs.workflow);
export const result = { port: checked.ok ? 'pass' : 'fail', output: { summary: `${stats.runs} runs`, faults: checked.faults } };
```

- `factory.Stats({ workflow, days })` returns the [counts of the runs](operations.md#counting-the-runs) of the project, for one workflow or all, over the runs that started in the last days (all that are kept without `days`): `{ days, runs, workflows: [{ workflow, counts, blocks, rework, checks, decisions, versions, groups, runIds }] }`.
- `factory.Check(workflow)` checks a workflow as a run would start it, as it is in the worktree of the run (in the project, for a run without a worktree), and returns `{ ok, faults, found }`; `found` is false when its files are not there, as for a workflow the repository does not hold. A block that follows an agent which changed a workflow in the worktree checks the change this way.

### Calls are recorded

`cli.Run`, `agent.Work`, `agent.Ask`, `source.Comment`, `source.UpdateTags`, `factory.Stats` and `factory.Check` are recorded. When the service restarts, a call that finished returns its recorded result, and an agent that works or asks is followed on; a `cli.Run`, `source.Comment` or `source.UpdateTags` that was under way is not run again by itself: the block stops until **Retry**. So a script must make the same calls in the same order for the same state; one that does otherwise stops with the reason.

**Retry** goes on from the failure: a call that succeeded keeps its result, so a comment that was posted is not posted again and an agent that answered is not asked again; the call that failed, and a `cli.Run` that ended with an exit code other than 0, run again. When the script would fail the same way on what it kept, such as an answer of an agent it refuses, **Run again from the start** in the step (`alta factory retry <run-id> --block <id> --from-start`) runs every call again.
