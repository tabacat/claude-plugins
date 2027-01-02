<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import type { DockNode, Stack } from "../kit/dock.ts";
  import FrameStage from "./FrameStage.svelte";

  /** Where the user can dock the panels: the real page, in a window from 1440 px. */
  const { Story } = defineMeta({ title: "Frame/Dock", component: FrameStage, parameters: { layout: "fullscreen" }, args: { fixture: "board" } });

  const stack = (...panels: string[]): Stack => ({ kind: "stack", panels, active: panels[0]! });
  const split = (dir: "row" | "column", ...items: DockNode[]): DockNode => ({ kind: "split", dir, items });
  const start = split("row", stack("projects"), stack("tabs"), stack("steps", "board"));
</script>

<Story name="Default" args={{ fixture: "console", tasksOpen: true }} />
<Story name="Sessions and tasks in centre" args={{ layout: split("row", stack("projects"), stack("tabs", "board"), stack("steps")) }} />
<Story name="Tasks in centre, sessions on right" args={{ layout: split("row", stack("projects"), stack("board"), stack("steps", "tabs")) }} />
<Story name="Sessions under the steps" args={{ layout: split("row", stack("projects"), stack("board"), split("column", stack("steps"), stack("tabs"))) }} />
<Story name="Steps under the projects" args={{ layout: split("row", split("column", stack("projects"), stack("steps")), stack("tabs"), stack("board")) }} />
<Story name="Steps next to the board" args={{ layout: split("row", stack("projects"), stack("tabs"), stack("steps"), stack("board")) }} />
<Story name="Steps below the sessions" args={{ layout: split("row", stack("projects"), split("column", stack("tabs"), stack("steps")), stack("board")) }} />
<Story name="All in one place" args={{ layout: split("row", stack("tabs", "steps", "board", "projects")) }} />
<Story name="Collapsed" args={{ layout: split("row", { ...stack("projects"), collapsed: true }, stack("tabs"), { ...stack("steps", "board"), collapsed: true }) }} />
<Story name="Sessions maximized" args={{ layout: start, wide: true }} />
<Story name="Preview with the sessions" args={{ layout: start, preview: { project: "mobile-app", task: "push-settings" } }} />
<Story name="No projects" args={{ fixture: "noprojects" }} />
<Story name="Loading" args={{ answers: "never" }} />
<Story name="No connection" args={{ answers: "nothing" }} />
