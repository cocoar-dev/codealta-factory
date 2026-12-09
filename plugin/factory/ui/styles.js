// The colors of the canvas are the window's: useTheme() gives its surface, text, lines and the series colors of
// Blueprint, in the light and the dark theme and in every color scheme. The stylesheet below only lays out.
export function themeVars(theme) {
    const s = theme.series;
    return {
        "--sheet": theme.surface, "--ink": theme.text, "--sub": theme.muted, "--line": theme.grid,
        "--accent": s[0], "--blue": s[0], "--green": s[1], "--amber": s[2], "--red": s[3], "--violet": s[4], "--mint": s[5], "--rose": s[6],
        "--panel2": `color-mix(in srgb, ${theme.text} 3%, ${theme.surface})`, "--panel3": `color-mix(in srgb, ${theme.text} 8%, ${theme.surface})`,
        "--line-strong": `color-mix(in srgb, ${theme.text} 24%, ${theme.surface})`,
        "--font": theme.fontFamily, colorScheme: theme.dark ? "dark" : "light",
    };
}

export const styles = `
.ff-app {position:absolute;inset:0;display:flex;flex-direction:column;color:var(--ink);font-family:var(--font);font-size:13px;line-height:1.45}
.ff-app * {box-sizing:border-box}
.ff-app :focus-visible {outline:2px solid var(--accent);outline-offset:1px}
.ff-app h2 {font-size:13px;font-weight:600;margin:0}
.ff-app h3 {font-size:11px;font-weight:600;color:var(--sub);letter-spacing:.04em;margin:16px 0 6px;text-transform:uppercase}
.ff-app p {margin:0}
.ff-app code {font-size:12px}
.ff-hint {color:var(--sub);font-size:12px}
.ff-grow {flex:1}

/* The bar of the canvas, as the bar of an artifact. */
.ff-bar {display:flex;flex-wrap:wrap;align-items:center;gap:6px;flex:none;padding:6px 10px;border-bottom:1px solid var(--line);background:var(--sheet)}
.ff-bar .bp6-button {flex:none;white-space:nowrap}
.ff-emblem {display:grid;place-items:center;width:24px;height:24px;color:var(--sub)}
.ff-title {font-size:13px;font-weight:600;margin-right:6px}
.ff-app .ff-bar .bp6-html-select {min-width:200px;max-width:340px}
/* The window styles every select of a plugin; Blueprint's arrow needs its room back. */
.ff-app .bp6-html-select select {padding-right:26px;text-overflow:ellipsis}
.ff-app .ff-bar .bp6-input-group {width:200px}
.ff-divider {width:1px;align-self:stretch;margin:2px 4px;background:var(--line)}
.ff-count {display:inline-grid;place-items:center;min-width:18px;height:18px;padding:0 5px;border-radius:9px;background:var(--amber);color:var(--sheet);font-size:11px;font-weight:700}

.ff-notices {display:flex;flex-direction:column;gap:6px;padding:8px 10px;border-bottom:1px solid var(--line)}
.ff-notices .bp6-callout ul {margin:0;padding-left:18px;max-height:110px;overflow:auto}
.ff-notice-row {display:flex;flex-wrap:wrap;align-items:center;gap:8px}

.ff-work {display:flex;flex:1;min-height:0}
.ff-side {width:248px;flex:none;display:flex;flex-direction:column;gap:2px;padding:10px;border-right:1px solid var(--line);background:var(--sheet);overflow:auto}
.ff-side h2,.ff-side h3 {padding:0 4px}
.ff-side h3:first-child {margin-top:4px}
.ff-panel {width:328px;flex:none;padding:12px 14px;border-left:1px solid var(--line);background:var(--sheet);overflow:auto}
.ff-panel-head {display:flex;align-items:center;gap:8px;margin:10px 0 4px}
.ff-board {position:relative;flex:1;min-width:0}

/* Fields: a label above its control. */
.ff-app .ff-field {display:flex;flex-direction:column;align-items:stretch;gap:4px;margin-top:12px;color:var(--sub);font-size:12px}
.ff-app .ff-field>:not(span) {color:var(--ink);font-size:13px}
.ff-app .ff-field .bp6-html-select,.ff-app .ff-field .bp6-input-group {width:100%}
.ff-app textarea.bp6-input {min-height:72px;resize:vertical}
.ff-app textarea.bp6-input.ff-prose {font-family:inherit;font-size:13px}
.ff-app textarea.bp6-input.tall {min-height:170px}
.ff-app .ff-check {margin:12px 0 0}
.ff-actions {display:flex;flex-wrap:wrap;gap:6px;margin-top:12px}
.ff-list {display:grid;gap:6px}
.ff-list-row {display:flex;gap:6px;align-items:center}
.ff-list-row>code,.ff-list-row>.bp6-input-group {flex:1;min-width:0}

/* Rows of a list: a block to add, a run, a trigger, a model profile. */
.ff-palette,.ff-run {border:1px solid transparent;background:transparent;color:inherit;font:inherit;cursor:pointer;border-radius:6px;text-align:left;width:100%;padding:5px 6px;display:flex;align-items:center;gap:9px}
.ff-palette:not(:disabled):hover,.ff-run:hover {background:color-mix(in srgb,var(--ink) 7%,transparent)}
.ff-palette-child {padding:3px 6px 3px 26px;font-size:12px;position:relative}
.ff-palette-child::before {content:"";position:absolute;left:15px;top:0;bottom:0;border-left:1px solid var(--line)}
.ff-palette-child .ff-symbol {width:20px;height:20px}
.ff-preset {display:flex;flex-direction:column;gap:6px;margin:4px 0 8px;padding:8px 10px;border:1px solid var(--line);border-radius:6px;background:var(--panel2)}
.ff-preset summary {cursor:pointer;color:var(--sub);font-size:12px}
.ff-preset .ff-md {max-height:260px;overflow:auto;margin-top:6px}
.ff-run {display:grid;gap:3px;padding:7px 8px}
.ff-run[aria-pressed=true] {background:color-mix(in srgb,var(--accent) 14%,transparent);border-color:color-mix(in srgb,var(--accent) 45%,transparent)}
.ff-run b {font-weight:550;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden}
.ff-run small {display:flex;align-items:center;flex-wrap:wrap;gap:6px;color:var(--sub);font-size:11px}
/* Rows of a short list: the outline of a workflow and its latest runs. */
.ff-outline-row {display:flex;align-items:center;gap:8px;width:100%;padding:3px 6px;border:0;border-radius:5px;background:none;color:var(--sub);font:inherit;font-size:12px;text-align:left;cursor:pointer}
.ff-outline-row:hover,.ff-outline-row[aria-pressed=true] {background:color-mix(in srgb,var(--accent) 12%,transparent);color:var(--ink)}
.ff-outline-row .ff-symbol {height:18px;width:18px;border-radius:5px}
.ff-outline-row>span:not(.ff-symbol):not(.bp6-tag) {flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-recent {justify-content:space-between;padding:4px 6px}

/* A choice among a few values, as the views of a tab of the window. */
.ff-seg {display:inline-flex;gap:2px;padding:2px;border-radius:6px;background:var(--panel3)}
.ff-seg button {display:inline-flex;align-items:center;justify-content:center;gap:6px;min-height:22px;padding:2px 10px;border:0;border-radius:4px;background:transparent;color:var(--sub);font:inherit;cursor:pointer;white-space:nowrap}
.ff-seg button:hover {color:var(--ink)}
.ff-seg button[aria-selected=true] {background:var(--sheet);color:var(--ink);font-weight:550;box-shadow:0 1px 2px rgba(0,0,0,.18)}
.ff-seg-fill {display:flex}.ff-seg-fill button {flex:1}
.ff-chip {display:inline-flex;align-items:center;gap:4px;padding:0 7px;border:1px solid var(--line);border-radius:999px;color:var(--sub);font-size:11.5px;line-height:18px;white-space:nowrap}
.ff-chip b {color:var(--ink);font-weight:550}
.ff-mono {font-family:ui-monospace,SFMono-Regular,Menlo,monospace;font-size:12px}
.ff-chip.ff-mono {font-size:11.5px}

/* All runs of the project: counts that filter, tools, and groups of rows. */
.ff-runs-main {overflow:auto;background:var(--panel2)}
.ff-runs {flex:1;min-width:0;padding:14px 18px 24px;container-type:inline-size}
.ff-tiles {display:grid;grid-template-columns:repeat(auto-fit,minmax(130px,1fr));gap:10px}
.ff-tile {display:block;padding:10px 12px;border:1px solid var(--line);border-radius:8px;background:var(--sheet);color:inherit;font:inherit;text-align:left;cursor:pointer}
.ff-tile:hover {border-color:var(--line-strong)}
.ff-tile[aria-pressed=true] {border-color:var(--accent);box-shadow:0 0 0 1px var(--accent)}
.ff-tile b {display:block;font-size:20px;font-weight:600;font-variant-numeric:tabular-nums}
.ff-tile span {color:var(--sub);font-size:12px}
.ff-tile-warn b {color:var(--amber)}.ff-tile-run b {color:var(--accent)}.ff-tile-bad b {color:var(--red)}.ff-tile-ok b {color:var(--green)}
.ff-runs-tools {display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin:14px 0 10px}
.ff-app .ff-runs-tools .ff-search {width:240px}
.ff-tool {display:inline-flex;align-items:center;gap:6px;color:var(--sub);font-size:12px}
.ff-app .ff-tool .bp6-html-select {min-width:170px}
.ff-group {margin-top:12px;border:1px solid var(--line);border-radius:8px;background:var(--sheet);overflow:hidden}
.ff-group-head {display:flex;align-items:center;gap:8px;width:100%;padding:7px 12px;border:0;border-bottom:1px solid var(--line);background:var(--panel2);color:inherit;font:inherit;text-align:left;cursor:pointer}
.ff-group-head[aria-expanded=false] {border-bottom:0}
.ff-group-head>svg {color:var(--sub)}
.ff-group-head b {font-weight:600}
.ff-row {display:grid;grid-template-columns:104px minmax(220px,2.2fr) minmax(150px,1.2fr) minmax(190px,1.5fr) 112px 160px;align-items:center;gap:12px;padding:9px 12px;border-bottom:1px solid var(--line);cursor:pointer}
.ff-row:last-child {border-bottom:0}
.ff-row:hover {background:color-mix(in srgb,var(--accent) 6%,transparent)}
.ff-app .ff-row:focus-visible {outline-offset:-2px}
.ff-row-head {padding-top:6px;padding-bottom:6px;color:var(--sub);font-size:11px;letter-spacing:.04em;text-transform:uppercase;cursor:default}
.ff-row-head:hover {background:none}
.ff-row-task {min-width:0}
.ff-row-task>b {display:block;font-weight:550;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-sub {display:flex;flex-wrap:wrap;align-items:center;gap:6px;margin-top:2px}
.ff-cell {min-width:0;color:var(--sub);font-size:12px}
.ff-cell b {color:var(--ink);font-weight:500}
.ff-c-wf b,.ff-c-wf .ff-mono {display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-inline {display:flex;align-items:center;gap:4px}
.ff-stands {overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-marks {display:flex;gap:3px;margin-top:4px}
.ff-marks i {flex:1;max-width:26px;height:5px;border-radius:3px;background:var(--panel3)}
.ff-marks .ff-mark-done {background:var(--green)}.ff-marks .ff-mark-running {background:var(--accent)}.ff-marks .ff-mark-asking,.ff-marks .ff-mark-waiting {background:var(--amber)}
.ff-marks .ff-mark-failed {background:var(--red)}.ff-marks .ff-mark-cancelled {background:var(--line-strong)}
.ff-row-actions {display:flex;justify-content:flex-end;gap:4px}
.ff-runs-empty {padding:40px 0}
/* A narrow tab leaves out the workflow of a run. */
@container (max-width: 1000px) {
    .ff-row {grid-template-columns:100px minmax(180px,1fr) minmax(160px,1fr) 104px 160px}
    .ff-row .ff-c-wf {display:none}
}

/* A run on its board: a head with its way back and what it comes from. */
.ff-detail-head {display:flex;flex-wrap:wrap;align-items:center;gap:8px;flex:none;padding:6px 12px;border-bottom:1px solid var(--line);background:var(--sheet)}
.ff-detail-head h2 {min-width:0;max-width:50%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-size:14px}
.ff-detail-meta {display:flex;flex-wrap:wrap;gap:6px;flex:none;padding:6px 12px 8px;border-bottom:1px solid var(--line);background:var(--sheet)}
.ff-app .ff-run-panel {width:350px;padding-top:0}
.ff-tabs {display:flex;gap:2px;margin:0 -14px 12px;padding:0 10px;border-bottom:1px solid var(--line)}
.ff-tabs button {padding:9px 8px 7px;border:0;border-bottom:2px solid transparent;background:none;color:var(--sub);font:inherit;cursor:pointer}
.ff-tabs button[aria-selected=true] {border-bottom-color:var(--accent);color:var(--ink);font-weight:550}
.ff-timeline {position:relative;margin-left:8px;padding-left:16px;border-left:2px solid var(--line)}
.ff-tl {position:relative;padding-bottom:10px}
.ff-tl::before {content:"";position:absolute;left:-23px;top:12px;width:12px;height:12px;border-radius:50%;background:var(--sheet);border:2px solid var(--status,var(--line-strong))}
.ff-app .ff-tl .ff-step {margin-top:0}
.ff-tl.ff-hl .ff-step {border-color:var(--accent);box-shadow:0 0 0 1px var(--accent)}
.ff-fact {display:flex;flex-direction:column;gap:3px;margin-top:12px;color:var(--sub);font-size:12px}
.ff-fact>div {color:var(--ink);font-size:13px;overflow-wrap:anywhere}
.ff-prose-text {white-space:pre-wrap}

/* The form that starts a run, over the canvas. */
.ff-app .ff-dialog {position:absolute;z-index:10;top:56px;left:50%;transform:translateX(-50%);display:flex;flex-direction:column;width:min(520px,calc(100% - 32px));max-height:calc(100% - 72px);border:1px solid var(--line);border-radius:8px;background:var(--sheet);box-shadow:0 20px 60px -20px #000;overflow:hidden}
.ff-dialog-head {display:flex;align-items:center;justify-content:space-between;padding:8px 10px 8px 16px;border-bottom:1px solid var(--line)}
.ff-app .ff-dialog-head h2 {font-size:15px}
.ff-dialog-body {flex:1;min-height:0;overflow:auto;padding:10px 16px 14px}
.ff-dialog-foot {display:flex;justify-content:flex-end;gap:8px;padding:10px 14px;border-top:1px solid var(--line);background:var(--panel2)}

/* Blocks have a hue each, from the window's series colors. */
.ff-mint {--tone:var(--mint)}.ff-violet {--tone:var(--violet)}.ff-amber {--tone:var(--amber)}.ff-blue {--tone:var(--blue)}.ff-rose {--tone:var(--rose)}
.ff-symbol {display:grid;place-items:center;flex:none;border-radius:7px;height:26px;width:26px;background:color-mix(in srgb,var(--tone) 16%,transparent);color:var(--tone)}
.ff-node {position:relative;width:200px;border:1px solid var(--line);border-left:4px solid var(--tone);border-radius:10px;background:var(--sheet);color:var(--ink);padding:9px 11px;text-align:left;box-shadow:0 6px 18px -12px #000}
.ff-node .ff-symbol {height:32px;width:32px;border-radius:8px}
.ff-node.selected {border-color:var(--tone);box-shadow:0 0 0 2px color-mix(in srgb,var(--tone) 35%,transparent),0 6px 18px -12px #000}
.ff-node.faulty {border-color:var(--red);border-left-color:var(--red)}
.ff-node-row {display:flex;align-items:center;gap:10px}
.ff-node-row>div {min-width:0}
.ff-node-row strong {display:block;font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:132px}
.ff-node-row small {display:block;color:var(--sub);font-size:11px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:132px}
.ff-ports {display:flex;flex-wrap:wrap;gap:3px 12px;margin-top:8px;padding-top:6px;border-top:1px solid var(--line);color:var(--sub);font-size:11px}
.ff-ports span {display:inline-flex;align-items:center;gap:3px}
.ff-node-state {display:flex;flex-wrap:wrap;align-items:center;gap:6px;margin-top:8px}
.ff-node-state .bp6-tag {max-width:100%}
.ff-round {color:var(--sub);font-size:11px}
.ff-node.ff-stack {box-shadow:5px 5px 0 -1px var(--sheet),5px 5px 0 0 var(--line),0 6px 18px -12px #000}
.ff-node.ff-idle {opacity:.5;box-shadow:none}
.ff-running {--status:var(--blue)}.ff-waiting,.ff-asking {--status:var(--amber)}.ff-failed,.ff-blocked {--status:var(--red)}.ff-done,.ff-finished {--status:var(--green)}.ff-cancelled {--status:var(--sub)}
.ff-node.ff-running,.ff-node.ff-waiting,.ff-node.ff-asking,.ff-node.ff-failed {border-color:var(--status);box-shadow:0 0 0 3px color-mix(in srgb,var(--status) 28%,transparent),0 6px 18px -12px #000}
.ff-node .react-flow__handle {width:9px;height:9px}
.ff-badge {position:absolute;top:-9px;height:20px;min-width:20px;border-radius:10px;background:var(--amber);color:var(--sheet);font-size:11px;font-weight:700;display:flex;align-items:center;justify-content:center;padding:0 5px}
.ff-join {left:-9px}
.ff-ask {right:-9px;font-size:12px}
.ff-app .ff-peek {position:absolute;top:6px;right:6px;width:24px;height:24px;border-radius:6px;border:1px solid var(--line);background:var(--sheet);color:var(--violet);display:grid;place-items:center;padding:0;cursor:pointer}
.ff-app .ff-peek:hover {background:color-mix(in srgb,var(--violet) 14%,var(--sheet))}
.ff-board .react-flow__edge.selected .react-flow__edge-path {stroke:var(--accent) !important;stroke-width:2.4px !important}

/* A run: where it stands now and its steps. */
.ff-app .ff-step {margin-top:8px}
.ff-step header {display:flex;align-items:center;gap:8px;justify-content:space-between}
.ff-step header strong {min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-reason {color:var(--red);margin-top:6px;overflow-wrap:anywhere}
.ff-qa-list {display:flex;flex-direction:column;gap:8px;margin-top:8px}
.ff-qa {display:flex;flex-direction:column;gap:6px}
.ff-q,.ff-a {padding:7px 9px;border-radius:6px;overflow-wrap:anywhere}
.ff-q {background:color-mix(in srgb,var(--amber) 14%,transparent)}
.ff-a {background:color-mix(in srgb,var(--green) 12%,transparent);margin-left:14px}
.ff-label {display:block;font-size:11px;font-weight:600;text-transform:uppercase;letter-spacing:.04em;color:var(--sub);margin-bottom:2px}
.ff-md {max-height:360px;overflow:auto}
.ff-md > :first-child {margin-top:0}.ff-md > :last-child {margin-bottom:0}
.ff-answer {display:flex;flex-direction:column;gap:6px}
.ff-decision {display:flex;flex-direction:column;gap:8px;margin-top:8px}
.ff-ask {padding:7px 9px;border-radius:6px;background:color-mix(in srgb,var(--amber) 14%,transparent)}
.ff-basis,.ff-brief {padding:7px 9px;border:1px solid var(--line);border-radius:6px}
.ff-decision > .bp6-button {align-self:flex-start}
.ff-step-line {margin-top:6px;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden;overflow-wrap:anywhere}
.ff-app .ff-dialog.ff-stepview {top:28px;bottom:28px;width:min(1040px,calc(100% - 48px));max-height:none}
.ff-tl.ff-reading-now .ff-step {border-color:var(--accent);box-shadow:0 0 0 1px var(--accent)}
.ff-stepview-head {display:flex;align-items:center;justify-content:space-between;gap:12px;padding:8px 8px 8px 16px;border-bottom:1px solid var(--line)}
.ff-stepview-title {display:flex;align-items:center;gap:10px;min-width:0}
.ff-stepview-title h2 {font-size:15px;white-space:nowrap}
.ff-stepview-title .ff-hint {overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-stepview-body {flex:1;overflow:auto;padding:20px 24px 0}
.ff-reading {max-width:860px;margin:0 auto;display:flex;flex-direction:column;gap:12px;padding-bottom:20px;font-size:14px;line-height:1.55}
.ff-reading .ff-md {max-height:none;overflow:visible}
.ff-foot {position:sticky;bottom:0;z-index:1;background:var(--sheet);margin-top:4px;padding:12px 0 16px;border-top:1px solid var(--line);display:flex;flex-direction:column;gap:8px}
.ff-basis .ff-output {margin-top:4px}
.ff-output {margin-top:8px;display:flex;flex-direction:column;gap:8px;align-items:stretch}
.ff-output h4 {margin:0 0 4px;font-size:12px;color:var(--sub)}
.ff-output > .bp6-button {align-self:flex-start}
.ff-now p {display:flex;align-items:center;gap:6px;flex-wrap:wrap}
.ff-now p+p {margin-top:4px}
.ff-app .ff-now {margin-top:12px}
.ff-report ul {margin:0;padding-left:18px}
.ff-report p,.ff-report li {overflow-wrap:anywhere}
.ff-meta {display:grid;gap:3px;margin-top:8px;color:var(--sub);font-size:12px;overflow-wrap:anywhere}

.ff-empty {position:absolute;inset:0;display:flex;align-items:center;justify-content:center;padding:30px}
.ff-backdrop {position:absolute;inset:0;z-index:9;background:color-mix(in srgb,var(--sheet) 55%,transparent);backdrop-filter:blur(1px)}
.ff-overlay {position:absolute;inset:16px;z-index:10;display:flex;flex-direction:column;background:var(--sheet);border:1px solid var(--line);border-radius:8px;box-shadow:0 14px 44px -12px #000;overflow:hidden}
.ff-overlay-head {display:flex;align-items:center;gap:2px;padding:6px 10px;border-bottom:1px solid var(--line)}
.ff-crumb {display:inline-flex;align-items:center;gap:2px}
.ff-overlay-board {position:relative;flex:1;min-height:0}
`;
