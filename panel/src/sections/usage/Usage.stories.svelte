<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { answer, json } from "../../fixtures/index.ts";
  import SectionStory from "../../fixtures/SectionStory.svelte";
  import { UsagePage } from "./index.ts";

  const { Story } = defineMeta({
    title: "Sections/Usage",
    component: SectionStory,
    args: { Section: UsagePage, tab: "usage", routes: () => ({ "GET /api/usage": () => answer("usage") }) },
  });
</script>

<!-- The toolbar's mode "Server" shows the table of the server. -->
<Story name="Page" />
<Story name="Empty" args={{ fixture: "noprojects", routes: () => ({ "GET /api/usage": () => ({ ...answer("usage"), rows: [], unpriced: [], totals: {} }) }) }} />
<Story name="Loading" args={{ mode: "local", routes: () => ({ "GET /api/usage": () => new Promise(() => undefined) }) }} />
<Story name="Error" args={{ mode: "local", routes: () => ({ "GET /api/usage": () => json({ error: "the usage file is locked" }, 500) }) }} />
<Story name="Models without a price" args={{ mode: "local", routes: () => ({ "GET /api/usage": () => ({ ...answer("usage"), unpriced: ["new-model-1"] }) }) }} />
