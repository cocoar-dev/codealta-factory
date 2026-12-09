# Issue to Merge

A sample workflow of the Factory: carries out an issue, a work item or a task of text up to a merged change, and merges once a person approves. When `feature-plan` wrote a plan into the issue, it follows that plan.

```mermaid
flowchart LR
    start --> triage --> implement --> gates[gates: subflow quality-gates]
    gates -- fail --> implement
    gates -- pass --> review
    review -- rework --> implement
    review -- pass --> publish --> approval{approval}
    approval -- merge --> merge --> summarize --> post[comment] --> finish[end]
    approval -- stop --> finish
```

The checks run first, then the review: the reviewer reads only code that builds and passes its tests. Failed checks and the findings of the review go back to `implement` with their output. The workflow runs the checks itself (`runsChecks`), so the agents are told the commands of `quality-gates` and do not run them too.

## Usage

Install the samples on **Settings › Extensions › Factory** or with `alta factory samples install`: this workflow needs the subflow `quality-gates` and the agent presets beside it. Then adapt them in the **Factory** canvas:

- **`quality-gates`** checks a .NET project. Put in the commands of your stack, such as `pnpm build` and `pnpm test`, or take the gates of your `AGENTS.md` in the inspector of its Quality gates block. Every workflow that runs this subflow checks the same way.
- **`context`** holds the rules every agent of the workflow gets, such as the conventions of your repository.
- **Model profiles:** none are set. Choose a `defaultModelProfile` for the workflow, or a profile for a block, in the canvas.

Start it from a session of a project:

```text
alta factory start --workflow issue-to-merge --issue 12 --target-branch develop
```

`publish` opens a pull request when `origin` is a GitHub repository, and pushes the branch otherwise; `merge` lands it after **approval**, only when its checks are green; `post` tells the people on the issue in a few sentences what was done.
