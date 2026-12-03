// Styles stay inside the project canvas and follow the host's public theme.
export const styles = `
.fx-app {--field-height:36px;--field-gap:6px;--form-gap:12px;position:absolute;inset:0;display:flex;flex-direction:column;container-type:inline-size;color:var(--ink);background:var(--sheet);font-size:13px;line-height:1.45}
.fx-dark {--sheet:#20272b;--board:#182125;--line:#354247;--ink:#eef3f1;--sub:#afbfbb;--accent:#94dfc8;--accent-ink:#102c23;--soft:#2c383b;--shadow:0 6px 20px #0003;--mint:#8edbc3;--violet:#c4b0f3;--amber:#f0c482;--blue:#93c4ef;--rose:#e7a5bc;color-scheme:dark}
.fx-light {--sheet:#fff;--board:#f3f6f5;--line:#d5dfdb;--ink:#1c302c;--sub:#526a63;--accent:#17654d;--accent-ink:white;--soft:#edf3ef;--shadow:0 5px 16px #32453814;--mint:#23735b;--violet:#70499e;--amber:#98651b;--blue:#316897;--rose:#a14d68;color-scheme:light}
.fx-app * {box-sizing:border-box}
.fx-app button,.fx-app input,.fx-app textarea,.fx-app select {font:inherit}
.fx-app button {cursor:pointer;color:inherit}
.fx-app button:disabled {opacity:.5;cursor:default}
.fx-app :focus-visible {outline:2px solid var(--accent);outline-offset:2px}
.fx-header {background:var(--sheet);display:flex;align-items:center;gap:25px;padding:12px 18px;border-bottom:1px solid var(--line);z-index:3;min-height:56px}
.fx-brand {display:flex;align-items:center;gap:9px;font-size:17px;font-weight:650;letter-spacing:-.03em}
.fx-brand>span,.fx-symbol {display:inline-flex;align-items:center;justify-content:center;flex:none;border-radius:8px}
.fx-brand>span {height:32px;width:32px;background:var(--accent);color:var(--accent-ink)}
.fx-header nav {display:flex;background:var(--board);border:1px solid var(--line);padding:3px;border-radius:8px}
.fx-header nav button,.fx-tool {background:transparent;border:0;border-radius:5px;display:inline-flex;align-items:center;justify-content:center;gap:6px;padding:5px 10px;color:var(--sub)}
.fx-header nav [aria-pressed=true] {background:var(--soft);box-shadow:0 1px 3px #0002;color:var(--ink);font-weight:600}
.fx-actions {margin-left:auto;display:flex;flex-wrap:wrap;justify-content:flex-end;align-items:center;gap:8px;max-width:100%}
.fx-button,.fx-inspector button:not(.fx-tool) {border:1px solid var(--line);background:var(--sheet);border-radius:7px;display:inline-flex;align-items:center;justify-content:center;gap:7px;padding:7px 11px;font-weight:550;min-height:var(--field-height)}
.fx-button.primary,.fx-inspector button.primary {background:var(--accent);color:var(--accent-ink);border-color:transparent}
.fx-button:not(:disabled):hover,.fx-palette:hover,.fx-tool:hover,.fx-run-item:hover,.fx-inspector button:not(:disabled):hover {background:var(--soft)}
.fx-button.primary:hover,.fx-inspector button.primary:hover {background:var(--accent);filter:brightness(.94)}
.fx-work {display:flex;flex:1;min-height:0;position:relative}
.fx-sidebar {width:200px;flex:none;display:flex;flex-direction:column;gap:8px;padding:20px 12px 12px;background:var(--sheet);border-right:1px solid var(--line);overflow:auto;z-index:2}
.fx-app :is(.fx-sidebar,.fx-inspector) :is(h2,h3,p) {margin:0}
.fx-app :is(.fx-sidebar,.fx-inspector) h2 {font-size:15px;font-weight:650;letter-spacing:-.015em}
.fx-sidebar h2,.fx-sidebar .fx-hint,.fx-sidebar h3 {padding-inline:6px}
.fx-app .fx-hint {color:var(--sub);font-size:12px}
.fx-sidebar section {display:grid;gap:3px}
.fx-sidebar h3 {font-size:11px;font-weight:650;color:var(--sub);letter-spacing:.03em;margin:15px 0 5px}
.fx-palette,.fx-run-item {border:1px solid transparent;background:transparent;border-radius:7px;text-align:left;width:100%;padding:6px;display:flex;align-items:center;gap:8px}
.fx-palette[draggable=true] {cursor:grab}
.fx-palette>svg:last-child {margin-left:auto;color:var(--sub);opacity:.5}
.fx-symbol {height:28px;width:28px;background:color-mix(in srgb,var(--tone) 13%,var(--sheet));color:var(--tone)}
.fx-mint {--tone:var(--mint)}.fx-violet {--tone:var(--violet)}.fx-amber {--tone:var(--amber)}.fx-blue {--tone:var(--blue)}.fx-rose {--tone:var(--rose)}
.fx-bottom {margin-top:auto;border-top:1px solid var(--line);padding-top:10px}
.fx-bottom button {background:transparent;border:0}
.fx-run-item {display:grid;padding:9px;gap:4px}
.fx-run-item b {display:-webkit-box;-webkit-line-clamp:2;-webkit-box-orient:vertical;overflow:hidden;font-weight:550}
.fx-run-item small {color:var(--sub);overflow-wrap:anywhere}
.fx-run-item[aria-pressed=true] {background:var(--soft);border-color:var(--line)}
.fx-board {position:relative;min-width:0;flex:1;background:var(--board);overflow:hidden}
.fx-board-tools,.fx-mobiletools {display:flex;gap:2px;padding:3px;border:1px solid var(--line);background:var(--sheet);border-radius:8px;box-shadow:var(--shadow);position:absolute;top:12px;right:12px;z-index:1}
.fx-tool {width:30px;height:29px;padding:0}
.fx-mobiletools {display:none;right:auto;left:10px;z-index:3}
.fx-node {position:relative;width:182px;border:1px solid var(--line);border-radius:11px;background:var(--sheet);box-shadow:0 3px 10px #0002;color:var(--ink);padding:12px;text-align:left}
.fx-node.selected,.fx-node.current {outline:2px solid var(--tone);outline-offset:2px}
.fx-node .fx-question {position:absolute;top:-11px;right:-9px;z-index:2;display:grid;place-items:center;
  width:24px;height:24px;padding:0;border:1.5px solid var(--amber);border-radius:50%;
  color:var(--amber);background:var(--sheet);box-shadow:0 0 0 2px var(--sheet);font-size:15px;font-weight:700;line-height:1}
.fx-node .fx-question:hover,.fx-node .fx-question[aria-expanded=true] {background:var(--soft)}
.fx-node .fx-question small {position:absolute;top:-7px;left:16px;margin:0;padding:1px 4px;min-width:15px;
  border-radius:10px;background:var(--ink);color:var(--sheet);font-size:10px;font-weight:600;line-height:13px}
.fx-step-question {display:grid;gap:6px;min-width:0}
.fx-step-question+.fx-step-question {border-top:1px solid var(--line);padding-top:12px}
.fx-step-question small {color:var(--sub)}
.fx-step-question p {white-space:pre-wrap}
.fx-node-row {display:flex;align-items:center;gap:9px}
.fx-node-row>div {min-width:0}.fx-node strong,.fx-node small {display:block;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.fx-node strong {font-size:13px;font-weight:650}.fx-node small {font-size:10px;color:var(--sub);margin-top:2px}
.fx-ports {display:flex;gap:9px;margin:9px -12px -12px;padding:6px 10px;border-top:1px solid var(--line);color:var(--sub);font-size:10px}
.fx-ports span {display:flex;align-items:center;gap:3px}
.fx-node .react-flow__handle {background:var(--sheet);border:2px solid var(--tone);height:8px;width:8px}
.fx-inspector {position:absolute;top:54px;right:12px;max-height:calc(100% - 68px);width:min(326px,calc(100% - 24px));padding:16px;display:flex;flex-direction:column;gap:var(--form-gap);z-index:2;background:var(--sheet);border:1px solid var(--line);border-radius:12px;box-shadow:var(--shadow);overflow-y:scroll;overflow-wrap:anywhere}
.fx-inspector.fx-report {width:min(560px,calc(100% - 24px))}
.fx-report-section {display:grid;gap:4px}
.fx-report-section p,.fx-report-section li {white-space:pre-wrap}
.fx-inspect-head {display:flex;justify-content:space-between;align-items:center;gap:10px}
.fx-inspector>*, .fx-sidebar>* {flex-shrink:0;min-width:0}
.fx-app :is(.fx-inspector,.fx-sidebar) label {
  display:grid;grid-template-columns:minmax(0,1fr);gap:var(--field-gap);min-width:0;
  font-size:12px;font-weight:600;line-height:1.4
}
.fx-app :is(.fx-inspector,.fx-sidebar) :is(input:not(:where([type=checkbox],[type=radio])),select,textarea) {
  box-sizing:border-box;display:block;width:100%;min-width:0;max-width:100%;margin:0;
  border:1px solid var(--line);border-radius:7px;box-shadow:none;background-color:var(--board);color:var(--ink);
  padding:0 10px;font-family:inherit;font-size:13px;font-weight:400;line-height:18px
}
.fx-app :is(.fx-inspector,.fx-sidebar) :is(input:not(:where([type=checkbox],[type=radio])),select) {height:var(--field-height);min-height:var(--field-height)}
/* WebKit's native menu ignores vertical padding. Keep the native picker and draw its closed face. */
.fx-app :is(.fx-inspector,.fx-sidebar) select {
  -webkit-appearance:none;appearance:none;padding-right:32px;text-overflow:ellipsis;
  background-image:linear-gradient(45deg,transparent 50%,var(--sub) 50%),linear-gradient(135deg,var(--sub) 50%,transparent 50%);
  background-position:calc(100% - 15px) center,calc(100% - 10px) center;
  background-size:5px 5px;background-repeat:no-repeat
}
.fx-app :is(.fx-inspector,.fx-sidebar) textarea {padding:8px 10px;resize:vertical;min-height:70px}
.fx-app :is(.fx-inspector,.fx-sidebar) :is(input,textarea)::placeholder {color:var(--sub);opacity:1;font-weight:400}
.fx-app :is(.fx-inspector,.fx-sidebar) :is(select,input,textarea):disabled {color:var(--sub);opacity:.7;cursor:default}
.fx-app :is(.fx-inspector,.fx-sidebar) :is(select,input,textarea):focus-visible {border-color:var(--accent);outline:2px solid var(--accent);outline-offset:1px}
@media (forced-colors:active) {.fx-app :is(.fx-inspector,.fx-sidebar) select {appearance:auto;background-image:none;padding-right:10px}}
.fx-inspector summary {cursor:pointer;padding:5px 0}.fx-inspector details details {padding-inline-start:10px}
.fx-inspector ul {padding-inline-start:18px;margin:0}.fx-inspector li+li {margin-top:5px}
.fx-inspector [role=alert] {padding:8px 10px;border-left:3px solid var(--amber);background:var(--soft);border-radius:4px}
.fx-welcome button {pointer-events:auto;margin-top:8px}
.fx-archive-item {display:grid;gap:8px}
.fx-empty {pointer-events:none;position:absolute;inset:0;display:flex;align-items:center;justify-content:center;flex-direction:column;gap:6px;color:var(--sub)}
.fx-palette {padding-inline:4px;gap:6px;white-space:nowrap;font-size:12px}
.fx-palette>span:nth-child(2) {flex:1}
.fx-palette>.fx-symbol {width:25px;height:25px}
.fx-inspector .fx-preset-fields {display:grid;gap:12px;border:0;margin:0;padding:0;min-width:0}
.fx-briefing p {white-space:pre-wrap;margin:4px 0 8px}
.fx-proposals,.fx-proposals article {display:grid;gap:12px}
.fx-proposal-actions {display:flex;flex-wrap:wrap;gap:8px}
.fx-proposals article+article {border-top:1px solid var(--line);padding-top:14px}
.fx-inspector pre {white-space:pre-wrap;overflow-wrap:anywhere;background:var(--board);padding:8px;margin:4px 0;font:inherit}
.fx-inspector :is(form,div).fx-form {display:grid;grid-template-columns:minmax(0,1fr);gap:var(--form-gap)}
.fx-state {align-self:flex-start;border-radius:20px;background:var(--soft);color:var(--ink);font-size:11px;font-weight:650;display:inline-flex;align-items:center;gap:6px;padding:4px 9px}
.fx-state>span,.fx-dot {display:inline-block;width:7px;height:7px;background:var(--accent);border-radius:100%}
.fx-meta {display:flex;flex-wrap:wrap;gap:6px 12px;color:var(--sub);font-size:12px}
.fx-plan,.fx-history {border-top:1px solid var(--line);padding-top:8px}
.fx-inspector .fx-plan>summary,.fx-history>h3 {font-weight:650;font-size:13px}
.fx-plan>p {padding:8px 0}
.fx-history h3 {margin-bottom:8px}
.fx-event {border-top:1px solid var(--line)}
.fx-event>summary {display:flex;align-items:center;gap:7px;font-size:12px;min-height:31px}
.fx-event>summary small {margin-left:auto;color:var(--sub)}
.fx-event .fx-dot {background:var(--tone);height:6px;width:6px}
.fx-event>div {white-space:pre-line;font-size:12px;color:var(--sub);padding:4px 0}
.fx-inspector .fx-event button {font-size:11px;padding:3px 6px;min-height:24px;margin:6px 0}
.fx-profiles summary {cursor:pointer;font-weight:600;padding:7px 4px}
.fx-profiles .fx-hint {margin-bottom:6px}
.fx-profile-chip {cursor:grab;display:flex;align-items:center;gap:6px;padding:5px 6px;overflow-wrap:anywhere;border-radius:5px}
.fx-profile-chip:hover {background:var(--soft)}
.fx-pool-edit {display:grid;gap:12px}
.fx-member {border:1px solid var(--line);border-radius:8px;padding:7px;display:grid;gap:4px}
.fx-member-head {display:flex;align-items:center;justify-content:space-between}
.fx-member-head button {max-width:85%;overflow-wrap:anywhere}
.fx-app .fx-inspector label.fx-inline-check {display:flex;align-items:center;gap:8px;min-height:var(--field-height)}
.fx-inline-check input[type=checkbox] {width:16px;height:16px;flex:none;margin:0;accent-color:var(--accent)}
@container (max-width:760px){.fx-header{gap:10px;padding:9px}.fx-sidebar{width:158px;padding-inline:8px}.fx-header nav button{padding:5px 7px}}
@container (max-width:620px){.fx-sidebar{display:none}.show-palette .fx-sidebar{display:flex;position:absolute;inset:49px auto 10px 10px;width:180px;border:1px solid var(--line);border-radius:8px;box-shadow:var(--shadow)}.fx-mobiletools{display:flex}.fx-header{flex-wrap:wrap}.fx-actions:empty{display:none}.fx-actions{gap:4px}.fx-header nav button svg{display:none}.fx-button{padding:6px 8px}.fx-brand{font-size:15px}.fx-header nav{margin-left:auto}}
`;
