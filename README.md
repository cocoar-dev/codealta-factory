# Factory for CodeAlta

[![CI](https://github.com/cocoar-dev/codealta-factory/actions/workflows/ci.yml/badge.svg)](https://github.com/cocoar-dev/codealta-factory/actions/workflows/ci.yml)

Factory builds and runs workflows made of agent, script, command, subflow, and approval blocks — from issue to merge, or for any other work that can be broken down into repeatable steps.

![The Runs view of the Factory canvas: tiles count the runs that need you, run, failed and finished; a release run waits for an approve or reject decision, finished issue runs are listed below](docs/img/factory-runs-waiting-dark.webp)

Two components work together:

- The **Factory service** (`service/Factory.Service`) executes workflows on top of Elsa. It runs as a single local background process per machine alongside CodeAlta.
- The **`factory` plugin** (`plugin/factory`) connects CodeAlta to the service: it supplies what belongs to CodeAlta (agent sessions with their git worktrees, work items, issues, pull requests, agent profiles, and models) and adds the **Factory** canvas plus the `alta factory` CLI commands.

```mermaid
flowchart LR
  C["CodeAlta Desktop<br/>(factory plugin · Canvas · alta factory)"] <-- "SignalR · 127.0.0.1:5187<br/>bearer token" --> S["Factory.Service<br/>(Elsa · SQLite · TS/JS scripts)"]
  C <--> A["CodeAlta Sessions & Worktrees"]
  C <--> G["Source Channel (gh: Issues / PRs)"]
```

## Prerequisites

- **CodeAlta Desktop** (plugin runtime)
- **.NET 10 SDK** (to build and run `Factory.Service`; `Factory.Plugin.Tests` additionally targets `.NET 11` against the installed `codealta` tool)
- **GitHub CLI (`gh`)** *(optional)* — required for GitHub issue/PR sources, question comments, and GitHub tag triggers
- **Node.js** *(optional)* — required only for running canvas syntax checks and unit tests via `./scripts/verify.sh`

## Documentation

| Guide | Contents |
| --- | --- |
| [Workflows, Examples & Script Modules](docs/workflows-and-examples.md) | The samples of the plugin in `plugin/factory/samples/`, cross-project `shared/` workflows with local subflow overrides, pull requests as run sources, global model profiles (aliases), and script modules (`cli`, `agent`, `run`, `source`). |
| [Triggers & Schedules](docs/triggers-and-schedules.md) | Reference for `.alta/factory/triggers.json`, source-agnostic tag routing, cron and interval schedules, question/conflict protection, and iterative planning. |
| [Operations, Management & Troubleshooting](docs/operations.md) | Installation, auto-start, environment variables, workflow/worktree/run management, restart recovery, tests/CI, and common issues. |

## Quick Start & Plugin Installation

```sh
./scripts/install-plugin.sh
```

The script copies `plugin/factory` to `~/.alta/plugins/factory` and publishes the **Factory service** to `~/.alta/factory/bin/` (pass `--plugin-only` to skip publishing the service). Then reload the plugin in a CodeAlta session:

```sh
alta plugin reload factory
```

**Settings › Extensions › Factory** in CodeAlta (also **Factory settings…** in the ⋯ menu of the canvas) is the page for the whole plugin: whether the service runs, with **Restart**, **Stop** and **Start**, its log and folder; **Samples** to install; the runs of every project with **Clean up…**; the model profiles; and the skill for agents. On a first start, install the samples there or with `alta factory samples install` (see [Samples](docs/workflows-and-examples.md#samples)).

The plugin brings the skill `codealta-factory`: with it an agent builds and checks workflows (`alta factory check <workflow>`), writes presets, adds triggers and automations, and starts and follows runs. Ask an agent in a session of a project, for example to build a workflow that triages an issue, implements it and opens a pull request.

If the service is not running when the plugin connects, **the plugin starts it automatically** as a detached process (survives plugin reloads and CodeAlta restarts; on macOS and Linux its output goes to `~/.alta/factory/service.log`). Set `FACTORY_AUTOSTART=0` to disable auto-start and run the service manually during development:

```sh
dotnet run --project service/Factory.Service
```

The service listens on `127.0.0.1:5187` and stores its files under `~/.alta/factory/`:

- `factory.db`: runs, block states, block outputs, recorded script/agent calls, trigger history, and global model profiles (SQLite).
- `service.json`: local URL, random bearer token, and process ID, readable only by your user (`0600` on Unix). Requests without the token or with a browser `Origin` header are rejected.
- `workflows/<name>/`: cross-project **shared workflows** (`shared/<name>`).

Use `FACTORY_PORT` for a custom port, `FACTORY_HOME` for a custom data directory, and `FACTORY_SERVICE_COMMAND` for a custom auto-start command. Run `/factory-status` in CodeAlta to check connection status.

## Building Workflows & Following Runs

A workflow is a folder in the repository (`.alta/factory/workflows/<name>/`) or a shared folder under `~/.alta/factory/workflows/<name>/` (`shared/<name>`), containing `workflow.json` plus one file per script block. The plugin brings samples to install (see [Samples](docs/workflows-and-examples.md#samples)): [issue-to-merge](plugin/factory/samples/workflows/issue-to-merge/README.md), [feature-plan](plugin/factory/samples/workflows/feature-plan/workflow.json), [feature-implement](plugin/factory/samples/workflows/feature-implement/workflow.json), [pr-review](plugin/factory/samples/workflows/pr-review/workflow.json), [quality-gates](plugin/factory/samples/workflows/quality-gates/workflow.json), [review-lint](plugin/factory/samples/workflows/review-lint/workflow.json), and [triggers.json](plugin/factory/samples/triggers.json).

Open the **Factory** canvas for a project via Search (`Ctrl+P` → "Open canvas: Factory") or with `alta canvas open factory`. Its header switches between two views: **Editor** builds workflows, **Runs** follows them.

![The Editor view: the palette of blocks and the outline on the left, the graph of the feature-implement workflow with its loops in lanes in the middle, the inspector of the selected review block from a preset on the right](docs/img/factory-editor-dark.webp)

- **Build & Manage:** Click **New workflow**, then drag blocks from the palette onto the board, or click one to add it after the selected block (joined to its first port that leads nowhere). The palette has groups that open and close, and a search that also finds templates: **Agents** (the general agent and the presets, each with its description and whether it comes from the project or is shared), **Steps**, **Git** (the repository of the run, whoever hosts it) and **GitHub** (labels, comments and the GitHub CLI on the issue or pull request of the run). Templates under a block add it filled in, such as *Replace a label* or *Diff against the base*. Connect a port to a block by dragging from its handle onto the block, by clicking the port and then the block, or in the inspector, where every port has a block to choose. The **Outline** lists `start`, the blocks in the order of `workflow.json`, and `end`, with the problems of each; a click selects one and brings it into view.
- **Reading the graph:** Each line is named after its port next to the handle it leaves, when its block has several ports. A line that leads back runs dashed and orange in a lane over the blocks, never behind them; a port that leads nowhere shows as a red stub with **+ port · connect**. The legend on the board explains the lines and the badge of a block that waits for all incoming branches.
- **Inspector:** The right panel edits the selected block: its id (click to rename), what it does, its preset with the start of its task, ports, outputs and version, the task or additional instructions, **Ports & connections**, its model, and rarer switches under **More**. With nothing selected it shows the workflow settings in groups (General, Agents, Runs, Triggers, Latest runs). The **⋯** menu beside the workflow in the bar renames it (including moving between project-local and `shared/`), duplicates it with its scripts, or deletes it.
- **Save:** Writes `workflow.json` even while problems remain. The bar counts them; its list names each with its block, and a click shows the block, whose inspector says how to fix it. Runs start only once the problems are fixed. For new script blocks, the service creates a starter `.ts`/`.js` file; **Open script** opens it in CodeAlta's editor.
- **Discard:** Reverts unsaved canvas edits back to the saved file.
- **External changes:** If `workflow.json` changed on disk since it was loaded, the canvas refuses to overwrite it silently and asks to **Reload** or **Overwrite**.
- **Triggers:** **Edit triggers…** in the workflow settings edits `.alta/factory/triggers.json` with live validation (see [Triggers & Schedules](docs/triggers-and-schedules.md)).
- **Start a run:** **Start run…** in the Editor starts the saved version of the workflow shown; **New run…** in the Runs view lets you choose the workflow. The dialog takes the task source (free text, a GitHub issue, a pull request, or a work item of the project), an optional target branch, and an optional [concurrency key](docs/triggers-and-schedules.md#concurrency-keys).
- **Runs at a glance:** The Runs view counts the runs that **need you** (an agent asks, a wait block waits for a decision, or a block failed), that run, failed, and finished; a tile filters the list. Search by task, issue, or run id, filter by workflow, and group by state, day, source, issue or PR, workflow, or concurrency key. Each row shows how the run was started (**Canvas**, **Trigger** with its rule, **Agent** for `alta factory start` in a session, whose **Details** open it, or **alta command** for one without a session: a terminal or the script of an automation), where it stands, and the action it needs: **Answer** (opens the question with an answer field), **Decide…** (opens what a wait block asks, with its basis and one button per port), **Retry**, or cancel.
- **Follow a run:** Click a run to open it: the graph updates live as each block runs, and the side panel has three tabs. **Steps** lists the steps, newest first, as short cards; a click on a block in the graph jumps to its step. **Answer…**, **Decide…**, **Read**, or **Show output** opens the step in a large dialog over the canvas, whose arrows go to the step before or after it: the questions of its agent with their answers, its result as Markdown or the output of its command as text (any output also as JSON), or what a person decides there, with the answer field or the decision at its foot. **View in session** opens the whole conversation of an agent. **Details** holds the task, source, base commit, worktree, and concurrency key, and lets you **Remove worktree** (only when clean) or **Delete run** once the run is finished or cancelled. **Report** shows the completion report.

![A run of the issue-to-merge workflow while its implement block runs: triage is done, the blocks still to come are dimmed, and the Steps tab lists the steps, newest first](docs/img/factory-run-running-dark.webp)

- **Copy, Cut & Paste:** Select blocks and use Cmd/Ctrl+C, X, and V (or the header buttons). Connections between selected blocks and their relative layout are preserved. The clipboard persists across workflow switches, making it easy to move blocks between a workflow and a subflow (save after cutting before switching). Colliding IDs are suffixed (`lint-2`). Script blocks can only be pasted within their own workflow because their script file lives in its folder.
- **Move into a Subflow:** Multi-select blocks (Shift-drag or Cmd-click), enter a name, and click **Move into a subflow**. The selected blocks are saved as a new workflow and replaced by a `flow` block. Incoming edges must enter a single entry block; outgoing edges become `exit` blocks. Script blocks cannot be moved into a subflow yet.
- **Subflows:** A `flow` block runs another workflow; **Open subflow** opens it in the editor and **Back to …** returns. In run view, a `flow` block displays the most urgent inner state (e.g. `running · tests`). Clicking the block or its inspect icon opens the full subflow overlay with live inner states.
- **Follow Agents:** When an agent asks a question, its step card shows it and CodeAlta sends a notification; **Answer…** opens the step with an answer field, so you answer without leaving the canvas (see [Questions and Clarifications](#questions-and-clarifications)). **View in session** opens the agent's whole conversation.
- **Completion Report:** The **Report** tab of a finished run renders a structured summary of all block outputs, including a Markdown view to copy.

## Running Workflows from the CLI

From a project session in CodeAlta:

```text
alta factory start --workflow review-lint --stdin                             Task via stdin
alta factory start --workflow bugfix --work-item h474                         From a CodeAlta work item
alta factory start --workflow issue-to-merge --issue 12 --target-branch develop
alta factory start --workflow pr-review --pr 42                               From a GitHub pull request
alta factory start --workflow shared/feature-plan --issue 12                  Cross-project shared workflow
alta factory list
alta factory start --workflow issue-to-merge --issue 1 --project my-app       In another project
alta factory list --project my-app
alta factory answer <run-id> --block <id> --stdin                            Answer the question of a block
alta factory triggers                                                         Configured triggers & schedules
alta factory show <run-id>
alta factory decide <run-id> --block approval --port approve --note "looks good"
alta factory retry <run-id> --block lint
alta factory cancel <run-id>                                                  Cancel an active run
alta factory cleanup <run-id>                                                 Remove a finished run's worktree
alta factory report <run-id>                                                  Completion report as Markdown
alta factory check feature                                                    Faults of a workflow, none when it can start
alta factory samples list                                                     The samples, and whether each is there
alta factory samples install --project my-app --automation                    Install samples into a project, with the automation
```

`--workflow` accepts a folder name, `projects/<project>/<name>`, or `shared/<name>`.

`start`, `list`, and `triggers` default to the calling session's project. Pass `--project` (project ID, slug, or path) to target another project with its workflows, `origin`, and issues/PRs.

A work item, issue, or pull request is read at start time and stored with the run. Use `--stdin` to give the task in place of the default task line ("Work on GitHub issue #…"); the work item, issue, or pull request stays attached to the run. Issues and pull requests resolve against the GitHub repository in `origin`. The branch defaults to the project's default branch for an issue and to the base branch for a PR. Factory fetches the branch from `origin` and pins its commit for the run.

A source has one active run by default. To run independent analyses on the same source, set `concurrencyKey` in the workflow or override it with `--concurrency-key`. [Concurrency and trigger behavior](docs/triggers-and-schedules.md#concurrency-keys)

## Triggers & Schedules (`.alta/factory/triggers.json`)

A project can define in `.alta/factory/triggers.json` (or in the canvas **Triggers** panel) which tags or schedules trigger which workflow. `questionTag` configures the clarification label (default `needs-info`). See [docs/triggers-and-schedules.md](docs/triggers-and-schedules.md) for the full reference and [triggers.json](plugin/factory/samples/triggers.json) of the samples for a starter file.

## Building Blocks

| Type | Fields | Ports |
| --- | --- | --- |
| `script` | `file`: a `.ts` or `.js` file inside the workflow folder; `ports`: allowed exit ports | As listed in `ports`; if omitted, inferred from outgoing connections |
| `agent` | `prompt`: task instructions; `use`: an [agent preset](#agent-presets) whose task `prompt` adds to; `ports`; `profile`: CodeAlta agent prompt; `modelProfile`, or directly `model` (`provider:model`) or `tier`, each with optional `reasoning`; `report`; `subSessions` | As listed in `ports` (or the preset's), else `next`. Chosen by the agent |
| `command` | `command`: shell command string executed in the run's worktree (or project directory) | `pass` on exit code 0, else `fail` |
| `wait` | `ports`: choices presented to a person; `prompt`: what the person decides (Markdown, shown with the decision); `summarize`: an agent sums up for the person what the decision is about (on for new wait blocks) | As listed in `ports` |
| `flow` | `flow`: name of another workflow run as a subflow (`<name>` or `shared/<name>`); `ports`: its exits | The `exit` blocks of the subflow |
| `exit` | none; the block `id` is the exit port name | none. Ends a subflow and continues from the matching port of the parent `flow` block |
| `checks` | **Quality gates.** `checks`: a list of `{ "name", "command" }`, each any command line, run in order in the run's worktree (or project directory); `runAll`: `true` runs all of them after one failed | `pass` when every check passes, else `fail`; the block `fail` leads to reads the output of the check that failed |
| `git` | `args`: the arguments of `git`, run in the run's worktree (or project directory), with [placeholders](#placeholders) | `pass` on exit code 0, else `fail` |
| `github` | `args`: the arguments of the GitHub CLI `gh`, run like `git`, with [placeholders](#placeholders) | `pass` on exit code 0, else `fail` |
| `labels` | `add`, `remove`: labels to add to and remove from the issue or pull request of the run, on GitHub; both at once replace a label | `next`. A run without an issue or pull request goes on unchanged; when GitHub cannot be reached, the block fails and can be retried |
| `comment` | `body`: Markdown posted on the issue or pull request of the run, with [placeholders](#placeholders); `marker`: optional, writes `<!-- factory:<marker> run=<id> -->` at its top so a later run finds it | `next`, as for `labels` |

Two connections from the same output port run both targets in parallel. `"join": "all"` makes a block wait for all incoming branches. `start` and `end` are reserved names. Every declared port must be connected, except `fail` of a `command`, `git`, `github` or `checks` block: one that fails with no `fail` connection stops the run with a reason, and keeps what it found.

### Placeholders

`git` and `github` arguments and the `body` of a comment name values in braces. The service fills them in when the block runs; a name the workflow cannot have is a fault of the workflow, and one the run has no value for (such as `{number}` in a run without an issue or pull request) fails the block with the reason.

| Placeholder | Value |
| --- | --- |
| `{number}`, `{repo}`, `{url}` | The issue or pull request of the run: its number, `owner/name` and address |
| `{base}`, `{target}` | The commit the run started from and its target branch |
| `{<block>.<field>}` | In a comment only: a field of the latest output of a block, such as `{review.findings}` or `{fetch-diff.stdout}` |
| `{report}` | In a comment only: the completion report of the steps done so far |

In arguments, a value with characters other than letters, digits and `._/:@%+=,-` is quoted for the shell, so a branch name cannot run anything. `{"id": "fetch-diff", "type": "github", "args": "pr diff {number}"}` loads the diff of the pull request; `{"id": "mark", "type": "labels", "add": ["reviewing"], "remove": ["review"]}` marks it.

> [!WARNING]
> Scripts, commands, `git` and `gh` execute inside the Factory service process with your OS user permissions, outside CodeAlta's sandbox and permission prompts. Only agent blocks run inside CodeAlta sessions under their permission rules. Review workflows from untrusted repositories before running them.

Workflow-level properties in `workflow.json`:

| Property | Meaning |
| --- | --- |
| `displayName` | Display title in the canvas and completion report. |
| `context` | Shared instructions prepended to every agent block's prompt. |
| `defaultModelProfile` | Default global model profile for agent blocks that do not specify their own. |
| `worktree` | `true`: each run executes in its own git worktree. |
| `maxRounds` | Maximum number of times a block may run before pausing (default `3`, `0` for unlimited). Clicking **Retry** grants one additional round. |
| `keepRuns` | Days a finished or cancelled run is kept before the service removes it with its worktree (default `30`, `0` keeps runs for good). A run whose worktree has changes not committed stays. The service checks once when it starts and then every hour, with what the workflow file says now. |
| `keepWorktree` | `true`: a run that finished keeps its worktree. Without it the worktree is removed as soon as the run finishes, unless it has changes not committed; its branch stays. A run that failed or was cancelled keeps its worktree until `keepRuns` is over. |
| `keepSessions` | `true`: the sessions of the agents of a run that finished stay in the lists. Without it they are archived with their history, and **Open session** in the run brings one back to read it. A run that failed or was cancelled leaves them in the lists. |
| `runsChecks` | `true`: the workflow runs the checks of the work itself, and every agent is told not to run them (see [Agents](#agents)). |
| `layout` | Canvas block coordinates as `id: [x, y]`. Ignored by the service; if omitted, the canvas uses an automatic serpentine layout. |

### Subflows

Any workflow containing `exit` blocks can be used as a subflow (for example [quality-gates](plugin/factory/samples/workflows/quality-gates/workflow.json) with exits `pass` and `fail`). When a run starts, the service expands all subflows inline:

- Inner block IDs are prefixed with the `flow` block ID: `build` inside `gates` becomes `gates.build`. That ID is used in run status, reports, `run.Outputs`, and `alta factory retry <run-id> --block gates.build`.
- Edges entering the `flow` block connect to the subflow's entry block(s); edges reaching an `exit` block continue along the matching outgoing port of the `flow` block.
- `worktree`, `maxRounds` and `runsChecks` are governed by the outer workflow: with `runsChecks` there, the agents inside the subflow are told too, and the checks of its Quality gates blocks are named; a subflow's own `runsChecks` counts only where it runs as a workflow of its own. The subflow's `context` and `defaultModelProfile` apply to its own agent blocks.
- Subflows can be nested up to 5 levels deep; cycles are rejected by validation.
- Running instances keep a snapshot of their expanded definition: editing a subflow later does not affect runs already in progress.

When started standalone, a subflow finishes at its `exit` block as if it were `end`, and the report records the exit reached.

### Agents

An agent block dispatches its prompt to a CodeAlta session. The service starts it with a short paragraph of the Factory, then the workflow's `context`, the task of the block, and the run context: task, source metadata/comments, base commit, and the latest outputs of completed blocks. Every such session gets the session label `factory` (made once, for every space), so the window groups them and an archive policy of CodeAlta can name them.

The paragraph of the Factory tells the agent that it works in a workflow of the CodeAlta Factory, which workflow, run, block and round, and that the workflow decides what happens before and after it. When the workflow says that it runs the checks of the work itself (`runsChecks`, the switch **The workflow runs the checks** in its settings and in the inspector of a Quality gates block), every agent also gets the checks of its Quality gates blocks with their commands, or the build, lint and test suites in general when it has none, such as a workflow that checks in a subflow; it is told not to run them, not even at the end to confirm, only the tests it writes or changes. That is the workflow's word and holds whichever way a run takes after the agent, since that is decided later. The workflow a run starts says it for the whole run, subflows included (see [Subflows](#subflows)); the inspector shows the paragraph from the workflow that is open, without the checks inside its subflows. When `fail` of a Quality gates block leads back to the agent, it is told that it comes back with the output of the check that failed. The inspector of an agent block shows the paragraph. So a project's `AGENTS.md` can list its gates for everyone, and a workflow still runs them once, in its own step.

The agent ends its turn with a fenced JSON block whose `port` chooses the outgoing edge; the remaining fields become the block's output:

````text
The test reproduces the issue and the fix is minimal.
```json
{"port": "pass", "summary": "All acceptance criteria satisfied"}
```
````

- **Questions:** An answer without a valid result block is treated as a question for the user. The block enters `asking` until a later turn returns the JSON block (see [Questions and Clarifications](#questions-and-clarifications)).
- **One session per block:** If a loop sends execution back to the same agent block, the follow-up prompt goes to its existing session.
- **Model profiles:** A model profile is a global alias stored on this machine (configured under **Model profiles** in the canvas) mapping a name to a `provider:model` or CodeAlta tier with optional reasoning effort. See [Model Profiles](docs/workflows-and-examples.md#model-profiles-global-model-aliases).
- **Worktree:** With `"worktree": true`, the first agent session creates the git worktree at the pinned target commit (or current project state). Subsequent sessions and commands reuse that worktree. Running a command before the first agent fails with an explicit error. A run that is past the days its workflow keeps runs (`keepRuns`, 30 by default) is removed with its worktree, unless the worktree has changes not committed; before that, remove a worktree with `alta factory cleanup <run-id>` or in the canvas. **Clean up…** in the list of runs removes the finished and cancelled runs that ended more than a number of days ago at once, with the same rule for worktrees.
- **Completion report (`report: true`):** Prompts the agent to include `rootCause`, `fixLocation`, `changedFiles`, `checks`, `missingPrerequisites`, `upstreamFollowUp`, `committed`, and `pushed`. The report also lists every `summary`, command exit code, and human decision.

### Agent Presets

A special agent block, such as **Triage** or **Review**, is kept once as a preset and used in any workflow with `"use"`. A preset is a Markdown file: simple front matter (`displayName`, `description`, `ports`, `outputs`, `profile`, `modelProfile` / `model` / `tier`, `reasoning`, `report`, `subSessions`; lists separated by commas) and the task of the agent as its text.

```markdown
---
displayName: Review
description: Reviews the diff in the worktree and passes it or sends it back with findings.
ports: pass, rework
outputs: findings
---
Review the diff in the worktree: is the behavior correct, do the tests prove it …
```

```json
{"id": "review", "type": "agent", "use": "review", "prompt": "Check against the acceptance criteria from `triage`."}
```

- **Where presets live:** `<project>/.alta/factory/agents/<name>.md`, or shared on this machine in `$FACTORY_HOME/agents/<name>.md` (`~/.alta/factory/agents/`). `"use": "review"` looks in the project first, then shared; `"use": "shared/review"` only shared.
- **What the block adds:** Its `prompt` is added under the task of the preset ("Additionally for this workflow"); the fields of `outputs` are named as fields of the result block. What the block sets itself (`ports`, model, profile, `report`, …) goes before the preset.
- **Versions:** A run keeps every preset at the version it started with (shown with the step as `useVersion`); a change of a preset reaches only new runs, in every workflow that uses it.
- **In the canvas:** The palette lists the presets with the general **Agent** block, which stays for agents with a task of their own. A block from a preset shows **PRESET** and its name, with **+** when the workflow adds instructions. Its inspector shows the start of the task, the ports, outputs and version of the preset, opens its file or the whole task, takes additional instructions, and can **Detach** the block into an agent block of its own; a port added or removed there applies to this block only. A missing or broken preset is a fault of the workflow.
- **Samples:** [the presets of the samples](plugin/factory/samples/agents) are `triage`, `plan`, `implement`, `review`, `publish` and `summarize`, used by the sample workflows; install them on the settings page or with `alta factory samples install --presets`.

### Questions and Clarifications

Where a question is posted and how answers are detected depends on the run's source:

| Source | Question posted | How to answer |
| --- | --- | --- |
| GitHub Issue / Pull Request | In the canvas, as a comment on the issue/PR with the configured `questionTag` (default `needs-info`), and in the session | In the canvas; or remove the label, or post a comment with `/factory continue` on its own line; or answer in the session |
| Work item, free text | In the canvas and in the session, with a CodeAlta notification | In the canvas, or in the session |

- **On GitHub:** The comment begins with an invisible marker `<!-- factory:question run=<run-id> block=<block-id> -->`. Factory identifies its own comments by marker rather than author. GitHub creates the label automatically if it does not exist. The plugin uses `gh`; if `gh` is unavailable or unauthenticated, the question remains in the session and the block notes this.
- **Answer detection:** While a block waits on a GitHub question, the service polls every 3 minutes (`Factory__QuestionPoll`, e.g. `00:00:30`). All non-marker comments posted after the question are collected as the answer. On `/factory continue`, Factory removes the label automatically.
- **Resuming:** The same run continues in the same worktree. The asking session receives the comments as its next turn (or is recreated with full context if deleted).
- **Answering in the canvas or the session:** The answer field of the step (opened with **Answer…** on its card or **Answer** in the list of runs, or `alta factory answer <run-id> --block <id> --stdin`) sends the answer to the agent's session as its next prompt. For an issue/PR run, an answer in the canvas or the session removes the label on GitHub and is copied there as a comment that says where it was given.
- **The record:** Every question of a block is kept with its answer, where it was given (issue/PR, session, or canvas), and when; the **Steps** tab and `alta factory show` list them.
- **Fresh source context:** Before every agent block runs, the service refreshes the issue/PR and its comments. Comments added mid-run are visible to subsequent agents, and agents are instructed to respect previously answered `factory:question` threads and the latest `factory:plan` comment.
- **Across restarts:** Open questions are not re-posted on service restart and polling continues automatically.

### Scripts

A script block exports `result` with the chosen `port` and `output`:

```ts
import * as cli from 'cli';
import * as agent from 'agent';
import * as run from 'run';

const r = await cli.Run("pnpm test");
const answer = await agent.Ask("Summarize the failure: " + r.stdout, { tier: "quick" });
export const result = { port: r.exitCode === 0 ? "pass" : "fail", output: { summary: answer.text } };
```

Modules are backed by C# classes; methods use PascalCase (`cli.Run`, `agent.Ask`), while result fields can be read in either camelCase or PascalCase (`r.exitCode` or `r.ExitCode`). Full module reference and `source` examples live in [docs/workflows-and-examples.md](docs/workflows-and-examples.md#script-modules-in-detail).

| Module | Summary |
| --- | --- |
| `cli` | `Run(command)` returns `{ exitCode, stdout, stderr }` |
| `agent` | `Work(prompt, options)` runs a full agent turn with ports, model/profile selection, and question handling; `Ask(prompt, { profile, tier })` asks a single question in its own session |
| `run` | Read-only run metadata: `Id`, `Task`, `Project`, `Directory`, `Source`, `TargetBranch`, `TargetCommit`, `Worktree`, and `Outputs` |
| `source` | Tracker-agnostic source actions: `Comment(body, { marker })` and `UpdateTags({ add, remove })` |

### TypeScript Definitions for Scripts

On save, the service generates `.alta/factory/workflows/modules.d.ts` and `tsconfig.json` directly from the running service's C# module definitions. The canvas displays the same declarations under **Modules** when no block is selected.

## Restart & Recovery Behavior

- **CodeAlta or plugin reload:** Workflows keep running in the service. On reconnect, the plugin rediscovers active agent sessions by title and never duplicates sessions or prompts.
- **Service restart:** Active blocks resume automatically. Recorded `agent.Work`, `agent.Ask`, `cli.Run`, `source.Comment`, and `source.UpdateTags` calls that already finished return their cached result immediately; active or asking agents continue being watched. A `cli.Run`, `source.Comment`, or `source.UpdateTags` call that was mid-flight when the service stopped is not blindly re-executed: the block pauses, and **Retry** (`alta factory retry`) replays just that call.
- **Script error:** Retrying a failed script block restarts it from the beginning.

Because completed calls are replayed from the log on restart, scripts must make deterministic calls in the same order for the same state; divergence stops the block with an explicit error.

## Tests

```sh
./scripts/verify.sh
```

The verification script checks all canvas JavaScript files (`plugin/factory/ui/*.js`), runs canvas unit tests (`plugin/factory/tests/*.mjs`), and executes `dotnet test service/Factory.slnx`:

- `Factory.Tests` tests the service against an in-memory transport (engine, blocks, agents, questions, subflows, shared workflows, triggers, samples, and restart recovery).
- `Factory.Plugin.Tests` loads the real `factory` plugin from source and connects it over SignalR to the real service, testing CLI commands, auto-start, agent session lifecycles, reloads, and the GitHub channel. It builds against the globally installed `codealta` dotnet tool (`CodeAltaHome` overrides the path).

## License

BSD 2-Clause, the same license as [CodeAlta](https://github.com/CodeAlta/CodeAlta): see [license.txt](license.txt).
