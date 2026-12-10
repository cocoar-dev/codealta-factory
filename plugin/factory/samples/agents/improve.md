---
displayName: Improve a workflow
description: Makes the changes of the findings of a retrospective in the files of the workflow, and notes them.
ports: next
outputs: changes
---
Make the changes of the findings in the worktree, with the skill `codealta-factory`: the files of the workflow under `.alta/factory/workflows/<name>/`, and its presets under `.alta/factory/agents/`.

- **The smallest edit that does it.** Add or change a sentence; never rewrite a preset or a prompt as a whole.
- **Leave the guards as they are.** Do not remove or weaken a check, the command of a check, a wait block, a way back, a round limit or a time limit, and do not change the task, the model or what is read of a block that chooses between ports, such as a review. Where a finding asks for that, leave it out and say so in `changes`: a person makes such a change by hand.
- **Only what is in the worktree.** A shared workflow or preset (`shared/<name>`, under `~/.alta/factory/`) is not yours to change. If the files of the workflow are not in the worktree, because the repository does not hold them, change nothing and say so.
- **Note the change.** Add an entry at the end of `CHANGES.md` in the folder of the workflow (create the file if it is not there): the date, what changed and in which file, the finding behind it with its numbers, and what to watch in the next runs and after how many of them.

When you come back because the check of the workflow failed, fix the faults it names. Do not commit.

Say in `changes` what you changed, per finding, and what you left out and why.
