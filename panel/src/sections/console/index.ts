// Only on the local panel: the frame does not mount this section on the server.
import { T } from "../../lib/lang.svelte.ts";
import type { Panel } from "../../lib/panel.svelte.ts";
import { notPorted } from "../not-ported.ts";

export { default as ConsoleBody } from "./ConsoleBody.svelte";
export { default as ConsoleRail } from "./ConsoleRail.svelte";
export { default as ConsoleTabs } from "./ConsoleTabs.svelte";
/** The whole page of /terminal/<id>. */
export { default as ConsoleWindow } from "./ConsoleWindow.svelte";
export { default as ConsoleWindows } from "./ConsoleWindows.svelte";

/** Shows a session of a task in the right column: the one with this `key` of its `session_steps`, else the current one. */
export function openSession(_panel: Panel, _project: string, _task: string, _session?: string): void {
  notPorted(T("Консоль сессии", "Session console"));
}

/** Shows the chat that gives tasks to a project in the right column. */
export function openProjectChat(_panel: Panel, _project: string): void {
  notPorted(T("Чат проекта", "Project chat"));
}

/** The `key` of the session of a task that is open in a console, or "". Reactive: the board marks this session. */
export function openedSession(_panel: Panel, _project: string, _task: string): string {
  return "";
}

/** Shows the chat of the coordinator in the right column. */
export function openCoordinator(_panel: Panel): void {
  notPorted(T("Чат координатора", "Coordinator chat"));
}
