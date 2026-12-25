// Only on the local panel: the server has no consoles. The frame does not mount this section there, and the functions do nothing.
import type { DockPanel } from "../../kit/Dock.svelte";
import type { MenuItem } from "../../kit/MenuList.svelte";
import { T } from "../../lib/lang.svelte.ts";
import type { Panel } from "../../lib/panel.svelte.ts";
import { type SessionPanelId, sessionPanelId } from "../../lib/ui.svelte.ts";
import { getConsoles } from "./consoles.svelte.ts";
import { tabInfo, tabName, tabStep } from "./info.ts";
import { HOME, itemOf, sessionItems, tabKey } from "./session.ts";
import type { Tab } from "./tab.svelte.ts";

/** What "Tabs" says without a session in it. */
export { default as ConsoleEmpty } from "./ConsoleEmpty.svelte";
/** One session: its header and its terminal or chat. */
export { default as ConsolePanel } from "./ConsolePanel.svelte";
export { default as ConsoleRail } from "./ConsoleRail.svelte";
export { default as ConsoleTabs } from "./ConsoleTabs.svelte";
/** The whole page of /terminal/<id>. */
export { default as ConsoleWindow } from "./ConsoleWindow.svelte";
export { default as ConsoleWindows } from "./ConsoleWindows.svelte";
/** For the preview, which follows the active tab, and for the dock of the frame. */
export { getConsoles, type Consoles } from "./consoles.svelte.ts";
export type { Tab } from "./tab.svelte.ts";
export { default as Dot } from "./Dot.svelte";
export { tabDot, tabInfo } from "./info.ts";

/** A session as a panel of the dock: its title and what the menu of the title has. */
export function sessionPanel(panel: Panel, tab: Tab): Pick<DockPanel, "title" | "note" | "close" | "items" | "focus"> {
  const consoles = getConsoles(panel);
  const name = tabName(tab);
  const pin: MenuItem = { label: tab.pinned ? T("Открепить", "Unpin") : T("Закрепить", "Pin"), run: () => consoles.togglePin(tab) };
  const others: MenuItem = { label: T("Закрыть остальные", "Close other tabs"), disabled: !consoles.othersOf(tab).length, run: () => consoles.closeOthers(tab) };
  return {
    title: name,
    note: tabStep(tab, tabInfo(tab)),
    close: {
      label: T(`Закрыть консоль ${name}`, `Close console ${name}`), title: T("Закрыть консоль (сессия продолжит работать)", "Close the console (the session keeps running)"),
      run: () => void consoles.close(tab),
    },
    items: consoles.hostOf(tab) === "tabs" ? [others, "separator", pin] : [pin],
    focus: () => tab.focus(),
  };
}

/** The name of a session whose place is here before its tab: after a load. */
export const placeName = (id: SessionPanelId): string => (id === sessionPanelId(tabKey(HOME, null)) ? T("Координатор", "Coordinator") : id.split("|").at(-1)!);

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
