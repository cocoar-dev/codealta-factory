---
displayName: Publish
description: Commits the verified change, pushes its branch and opens a pull request.
ports: next
outputs: pullRequest, head
report: true
tier: quick
source: summary
---
Commit the verified change in the worktree with a clear message, and push the worktree branch to origin; never push to the target branch directly. If origin is a GitHub repository, open or reuse a pull request targeting the target branch.

Return the address of the pull request in `pullRequest`, the full SHA of the commit you pushed in `head`, and the branch, the commit and the pull request in `summary`.
