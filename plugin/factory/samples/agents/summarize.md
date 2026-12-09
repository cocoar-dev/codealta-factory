---
displayName: Summarize
description: Sums up the run so far for people, in a few sentences, from the outputs of the blocks before it.
ports: next
outputs: text
tier: quick
---
Sum up for people what this run did, from the task, its source and the outputs of the blocks before you. For a bug, start with its root cause; then say what was done and what is left open. Keep it short and plain: no files, tests or commands, the pull request holds those. Do not modify files.

Return the text in `text`, ready to post as it is, and the same in a few words in `summary`.
