<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { answer, json } from "../../fixtures/index.ts";
  import SectionStory from "../../fixtures/SectionStory.svelte";
  import type { Panel } from "../../lib/panel.svelte.ts";
  import { StatsPage } from "./index.ts";

  /** The days of the example repeat for a longer period. */
  function days(count: number) {
    const { rows, ...rest } = answer("daily");
    const now = Date.now();
    return { ...rest, days: count, rows: Array.from({ length: count }, (_, index) => ({ ...rows[index % rows.length]!, date: new Date(now - (count - 1 - index) * 864e5).toLocaleDateString("sv") })) };
  }
  // The server has no statistics.
  const { Story } = defineMeta({
    title: "Sections/Statistics",
    component: SectionStory,
    args: { Section: StatsPage, tab: "stats", mode: "local", routes: () => ({ "GET /api/daily": ({ url }) => days(Number(new URL(url, "http://panel").searchParams.get("days"))) }) },
  });
</script>

<Story name="Page" />
<Story name="One project" args={{ prepare: (panel: Panel) => (panel.ui.project = "shop-api") }} />
<Story name="Empty" args={{ fixture: "noprojects", routes: () => ({ "GET /api/daily": () => ({ days: 7, rows: [] }) }) }} />
<Story name="Loading" args={{ routes: () => ({ "GET /api/daily": () => new Promise(() => undefined) }) }} />
<Story name="Error" args={{ routes: () => ({ "GET /api/daily": () => json({ error: "the task history is locked" }, 500) }) }} />
