# The canvas

The **Factory** canvas of a project builds its workflows and follows their runs. Open it with Search (`Ctrl+P` → "Open canvas: Factory") or with `alta canvas open factory`. Its header switches between two views: **Editor** builds workflows, **Runs** follows them. The canvas keeps the view, the workflow and the run you had open, also in a window of its own; the filters of the Runs view start empty each time.

**Factory settings…** in the **⋯** menu beside the workflow, in the bar of the Editor, opens the page for the whole plugin (see [Operations](operations.md#the-settings-page)).

## Editor

<picture>
  <source media="(prefers-color-scheme: light)" srcset="img/factory-editor-light.webp">
  <img alt="The Editor view: the palette of agents and steps on the left, the issue-to-merge workflow with its loops in the middle, and the inspector of the review block from a preset on the right" src="img/factory-editor-dark.webp">
</picture>

### Building

- **New workflow** in the bar makes one; the bar chooses among the workflows of the project and the shared ones (`shared/<name>`).
- **Palette:** drag a block onto the board, or click it to add it after the selected block, joined to its first port that leads nowhere. Its groups open and close, and its search also finds templates: **Agents** (the general agent and the [presets](workflow-reference.md#agent-presets), each with its description and whether it is the project's or shared), **Steps** (script, command line, Quality gates, wait, subflow and its exit), **Git** (the repository of the run) and **GitHub** (labels, comments and `gh` on the issue or pull request of the run). Templates add a block filled in, such as *Replace a label* or *Diff against the base*.
- **Connecting:** drag from a port's handle onto a block, click the port and then the block, or choose the block for a port in the inspector under **Ports & connections**.
- **Outline:** lists `start`, the blocks in the order of `workflow.json`, and `end`, with the problems of each; a click selects one and brings it into view.
- **Copy, cut and paste:** select blocks and use Cmd/Ctrl+C, X and V, or the buttons of the header. Connections between the selected blocks and their layout stay; an id that exists gets a suffix (`lint-2`). The clipboard stays when you switch workflows, so blocks move between a workflow and a subflow (save after cutting). A script block pastes only into its own workflow, since its file lies in its folder.
- **Move into a subflow:** select several blocks (Shift-drag or Cmd-click), name the subflow and click **Move into a subflow**: they become a workflow of their own and a `flow` block in their place. The connections into them must reach one entry block; the ones out of them become `exit` blocks. Script blocks cannot move into a subflow yet.
- **Subflows:** **Open subflow** on a `flow` block opens it, **Back to …** returns.

### Reading the graph

Each line is named after its port beside the handle it leaves, when its block has several ports. A line that leads back runs dashed and orange: between two rows of blocks it goes through the gap between them, otherwise in a lane around the blocks, never behind one. A port that leads nowhere shows as a red stub with **+ port · connect**. The legend on the board explains the lines and the badge of a block that waits for all its incoming branches.

### Inspector

The panel on the right edits the selected block: its id (click to rename), what it does, its preset with the start of its task, its ports, outputs and version, the task or the instructions it adds, **Ports & connections**, its model, and rarer switches under **More**. An agent block shows what the Factory tells it before its task (see [Agents](workflow-reference.md#agents)).

With nothing selected, it shows the settings of the workflow:

| Group | Settings |
| --- | --- |
| General | Display name; the context every agent gets first. |
| Agents | Default model profile, **Model profiles…**; **The workflow runs the checks** (`runsChecks`); the label for questions. |
| Runs | A git worktree for each run; keep the worktree, keep the sessions when a run finishes; round limit; days to keep finished runs; concurrency key. |
| Automations | The CodeAlta automations that start this workflow, with **New automation…** (see [Automations](automations.md)). |
| Latest runs | The last runs of the workflow; **All →** opens the Runs view filtered to it. |
| Script API | The declarations a script can import. |

The **⋯** menu beside the workflow in the bar renames it (also between the project and `shared/`), duplicates it with its scripts, or deletes it; save or discard your changes first. Runs in progress keep their definition and go on.

### Saving

- **Save** writes `workflow.json` even while problems remain. The bar counts them; its list names each with its block, and a click shows the block, whose inspector says how to fix it. Runs start only once there are none. A new script block gets a starter `.ts` or `.js` file; **Open script** opens it in CodeAlta's editor.
- **Discard** goes back to the saved file.
- When `workflow.json` changed on disk since the canvas read it, saving asks to **Reload** or **Overwrite**.
- **Start run…** starts the saved version of the workflow shown.

## Runs

<picture>
  <source media="(prefers-color-scheme: light)" srcset="img/factory-run-running-light.webp">
  <img alt="A run of issue-to-merge while its implement block runs: the blocks still to come are dimmed, and the Steps tab lists the steps, newest first" src="img/factory-run-running-dark.webp">
</picture>

### The list

- **Tiles** count the runs that **need you** (an agent asks, a decision waits, or a block failed), that run, that failed and that finished; a tile filters the list. The **Runs** tab of the header shows the count of those that need you.
- **Search** by task, issue or run id, **filter** by workflow, and **group** by state, day, source, issue or pull request, workflow, or concurrency key. While a filter is on, a line above the list says which and how many of the runs it shows, with **Show all**.
- **Each row** shows how the run started (**Canvas**; **Agent**, for `alta factory start` in a session, whose **Open session** in the details opens it; **alta command**, from a terminal or an automation; **Trigger**, for runs of earlier versions), where it stands, and the action it needs: **Answer**, **Decide…**, **Retry**, or cancel.
- **New run…** chooses a workflow and starts it; **Clean up…** removes the finished and cancelled runs that ended more than a number of days ago (see [The life of a run](operations.md#the-life-of-a-run)).

### Starting a run

The dialog takes the source of the task (text, a GitHub issue, a pull request, or a work item of the project), instructions to add, the target branch, and the [concurrency key](automations.md#concurrency-keys).

<picture>
  <source media="(prefers-color-scheme: light)" srcset="img/factory-start-dialog-light.webp">
  <img alt="The Start a run dialog: the workflow, free text as the source of the task, the target branch main, and the concurrency key" src="img/factory-start-dialog-dark.webp">
</picture>

### Following a run

Click a run to open it. Its graph changes as each block runs, and the side panel has three tabs:

- **Steps** lists the steps, newest first, as short cards; a click on a block of the graph goes to its step. **Answer…**, **Decide…**, **Read** or **Show output** opens the step in a large dialog over the canvas, whose arrows go to the step before or after: the questions of its agent with their answers, its result as Markdown, the output of its command, or the decision. **Open session** on the card, or **View in session** in the dialog, opens the whole conversation of an agent; a session that was archived when the run finished comes back to be read.
- **Details** holds the task, the source, the base commit, the worktree and the concurrency key, and, once the run finished or was cancelled, **Remove worktree** (only when clean) and **Delete run**.
- **Report** shows the completion report, also as Markdown to copy.

A `flow` block shows the most urgent state inside it (such as `running · tests`); a click on it opens the subflow with the states of its blocks.

### Answering and deciding

<picture>
  <source media="(prefers-color-scheme: light)" srcset="img/factory-run-waiting-light.webp">
  <img alt="The decision at the approval block of issue-to-merge: what the workflow asks, the summary of the run, a note for the blocks that follow, and the buttons merge, rework and stop" src="img/factory-run-waiting-dark.webp">
</picture>

- **A question** of an agent shows on its step card, and CodeAlta sends a notification. **Answer…** opens the step with an answer field; the answer goes to the agent's session as its next prompt. For a run from an issue or pull request, it is posted there too. See [Questions](workflow-reference.md#questions).
- **A decision** shows what the block asks (its `prompt`), a summary of the run when the block has one, the outputs of the blocks that lead to it, a note, and a button for each port. The note goes to an agent that the chosen port leads to, such as `implement` after **rework** (see [Decisions](workflow-reference.md#decisions)).
