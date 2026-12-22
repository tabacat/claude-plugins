<script lang="ts">
  import { getPanel } from "../../lib/panel.svelte.ts";
  import LocalUsage from "./LocalUsage.svelte";
  import ServerUsage from "./ServerUsage.svelte";

  const { server } = getPanel();
</script>

{#if server}<ServerUsage />{:else}<LocalUsage />{/if}
