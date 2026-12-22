import { T } from "../../lib/lang.svelte.ts";
import type { Panel } from "../../lib/panel.svelte.ts";
import { notPorted } from "../not-ported.ts";

export { default as ProjectSettingsWindow } from "./ProjectSettingsWindow.svelte";

/** `project` is the key of a project; null is the defaults for all projects. */
export function openProjectSettings(_panel: Panel, _project: string | null): void {
  notPorted(T("Настройки проекта", "Project settings"));
}
