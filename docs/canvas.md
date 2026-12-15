# The canvas

The **Factory** canvas of a project builds its workflows and follows their runs. Open it with Search (`Ctrl+P` → "Open canvas: Factory") or with `alta canvas open factory`. Its header switches between three views: **Editor** builds workflows, **Runs** follows them, and **Insights** counts how they do. The canvas keeps the view, the workflow and the run you had open, also in a window of its own; the filters of the Runs view start empty each time.

**Factory settings…** in the **⋯** menu beside the workflow, in the bar of the Editor, opens the page for the whole plugin (see [Operations](operations.md#the-settings-page)).

## Editor

![The Editor view: the palette of agents and steps on the left, the issue-to-merge workflow with its loops in the middle, and the inspector of the review block from a preset on the right](img/factory-editor-dark.webp)

If the Factory cannot read the workflow format, the Editor shows the [original JSON, read-only](img/factory-editor-read-only-dark.webp). Use a Factory that supports that format. **Overwrite** cannot bypass this check if the file changed while you were editing.

A download arrow with a dot beside **Factory** means a newer stable release is available. Click it to open [Factory settings](operations.md#the-settings-page). Opening the page does not install anything.

The canvas follows changes to the window's light or dark theme without reopening the tab.

### Building

- **New workflow** in the menu **···** of the workflow makes one (in the bar while the project has none); the bar chooses among the workflows of the project and the shared ones (`shared/<name>`).
- **Palette:** drag a block onto the board, or click it to add it after the selected block, joined to its first port that leads nowhere. Its groups open and close, and its search also finds templates: **Agents** (the general agent and the [presets](workflow-reference.md#agent-presets), each with its description and whether it is the project's or shared), **Steps** (script, command line, Quality gates, human decision, subflow and its exit, end), **Git** (the repository of the run) and **GitHub** (labels, comments and `gh` on the issue or pull request of the run, and **Merge pull request**, which waits for the checks and merges the approved commit). Templates add a block filled in, such as *Replace a label* or *Diff against the base*.
- **Connecting:** drag from a free output onto a block. To add another branch, click the output and then the new target, or use **Ports & connections** in the inspector.
- **Moving handles:** drag a connected dot around its block to place it on any edge. Drop an input on a different block to redirect the line. To move a source, drop it on a specific output or a block with only one output. A shared output moves all its branches on the same card; reconnect individual branches on the line. Escape cancels.
- **[Reshape a line](img/factory-editor-line-dark.webp):** drag a horizontal stretch up or down, a vertical stretch left or right, or a bend in either direction. On a long stretch, drag near an end to add a bend. The first and last stretches carry their attachments along the block. The line snaps to nearby bends and centres. Escape cancels a preview. Release to keep it in the draft; save to keep it in the workflow. Runs are read-only.
- **[Reset a route](img/factory-editor-sides-dark.webp):** right-click the line for **Reset route** or choose a side for either end. A shared output moves all its branches; resetting one line leaves that output alone. Choose **Automatic** for the shared output to release it. With the line focused, use [ and ] to cycle through stretches and bends, the arrow keys to move them, Delete on a bend to remove it, or R to reset.
- **Outline:** lists `start`, the blocks in the order of `workflow.json`, and `end`, with the problems of each; a click selects one and brings it into view.
- **[Customize a block](img/factory-editor-appearance-dark.webp):** select it and open **Appearance** in the inspector. Give it a title without changing its id, choose a color and icon, or leave them to the block type. A description replaces the technical detail on the card. Drag a corner or edge to resize it. Small cards keep the title, icon and connection handles; taller cards show more text and the output names. **Automatic size** keeps your other choices. **Reset appearance** clears all five choices without moving the block or changing its connections.
- **Arrange blocks:** above the board, **Compact** folds the workflow into balanced rows of up to four columns. **Horizontal** runs left to right, **Vertical** top to bottom. Each button resets all manual attachment sides, offsets and bends, then fits the new layout. Dragging individual blocks preserves manual routes. Save to keep the new layout or discard to restore the saved one. Workflows without positions open in **Compact**.
- **Fit view:** the button by the zoom controls fits the workflow between the palette and inspector. The fitted view follows changes in the available space. Pan or zoom manually to keep your own view until you choose Fit view or arrange the blocks again.
- **Undo and redo:** use the two curved arrows by the zoom controls, or Cmd/Ctrl+Z and Cmd/Ctrl+Shift+Z (also Ctrl+Y). In text fields the shortcuts edit the text. One drag or resize is one step. Undoing an arrangement brings back the manual routes. The editor keeps up to 100 changes across saves in the same draft; save again to write an undo to disk. Discarding or switching workflows clears the history. Undo affects the workflow definition, not separate files such as a script or a newly extracted subflow.
- **Copy, cut and paste:** select blocks and use Cmd/Ctrl+C, X and V, or the buttons beside the zoom of the board. Connections between the selected blocks and their layout stay; an id that exists gets a suffix (`lint-2`). The clipboard stays when you switch workflows, so blocks move between a workflow and a subflow (save after cutting). A script block pastes only into its own workflow, since its file lies in its folder.
- **Move into a subflow:** select several blocks (Shift-drag or Cmd-click), name the subflow and click **Move into a subflow**: they become a workflow of their own and a `flow` block in their place. The connections into them must reach one entry block; the ones out of them become `exit` blocks. Script blocks cannot move into a subflow yet.
- **Subflows:** **Open subflow** on a `flow` block opens it, **Back to …** returns.

### Reading the graph

A block shows its type, model tier when set, a short detail and its connected outputs. Hover over a block to thicken its connections or over a line to see its port name. The rest of the board stays at the same brightness. Return paths run dashed and orange, between rows or alongside a column. A port that leads nowhere shows as a red stub with **+ port · connect**. The way a failure takes (the `error` port) runs red and dash-dotted, named `error`. The legend on the board explains the lines and the badge of a block that waits for all its incoming branches.

### Inspector

The panel on the right edits the selected block: its id (click to rename), what it does, its preset with the start of its task, its ports, outputs and version, the task or the instructions it adds, **Ports & connections**, its model, and rarer switches under **More**. An agent block shows what the Factory tells it before its task (see [Agents](workflow-reference.md#agents)).

![The inspector of a Quality gates block: its three checks in order, each with its name and command, Add check, and whether the first failure stops the others](img/factory-editor-gates-dark.webp)

- **What it reads** of an agent, and of a human decision (`wait` block) with a summary, chooses the source in its prompt, whole or as a summary, and the blocks whose results it reads (see [What an agent reads](workflow-reference.md#what-an-agent-reads)).
- **[Sends back at most](img/factory-editor-limit-dark.webp)** under a connection that leads back, in **Ports & connections**, gives that connection a limit of its own; empty, it has the limit of the workflow (see [Loops and their limit](workflow-reference.md#loops-and-their-limit)).
- **error** in **Ports & connections** of a block that can fail chooses where the run goes when it fails; empty, the run stops there (see [Ports and connections](workflow-reference.md#ports-and-connections)).
- An **end** block chooses its **Outcome**: success, stopped or failed (see [How a run ends](workflow-reference.md#how-a-run-ends)).
- **Environment** of a command, Quality gates, git, gh or script block lists the variables of its commands. Reference a secret as `${secret:NAME}`, never write its value: CodeAlta keeps the secrets under **Settings > Secrets and environment** (see [Environment and secrets](workflow-reference.md#environment-and-secrets)).

With nothing selected, it shows the settings of the workflow:

| Group | Settings |
| --- | --- |
| General | Display name; the context every agent gets first. |
| Agents | Default model profile, **Model profiles…**; **The workflow runs the checks** (`runsChecks`); the label for questions. |
| Runs | A git worktree for each run; keep the worktree, keep the sessions when a run finishes; the limit of a way back; days to keep finished runs; concurrency key. |
| Inputs | The values a run starts with: name, label, required, choices, pattern, default and description of each (see [Inputs](workflow-reference.md#inputs)). |
| Repositories | The further repositories a run works in: name, label, description and target branch of each (see [Repositories](workflow-reference.md#repositories)). A command, Quality gates, git, GitHub or merge block then has a **Repository** choice in its inspector, and the placeholders of the repositories to click. |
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

![A run of issue-to-merge while its Quality gates run: implement is done, the blocks still to come are dimmed, and the Steps tab lists the steps, newest first](img/factory-run-running-dark.webp)

### The list

![The Runs view: tiles count the runs that need you, run, failed and finished; one run asks a question, two wait for a decision, one runs its checks, and the finished runs say what they cost, how often work was sent back and how their result was judged](img/factory-runs-waiting-dark.webp)

- **Tiles** count the runs that **need you** (an agent asks, a decision waits, or a block failed), that run, that failed and that finished; a tile filters the list. The **Runs** tab of the header shows the count of those that need you.
- **Search** by task, issue or run id, **filter** by workflow, and **group** by state, day, source, issue or pull request, workflow, or concurrency key. While a filter is on, a line above the list says which and how many of the runs it shows, with **Show all**.
- **Each row** shows how the run started (**Canvas**; **Agent**, for `alta factory start` in a session, whose **Open session** in the details opens it; **alta command**, from a terminal or an automation; **Trigger**, for runs of earlier versions), where it stands (a finished run that ended as stopped or failed says so beside **finished**, how often its work was sent back, and a cancelled run why, when the person said it), what its agents cost, the verdict on it, and the action it needs: **Answer**, **Decide…**, **Retry**, or cancel. A run started in the place of another one says which. Cancelling asks why, in a few words that stay with the run; the field may stay empty. **Retry** resumes from the failure. **Run again from the start** repeats every call in the failed block (see [Calls are recorded](workflow-reference.md#calls-are-recorded)).
- **Retrying Quality Gates:** a successful check runs again if the files or HEAD changed, or if there is no recorded Git evidence. Outside Git, every check runs again. If Factory cannot read the Git snapshot, the run stays blocked. [Check the worktree and the gate output](workflow-reference.md#blocks) before retrying.
- **New run…** chooses a workflow and starts it; **Clean up…** removes the finished and cancelled runs that ended more than a number of days ago (see [The life of a run](operations.md#the-life-of-a-run)).

### Starting a run

The dialog takes the source of the task (text, a GitHub issue, a pull request, or a work item of the project), instructions to add, the [inputs](workflow-reference.md#inputs) of the workflow (a list for one with choices, its default filled in, a required one marked `*`), where each [further repository](workflow-reference.md#repositories) of the workflow lies (a full path, or the id or slug of a project; what the latest run of the workflow used is filled in), the target branch, and the [concurrency key](automations.md#concurrency-keys). **Start run** says why it cannot start yet, such as a required input without a value.

![The Start a run dialog: the workflow, free text as the source of the task, the target branch, and the concurrency key](img/factory-start-dialog-dark.webp)

### Following a run

Click a run to open it. Its graph changes as each block runs, and the side panel has four tabs.

A dot on the graph is a token of the run: it shows where the run stands. It sits at the end of the connection it came by, just before its block, or beside the input of the block when nothing led it there, as after the start. Its colour says what happens there: blue and pulsing, the block works; yellow, a person decides there or an agent waits for an answer; grey, it waits on a connection into a block for the other branches, as a block that waits for all its incoming branches does, and any block while another branch is still on its way to it; red, the run stands still there, as the block failed, reached its limit or the run was cancelled. Branches side by side have a token each, and a block that branches of different lengths lead to can hold two. A token new at a block rides once along its connection, unless the system reduces motion; hovered, it says what it means, and a screen reader hears that with its block, and is told when a token comes to rest where you are needed or where the run stands still. In a collapsed subflow the token is at the subflow block, in the subflow opened over the board at its own block. A run that finished, or that another run continues, has none.

![A run of the parallel review: two reviewers delivered, and their grey tokens wait before the synthesis, which waits for all of them; the blue token of the third, which still works, sits before its block](img/factory-run-token-dark.webp)

In a run that continues another, a block whose result it carried over shows as done with a dashed border and the word *carried*, apart from the blocks the run ran itself, and a subflow all of whose rounds were carried shows so too; one whose result a block of another id made, given to it when the run was continued, says *was* and that id. A block its token passed on the way without a result says *passed without a result*. The connections that stand out are those the run took: the ports its token passed blocks by, then those of the rounds it ran; a carried result whose port the way did not take draws no connection. Under the head of the run a line says what the whole run cost, how long it took and how much of that it waited for you. Once the run has ended, the same line asks **How did it turn out?**: one click on **good**, **acceptable** or **bad** is the verdict on its result, with a few words why when you like (the same as `alta factory verdict`).

A run that is running or blocked shows a notice under its head when its workflow has changed since it started: when the preview below would list a change (another name of the workflow, or where a block is drawn, is none), and when the workflow can no longer be loaded, which the preview then says instead of a list of changes. The run, and a retry in it, go on with the workflow it started with (see [A run keeps its workflow](workflow-reference.md#workflow-reference)). The notice offers both ways on, each with what follows from it:

- **Continue with the new workflow…** goes on in the worktree of the run, as a new run, and keeps the work there. It opens the preview below.
- **Discard and start again…** asks once more, then cancels the run and starts the workflow as it is now, from the same source with the same task, inputs and repositories. It does not take over the worktree of the run: the work stays behind in it.

A run without a worktree of its own has nothing to continue in: it has only the second way, and the notice says so.

![A run that waits for its owner while its workflow has changed: the notice with the two ways on, continuing in the worktree and starting again](img/factory-run-changed-dark.webp)

**Continue…** in the head of a run that works in a worktree of its own does the same when its workflow has not changed: it goes on in that worktree as a new run, with the workflow as it is now. While the notice is there, the notice holds it instead. **Continue from here…**, above the block you selected on the graph of such a run (in a subflow opened over the board, one of its blocks), opens the same preview with that block as where the run goes on.

The preview shows on the run itself, and nothing runs yet. A band over the board says so, **Preview – nothing runs yet**, and holds **Continue**, **Cancel** and **Refresh the preview**; the focus goes there as the preview opens. Cancel, Escape (which first closes a subflow opened over the board), another run or another view end it, and nothing of it is kept: the run is shown again as you left it, with the blocks you had selected, the subflows you had open and the board where you had it, and the focus goes back to where it was. The board shows the workflow the run would continue with: a block new in it is marked *new*, a changed one *changed* (a subflow when a block in it is), the results the new run carries stand at their blocks as *carried*, as they will once it continues, and its tokens stand where the new run would stand, and do not move; hovered, a token says what the new run would do there. In the place of the steps, the panel asks first for what the new run is to do: where it carries the results of the run, that is a choice, and empty, the new run keeps the task of the run; from the start, it is needed. Under it a row each says, with a mark (fine, a note, a warning, or what keeps it from continuing), what continuing does, in one line; a row with a warning, or with what keeps it from continuing, is open, a click opens the others:

- **Where it goes on:** the blocks where the run stood, by their names, and how many results it carries; or at the start, with every check and review anew and nothing carried; or, as what keeps it from continuing, that it cannot go on there, with why (an entry the way does not reach, one the workflow no longer has). That is what the preview of the service says: a run that had finished stood nowhere and begins at the start. **Go on at** lists the blocks named instead; with none, the run goes on where it stood. Add a block of the workflow as the preview read it, end blocks and blocks of subflows included, or take one away: several go on side by side, a token at each, and **Name these, to change them** puts the blocks where the run stood into the list, to move one of them. **From the start, carry nothing** begins afresh. Each change asks for a new preview, which says whether the way reaches the blocks named, and continuing goes on with what the preview shown says. The details list the blocks the token passes on the way, with the port each takes. Going on behind a block, at the beginning of its connections, and resetting the counter of a connection are commands for now (`alta factory continue --from owner.rework`, `--reset`, `alta factory returns reset`); the canvas cannot choose either yet. For a preview that goes on behind a block, the row names it as *owner → rework*, and lists under **Connections crossed** each connection of that port with what it counts: *counts: 2 of 3* for one that sends work back, across continued runs, or *leads on, counts nothing*; one whose limit would be passed is what keeps it from continuing.
- **Results it brings:** how many results of the run the new run takes as its own, each with its round and port, and *was* with the id of the block that made it when that was another; a warning names one whose block was changed since, or is given other values, and one that a later round of its block did not confirm, which a merge does not take as a passed check.
- **Gates it skips**, a warning: the Quality gates blocks the token passes without a result of their own that took the port it takes. A merge of the new run does not check them, and its report names them; a box to tick asks for a word of its own, for the preview it was ticked at.
- **Another way**, a warning, when the way to where the run goes on leaves a block by another port than its result took.
- **Passed without a result:** the blocks the token passes that have no result, such as one new before where the run stood; they do not run. A warning names the blocks that name them in their `reads` or a placeholder, which find nothing of them; an agent without `reads`, which reads every result there is, finds none of them either.
- **Beside the way**, a note: blocks the way cannot pass, as they have no result or one whose port no longer leads on; each gets a token of its own and runs.
- **Results it leaves**, a note: those of blocks the workflow no longer has and of end blocks, each with why; the agents of the new run are told of them as history. The Factory knows a block by its `id`, not by its label: a block whose id changed is another block to it, and its result stays behind. For such a result, **The block it is now** offers the blocks of the workflow it can be given to (those that have no round in the run, but end blocks, and none another result is given to); chosen, the new run carries it as a result of that block, and **None: leave it** takes that back. A block the run stood at says so: while no block is named to go on at, giving it to the block it is now also moves where the run goes on there, and until then the row is a warning; blocks named win over where the run stood. When the service refuses a mapping, the row says why, and **Continue** stays off.
- **Workflow:** the workflow by its name, and how it differs from the one the run started with (blocks new, changed and removed, connections, settings), or that it is unchanged; where it is read from, and the field to choose another. When the workflow of the run no longer exists, none is chosen for you: the row asks for one, and nothing more is shown until you choose. Where a shared workflow and one of the project have the same name, the row and the field say which is which.
- **Your work stays:** how many changed or new files are kept as a checkpoint first, and in how many places the checkpoint is not complete (a large file, one that may hold a secret, a repository inside the worktree, a submodule with changes, a Git LFS file of which only the pointer is kept); the worktree the new run works in.
- **Inputs**, when the workflow has any: the values the new run starts with, and those left out.
- **Project and worktree:** how many paths the project changed since the commit both come from, and how many of them the worktree changed too; that the project has not changed; or that the two cannot be compared.
- **Outside the repository:** what the run did outward and what the workflow can do, as far as it is recognised: only blocks made for it, and of the run only those that finished, not one that failed on its way. While the run or the workflow has agents, commands, checks or scripts, or the workflow cannot be loaded, the row is a note that says so, never an all-clear; otherwise it says that nothing was recognised. When the run acted outward already and the workflow can do so again, a box to tick asks for a word of its own.

Why the run cannot be continued, or why it cannot be continued with this workflow (it cannot start, it works in no worktree, or it names a repository the run did not work in), stands above the rows. Each change of what is asked reads the preview again: the one shown stays, marked as being updated, until the next is read. After you brought files over to the worktree, **Refresh the preview** reads it again, with the workflow as it is then, and keeps what you wrote; a screen reader is told when the preview is shown and each time it was read again, what it found, and when the new run needs a task. Beside **Continue** the band says what keeps it from continuing yet. **Continue** goes on as the preview shown says it, with its confirmation. While it is sent, the band says so, nothing in the preview can be changed, and Cancel and Escape do nothing: it cannot be taken back. A run on its way ends as continued, and the new one opens; when you went to another run or view meanwhile, a notification says which run continued it, and what you are looking at stays (see [Continuing a run](operations.md#continuing-a-run-with-the-workflow-as-it-is-now)). A run says which run it continues and which run continues it; a click goes there.

![The preview of continuing a run with the changed workflow: the band says that nothing runs yet, the board shows the changed review and the results the new run carries, and its token waiting before approval; beside it, what the new run is to do, where it goes on and the results it brings](img/factory-run-continue-dark.webp)

![The preview opened with Continue from here at publish, while the review is called code-review in the workflow now: on the board code-review is new and carries the result of review, given to it under the results it leaves, and Go on at lists publish](img/factory-run-continue-map-dark.webp)

- **Steps** lists the steps, newest first, as short cards; a click on a block of the graph goes to its step. A card says what the agents of the step cost and which models answered, where a decision was made, from which block the work came back when the round runs because it was sent back, and what the block said was wrong, with where the fault lay (see [The result](workflow-reference.md#the-result)). **Answer…**, **Decide…**, **Read** or **Show output** opens the step in a large dialog over the canvas, whose arrows go to the step before or after: the questions of its agent with their answers, its result as Markdown, the output of its command, or the decision. **Open session** on the card, or **View in session** in the dialog, opens the whole conversation of an agent; a session that was archived when the run finished comes back to be read. In a run that continues another, the rounds it carried over stand below the rounds it ran, under a line that says from which run they were carried over (a click goes there); each is marked *carried*, and says *was* with the id of the block that made it when that was another, when its block was changed since or is given other values, when a later round of its block did not end as done (it failed, was cancelled or reached its limit), and, after more than one continue, in which run it was made (a click goes there). **Decide…** and a step opened to read show the same marks. They count for none of the costs, times and ways back of the run, which the service says per round.

  ![A run that continues another: on the board the blocks whose results it carried over show dashed and carried, implement with the id of the block that made its result, and Continue from here above it, as it is selected; under the steps it ran a line says from which run the carried rounds come, each marked carried](img/factory-run-carried-dark.webp)
- **Details** holds the task, the source, the outcome and the inputs, the base commit, the worktree (for a run that was continued: handed over, and to which run), the further repositories (target branch, pinned commit, folder and worktree of each), the concurrency key and the [checkpoints](operations.md#checkpoints) of the run with what each leaves out, **Keep a checkpoint** for a run that owns its worktree, and, once the run finished or was cancelled, **Remove worktree** (only when clean; with further repositories it names how many worktrees, and removes each one git lets go; for a run that was continued, only those of repositories the run that continues it did not take over) and **Delete run**.
- **Events** lists what happened to the run besides the results of its blocks, the oldest first: its start, a failure, a retry, a round limit, a decision, a checkpoint, a cancel with its reason, the run that continues it, its end and a verdict, with who did it where that is kept. A retry does not remove the failure before it.
- **Show output** on Quality gates lists its checks: one that failed with the end of its output, one that passed with what it printed last, to open. In a Git repository it shows the checked tree and its base commit. On a merge it shows how the PR head compares with the gates and which rounds and decisions led to it. See [which code passed](workflow-reference.md#blocks).
- **Report** shows the completion report, including the Git comparison, also as Markdown to copy.

![A finished run of issue-to-merge: under its head the verdict good and what the run cost; the review sent the work back once, and the step of the second round says where the work came back from, what the problem was and where the fault lay](img/factory-run-finished-dark.webp)

![A step opened to read: the review of the first round, which sent the work back, with its findings and the problem in one sentence](img/factory-run-step-dark.webp)

![The result of a Quality gates block that failed: build passed, with what it printed last to open, format failed with the end of its output, tests did not run, and the block the run goes on with](img/factory-run-checks-dark.webp)

![The Events tab of the same run: its start, a failure of publish and the retry in the canvas, the decision at approval, its end and the verdict](img/factory-run-events-dark.webp)

A `flow` block shows the most urgent state inside it (such as `running · tests`); a click on it opens the subflow with the states of its blocks.

### Answering and deciding

![The decision at the approval block of issue-to-merge: what the workflow asks, the summary of the run, a note for the blocks that follow, and the buttons approve, rework and stop](img/factory-run-waiting-dark.webp)

![A question of the agent of implement, opened from its step card: what it asks, and the field for the answer](img/factory-run-asking-dark.webp)

- **A question** of an agent shows on its step card, and CodeAlta sends a notification. **Answer…** opens the step with an answer field; the answer goes to the agent's session as its next prompt. For a run from an issue or pull request, it is posted there too. See [Questions](workflow-reference.md#questions).
- **A decision** shows what the block asks (its `prompt`), a summary of the run when the block has one, the outputs of the blocks that lead to it, a note, and a button for each port. The note goes to an agent that the chosen port leads to, such as `implement` after **rework** (see [Decisions](workflow-reference.md#decisions)).

## Insights

![The Insights view for issue-to-merge over 30 days: tiles for its runs, where work went back and where the agents saw the fault, each block with its first pass and its share of the cost, the checks and the decisions](img/factory-insights-dark.webp)

Insights is where the Factory begins to learn from its own runs. For now it is an overview: it shows what repeats, and a person, or the [retrospective](samples.md) with a person's approval, draws the conclusions.

Insights shows the [counts of the runs](operations.md#counting-the-runs) of a workflow, as `alta factory stats` gives them. No model is used; the view loads at once, and **Count again** reads them anew.

- **Workflow, Period and Runs** choose what is counted: one workflow of the project, the runs that started in the last days, and one group of them, such as those from an issue with the label `bug`. Runs on different kinds of task are best counted apart.
- **From – to…** in **Period** counts the runs that started between two moments instead: a day and a time each, in the time of this computer; without an end, up to now. It begins with the days that were shown.
- **[A single run](img/factory-insights-run-dark.webp)** in **Runs** counts one run alone, of those that started in the period: what sent its work back, how each of its blocks did, what it cost. **Open the run** goes to it.
- **The tiles** say how the runs ended, how often work was sent back and in how many runs, what a person had to do that the workflow did not plan (questions, retries, cancels, restarts, round limits), how long a run took and how much of that it waited for a person, and what the runs cost. A tile for verdicts shows once a run has one.
- **Where work goes back** is the centre of the view: which block and port sent work back to which, how often and in how many runs, where the agents saw the fault (in the work, in the check, or in the environment), which checks had failed, and, to open, what the agents said the problem was. A click on a sentence opens its run.
- **Blocks** shows for each step how often its first round was its last, how long it takes, how often it asked a person, its share of the cost and the models that answered. Two models in one row mean that a second model of a tier took over.
- **Checks** and **Decisions** show which check of a Quality gates block fails and whether in the first round, and what was chosen at each wait block, by whom, and how long it waited. A port chosen three times or more in a row is marked: it says how often, not why.
- **Versions of the workflow** puts the same counts side by side for each version. A version with fewer than ten runs is dimmed and says that it is too few to compare.
- **Ask an agent…** opens a session of the project in which an agent reads the counts shown, for the workflow, period and group chosen, and at most five of the runs behind what repeats, and says what it would change. It changes nothing, and only this costs tokens; you go on in the session.

![Further down in Insights: the checks of the Quality gates with how often each failed, the decisions at the wait block with a hint when the same port was chosen many times in a row, and the two versions of the workflow side by side](img/factory-insights-more-dark.webp)

The counts of a run kept before the Factory recorded them are partly empty: no cost, and nobody named at a decision. The sentences of the agents come from the runs that are still kept.
