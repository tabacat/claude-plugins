<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { json } from "../../fixtures/index.ts";
  import SectionStory from "../../fixtures/SectionStory.svelte";
  import { daily } from "../../fixtures/service.ts";
  import type { Panel } from "../../lib/panel.svelte.ts";
  import { StatsPage } from "./index.ts";

  const withoutKinds = (report: ReturnType<typeof daily>) =>
    ({ ...report, rows: report.rows.map((row) => ({ ...row, lines: row.lines && { ...row.lines, kinds: undefined } })) });

  // The server has no statistics.
  const { Story } = defineMeta({
    title: "Sections/Statistics",
    component: SectionStory,
    args: { Section: StatsPage, tab: "stats", mode: "local", routes: () => ({ "GET /api/daily": ({ url }) => daily(url) }) },
  });
</script>

<Story name="Page" />
<Story name="One project" args={{ prepare: (panel: Panel) => (panel.ui.project = "shop-api") }} />
<!-- PRs merged before the split was recorded -->
<Story name="Lines without kinds" args={{ routes: () => ({ "GET /api/daily": ({ url }) => withoutKinds(daily(url)) }) }} />
<Story name="Empty" args={{ fixture: "noprojects", routes: () => ({ "GET /api/daily": () => ({ days: 7, rows: [] }) }) }} />
<Story name="Loading" args={{ routes: () => ({ "GET /api/daily": () => new Promise(() => undefined) }) }} />
<Story name="Error" args={{ routes: () => ({ "GET /api/daily": () => json({ error: "the task history is locked" }, 500) }) }} />
