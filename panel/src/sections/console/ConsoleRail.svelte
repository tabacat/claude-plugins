<script lang="ts">
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { getConsoles } from "./consoles.svelte.ts";
  import Dot from "./Dot.svelte";
  import { tabDot, tabInfo, tabName } from "./info.ts";

  /** One button for each console in the collapsed right column. */
  const consoles = getConsoles(getPanel());
</script>

{#each consoles.tabs as tab (tab.key)}
  {const info = $derived(tabInfo(tab))}
  {const name = $derived(tabName(tab))}
  <button type="button" onclick={() => consoles.show(tab)} aria-label={T(`Консоль ${name}`, `Console ${name}`)} title="{name} — {info.word}">
    <Dot tone={tabDot(tab, info)} /><span>{name}</span>
  </button>
{/each}

<style>
  button {
    flex: none; width: 32px; padding: 8px 0; border: 0; border-radius: 6px; background: transparent; color: var(--ink); font: inherit; line-height: 1;
    display: flex; flex-direction: column; align-items: center; gap: 6px; cursor: pointer;
  }
  span {
    writing-mode: vertical-rl; transform: rotate(180deg); font-size: 12px; font-weight: 500; white-space: nowrap; overflow: hidden; text-overflow: ellipsis;
    max-height: 150px;
  }
</style>
