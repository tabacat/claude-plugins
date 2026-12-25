<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import type { Centre, DockNode, Stack } from "../kit/dock.ts";
  import SessionsStage from "./SessionsStage.svelte";

  /** Sessions as panels of the dock. Drag a tab out of "Tabs"; a right click on a title shows where each item of the menu puts it. */
  const { Story } = defineMeta({ title: "Frame/Dock with sessions", component: SessionsStage, parameters: { layout: "fullscreen" } });

  const board: Centre = { kind: "centre" };
  const stack = (...panels: string[]): Stack => ({ kind: "stack", panels, active: panels.at(-1)! });
  const split = (dir: "row" | "column", ...items: DockNode[]): DockNode => ({ kind: "split", dir, items });
  const session = (task: string) => `console:t|shop-api|${task}`;
  const [cart, search, csv, dark] = ["cache-cart-totals", "search-suggest", "csv-export", "dark-mode"].map(session) as [string, string, string, string];
</script>

<Story name="All in Tabs" args={{ terminals: true, layout: split("row", stack("projects"), board, stack("steps", "tabs")) }} />
<Story name="A session under Tabs" args={{ terminals: true, layout: split("row", stack("projects"), board, split("column", stack("steps", "tabs"), stack(csv))) }} />
<Story name="Two sessions side by side" args={{ terminals: true, layout: split("row", stack("projects"), split("column", board, split("row", stack(cart), stack(search))), stack("steps", "tabs")) }} />
<Story name="A session next to the steps" args={{ terminals: true, layout: split("row", stack("projects"), board, split("column", stack("steps", cart), stack("tabs"))) }} />
<Story name="All in their own panels" args={{ terminals: true, layout: split("row", stack("projects"), board, split("column", stack("tabs"), stack(cart, search, csv, dark))) }} />
<Story name="Collapsed" args={{ terminals: true, layout: split("row", stack("projects"), board, { ...stack("steps", "tabs", cart), collapsed: true }) }} />
<Story name="Chats" args={{ layout: split("row", stack("projects"), board, stack("steps", "tabs")) }} />
