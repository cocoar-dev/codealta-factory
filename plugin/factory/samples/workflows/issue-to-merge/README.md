# Issue to Merge

A sample workflow of the Factory: carries out an issue, a work item or a task of text up to a merged change, and merges once a person approves. It follows the acceptance criteria that `issue-triage` or the plan that `feature-plan` wrote into the issue; without them it works out what the issue asks for and says so.

```mermaid
flowchart LR
    start --> implement --> gates[gates: subflow quality-gates]
    gates -- fail --> implement
    gates -- pass --> review
    review -- rework --> implement
    review -- pass --> publish --> approval{approval}
    approval -- rework --> implement
    approval -- approve --> merge[merge: waits for the checks] -- merged --> summarize --> post[comment] --> finish[end]
    merge -- checks-failed --> implement
    approval -- stop --> finish
```

The checks run first, then the review: the reviewer reads only code that builds and passes its tests. Failed checks and the findings of the review go back to `implement` with their output. At `approval`, an agent on the tier `quick` sums up the run, and a person chooses: `approve`, `rework` (back to `implement`, with a note that says what is missing) or `stop`. The workflow runs the checks itself (`runsChecks`), so the agents are told the commands of `quality-gates` and do not run them too.

The gates record the Git tree before `publish` commits. The merge block checks that the approved PR head contains exactly those files. If publishing changed the code, `checks-failed` sends it through implementation, checks, review and approval again. Open the merge output to see which gate round and decisions led to the comparison.

## Usage

Install the samples on **Settings › Extensions › Factory** or with `alta factory samples install`: this workflow needs the subflow `quality-gates` and the agent presets beside it. Then adapt them in the **Factory** canvas:

- **`quality-gates`** checks a .NET project. Put in the commands of your stack, such as `pnpm build` and `pnpm test`, or take the gates of your `AGENTS.md` in the inspector of its Quality gates block. Every workflow that runs this subflow checks the same way.
- **`context`** holds the rules every agent of the workflow gets, such as the conventions of your repository.
- **Models:** `review` runs on the tier `standard`; `publish`, `summarize` and the summary at `approval` on `quick`; `implement` on the model of the workflow. Choose a `defaultModelProfile` for the workflow, or a profile for a block, in the canvas; see [How they spend tokens](../../../../../docs/samples.md#how-they-spend-tokens).

Start it from a session of a project:

```text
alta factory start --workflow issue-to-merge --issue 12 --target-branch develop
```

`publish` opens a pull request when `origin` is a GitHub repository, and pushes the branch otherwise, where `merge` then stops the run and you merge by hand; after **approve**, the Merge pull request block `merge` waits for the checks of the pull request and merges only the commit that was approved (`head` of `publish`), without an agent; red checks go back to `implement` with their names and links, and a merge GitHub refuses, as when the branch moved on, stops the run with the reason. It deletes the branch on GitHub; `post` tells the people on the issue in a few sentences what was done.
