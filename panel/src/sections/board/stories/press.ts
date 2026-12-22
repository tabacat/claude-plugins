// What a story presses to open a window that stands at a button.
import { tick } from "svelte";

export async function press(selector: string): Promise<void> {
  await tick();
  document.querySelector<HTMLElement>(selector)?.click();
}

/** A button in the row of a task. */
export const inRow = (task: string, selector: string): string => `[data-row$="|${task}"] ${selector}`;
