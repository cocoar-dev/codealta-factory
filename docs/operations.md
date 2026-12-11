# Operations

Installing is in [INSTALL.md](../INSTALL.md). This page covers what comes after: the settings page, the service, the life of a run, the CLI, restarts, tests and troubleshooting.

## The settings page

**Settings › Extensions › Factory** in CodeAlta, or **Factory settings…** in the **⋯** menu beside the workflow in the Editor of the canvas, is the page for the whole plugin, every project included:

- **Service:** whether it runs, its version against the plugin's, since when, what it is doing and where its data is; **Restart**, **Stop** and **Start**, **Open log** and **Open folder**. A version that differs from the plugin's is a service from before an update: **Restart** starts the one installed with the plugin. **Stop** holds until **Start**: the plugin does not start the service again by itself meanwhile.
- **Samples:** install presets, workflows and the automation, shared or into a project (see [Samples](samples.md#installing)).
- **Runs of every project:** how many each project has, how many need you, the oldest; **Open canvas** per project; **Clean up…** for all of them.
- **Model profiles:** the [model profiles](workflow-reference.md#model-profiles) of this computer.
- **Skill for agents:** whether the skill `codealta-factory` is there.

![The Factory page of the settings of CodeAlta: the service with its version, address and data, Restart, Stop, Open log and Open folder, and the samples to install](img/factory-settings-dark.webp)

`/factory-status` in a session says whether the plugin is connected to the service.

## The service

The Factory runs one service per computer, on `127.0.0.1:5187`. When the plugin loads and finds none running (`service.json` is missing, or the process it names is gone), it starts it as a process of its own, detached, so that it goes on through plugin reloads and when CodeAlta closes. While CodeAlta is closed, commands, checks and scripts go on; agents, questions, and the steps that read or write issues and pull requests wait until CodeAlta connects again.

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
| `factory.db` | The runs, their blocks, outputs and recorded calls, and the model profiles (SQLite). It is upgraded when the service starts. |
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
| `ALTA_PLUGINS` | `~/.alta/plugins` | `codealta-factory install` | The folder of the plugins of CodeAlta. |
| `CodeAltaHome` | the `codealta` tool | `Factory.Plugin.Tests` | Another CodeAlta to test the plugin against. |

## The life of a run

```mermaid
stateDiagram-v2
  [*] --> running
  running --> blocked: a block failed or reached its round limit
  blocked --> running: Retry
  running --> finished
  running --> cancelled: Cancel
  blocked --> cancelled: Cancel
  finished --> [*]: after keepRuns days, or Clean up
  cancelled --> [*]: after keepRuns days, or Clean up
```

- **Starting:** the Factory fetches the target branch of the run, and of each [further repository](workflow-reference.md#repositories) of its workflow, from `origin`, and pins their commits. A start whose repository cannot be pinned is refused with its name, and nothing is made in any repository.
- **Running:** a run waits in `running` while an agent asks or a decision waits; the Runs view counts it under **Need you**.
- **When it finishes,** its worktree goes at once, unless the workflow keeps it (`keepWorktree`) or the worktree has changes not committed. Its branch goes with it once the target branch on `origin` has its work, merged in any way, a squash merge too: merging the branch there would change nothing. A `factory/<run-id>` branch, which the Factory makes for a run whose first block that needs the worktree is no agent, also goes when it has no commit of its own. A branch with more work stays. The worktree of each further repository goes the same way, each on its own: one that git keeps stays, the others go, and the run stays in the list until it can go too. The sessions of its agents are archived with their history, unless the workflow keeps them (`keepSessions`); **Open session** in the run brings one back to read it.
- **When it fails or is cancelled,** it keeps its worktrees, those of its further repositories too, and its sessions, to retry and to see what happened; **Retry** goes on in the worktrees that are there. **Cancel** (`alta factory cancel <run-id>`) stops its commands and starts nothing more.
- **After `keepRuns` days** (30 unless the workflow says otherwise, `0` for good), a finished or cancelled run goes, with its worktree and its branch as above. The service checks when it starts and then every hour, with what the workflow file says now. A run with a worktree that has changes not committed stays.
- **By hand:** **Clean up…** in the Runs view (for the project) or on the settings page (for every project) removes the finished and cancelled runs that ended more than a number of days ago, by the same rules. In a run, **Remove worktree** (`alta factory cleanup <run-id>`) removes its worktrees, its own and those of its further repositories, each only when clean and with `git worktree remove` without `--force`; when git keeps one, the others still go, and the message names the repository that kept its worktree and why. The clean-up says the same for each run it kept. **Delete run** removes the run and its history.

Renaming or deleting a workflow does not touch its runs: each keeps the definition it started with.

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
alta factory answer <run-id> --block <id> --stdin                           Answer the question of a block
alta factory decide <run-id> --block approval --port merge --note "…"       Decide at a wait block
alta factory start --workflow release --input version=1.2.0 --stdin        With the inputs of the workflow
alta factory start --workflow release --repo service=/src/service --stdin   With the folder of a further repository (or a project: --repo service=my-service)
alta factory retry <run-id> --block gates.checks [--from-start]             Run a failed block again, from the failure or the start
alta factory cancel <run-id>
alta factory restart <run-id>                                               Cancel it and start the workflow as it is now, same source, task, inputs and repositories
alta factory cleanup <run-id>                                               Remove the worktrees of a finished run
alta factory report <run-id>                                                The completion report as Markdown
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
- `check` prints the name of the workflow, `ok` and its `faults`, and ends with 0 also when there are faults: read `ok`. `retry` takes the id of a block that failed, such as `gates.checks` for the Quality gates block inside the subflow `gates`.

## Restart and recovery

| What happens | What the Factory does |
| --- | --- |
| The plugin reloads, or CodeAlta restarts | The service goes on with the runs. When the plugin connects again, it finds the agent sessions at work by their title, and sends nothing twice. |
| The service restarts | The runs go on where they were. A call that finished returns what it returned, and an agent that works or asks is followed on. A command, comment or label change that was under way pauses its block until **Retry**, which repeats only that call. |
| A script fails | **Retry** starts it over. |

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

Before a release, run the smoke test of the canvas in a real CodeAlta Desktop:

```sh
./scripts/canvas-smoke.py            # --alta <path> for another build, --keep to keep its folders, --agent for a real agent
```

It installs this checkout into a throwaway CodeAlta profile with a service of its own (nothing of `~/.alta` is used), starts CodeAlta Desktop beside the one you use (the `alta` on the `PATH`; give `--alta` the one you use when that is another build, since an older CodeAlta checks automations differently), and drives the canvas through the MCP server of its window: it opens and connects, starts a run, decides at a wait block, reads the report and an output, adds blocks from presets, Git and GitHub, duplicates and deletes a workflow, creates an automation, starts a run with a further repository from the start dialog and reads it in the run, moves the canvas to a window of its own and back, cleans up runs, and opens the settings page. With `--agent`, a real agent (Claude Code, through the signed-in `claude` CLI) asks a question that is answered in the **Steps** tab, and its archived session is opened again; that costs a few cents. It prints a line per step and exits with 1 when a step fails.

## Release

A release is the tool `Cocoar.CodeAlta.Factory` on nuget.org and a GitHub release with its notes. **The tag is the version:** a tag `v<version>` on `main` releases that version, and nothing in the repository holds it. `FactoryVersion` in [`Contracts.cs`](../plugin/factory/Contracts.cs), which the plugin, the service and the package share, says `0.0.0-dev` there, the version of a build from a checkout; the release run writes the version of its tag into it before it packs.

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
| `/factory-status` says not connected | Read `~/.alta/factory/service.log` (**Open log** on the settings page; on Windows, start the service in a terminal as under [The service](#the-service)). Check that `dotnet` is on the `PATH` and that `codealta-factory install` ran without `--plugin-only`. With `FACTORY_AUTOSTART=0`, start the service yourself; after **Stop**, click **Start**. |
| `service.json` names a process that is gone | The plugin removes it before it starts the service. Without the start of the plugin, delete `~/.alta/factory/service.json`. |
| Port `5187` is taken | Another service runs, or another program has the port: choose one with `FACTORY_PORT`, or stop the process `service.json` names. |
| Questions, labels or comments on GitHub do nothing | `gh auth status`: the plugin uses `gh` for issues, pull requests, comments and labels. `git remote get-url origin` must be a GitHub repository. |
| An automation does not start the workflow | In the **Automations** tab of CodeAlta: is it on, and what does its last run say? The Factory refuses a start while another run holds the [concurrency key](automations.md#concurrency-keys). A label starts it again only after it was seen absent. |
| `alta factory check` names faults | Each names its block and how to fix it; the canvas shows the same in its list of problems. A missing preset, subflow or model profile is a fault on this computer only. |
| A start is refused for a repository | The message names it: give its folder (`--repo <name>=<full path or project>`, or the field in the start dialog), check that the folder is a git repository with an `origin` that has the branch of the workflow (or names a default branch), and that it is not the repository of the run or one already named. |
| A worktree or branch stays after a run | The run failed or was cancelled, the workflow keeps it (`keepWorktree`), the worktree has changes not committed, or the target branch on `origin` does not have the work of the branch yet. |
| `alta factory cleanup` refuses | The run is still active (cancel it or let it finish), or its worktree has changes not committed: commit or drop them, then try again. |
| One repository kept its worktree | The message of the clean-up names the repository and what git said, such as changes not committed in that worktree: commit or drop them there, then **Remove worktree** again. The other worktrees of the run went already. |
| `Factory.Plugin.Tests` does not find CodeAlta | Install the `codealta` dotnet tool, or run `CodeAltaHome=/path/to/codealta dotnet test service/Factory.slnx`. |
