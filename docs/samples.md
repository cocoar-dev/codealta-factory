# Samples

The plugin brings samples in `plugin/factory/samples/`: agent presets and workflows that build on one another, to look at an issue, plan it, carry it out and review a pull request. They are starting points: installed, they are your own, to change.

## The workflows

| Sample | What it does | Worktree | Blocks |
| --- | --- | --- | --- |
| [issue-triage](../plugin/factory/samples/workflows/issue-triage/workflow.json) | A safe first workflow: checks a request against the code base and changes no file; on an issue it comments and adds a label | no | `triage` → `post` (comment: summary, acceptance criteria, notes for the implementation; marker `triage`) → `mark` (label `triaged`). An unclear issue gets a question instead. |
| [feature-plan](../plugin/factory/samples/workflows/feature-plan/workflow.json) | Writes or revises a plan as a comment on the issue | no | `plan` → `post` (comment `{plan.plan}`, marker `plan`), which `issue-to-merge` follows. |
| [issue-to-merge](../plugin/factory/samples/workflows/issue-to-merge/README.md) | Carries out an issue, or its plan, up to a merged pull request once a person approves | yes | `implement` → `gates` (subflow `quality-gates`) → `review` → `publish` → `approval` → `merge` (block Merge pull request) → `summarize` → `post`. Failed checks, findings of the review and red checks of the pull request go back to `implement`; at `approval` a person chooses `approve`, `rework` (back to `implement`, with a note) or `stop`. |
| [pr-review](../plugin/factory/samples/workflows/pr-review/workflow.json) | Reviews a pull request from three sides at once | no | `files` (`gh pr diff {number} --name-only`) → `architecture`, `security` and `tests-docs` at the same time, each reading the whole diff itself → `synthesize`, which names the commit reviewed and any file left out → `approval` (`post`, `revise` back to `synthesize` with a note, or `discard`) → `post-review` (comment, marker `review`). |
| [quality-gates](../plugin/factory/samples/workflows/quality-gates/workflow.json) | The checks of a project in one place, run as a format-4 subflow | the caller's | One Quality gates block (`build`, `format`, `tests`, for .NET). Both exits publish `summary`; `fail` also publishes `detail`, a bounded failure diagnostic. The check rows and Git evidence stay internal. |
| [retrospective](../plugin/factory/samples/workflows/retrospective/workflow.json) | Looks at how another workflow of the project has been doing, and prepares changes to it for a person to approve | yes | `collect` (script: the [counts of its runs](operations.md#counting-the-runs), no model) → `diagnose` (at most three findings with their evidence, or `nothing`) → `prepare` (the changes in the worktree, and a note in `CHANGES.md` of the workflow) → `check` (script: the changed workflow as a run would start it; faults go back to `prepare`, and a run that changed nothing ends here) → `stage` and `diff` (`git`) → `decide` (a person: `approve` or `dismiss`) → `commit` (`git`, without an agent) → `publish`. |

The [presets](../plugin/factory/samples/agents) are `triage`, `plan`, `implement`, `review` (`pass` or `rework`), `publish` (returns `pullRequest` and the commit `head`), `summarize` (returns `text` for people), and for the retrospective `retrospect` (`findings` or `nothing`) and `improve`.

### The retrospective

A run of `retrospective` takes the name of the workflow it looks at as its input, and the days to count (30 unless said otherwise):

![The sample retrospective in the Editor: it collects the counts, an agent names findings, another prepares the changes, a script checks them, and a person decides on the diff before a git block commits it](img/factory-editor-retrospective-dark.webp)

```sh
alta factory start --workflow retrospective --input workflow=issue-to-merge --stdin <<< "Weekly retrospective"
```

To hold one each week, make an automation on a schedule with these inputs in its `--script-args` (see [Automations](automations.md#schedules)).

- **What it rests on.** The counts are made without a model; `diagnose` reads them and at most five of the runs behind what repeats. With few runs it finds little, and says so.
- **What it changes.** Only files in the worktree of its run: the workflow and its presets, when the repository of the project holds them (`.alta/factory/`). It does not change a shared workflow or preset; for one of those, or for a workflow the repository does not hold, the run ends after `check` with its findings and no decision.
- **What it leaves to a person.** A change to a check, the command of a check, a wait block, or a block that chooses between ports such as a review is named in the findings and filed as a task, not made. At `decide` only a person chooses: the session of an agent is refused there. **approve** commits exactly the changes that `diff` showed, with `git` and without an agent, and `publish` then pushes that commit and opens the pull request; **dismiss** changes nothing, and its note tells the next retrospective why.
- **How a change proves itself.** In the next regular runs: the note in `CHANGES.md` says what to watch, and the next retrospective counts whether it came back.

`issue-to-merge` and `pr-review` decide with a summary: at `approval`, an agent on the tier `quick` writes what the decision is about.

### How they spend tokens

The samples use a strong model only where it pays off:

- **The checks before the review.** In `issue-to-merge` the Quality gates run first, and the review reads only code that builds and passes its tests. With `runsChecks`, the agents do not run the checks themselves.
- **One reading of the code base.** `issue-to-merge` has no triage of its own: it takes the criteria of an `issue-triage` comment or the plan of `feature-plan`.
- **A tier for each kind of work.** Mechanical work runs on `quick`: `publish`, `summarize`, `synthesize`, and the summaries of the decisions; merging needs no agent (the block Merge pull request). Reading code runs on `standard`: `triage`, `review` and the three reviewers of `pr-review`. `implement` and `plan` take the model of the workflow, where a strong one pays off.

A tier is not a model: each person says in the settings of CodeAlta which models `quick`, `standard` and `complex` are. To run a block on a **local model**, such as `summarize` on an LLM of this computer:

1. Make a [model profile](workflow-reference.md#model-profiles) that names it, such as `local` → `llama:qwen3-coder`.
2. Choose it as the model profile of the block in its inspector (`"modelProfile": "local"`); what a block chooses replaces what its preset chooses.

To move every `quick` block at once, make a local model the first of the `quick` tier in the settings of CodeAlta. A sample does not name a profile itself: one that does not exist on a computer would be a fault of the workflow there.

## Installing

On **Settings › Extensions › Factory**, under **Samples**: choose the presets, the workflows and the automation, and where they go, **Shared · every project** (`~/.alta/factory/`) or **A project** (its `.alta/factory/`), then install. Or from a session of a project:

```sh
alta factory samples list                                  # what there is: new, current, or outdated
alta factory samples install                               # presets and workflows shared, the automation in this project
alta factory samples install --project my-app --presets    # only the presets, into a project
alta factory samples install --update                      # also replace the outdated copies, after a backup
```

A sample that exists is kept as it is. `list` and the settings page call a copy that differs from the sample of the installed version of the plugin **outdated**, such as a preset from an earlier version, or one you changed: `--update`, or choosing it on the settings page, replaces it, after a backup of it in `~/.alta/factory/backups/<time>/`. Files of your own beside a workflow do not count. The automation starts `issue-triage` when an issue of the project gets the label `factory` (`--label` for another one); it is made off, to switch on in the **Automations** tab of CodeAlta (see [Automations](automations.md)).

Then, in the **Factory** canvas:

1. Put the commands of your stack into the Quality gates block of `quality-gates`, such as `pnpm build` and `pnpm test`, or click **Take the gates of AGENTS.md** in its inspector. Use a check-only formatter such as `dotnet format --verify-no-changes`. Run tools that rewrite source files before the gate and ignore disposable build output in `.gitignore`: [changing the Git tree during checks](workflow-reference.md#blocks) fails the gate even when the commands succeed.
2. Write the rules of your repository into the `context` of the workflows, if the agents need them.
3. Choose model profiles where you want other models than the tiers.

Change a preset once, and every workflow that uses it follows from its next run on.

## Shared workflows

Workflows used in many repositories, such as `feature-plan`, `pr-review` or a default `quality-gates`, lie on the computer in `~/.alta/factory/workflows/<name>/` (`$FACTORY_HOME/workflows/`). The samples install there by default.

- **Naming:** `shared/<name>`, in the CLI, the canvas and automations: `alta factory start --workflow shared/feature-plan --issue 12`.
- **In the canvas:** shared workflows are listed with the project's and are changed, renamed and deleted the same way. **Rename** also moves a workflow between the project (`my-flow`) and the shared ones (`shared/my-flow`).

### A subflow a project overrides

| In the `flow` block | Takes | For |
| --- | --- | --- |
| `"flow": "shared/quality-gates"` | always `~/.alta/factory/workflows/quality-gates/` | A subflow no project changes. |
| `"flow": "quality-gates"` | `<project>/.alta/factory/workflows/quality-gates/`, else the shared one | A shared workflow whose checks each project may set: a repository of another stack adds only its own `quality-gates`. |

Presets are found the same way: `"use": "review"` takes the project's `review.md` and else the shared one; `"use": "shared/review"` always the shared one.

## Pull requests as sources

Besides text, work items and issues, a run starts from a GitHub pull request:

```sh
alta factory start --workflow pr-review --pr 42
alta factory start --workflow shared/pr-review --pr 42 --project my-app
```

In the canvas, choose **Pull request** in the dialog of a run; an automation on a **PR label** does the same. The plugin reads the pull request with its comments and keeps its head and base branch with the source of the run (`headBranch`, `baseBranch`). Agents read it again before each turn. The target branch is the base branch of the pull request unless `--target-branch` names another. Questions work as on issues: on the pull request, with the label for questions or `/factory continue`.
