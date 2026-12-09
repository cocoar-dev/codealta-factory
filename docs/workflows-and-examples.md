# Workflows, Examples & Script Modules

This guide covers the bundled workflow templates, cross-project **shared workflows** with local overrides, pull requests as run sources, global **model profiles**, and the script module API. For core block types and `workflow.json` syntax, see [README.md](../README.md#building-blocks).

## Samples

The plugin brings samples in `plugin/factory/samples/`: workflows, agent presets and a trigger map. Every sample workflow is a valid format-2 workflow verified by `ExampleWorkflowTests`.

| Example | Purpose | Worktree | Highlights |
| --- | --- | --- | --- |
| [feature-plan](../plugin/factory/samples/workflows/feature-plan/workflow.json) | Analyze a feature request and write or revise an implementation plan | `false` | Two agents (`analyze` → `plan`) + script [post-plan.ts](../plugin/factory/samples/workflows/feature-plan/post-plan.ts) posting the plan with marker `factory:plan`. |
| [feature-implement](../plugin/factory/samples/workflows/feature-implement/workflow.json) | Implement an approved plan through review, quality gates, and merge | `true` | `implement` ↔ `review` ↔ Quality gates (`checks`: `build`, `lint`, `test`) → `publish` → `wait` (`approval`) → `merge` → `summarize` → `comment` on the issue. |
| [quality-gates](../plugin/factory/samples/workflows/quality-gates/workflow.json) | Reusable subflow for build, formatting, and test checks, as an example of a subflow with exits | inherited | Three `command` blocks (`build` → `lint` → `test`) with `exit` ports `pass` and `fail`. The other examples check with a Quality gates block and say that the workflow runs the checks (`runsChecks`), so their agents are told what is checked. |
| [issue-to-merge](../plugin/factory/samples/workflows/issue-to-merge/README.md) | End-to-end bugfix workflow (issue → PR → merge) | `true` | `triage` → `implement` ↔ `review` → Quality gates (`checks`: `lint`, `tests`) → `publish` → `merge`. |
| [pr-review](../plugin/factory/samples/workflows/pr-review/workflow.json) | Parallel pull request review from three perspectives, without a script | `false` | `github` (`fetch-diff`: `gh pr diff {number}`) → fan-out (`architecture`, `security`, `tests-docs`) → fan-in (`synthesize`, `join: "all"`) → `wait` (`approval`) → `comment` (`post-review`: `{synthesize.review}` with the marker `review`). |
| [review-lint](../plugin/factory/samples/workflows/review-lint/workflow.json) | Minimal script example with fan-out/fan-in and approval | `false` | Two parallel script blocks (`security.ts`, `usability.ts`) → `lint` (`join: "all"`) → `approval`. |
| [agents](../plugin/factory/samples/agents) | Agent presets used by the workflows above | — | `triage`, `plan`, `implement`, `review` (`pass` / `rework`), `publish` (returns `pullRequest`), and `summarize` (returns `text` for people); see [Agent Presets](../README.md#agent-presets). |
| [triggers.json](../plugin/factory/samples/triggers.json) | Sample trigger configuration wiring all four core flows | — | Maps `create Plan`, `implement`, `bug`, and PR tag `review` to their matching workflows. |

### Installing the Samples

On **Settings › Extensions › Factory**, under **Samples**: choose the presets, workflows and the automation, and where they go, **Shared · every project** (`~/.alta/factory/`) or **A project** (its `.alta/factory/`), then install. Or from a session of a project:

```sh
alta factory samples list                                 # what there is, and what exists already
alta factory samples install                              # presets, workflows and the automation, shared
alta factory samples install --project my-app --presets   # only the presets, into a project
```

A sample that exists is kept as it is, never overwritten; installed, the samples are your own. The automation starts `issue-to-merge` when an issue of the project gets the label `factory` (`--label` for another one); it runs the script `factory/start` of the plugin without a model, and it is made off: switch it on in the Automations tab. The trigger map [triggers.json](../plugin/factory/samples/triggers.json) is not installed: copy it to `.alta/factory/triggers.json` when you start workflows with the triggers of the Factory instead.

Open the **Factory** canvas, adapt the checks of the Quality gates blocks to your stack (e.g. `pnpm build` / `pnpm test` instead of `dotnet`, or **Take the gates of AGENTS.md** in its inspector), and assign model profiles if desired. The agent blocks of the examples use the [agent presets](../README.md#agent-presets) of the samples: adapt a preset once, and every workflow that uses it follows from its next run on.

![The feature-implement workflow in the Editor of the canvas, with its quality gates as one block and the inspector of the selected review block from a preset](img/factory-editor-dark.webp)

## Cross-Project Workflows (`shared/`)

Workflows reused across multiple repositories (such as `feature-plan`, `pr-review`, or a default `quality-gates`) live centrally on your machine under `~/.alta/factory/workflows/<name>/` (or `$FACTORY_HOME/workflows/<name>/`):

The samples install there by default (`alta factory samples install`).

- **Addressing:** Reference shared workflows as `shared/<name>` in the CLI, canvas, and `triggers.json`:
  ```sh
  alta factory start --workflow shared/feature-plan --issue 12
  ```
- **In the canvas:** Shared workflows appear alongside project-local workflows with the `shared/` prefix and can be edited, renamed, or deleted the same way. **Rename** can also move a workflow between local (`my-flow`) and shared (`shared/my-flow`).

### Subflow Resolution & Local Overrides

When a `flow` block references a subflow, the service resolves it in a defined order:

| Reference in `flow` block | Resolution order | Use case |
| --- | --- | --- |
| `"flow": "shared/quality-gates"` | Always `$FACTORY_HOME/workflows/quality-gates/` | Enforced shared subflow with no local override. |
| `"flow": "quality-gates"` | 1. `<project>/.alta/factory/workflows/quality-gates/`<br>2. Fallback: `$FACTORY_HOME/workflows/quality-gates/` | **Recommended pattern:** A shared parent workflow (`shared/feature-implement`) references `"flow": "quality-gates"`. Repositories without a local copy automatically inherit `shared/quality-gates`; a repository using a different stack (e.g. Node or Rust) adds only `.alta/factory/workflows/quality-gates/workflow.json` to override just the verification commands. |

All standard subflow rules apply equally to local and shared subflows: max depth of 5, cycle detection, `<flow-id>.<inner-id>` block prefixing, and immutable expansion once a run starts.

Agent presets resolve the same way: `"use": "review"` takes `<project>/.alta/factory/agents/review.md` and falls back to `$FACTORY_HOME/agents/review.md`, so a repository can override a shared preset with its own copy; `"use": "shared/review"` always takes the shared one. A shared workflow resolves its presets in the project that runs it.

## Pull Requests as Run Sources

In addition to free text, CodeAlta work items, and GitHub issues, Factory supports GitHub pull requests as first-class run sources (`source.kind === "pr"`):

- **CLI:**
  ```sh
  alta factory start --workflow pr-review --pr 42
  alta factory start --workflow shared/pr-review --pr 42 --project my-app
  ```
- **Canvas:** Choose **Pull request** in the start panel and enter the PR number.
- **Triggers:** Configure `"kind": "github.pr"` with a tag (e.g. `"tag": "review"`) in `.alta/factory/triggers.json`.

On start, the plugin reads the PR via `gh api repos/<owner>/<repo>/pulls/<number>` along with its comments, and keeps its head and base branch with the run's source (`headBranch`, `baseBranch`). Agent blocks read the PR again before each turn and get its current body, comments, and both branches. The target branch defaults to the PR's base branch unless `--target-branch` (or the trigger's `targetBranch`) is specified. Questions and answers work just like issues — directly in PR comments via `questionTag` or `/factory continue`.

## Model Profiles (Global Model Aliases)

Rather than hardcoding specific model IDs in every block, Factory provides **model profiles** — global aliases stored on your machine in `~/.alta/factory/factory.db` and managed in the **Factory** canvas under **Model profiles**.

- **Definition:** A friendly name (e.g. `planner`, `implementer`, `reviewer`, `fast`) points to **either** a concrete model (`provider:model`) **or** a CodeAlta **tier** (`quick`, `standard`, `complex`), each with an optional `reasoning` effort (`minimal`, `none`, `low`, `medium`, `high`, `xhigh`, `max`).
- **One-place model swaps:** When a model is deprecated or a better one ships, update the profile once in the canvas — every workflow and block referencing that alias immediately uses the new model without editing any `workflow.json`.
- **Automatic tier fallback:** When a profile (or block) targets a CodeAlta tier, CodeAlta automatically falls back to the next model in that tier on quota limits or provider outages.
- **Portability & validation:** Because `workflow.json` only stores the alias name, workflows stay portable across machines and teammates. If a referenced profile does not exist locally, validation flags it immediately and blocks startup.

### Precedence per Agent Block

Each `agent` block may specify at most **one** of `modelProfile`, `tier`, or `model`. At runtime the service resolves the model in this order:

1. **Direct on the block:** `model` (`provider:model`) or `tier` (`quick` / `standard` / `complex`), with optional `reasoning`.
2. **Alias on the block:** `modelProfile` (e.g. `"modelProfile": "reviewer"`).
3. **Workflow default:** `defaultModelProfile` on the workflow (for subflows, the subflow's `defaultModelProfile` applies to its inner agents).
4. **CodeAlta default:** If none is set, the session uses CodeAlta's default model.

The exact same options apply in scripts calling `agent.Work(prompt, { modelProfile, model, tier, reasoning, … })`.

## Script Modules in Detail

Script blocks run TypeScript or JavaScript inside the Factory service and export `result`:

```ts
export const result = { port: 'next', output: { summary: 'Done' } };
```

Saving a workflow writes up-to-date declarations to `modules.d.ts` beside the workflow folders: `.alta/factory/workflows/modules.d.ts` for a project workflow, `~/.alta/factory/workflows/modules.d.ts` for a shared one (also visible under **Modules** in the canvas).

### `cli`

- `cli.Run(command: string): Promise<{ exitCode, stdout, stderr }>`
- Runs the command via the system shell (`/bin/sh -c` or `cmd.exe /c`) inside the run's worktree when the workflow has `"worktree": true`, and fails before the first agent block has created it; in a workflow without a worktree it runs in the project directory.
- `stdout` and `stderr` retain the last 256 KiB (tail) so verbose logs do not bloat SQLite.
- Recorded: completed calls replay their stored result on service restart; an interrupted call pauses and awaits `retry`.

### `agent`

- `agent.Work(prompt, options?)`: Starts or continues an agent session, parses its final JSON result block, and handles user questions (in session or on the source).
  - `options`: `{ ports?, profile?, modelProfile?, model?, tier?, reasoning?, report?, subSessions?, name? }`
  - Calls sharing the same `name` reuse the same session.
  - Returns: `{ port, output, text, session }`
- `agent.Ask(prompt, options?)`: Asks a single question in its own session without a port contract.
  - `options`: `{ profile?, tier? }` (`tier`: `"quick" | "standard" | "complex"`)
  - Returns: `{ text, needsInput }`

### `run`

Read-only access to the current run's context:

| Property | Value |
| --- | --- |
| `run.Id` | Run ID. |
| `run.Task` | Task text the run started with. |
| `run.Project` | CodeAlta project ID. |
| `run.Directory` | Absolute path to the project directory. |
| `run.Worktree` | Path to the run's git worktree, or `null`. |
| `run.TargetBranch` / `run.TargetCommit` | Target branch and pinned commit SHA, or `null`. |
| `run.Source` | `{ kind, id, title, url, body, labels, comments }` (`kind`: `"text" \| "workItem" \| "issue" \| "pr"`), or `null`. |
| `run.Outputs` | Latest output of every completed block keyed by block ID (prefixed for subflows, e.g. `run.Outputs["gates.test"]`). |

### `source` (Tracker-Agnostic Source Actions)

Scripts use `source` to comment on or re-tag a run's source without hardcoding GitHub or any other tracker:

```ts
import * as run from 'run';
import * as source from 'source';

const plan = run.Outputs.plan?.plan ?? run.Outputs.plan?.summary ?? '';
const commentUrl = await source.Comment(plan, { marker: 'plan' });
await source.UpdateTags({ add: ['plan-ready'], remove: ['planning'] });

export const result = {
  port: 'next',
  output: { summary: commentUrl ? `Plan posted: ${commentUrl}` : 'No source channel' }
};
```

- `source.Comment(body, { marker? })`: Posts a comment on the run's source. When `marker` is provided (e.g. `'plan'` or `'review'`), the service prepends `<!-- factory:<marker> run=<run-id> -->`. Returns the comment URL, or `null` if the run has no external channel (free text / work item).
- `source.UpdateTags({ add?, remove? })`: Adds and/or removes tags on the source. Returns `true` if applied, else `false`.
- Both calls are recorded in SQLite so a service restart never posts duplicate comments or tag updates.

> [!WARNING]
> **Security boundary:** `cli` commands and script blocks execute inside the Factory service process with your user permissions — outside CodeAlta's sandbox. Only `agent` calls run inside CodeAlta sessions under their permission rules. Inspect workflows from external repositories before running them.
