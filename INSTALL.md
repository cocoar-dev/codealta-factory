# Installing the Factory

Steps for a person or an agent in a session of CodeAlta: run them in order, and check each one before the next. The scripts find the repository from where they lie, so they run from any folder.

## 1. Check what is needed

| Needs | Check | When it is missing |
| --- | --- | --- |
| CodeAlta Desktop, with `alta` | `alta --version` | Install CodeAlta first. |
| .NET 10 SDK | `dotnet --list-sdks` lists a `10.` version | Install it from https://dotnet.microsoft.com/download. |
| GitHub CLI, signed in (for issues and pull requests) | `gh auth status` | Optional: without it, runs work from text and work items only. |

In a session of CodeAlta, run `alta` through the session's alta tool, not in a shell.

## 2. Copy the plugin and publish the service

macOS and Linux:

```sh
./scripts/install-plugin.sh
```

Windows (PowerShell):

```powershell
./scripts/install-plugin.ps1
```

The script copies `plugin/factory` to `~/.alta/plugins/factory` (`%USERPROFILE%\.alta\plugins\factory` on Windows), where CodeAlta finds its plugins, and publishes the Factory service to `~/.alta/factory/bin`. A service that runs is stopped first; the plugin starts the new one when it needs it. It ends with `Now run in CodeAlta: alta plugin reload factory`.

- `--plugin-only` (`-PluginOnly` on Windows) copies the plugin without publishing the service.
- `ALTA_PLUGINS` names another folder of plugins, for a CodeAlta that keeps them elsewhere; `FACTORY_HOME` another folder for the service and its data. Set `FACTORY_HOME` for CodeAlta too, so that the plugin finds the service there.

## 3. Load the plugin

```text
alta plugin reload factory
```

The answer says `"state":"running"` and `"succeeded":true` for its build. When the build fails, `alta plugin status factory` names the compiler errors.

## 4. Check that it works

1. `alta factory samples list` answers with the samples (`preset`, `workflow`, `automation`), not with `The Factory service is not connected`. Right after the reload the service may take a few seconds to start: try again.
2. In CodeAlta, **Settings › Extensions › Factory** shows the service as **Running**, with the version of the plugin.

## 5. Start with the samples (ask the person first)

```text
alta factory samples install
```

This copies the agent presets and the workflows to `~/.alta/factory/` for every project, and adds the automation `Factory: shared/issue-triage on the label factory` to the project of the session, made off. Install into one project with `--project <project>`. What exists is kept. The person switches the automation on in the **Automations** tab of CodeAlta.

Then open the **Factory** canvas of a project, choose `issue-triage`, and start a run from an issue with **Start run…**.

## Updating

Run step 2 and step 3 again: the plugin folder becomes what the repository has, and the new service starts.

## Removing

1. **Settings › Extensions › Factory** → **Stop**.
2. Delete `~/.alta/plugins/factory`, then `alta plugin refresh`.
3. Delete `~/.alta/factory` too to remove the runs, the shared workflows and presets, and the model profiles.
