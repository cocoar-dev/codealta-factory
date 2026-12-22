// What the canvas knows of each type of block and of each state: names, hints, colors, symbols.
import {t} from "./i18n.js";
import {Spinner, Tag} from "@blueprintjs/core";
import {html} from "codealta";
import {icon} from "./controls.js";

export const names = {agent:"Agent",script:"Script",command:"Command line",wait:"Human decision",start:"Start",end:"End",flow:"Subflow",exit:"Exit",labels:"Labels",comment:"Comment",git:"Git",github:"GitHub CLI",merge:"Merge pull request",checks:"Quality gates"};
// What a block of a type is, in the palette, and what it does, under the head of the inspector.
// The type "end" is that of an end block and of the end of the workflow: they share name, color and symbol.
export const hints = {agent:"With a task of your own",script:"TypeScript or JavaScript",command:"Exit code 0 passes, else fail",wait:"Manual, Agent or Skip",flow:"Runs another workflow",exit:"Ends a subflow",end:"Ends the run with an outcome",
    labels:"Add or remove labels",comment:"Post Markdown",git:"git with arguments of your own",github:"gh with arguments of your own",merge:"Waits for the checks, merges the approved commit",
    checks:"Checks the work in order; the first that fails stops"};
export const does = {agent:"Gives its own task to an agent; the agent chooses one of the ports in its result.",script:"Runs a script of this workflow, TypeScript or JavaScript; its result names the port.",
    command:"Runs a command line in the worktree of the run, or of the repository it names; in the project without one.",wait:"A person or an agent chooses a port, or the run takes a fixed port.",flow:"Runs another workflow of the project; its exits are the ports of this block.",
    exit:"Ends this workflow as a subflow; its id is the port of the subflow block.",start:"Where every run begins: it hands the task to the first block.",end:"A run that reaches it is finished.",
    labels:"Changes the labels of the issue or pull request of the run, on GitHub, with your sign-in.",comment:"Posts a comment on the issue or pull request of the run, on GitHub, with your sign-in.",
    git:"Runs git in the worktree of the run, or of the repository it names. Exit code 0 passes, else fail.",github:"Runs the GitHub CLI with your sign-in, in the worktree of the run or of the repository it names. Exit code 0 passes, else fail.",
    merge:"Waits for the checks of the pull request and merges exactly the commit that was approved, with your sign-in; GitHub refuses when the branch has moved past it.",
    checks:"Runs the checks of the workflow in order, in the worktree of the run or of the repository it names. The first that fails stops the others and takes fail."};
// What an end block does, which the end of the workflow does not say.
export const endBlockDoes = "Ends its branch: a run that reaches it is finished, with the outcome chosen here. When parallel branches reach several, the run says the worst.";
// How a finished run ended, as its end blocks say: the names, and the tones of the window for them.
// continued: no end block says it; the run ended because another run took its worktree and went on with the workflow as it was then.
export const outcomes = {success: "success", stopped: "stopped", failed: "failed", continued: "continued"};
export const outcomeIntents = {success: "success", stopped: "warning", failed: "danger", continued: "primary"};
// What a run does when it takes a port that leads nowhere, by the type of the block.
export const stops = {agent:"A run whose agent chooses it would stop here.",script:"A run whose script chooses it would stop here.",command:"A run whose command passes would stop here.",
    wait:"A run that takes this port would stop here.",flow:"A run whose subflow ends there would stop here.",start:"A run could not begin.",
    labels:"A run would stop here once the labels are changed.",comment:"A run would stop here once the comment is posted.",git:"A run whose git passes would stop here.",github:"A run whose gh passes would stop here.",merge:"A run whose pull request is merged would stop here.",checks:"A run whose checks pass would stop here."};
// pausing, paused: the states of a run whose pause is requested or holds (runState); paused is also a round a pause
// holds, named held (StateTag, round).
export const states = {queued:"waits in line",running:"running",asking:"asks",waiting:"waiting",failed:"failed",done:"done",blocked:"blocked",finished:"finished",cancelled:"cancelled",pausing:"pausing",paused:"paused",held:"held"};
export const tones = {start:"mint",end:"mint",agent:"rose",script:"violet",command:"blue",wait:"amber",flow:"indigo",exit:"mint",labels:"tracker",comment:"tracker",git:"git",github:"hub",merge:"hub",checks:"gates"};
export const colors = {blue: "Blue", mint: "Mint", violet: "Violet", amber: "Amber", rose: "Rose", indigo: "Indigo"};
export const symbols = {start:"play",end:"flag",agent:"bot",script:"file-code",command:"terminal",wait:"hand",flow:"workflow",exit:"log-out",labels:"tags",comment:"message-square-text",git:"git-compare",github:"github",merge:"git-merge",checks:"shield-check"};
export const cardIcons = [...Object.values(symbols), "video", "search", "factory", "clock", "star", "package", "rocket", "mail", "database"];
export const cardIcon = ({type, appearance}) => cardIcons.includes(appearance?.icon) ? appearance.icon : symbols[type];
export const cardTone = ({type, appearance}) => Object.hasOwn(colors, appearance?.color) ? appearance.color : tones[type];
export const intents = {queued:"none",running:"primary",asking:"warning",waiting:"warning",failed:"danger",blocked:"danger",done:"success",finished:"success",cancelled:"none",
    pausing:"primary",paused:"warning",held:"none"};
// The state of a run or a block, as a tag of the window; what follows the state goes after it. outcome: how a finished
// run ended when that is not success, which gives the tag its tone. A run that works or is pausing turns, a paused run
// and a round a pause holds show the sign of a pause; a round in the state paused is held (round: the tag is a round's).
export const StateTag = ({status, outcome, round = false, children}) => {
    const shown = round && status === "paused" ? "held" : status;
    return html`<${Tag} minimal round intent=${outcome ? outcomeIntents[outcome] : intents[shown] ?? "none"}
        icon=${status === "running" || status === "pausing" ? html`<${Spinner} size=${10}/>` : status === "paused" ? icon("pause", 11) : undefined}>${t(states[shown])}${outcome ? " · " + t(outcomes[outcome]) : ""}${children}<//>`;
};
export const workflowName = /^(?:shared\/)?[A-Za-z0-9][A-Za-z0-9_-]*$/;
// The board is the space left between the palette and inspector. At React Flow's
// default 50% minimum even a four-card row can be wider than that space.
export const fitOptions = {minZoom: .02, maxZoom: 1, padding: {left: "48px", right: "20px", top: "52px", bottom: "92px"}};
export const attempts = 4;
// The statuses in which a block is where its run stands now.
export const live = ["running", "asking", "waiting"];
export function span(from, to) {
    const seconds = Math.max(0, Math.round((to - from) / 1000));
    return seconds < 60 ? seconds + " s" : seconds < 3600 ? Math.floor(seconds / 60) + " min" : Math.floor(seconds / 3600) + " h " + Math.floor(seconds % 3600 / 60) + " min";
}
