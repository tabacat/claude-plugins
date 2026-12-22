import type { Panel } from "../../lib/panel.svelte.ts";
import { opened } from "./config.svelte.ts";

export { default as ProjectSettingsWindow } from "./ProjectSettingsWindow.svelte";

/** `project` is the key of a project; null is the defaults for all projects. */
export function openProjectSettings(panel: Panel, project: string | null): void {
  opened(panel).window = { project };
}
