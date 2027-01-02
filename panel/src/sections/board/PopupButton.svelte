<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import type { Ref } from "./model/deps.ts";
  import { boardOf } from "./state.svelte.ts";

  /** The button beside a card that opens a window under the row. */
  interface Props {
    kind: "steps" | "rounds";
    of: Ref;
    label: string;
    title: string;
    /** The console shows a session of another step. */
    elsewhere?: boolean;
    small?: boolean;
  }
  let { kind, of, label, title, elsewhere = false, small = false }: Props = $props();
  const board = boardOf(getPanel());
</script>

<button type="button" class={[kind, { elsewhere, small }]} aria-haspopup="dialog" aria-expanded={board.isPopupOpen(kind, of)} {title}
  onclick={(event) => board.togglePopup(kind, of, event.currentTarget)}>
  <span>{label}</span>
  {#if elsewhere}<i role="img" aria-label={T("открыта в консоли", "open in the console")}></i>{/if}
  <svg width="10" height="10" viewBox="0 0 10 10" aria-hidden="true"><path d="M2 3.5l3 3 3-3" /></svg>
</button>

<style>
  button {
    flex: none; align-self: stretch; display: flex; align-items: center; gap: 6px; padding: 0 12px; min-height: 46px; border-radius: 8px; border: 1px solid var(--rule);
    background: var(--surface); color: var(--ink-2); font: inherit; font-size: 12.5px; font-weight: 500; line-height: 1; white-space: nowrap; cursor: pointer;
  }
  button:hover { background: var(--surface-2); border-color: var(--ctl-hover); }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  .elsewhere { border-color: var(--run); }
  .steps[aria-expanded="true"] { background: var(--soft-hover); border-color: var(--line-strong); }
  .rounds { color: var(--goal-text); border-color: var(--goal-border); }
  .rounds[aria-expanded="true"] { background: var(--goal-open); border-color: var(--goal); }
  .small { min-height: 28px; }
  @container board (max-width: 640px) {
    button:not(.small) { min-height: 28px; width: 100%; padding: 0 10px; font-size: 11.5px; }
    button:not(.small) svg { margin-left: auto; }
  }
  :global([data-phone]) button, :global([data-phone]) .small { min-height: var(--tap); }
  i { width: 7px; height: 7px; border-radius: 50%; background: var(--run); }
  svg { transition: transform .15s; fill: none; stroke: currentColor; stroke-width: 1.4; stroke-linecap: round; stroke-linejoin: round; }
  [aria-expanded="true"] svg { transform: rotate(180deg); }
</style>
