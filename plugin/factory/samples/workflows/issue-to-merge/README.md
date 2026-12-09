# Issue to Merge

A sample workflow of the Factory: turns an issue, a work item or a task of text into a verified change, and merges it once a person approves.

```mermaid
flowchart LR
    start --> triage --> implement --> review
    review -- rework --> implement
    review -- pass --> gates[Quality gates: lint, tests]
    gates -- fail --> implement
    gates -- pass --> publish --> approval{approval}
    approval -- merge --> merge --> finish[end]
    approval -- stop --> finish
```

Four agents, one Quality gates block and one decision of a person. Agents and checks work in the git worktree of the run. If a check fails, `implement` gets its output and `review` checks the new diff again; the workflow runs the checks itself (`runsChecks`), so the agents do not run them too.

## Usage

Install it on **Settings › Extensions › Factory** under **Samples**, or with `alta factory samples install`, and adapt it in the **Factory** canvas:

- **`gates`** checks with `lint` and `tests` of a Python project. Put in the commands of your stack (such as `pnpm lint` and `pnpm test`), or take the gates of your `AGENTS.md` in its inspector.
- **`context`** holds the rules every agent of the workflow gets, such as the conventions of your repository.
- **Model profiles:** none are set. Choose a `defaultModelProfile` for the workflow, or a profile for a block, in the canvas.

Start it from a session of a project:

```text
alta factory start --workflow issue-to-merge --issue 12 --target-branch develop
```

`publish` opens a pull request when `origin` is a GitHub repository, and pushes the branch otherwise; `merge` lands it after **approval**, only when its checks are green.
