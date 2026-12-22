<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import SectionStory from "../../fixtures/SectionStory.svelte";
  import { LimitsCard } from "./index.ts";

  const { Story } = defineMeta({ title: "Sections/Limits/Card of the left column", component: SectionStory, args: { Section: LimitsCard, mode: "local" } });
</script>

<Story name="Card" />
<Story name="No data" args={{ change: (state) => (state.limits = null) }} />
