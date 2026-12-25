<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";

  /** How much a number changed from the previous version of the model, in percent. Less is better; nothing to compare is an empty place. */
  let { value }: { value: number | null } = $props();
</script>

{#if value !== null}
  <span class={value < 0 ? "less" : value > 0 ? "more" : "same"} title={T("К прежней версии этой модели", "Against the previous version of this model")}>{value > 0 ? "▲ +" : value < 0 ? "▼ −" : ""}{Math.abs(value)}%</span>
{/if}

<style>
  span { font-size: 12px; font-weight: 600; white-space: nowrap; font-variant-numeric: tabular-nums; }
  .less { color: var(--stat-good); }
  .more { color: var(--fail-ring); }
  .same { color: var(--faint); }
</style>
