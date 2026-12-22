<script lang="ts">
  import { barParts, type Counts } from "../model/live.ts";

  /** How the live tasks divide by state, as a bar. */
  let { counts }: { counts: Counts } = $props();
  const bar = $derived(barParts(counts));
</script>

<span role="img" aria-label={bar.label} title={bar.label}>
  {#each bar.parts as [part, count] (part)}<i class={part} style:flex-grow={count}></i>{:else}<i class="none"></i>{/each}
</span>

<style>
  span { display: flex; flex: none; gap: 2px; height: 4px; margin-top: 4px; }
  i { flex: 1 1 0; min-width: 6px; border-radius: 2px; background: var(--track); }
  .fail { background: var(--fail-ring); }
  .wait { background: var(--hook-wait); }
  .run { background: var(--hook-run); }
  .goal { background: var(--goal); }
  .none { background: var(--line); }
</style>
