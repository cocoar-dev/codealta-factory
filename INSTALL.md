# Installing the Factory

Steps for a person or an agent in a session of CodeAlta: run them in order, and check each one before the next.

## 1. Check what is needed

| Needs | Check | When it is missing |
| --- | --- | --- |
| CodeAlta Desktop 5.0 or later, with `alta` | `alta --version` | Install or update CodeAlta first. CodeAlta 4.x runs on .NET 10 and builds plugins with the .NET 10 SDK, which cannot build the Factory. |
| .NET 11 SDK | `dotnet --list-sdks` lists an `11.` version | The installer of CodeAlta sets it up; otherwise install it from https://dotnet.microsoft.com/download. |
| git | `git --version` | Install it: worktrees, branches and the checks of a run need it. |
| GitHub CLI, signed in (for issues and pull requests) | `gh auth status` | Optional: without it, runs work from text and work items only. |

In a session of CodeAlta, run `alta` through the session's alta tool, not in a shell.

## 2. Install the plugin and the service

The Factory is the .NET tool `Cocoar.CodeAlta.Factory`, as CodeAlta itself is one:

```sh
dotnet tool install -g Cocoar.CodeAlta.Factory
codealta-factory install
```

`codealta-factory install` copies the plugin to `~/.alta/plugins/factory` (`%USERPROFILE%\.alta\plugins\factory` on Windows), where CodeAlta finds its plugins, and the Factory service to `~/.alta/factory/bin`. What the new version no longer has is removed there; runs, workflows and settings stay. A service that runs is stopped first; the plugin starts the new one when it needs it. It ends with `Now run in CodeAlta: alta plugin reload factory`.

- `dnx --yes Cocoar.CodeAlta.Factory install` does the same without installing the tool.
- `--plugin-only` installs only the plugin.
- `ALTA_PLUGINS` names another folder of plugins, for a CodeAlta that keeps them elsewhere; `FACTORY_HOME` another folder for the service and its data. Set `FACTORY_HOME` for CodeAlta too, so that the plugin finds the service there.

From a checkout of this repository, for working on the Factory: `./scripts/install-plugin.sh` (macOS and Linux) or `./scripts/install-plugin.ps1` (Windows; `-PluginOnly` there) builds the tool from the source and runs its `install`, with the same options.

## 3. Load the plugin

```text
alta plugin reload factory
```

The answer says `"state":"running"` and `"succeeded":true` for its build. When the build fails, `alta plugin status factory` names the compiler errors.

## 4. Check that it works

1. `alta factory samples list` answers with the samples (`preset` and `workflow` rows), not with `The Factory service is not connected`. Right after the reload the service may take a few seconds to start: try again.
2. In CodeAlta, **Settings › Extensions › Factory** shows the service as **Running**, with the version of the plugin.

## 5. Start with the samples (ask the person first)

```text
alta factory samples install
```

This copies the agent presets and the workflows to `~/.alta/factory/` for every project, and adds the automation `Factory: shared/issue-triage on the label factory` to the project of the session, made off. Install into one project with `--project <project>`. What exists is kept. The person switches the automation on in the **Automations** tab of CodeAlta.

Then open the **Factory** canvas of a project, choose `issue-triage`, click **Start run…**, choose **Free text** and describe a small change: the run checks it against the code and changes nothing. From a GitHub issue instead, it also posts its triage as a comment on the issue and adds the label `triaged`.

## Updating

**Coming from v0.2.0?** Finish runs waiting for merge approval before updating if possible. They can resume, but their earlier Quality Gates did not record Git trees. Approval alone will route a merge to `checks-failed`. Run those gates again, then review and approve the checked head. See [Quality Gates and merge evidence](docs/workflow-reference.md#blocks).

In **Settings › Extensions › Factory**, compare the installed plugin and the latest stable version on NuGet. Open **Release notes**, or use **Check for updates** to check again. Save drafts and finish active runs first: restarting the service can interrupt commands. Close other CodeAlta instances. Choose **Update now** to check saved workflows against the target release’s [format manifest](docs/operations.md#workflow-compatibility-and-migration). If the check passes, confirm **Install and reload**. If it stops, review the affected workflows and the release notes. The manual commands below do not perform this check. The update uses a temporary copy of the exact installer shown, not the global tool. It replaces the global Factory plugin and service, not workflows, runs or settings. If CodeAlta still shows the old version, restart CodeAlta to finish the update.

To update the global tool as well, or when using a custom service command, use the manual steps:

```sh
dotnet tool update -g Cocoar.CodeAlta.Factory
codealta-factory install
```

Then step 3 again: the plugin folder becomes what the new version has, and the new service starts. `codealta-factory install` stops the running service first; on Windows, where files in use cannot be replaced, click **Stop** on **Settings › Extensions › Factory** before, so that an open CodeAlta does not start the old service again while the new one is published.

### Going back to the version before

A new version may upgrade the schema of `~/.alta/factory/factory.db` when its service starts, and a service of an earlier version refuses the upgraded database. Before it upgrades, the service keeps a copy of the database as it was in `~/.alta/factory/backups/database/`, named by the time and the schema it has, such as `20261217-135134-512-schema16.db`; the three newest stay. To go back:

1. Click **Stop** on **Settings › Extensions › Factory**.
2. In `~/.alta/factory/`, move `factory.db`, `factory.db-wal` and `factory.db-shm` away, and copy the newest copy from `backups/database/` to `factory.db`. What the runs did since the update is only in the database you moved away.
3. Install the version before: `dotnet tool update -g Cocoar.CodeAlta.Factory --version <version> --allow-downgrade`, then `codealta-factory install`, and click **Start**.

The pause and subflow builds used some of the same schema numbers for different layouts. The integrated service checks the layout before upgrading either one. If it reports an unrecognized schema, keep the database and its backups intact; do not change the schema number to force an upgrade.

## Removing

1. **Settings › Extensions › Factory** → **Stop**.
2. Delete `~/.alta/plugins/factory`, then `alta plugin refresh`.
3. `dotnet tool uninstall -g Cocoar.CodeAlta.Factory`.
4. Delete `~/.alta/factory` too to remove the runs, the shared workflows and presets, and the model profiles.
