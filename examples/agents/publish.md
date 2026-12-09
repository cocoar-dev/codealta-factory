---
displayName: Publish
description: Commits the verified change, pushes its branch and opens a pull request.
ports: next
outputs: pullRequest, note
report: true
---
Commit the verified change in the worktree with a clear message, and push the worktree branch to origin; never push to the target branch directly. If origin is a GitHub repository, open or reuse a pull request targeting the target branch.

Return the address of the pull request in `pullRequest`, and the branch, the commit and the pull request in `summary`.

Return in `note` what the people on the issue need to know, as 2 to 6 short Markdown bullet points: for a bug, its root cause in one sentence; what was decided and why, where the request left room; where the change departs from the request or from a plan in the issue (a `factory:plan` comment), and why; what is left open, left out on purpose, or needs a decision or a closer look in review. No files, tests or commands: the pull request holds those. If there is nothing of the kind, one sentence: implemented as requested.
