# Factory for CodeAlta

[![CI](https://github.com/cocoar-dev/codealta-factory/actions/workflows/ci.yml/badge.svg)](https://github.com/cocoar-dev/codealta-factory/actions/workflows/ci.yml)

The Factory builds and runs workflows of agents, checks and decisions in CodeAlta: from an issue to a merged pull request, a review of a pull request, or any other work that breaks down into repeatable steps. You draw a workflow on a canvas, start it on an issue, a pull request, a work item or a task of text, and follow each run as it goes; a person answers the questions of its agents and decides where the workflow asks.

![The Runs view of the Factory canvas: tiles count the runs that need you, run, failed and finished; one run of issue-to-merge asks a question, two wait for a decision, one runs its checks, and the finished runs below say what they cost, how often work was sent back and how their result was judged](docs/img/factory-runs-waiting-dark.webp)

## Why workflows, not only prompts

A factory made of agent prompts alone asks the agent to run the tests, to stay in scope and to open the pull request, and trusts it to. An agent can skip a step, report the tests as passed without running them, or spend a model's tokens on `git push`. The Factory puts what must happen into the workflow:

- **Checks that always run.** A Quality gates block runs the build, lint and tests of the project after the agent, in the worktree of the run, every time. The agent cannot skip it or report it done: the run goes on only through `pass`, and on `fail` the agent gets the output of the check that failed.
- **No tokens for plumbing.** Commands, `git` and `gh` steps, labels, comments and merging a pull request run as they are, without a model. Agents do what needs judgement (implementing, reviewing, writing for people), each on the tier its work needs.
- **A person decides where it matters.** A wait block holds the run until someone chooses, and the workflow, not the agent, says what comes next.

## How it works

Two parts work together:

- The **`factory` plugin** (`plugin/factory`) adds the **Factory** canvas, its page in the settings, the `alta factory` commands, a skill for agents and the script `factory/start` for automations. It supplies what belongs to CodeAlta: agent sessions with their git worktrees, work items, issues and pull requests, agent profiles and models.
- The **Factory service** (`service/Factory.Service`) runs the workflows, on Elsa with SQLite. It is one local process per computer, started by the plugin when it is needed, and goes on when CodeAlta closes; steps that need CodeAlta (agents, issues and pull requests) wait until it is back.

```mermaid
flowchart LR
  C["CodeAlta Desktop<br/>(factory plugin · canvas · alta factory)"] <-- "SignalR · 127.0.0.1:5187<br/>bearer token" --> S["Factory service<br/>(Elsa · SQLite · TS/JS scripts)"]
  C <--> A["CodeAlta sessions and worktrees"]
  C <--> G["Issues and pull requests (gh)"]
  U["CodeAlta automations"] -- "script factory/start" --> C
```

A workflow is a folder with a `workflow.json` and a file per script block, in a project (`.alta/factory/workflows/<name>/`) or shared by every project of the computer (`~/.alta/factory/workflows/<name>/`, named `shared/<name>`). Its blocks are agents, Quality gates, commands, scripts, decisions of a person, `git` and `gh` steps, labels and comments on the issue or pull request, and subflows.

## Getting started

1. **Install** the plugin and the service, then load the plugin in CodeAlta with `alta plugin reload factory` (or restart CodeAlta):

   ```sh
   dotnet tool install -g Cocoar.CodeAlta.Factory
   codealta-factory install
   ```

   [INSTALL.md](INSTALL.md) has the steps, for a person or for an agent to follow, and how to update and remove it.
2. **Install the samples** on **Settings › Extensions › Factory** under **Samples**, or with `alta factory samples install`: agent presets and six workflows to start from (see [Samples](docs/samples.md)).
3. **Adapt the checks:** open the **Factory** canvas of a project (`Ctrl+P` → "Open canvas: Factory"), choose `quality-gates` and put in the commands of your stack.
4. **Start a run:** choose `issue-triage`, click **Start run…**, choose **Free text** and describe a small change; it checks the change against the code and changes nothing. The run opens in the **Runs** view. From a GitHub issue it also posts a comment and adds a label.
5. **Let it start by itself:** in the settings of a workflow, **New automation…** makes a CodeAlta automation that starts it when an issue gets a label, or on a schedule (see [Automations](docs/automations.md)).

Or ask an agent: the plugin brings the skill `codealta-factory`, with which an agent in a session of a project builds and checks workflows, writes presets, adds automations, and starts and follows runs.

## Documentation

| Guide | Contents |
| --- | --- |
| [INSTALL.md](INSTALL.md) | Installing, updating and removing the plugin and the service, on macOS, Linux and Windows. |
| [The canvas](docs/canvas.md) | Building workflows in the Editor; following runs, answering questions and deciding in the Runs view. |
| [Workflow reference](docs/workflow-reference.md) | `workflow.json`: its settings, the blocks and their ports, placeholders, subflows, agents and what they are told, presets, decisions, questions, model profiles, and scripts. |
| [Automations](docs/automations.md) | Starting workflows when an issue or pull request gets a label, or on a schedule; labels and comments as steps; concurrency keys. |
| [Samples](docs/samples.md) | The sample workflows and presets, how they spend tokens, shared workflows with local overrides, and pull requests as sources. |
| [Operations](docs/operations.md) | The settings page, the service, files and environment variables, the life of a run and its clean-up, the CLI, restart and recovery, tests, and troubleshooting. |

> [!WARNING]
> Scripts, commands, `git` and `gh` steps run in the Factory service with the permissions of your user, outside the sandbox and the permission prompts of CodeAlta. Only agent blocks run in CodeAlta sessions under their rules. Read workflows from repositories you do not trust before you run them.

## Tests

```sh
./scripts/verify.sh
```

It checks the scripts of the canvas, runs its unit tests and runs `dotnet test service/Factory.slnx`. See [Operations](docs/operations.md#tests) for the tests and the smoke test in a real CodeAlta Desktop.

## License

BSD 2-Clause, the same license as [CodeAlta](https://github.com/CodeAlta/CodeAlta): see [license.txt](license.txt).
