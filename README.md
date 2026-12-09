# Factory for CodeAlta

[![CI](https://github.com/cocoar-dev/codealta-factory/actions/workflows/ci.yml/badge.svg)](https://github.com/cocoar-dev/codealta-factory/actions/workflows/ci.yml)

Factory builds and runs workflows made of agent, script, command, subflow, and approval blocks — from issue to merge, or for any other work that can be broken down into repeatable steps.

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
| [Workflows, Examples & Script Modules](docs/workflows-and-examples.md) | Ready-to-use templates in `examples/`, cross-project `shared/` workflows with local subflow overrides, pull requests as run sources, global model profiles (aliases), and script modules (`cli`, `agent`, `run`, `source`). |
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

If the service is not running when the plugin connects, **the plugin starts it automatically** as a detached process (survives plugin reloads and CodeAlta restarts; logs go to `~/.alta/factory/service.log`). Set `FACTORY_AUTOSTART=0` to disable auto-start and run the service manually during development:

```sh
dotnet run --project service/Factory.Service
```

The service listens on `127.0.0.1:5187` and stores its files under `~/.alta/factory/`:

- `factory.db`: runs, block states, block outputs, recorded script/agent calls, trigger history, and global model profiles (SQLite).
- `service.json`: local URL, random bearer token, and process ID, readable only by your user (`0600` on Unix). Requests without the token or with a browser `Origin` header are rejected.
- `workflows/<name>/`: cross-project **shared workflows** (`shared/<name>`).

Use `FACTORY_PORT` for a custom port, `FACTORY_HOME` for a custom data directory, and `FACTORY_SERVICE_COMMAND` for a custom auto-start command. Run `/factory-status` in CodeAlta to check connection status.

## Building Workflows & Following Runs

A workflow is a folder in the repository (`.alta/factory/workflows/<name>/`) or a shared folder under `~/.alta/factory/workflows/<name>/` (`shared/<name>`), containing `workflow.json` plus one file per script block. Ready-to-use examples live in `examples/`: [issue-to-merge](examples/issue-to-merge/README.md), [feature-plan](examples/feature-plan/workflow.json), [feature-implement](examples/feature-implement/workflow.json), [pr-review](examples/pr-review/workflow.json), [quality-gates](examples/quality-gates/workflow.json), [review-lint](examples/review-lint/workflow.json), and [triggers.json](examples/triggers.json).

Open the **Factory** canvas for a project via Search (`Ctrl+P` → "Open canvas: Factory") or with `alta canvas open factory`.

- **Build & Manage:** Click **New workflow**, add blocks from the palette, and connect a block's output port to the next block's input (drag, or click output then input). The right panel edits the selected block, or workflow-level settings when nothing is selected. Workflows can be **renamed** (including moving between project-local and `shared/`) or **deleted** from the header.
- **Save:** Writes `workflow.json` even while validation errors remain, and displays them inline. For new script blocks, the service creates a starter `.ts`/`.js` file; **Open script** opens it in CodeAlta's editor.
- **Discard:** Reverts unsaved canvas edits back to the saved file.
- **External changes:** If `workflow.json` changed on disk since it was loaded, the canvas refuses to overwrite it silently and asks to **Reload** or **Overwrite**.
- **Triggers:** The **Triggers** panel edits `.alta/factory/triggers.json` with live validation (see [Triggers & Schedules](docs/triggers-and-schedules.md)).
- **Start & Clean Up:** Choose a source (free text, an open project work item, a GitHub issue number, or a pull request number), optionally set a target branch, and click **Start run**. The graph updates live as each block runs: waiting blocks offer port decision buttons, failed blocks offer **Retry**, and completed blocks show their output. Finished or cancelled runs let you **Remove worktree** (only when clean) or **Delete run** directly in the canvas.
- **Copy, Cut & Paste:** Select blocks and use Cmd/Ctrl+C, X, and V (or the header buttons). Connections between selected blocks and their relative layout are preserved. The clipboard persists across workflow switches, making it easy to move blocks between a workflow and a subflow (save after cutting before switching). Colliding IDs are suffixed (`lint-2`). Script blocks can only be pasted within their own workflow because their script file lives in its folder.
- **Move into a Subflow:** Multi-select blocks (Shift-drag or Cmd-click), enter a name, and click **Move into a subflow**. The selected blocks are saved as a new workflow and replaced by a `flow` block. Incoming edges must enter a single entry block; outgoing edges become `exit` blocks. Script blocks cannot be moved into a subflow yet.
- **Subflows:** A `flow` block runs another workflow; **Open subflow** opens it in the editor and **Back to …** returns. In run view, a `flow` block displays the most urgent inner state (e.g. `running · tests`). Clicking the block or its inspect icon opens the full subflow overlay with live inner states.
- **Follow Agents:** Every agent block provides **Open session**. When an agent asks a question, the block shows the question and CodeAlta sends a notification. For issue/PR runs, a direct link jumps to the posted question comment (see [Questions and Clarifications](#questions-and-clarifications)).
- **Completion Report:** Finished runs render a structured summary of all block outputs, including a copyable Markdown view.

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
alta factory triggers                                                         Configured triggers & schedules
alta factory show <run-id>
alta factory decide <run-id> --block approval --port approve --note "looks good"
alta factory retry <run-id> --block lint
alta factory cancel <run-id>                                                  Cancel an active run
alta factory cleanup <run-id>                                                 Remove a finished run's worktree
alta factory report <run-id>                                                  Completion report as Markdown
```

`--workflow` accepts a folder name, `projects/<project>/<name>`, or `shared/<name>`.

`start`, `list`, and `triggers` default to the calling session's project. Pass `--project` (project ID, slug, or path) to target another project with its workflows, `origin`, and issues/PRs.

A work item, issue, or pull request is read at start time and stored with the run; `--stdin` appends extra instructions. Starting the same workflow again for an already-active source returns the existing run (starting a *different* workflow on the same active source is rejected). Issues and pull requests resolve against the GitHub repository in `origin`; without `--target-branch`, issues default to the project's default branch and PRs default to the PR's base branch. The target branch is fetched from `origin` and its commit SHA is pinned for the run.

## Triggers & Schedules (`.alta/factory/triggers.json`)

A project can define in `.alta/factory/triggers.json` (or in the canvas **Triggers** panel) which tags or schedules trigger which workflow — independently of the underlying tracker (`github.issue`, `github.pr`, `schedule`). `questionTag` configures the clarification label (default `needs-info`). At most one active workflow runs per source at a time, and polling skips any source currently carrying `questionTag`. See [docs/triggers-and-schedules.md](docs/triggers-and-schedules.md) for the full reference and [examples/triggers.json](examples/triggers.json) for a starter file.

## Building Blocks

| Type | Fields | Ports |
| --- | --- | --- |
| `script` | `file`: a `.ts` or `.js` file inside the workflow folder; `ports`: allowed exit ports | As listed in `ports`; if omitted, inferred from outgoing connections |
| `agent` | `prompt`: task instructions; `ports`; `profile`: CodeAlta agent prompt; `modelProfile`, or directly `model` (`provider:model`) or `tier`, each with optional `reasoning`; `report`; `subSessions` | As listed in `ports`, else `next`. Chosen by the agent |
| `command` | `command`: shell command string executed in the run's worktree (or project directory) | `pass` on exit code 0, else `fail` |
| `wait` | `ports`: choices presented to a person | As listed in `ports` |
| `flow` | `flow`: name of another workflow run as a subflow (`<name>` or `shared/<name>`); `ports`: its exits | The `exit` blocks of the subflow |
| `exit` | none; the block `id` is the exit port name | none. Ends a subflow and continues from the matching port of the parent `flow` block |

Two connections from the same output port run both targets in parallel. `"join": "all"` makes a block wait for all incoming branches. `start` and `end` are reserved names. Every declared port must be connected.

> [!WARNING]
> Scripts and commands execute inside the Factory service process with your OS user permissions, outside CodeAlta's sandbox and permission prompts. Only agent blocks run inside CodeAlta sessions under their permission rules. Review workflows from untrusted repositories before running them.

Workflow-level properties in `workflow.json`:

| Property | Meaning |
| --- | --- |
| `displayName` | Display title in the canvas and completion report. |
| `context` | Shared instructions prepended to every agent block's prompt. |
| `defaultModelProfile` | Default global model profile for agent blocks that do not specify their own. |
| `worktree` | `true`: each run executes in its own git worktree. |
| `maxRounds` | Maximum number of times a block may run before pausing (default `3`, `0` for unlimited). Clicking **Retry** grants one additional round. |
| `layout` | Canvas block coordinates as `id: [x, y]`. Ignored by the service; if omitted, the canvas uses an automatic serpentine layout. |

### Subflows

Any workflow containing `exit` blocks can be used as a subflow (for example [quality-gates](examples/quality-gates/workflow.json) with exits `pass` and `fail`). When a run starts, the service expands all subflows inline:

- Inner block IDs are prefixed with the `flow` block ID: `build` inside `gates` becomes `gates.build`. That ID is used in run status, reports, `run.Outputs`, and `alta factory retry <run-id> --block gates.build`.
- Edges entering the `flow` block connect to the subflow's entry block(s); edges reaching an `exit` block continue along the matching outgoing port of the `flow` block.
- `worktree` and `maxRounds` are governed by the outer workflow. The subflow's `context` and `defaultModelProfile` apply to its own agent blocks.
- Subflows can be nested up to 5 levels deep; cycles are rejected by validation.
- Running instances keep a snapshot of their expanded definition: editing a subflow later does not affect runs already in progress.

When started standalone, a subflow finishes at its `exit` block as if it were `end`, and the report records the exit reached.

### Agents

An agent block dispatches its prompt to a CodeAlta session. The service prepends the workflow's `context` and appends the run context: task, source metadata/comments, base commit, and the latest outputs of completed blocks.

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
- **Worktree:** With `"worktree": true`, the first agent session creates the git worktree at the pinned target commit (or current project state). Subsequent sessions and commands reuse that worktree. Running a command before the first agent fails with an explicit error. The service does not auto-delete worktrees; clean them up with `alta factory cleanup <run-id>` or in the canvas.
- **Completion report (`report: true`):** Prompts the agent to include `rootCause`, `fixLocation`, `changedFiles`, `checks`, `missingPrerequisites`, `upstreamFollowUp`, `committed`, and `pushed`. The report also lists every `summary`, command exit code, and human decision.

### Questions and Clarifications

Where a question is posted and how answers are detected depends on the run's source:

| Source | Question posted | How to answer |
| --- | --- | --- |
| GitHub Issue / Pull Request | As a comment on the issue/PR with the configured `questionTag` (default `needs-info`), and in the session | Remove the label, or post a comment with `/factory continue` on its own line; or answer directly in the session |
| Work item, free text | In the session, with a CodeAlta notification | Answer in the session |

- **On GitHub:** The comment begins with an invisible marker `<!-- factory:question run=<run-id> block=<block-id> -->`. Factory identifies its own comments by marker rather than author. GitHub creates the label automatically if it does not exist. The plugin uses `gh`; if `gh` is unavailable or unauthenticated, the question remains in the session and the block notes this.
- **Answer detection:** While a block waits on a GitHub question, the service polls every 3 minutes (`Factory__QuestionPoll`, e.g. `00:00:30`). All non-marker comments posted after the question are collected as the answer. On `/factory continue`, Factory removes the label automatically.
- **Resuming:** The same run continues in the same worktree. The asking session receives the comments as its next turn (or is recreated with full context if deleted).
- **Answering in the session:** Removes the label on GitHub and mirrors the session answer as a comment on the issue/PR.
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
- **Service restart:** Active blocks resume automatically. Recorded `agent.Work`, `agent.Ask`, `cli.Run`, `source.Comment`, and `source.UpdateTags` calls that already finished return their cached result immediately; active or asking agents continue being watched. A `cli.Run` that was mid-flight when the service stopped is not blindly re-executed: the block pauses, and **Retry** (`alta factory retry`) replays just that call.
- **Script error:** Retrying a failed script block restarts it from the beginning.

Because completed calls are replayed from the log on restart, scripts must make deterministic calls in the same order for the same state; divergence stops the block with an explicit error.

## Tests

```sh
./scripts/verify.sh
```

The verification script checks all canvas JavaScript files (`plugin/factory/ui/*.js`), runs canvas unit tests (`plugin/factory/tests/*.mjs`), and executes `dotnet test service/Factory.slnx`:

- `Factory.Tests` tests the service against an in-memory transport (engine, blocks, agents, questions, subflows, shared workflows, triggers, examples, and restart recovery).
- `Factory.Plugin.Tests` loads the real `factory` plugin from source and connects it over SignalR to the real service, testing CLI commands, auto-start, agent session lifecycles, reloads, and the GitHub channel. It builds against the globally installed `codealta` dotnet tool (`CodeAltaHome` overrides the path).

## License

BSD 2-Clause, the same license as [CodeAlta](https://github.com/CodeAlta/CodeAlta): see [license.txt](license.txt).
