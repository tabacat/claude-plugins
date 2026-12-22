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

/** Shows the session of a task in the right column. */
export function openSession(_panel: Panel, _project: string, _task: string): void {
  notPorted(T("Консоль сессии", "Session console"));
}

/** Shows the chat of the coordinator in the right column. */
export function openCoordinator(_panel: Panel): void {
  notPorted(T("Чат координатора", "Coordinator chat"));
}
