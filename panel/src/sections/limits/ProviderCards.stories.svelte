<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { answer, fixture } from "../../fixtures/index.ts";
  import type { Limits } from "../../lib/types.ts";
  import { ProviderCards } from "./index.ts";

  const { Story } = defineMeta({ title: "Sections/Limits/Providers", component: ProviderCards });
</script>

<Story name="Both windows" args={{ limits: fixture("board").limits ?? null }} />
<Story name="Not started and used up" args={{ limits: answer("limitsEdge") as Limits }} />
<Story name="One under another" asChild><div style:width="600px"><ProviderCards limits={fixture("board").limits ?? null} /></div></Story>
<Story name="No data" args={{ limits: null }} />
