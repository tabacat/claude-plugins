<script lang="ts" module>
  /** The checks by result. The arcs of the ring go in this order, from the top clockwise. */
  export const CI_ORDER = ["ok", "fail", "action", "run", "queue", "cancel"] as const;
  export type CiCounts = Partial<Record<(typeof CI_ORDER)[number], number>>;
</script>

<script lang="ts">
  /** "CI", a ring with the share of each result and "passed/all". It opens the checks window. */
  interface Props {
    state: "ok" | "fail" | "run" | "wait";
    label: string;
    name?: string;
    counts: CiCounts;
    onclick: (event: MouseEvent & { currentTarget: HTMLButtonElement }) => void;
  }
  let { state, label, name = "CI", counts, onclick }: Props = $props();

  const total = $derived(CI_ORDER.reduce((sum, key) => sum + (counts[key] ?? 0), 0));
  const arcs = $derived.by(() => {
    let at = 0;
    return CI_ORDER.filter((key) => counts[key]).map((key) => {
      const length = (counts[key]! / total) * 100;
      const arc = { key, length, at };
      at += length;
      return arc;
    });
  });
</script>

<button type="button" class={state} aria-haspopup="dialog" aria-label={label} {onclick}>
  {name}
  <svg viewBox="0 0 16 16" aria-hidden="true">
    <circle class="track" cx="8" cy="8" r="6" />
    {#each arcs as arc (arc.key)}
      <circle class="arc-{arc.key}" cx="8" cy="8" r="6" pathLength="100" stroke-dasharray="{arc.length} {100 - arc.length}" stroke-dashoffset={-arc.at} />
    {/each}
  </svg>
  {#if total}<b aria-hidden="true">{counts.ok ?? 0}/{total}</b>{/if}
</button>

<style>
  button {
    display: inline-flex; align-items: center; gap: 5px; flex: none; height: 22px; padding: 0 8px; border: 0; border-radius: 11px; font: inherit;
    font-size: 12px; font-weight: 600; line-height: 1; background: var(--surface); color: var(--ink); box-shadow: inset 0 0 0 1px var(--line-strong); cursor: pointer;
  }
  button:hover { background: var(--surface-2); box-shadow: inset 0 0 0 1px var(--ctl-hover); }
  b { font-weight: 700; font-variant-numeric: tabular-nums; }
  .ok b { color: var(--hook-ok); }
  .fail b { color: var(--hook-fail); }
  .run b { color: var(--hook-run); }
  .wait b { color: var(--hook-wait); }
  svg { width: 14px; height: 14px; flex: none; transform: rotate(-90deg); }
  circle { fill: none; stroke-width: 2.6; }
  .track { stroke: var(--track); }
  .arc-ok { stroke: var(--hook-ok); }
  .arc-fail { stroke: var(--hook-fail); }
  .arc-run { stroke: var(--hook-run); }
  .arc-action { stroke: var(--hook-wait); }
  .arc-queue { stroke: var(--ci-queue); }
  .arc-cancel { stroke: var(--ci-cancel); }
</style>
