// Diagnostic log of the panel consoles: events are queued and sent in batches to the service, which appends them to
// panel-console.log. A failed send is dropped without a trace in the page: no message, no reload, no retry storm.
// The send is a plain fetch with the token header on purpose (the shared request helper reacts to a 403 by reloading).
import { CON_WIN, SERVER, TOKEN } from "./core.js";

const FLUSH_MS = 2000, MAX_QUEUE = 200;
let queue = [], timer = 0, hooked = false;

// keepalive only on pagehide: browsers cap a keepalive body at 64 KiB, and a capped batch would be dropped
function flush(keepalive) {
  clearTimeout(timer);
  timer = 0;
  if (!queue.length) return;
  const lines = queue;
  queue = [];
  try {
    fetch("/api/panel-log", { method: "POST", keepalive: keepalive === true, headers: { "X-Aiflow-Token": TOKEN, "Content-Type": "application/json" },
      body: JSON.stringify({ lines }) }).catch(() => {});
  } catch (e) { /* the log is optional */ }
}
// ev — event name; c — the console tab (its key, task, session, terminal and view are added); extra — event fields
export function conLog(ev, c, extra) {
  if (SERVER) return;
  try {
    const line = { ev, win: CON_WIN || "panel" };
    if (c) Object.assign(line, { tab: c.key, project: c.project, task: c.task, sid: c.sid, kind: c.kind, view: c.view, state: c.state, conn: c.conn, terminal: c.terminal });
    if (extra) Object.assign(line, extra);
    if (queue.length >= MAX_QUEUE) queue.shift();
    queue.push(line);
    if (!hooked) { hooked = true; window.addEventListener("pagehide", () => flush(true)); }
    if (!timer) timer = setTimeout(() => flush(false), FLUSH_MS);
  } catch (e) { /* the log never breaks the console */ }
}
