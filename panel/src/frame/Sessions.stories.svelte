<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import type { DockNode, Stack } from "../kit/dock.ts";
  import FrameStage from "./FrameStage.svelte";

  /** Sessions as panels of the dock. Drag a tab out of "Sessions"; a right click on a title shows where each item of the menu puts it. */
  const { Story } = defineMeta({ title: "Frame/Dock with sessions", component: FrameStage, parameters: { layout: "fullscreen" } });

  const stack = (...panels: string[]): Stack => ({ kind: "stack", panels, active: panels[0]! });
  const split = (dir: "row" | "column", ...items: DockNode[]): DockNode => ({ kind: "split", dir, items });
  const session = (task: string) => `console:t|shop-api|${task}`;
  const terminals = ["cache-cart-totals", "search-suggest", "csv-export", "dark-mode"];
  const [cart, search, csv, dark] = terminals.map(session) as [string, string, string, string];
  const inTabs = split("row", stack("projects"), stack("tabs"), stack("steps", "board"));
  const sideBySide = split("row", stack("projects"), split("row", stack(cart), stack(search)), stack("steps", "board", "tabs"));
</script>

<Story name="All in Sessions" args={{ fixture: "console", terminals, layout: inTabs }} />
<Story name="A session under Sessions" args={{ fixture: "console", terminals, layout: split("row", stack("projects"), split("column", stack("tabs"), stack(csv)), stack("steps", "board")) }} />
<Story name="Two sessions side by side" args={{ fixture: "console", terminals, layout: sideBySide }} />
<Story name="A session next to the steps" args={{ fixture: "console", terminals, layout: split("row", stack("projects"), stack("tabs"), split("column", stack("steps", cart), stack("board"))) }} />
<Story name="All in their own panels" args={{ fixture: "console", terminals, layout: split("row", stack("projects"), split("column", stack("tabs"), stack(cart, search, csv, dark)), stack("steps", "board")) }} />
<Story name="Collapsed" args={{ fixture: "console", terminals, layout: split("row", stack("projects"), stack("tabs"), { ...stack("steps", "board", cart), collapsed: true }) }} />
<Story name="Chats" args={{ fixture: "console", layout: inTabs }} />
<Story name="No sessions" args={{ fixture: "console", terminals: [], layout: inTabs }} />
<Story name="Places while loading" args={{ fixture: "console", terminals, layout: sideBySide, answers: "never" }} />
<Story name="Connection lost" args={{ fixture: "console", terminals, layout: sideBySide, answers: "once" }} />
