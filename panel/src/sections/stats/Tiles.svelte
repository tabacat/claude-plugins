<script lang="ts" module>
  export interface Tile {
    label: string;
    value: string;
    text: string;
    title?: string;
    tone?: "good" | "bad";
  }
</script>

<script lang="ts">
  /** The main numbers of the period. */
  let { tiles }: { tiles: Tile[] } = $props();
</script>

<div class="tiles">
  {#each tiles as { label, value, text, title, tone } (label)}
    <div {title}><span class="label">{label}</span><span class="value">{value}</span><span class={["text", tone]}>{text}</span></div>
  {/each}
</div>

<style>
  .tiles { display: grid; grid-template-columns: repeat(7, minmax(0, 1fr)); gap: 12px; }
  .tiles div { background: var(--surface); border-radius: 12px; padding: 12px 16px; display: flex; flex-direction: column; gap: 2px; min-width: 0; }
  .label { font-size: 12.5px; color: var(--muted); }
  .value { font-size: 22px; font-weight: 650; font-variant-numeric: tabular-nums; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .text { font-size: 12px; color: var(--faint); min-height: 1em; }
  .text.bad { color: var(--fail-ring); }
  .text.good { color: var(--stat-good); }
  @media (max-width: 1500px) { .tiles { grid-template-columns: repeat(4, minmax(0, 1fr)); } }
  @media (max-width: 700px) { .tiles { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
