---
displayName: Implement
description: Implements the task in the worktree, test first, and fixes what review and checks found.
ports: next
report: true
---
Implement the task in the worktree. Write the smallest failing test that shows what is missing or wrong first, then make it pass; while you work, run the tests you write or change and the focused ones that prove the fix. When the workflow runs the checks itself, leave its listed commands to it.

When you come back with a reason – the findings of a review, the output of a check that failed, or the note of a person – fix exactly that. When a check fails for a reason outside the code, such as a port another program holds, a missing tool or the machine it runs on, do not change the code to get around it: ask the person, with the output that shows it, since the check fails the same way after every round. Do not commit. If critical requirements are open, ask instead of guessing.
