// Only on the local panel: the server has no consoles. The frame does not mount this section there, and the functions do nothing.
import type { Panel } from "../../lib/panel.svelte.ts";
import { getConsoles } from "./consoles.svelte.ts";
import { HOME, itemOf, sessionItems, tabKey } from "./session.ts";

export { default as ConsoleBody } from "./ConsoleBody.svelte";
export { default as ConsoleRail } from "./ConsoleRail.svelte";
export { default as ConsoleTabs } from "./ConsoleTabs.svelte";
/** The whole page of /terminal/<id>. */
export { default as ConsoleWindow } from "./ConsoleWindow.svelte";
export { default as ConsoleWindows } from "./ConsoleWindows.svelte";
/** For the preview: it follows the tab on screen. */
export { getConsoles, type Consoles } from "./consoles.svelte.ts";
export type { Tab } from "./tab.svelte.ts";

// Each of these makes the console visible: also from "Current steps", from the collapsed column and in a narrow window.
// Only the user calls them (a tab that comes back does not go this way), so the desktop app counts them as openings.

/** Shows a session of a task: `session` is the `key` of an item of `session_steps`; without it, the current one. */
export function openSession(panel: Panel, project: string, task: string, session?: string): void {
  if (panel.server) return;
  panel.desktop?.projectOpened?.(project);
  getConsoles(panel).openTask(project, task, session);
}

/** Shows the chat of the coordinator of a project. */
export function openProjectChat(panel: Panel, project: string): void {
  if (panel.server) return;
  panel.desktop?.projectOpened?.(project);
  void getConsoles(panel).open("open_orchestrator", project, null);
}

/** Shows the chat of the shared coordinator. */
export function openCoordinator(panel: Panel): void {
  if (!panel.server) void getConsoles(panel).open("open_orchestrator", HOME, null);
}

/** The `key` of the session that the tab of the task shows, or "". Reactive. */
export function openedSession(panel: Panel, project: string, task: string): string {
  const tab = panel.server ? undefined : getConsoles(panel).get(tabKey(project, task));
  return tab ? (itemOf(sessionItems(tab.taskData), tab.kind, tab.sid)?.key ?? "") : "";
}
