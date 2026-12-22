<script lang="ts" module>
  export interface Column {
    label: string;
    title?: string;
  }
</script>

<script lang="ts">
  import type { Snippet } from "svelte";

  /** A table of numbers or records that scrolls sideways. The rows are the children. `left`: how many first columns are not numbers. */
  interface Props {
    columns: Column[];
    left?: 1 | 2 | "all";
    /** On a white card; else its lines are on the background of the page. */
    card?: boolean;
    /** The padding of a cell. */
    cell?: string;
    /** Old rows while new ones load. */
    dim?: boolean;
    children?: Snippet;
  }
  let { columns, left = 1, card = false, cell = "6px 10px", dim = false, children }: Props = $props();
</script>

<div class={["wrap", card && "card", dim && "dim"]} style:--cell={cell}>
  <table data-left={left}>
    <thead><tr>{#each columns as column, index (index)}<th scope="col" title={column.title}>{column.label}</th>{/each}</tr></thead>
    <tbody>{@render children?.()}</tbody>
  </table>
</div>

<style>
  .wrap { overflow-x: auto; --edge: var(--rule); }
  .card { background: var(--surface); border-radius: 12px; --edge: var(--line); }
  .dim { opacity: .6; }
  table { border-collapse: collapse; width: 100%; font-size: 13.5px; font-variant-numeric: tabular-nums; }
  table :global(:is(th, td)) { padding: var(--cell); border-bottom: 1px solid var(--edge); text-align: right; white-space: nowrap; }
  th { color: var(--muted); font-weight: 500; }
  .card th { font-size: 12.5px; }
  .card :global(tr:last-child td) { border-bottom: 0; }
  table[data-left="1"] :global(:is(th, td):first-child), table[data-left="2"] :global(:is(th, td):nth-child(-n + 2)) { text-align: left; }
  table[data-left="all"] :global(:is(th, td)) { text-align: left; vertical-align: top; }
  table[data-left="all"] :global(td) { white-space: normal; }
</style>
