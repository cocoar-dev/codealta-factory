# Operations, Management & Troubleshooting

This guide covers installation, auto-start mechanics, configuration variables, day-to-day run management, testing/CI, and common issues.

## Installation & Upgrades

```sh
./scripts/install-plugin.sh
```

The script performs two steps:

1. Syncs `plugin/factory/` to `~/.alta/plugins/factory/` (excluding `tests/`; override destination with `ALTA_PLUGINS`).
2. Publishes `service/Factory.Service` in Release mode to `~/.alta/factory/bin/` (override base directory with `FACTORY_HOME`). Pass `--plugin-only` to copy only the plugin.

Then reload the plugin in a CodeAlta session:

```sh
alta plugin reload factory
```

Check connection status anytime with the `/factory-status` prompt command in CodeAlta.

## Service Auto-Start

Factory runs **one** local service per machine (`127.0.0.1:5187`). Whenever the plugin loads and cannot reach a running service (`service.json` is missing or its recorded `processId` is dead), it launches the service as a detached background process (`nohup` on macOS/Linux, windowless on Windows). The service survives plugin reloads and CodeAlta restarts.

### Auto-Start Resolution Order

1. `FACTORY_SERVICE_COMMAND` (if set — executed via `/bin/sh -c` or `cmd.exe /c`)
2. `dotnet ~/.alta/factory/bin/Factory.Service.dll` (default after `./scripts/install-plugin.sh`)
3. Native executable `~/.alta/factory/bin/Factory.Service` (or `.exe` on Windows)
4. Development fallback `dotnet run --project service/Factory.Service/Factory.Service.csproj` when loaded directly from a checkout

### Restarting the Service

**Settings › Extensions › Factory** shows whether the service runs, its version against the plugin's, since when, what it is doing and where its data is, with **Restart**, **Stop** and **Start**, **Open log** and **Open folder**. A service whose version differs from the plugin's is one from before an update: **Restart** starts the one installed with the plugin. **Stop** holds until **Start**: the plugin does not start the service again by itself meanwhile. Runs go on after a restart as described under [Restart & Recovery Behavior](#restart--recovery-behavior).

### Locking & Restart Throttling

- `~/.alta/factory/service.lock` prevents multiple CodeAlta instances from racing to start the service simultaneously.
- A **15-second cooldown** applies between auto-start attempts.
- On macOS and Linux, standard output and errors go to `~/.alta/factory/service.log`; on Windows the service starts without a log file.
- Set `FACTORY_AUTOSTART=0` to disable auto-start and run the service manually while developing:
  ```sh
  FACTORY_AUTOSTART=0
  dotnet run --project service/Factory.Service
  ```

## Files Under `~/.alta/factory/`

| Path | Contents |
| --- | --- |
| `bin/` | Published `Factory.Service` binaries used by auto-start. |
| `factory.db` | SQLite database storing runs, block states, outputs, recorded calls, model profiles, and `trigger_events`. Schema upgrades run automatically on startup. |
| `service.json` | Local `url`, random 32-byte bearer `token`, and `processId`, written with mode `0600` on Unix. Requests carrying a browser `Origin` header are rejected. |
| `service.lock` | Inter-process lock held during auto-start. |
| `service.log` | Combined stdout/stderr log of the auto-started service. |
| `workflows/<name>/` | Cross-project shared workflows (`shared/<name>`). |
| `agents/<name>.md` | Cross-project [agent presets](../README.md#agent-presets) (`"use": "<name>"` or `"shared/<name>"`). |

## Environment Variables

| Variable | Default | Applies to | Description |
| --- | --- | --- | --- |
| `FACTORY_HOME` | `~/.alta/factory` | Service & plugin | Base folder for `factory.db`, `service.json`, `bin/`, `workflows/`, and `agents/`. |
| `FACTORY_PORT` | `5187` | Service | Local port on `127.0.0.1` (`0` picks an ephemeral OS port). |
| `FACTORY_AUTOSTART` | enabled (`1`) | Plugin | Set to `0` to disable automatic service launch. |
| `FACTORY_SERVICE_COMMAND` | — | Plugin | Custom command to start the service (overrides default lookup). |
| `Factory__QuestionPoll` | `00:03:00` | Service | Polling interval for open questions on GitHub issues and pull requests. |
| `Factory__TriggerPoll` | `00:02:00` | Service | Polling interval for tag triggers and schedules. |
| `ALTA_PLUGINS` | `~/.alta/plugins` | `install-plugin.sh` | Target plugin installation folder. |
| `CodeAltaHome` | global `codealta` tool | `Factory.Plugin.Tests` | Custom path to a local CodeAlta installation when running plugin tests. |

## Day-to-Day Management

### Renaming, Duplicating & Deleting Workflows

- The **⋯** menu beside the workflow in the bar of the **Factory** Editor has **Rename or move…**, **Duplicate**, and **Delete workflow…**; save or discard the changes first.
- **Rename** can also move a workflow between project-local (`my-flow`) and cross-project (`shared/my-flow`).
- **Duplicate** copies the folder of the workflow, scripts included, to the first free name of `<name>-copy`, `<name>-copy-2`, ….
- Active runs store their expanded definition in `factory.db` and continue unaffected if a workflow is renamed or deleted.

### Runs That Need You

The **Runs** view of the canvas puts the runs that wait for a person first, under **Needs you**: an agent that asks a question, a `wait` block that waits for a decision, or a failed block. Its tile counts them, and the **Runs** tab of the header shows the count as a badge. Each row offers the action it needs: **Answer** and **Decide…** open the step in a large dialog over the list, with the answer field or the decision at its foot, and a failed block offers **Retry**.

![A run of a release workflow that waits at its approval block: the block is highlighted in the graph, and the Steps tab offers a note for the blocks that follow and the buttons approve and reject](img/factory-run-waiting-dark.webp)

In the run itself, the step cards of the **Steps** tab open the same view with **Answer…** and **Decide…**. A decision shows the `prompt` of the block (what to decide, as Markdown), what it is about, a note for the blocks that follow, and one button per port. With `"summarize": true` (the switch **An agent sums up what the decision is about**, on for new wait blocks) an agent writes what it is about from the task, the source and the results so far while the block waits, and the outputs of the blocks that lead to it stay one click away; without it, those outputs are shown as the basis. The person can decide before the summary is there, and a summary that fails leaves a note on the block. An answer goes to the agent's session as its next prompt; for a run from an issue or pull request it is also posted there and the `questionTag` label is removed. From the CLI: `alta factory answer <run-id> --block <id> --stdin`, `alta factory decide <run-id> --block <id> --port <port> --note "…"`, and `alta factory retry <run-id> --block <id>`.

### Cancelling Runs, Cleaning Up Worktrees & Deleting Runs

- **Cancel a run:** `alta factory cancel <run-id>` (or **Cancel run** in the canvas). Running shell commands are terminated and no further blocks start. Existing agent sessions and the git worktree are preserved so work in progress is not lost.
- **Clean up a worktree:** `alta factory cleanup <run-id>` (or **Remove worktree** on the **Details** tab of the run). Runs `git worktree remove` deliberately **without** `--force`. Succeeds only when the run is `finished` or `cancelled` **and** the worktree has no uncommitted changes.
- **Delete a run:** Click **Delete run** on the **Details** tab of a finished or cancelled run. Removes the run, its block history, recorded calls, and trigger events from `factory.db` (active runs must be cancelled first).

## Restart & Recovery Behavior

| Event | Behavior |
| --- | --- |
| **Plugin reload / CodeAlta restart** | The service keeps running. On reconnect, the plugin rediscovers active agent sessions by title and never duplicates prompts. |
| **Service restart** | Active runs resume automatically (`ResumeAll`). Completed `agent.Work`, `agent.Ask`, `cli.Run`, `source.Comment`, and `source.UpdateTags` calls return their recorded results immediately; active or asking agents continue being watched. |
| **Interrupted `cli.Run` on restart** | Not blindly re-run: the block pauses, and `alta factory retry <run-id> --block <id>` (or **Retry** in the canvas) re-executes only that call. |
| **Triggers & open questions** | A tag rule starts no second run for a source while one is active for its concurrency key, and `onStart` removes the trigger tag; `trigger_events` records each firing for the timing of schedules. Open `factory:question` comments are not re-posted after a restart. |

## Development, Tests & CI

Run the full local verification suite:

```sh
./scripts/verify.sh
```

This checks:

1. Syntax of all canvas scripts (`node --check plugin/factory/ui/*.js`)
2. Canvas unit tests (`plugin/factory/tests/*.mjs`: the workflow graph, the Runs view, the trigger form, and the texts in both languages)
3. Service and plugin integration tests (`dotnet test service/Factory.slnx`: `Factory.Tests` + `Factory.Plugin.Tests`)

GitHub Actions runs [`.github/workflows/ci.yml`](../.github/workflows/ci.yml) on pushes to `main` and pull requests (canvas checks, `Factory.Tests` in Release configuration, and `install-plugin.sh` into temporary folders). `Factory.Plugin.Tests` requires the installed `codealta` tool and runs locally (or with `CodeAltaHome`).

Before a release, run the smoke test of the canvas in a real CodeAlta Desktop:

```sh
./scripts/canvas-smoke.py            # --alta <path> for another build, --keep to keep its folders, --agent (see below)
```

It installs this checkout into a throwaway CodeAlta profile with a service of its own (nothing of `~/.alta` is used), starts CodeAlta Desktop beside the normal instance, and drives the canvas through the MCP server of its window: open and connect, start a run in the dialog, decide at the wait block, read the report, save a trigger rule in the panel, and move the canvas to a window of its own and back. With `--agent`, a real agent (Claude Code, through the signed-in `claude` CLI; the profile holds no credential) also asks a question, which is answered in the **Steps** tab; that costs a few cents. It prints one line per step and exits with 1 when a step fails.

## Troubleshooting

| Symptom | Cause & Fix |
| --- | --- |
| `/factory-status` shows "not connected" | Inspect `~/.alta/factory/service.log`. Verify `dotnet` is on `PATH` and `./scripts/install-plugin.sh` (without `--plugin-only`) has been run. If `FACTORY_AUTOSTART=0`, start the service manually. |
| `service.json` points to a dead process | Auto-start automatically removes a stale `service.json` after checking `processId`. If running manually without auto-start, delete `~/.alta/factory/service.json`. |
| Port `5187` already in use | Another instance is running or the port is occupied: choose another port via `FACTORY_PORT` or stop the PID listed in `service.json`. |
| GitHub questions or triggers do not work | Run `gh auth status` — the plugin uses `gh` for issues, PRs, comments, and labels. Also verify `git remote get-url origin` points to a GitHub repository. |
| Triggers do not fire even though `triggers.json` exists | Run `alta factory triggers` or open the **Triggers** panel in the canvas to check for validation errors (missing workflow, unknown `kind`, `questionTag` used as trigger tag, invalid cron syntax): a rule with an error does not fire, and an error of the file pauses every rule. Also check whether an active run already exists for that source or `questionTag` is set. |
| `alta factory cleanup` refuses | The run is still active (cancel or finish it first) or the worktree contains uncommitted changes. Commit or discard changes in the worktree, then retry. |
| `Factory.Plugin.Tests` cannot find CodeAlta | Install the global `codealta` dotnet tool, or run `CodeAltaHome=/path/to/codealta dotnet test service/Factory.slnx`. |
