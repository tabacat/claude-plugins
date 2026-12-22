<script lang="ts">
  import type { SvelteSet } from "svelte/reactivity";

  /** A framed list of tasks: with `chosen` each row has a checkbox, else it is only for reading. */
  interface Props {
    rows: { key: string; id: string; title: string; note: string }[];
    chosen?: SvelteSet<string>;
  }
  let { rows, chosen }: Props = $props();
</script>

{#snippet content(row: Props["rows"][number])}
  <b>{row.id}</b><span class="title">{row.title}</span><span class="note">{row.note}</span>
{/snippet}

<div class="list">
  {#each rows as row (row.key)}
    {#if chosen}
      <label>
        <input type="checkbox" checked={chosen.has(row.key)} onchange={(event) => (event.currentTarget.checked ? chosen.add(row.key) : chosen.delete(row.key))} />
        {@render content(row)}
      </label>
    {:else}
      <div class="row">{@render content(row)}</div>
    {/if}
  {/each}
</div>

<style>
  .list { display: flex; flex-direction: column; max-height: 280px; overflow-y: auto; border: 1px solid var(--line); border-radius: 8px; }
  label, .row { display: flex; align-items: center; gap: 10px; padding: 9px 12px; border-top: 1px solid var(--line); font-size: 13.5px; line-height: normal; min-width: 0; flex: none; }
  label { cursor: pointer; }
  label:hover { background: var(--surface-2); }
  input { width: 16px; height: 16px; margin: 3px 3px 3px 4px; flex: none; accent-color: var(--ink); }
  b { font-weight: 600; }
  .title { color: var(--muted); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; min-width: 0; }
  .note { margin-left: auto; padding-left: 8px; font-size: 12.5px; color: var(--faint); white-space: nowrap; }
</style>
