<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import type { Centre, DockNode, Stack } from "../kit/dock.ts";
  import FrameStage from "./FrameStage.svelte";

  /** Sessions as panels of the dock. Drag a tab out of "Tabs"; a right click on a title shows where each item of the menu puts it. */
  const { Story } = defineMeta({ title: "Frame/Dock with sessions", component: FrameStage, parameters: { layout: "fullscreen" } });

  const board: Centre = { kind: "centre" };
  const stack = (...panels: string[]): Stack => ({ kind: "stack", panels, active: panels.at(-1)! });
  const split = (dir: "row" | "column", ...items: DockNode[]): DockNode => ({ kind: "split", dir, items });
  const session = (task: string) => `console:t|shop-api|${task}`;
  const terminals = ["cache-cart-totals", "search-suggest", "csv-export", "dark-mode"];
  const [cart, search, csv, dark] = terminals.map(session) as [string, string, string, string];
  const inTabs = split("row", stack("projects"), board, stack("steps", "tabs"));
  const sideBySide = split("row", stack("projects"), split("column", board, split("row", stack(cart), stack(search))), stack("steps", "tabs"));
</script>

<Story name="All in Tabs" args={{ fixture: "console", terminals, layout: inTabs }} />
<Story name="A session under Tabs" args={{ fixture: "console", terminals, layout: split("row", stack("projects"), board, split("column", stack("steps", "tabs"), stack(csv))) }} />
<Story name="Two sessions side by side" args={{ fixture: "console", terminals, layout: sideBySide }} />
<Story name="A session next to the steps" args={{ fixture: "console", terminals, layout: split("row", stack("projects"), board, split("column", stack("steps", cart), stack("tabs"))) }} />
<Story name="All in their own panels" args={{ fixture: "console", terminals, layout: split("row", stack("projects"), board, split("column", stack("tabs"), stack(cart, search, csv, dark))) }} />
<Story name="Collapsed" args={{ fixture: "console", terminals, layout: split("row", stack("projects"), board, { ...stack("steps", "tabs", cart), collapsed: true }) }} />
<Story name="Chats" args={{ fixture: "console", layout: inTabs }} />
<Story name="No sessions" args={{ fixture: "console", terminals: [], layout: inTabs }} />
<Story name="Places while loading" args={{ fixture: "console", terminals, layout: sideBySide, answers: "never" }} />
<Story name="Connection lost" args={{ fixture: "console", terminals, layout: sideBySide, answers: "once" }} />
