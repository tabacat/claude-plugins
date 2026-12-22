import type { Panel } from "../../lib/panel.svelte.ts";
import { currentSteps } from "./model/live.ts";
import { boardOf } from "./state.svelte.ts";

/** The tab "Tasks" when there is a state with at least one project. */
export { default as Board } from "./Board.svelte";
export { default as BoardWindows } from "./BoardWindows.svelte";
export { default as CurrentSteps } from "./CurrentSteps.svelte";
/** The rows of the left column when there is a state. */
export { default as ProjectList } from "./ProjectList.svelte";

/** How many cards "Current steps" has and how many of them wait for the user: the frame shows it in three places. */
export function stepCounts({ store, ui }: Panel): { total: number; waiting: number } {
  const steps = currentSteps(store.state, ui);
  return { total: steps.length, waiting: steps.filter((one) => one.group === "wait").length };
}

/** What the indicators mean. */
export function openLegend(panel: Panel): void {
  boardOf(panel).dialog = { kind: "legend" };
}

export function openAddProject(panel: Panel): void {
  boardOf(panel).dialog = { kind: "add-project" };
}

/** Shows a task on the board: the tab, the project and the row. */
export function goToTask(panel: Panel, project: string, task: string): void {
  void boardOf(panel).goTo(project, task);
}
