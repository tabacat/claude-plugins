<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { OUTPUT } from "../../../fixtures/service.ts";
  import ConsoleStage from "./ConsoleStage.svelte";

  const { Story } = defineMeta({ title: "Console/Tabs and terminal", component: ConsoleStage, parameters: { layout: "fullscreen" } });

  const TASKS = [{ task: "cache-cart-totals", pinned: true }, { task: "search-suggest", kind: "chat" as const }, { task: "csv-export" }, { task: null }];
</script>

<Story name="Terminal" args={{ tabs: TASKS, output: OUTPUT }} />
<Story name="Narrow" args={{ tabs: TASKS, output: OUTPUT, width: 420 }} />
<Story name="Chat in a tab" args={{ tabs: TASKS.toSpliced(0, 1), output: OUTPUT }} />
<Story name="Coordinator" args={{ tabs: [{ task: null }], output: OUTPUT }} />
<Story name="Trust in the folder" args={{ tabs: [{ task: null, kind: "trust" }], output: "Do you trust the files in this folder?\n\n❯ 1. Yes, proceed\n  2. No, exit" }} />
<Story name="Connection lost" args={{ tabs: [{ task: "cache-cart-totals", broken: true }], output: OUTPUT }} />
<Story name="Ended with an error" args={{ tabs: [{ task: "cache-cart-totals", exited: 1 }], output: OUTPUT }} />
<Story name="No session yet" args={{ tabs: [{ task: "refund-webhook", kind: "none" }] }} />
<Story name="No open sessions" args={{ tabs: [] }} />
<Story name="Collapsed column" args={{ tabs: TASKS, rail: true }} />
<Story name="Window of a console" args={{ tabs: [{ task: "cache-cart-totals" }], output: OUTPUT, detached: true }} />
