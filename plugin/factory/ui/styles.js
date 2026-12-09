// The colors of the canvas are the window's: useTheme() gives its surface, text, lines and the series colors of
// Blueprint, in the light and the dark theme and in every color scheme. The stylesheet below only lays out.
export function themeVars(theme) {
    const s = theme.series;
    return {
        "--sheet": theme.surface, "--ink": theme.text, "--sub": theme.muted, "--line": theme.grid,
        "--accent": s[0], "--blue": s[0], "--green": s[1], "--amber": s[2], "--red": s[3], "--violet": s[4], "--mint": s[5], "--rose": s[6],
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
.ff-bar-task {min-width:0;max-width:420px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-weight:600}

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
.ff-run {display:grid;gap:3px;padding:7px 8px}
.ff-run[aria-pressed=true] {background:color-mix(in srgb,var(--accent) 14%,transparent);border-color:color-mix(in srgb,var(--accent) 45%,transparent)}
.ff-run b {font-weight:550;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden}
.ff-run small {display:flex;align-items:center;flex-wrap:wrap;gap:6px;color:var(--sub);font-size:11px}
.ff-palette[aria-pressed=true] {background:color-mix(in srgb,var(--accent) 14%,transparent)}
.ff-outline {padding:3px 6px;font-size:12px}
.ff-outline .ff-symbol {height:20px;width:20px;border-radius:5px}
.ff-outline>span:last-child {min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}

/* All runs of the project: counts that filter, tools, and a table in groups. */
.ff-runs-main {overflow:auto}
.ff-runs {flex:1;min-width:0;display:flex;flex-direction:column;gap:12px;padding:14px 18px 24px;container-type:inline-size}
.ff-tiles {display:grid;grid-template-columns:repeat(5,minmax(100px,1fr));gap:8px}
.ff-tile {display:grid;gap:2px;padding:8px 12px;border:1px solid var(--line);border-left:4px solid var(--status);border-radius:8px;background:var(--sheet);color:inherit;font:inherit;text-align:left;cursor:pointer}
.ff-tile:hover {background:color-mix(in srgb,var(--ink) 5%,var(--sheet))}
.ff-tile[aria-pressed=true] {border-color:var(--status);box-shadow:0 0 0 1px var(--status)}
.ff-tile b {font-size:20px;font-weight:600;line-height:1.2}
.ff-tile span {color:var(--sub);font-size:12px}
.ff-needs {--status:var(--amber)}.ff-all {--status:var(--sub)}
.ff-runs-tools {display:flex;flex-wrap:wrap;align-items:center;gap:8px}
.ff-app .ff-runs-tools .bp6-input-group {width:260px}
.ff-input-icon {display:grid;place-items:center;height:30px;padding:0 2px 0 9px;color:var(--sub)}
.ff-table {display:grid;border:1px solid var(--line);border-radius:8px;background:var(--sheet);overflow:hidden}
.ff-row {display:grid;grid-template-columns:104px minmax(200px,2.4fr) minmax(100px,1fr) minmax(140px,1.3fr) 124px 76px 150px;align-items:center;gap:12px;padding:8px 12px;border-top:1px solid var(--line);cursor:pointer}
.ff-row:hover {background:color-mix(in srgb,var(--ink) 5%,transparent)}
.ff-app .ff-row:focus-visible {outline-offset:-2px}
.ff-row-head {padding:6px 12px;border-top:none;color:var(--sub);font-size:11px;font-weight:600;letter-spacing:.04em;text-transform:uppercase;cursor:default}
.ff-row-head:hover {background:none}
.ff-group {display:flex;align-items:center;gap:8px;padding:6px 12px;border-top:1px solid var(--line);background:color-mix(in srgb,var(--ink) 4%,transparent);font-size:12px;font-weight:600}
.ff-row-task {display:grid;min-width:0}
.ff-row-task b {font-weight:550;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-row-task small,.ff-cell {min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--sub);font-size:12px}
.ff-row-task small {font-size:11px}
.ff-row-actions {display:flex;justify-content:flex-end;gap:6px}
.ff-runs-empty {padding:40px 0}
/* A narrow tab leaves out the workflow and the start of a run. */
@container (max-width: 900px) {
    .ff-row {grid-template-columns:104px minmax(160px,1fr) minmax(120px,.8fr) 76px 150px}
    .ff-row>:nth-child(3),.ff-row>:nth-child(5) {display:none}
}

/* The form that starts a run, over the canvas. */
.ff-app .ff-dialog {position:absolute;z-index:10;top:56px;left:50%;transform:translateX(-50%);width:min(480px,calc(100% - 32px));max-height:calc(100% - 72px);overflow:auto;padding:16px 18px;box-shadow:0 14px 44px -12px #000}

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
.ff-step.ff-live {border-left:3px solid var(--status)}
.ff-step header {display:flex;align-items:center;gap:8px;justify-content:space-between}
.ff-step header strong {min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-reason {color:var(--red);margin-top:6px;overflow-wrap:anywhere}
.ff-question {margin-top:6px;padding:7px 9px;border-radius:6px;background:color-mix(in srgb,var(--amber) 14%,transparent);white-space:pre-wrap;overflow-wrap:anywhere;max-height:220px;overflow:auto}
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
