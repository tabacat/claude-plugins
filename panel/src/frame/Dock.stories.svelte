<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import type { Centre, DockNode, Stack } from "../kit/dock.ts";
  import FrameStage from "./FrameStage.svelte";

  /** Where the user can dock the panels: the real page, in a window from 1440 px. */
  const { Story } = defineMeta({ title: "Frame/Dock", component: FrameStage, parameters: { layout: "fullscreen" }, args: { fixture: "board" } });

  const board: Centre = { kind: "centre" };
  const stack = (...panels: string[]): Stack => ({ kind: "stack", panels, active: panels[0]! });
  const split = (dir: "row" | "column", ...items: DockNode[]): DockNode => ({ kind: "split", dir, items });
  const start = split("row", stack("projects"), board, stack("steps", "tabs"));
</script>

<Story name="Default" />
<Story name="Tabs under the steps" args={{ layout: split("row", stack("projects"), board, split("column", stack("steps"), stack("tabs"))) }} />
<Story name="Steps under the projects" args={{ layout: split("row", split("column", stack("projects"), stack("steps")), board, stack("tabs")) }} />
<Story name="Steps next to the tabs" args={{ layout: split("row", stack("projects"), board, stack("steps"), stack("tabs")) }} />
<Story name="Steps below the board" args={{ layout: split("row", stack("projects"), split("column", board, stack("steps")), stack("tabs")) }} />
<Story name="All in one place" args={{ layout: split("row", stack("tabs", "steps", "projects"), board) }} />
<Story name="Collapsed" args={{ layout: split("row", { ...stack("projects"), collapsed: true }, board, { ...stack("steps", "tabs"), collapsed: true }) }} />
<Story name="Tabs in the place of the board" args={{ layout: start, wide: true }} />
<Story name="Preview with the tabs on the left" args={{ layout: split("row", stack("tabs", "projects"), board, stack("steps")), preview: { project: "mobile-app", task: "push-settings" } }} />
<Story name="No projects" args={{ fixture: "noprojects" }} />
<Story name="Loading" args={{ answers: "never" }} />
<Story name="No connection" args={{ answers: "nothing" }} />
