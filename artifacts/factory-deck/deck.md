---
slides: 1
title: "CodeAlta Factory"
lang: en
theme: midnight-tech
canvas: { width: 1920, height: 1080 }
defaults: { layout: content, transition: fade, mode: dark }
chrome: { footer: "CodeAlta Factory", number: true }
layouts:
  hero: { recipe: title, chrome: hide }
  closing: { recipe: title, chrome: hide }
  split: { recipe: two-column }
  shot: { recipe: content-chart }
  code: { recipe: content-chart }
fonts: { display: "'Space Grotesk', -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif", body: "Inter, -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif", mono: "'JetBrains Mono', 'Cascadia Code', ui-monospace, monospace" }
---

<!-- slide id="intro" layout="hero" section="Opening" -->
::: slot {name=kicker}
Open source · A plugin for CodeAlta
:::

# CodeAlta<br><span class="accent">Factory</span>

Workflows of agents, checks and decisions: from an issue to a merged pull request.

::: slot {name=meta}
<div class="roles-row"><span class="chip agent">Agents think</span><span class="chip flow">The workflow checks</span><span class="chip person">People decide</span></div>
:::

::: frame {#hero-graph x=1004 y=214 w=824 h=648 enter=fade}
<div class="graph">
<svg viewBox="0 0 764 600" role="img" aria-label="A small workflow: implement, gates, review, approval and merge, with loops back to implement">
<defs>
<marker id="mh-e" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path class="m-edge" d="M0,0 L10,5 L0,10 z"/></marker>
<marker id="mh-l" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path class="m-loop" d="M0,0 L10,5 L0,10 z"/></marker>
</defs>
<path class="e" d="M320,120 H436" marker-end="url(#mh-e)"/>
<path class="e" d="M594,170 V252" marker-end="url(#mh-e)"/>
<path class="e" d="M444,310 H328" marker-end="url(#mh-e)"/>
<path class="e" d="M170,360 V442" marker-end="url(#mh-e)"/>
<path class="e" d="M320,500 H556" marker-end="url(#mh-e)"/>
<path class="e-loop" d="M560,70 V28 H170 V62" marker-end="url(#mh-l)"/>
<path class="e-loop" d="M480,260 V215 H250 V178" marker-end="url(#mh-l)"/>
<rect class="e-label-bg" x="334" y="16" width="62" height="24"/><text class="e-label loop" x="365" y="34" text-anchor="middle">fail</text>
<rect class="e-label-bg" x="322" y="203" width="86" height="24"/><text class="e-label loop" x="365" y="221" text-anchor="middle">rework</text>
<g class="agent"><rect class="n-box" x="20" y="70" width="300" height="100" rx="14"/><rect class="n-bar" x="20" y="70" width="8" height="100" rx="4"/><text class="n-name" x="50" y="116">implement</text><text class="n-desc" x="50" y="148">writes the change</text><text class="n-tag" x="302" y="100" text-anchor="end">AGENT</text></g>
<g class="flow"><rect class="n-box" x="444" y="70" width="300" height="100" rx="14"/><rect class="n-bar" x="444" y="70" width="8" height="100" rx="4"/><text class="n-name" x="474" y="116">gates</text><text class="n-desc" x="474" y="148">build · lint · tests</text><text class="n-tag" x="726" y="100" text-anchor="end">NO MODEL</text></g>
<g class="agent"><rect class="n-box" x="444" y="260" width="300" height="100" rx="14"/><rect class="n-bar" x="444" y="260" width="8" height="100" rx="4"/><text class="n-name" x="474" y="306">review</text><text class="n-desc" x="474" y="338">reads the diff</text><text class="n-tag" x="726" y="290" text-anchor="end">AGENT</text></g>
<g class="person"><rect class="n-box" x="20" y="260" width="300" height="100" rx="14"/><rect class="n-bar" x="20" y="260" width="8" height="100" rx="4"/><text class="n-name" x="50" y="306">approval</text><text class="n-desc" x="50" y="338">approve · rework · stop</text><text class="n-tag" x="302" y="290" text-anchor="end">YOU</text></g>
<g class="flow"><rect class="n-box" x="20" y="450" width="300" height="100" rx="14"/><rect class="n-bar" x="20" y="450" width="8" height="100" rx="4"/><text class="n-name" x="50" y="496">merge</text><text class="n-desc" x="50" y="528">the approved commit</text><text class="n-tag" x="302" y="480" text-anchor="end">NO MODEL</text></g>
<circle class="done" cx="594" cy="500" r="32"/><path class="done-mark" d="M580,500 L590,511 L609,489"/>
</svg>
</div>
:::

::: notes
The Factory is a plugin for CodeAlta Desktop and a local service. It turns the way a team works, from an issue to a merged pull request, into a workflow: agents where judgement is needed, steps that just run everywhere else, and a person where a decision matters. The three colours come back on every slide: pink for agents, teal for steps without a model, amber for people.
:::

---

<!-- slide id="problem" layout="split" section="Why" -->
::: slot {name=title}
The problem {.kicker}

# The agent says “done”. Says who?
:::

::: slot {name=left}
<div class="chat">
<div class="bubble agent"><span class="who">Agent</span>Implemented the fix. <b>All tests pass.</b> Committed, pushed, and the pull request is open.</div>
<div class="doubt">Did the tests run?<br>On which commit?<br>Who approved the merge?</div>
</div>
:::

::: slot {name=right}
<div class="risks">
<div class="risk"><b>It can skip a step.</b><span>A prompt asks for the build, the lint and the tests. It cannot make sure they ran.</span></div>
<div class="risk"><b>It can report what it did not do.</b><span>“All tests pass” is the word of the agent, not an exit code.</span></div>
<div class="risk"><b>It spends tokens on plumbing.</b><span>Every <code>git push</code>, label and comment goes through a model: slow and costly.</span></div>
</div>
:::

::: notes
A factory made of agent prompts alone asks the agent to run the tests, to stay in scope and to open the pull request, and trusts it to. An agent is good at judgement and bad at being a checklist. As soon as the work is a process of a team, somebody has to be able to answer these three questions.
:::

---

<!-- slide id="why" layout="content" section="Why" mode="light" -->
::: slot {name=title}
Why workflows, not only prompts {.kicker}

# Prompts ask. Workflows make sure.
:::

<div class="compare">
<div class="c-head"></div><div class="c-head">Prompts alone</div><div class="c-head new">A Factory workflow</div>
<div class="c-topic">Build, lint, tests</div><div class="c-old">“Run the tests before you finish.” The agent decides whether it does.</div><div class="c-new">Quality gates run after the agent, every time. The <b>exit code</b> decides.</div>
<div class="c-topic">git, gh, labels, merging</div><div class="c-old">Every step goes through a model: tokens and time.</div><div class="c-new">They run as they are: <b>no model, no tokens</b>.</div>
<div class="c-topic">What comes next</div><div class="c-old">The agent decides, on its own word.</div><div class="c-new">The <b>graph</b> decides, and a <b>person</b> where it matters.</div>
<div class="c-topic">The process</div><div class="c-old">Lives in a prompt that drifts.</div><div class="c-new">A file in the repository, <b>reviewed like code</b>.</div>
</div>

::: notes
This is the reason the Factory exists. What must happen is no longer a sentence in a prompt: it is a block of the workflow. The run goes on only through the port pass of the checks, and on fail the agent gets the output of the check that failed.
:::

---

<!-- slide id="roles" layout="content" section="Why" -->
::: slot {name=title}
Why the Factory {.kicker}

# Three kinds of work, each where it belongs
:::

<div class="pillars">
<div class="pillar agent"><em>Agents</em><h3>do what needs judgement</h3><p>Implementing, reviewing, planning, writing for people. Each on the model tier its work needs.</p></div>
<div class="pillar flow"><em>The workflow</em><h3>does what must happen</h3><p>Build, lint and tests, <code>git</code> and <code>gh</code>, labels, comments, the merge. Every time, without a model.</p></div>
<div class="pillar person"><em>People</em><h3>decide where it matters</h3><p>Approve, send back with a note, or stop. And answer when an agent asks instead of guessing.</p></div>
</div>

::: notes
The whole product in one sentence each. Agents keep the work that needs judgement. The workflow takes everything that must happen the same way every time, and that costs no tokens. People stay in charge of the decisions, and the workflow, not the agent, says what comes next.
:::

---

<!-- slide id="one-run" layout="content" section="Overview" -->
::: slot {name=title}
Overview {.kicker}

# From an issue to a merged pull request
:::

<div class="graph">
<svg viewBox="0 0 1728 510" role="img" aria-label="The sample workflow issue-to-merge: implement, gates, review, publish, approval, merge, summarize and post, with loops back to implement">
<defs>
<marker id="mr-e" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path class="m-edge" d="M0,0 L10,5 L0,10 z"/></marker>
<marker id="mr-l" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path class="m-loop" d="M0,0 L10,5 L0,10 z"/></marker>
</defs>
<path class="e" d="M336,168 H456" marker-end="url(#mr-e)"/>
<path class="e" d="M800,168 H920" marker-end="url(#mr-e)"/>
<path class="e" d="M1264,168 H1384" marker-end="url(#mr-e)"/>
<path class="e" d="M1560,226 V376" marker-end="url(#mr-e)"/>
<path class="e" d="M1392,442 H1272" marker-end="url(#mr-e)"/>
<path class="e" d="M928,442 H808" marker-end="url(#mr-e)"/>
<path class="e" d="M464,442 H344" marker-end="url(#mr-e)"/>
<text class="e-label" x="860" y="154" text-anchor="middle">pass</text>
<text class="e-label" x="1324" y="154" text-anchor="middle">pass</text>
<text class="e-label" x="1332" y="428" text-anchor="middle">approve</text>
<text class="e-label" x="868" y="428" text-anchor="middle">merged</text>
<path class="e-loop" d="M600,110 V66 H212 V102" marker-end="url(#mr-l)"/>
<path class="e-loop" d="M1096,110 V24 H112 V102" marker-end="url(#mr-l)"/>
<path class="e-loop" d="M1470,384 V278 H252 V234" marker-end="url(#mr-l)"/>
<path class="e-loop" d="M1096,384 V332 H112 V234" marker-end="url(#mr-l)"/>
<rect class="e-label-bg" x="374" y="54" width="64" height="24"/><text class="e-label loop" x="406" y="72" text-anchor="middle">fail</text>
<rect class="e-label-bg" x="560" y="12" width="88" height="24"/><text class="e-label loop" x="604" y="30" text-anchor="middle">rework</text>
<rect class="e-label-bg" x="816" y="266" width="88" height="24"/><text class="e-label loop" x="860" y="284" text-anchor="middle">rework</text>
<rect class="e-label-bg" x="522" y="320" width="164" height="24"/><text class="e-label loop" x="604" y="338" text-anchor="middle">checks-failed</text>
<g class="agent"><rect class="n-box" x="0" y="110" width="336" height="116" rx="14"/><rect class="n-bar" x="0" y="110" width="8" height="116" rx="4"/><text class="n-name" x="32" y="164">implement</text><text class="n-desc" x="32" y="200">writes the change</text><text class="n-tag" x="316" y="144" text-anchor="end">AGENT</text></g>
<g class="flow"><rect class="n-box" x="464" y="110" width="336" height="116" rx="14"/><rect class="n-bar" x="464" y="110" width="8" height="116" rx="4"/><text class="n-name" x="496" y="164">gates</text><text class="n-desc" x="496" y="200">build · format · tests</text><text class="n-tag" x="780" y="144" text-anchor="end">NO MODEL</text></g>
<g class="agent"><rect class="n-box" x="928" y="110" width="336" height="116" rx="14"/><rect class="n-bar" x="928" y="110" width="8" height="116" rx="4"/><text class="n-name" x="960" y="164">review</text><text class="n-desc" x="960" y="200">reads code that passed</text><text class="n-tag" x="1244" y="144" text-anchor="end">AGENT</text></g>
<g class="agent"><rect class="n-box" x="1392" y="110" width="336" height="116" rx="14"/><rect class="n-bar" x="1392" y="110" width="8" height="116" rx="4"/><text class="n-name" x="1424" y="164">publish</text><text class="n-desc" x="1424" y="200">opens the pull request</text><text class="n-tag" x="1708" y="144" text-anchor="end">AGENT</text></g>
<g class="person"><rect class="n-box" x="1392" y="384" width="336" height="116" rx="14"/><rect class="n-bar" x="1392" y="384" width="8" height="116" rx="4"/><text class="n-name" x="1424" y="438">approval</text><text class="n-desc" x="1424" y="474">approve · rework · stop</text><text class="n-tag" x="1708" y="418" text-anchor="end">YOU</text></g>
<g class="flow"><rect class="n-box" x="928" y="384" width="336" height="116" rx="14"/><rect class="n-bar" x="928" y="384" width="8" height="116" rx="4"/><text class="n-name" x="960" y="438">merge</text><text class="n-desc" x="960" y="474">waits for the PR checks</text><text class="n-tag" x="1244" y="418" text-anchor="end">NO MODEL</text></g>
<g class="agent"><rect class="n-box" x="464" y="384" width="336" height="116" rx="14"/><rect class="n-bar" x="464" y="384" width="8" height="116" rx="4"/><text class="n-name" x="496" y="438">summarize</text><text class="n-desc" x="496" y="474">writes for people</text><text class="n-tag" x="780" y="418" text-anchor="end">AGENT</text></g>
<g class="flow"><rect class="n-box" x="0" y="384" width="336" height="116" rx="14"/><rect class="n-bar" x="0" y="384" width="8" height="116" rx="4"/><text class="n-name" x="32" y="438">post</text><text class="n-desc" x="32" y="474">comments on the issue</text><text class="n-tag" x="316" y="418" text-anchor="end">NO MODEL</text></g>
</svg>
</div>

<div class="legend"><span><span class="chip agent">agent</span>needs judgement</span><span><span class="chip flow">no model</span>just runs</span><span><span class="chip person">a person</span>decides</span><span><i class="loop-key"></i>goes back until it is right</span></div>

::: notes
This is the sample workflow issue-to-merge, one run in a git worktree of its own. Read it along the solid lines first. Then the dashed ones: failed checks, findings of the review, a rework of the person and red checks of the pull request all lead back to implement, with what was wrong. Nothing reaches the person, or main, that has not passed the checks.
:::

---

<!-- slide id="editor" layout="shot" section="The canvas" mode="light" -->
::: slot {name=title}
The canvas · Editor {.kicker}

# Draw the process as a graph
:::

- **Palette:** agents from presets, steps, Git and GitHub blocks.
- **Ports** lead from block to block: `pass`, `fail`, `rework`. A line back is a loop.
- **Plain files:** `workflow.json` in your repository, reviewed like code.

::: slot {name=media}
![The Editor of the Factory canvas: the palette of agents and steps on the left, the issue-to-merge workflow with its loops in the middle, and the inspector of the review block on the right](assets/factory-editor-light.webp){.shot}
:::

::: notes
The Editor shows a workflow as a graph. Drag a block from the palette, connect its ports, and set it up in the inspector on the right. Saving writes workflow.json, even while problems remain; the bar counts them, and a run starts only once there are none.
:::

---

<!-- slide id="runs" layout="shot" section="The canvas" -->
::: slot {name=title}
The canvas · Runs {.kicker}

# See what runs, and what waits for you
:::

- **Need you** comes first: an agent asks, a decision waits, or a block failed.
- **Search, filter and group** by state, source, issue or workflow.
- **Answer**, **Decide…** or **Retry** right from the list.
- **Cost and verdict** of every run, and how often work was sent back.

::: slot {name=media}
![The Runs view: tiles count the runs that need you, run, failed and finished; one run asks a question, two wait for a decision, one runs its checks, and the finished runs say what they cost, how often work was sent back and how their result was judged](assets/factory-runs-waiting-dark.webp){.shot}
:::

::: notes
The Runs view is where you spend your time once workflows run. The tiles count what needs you, what runs, what failed and what finished, and each one filters the list. The tab in the header shows the count of runs that need you.
:::

---

<!-- slide id="follow" layout="shot" section="The canvas" -->
::: slot {name=title}
The canvas · A run {.kicker}

# Follow a run, block by block
:::

- **The graph** shows where the run stands: done, running, still to come.
- **Steps** opens every result: the session of an agent, the output of a command, a decision.
- **Report** holds the completion report when the run ends.

::: slot {name=media}
![A run of issue-to-merge while its Quality gates run: implement is done, the blocks still to come are dimmed, and the Steps tab lists the steps](assets/factory-run-running-dark.webp){.shot}
:::

::: notes
Open a run and its graph changes as each block runs. Here implement is done and the Quality gates are running. A click on a block goes to its step; from there you open the whole conversation of the agent or the output of the command.
:::

---

<!-- slide id="decide" layout="shot" section="The canvas" -->
::: slot {name=title}
The canvas · A decision {.kicker}

# Decide with the facts in front of you
:::

- **The run holds** at a decision block until someone chooses.
- **An agent sums up** what the decision is about, from the results so far.
- **Your note** goes with it: `rework` sends it back to `implement`.
- **Only a person decides:** an agent's session is refused, unless the block allows it.

::: slot {name=media}
![The decision at the approval block: what the workflow asks, a summary of the run with what is not backed by evidence, a note for the blocks that follow, and the buttons approve, rework and stop](assets/factory-run-waiting-dark.webp){.shot}
:::

::: notes
This is the approval block of issue-to-merge. The summary is written on a quick model while the block waits; in this run it also names what it could not verify. The buttons are the ports of the block, so a workflow names them as it needs: approve, rework and stop here, post, revise and discard in the review of a pull request.
:::

---

<!-- slide id="learning" layout="section" section="Learning" tone="accent" -->
::: slot {name=kicker}
New in 0.2
:::

# The Factory begins to learn from its runs

Every run keeps a record. Insights shows what repeats. A person decides what changes.

::: notes
Until 0.2 a run ended and was forgotten. Now every run keeps what happened to it, and the Factory counts it. For now that is an overview for a person to read: the first step toward a Factory that notices what repeats and proposes how its workflows should change, with a person approving.
:::

---

<!-- slide id="evidence" layout="shot" section="Learning" -->
::: slot {name=title}
Learning · The record of a run {.kicker}

# Runs that explain themselves
:::

- **Cost and waiting:** what a run cost, and how long it waited for you.
- **Why work went back:** the block that sent it, the problem, and where the fault lay.
- **Events:** failures, retries, decisions and cancels, with who did them.
- **Your verdict:** good, acceptable or bad, in one click.

::: slot {name=media}
![A finished run of issue-to-merge: under its head the verdict good and what the run cost; the review sent the work back once, and the step of the second round says where the work came back from, what the problem was and where the fault lay](assets/factory-run-finished-dark.webp){.shot}
:::

::: notes
Agents now say what the problem was when they send work back, and whether the fault was in the work, in the check or in the environment. When a clean-up removes a run, its facts stay for a year: names, numbers and choices, never what an agent or a person wrote.
:::

---

<!-- slide id="insights" layout="shot" section="Learning" -->
::: slot {name=title}
Learning · Insights {.kicker}

# See where your workflow loses time and money
:::

- **Where work goes back,** how often, and why.
- **Each block:** first pass, time, questions, share of the cost.
- **Checks and decisions:** what fails, and what people choose.
- **Versions side by side:** did the last change help?

::: slot {name=media}
![The Insights view for issue-to-merge over 30 days: tiles for its runs, where work went back and where the agents saw the fault, each block with its first pass and its share of the cost](assets/factory-insights-dark.webp){.shot}
:::

::: notes
Insights is the third view of the canvas. It counts without a model and loads at once; alta factory stats gives the same numbers to scripts and agents. Ask an agent opens a session in which an agent reads the counts and says what it would change; it changes nothing.
:::

---

<!-- slide id="retrospective" layout="shot" section="Learning" mode="light" -->
::: slot {name=title}
Learning · The retrospective {.kicker}

# Changes to a workflow, proposed and approved
:::

- **Counts** the runs of a workflow, without a model.
- **An agent names findings,** another prepares the changes.
- **A script checks them,** you decide on the diff.
- **Weekly,** on a schedule: did the problem come back?

::: slot {name=media}
![The sample retrospective in the Editor: it collects the counts, an agent names findings, another prepares the changes, a script checks them, and a person decides on the diff before a git block commits it](assets/factory-editor-retrospective-light.webp){.shot}
:::

::: notes
The sample retrospective turns the counts into a proposal. Only a person can approve; nothing is committed before that. A change to a check or a decision is named and filed as a task, not made. The next retrospective counts whether what it addressed came back.
:::

---

<!-- slide id="blocks" layout="content" section="Features" mode="light" -->
::: slot {name=title}
Features · Building blocks {.kicker}

# Building blocks: only agents spend tokens
:::

<div class="blocks">
<div class="blk agent"><em>agent</em><h3>AI agent</h3><p>A CodeAlta session, from a preset or a task of its own, on the tier it needs.</p></div>
<div class="blk flow"><em>checks</em><h3>Quality gates</h3><p>Build, lint and tests in order, in the worktree of the run.</p></div>
<div class="blk flow"><em>command · script</em><h3>Commands, scripts</h3><p>A command line, or TypeScript that runs commands and asks agents.</p></div>
<div class="blk person"><em>wait</em><h3>Human decision</h3><p>Holds the run until a person chooses one of its ports.</p></div>
<div class="blk flow"><em>git · github</em><h3>git and gh</h3><p>Any <code>git</code> or <code>gh</code> call, with the values of the run.</p></div>
<div class="blk flow"><em>labels · comment</em><h3>Labels, comments</h3><p>Mark the issue or pull request, and post what the run found.</p></div>
<div class="blk flow"><em>merge</em><h3>Merge pull request</h3><p>Waits for its checks, then merges exactly the approved commit.</p></div>
<div class="blk brand"><em>flow</em><h3>Subflow</h3><p>Another workflow as one block, shared by many workflows.</p></div>
</div>

<div class="bar"><span><b>Fork:</b> two lines from one port run at once</span><span><b>Join:</b> wait for every branch</span><span><b>Loops:</b> bounded by <code>maxRounds</code></span><span><b>error:</b> a port for failures</span></div>

::: notes
Every block branches through its own ports, so there are no gateway blocks. Pink spends tokens, teal does not, amber is a person. A script or the summary of a decision can call an agent too; everything else just runs.
:::

---

<!-- slide id="gates" layout="code" section="Features" -->
::: slot {name=title}
Features · Quality gates {.kicker}

# Checks the agent cannot skip
:::

- **After the agent, every time,** in the worktree of the run.
- **The exit code decides.** The run goes on only through `pass`.
- **On `fail`** the agent gets the output of the check that failed.
- **No double work:** agents are told that the workflow runs the checks.

:::: slot {name=media}
```json
{
  "id": "gates",
  "type": "checks",
  "checks": [
    { "name": "build", "command": "pnpm build" },
    { "name": "lint",  "command": "pnpm lint" },
    { "name": "tests", "command": "pnpm test" }
  ]
}
```

Any command line of your stack. **Take the gates of AGENTS.md** fills them in. {.after-code}
::::

::: notes
A Quality gates block runs the checks of the project, not the agent. The review that follows reads only code that builds and passes its tests, because the workflow made sure of it. With the switch runsChecks every agent of the run is told which checks the workflow runs and not to run them itself, not even at the end to confirm.
:::

---

<!-- slide id="repos" layout="code" section="Features" -->
::: slot {name=title}
Features · Several repositories {.kicker}

# One run, several repositories
:::

- **A plugin and its service** move in one run.
- **Each repository** gets a pinned commit, a worktree and a branch.
- **Blocks choose** where they work with `repo`.
- **Where it lies** is given at the start, not in the file.

:::: slot {name=media}
```json
"repos": [
  { "name": "service", "branch": "main",
    "label": "Service" }
],
"blocks": [
  { "id": "service-tests", "type": "command",
    "repo": "service", "command": "dotnet test" }
]
```

`alta factory start --repo service=/src/service` {.after-code}
::::

::: notes
A workflow names its further repositories; the start dialog asks where each one is and offers what the last run used. Command, checks, git, github and merge blocks take repo. Agents keep working in the repository of the run, and their first prompt lists the others. Landing is not atomic: each repository gets its own pull request and merge.
:::

---

<!-- slide id="tiers" layout="table" section="Features" mode="light" -->
::: slot {name=title}
Features · Models {.kicker}

# A strong model only where it pays off
:::

| Block of `issue-to-merge` | What it does | Model |
| --- | --- | --- |
| <span class="chip agent">implement</span> | Writes the change, test first | <span class="tier strong">the workflow's, a strong one</span> |
| <span class="chip flow">gates</span> | Runs build, format and tests | <span class="tier none">none</span> |
| <span class="chip agent">review</span> | Reads the diff, passes it or sends it back | <span class="tier standard">standard</span> |
| <span class="chip agent">publish</span> | Commits, pushes, opens the pull request | <span class="tier quick">quick</span> |
| <span class="chip person">approval</span> | A person decides, an agent sums up | <span class="tier quick">quick</span> |
| <span class="chip flow">merge</span> | Waits for the checks, merges with `gh` | <span class="tier none">none</span> |
| <span class="chip agent">summarize</span> → <span class="chip flow">post</span> | Tells the people on the issue what was done | <span class="tier quick">quick</span> <span class="tier none">none</span> |

::: slot {name=caption}
A tier is not a model: you say in CodeAlta which models `quick`, `standard` and `complex` are. A local model works too.
:::

::: notes
The sample uses a strong model only for implementing. Reading code runs on standard, mechanical work on quick, and the checks, the merge and the comment need no model at all. A model profile gives a model a name on your computer, so one change moves every block that uses it.
:::

---

<!-- slide id="questions" layout="split" section="Features" -->
::: slot {name=title}
Features · Questions {.kicker}

# Agents ask instead of guessing
:::

::: slot {name=left}
- **The block waits** when an agent needs an answer. Nothing is guessed.
- **The question finds you:** in the canvas, in the session, and as a comment on the issue or pull request.
- **Answer anywhere.** On GitHub, write `/factory continue`.
- **Same session, same worktree:** the run goes on where it stopped.
:::

::: slot {name=right}
<div class="gh">
<div class="gh-c"><div class="gh-h"><b>Factory</b> asked on issue #12 <span class="chip person">needs-info</span></div><p>Should <code>Library.return(isbn)</code> throw for an unknown ISBN, or do nothing?</p></div>
<div class="gh-c"><div class="gh-h"><b>You</b> commented</div><p>Throw, as <code>lend</code> does.<br><code>/factory continue</code></p></div>
<div class="gh-next"><span class="chip agent">implement</span>goes on with your answer</div>
</div>
:::

::: notes
An answer of an agent without a result is a question, and the block waits. For a run from an issue or a pull request the question is posted there with the label needs-info, so it can be answered from anywhere, also from a phone. A workflow can keep its questions in CodeAlta only. Before each agent block, the Factory reads the issue again, so a comment written during the run reaches the next agents.
:::

---

<!-- slide id="starts" layout="content" section="Features" -->
::: slot {name=title}
Features · Sources and automations {.kicker}

# Start by hand, by label or on a schedule
:::

<div class="starts">
<div class="col-head">A run starts from</div><div class="col-head">and is started by</div>
<div class="tile"><b>Text</b><span>A task you describe</span></div><div class="tile"><b>The canvas</b><span>The <b>Start run…</b> dialog</span></div>
<div class="tile"><b>GitHub issue</b><span>With its labels and comments</span></div><div class="tile"><b>The CLI</b><span><code>alta factory start --issue 12</code></span></div>
<div class="tile"><b>Pull request</b><span>With its head and base branch</span></div><div class="tile"><b>A label</b><span>An issue or pull request gets <code>factory</code></span></div>
<div class="tile"><b>Work item</b><span>Of the CodeAlta project</span></div><div class="tile"><b>A schedule</b><span>Cron, such as <code>0 9 * * 1-5</code></span></div>
</div>

<div class="bar"><span><b>Routes:</b> one label starts the work, another picks the workflow: <code>bug</code> → <code>bugfix</code>, <code>enhancement</code> → <code>feature</code></span><span><b>No tokens to start:</b> an automation runs a script, not an agent</span></div>

::: notes
Labels and schedules use the automations of CodeAlta; New automation in the settings of a workflow makes one, always switched off first. With routes, the labels of the issue choose the workflow. Named inputs, such as the version of a release, are asked at the start.
:::

---

<!-- slide id="samples" layout="content" section="Features" -->
::: slot {name=title}
Features · Samples {.kicker}

# Six workflows to start from
:::

<div class="samples">
<b>issue-triage</b><p>Checks a request against the code base. Changes no file.</p><div class="dna"><i class="agent"></i><i class="flow"></i><i class="flow"></i></div>
<b>feature-plan</b><p>Writes or revises a plan as a comment on the issue.</p><div class="dna"><i class="agent"></i><i class="flow"></i></div>
<b>issue-to-merge</b><p>From an issue to a merged pull request, with your approval.</p><div class="dna"><i class="agent"></i><i class="flow"></i><i class="agent"></i><i class="agent"></i><i class="person"></i><i class="flow"></i><i class="agent"></i><i class="flow"></i></div>
<b>pr-review</b><p>Three specialists review a pull request at the same time.</p><div class="dna"><i class="flow"></i><span class="par"><i class="agent"></i><i class="agent"></i><i class="agent"></i></span><i class="agent"></i><i class="person"></i><i class="flow"></i></div>
<b>quality-gates</b><p>The checks of your project in one place, run as a subflow.</p><div class="dna"><i class="flow"></i></div>
<b>retrospective</b><p>Proposes changes to another workflow from its runs, for you to approve.</p><div class="dna"><i class="flow"></i><i class="agent"></i><i class="agent"></i><i class="flow"></i><i class="flow"></i><i class="flow"></i><i class="person"></i><i class="flow"></i><i class="agent"></i></div>
</div>

<div class="legend"><span><span class="chip agent">agent</span></span><span><span class="chip flow">no model</span></span><span><span class="chip person">a person</span></span><span>Each square is a block. A frame: at the same time. Installed, they are yours to change.</span></div>

::: notes
The samples build on one another: triage or a plan first, then issue-to-merge follows the latest plan. They come with eight agent presets: triage, plan, implement, review, publish, summarize, and retrospect and improve for the retrospective. Change a preset once and every workflow that uses it follows from its next run on. Start with issue-triage on free text: it changes nothing.
:::

---

<!-- slide id="agent-builds" layout="split" section="Features" mode="light" -->
::: slot {name=title}
Features · The skill for agents {.kicker}

# Or describe it, and an agent builds it
:::

::: slot {name=left}
- The plugin brings the skill **`codealta-factory`** for agents in CodeAlta.
- **It writes** `workflow.json`, presets and scripts.
- **It checks** them as the canvas does, with `alta factory check`.
- **It asks first** before it adds an automation.
:::

::: slot {name=right}
<div class="chat">
<div class="bubble me"><span class="who">You</span>Build a workflow for bugs: triage first, and stop with a comment when it is not a bug. Then implement, run our gates, review, open a pull request, and let me approve before the merge.</div>
<div class="bubble agent"><span class="who">Agent</span>Written: <code>bugfix/workflow.json</code><br><code>alta factory check bugfix</code> says ok.<br>Shall I add an automation for the label <code>factory-implement</code>?</div>
</div>
:::

::: notes
You do not have to draw a workflow yourself. Tell an agent in a session of the project how the process should run; with the skill of the plugin it writes the workflow, checks it the way the canvas does, and you look at the result on the canvas. The same works for a change to a workflow you have.
:::

---

<!-- slide id="robust" layout="content" section="Under the hood" -->
::: slot {name=title}
Under the hood {.kicker}

# Runs survive restarts
:::

<div class="arch">
<div class="arch-box"><em>In CodeAlta Desktop</em><h3>The plugin</h3><p>The canvas and <code>alta factory</code><br>Agent sessions with their git worktrees<br>Issues, pull requests, models</p></div>
<div class="arch-link"><span>SignalR</span><i></i><span>127.0.0.1 · token</span></div>
<div class="arch-box"><em>One local process</em><h3>The Factory service</h3><p>Runs the graph: loops, forks, joins<br>Commands, checks and scripts<br>Records every step in SQLite</p></div>
</div>

<div class="facts">
<div class="fact"><b>CodeAlta may close.</b><span>The service goes on. Steps that need CodeAlta wait until it is back.</span></div>
<div class="fact"><b>Nothing runs twice.</b><span>Calls are recorded. Retry goes on from the failure.</span></div>
<div class="fact"><b>A run keeps its workflow.</b><span>An edit reaches the runs that start afterwards.</span></div>
</div>

::: notes
Two parts work together. The plugin supplies what belongs to CodeAlta: sessions, worktrees, issues and pull requests. The service runs the workflows, on Elsa with SQLite, as one local process per computer that the plugin starts when it is needed. After a restart, a call that finished returns its recorded result; a command or a comment that was under way pauses its block until Retry, so nothing is posted or pushed twice.
:::

---

<!-- slide id="guardrails" layout="content" section="Under the hood" mode="light" -->
::: slot {name=title}
Under the hood · Guardrails {.kicker}

# Made for the repository of a team
:::

<div class="guards">
<div class="guard"><h3>Workflows are files</h3><p>In <code>.alta/factory/workflows/</code> of the repository, or shared by every project of the computer.</p></div>
<div class="guard"><h3>A worktree for each run</h3><p>A run works in a git worktree of its own, at the pinned commit of its target branch.</p></div>
<div class="guard"><h3>The approved commit</h3><p>The merge waits for the checks of the pull request and takes exactly that commit, not a later one.</p></div>
<div class="guard"><h3>Secrets stay secrets</h3><p>Named as <code>${secret:NAME}</code>, masked in every output, never stored. An agent never gets them.</p></div>
<div class="guard"><h3>Runs keep apart</h3><p>One active run for each source and key, locks on blocks, or one run at a time in a project.</p></div>
<div class="guard"><h3>Loops end</h3><p><code>maxRounds</code> pauses a run when a block has run too often: three times, unless you say otherwise.</p></div>
</div>

<b>Good to know:</b> commands, scripts, <code>git</code> and <code>gh</code> steps run with the permissions of your user, outside the sandbox of CodeAlta. Read a workflow of a repository you do not trust before you run it. {.note-line}

::: notes
What a team needs before it lets agents work on its repository. A workflow is reviewed and versioned like code. The decision of a person holds for the commit they looked at. Secrets are references to the secrets of CodeAlta, and their values are masked. And say the limit plainly: only agent blocks run in CodeAlta sessions under their rules; the steps of the service run as your user.
:::

---

<!-- slide id="start" layout="code" section="Get started" -->
::: slot {name=title}
Get started {.kicker}

# Two commands, then a first run
:::

1. **Install** the plugin and the service.
2. **Load** the plugin and install the samples.
3. **Put the checks** of your stack into `quality-gates`.
4. **Start** `issue-triage` on a line of text: it changes nothing.

:::: slot {name=media}
```bash
# in a terminal
dotnet tool install -g Cocoar.CodeAlta.Factory
codealta-factory install

# in CodeAlta
alta plugin reload factory
alta factory samples install
```

Needs CodeAlta Desktop 5.0 and git; the GitHub CLI for issues and pull requests. {.after-code}
::::

::: notes
INSTALL.md in the repository has the steps, for a person or for an agent to follow. The first run is safe: issue-triage on free text checks the change against the code and changes no file. Then New automation in the settings of a workflow lets a label start it.
:::

---

<!-- slide id="closing" layout="closing" section="Get started" -->
::: slot {name=kicker}
CodeAlta Factory
:::

# <span class="agent">Agents think.</span><br><span class="flow">The workflow checks.</span><br><span class="person">You decide.</span>

github.com/cocoar-dev/codealta-factory

::: slot {name=meta}
Version 0.2 · BSD 2-Clause · macOS, Linux and Windows
:::

::: notes
Close on the three kinds of work. The Factory is at 0.2: it works and is tested, it begins to learn from its runs, and later versions may still change workflows and settings. The repository has the documentation, the samples and the install steps.
:::
