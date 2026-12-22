import { T } from "../../lib/lang.svelte.ts";
import type { Panel } from "../../lib/panel.svelte.ts";
import { isEnded } from "../../lib/tasks.ts";
import { notPorted } from "../not-ported.ts";

/** The tab "Tasks" when there is a state with at least one project. */
export { default as Board } from "./Board.svelte";
export { default as BoardWindows } from "./BoardWindows.svelte";
export { default as CurrentSteps } from "./CurrentSteps.svelte";
/** The rows of the left column when there is a state. */
export { default as ProjectList } from "./ProjectList.svelte";

/** How many cards "Current steps" has and how many of them wait for the user: the frame shows it in three places. */
export function stepCounts({ store, ui }: Panel): { total: number; waiting: number } {
  const state = store.state;
  const group = ui.scoped ? state?.project_groups?.find((one) => one.id === ui.group) : undefined;
  const live = (state?.projects ?? [])
    .filter((project) => !project.error && (!ui.scoped || !ui.project || project.key === ui.project) && (!group || group.keys.includes(project.key)))
    .flatMap((project) => (project.tasks ?? []).filter((task) => !isEnded(task)));
  return { total: live.length, waiting: live.filter((task) => task.needs).length };
}

/** What the indicators mean. */
export function openLegend(_panel: Panel): void {
  notPorted(T("Легенда", "Legend"));
}

export function openAddProject(_panel: Panel): void {
  notPorted(T("Добавить проект", "Add project"));
}

/** Shows a task on the board: the tab, the project and the row. */
export function goToTask(_panel: Panel, _project: string, _task: string): void {
  notPorted(T("Переход к задаче", "Going to a task"));
}
