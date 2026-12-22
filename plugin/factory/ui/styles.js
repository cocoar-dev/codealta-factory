// The look of the mass of a token: how opaque it is as a whole and how strongly it glows, in both themes (the filter that
// draws the masses, mass.js, and the styles below), and its colours in each theme, where the block works, where a person
// decides, where it waits for other branches or a pause holds it (with the sign of a pause), and where it stands still
// or was refused.
export const massLook = {
    opacity: 0.4, glow: 0.6,
    dark: {working: "#5cb8ea", waiting: "#f4c542", held: "#9ba6b5", stopped: "#f0795b"},
    light: {working: "#3fa6da", waiting: "#f5c400", held: "#8f99a8", stopped: "#eb6847"},
};
const massColours = ({working, waiting, held, stopped}) =>
    `--mass-working:${working};--mass-waiting:${waiting};--mass-held:${held};--mass-stopped:${stopped}`;

// Use the window's live chart tokens. A snapshot from useTheme can lag behind a
// theme switch in an already mounted tab, leaving Blueprint and the cards out of sync.
export const styles = `
.ff-app {
    position:absolute;inset:0;container:factory / inline-size;display:flex;flex-direction:column;color:var(--ink);font-family:inherit;font-size:13px;line-height:1.45;
    --sheet:var(--chart-surface);--ink:var(--chart-text);--sub:var(--chart-muted);--line:var(--chart-grid);
    --accent:var(--chart-1);--blue:var(--chart-1);--green:var(--chart-2);--amber:var(--chart-3);
    --red:var(--chart-4);--violet:var(--chart-5);--mint:var(--chart-6);--rose:var(--chart-7);--tracker:var(--chart-2);
    --panel2:color-mix(in srgb,var(--ink) 3%,var(--sheet));--panel3:color-mix(in srgb,var(--ink) 8%,var(--sheet));
    --line-strong:color-mix(in srgb,var(--ink) 24%,var(--sheet));
    color-scheme:dark;--orange:#ec9a3c;--indigo:#9881f3;--git:#d0a06c;--hub:#c5cbd3;--gates:#b6d94c;
    ${massColours(massLook.dark)};--mass-opacity:${massLook.opacity};
}
[data-theme="light"] .ff-app {color-scheme:light;--orange:#c87619;--indigo:#634dbf;--git:#946638;--hub:#404854;--gates:#6c8e00;${massColours(massLook.light)}}

.ff-app * {box-sizing:border-box}
.ff-app :focus-visible {outline:2px solid var(--accent);outline-offset:1px}
.ff-app h2 {font-size:13px;font-weight:600;margin:0}
/* The window sizes the headings of a canvas; small headings keep their size, scaled with the text of the window. */
.ff-app h3,.canvas-html .ff-app h3 {font-size:calc(11px * var(--ui-text-scale,1));font-weight:600;color:var(--sub);letter-spacing:.04em;margin:16px 0 6px;text-transform:uppercase}
.ff-app p {margin:0}
.ff-app code {font-size:12px}
.ff-hint {color:var(--sub);font-size:12px}
/* Read by a screen reader, not shown. */
.ff-sr-only {position:absolute;width:1px;height:1px;overflow:hidden;clip-path:inset(50%);white-space:nowrap}
.ff-grow {flex:1}

/* The bar of the canvas, as the bar of an artifact. */
.ff-bar {position:relative;z-index:5;display:flex;flex-wrap:wrap;align-items:center;gap:6px;flex:none;padding:6px 10px;border-bottom:1px solid var(--line);background:var(--sheet)}
.ff-bar .bp6-button {flex:none;white-space:nowrap}
.ff-emblem {display:grid;place-items:center;width:24px;height:24px;color:var(--sub)}
.ff-app button.ff-update {position:relative;background:transparent;border:0;border-radius:5px;padding:0;cursor:pointer}
.ff-app button.ff-update:hover {background:var(--panel3);color:var(--ink)}
.ff-update::after {content:"";position:absolute;right:1px;top:1px;width:6px;height:6px;border-radius:50%;background:var(--accent);box-shadow:0 0 0 1px var(--sheet)}
.ff-updates {border-block:1px solid var(--line);margin-top:12px;padding-bottom:10px}
.ff-title {font-size:13px;font-weight:600;margin-right:6px}
.ff-app .ff-bar .bp6-html-select {min-width:200px;max-width:340px}
/* The window styles every select of a plugin; Blueprint's arrow needs its room back. */
.ff-app .bp6-html-select select {padding-right:26px;text-overflow:ellipsis}
.ff-app .ff-bar .bp6-input-group {width:200px}
.ff-divider {width:1px;align-self:stretch;margin:2px 4px;background:var(--line)}
/* Reserve the dirty controls even when clean: wrapping the bar changes the board under the pointer. */
.ff-draft,.ff-draft>span {display:inline-flex;align-items:center;gap:5px;color:var(--orange);font-size:12px}
@container factory (max-width: 1100px) {.ff-draft-label {display:none}}
.ff-dot {width:7px;height:7px;border-radius:50%;background:currentColor}
.ff-app .ff-warn.bp6-button {border:1px solid color-mix(in srgb,var(--red) 45%,transparent);background:color-mix(in srgb,var(--red) 11%,transparent);color:var(--red);font-weight:600;box-shadow:none}
.ff-app .ff-warn.bp6-button .bp6-icon,.ff-app .ff-warn.bp6-button svg {color:var(--red)}
.ff-pop-anchor {position:relative;display:inline-flex}
.ff-popover {position:absolute;z-index:30;top:calc(100% + 6px);left:0;width:360px;padding:8px;border:1px solid var(--line);border-radius:8px;background:var(--sheet);box-shadow:0 14px 40px -14px #000}
.ff-popover.ff-pop-right {left:auto;right:0}
.ff-popover h4,.canvas-html .ff-popover h4 {margin:0;padding:2px 6px 6px;font-size:11px;font-weight:600;letter-spacing:.04em;text-transform:uppercase;color:var(--sub)}
.ff-menu {width:auto;min-width:220px;display:flex;flex-direction:column}
.ff-app .ff-menu .bp6-button {justify-content:flex-start;width:100%}
.ff-menu-form {width:300px;padding:10px 12px}
.ff-menu-form .ff-field {margin-top:0}
.ff-problem-row {display:grid;grid-template-columns:18px 1fr;gap:2px 8px;width:100%;padding:6px;border:0;border-radius:6px;background:none;color:inherit;font:inherit;text-align:left;cursor:pointer}
.ff-problem-row:hover {background:color-mix(in srgb,var(--red) 9%,transparent)}
.ff-problem-row>svg {color:var(--red);margin-top:2px}
.ff-problem-row small {grid-column:2;color:var(--sub);font-size:12px}
.ff-pop-note {padding:6px;font-size:11.5px}
.ff-count {display:inline-grid;place-items:center;min-width:18px;height:18px;padding:0 5px;border-radius:9px;background:var(--amber);color:var(--sheet);font-size:11px;font-weight:700}

.ff-notices {display:flex;flex-direction:column;gap:6px;padding:8px 10px;border-bottom:1px solid var(--line)}
.ff-notices .bp6-callout ul {margin:0;padding-left:18px;max-height:110px;overflow:auto}
.ff-notice-row {display:flex;flex-wrap:wrap;align-items:center;gap:8px}
.ff-notices .bp6-callout>p {margin:0 0 6px}
.ff-notice-way {display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin-top:6px}

.ff-work {display:flex;flex:1;min-height:0}
.ff-read-only {flex-direction:column;gap:12px;padding:16px;overflow:auto;user-select:text}
.ff-read-only pre {white-space:pre-wrap;overflow-wrap:anywhere}
.ff-side {width:248px;flex:none;display:flex;flex-direction:column;gap:2px;padding:10px;border-right:1px solid var(--line);background:var(--sheet);overflow:hidden auto}
.ff-side h2,.ff-side h3 {padding:0 4px}
.ff-side h3:first-child {margin-top:4px}
.ff-search {position:relative;flex:none}
.ff-search>svg {position:absolute;z-index:1;left:8px;top:7px;color:var(--sub);pointer-events:none}
.ff-app .ff-search .bp6-input {padding-left:28px}
.ff-side-hint {margin:6px 4px 2px;color:var(--sub);font-size:11.5px}
.ff-pal {display:grid;grid-template-columns:26px 1fr auto;align-items:center;gap:0 9px;width:100%;padding:4px 6px;border:0;border-radius:6px;background:none;color:inherit;font:inherit;text-align:left;cursor:grab}
.ff-pal:hover {background:color-mix(in srgb,var(--ink) 7%,transparent)}
.ff-pal .ff-symbol {grid-row:span 2}
.ff-pal-name {min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-pal small {grid-column:2/4;color:var(--sub);font-size:11.5px;line-height:1.3;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden}
.ff-drag {color:var(--line-strong);opacity:0;display:inline-flex}
.ff-pal:hover .ff-drag {opacity:1}
.ff-pal-preset .ff-symbol {position:relative}
.ff-pal-preset .ff-symbol::after {content:"";position:absolute;right:-2px;bottom:-2px;width:9px;height:9px;border-radius:3px;background:var(--sheet);box-shadow:inset 0 0 0 2px var(--tone)}
.ff-origin {font-size:10.5px;color:var(--sub);border:1px solid var(--line);border-radius:999px;padding:0 6px;line-height:16px}
/* Groups of the palette that open and close, and the templates under their blocks. */
.ff-acc-sec {border-top:1px solid var(--line);margin-top:6px;padding-top:4px}
.ff-side-hint+.ff-acc-sec {border-top:0}
.ff-acc {display:flex;align-items:center;gap:7px;width:100%;padding:5px 4px;border:0;border-radius:6px;background:none;color:var(--ink);font:inherit;text-align:left;cursor:pointer}
.ff-acc:hover {background:color-mix(in srgb,var(--ink) 6%,transparent)}
.ff-acc>svg:first-child {color:var(--sub);transition:transform .15s;flex:none}
.ff-acc[aria-expanded=true]>svg:first-child {transform:rotate(90deg)}
.ff-acc-sym {display:grid;place-items:center;width:20px;height:20px;border-radius:5px;background:color-mix(in srgb,var(--tone) 16%,transparent);color:var(--tone);flex:none}
.ff-acc-name {font-size:11px;font-weight:650;letter-spacing:.04em;text-transform:uppercase}
.ff-acc-count {margin-left:auto;min-width:20px;text-align:center;font-size:11px;color:var(--sub);border:1px solid var(--line);border-radius:999px;padding:0 6px}
.ff-acc-body {padding:2px 0 6px}
.ff-app .ff-acc-note {font-size:11.5px;color:var(--sub);margin:0 4px 4px 31px}
.ff-tpls {display:grid;gap:1px;margin:-2px 0 4px 41px;padding-left:6px;border-left:1px solid var(--line)}
.ff-tpls-own {margin:0 0 4px 25px;padding-left:0;border-left:0}
.ff-pal-tpl {display:flex;flex-direction:column;align-items:flex-start;width:100%;padding:2px 6px;border:0;border-radius:6px;background:none;color:inherit;font:inherit;font-size:12px;text-align:left;cursor:grab}
.ff-pal-tpl:hover {background:color-mix(in srgb,var(--ink) 7%,transparent)}
.ff-app .ff-pal-tpl code {max-width:100%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;padding:0;background:none;color:var(--sub);font-size:10.5px}
/* Labels, the comment, git and gh on the board and in the inspector. */
.ff-detail.ff-lbls {gap:3px}
.ff-lbl {flex:none;font-size:10.5px;font-weight:600;border-radius:4px;padding:0 4px;line-height:15px}
.ff-lbl-add {color:var(--green);background:color-mix(in srgb,var(--green) 14%,transparent)}
.ff-lbl-rem {color:var(--red);background:color-mix(in srgb,var(--red) 11%,transparent)}
.ff-detail .ff-tool {font-weight:650;color:var(--tone)}
.ff-detail em.ff-mono {font-size:10.5px}
.ff-lbl-big {display:inline-flex;align-items:center;gap:2px;font-size:12px;line-height:20px;padding:0 2px 0 7px;border-radius:999px}
.ff-lbl-big button {display:grid;place-items:center;padding:2px;border:0;border-radius:50%;background:none;color:inherit;cursor:pointer}
.ff-read {border:1px solid var(--line);background:none;color:var(--sub);cursor:pointer;padding:0 8px}
.ff-read-on {border-color:var(--accent);color:var(--accent);background:color-mix(in srgb,var(--accent) 12%,transparent)}
.ff-chips {display:flex;flex-wrap:wrap;align-items:center;gap:5px;padding:4px;border:1px solid var(--line-strong);border-radius:4px;background:var(--sheet)}
/* The window styles every field of a canvas; inside the chips the field is bare. */
.ff-app .ff-chips .ff-chip-input,.canvas-html .ff-app .ff-chips .ff-chip-input {flex:1;min-width:110px;min-height:22px;padding:0 4px;border:0;outline:0;box-shadow:none;background:none;color:var(--ink);font:inherit;font-size:13px}
.ff-labels-preview {margin-top:12px;padding:9px 11px;border:1px solid var(--line);border-radius:8px;background:var(--panel2)}
.ff-preview-head {display:flex;align-items:center;gap:6px;color:var(--sub);font-size:12px}
.ff-preview-head svg {color:var(--ink)}
.ff-preview-head b {color:var(--ink)}
.ff-gh-labels {display:flex;flex-wrap:wrap;gap:6px;margin-top:8px}
.ff-gh-label {padding:0 9px;border:1px solid var(--line-strong);border-radius:999px;background:var(--panel3);font-size:12px;font-weight:600;line-height:20px}
.ff-gh-new {border-color:color-mix(in srgb,var(--green) 55%,transparent);box-shadow:0 0 0 2px color-mix(in srgb,var(--green) 30%,transparent)}
.ff-gh-new::before {content:"+ ";color:var(--green)}
.ff-gh-gone {text-decoration:line-through;opacity:.55}
.ff-app .ff-preview-note {margin-top:6px;font-size:11.5px}
.ff-holders {display:flex;flex-wrap:wrap;gap:5px;margin-top:10px}
.ff-holders-title {width:100%;color:var(--sub);font-size:12px}
.ff-holder {display:inline-flex;align-items:baseline;gap:5px;max-width:100%;padding:1px 7px;border:1px solid var(--line);border-radius:6px;background:var(--panel2);color:inherit;font:inherit;cursor:pointer}
.ff-holder:hover {border-color:var(--accent)}
.ff-holder code {font-size:11.5px}
.ff-holder small {overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--sub);font-size:11px}
.ff-prefixed {display:flex;align-items:stretch}
.ff-prefix {display:grid;place-items:center;padding:0 8px;border:1px solid var(--line-strong);border-right:0;border-radius:4px 0 0 4px;background:var(--panel3);color:var(--sub)}
.ff-app .ff-prefixed .bp6-input-group {flex:1}
.ff-app .ff-prefixed .bp6-input {border-radius:0 4px 4px 0;font-family:ui-monospace,SFMono-Regular,Menlo,monospace;font-size:12.5px}
.ff-app textarea.bp6-input.ff-mono {font-family:ui-monospace,SFMono-Regular,Menlo,monospace;font-size:12.5px}
.ff-runs-as {margin-top:6px;font-size:11.5px;overflow-wrap:anywhere}
.ff-hint-line {display:flex;gap:6px;margin-top:8px;color:var(--sub);font-size:11.5px}
.ff-hint-line svg,.ff-info svg {flex:none;margin-top:1px}
.ff-info {display:flex;gap:8px;margin-top:12px;padding:8px 10px;border:1px solid color-mix(in srgb,var(--accent) 25%,transparent);border-radius:6px;background:color-mix(in srgb,var(--accent) 9%,transparent);font-size:12px}
/* Quality gates: the checks in the inspector, what agents are told, and a run. */
.ff-app .ff-actions-small .bp6-button {font-size:12px;min-height:22px}
.ff-check-row {display:grid;grid-template-columns:16px 16px minmax(0,1fr) 26px;gap:4px 6px;align-items:center;margin-top:8px;padding:6px;border:1px solid var(--line);border-radius:6px;background:var(--panel2)}
.ff-check-row.ff-dragging {opacity:.5}
.ff-drag-h {display:grid;place-items:center;color:var(--sub);cursor:grab}
.ff-drag-h:focus-visible {outline:2px solid var(--accent);outline-offset:1px;border-radius:4px}
.ff-check-n {color:var(--sub);font-size:11px;text-align:center}
.ff-app .ff-check-name .bp6-input {font-family:ui-monospace,SFMono-Regular,Menlo,monospace;font-weight:600;font-size:12.5px}
.ff-app .ff-check-cmd {grid-column:2/5}
.ff-app .ff-check-cmd .bp6-input {font-family:ui-monospace,SFMono-Regular,Menlo,monospace;font-size:11.5px;color:var(--sub)}
.ff-told {margin-top:14px;padding:10px 12px;border:1px dashed color-mix(in srgb,var(--accent) 45%,transparent);border-radius:8px;background:color-mix(in srgb,var(--accent) 6%,transparent);font-size:12.5px}
.ff-told-head {display:flex;align-items:center;gap:6px;margin-bottom:6px;color:var(--accent);font-size:11px;font-weight:600;letter-spacing:.04em;text-transform:uppercase}
.ff-told-head .ff-chip {text-transform:none;letter-spacing:0;font-weight:400}
.ff-told-text {white-space:pre-line}
.ff-told .ff-switch {margin:2px 0 8px}
.ff-app .ff-told-note {margin-top:6px;font-size:11.5px}
.ff-gate-run.ff-detail {gap:6px}
.ff-gr {display:inline-flex;align-items:center;gap:2px;font-weight:600}
.ff-gr-ok {color:var(--green)}.ff-gr-bad {color:var(--red)}.ff-gr-skip {color:var(--sub)}
.ff-checks-run {display:flex;flex-direction:column}
.ff-crun {display:grid;grid-template-columns:20px minmax(0,1fr) auto;gap:4px 8px;align-items:center;padding:6px 4px;border-bottom:1px solid var(--line);overflow-wrap:anywhere}
.ff-crun:last-of-type {border-bottom:0}
.ff-crun-pass .ff-crun-ico {color:var(--green)}.ff-crun-fail .ff-crun-ico {color:var(--red)}.ff-crun-skip {color:var(--sub)}
.ff-crun-ico {display:grid;place-items:center}
.ff-crun-out {grid-column:1/4;min-width:0}
details.ff-crun-out>summary {cursor:pointer}
.ff-app .ff-result-text {max-width:100%;margin:4px 0;padding:6px 8px;background:var(--panel2);border-radius:4px;white-space:pre-wrap;overflow-wrap:anywhere}
.ff-run-panel[data-invocation] .ff-checks-run {overflow-wrap:anywhere}
.ff-outline-row .ff-bad {margin-left:auto;display:inline-flex;align-items:center;gap:3px;color:var(--red);font-size:11px;flex:none}
.ff-panel {width:352px;flex:none;padding:12px 14px;border-left:1px solid var(--line);background:var(--sheet);overflow:auto}
.ff-panel-head {display:flex;align-items:center;gap:8px;margin:10px 0 4px}
.ff-board {position:relative;flex:1;min-width:0;container-type:inline-size}
/* React Flow fills its zoom glyphs. The editor tools are stroke icons and need their open contours. */
.ff-board .react-flow__controls-button svg[fill="none"] {fill:none;width:16px;height:16px;max-width:16px;max-height:16px}
.ff-board .react-flow__controls-button:disabled svg[fill="none"] {opacity:.42}

/* Fields: a label above its control. */
.ff-app .ff-field {display:flex;flex-direction:column;align-items:stretch;gap:4px;margin-top:12px;color:var(--sub);font-size:12px}
.ff-app .ff-field>:not(span) {color:var(--ink);font-size:13px}
.ff-app .ff-field .bp6-html-select,.ff-app .ff-field .bp6-input-group {width:100%}
.ff-app textarea.bp6-input {min-height:72px;resize:vertical}
.ff-app textarea.bp6-input.ff-prose {font-family:inherit;font-size:13px}
/* The text of a field wraps, also a long word: it never scrolls sideways. WebKit sizes the placeholder of a text area as if
   the window were not zoomed, and in a zoomed window that alone overflows the field and shows a scrollbar under it. */
.ff-app textarea.bp6-input {overflow-x:hidden;overflow-wrap:anywhere}
.ff-app textarea.bp6-input.tall {min-height:170px}
.ff-app textarea.bp6-input.ff-four {min-height:92px}
.ff-app textarea.bp6-input.ff-body {min-height:112px}
.ff-app .ff-check {margin:12px 0 0}
.ff-actions {display:flex;flex-wrap:wrap;gap:6px;margin-top:12px}
.ff-list {display:grid;gap:6px}
.ff-list-row {display:flex;gap:6px;align-items:center}
.ff-list-row>code,.ff-list-row>.bp6-input-group {flex:1;min-width:0}

/* Rows of a list: a block to add, a run, a trigger, a model profile. */
.ff-run {border:1px solid transparent;background:transparent;color:inherit;font:inherit;cursor:pointer;border-radius:6px;text-align:left;width:100%;padding:5px 6px;display:flex;align-items:center;gap:9px}
.ff-run:hover {background:color-mix(in srgb,var(--ink) 7%,transparent)}

/* The inspector: the kind of block, its id and what it does, then sections. */
.ff-ins-top {--tone:var(--sub)}
.ff-eyebrow {display:flex;align-items:center;gap:6px;font-size:11px;font-weight:600;letter-spacing:.04em;text-transform:uppercase;color:var(--tone)}
.ff-ins-head {display:flex;align-items:center;gap:10px;margin-top:6px}
.ff-ins-head .ff-symbol {width:32px;height:32px;border-radius:8px}
.ff-name {flex:1;min-width:0;display:flex;align-items:center;gap:4px;padding:2px 6px;margin-left:-6px;border:1px solid transparent;border-radius:4px;background:none;color:inherit;font:inherit;font-size:16px;font-weight:650;text-align:left}
.ff-name>span {min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-renamable {cursor:text}
.ff-renamable:hover {border-color:var(--line-strong)}
.ff-renamable>svg {margin-left:auto;color:var(--sub);flex:none}
.ff-app .ff-name-input {flex:1}
.ff-ins-sub {margin-top:6px;color:var(--sub);font-size:12px}
.ff-ins-sub b {color:var(--ink)}
.ff-sec {margin-top:16px;padding-top:12px;border-top:1px solid var(--line)}
.ff-app h3.ff-sec-title,.canvas-html .ff-app h3.ff-sec-title {display:flex;align-items:center;gap:6px;margin:0}
.ff-sec-title .ff-grow~* {text-transform:none;letter-spacing:0;font-weight:400}
.ff-app .ff-sec-title .bp6-button {font-size:12px;min-height:20px;padding:0 6px}
.ff-sec-text {margin-top:6px}
.ff-app .ff-narrow {width:90px}
.ff-app .ff-field .ff-narrow.bp6-input-group {width:90px}
.ff-switch {display:flex;flex-direction:column;gap:2px;margin-top:10px}
.ff-app .ff-switch .bp6-control {margin:0}
.ff-switch small {padding-left:38px;color:var(--sub);font-size:12px}
.ff-problem {margin-top:10px;padding:8px 10px;border-radius:6px;border:1px solid color-mix(in srgb,var(--red) 30%,transparent);background:color-mix(in srgb,var(--red) 11%,transparent);font-size:12.5px;overflow-wrap:anywhere}
.ff-problem b {color:var(--red)}
.ff-problem .ff-actions {margin-top:6px}
.ff-preset {margin-top:12px;padding:10px 12px;border:1px solid var(--line);border-radius:8px;background:var(--panel2)}
.ff-preset-head {display:flex;align-items:center;gap:6px;flex-wrap:wrap}
.ff-preset-head b {font-weight:650}
.ff-preset>.ff-hint {margin-top:4px}
.ff-app .ff-preset .ff-actions {margin-top:10px;gap:4px}
.ff-app .ff-preset .ff-actions .bp6-button,.ff-app .ff-problem .bp6-button {font-size:12px;min-height:22px}
.ff-task {position:relative;margin-top:8px;padding:7px 9px;border-left:3px solid color-mix(in srgb,var(--rose) 45%,transparent);background:var(--sheet);border-radius:0 6px 6px 0;font-size:12px;max-height:76px;overflow:hidden}
.ff-task::after {content:"";position:absolute;left:0;right:0;bottom:0;height:26px;background:linear-gradient(transparent,var(--sheet))}
.ff-task.ff-whole {max-height:none}
.ff-task.ff-whole::after {display:none}
.ff-task .ff-md {max-height:none;overflow:visible}
.ff-meta-row {display:flex;flex-wrap:wrap;gap:4px 10px;margin-top:8px;font-size:12px;color:var(--sub)}
.ff-meta-row code {color:var(--ink);margin-left:3px}
.ff-conn {display:grid;grid-template-columns:92px 14px minmax(0,1fr) 26px;gap:6px;align-items:center;margin-top:8px}
.ff-conn>svg {color:var(--sub)}
.ff-conn-limit {grid-column:1/-1;display:flex;align-items:center;justify-content:flex-end;gap:6px;margin-right:32px;color:var(--sub);font-size:11.5px;white-space:nowrap}
.ff-app .ff-conn-limit .ff-narrow {width:64px}
.ff-port {display:inline-flex;align-items:center;gap:4px;min-width:0;justify-self:start;max-width:100%;padding:2px 7px;border:1px solid var(--line-strong);border-radius:999px;font-size:12px;font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-port-back {border-color:color-mix(in srgb,var(--orange) 60%,transparent);color:var(--orange)}
.ff-port-open {border-color:var(--red);color:var(--red)}
.ff-port-error,.ff-ptag-error {border-color:color-mix(in srgb,var(--red) 60%,transparent);color:var(--red)}
.ff-env-row {display:grid;grid-template-columns:minmax(0,2fr) 10px minmax(0,3fr) 26px;gap:6px;align-items:center;margin-top:8px}
.ff-env-row>span {color:var(--sub);text-align:center}
.ff-app .ff-conn .ff-bad select {box-shadow:0 0 0 1px var(--red);border-color:var(--red)}
.ff-loops {display:inline-flex;align-items:center;gap:4px;padding:0 7px;border-radius:999px;background:color-mix(in srgb,var(--orange) 16%,transparent);color:var(--orange);font-size:11px}
.ff-add-port {display:grid;grid-template-columns:1fr auto;gap:6px;margin-top:10px}
.ff-conn-note {margin-top:6px;font-size:11.5px}
.ff-more {margin-top:16px;padding-top:10px;border-top:1px solid var(--line)}
.ff-more>summary {cursor:pointer;list-style:none;display:flex;align-items:center;gap:6px;font-size:11px;font-weight:600;letter-spacing:.04em;text-transform:uppercase;color:var(--sub)}
.ff-more>summary::-webkit-details-marker {display:none}
.ff-more>summary::before {content:"▸";transition:transform .15s}
.ff-more[open]>summary::before {transform:rotate(90deg)}
.ff-more>summary .ff-hint {text-transform:none;letter-spacing:0;font-weight:400;font-size:12px}
.ff-swatches {display:flex;flex-wrap:wrap;gap:4px}
.ff-app .ff-swatches button {display:grid;place-items:center;min-width:28px;height:28px;padding:0 5px;border:1px solid var(--line);border-radius:6px;color:var(--ink);background:var(--sheet);cursor:pointer}
.ff-swatches i {width:15px;height:15px;border-radius:50%;background:var(--tone)}
.ff-app .ff-swatches button:hover,.ff-app .ff-swatches button[aria-pressed=true] {border-color:var(--accent);background:color-mix(in srgb,var(--accent) 12%,var(--sheet))}
.ff-more>:not(summary) {margin-top:8px}
.ff-foot-note {margin-top:14px;font-size:11.5px}
.ff-run {display:grid;gap:3px;padding:7px 8px}
.ff-run[aria-pressed=true] {background:color-mix(in srgb,var(--accent) 14%,transparent);border-color:color-mix(in srgb,var(--accent) 45%,transparent)}
.ff-run b {font-weight:550;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden}
.ff-run small {display:flex;align-items:center;flex-wrap:wrap;gap:6px;color:var(--sub);font-size:11px}
/* Rows of a short list: the outline of a workflow and its latest runs. */
.ff-outline-row {display:flex;align-items:center;gap:8px;width:100%;padding:3px 6px;border:0;border-radius:5px;background:none;color:var(--sub);font:inherit;font-size:12px;text-align:left;cursor:pointer}
.ff-outline-row:hover,.ff-outline-row[aria-pressed=true] {background:color-mix(in srgb,var(--accent) 12%,transparent);color:var(--ink)}
.ff-outline-row .ff-symbol {height:18px;width:18px;border-radius:5px}
.ff-outline-row>span:not(.ff-symbol):not(.bp6-tag):not(.ff-bad) {flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-recent {justify-content:space-between;padding:4px 6px}

/* A choice among a few values, as the views of a tab of the window. */
.ff-seg {display:inline-flex;gap:2px;padding:2px;border-radius:6px;background:var(--panel3)}
.ff-seg button {display:inline-flex;align-items:center;justify-content:center;gap:6px;min-height:22px;padding:2px 10px;border:0;border-radius:4px;background:transparent;color:var(--sub);font:inherit;cursor:pointer;white-space:nowrap}
.ff-seg button:hover {color:var(--ink)}
.ff-seg button[aria-checked=true],.ff-seg button[aria-pressed=true] {background:var(--sheet);color:var(--ink);font-weight:550;box-shadow:0 1px 2px rgba(0,0,0,.18)}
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
.ff-app .ff-tool .bp6-html-select select {max-width:300px;text-overflow:ellipsis}
.ff-app .ff-tool .ff-moment {width:210px}
.ff-group {margin-top:12px;border:1px solid var(--line);border-radius:8px;background:var(--sheet);overflow:hidden}
.ff-group-head {display:flex;align-items:center;gap:8px;width:100%;padding:7px 12px;border:0;border-bottom:1px solid var(--line);background:var(--panel2);color:inherit;font:inherit;text-align:left;cursor:pointer}
.ff-group-head[aria-expanded=false] {border-bottom:0}
.ff-group-head>svg {color:var(--sub)}
.ff-group-head b {font-weight:600}
.ff-row,.ff-subflow-row {display:grid;grid-template-columns:104px minmax(220px,2.2fr) minmax(150px,1.2fr) minmax(190px,1.5fr) 76px 96px 112px 160px;align-items:center;gap:12px;padding:9px 12px;border-bottom:1px solid var(--line);cursor:pointer}
.ff-group>:last-child>.ff-row:last-child {border-bottom:0}
.ff-row:hover,.ff-subflow-row:hover {background:color-mix(in srgb,var(--accent) 6%,transparent)}
.ff-app .ff-row:focus-visible,.ff-app .ff-subflow-row:focus-visible {outline-offset:-2px}
.ff-row-head {padding-top:6px;padding-bottom:6px;color:var(--sub);font-size:11px;letter-spacing:.04em;text-transform:uppercase;cursor:default}
.ff-row-head:hover {background:none}
/* The subflows of a run under its row, on the same columns. The lines of the tree are drawn in the column of the run. */
.ff-row:has(+.ff-subflow-row) {border-bottom-color:transparent}
.ff-subflow-row {padding-block:5px;border-bottom:0}
.ff-subflow-row:last-child {padding-bottom:9px}
.ff-group>:not(:last-child)>.ff-subflow-row:last-child {border-bottom:1px solid var(--line)}
.ff-subflow-name {display:flex;align-items:center;align-self:stretch;gap:6px;min-width:0}
.ff-subflow-name b {font-weight:550;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-subflow-name i {position:relative;flex:none;align-self:stretch;width:18px}
.ff-subflow-name i::before,.ff-subflow-name i::after {content:"";position:absolute;left:7px;top:-9px;border-left:1.5px solid var(--line-strong)}
.ff-subflow-name i::before {display:none}
.ff-subflow-name i.ff-branch::before {display:block;bottom:50%;width:11px;border-bottom:1.5px solid var(--line-strong);border-bottom-left-radius:5px}
.ff-subflow-name i::after {display:none;bottom:-9px}
.ff-subflow-name i.ff-goes-on::after {display:block}
.ff-subflow-toggle {background:none;border-color:var(--line-strong);color:var(--ink);font-family:inherit;cursor:pointer}
.ff-subflow-toggle:hover {background:color-mix(in srgb,var(--accent) 9%,transparent)}
.ff-subflow-toggle i {width:7px;height:7px;border-radius:50%;background:var(--line-strong)}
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
:is(.ff-marks,.ff-subflow-toggle) .ff-mark-done {background:var(--green)}:is(.ff-marks,.ff-subflow-toggle) .ff-mark-running {background:var(--accent)}:is(.ff-marks,.ff-subflow-toggle) .ff-mark-asking,:is(.ff-marks,.ff-subflow-toggle) .ff-mark-waiting {background:var(--amber)}
:is(.ff-marks,.ff-subflow-toggle) .ff-mark-failed {background:var(--red)}:is(.ff-marks,.ff-subflow-toggle) .ff-mark-cancelled {background:var(--line-strong)}:is(.ff-marks,.ff-subflow-toggle) .ff-mark-paused {background:var(--mass-held)}
.ff-row-actions {display:flex;justify-content:flex-end;gap:4px}
.ff-c-cost {text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}
/* Work that was sent back. */
.ff-back {color:var(--amber)}
.ff-runs-empty {padding:40px 0}

/* Insights: the counts of the runs of a workflow. */
.ff-ins {flex:1;min-width:0;padding:14px 18px 24px}
.ff-ins-tools {display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin:0 0 12px}
.ff-ins .ff-tile {cursor:default}
.ff-ins .ff-tile:hover {border-color:var(--line)}
.ff-ins .ff-tile small {display:block;margin-top:2px;color:var(--sub);font-size:11.5px}
.ff-ins-box {margin-top:12px;border:1px solid var(--line);border-radius:8px;background:var(--sheet);overflow:hidden}
.ff-ins-box>h2 {display:flex;align-items:baseline;gap:8px;padding:8px 12px;border-bottom:1px solid var(--line);background:var(--panel2)}
.ff-ins-box>h2 small {font-weight:400;color:var(--sub);font-size:12px}
.ff-ins-box .ff-table {margin-top:0}
.ff-ins-box .ff-table th,.ff-ins-box .ff-table td {padding:8px 12px;vertical-align:top}
.ff-ins-box .ff-table th {white-space:nowrap}
.ff-ins-box .ff-chip {margin:0 4px 3px 0}
.ff-ins-none {padding:12px;color:var(--sub)}
.ff-ins-two {display:grid;grid-template-columns:repeat(auto-fit,minmax(340px,1fr));gap:0 12px}
.ff-ins-way {font-weight:600;white-space:nowrap}
.ff-ins-way i {font-style:normal;font-weight:400;color:var(--orange)}
.ff-ins-row {display:flex;flex-wrap:wrap;align-items:center;gap:6px;margin-top:2px}
.ff-meter {display:inline-block;width:96px;height:6px;margin-right:6px;border-radius:3px;background:var(--panel3);vertical-align:middle;overflow:hidden}
.ff-meter>i {display:block;height:100%;border-radius:3px;background:var(--green)}
.ff-meter.ff-cost>i {background:var(--violet)}
.ff-nowrap {white-space:nowrap}
.ff-table .ff-bad {color:var(--red);font-weight:600}
.ff-chip.ff-fault-work {color:var(--blue);border-color:color-mix(in srgb,var(--blue) 45%,transparent)}
.ff-chip.ff-fault-check {color:var(--amber);border-color:color-mix(in srgb,var(--amber) 45%,transparent)}
.ff-chip.ff-fault-environment {color:var(--red);border-color:color-mix(in srgb,var(--red) 45%,transparent)}
.ff-chip.ff-why-missing,.ff-chip.ff-why-unclear {color:var(--amber);border-color:color-mix(in srgb,var(--amber) 45%,transparent)}
.ff-chip.ff-why-unmet {color:var(--blue);border-color:color-mix(in srgb,var(--blue) 45%,transparent)}
.ff-ins-note {padding:6px 12px 10px}
.ff-chip.ff-verdict-good {color:var(--green);border-color:color-mix(in srgb,var(--green) 45%,transparent)}
.ff-chip.ff-verdict-acceptable {color:var(--amber);border-color:color-mix(in srgb,var(--amber) 45%,transparent)}
.ff-chip.ff-verdict-bad {color:var(--red);border-color:color-mix(in srgb,var(--red) 45%,transparent)}
.ff-chip.ff-chip-warn {color:var(--amber);border-color:color-mix(in srgb,var(--amber) 45%,transparent);background:color-mix(in srgb,var(--amber) 10%,transparent)}
.ff-ins-said {margin-top:4px}
.ff-ins-said summary {color:var(--sub);font-size:12px;cursor:pointer}
.ff-ins-said button {display:block;width:100%;margin-top:4px;padding:5px 8px;border:0;border-left:2px solid var(--line-strong);border-radius:0 6px 6px 0;background:var(--panel2);color:inherit;font:inherit;text-align:left;cursor:pointer}
.ff-ins-said button:hover {background:var(--panel3)}
.ff-ins-said small {color:var(--sub)}
.ff-ins-few {opacity:.62}
.ff-ins-foot {margin-top:10px;color:var(--sub);font-size:12px}
/* A narrow tab leaves out the workflow of a run. */
@container (max-width: 1000px) {
    .ff-row,.ff-subflow-row {grid-template-columns:100px minmax(180px,1fr) minmax(160px,1fr) 70px 92px 104px 160px}
    :is(.ff-row,.ff-subflow-row) .ff-c-wf {display:none}
}

/* A run on its board: a head with its way back and what it comes from. */
.ff-detail-head {display:flex;flex-wrap:wrap;align-items:center;gap:8px;flex:none;padding:6px 12px;border-bottom:1px solid var(--line);background:var(--sheet)}
.ff-detail-head h2 {min-width:0;max-width:50%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-size:14px}
/* Under the head of a run: how it turned out, as a person says it, and what the whole run cost. */
.ff-summary {display:flex;flex-wrap:wrap;align-items:center;gap:6px 10px;flex:none;padding:6px 12px;border-bottom:1px solid var(--line);background:var(--sheet)}
.ff-summary-note {width:260px}
.ff-summary-sum b,.ff-cost {color:var(--ink);font-weight:550}
.ff-summary .ff-seg button[aria-pressed=true][data-value=good] {color:var(--green)}
.ff-summary .ff-seg button[aria-pressed=true][data-value=acceptable] {color:var(--amber)}
.ff-summary .ff-seg button[aria-pressed=true][data-value=bad] {color:var(--red)}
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
/* The rounds a run carried over from the run it continues, under a line of their own. */
.ff-carried-divider {position:relative;margin:4px 0 12px;padding-top:8px;border-top:1px dashed var(--line-strong);color:var(--sub);font-size:12px}
.ff-carried-divider .ff-link {font-size:12px}
.ff-carried-marks {display:flex;flex-wrap:wrap;align-items:center;gap:6px;margin-top:4px}
.ff-tl:has(.ff-carried-marks)::before {border-style:dashed}
.ff-carried-result {margin-top:6px}
/* What a block said was wrong, and what happened to a run besides the results of its blocks. */
.ff-said {margin-top:6px;font-size:12.5px;overflow-wrap:anywhere}
.ff-events {display:flex;flex-direction:column;gap:8px;margin-top:10px}
.ff-event {display:grid;grid-template-columns:auto 8px minmax(0,1fr);align-items:baseline;gap:8px;font-size:12.5px;overflow-wrap:anywhere}
.ff-event time {color:var(--sub);font-size:11.5px;font-variant-numeric:tabular-nums;white-space:nowrap}
.ff-event i {width:8px;height:8px;border-radius:50%;background:var(--blue)}
.ff-event-ok i {background:var(--green)}
.ff-event-warn i {background:var(--amber)}
.ff-event-bad i {background:var(--red)}
.ff-fact {display:flex;flex-direction:column;gap:3px;margin-top:12px;color:var(--sub);font-size:12px}
.ff-fact>div {color:var(--ink);font-size:13px;overflow-wrap:anywhere}
.ff-checkpoint {margin-bottom:8px}
.ff-chip-link {padding:0;border:0;background:none;color:inherit;font:inherit;cursor:pointer}
/* The preview of continuing a run: its band over the board, and what continuing would do in the panel beside it. */
.ff-preview-band {display:flex;flex-wrap:wrap;align-items:center;gap:8px;flex:none;padding:6px 12px;border-bottom:1px solid var(--line);
    background:color-mix(in srgb,var(--blue) 10%,var(--sheet));box-shadow:inset 3px 0 0 var(--blue)}
.ff-app .ff-preview-band h2 {font-size:13.5px}
.ff-preview-band h2:focus-visible {outline:2px solid var(--blue);outline-offset:2px;border-radius:3px}
.ff-preview-mark {display:inline-flex;color:var(--blue)}
.ff-preview-says {min-width:0;font-size:12.5px}
.ff-preview-why {max-width:340px;font-size:12.5px}
.ff-preview-actions {display:flex;align-items:center;gap:6px}
.ff-continue-panel>h3 {margin:12px 0 8px}
/* For a run on its way: what Apply does, in one line under the title, as the band says it. */
.ff-continue-effect {margin:0 0 10px;font-size:13px}
.ff-continue-panel>.bp6-callout {margin-bottom:10px}
.ff-continue-panel[aria-busy=true] .ff-happens-list {opacity:.7}
.ff-happens-list {margin:10px 0 4px;border:1px solid var(--line);border-radius:8px;background:var(--sheet)}
.ff-happens+.ff-happens {border-top:1px solid var(--line)}
.ff-happens>details>summary {display:flex;flex-wrap:wrap;align-items:baseline;gap:2px 8px;padding:8px 10px;cursor:pointer;list-style:none}
.ff-happens>details>summary::-webkit-details-marker {display:none}
/* The marker follows the row as it opens and closes, by the toggle of its details. */
.ff-happens-chevron {margin-left:auto;padding-left:8px;color:var(--sub);transition:transform .15s}
.ff-happens-chevron.ff-open {transform:rotate(90deg)}
.ff-happens summary b {flex:1 1 auto;min-width:0}
.ff-happens-mark {flex:none;align-self:center;display:inline-flex}
.ff-happens-fine .ff-happens-mark {color:var(--green)}
.ff-happens-note .ff-happens-mark {color:var(--blue)}
.ff-happens-warning .ff-happens-mark {color:var(--amber)}
.ff-happens-blocking .ff-happens-mark {color:var(--red)}
/* One sentence under the name of a row, as wide as the panel lets it. */
.ff-happens-line {order:3;flex:1 0 100%;min-width:0;padding-left:23px;color:var(--sub);font-size:12.5px;overflow-wrap:anywhere}
.ff-happens-newer {display:block}
.ff-happens-details {padding:0 10px 12px 33px;font-size:13px}
.ff-happens-details>:first-child {margin-top:0}
.ff-happens-details p,.ff-happens-details>div {margin:8px 0 0}
.ff-happens>.ff-check {margin:0;padding:0 10px 12px 33px}
.ff-continue-gaps {margin-top:6px}
/* The blocks named to go on at, and the results left with the block each is now. */
.ff-entries {display:flex;flex-direction:column;gap:4px;margin:0 0 6px;padding:0;list-style:none}
.ff-entries li {display:flex;align-items:center;justify-content:space-between;gap:8px;padding:2px 2px 2px 10px;border:1px solid var(--line);border-radius:6px;background:var(--panel2)}
.ff-entry-name {flex:1;min-width:0;overflow-wrap:anywhere}
.ff-entries li:has(.ff-entry-fault) {flex-wrap:wrap;border-color:color-mix(in srgb,var(--red) 55%,var(--line))}
.ff-entry-fault {flex-basis:100%;margin:0 0 4px;font-size:12px}
.ff-entries li .bp6-html-select {flex:none;max-width:45%}
.ff-app .ff-field>.ff-entries-none {margin:0 0 6px;color:var(--sub);font-size:12.5px}
.ff-app .ff-field>.ff-hint {color:var(--sub);font-size:12px}
.ff-happens-details .ff-left-result {margin-top:10px;padding-top:8px;border-top:1px solid var(--line)}
.ff-left-result .ff-field {margin-top:6px}
.ff-paths {margin-top:4px;font-size:12px}
.ff-link {padding:0;border:0;background:none;color:var(--sub);font:inherit;text-decoration:underline;cursor:pointer}
.ff-link:hover {color:var(--ink)}
.ff-check {display:flex;align-items:flex-start;gap:8px;margin-top:10px;font-size:13px}
.ff-prose-text {white-space:pre-wrap}

/* The form that starts a run, over the canvas. */
.ff-app .ff-dialog {position:absolute;z-index:10;top:56px;left:50%;transform:translateX(-50%);display:flex;flex-direction:column;width:min(520px,calc(100% - 32px));max-height:calc(100% - 72px);border:1px solid var(--line);border-radius:8px;background:var(--sheet);box-shadow:0 20px 60px -20px #000;overflow:clip}
.ff-dialog-head {display:flex;align-items:center;justify-content:space-between;padding:8px 10px 8px 16px;border-bottom:1px solid var(--line)}
.ff-app .ff-dialog-head h2 {font-size:15px}
/* The body scrolls, never the dialog: it holds what it positions, such as the line only a screen reader reads, and the dialog clips. */
.ff-dialog-body {position:relative;flex:1;min-height:0;overflow:auto;padding:10px 16px 14px}
.ff-dialog-foot {display:flex;justify-content:flex-end;gap:8px;padding:10px 14px;border-top:1px solid var(--line);background:var(--panel2)}

/* Blocks have a hue each, from the window's series colors. */
.ff-indigo {--tone:var(--indigo)}.ff-tracker {--tone:var(--tracker)}.ff-git {--tone:var(--git)}.ff-hub {--tone:var(--hub)}.ff-gates {--tone:var(--gates)}.ff-mint {--tone:var(--mint)}.ff-violet {--tone:var(--violet)}.ff-amber {--tone:var(--amber)}.ff-blue {--tone:var(--blue)}.ff-rose {--tone:var(--rose)}
.ff-symbol {display:grid;place-items:center;flex:none;border-radius:7px;height:26px;width:26px;background:color-mix(in srgb,var(--tone) 16%,transparent);color:var(--tone)}
.ff-layouts {position:absolute;z-index:5;top:10px;left:50%;transform:translateX(-50%);border:1px solid var(--line);font-size:12px}
.ff-popover.ff-sides {width:min(265px,100%);overflow-wrap:anywhere}
.ff-sides .ff-field {margin:0 0 8px}
.ff-sides small {color:var(--sub)}
.ff-line-tools {fill:var(--sheet);stroke:var(--accent);stroke-width:1.75;pointer-events:none}
.ff-line-tools line {stroke-width:1;stroke-dasharray:4 4;vector-effect:non-scaling-stroke}
.ff-board .react-flow__edge.ff-drag-move {cursor:move}
.ff-board .react-flow__edge.ff-drag-ns-resize {cursor:ns-resize}
.ff-board .react-flow__edge.ff-drag-ew-resize {cursor:ew-resize}
.ff-board .ff-sides .ff-actions {margin-top:8px}
.ff-node {position:relative;width:230px;min-height:108px;border:1px solid var(--line-strong);border-radius:13px;background:var(--sheet);color:var(--ink);padding:10px 13px;text-align:left;box-shadow:0 6px 18px -12px #000}
.ff-node.ff-sized {width:100%;height:100%;min-height:0}
.ff-node.ff-tinted {background:color-mix(in srgb,var(--tone) 8%,var(--sheet))}
.ff-node .react-flow__resize-control.line {border-color:transparent!important}
.ff-node .react-flow__resize-control.handle {border-radius:50%;width:9px;height:9px}
.ff-node .react-flow__handle {z-index:2}
.ff-description {display:-webkit-box;-webkit-box-orient:vertical;overflow:hidden;overflow-wrap:anywhere;white-space:pre-line;font-size:12px;line-height:16px;margin-top:6px;color:var(--sub)}
.ff-sized .ff-node-state {flex-wrap:nowrap;overflow:hidden}
.ff-sized.ff-short-run .ff-node-state {position:absolute;top:100%;left:0;max-width:100%;margin-top:3px;background:var(--sheet);border-radius:6px}
.ff-node .ff-symbol {height:36px;width:36px;border-radius:10px}
.ff-node.ff-terminal {width:124px;border-radius:34px;text-align:center;display:flex;flex-direction:column;justify-content:center}
.ff-terminal .ff-node-row {flex-direction:column;gap:3px}
.ff-terminal .ff-symbol {height:24px;width:24px}
.ff-node-row small {display:block;color:var(--sub);font-size:12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.ff-node>.ff-detail {margin-top:6px;max-width:100%;font-size:12px}
.ff-mode {display:block;flex:none;width:fit-content;max-width:100%;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;padding:0 6px;border-radius:4px;font-size:12px;font-weight:700;line-height:1.45;color:var(--ink);background:color-mix(in srgb,var(--blue) 32%,var(--sheet))}
.ff-mode-skip {background:color-mix(in srgb,var(--orange) 42%,var(--sheet))}
.ff-outputs {display:flex;gap:4px;margin-top:7px}
.ff-outputs span {min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--blue);background:color-mix(in srgb,currentColor 11%,transparent);font-size:11px;font-weight:600;line-height:19px;border-radius:5px;padding:0 6px}
.ff-outputs .ff-output-back {color:var(--orange)}
.ff-outputs .ff-output-error {color:var(--red)}
.ff-node.selected {border-color:var(--tone);box-shadow:0 0 0 2px color-mix(in srgb,var(--tone) 35%,transparent),0 6px 18px -12px #000}
.ff-node.faulty {border-color:var(--red);border-left-color:var(--red)}
.ff-node-row {display:flex;align-items:center;gap:10px}
.ff-node-row>div {min-width:0;flex:1}
.ff-node-row strong {display:block;font-size:15px;font-weight:650;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-detail {display:flex;align-items:center;gap:4px;color:var(--sub);font-size:11px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:132px}
.ff-detail.ff-mono {display:block;font-size:10.5px}
.ff-detail.ff-missing {color:var(--red)}
.ff-detail:not(.ff-mono):not(:has(em)) {display:block}
.ff-detail em {font-style:normal;overflow:hidden;text-overflow:ellipsis}
.ff-pre {flex:none;font-size:9.5px;font-weight:650;letter-spacing:.03em;text-transform:uppercase;color:var(--tone);border:1px solid color-mix(in srgb,var(--tone) 45%,transparent);border-radius:4px;padding:0 3px;line-height:13px}
.ff-plus {flex:none;font-weight:700;color:var(--tone)}
.ff-join {flex:none;align-self:flex-start;display:grid;place-items:center;color:var(--sub)}
.ff-fault {position:absolute;z-index:2;top:-8px;right:-8px;width:18px;height:18px;border-radius:50%;background:var(--red);color:#fff;display:grid;place-items:center;font-size:11px;font-weight:800}
.ff-node .react-flow__handle.ff-open {border-color:var(--red);background:var(--sheet);box-shadow:0 0 0 3px color-mix(in srgb,var(--red) 22%,transparent)}
/* A port that leads nowhere: a dotted stub with its name, where a connection starts. */
.ff-stub {position:absolute;width:0;height:0;z-index:2}
.ff-stub-bottom {top:100%}.ff-stub-top {top:0}.ff-stub-right {left:100%}.ff-stub-left {left:0}
.ff-stub>i {position:absolute;pointer-events:none}
.ff-stub-bottom>i {left:-.8px;top:5px;height:38px;border-left:1.6px dashed var(--red)}
.ff-stub-top>i {left:-.8px;bottom:5px;height:38px;border-left:1.6px dashed var(--red)}
.ff-stub-right>i {top:-.8px;left:5px;width:38px;border-top:1.6px dashed var(--red)}
.ff-stub-left>i {top:-.8px;right:5px;width:38px;border-top:1.6px dashed var(--red)}
.ff-stub>.ff-ptag {position:absolute}
.ff-stub-bottom>.ff-ptag {top:51px;transform:translateX(-50%)}
.ff-stub-top>.ff-ptag {bottom:51px;transform:translateX(-50%)}
.ff-stub-right>.ff-ptag {left:44px;transform:translateY(-50%)}
.ff-stub-left>.ff-ptag {right:44px;transform:translateY(-50%)}
/* The name of a port on its line, next to the handle it leaves. */
.ff-ptag {position:absolute;z-index:1004;display:inline-flex;align-items:center;gap:3px;height:18px;padding:0 6px;border-radius:9px;border:1px solid var(--line-strong);background:var(--sheet);color:var(--ink);font:inherit;font-size:11px;font-weight:600;line-height:16px;white-space:nowrap;pointer-events:none}
.ff-ptag-back {border-color:color-mix(in srgb,var(--orange) 60%,transparent);color:var(--orange)}
.ff-ptag-open {border-color:var(--red);color:var(--red);background:color-mix(in srgb,var(--red) 9%,var(--sheet));pointer-events:auto;cursor:pointer}
.ff-ptag-open[aria-pressed=true] {box-shadow:0 0 0 2px color-mix(in srgb,var(--red) 35%,transparent)}
.ff-tip {position:absolute;left:calc(100% + 10px);top:-8px;width:210px;padding:6px 9px;border-radius:6px;background:var(--ink);color:var(--sheet);font-size:11.5px;font-weight:400;line-height:1.35;white-space:normal;text-align:left;box-shadow:0 6px 18px -12px #000;pointer-events:none}
.ff-tip::before {content:"";position:absolute;left:-5px;top:12px;border:5px solid transparent;border-left:0;border-right-color:var(--ink)}
.ff-legend {position:absolute;z-index:5;right:12px;bottom:12px;display:flex;flex-wrap:wrap;gap:4px 14px;align-items:center;max-width:calc(100% - 80px);padding:6px 10px;border:1px solid var(--line);border-radius:8px;background:var(--sheet);color:var(--sub);font-size:11.5px}
.ff-sources {display:flex;flex-wrap:wrap;gap:2px 14px}
.ff-legend span {display:inline-flex;align-items:center;gap:6px;white-space:nowrap}
/* A board too narrow for the legend shows the graph alone; a word never breaks letter by letter. */
@container (max-width: 460px) {.ff-legend {display:none}}
.ff-legend .ff-attach-hint {white-space:normal;color:var(--ink)}
.ff-legend svg {width:26px;height:8px}
.ff-legend path {fill:none;stroke-width:1.6}
.ff-l-next {stroke:var(--sub)}.ff-l-back {stroke:var(--orange);stroke-dasharray:5 4}.ff-l-open {stroke:var(--red);stroke-dasharray:3 3}.ff-l-error {stroke:var(--red);stroke-dasharray:8 3 2 3}
.ff-pending {position:absolute;z-index:5;left:50%;top:12px;transform:translateX(-50%);padding:6px 12px;border:1px solid var(--line);border-radius:8px;background:var(--sheet);box-shadow:0 6px 18px -12px #000;font-size:12px}
.ff-node-state {display:flex;flex-wrap:wrap;align-items:center;gap:6px;margin-top:8px}
.ff-node-state .bp6-tag {max-width:100%}
.ff-round {color:var(--sub);font-size:11px}
.ff-node.ff-stack {box-shadow:5px 5px 0 -1px var(--sheet),5px 5px 0 0 var(--line),0 6px 18px -12px #000}
.ff-node.ff-idle {opacity:.72;box-shadow:none}
/* A block whose result was carried over from the run this one continues: done, but not run here. */
.ff-node.ff-carried {border-style:dashed}
.ff-carried-tag {color:var(--sub);font-size:11px;font-style:italic}
/* A block of a preview that is new or changed in the workflow it continues with. */
.ff-change-tag {padding:0 6px;border-radius:9px;font-size:11px;font-weight:600}
.ff-change-tag-new {background:color-mix(in srgb,var(--green) 18%,transparent);color:color-mix(in srgb,var(--green) 70%,var(--ink))}
.ff-change-tag-changed {background:color-mix(in srgb,var(--amber) 20%,transparent);color:color-mix(in srgb,var(--amber) 60%,var(--ink))}
.ff-node.ff-change-new {outline:2px solid color-mix(in srgb,var(--green) 55%,transparent);outline-offset:3px}
.ff-node.ff-change-changed {outline:2px dashed color-mix(in srgb,var(--amber) 65%,transparent);outline-offset:3px}
.ff-running {--status:var(--blue)}.ff-waiting,.ff-asking {--status:var(--amber)}.ff-failed,.ff-blocked {--status:var(--red)}.ff-done,.ff-finished {--status:var(--green)}.ff-cancelled {--status:var(--sub)}
/* A round a pause holds: made, not begun. Its card is drawn dashed, as one that waits for the run to go on. */
.ff-paused {--status:var(--mass-held)}
.ff-node.ff-paused {border-style:dashed}
/* The head of a run whose pause waits for its blocks names them. */
.ff-pausing {display:inline-flex;align-items:center;gap:5px}
.ff-node.ff-running,.ff-node.ff-waiting,.ff-node.ff-asking,.ff-node.ff-failed {border-color:var(--status);box-shadow:0 0 0 3px color-mix(in srgb,var(--status) 28%,transparent),0 6px 18px -12px #000}
/* A block a mass is round has no glow of its own: the mass is its frame. */
.ff-node.ff-enclosed {box-shadow:0 6px 18px -12px #000}
.ff-node.ff-stack.ff-enclosed {box-shadow:5px 5px 0 -1px var(--sheet),5px 5px 0 0 var(--line),0 6px 18px -12px #000}
.ff-node .react-flow__handle {width:9px;height:9px}
/* The masses of the tokens of a run, in a layer over the lines and the blocks and under the counters, points and port
   tags: round a block on its border, or pieces of that frame and of the lines where they dock, thicker than a line,
   translucent and glowing, so that the border, the handles and the lines show through (mass.js, massLook). React Flow
   lifts a selected block to z-index 1000: the layer over the blocks stands above that, the masses at 1001, what is held
   while a token is dragged at 1001 too but later in the page and so over them, then port tags 1004, counts 1005,
   counters 1006 and points 1008, over what is held, so that the point meant shows. */
.ff-masses {position:absolute;z-index:1001;overflow:visible;pointer-events:none}
.ff-mass-working {--mass:var(--mass-working)}.ff-mass-waiting {--mass:var(--mass-waiting)}.ff-mass-held,.ff-mass-paused {--mass:var(--mass-held)}.ff-mass-stopped {--mass:var(--mass-stopped)}
.ff-mass path {fill:none;stroke:var(--mass);stroke-linecap:round;stroke-linejoin:round;pointer-events:none}
.ff-mass-frame {stroke-width:9.5px}
/* A mass round a block that works breathes, slightly, as long as it works: a ring a little outside it, apart from the
   layer of the masses, whose opacity alone changes, so that the compositor does it without painting that layer again
   (a block works for hours). */
.ff-mass-breath {position:absolute;left:0;top:0;z-index:1001;box-sizing:border-box;border:2.5px solid var(--mass);opacity:0;pointer-events:none;will-change:opacity;animation:ff-breathe 2.6s ease-in-out infinite}
@keyframes ff-breathe {50% {opacity:.5}}
@media (prefers-reduced-motion: reduce) {.ff-mass-breath {display:none}}
.ff-mass-piece {stroke-width:13px}
/* How many tokens a mass holds, where it holds more than one: in the colour of the mass, whole, its number dark on each. */
.ff-mass-count {position:absolute;left:0;top:0;z-index:1005;display:grid;place-items:center;box-sizing:border-box;min-width:20px;height:20px;padding:0 5px;border:2px solid var(--sheet);border-radius:10px;background:var(--mass);color:#1c2127;font-size:11px;font-weight:700;pointer-events:none}
/* A mass a pause holds wears the sign of a pause, where a count would stand: grey as a token that waits for other
   branches, and told apart from it by the sign. */
.ff-mass-pause {position:absolute;left:0;top:0;z-index:1005;display:flex;align-items:center;justify-content:center;gap:3px;box-sizing:border-box;width:20px;height:20px;border:2px solid var(--sheet);border-radius:10px;background:var(--mass);pointer-events:none}
.ff-mass-pause i {display:block;width:3px;height:8px;border-radius:1px;background:#1c2127}
/* While a preview is read again after a change, the masses it showed stay, paler: they are of the request before. */
.ff-board-reading .ff-masses,.ff-board-reading .ff-mass-count {opacity:.45;transition:opacity .2s}
/* Its hint stands at the foot of the board: the ways back run along the top of most graphs. */
.ff-pending.ff-pending-low {top:auto;bottom:12px;max-width:60%;text-align:center;pointer-events:none}
/* Moving the token: a mass of the list is grabbed and held as a drop of it at the pointer (mass.js); where it was taken it
   stays faint. */
.ff-mass-movable path {pointer-events:visibleStroke;cursor:grab}
.ff-mass-dragged {opacity:calc(.3 * var(--mass-opacity))}
.ff-mass-drop circle {fill:var(--mass);pointer-events:none}
/* While a token is dragged or one is to be added, the points take the pointer, also where a mass lies. */
.ff-board-dragging .ff-mass path,.ff-board-adding .ff-mass path {pointer-events:none}
/* The points a token is put at: the end of a connection, a ring before its arrowhead, over every line; its beginning, a
   diamond on the port of the block. Both lie over every line, mass and counter. */
.ff-point {position:absolute;left:0;top:0;z-index:1008;display:grid;place-items:center;width:22px;height:22px;transform:translate(-50%,-50%);pointer-events:all}
.ff-point i {box-sizing:border-box;width:12px;height:12px;border:2px dashed var(--accent);border-radius:50%;background:var(--sheet);transition:transform .12s}
.ff-point-start i {width:11px;height:11px;border-radius:2px;transform:rotate(45deg)}
.ff-point-asked i {border-style:solid;background:color-mix(in srgb,var(--accent) 30%,var(--sheet))}
.ff-point-over i {border-style:solid;border-width:3px;background:color-mix(in srgb,var(--accent) 45%,var(--sheet));transform:scale(1.4)}
.ff-point-start.ff-point-over i {transform:rotate(45deg) scale(1.4)}
.ff-point-faulty i {border-style:solid;border-color:var(--red);background:color-mix(in srgb,var(--red) 30%,var(--sheet))}
.ff-point-asked {cursor:grab}
.ff-board-adding .ff-point {cursor:copy}
/* The counter of a connection with a limit, at its middle, and what it opens. */
.ff-counter-at {position:absolute;z-index:1006;pointer-events:all}
.ff-counter {display:inline-flex;align-items:center;gap:3px;height:18px;padding:0 6px;border-radius:9px;border:1px solid color-mix(in srgb,var(--orange) 60%,transparent);background:var(--sheet);color:var(--orange);font:inherit;font-size:11px;font-weight:600;line-height:16px;white-space:nowrap;cursor:pointer}
.ff-counter-full {background:color-mix(in srgb,var(--orange) 16%,var(--sheet))}
.ff-counter-over {border-color:var(--red);color:var(--red);background:color-mix(in srgb,var(--red) 12%,var(--sheet))}
.ff-counter-reset {border-style:dashed;border-color:var(--accent);color:var(--accent);background:var(--sheet)}
.ff-counter.ff-open,.ff-counter:focus-visible {outline:2px solid var(--accent);outline-offset:2px}
/* A counter in the panel of a preview: its connection and count, then its box on a line of its own. */
.ff-counter-row {margin:0 0 6px}
.ff-counter-row>.ff-hint {white-space:nowrap}
.ff-counter-row>.ff-check {display:flex;margin:2px 0 0}
.ff-popover.ff-counter-panel {left:50%;width:300px;transform:translateX(-50%);font-size:12.5px;line-height:1.4}
.ff-counter-panel p {margin:0 0 6px}
.ff-badge {position:absolute;top:-9px;height:20px;min-width:20px;border-radius:10px;background:var(--amber);color:var(--sheet);font-size:11px;font-weight:700;display:flex;align-items:center;justify-content:center;padding:0 5px}
.ff-ask {right:-9px;font-size:12px}
.ff-app .ff-peek {position:absolute;top:6px;right:6px;width:24px;height:24px;border-radius:6px;border:1px solid var(--line);background:var(--sheet);color:var(--violet);display:grid;place-items:center;padding:0;cursor:pointer}
.ff-app .ff-peek {color:var(--indigo)}
.ff-app .ff-peek:hover {background:color-mix(in srgb,var(--indigo) 14%,var(--sheet))}
/* On the block selected in a run that can be continued: going on from there, above the block, clear of its state. */
.ff-app .ff-resume {position:absolute;bottom:100%;left:0;margin-bottom:6px;display:inline-flex;align-items:center;gap:5px;height:24px;padding:0 9px;border:1px solid var(--accent);border-radius:999px;background:var(--sheet);color:var(--ink);font:inherit;font-size:12px;white-space:nowrap;cursor:pointer;box-shadow:0 6px 18px -12px #000}
.ff-app .ff-resume:hover {background:color-mix(in srgb,var(--accent) 14%,var(--sheet))}
.ff-app .ff-resume:focus-visible {outline:2px solid var(--accent);outline-offset:2px}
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
/* The headings of a Markdown text are its own, not the small ones of the canvas. */
.ff-app .ff-md :is(h1,h2,h3,h4,h5,h6),.canvas-html .ff-app .ff-md :is(h1,h2,h3,h4,h5,h6) {font-size:calc(13px * var(--ui-text-scale,1));font-weight:650;color:inherit;letter-spacing:0;text-transform:none;margin:14px 0 6px}
.ff-app .ff-md h1,.canvas-html .ff-app .ff-md h1 {font-size:calc(17px * var(--ui-text-scale,1))}
.ff-app .ff-md h2,.canvas-html .ff-app .ff-md h2 {font-size:calc(15px * var(--ui-text-scale,1))}
.ff-app .ff-md .markdown-content > :is(h1,h2,h3,h4,h5,h6):first-child {margin-top:0}
.ff-answer {display:flex;flex-direction:column;gap:6px}
.ff-decision {display:flex;flex-direction:column;gap:8px;margin-top:8px}
.ff-md.ff-ask {padding:7px 9px;border-radius:6px;background:color-mix(in srgb,var(--amber) 14%,transparent)}
.ff-basis,.ff-brief {padding:7px 9px;border:1px solid var(--line);border-radius:6px}
.ff-shown .ff-md img {display:block;max-width:100%;margin:8px 0 14px;border:1px solid var(--line);border-radius:6px}
.ff-result-row {padding:3px 0}
.ff-result-row > summary {cursor:pointer}
.ff-result-row > summary > * {margin-right:8px}
.ff-result-row[open] {padding-bottom:10px}
.ff-choices {display:grid;grid-template-columns:auto 1fr;gap:6px 12px;align-items:center;font-size:12.5px;line-height:1.4}
.ff-choices > div {display:contents}
.ff-decision > .bp6-button {align-self:flex-start}
.ff-step-line {margin-top:6px;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden;overflow-wrap:anywhere}
.ff-app .ff-dialog.ff-stepview {top:28px;bottom:28px;width:min(1040px,calc(100% - 48px));max-height:none}
.ff-tl.ff-reading-now .ff-step {border-color:var(--accent);box-shadow:0 0 0 1px var(--accent)}
.ff-stepview-head {display:flex;align-items:center;justify-content:space-between;gap:12px;padding:8px 8px 8px 16px;border-bottom:1px solid var(--line)}
.ff-stepview-title {display:flex;align-items:center;gap:10px;min-width:0;flex:1}
.ff-stepview-title > * {flex-shrink:0}
.ff-stepview-title h2 {font-size:15px;white-space:nowrap}
.ff-stepview-title .ff-hint {flex:1 1 auto;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.ff-stepview-head > .ff-actions {flex-shrink:0;flex-wrap:nowrap}
.ff-stepview-body {flex:1;overflow:auto;padding:20px 24px 0}
.ff-reading {max-width:860px;margin:0 auto;display:flex;flex-direction:column;gap:12px;padding-bottom:20px;font-size:14px;line-height:1.55}
.ff-reading .ff-md {max-height:none;overflow:visible}
.ff-foot {position:sticky;bottom:0;z-index:1;background:var(--sheet);margin-top:4px;padding:12px 0 16px;border-top:1px solid var(--line);display:flex;flex-direction:column;gap:8px}
.ff-basis .ff-output {margin-top:4px}
.ff-output {margin-top:8px;display:flex;flex-direction:column;gap:8px;align-items:stretch}
.ff-output h4 {margin:0 0 4px;font-size:12px;color:var(--sub)}
.ff-output > .bp6-button {align-self:flex-start}
.ff-now p {display:flex;align-items:center;gap:6px;flex-wrap:wrap}
/* A sentence beside its sign wraps beside it, not under it. */
.ff-now .ff-now-text {flex:1 1 0;min-width:0}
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
/* The settings page of the Factory: cards for the service, the samples, the runs, the model profiles and the skill. */
.ff-app.ff-settings {position:relative;inset:auto;height:100%;overflow:auto;display:block;background:var(--sheet)}
.ff-settings-page {max-width:1060px;padding:4px 0 24px}
.ff-card {margin-bottom:14px;padding:14px 16px;border:1px solid var(--line);border-radius:8px;background:var(--panel2)}
.ff-card-head {display:flex;align-items:center;gap:8px;margin-bottom:6px}
.ff-card-head h3 {margin:0;font-size:14px;font-weight:650}
.ff-card-head svg {color:var(--sub)}
.ff-live {width:9px;height:9px;border-radius:50%;flex:none;background:var(--green);box-shadow:0 0 0 3px color-mix(in srgb,var(--green) 22%,transparent)}
.ff-live.ff-off {background:var(--sub);box-shadow:0 0 0 3px color-mix(in srgb,var(--sub) 22%,transparent)}
.ff-sfacts {display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:8px 18px;margin-top:10px}
.ff-sfact>span {display:block;font-size:11px;font-weight:600;letter-spacing:.04em;text-transform:uppercase;color:var(--sub)}
.ff-sfact>b {font-weight:550;overflow-wrap:anywhere}
.ff-banner {display:flex;align-items:center;gap:8px;margin-top:10px;padding:8px 10px;border-radius:6px;background:color-mix(in srgb,var(--orange) 11%,transparent);color:var(--orange);font-size:12.5px}
.ff-samples {display:grid;grid-template-columns:repeat(auto-fit,minmax(230px,1fr));gap:10px;margin-top:10px}
.ff-sgroup {padding:10px 12px;border:1px solid var(--line);border-radius:7px;background:var(--sheet)}
.ff-sgroup-head {display:flex;align-items:center;gap:7px}
.ff-sgroup-head .ff-n {margin-left:auto}
.ff-sgroup p {margin:4px 0 6px;color:var(--sub);font-size:12px}
.ff-app .ff-srow {display:flex;width:100%;align-items:center;gap:7px;padding:2px 0;font-size:12.5px;cursor:pointer}
.ff-srow .ff-mono {font-size:12px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;min-width:0}
.ff-state {margin-left:auto;padding-left:6px;font-size:11.5px;color:var(--sub);white-space:nowrap}
.ff-state.ff-new {color:var(--green)}
.ff-state.ff-exists {color:var(--orange)}
.ff-state.ff-outdated {color:var(--orange)}
.ff-target {display:flex;flex-wrap:wrap;align-items:center;gap:10px;margin-top:12px}
.ff-cli {display:flex;align-items:center;gap:6px;margin:10px 0 0;color:var(--sub);font-size:12px}
.ff-cli code {padding:1px 6px;border-radius:4px;background:var(--panel3);color:var(--ink)}
.ff-result {margin-top:12px;padding:10px 12px;border-radius:6px;border:1px solid color-mix(in srgb,var(--green) 40%,transparent);background:color-mix(in srgb,var(--green) 9%,transparent)}
.ff-result b {color:var(--green)}
.ff-result p {margin:6px 0 0;font-size:12.5px}
.ff-warnline {display:flex;align-items:center;gap:8px;color:var(--orange)}
.ff-cleanup {display:flex;flex-wrap:wrap;align-items:center;gap:8px;margin-top:10px;padding:8px 10px;border:1px solid var(--line);border-radius:6px;background:var(--sheet)}
.ff-table {width:100%;border-collapse:collapse;margin-top:8px;font-size:12.5px}
.ff-table th,.ff-table td {text-align:left;padding:6px 8px;border-bottom:1px solid var(--line)}
.ff-table th {font-size:11px;font-weight:600;letter-spacing:.04em;text-transform:uppercase;color:var(--sub)}
.ff-table tr:last-child td {border-bottom:0}
.ff-table .ff-num {text-align:right;font-variant-numeric:tabular-nums}
.ff-table .ff-end {text-align:right}
.ff-skill {display:grid;grid-template-columns:1fr auto;gap:8px 16px;align-items:start}
.ff-prompt {margin-top:8px;padding:8px 10px;border:1px dashed var(--line-strong);border-radius:6px;background:var(--sheet);font-size:12.5px}
.ff-menu-sep {height:1px;margin:4px 2px;background:var(--line)}
.ff-auto {display:flex;flex-wrap:wrap;align-items:center;gap:4px 8px;padding:5px 0;border-bottom:1px solid var(--line)}
.ff-auto .ff-hint {flex-basis:100%}
.ff-auto-form,.ff-input-card {margin-top:8px;padding:10px;border:1px solid var(--line);border-radius:7px;background:var(--panel2)}
.ff-app .ff-narrow-wide {max-width:180px}
.ff-filtered {display:flex;align-items:center;gap:8px;margin:0 0 10px;padding:6px 10px;border-radius:6px;background:color-mix(in srgb,var(--accent) 10%,transparent);color:var(--ink);font-size:12.5px}
.ff-filtered svg {color:var(--accent)}
`;
