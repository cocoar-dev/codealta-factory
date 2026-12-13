# Factory for CodeAlta

[![CI](https://github.com/cocoar-dev/codealta-factory/actions/workflows/ci.yml/badge.svg)](https://github.com/cocoar-dev/codealta-factory/actions/workflows/ci.yml)

Build a workflow in CodeAlta, then run it on an issue, a pull request, a work item or a task you describe. For example, an agent can implement a fix, Quality Gates can run your tests, and a reviewer can send the work back or ask you to approve the merge. Follow each step on the canvas.

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/img/factory-overview-light.webp">
  <img alt="The three views of the Factory canvas in one picture: the Editor with the graph of the workflow issue-to-merge, where you build the workflow; the Runs view in front, with a run that asks a question, two that wait for a decision, one that runs, and the finished ones with their cost and verdict; and Insights, with what the runs of a workflow cost and where work went back" src="docs/img/factory-overview-dark.webp">
</picture>

## Why workflows, not only prompts

A factory made of agent prompts alone asks the agent to run the tests, to stay in scope and to open the pull request, and trusts it to. An agent can skip a step, report the tests as passed without running them, or spend a model's tokens on `git push`. The Factory puts what must happen into the workflow:

- **Make checks part of the workflow.** A Quality Gates block runs your build, lint and test commands in the run’s worktree. The exit codes come from the commands, not the agent. Route `fail` back to the agent with the output it needs to fix the problem.
- **Merge what passed.** When local gates have run for the same repository, Factory compares the approved PR head’s Git tree with the latest round of each gate. Missing or mismatched evidence sends the run to `checks-failed` before any merge attempt. The [run report](docs/canvas.md#following-a-run) shows the comparison. This verifies the PR head, not the resulting merge commit.
- **No tokens for plumbing.** Commands, `git` and `gh` steps, labels, comments and merging a pull request run as they are, without a model. Agents do what needs judgement (implementing, reviewing, writing for people), each on the tier its work needs.
- **A person decides where it matters.** A wait block holds the run until someone chooses, and the workflow, not the agent, says what comes next.

## Draw the workflow your team will read

Give a block a title like “Review the fix” without changing its ID. Resize it, choose a color and icon, then drag a return path around the steps it would otherwise cross. Try a compact, horizontal or vertical layout. If you prefer your hand-drawn routes, **Undo** brings them back.

The [Editor](docs/canvas.md#building) keeps up to 100 changes in the current draft. Use the arrows beside the zoom controls or **Cmd/Ctrl+Z** and **Cmd/Ctrl+Shift+Z**. Visual changes don’t change what the workflow runs.

## It begins to learn from its runs

A run keeps what happened to it: where work was sent back and why, what a person had to do that the workflow did not plan, what each block cost, and how its result was judged. The **Insights** view counts that for the runs of a workflow, without a model:

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/img/factory-insights-light.webp">
  <img alt="The Insights view for issue-to-merge over 30 days: tiles for its runs, where work went back and where the agents saw the fault, each block with its first pass and its share of the cost, the checks and the decisions" src="docs/img/factory-insights-dark.webp">
</picture>

It shows which check fails, which block sends work back to which and what the agents said the problem was, and whether a version of the workflow does better than the one before it. This is where the Factory begins to learn from its own runs. For now it is an overview, and a person draws the conclusions: alone, with an agent that reads the counts and says what it would change, or with the sample workflow [retrospective](docs/samples.md#the-retrospective), which prepares the changes to a workflow and leaves the decision to a person. `alta factory stats` gives the same counts to scripts and agents (see [Counting the runs](docs/operations.md#counting-the-runs)).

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

A workflow is a folder with a `workflow.json` and a file per script block, in a project (`.alta/factory/workflows/<name>/`) or shared by every project of the computer (`~/.alta/factory/workflows/<name>/`, named `shared/<name>`). Its blocks are agents, Quality gates, commands, scripts, decisions of a person, `git` and `gh` steps, the merge of a pull request, labels and comments on the issue or pull request, and subflows. A run works in a worktree of the repository of its project; a workflow can name [further repositories](docs/workflow-reference.md#repositories), such as a service beside its plugin, each gets a worktree of its own in the run, and a block names the one it works in.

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

## Updating Factory

A dotted download arrow beside **Factory** opens **Settings › Extensions › Factory**. Nothing installs automatically. **Update now** checks the formats of saved project and shared workflows before you confirm installation. If a format is unsupported or cannot be verified, the update pauses. Factory never converts workflows as part of an update.

Coming from v0.2.0? [Use the manual update steps](INSTALL.md#updating). Finish runs waiting for merge approval first if possible: older gates did not record the Git evidence required for a merge.

## Documentation

| Guide | Contents |
| --- | --- |
| [INSTALL.md](INSTALL.md) | Installing, updating and removing the plugin and the service, on macOS, Linux and Windows. |
| [The canvas](docs/canvas.md) | Building workflows in the Editor; following runs, answering questions and deciding in the Runs view; what the runs of a workflow add up to in Insights. |
| [Workflow reference](docs/workflow-reference.md) | `workflow.json`: its settings, the blocks and their ports, placeholders, inputs, further repositories, environment and secrets, subflows, agents and what they are told, presets, decisions, questions, model profiles, and scripts. |
| [Automations](docs/automations.md) | Starting workflows when an issue or pull request gets a label, or on a schedule; labels and comments as steps; concurrency keys. |
| [Samples](docs/samples.md) | The sample workflows and presets, the retrospective on a workflow, how they spend tokens, shared workflows with local overrides, and pull requests as sources. |
| [Operations](docs/operations.md) | The settings page, the service, files and environment variables, the life of a run and its clean-up, what a run leaves behind and how the runs are counted, the CLI, restart and recovery, tests, the pictures of the docs, the release, and troubleshooting. |

> [!WARNING]
> Scripts, commands, `git` and `gh` steps run in the Factory service with the permissions of your user, outside the sandbox and the permission prompts of CodeAlta. Only agent blocks run in CodeAlta sessions under their rules. Read workflows from repositories you do not trust before you run them.

## Tests

```sh
./scripts/verify.sh
```

It checks the scripts of the canvas, runs its unit tests and runs `dotnet test service/Factory.slnx`. See [Operations](docs/operations.md#tests) for the tests and the smoke test in a real CodeAlta Desktop.

Release notes use pull request titles and the subjects of commits made directly on `main`: [AGENTS.md](AGENTS.md) says how to write a title, and what a change brings with it in the docs and their pictures.

## License

BSD 2-Clause, the same license as [CodeAlta](https://github.com/CodeAlta/CodeAlta): see [license.txt](license.txt).
