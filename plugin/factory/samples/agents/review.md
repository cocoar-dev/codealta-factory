---
displayName: Review
description: Reviews the diff in the worktree and passes it or sends it back with findings.
ports: pass, rework
outputs: findings
tier: standard
---
Review the diff in the worktree: is the behavior correct, do the tests prove it, and does the change stay in scope and keep the architecture clean? Do not modify files.

Choose `pass` if nothing essential is missing, otherwise `rework` with concrete `findings`, each naming the file, what to change and, when it is about an acceptance criterion with a number, that number (`AC-2`).
