<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import SectionStory from "../../fixtures/SectionStory.svelte";
  import { EventsPage } from "./index.ts";

  const { Story } = defineMeta({ title: "Sections/Events", component: SectionStory, args: { Section: EventsPage, tab: "events" } });
</script>

<Story name="Page" />
<Story name="Empty" args={{ fixture: "noprojects" }} />
