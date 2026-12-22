<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import ConsoleStage from "./ConsoleStage.svelte";

  const { Story } = defineMeta({ title: "Console/Tabs and terminal", component: ConsoleStage, parameters: { layout: "fullscreen" } });

  const OUTPUT = `\x1b[1mclaude\x1b[0m \x1b[90m· worker\x1b[0m

\x1b[94m●\x1b[0m I read the plan and the code of the cart: the totals are in cart/totals.py.
  \x1b[90m└ Read cart/totals.py (212 lines)\x1b[0m
\x1b[94m●\x1b[0m I add totals_cache.py with a cache for each cart.
  \x1b[90m└ Edit cart/totals_cache.py\x1b[0m
\x1b[92m●\x1b[0m Tests: \x1b[32m14 passed\x1b[0m, \x1b[31m1 failed\x1b[0m
\x1b[7m ▐▛███▜▌ \x1b[0m █▓▒░ ─┼─ Кириллица
> `;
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
