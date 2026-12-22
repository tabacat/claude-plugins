<script lang="ts">
  import { onMount, untrack, type Component } from "svelte";
  import { setPanel, type Panel } from "../lib/panel.svelte.ts";

  /** One section without the frame, for its tests and stories. `also` are its windows or a second part of it. */
  let { panel, Section, also }: { panel: Panel; Section: Component; also?: Component | undefined } = $props();
  const Also = $derived(also);
  setPanel(untrack(() => panel));
  onMount(() => untrack(() => panel).start());
</script>

<Section />
{#if Also}<Also />{/if}
