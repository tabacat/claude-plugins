<script lang="ts">
  import type { Snippet } from "svelte";
  import { type Panel, setPanel } from "../../../lib/panel.svelte.ts";
  import type { Project } from "../../../lib/types.ts";
  import BoardWindows from "../BoardWindows.svelte";

  /** A part of the board without the page around it. The windows that it opens work. */
  let { panel, part }: { panel: Panel; part: Snippet<[Project[]]> } = $props();
  // svelte-ignore state_referenced_locally
  setPanel(panel);
  const projects = $derived(panel.store.state?.projects);
</script>

{#if projects}<div class="part">{@render part(projects)}</div>{/if}
<BoardWindows />

<style>
  .part { display: flex; flex-direction: column; gap: 14px; max-width: 1040px; padding: 20px; }
</style>
