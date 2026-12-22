<script lang="ts">
  import { onMount } from "svelte";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { getConsoles } from "./consoles.svelte.ts";
  import Lightbox from "./terminal/Lightbox.svelte";

  /** Runs the consoles, on the page of the panel and on the page of a console, and shows a pasted picture over the page. */
  const consoles = getConsoles(getPanel());
  onMount(() => consoles.start());
</script>

{#if consoles.image}<Lightbox {...consoles.image} onclose={() => (consoles.image = null)} />{/if}
