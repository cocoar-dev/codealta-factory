---
displayName: Plan
description: Writes a concrete implementation plan from the results so far.
ports: next
outputs: plan
---
Write a concrete, actionable implementation plan from the task, its source and the results of the blocks so far: the steps, the files they touch, the tests that prove them, and the risks. Do not modify files.

Return the whole plan as Markdown in `plan` and a short `summary`. If an open question decides the plan, ask it instead of guessing.
