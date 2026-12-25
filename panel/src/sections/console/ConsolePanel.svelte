<script lang="ts">
  import { getPanel } from "../../lib/panel.svelte.ts";
  import ConsoleHead from "./ConsoleHead.svelte";
  import { getConsoles } from "./consoles.svelte.ts";
  import TabBody from "./TabBody.svelte";
  import type { Tab } from "./tab.svelte.ts";

  /** One console with its header. It stays on the page while its tab is open: a hidden one keeps the picture and the place in its feed. */
  let { tab, shown }: { tab: Tab; shown: boolean } = $props();
  const consoles = getConsoles(getPanel());
  let place = $state<HTMLElement>();
  const size = () => ({ width: place?.offsetWidth ?? 0, height: place?.offsetHeight ?? 0 });
</script>

<div class="console" data-console>
  {#if shown}<ConsoleHead {consoles} {tab} {size} />{/if}
  <div class={["place", { chat: tab.kind === "chat" }]} bind:this={place}><TabBody {tab} {shown} /></div>
</div>

<style>
  .console { flex: 1; min-height: 0; display: flex; flex-direction: column; background: var(--surface); }
  /* A terminal is dark in both themes. */
  .place { position: relative; flex: 1; min-height: 0; overflow: hidden; background: var(--term-bg); color: var(--term-ink); }
  .chat { background: var(--surface); color: var(--ink); }
</style>
