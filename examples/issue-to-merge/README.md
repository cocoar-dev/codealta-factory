# Issue to Merge

A format-2 workflow for the Factory service: turns an issue, work item, or text prompt into a verified, merged change.

```mermaid
flowchart LR
    start --> triage --> implement --> review
    review -- rework --> implement
    review -- pass --> gates[Quality gates: lint, tests]
    gates -- fail --> implement
    gates -- pass --> publish --> merge --> finish[end]
```

Four agents and two shell commands. All agents and commands run inside the run's isolated git worktree. If a command fails, the implementer receives its output and the reviewer checks the updated diff again.

## Usage

Copy this folder to `.alta/factory/workflows/issue-to-merge/` in your project and customize it in the **Factory** canvas:

- **`gates`** checks with `lint` and `tests`, configured for a Python project by default. Replace them with your stack's commands (e.g. `pnpm lint` and `pnpm test`), or take the gates of your `AGENTS.md` in the inspector. The agents before it are told that their work is checked there.
- **`context`** sets shared rules for every agent in the workflow (target repository conventions, policies, etc.).
- **Model profiles:** None are set by default. Assign a workflow `defaultModelProfile` or per-block profiles in the canvas.

Start from a CodeAlta project session:

```text
alta factory start --workflow issue-to-merge --issue 12 --target-branch develop
```

`publish` and `merge` work through a pull request when `origin` is a GitHub repository, and directly on the branch otherwise.
