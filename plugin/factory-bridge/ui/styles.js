// Styles stay inside the canvas and follow the theme of the window.
export const styles = `
.ff-app {position:absolute;inset:0;display:flex;flex-direction:column;color:var(--ink);background:var(--sheet);font-size:13px;line-height:1.45}
.ff-dark {--sheet:#20272b;--board:#182125;--line:#354247;--ink:#eef3f1;--sub:#afbfbb;--accent:#94dfc8;--accent-ink:#102c23;--soft:#2c383b;--mint:#8edbc3;--violet:#c4b0f3;--amber:#f0c482;--blue:#93c4ef;--rose:#e7a5bc;color-scheme:dark}
.ff-light {--sheet:#fff;--board:#f3f6f5;--line:#d5dfdb;--ink:#1c302c;--sub:#526a63;--accent:#17654d;--accent-ink:white;--soft:#edf3ef;--mint:#23735b;--violet:#70499e;--amber:#98651b;--blue:#316897;--rose:#a14d68;color-scheme:light}
.ff-app * {box-sizing:border-box}
.ff-app button,.ff-app input,.ff-app textarea,.ff-app select {font:inherit;color:inherit}
.ff-app button {cursor:pointer}
.ff-app button:disabled {opacity:.5;cursor:default}
.ff-app :focus-visible {outline:2px solid var(--accent);outline-offset:2px}
.ff-app h2 {font-size:14px;font-weight:650;margin:0}
.ff-app h3 {font-size:11px;font-weight:650;color:var(--sub);letter-spacing:.03em;margin:14px 0 4px;text-transform:uppercase}
.ff-app p {margin:0}
.ff-header {display:flex;flex-wrap:wrap;align-items:center;gap:10px;padding:10px 14px;border-bottom:1px solid var(--line);min-height:54px}
.ff-header strong {font-size:15px;letter-spacing:-.02em}
.ff-header .ff-grow {flex:1}
.ff-pill {display:inline-flex;align-items:center;gap:6px;border:1px solid var(--line);border-radius:999px;padding:2px 10px;color:var(--sub);font-size:12px}
.ff-pill.ok {color:var(--mint)}
.ff-pill.bad {color:var(--rose)}
.ff-button {border:1px solid var(--line);background:var(--sheet);border-radius:7px;display:inline-flex;align-items:center;justify-content:center;gap:6px;padding:6px 11px;font-weight:550;min-height:34px}
.ff-button:not(:disabled):hover {background:var(--soft)}
.ff-button.primary {background:var(--accent);color:var(--accent-ink);border-color:transparent}
.ff-button.small {min-height:28px;padding:3px 9px;font-weight:500}
.ff-app .ff-field {display:grid;grid-template-columns:minmax(0,1fr);gap:4px;margin-top:10px}
.ff-field>span {color:var(--sub);font-size:12px}
.ff-app input[type=text],.ff-app input[type=number],.ff-app textarea,.ff-app select {border:1px solid var(--line);background:var(--sheet);border-radius:7px;padding:6px 9px;min-height:34px;width:100%}
.ff-app .ff-header select {width:auto;min-width:220px;max-width:360px}
.ff-app textarea {resize:vertical;min-height:64px;font-family:ui-monospace,Menlo,monospace;font-size:12px}
.ff-app textarea.ff-prose {font-family:inherit;font-size:13px}
.ff-app textarea.tall {min-height:170px}
.ff-work {display:flex;flex:1;min-height:0}
.ff-side {width:230px;flex:none;display:flex;flex-direction:column;gap:6px;padding:14px 12px;border-right:1px solid var(--line);overflow:auto}
.ff-panel {width:320px;flex:none;padding:14px;border-left:1px solid var(--line);overflow:auto}
.ff-board {position:relative;flex:1;min-width:0;background:var(--board)}
.ff-hint {color:var(--sub);font-size:12px}
.ff-palette,.ff-run {border:1px solid transparent;background:transparent;border-radius:7px;text-align:left;width:100%;padding:6px;display:flex;align-items:center;gap:8px}
.ff-palette:not(:disabled):hover,.ff-run:hover {background:var(--soft)}
.ff-run {display:grid;gap:2px;padding:8px}
.ff-run[aria-pressed=true] {background:var(--soft);border-color:var(--line)}
.ff-run b {font-weight:550;display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden}
.ff-run small {color:var(--sub)}
.ff-symbol {display:inline-flex;align-items:center;justify-content:center;flex:none;border-radius:8px;height:28px;width:28px;background:color-mix(in srgb,var(--tone) 14%,var(--sheet));color:var(--tone)}
.ff-mint {--tone:var(--mint)}.ff-violet {--tone:var(--violet)}.ff-amber {--tone:var(--amber)}.ff-blue {--tone:var(--blue)}.ff-rose {--tone:var(--rose)}
.ff-node {position:relative;width:190px;border:1px solid var(--line);border-radius:11px;background:var(--sheet);box-shadow:0 3px 10px #0002;color:var(--ink);padding:10px 12px;text-align:left}
.ff-node.selected {outline:2px solid var(--tone);outline-offset:2px}
.ff-node.faulty {border-color:var(--rose)}
.ff-node-row {display:flex;align-items:center;gap:9px}
.ff-node-row strong {display:block;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:118px}
.ff-node-row small {display:block;color:var(--sub);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;max-width:118px}
.ff-ports {display:flex;flex-wrap:wrap;gap:3px 12px;margin-top:8px;padding-top:6px;border-top:1px solid var(--line);color:var(--sub);font-size:11px}
.ff-ports span {display:inline-flex;align-items:center;gap:3px}
.ff-board .react-flow__edge-path {stroke-linejoin:round}
.ff-board .react-flow__edge.selected .react-flow__edge-path {stroke:var(--accent) !important;stroke-width:2.4px !important}
.ff-node .react-flow__handle {width:10px;height:10px;background:var(--sub);border:2px solid var(--sheet)}
.ff-join {position:absolute;top:-9px;left:-9px;height:20px;min-width:20px;border-radius:10px;background:var(--amber);color:var(--sheet);font-size:11px;font-weight:700;display:flex;align-items:center;justify-content:center;padding:0 5px}
.ff-state {display:inline-block;margin-top:8px;border-radius:999px;padding:1px 8px;font-size:11px;font-weight:600;background:color-mix(in srgb,var(--status) 18%,var(--sheet));color:var(--status)}
.ff-cancelled {--status:var(--sub)}.ff-running {--status:var(--blue)}.ff-waiting,.ff-asking {--status:var(--amber)}.ff-failed,.ff-blocked {--status:var(--rose)}.ff-done,.ff-finished {--status:var(--mint)}
.ff-node.ff-running,.ff-node.ff-waiting,.ff-node.ff-asking,.ff-node.ff-failed {border-color:var(--status)}
.ff-node.ff-idle {opacity:.5;box-shadow:none}
.ff-node.ff-running {box-shadow:0 0 0 3px color-mix(in srgb,var(--status) 30%,transparent),0 3px 10px #0002}
.ff-node.ff-asking,.ff-node.ff-waiting {box-shadow:0 0 0 3px color-mix(in srgb,var(--status) 30%,transparent),0 3px 10px #0002}
.ff-pulse {display:inline-block;width:8px;height:8px;border-radius:50%;background:currentColor;margin-right:5px;animation:ff-pulse 1.2s ease-in-out infinite}
@keyframes ff-pulse {0%,100% {opacity:1;transform:scale(1)} 50% {opacity:.35;transform:scale(.7)}}
@media (prefers-reduced-motion: reduce) {.ff-pulse {animation:none}}
.ff-round {display:inline-block;margin:8px 0 0 6px;color:var(--sub);font-size:11px}
.ff-now {border:1px solid var(--line);border-left:4px solid var(--status,var(--line));border-radius:9px;padding:8px 10px;margin-top:10px;background:color-mix(in srgb,var(--status,var(--line)) 8%,var(--sheet))}
.ff-app .ff-now h3 {margin:0 0 4px}
.ff-now p {display:flex;align-items:center;gap:6px;flex-wrap:wrap}
.ff-now .ff-pulse {color:var(--blue);margin-right:0}
.ff-step.ff-live {border-color:var(--status);border-left-width:4px}
.ff-ask {position:absolute;top:-9px;right:-9px;height:20px;min-width:20px;border-radius:10px;background:var(--amber);color:var(--sheet);font-size:12px;font-weight:700;display:flex;align-items:center;justify-content:center}
.ff-step .ff-question {margin-top:6px;padding:7px 9px;border-radius:7px;background:color-mix(in srgb,var(--amber) 14%,var(--sheet));white-space:pre-wrap;overflow-wrap:anywhere;max-height:220px;overflow:auto}
.ff-report ul {margin:0;padding-left:18px}
.ff-report p,.ff-report li {overflow-wrap:anywhere}
.ff-errors {margin:0;padding:8px 14px 8px 30px;border-bottom:1px solid var(--line);color:var(--rose);max-height:120px;overflow:auto}
.ff-banner {display:flex;flex-wrap:wrap;align-items:center;gap:10px;padding:8px 14px;border-bottom:1px solid var(--line);background:color-mix(in srgb,var(--amber) 14%,var(--sheet))}
.ff-list {display:grid;gap:6px;margin-top:6px}
.ff-list-row {display:flex;gap:6px;align-items:center}
.ff-list-row input {flex:1;min-width:0}
.ff-list-row button {flex:none}
.ff-step {border:1px solid var(--line);border-radius:9px;padding:9px;margin-top:8px}
.ff-step header {display:flex;align-items:center;gap:8px;justify-content:space-between}
.ff-step .ff-reason {color:var(--rose);margin-top:6px;overflow-wrap:anywhere}
.ff-step .ff-actions {display:flex;flex-wrap:wrap;gap:6px;margin-top:8px}
.ff-empty {position:absolute;inset:0;display:flex;align-items:center;justify-content:center;color:var(--sub);padding:30px;text-align:center}
.ff-app .ff-check {display:flex;align-items:center;gap:8px;margin-top:10px}
.ff-panel-actions {display:flex;flex-wrap:wrap;gap:6px;margin-top:12px}
.ff-crumb {display:inline-flex;align-items:center;gap:4px}
.ff-app .ff-peek {position:absolute;top:7px;right:7px;width:24px;height:24px;border-radius:7px;border:1px solid var(--line);background:var(--sheet);color:var(--violet);display:flex;align-items:center;justify-content:center;padding:0}
.ff-app .ff-peek:hover {background:var(--soft)}
.ff-backdrop {position:absolute;inset:0;z-index:9;background:color-mix(in srgb,var(--board) 60%,transparent);backdrop-filter:blur(1px)}
.ff-overlay {position:absolute;inset:18px;z-index:10;display:flex;flex-direction:column;background:var(--sheet);border:1px solid var(--line);border-radius:14px;box-shadow:0 14px 44px #0005;overflow:hidden}
.ff-overlay-head {display:flex;align-items:center;gap:4px;padding:8px 10px;border-bottom:1px solid var(--line)}
.ff-overlay-board {position:relative;flex:1;min-height:0;background:var(--board)}
.ff-node.ff-stack {box-shadow:5px 5px 0 -1px var(--sheet),5px 5px 0 0 var(--line),0 3px 10px #0002}
`;