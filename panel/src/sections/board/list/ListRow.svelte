<script lang="ts">
  import type { Snippet } from "svelte";
  import type { HTMLAttributes } from "svelte/elements";
  import CheckChip from "../ci/CheckChip.svelte";
  import type { ChipView } from "../model/ci.ts";
  import type { Counts, Summary } from "../model/live.ts";
  import TaskBar from "./TaskBar.svelte";

  /** A row of the left column that selects what the board shows. The other buttons are beside the main one, not in it. */
  interface Props extends HTMLAttributes<HTMLDivElement> {
    name: string;
    selected: boolean;
    summary: Summary;
    counts: Counts;
    chips?: (ChipView | null)[];
    /** What a drop here does; it stands in place of the summary. */
    drop?: { text: string; tip: string } | null;
    /** In an open group. */
    place?: "" | "inside" | "last";
    onpick: () => void;
    grip?: Snippet;
    /** A mark of 18 px before the name. */
    lead?: Snippet;
    buttons?: Snippet;
  }
  let { name, selected, summary, counts, chips = [], drop, place = "", onpick, grip, lead, buttons, class: extra, ...rest }: Props = $props();
  const line = $derived(drop?.text ? { tone: "drop", text: drop.text } : summary);
</script>

<div {...rest} class={["row", place && "inside", place === "last" && "last", { selected, drop, grip, led: lead }, extra]} title={drop?.tip}>
  {@render grip?.()}
  {#if lead}<span class="lead">{@render lead()}</span>{/if}
  <button type="button" class="pick" aria-pressed={selected} onclick={onpick}>
    <b class={{ short: buttons }} title={name}>{name}</b>
    <span class="line">
      <span class={["summary", line.tone]} title={line.text}>{line.text}</span>
      {#each chips as chip, index (index)}{#if chip}<CheckChip view={chip} />{/if}{/each}
    </span>
    <TaskBar {counts} />
  </button>
  {#if buttons}<span class="buttons">{@render buttons()}</span>{/if}
</div>

<style>
  .row { position: relative; display: grid; grid-template-columns: minmax(0, 1fr) auto; flex: none; border-radius: 8px; color: var(--ink); }
  .row:hover { background: var(--surface-2); }
  .pick {
    grid-area: 1 / 1 / 2 / 3; display: flex; flex-direction: column; align-items: stretch; gap: 2px; width: 100%; padding: 8px 10px 9px 12px; border: 0;
    border-radius: 8px; background: transparent; color: inherit; font: inherit; line-height: normal; text-align: left; cursor: pointer;
  }
  .pick:focus-visible { outline: none; box-shadow: var(--ring); }
  .buttons { grid-area: 1 / 2 / 2 / 3; align-self: start; display: flex; gap: 2px; padding: 8px 10px 0 0; position: relative; z-index: 1; }
  .buttons :global(.btn) { width: 24px; height: 24px; padding: 0; color: var(--faint); }
  .row:hover .buttons :global(.btn), .selected .buttons :global(.btn) { color: var(--ink); }
  .buttons :global(.btn:hover) { background: var(--surface); }
  b { min-height: 24px; line-height: 24px; font-size: 13.5px; font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .short { padding-right: 52px; }
  .grip b { padding-left: 10px; }
  .lead { position: absolute; z-index: 1; top: 11px; left: 12px; }
  .grip .lead { left: 22px; }
  .inside .lead { left: 18px; }
  .inside.grip .lead { left: 28px; }
  .led b { padding-left: 24px; }
  .led.grip b { padding-left: 34px; }
  .line { display: flex; align-items: center; gap: 6px; min-width: 0; min-height: 22px; }
  .line > :global(.ci) { margin-top: 2px; }
  .summary { flex: 1; min-width: 0; font-size: 12px; color: var(--muted); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .summary.wait { color: var(--w-wait); }
  .summary.fail { color: var(--w-fail); }
  .summary.none { color: var(--ahead); }
  .summary.goal { color: var(--goal-text); }
  .summary.drop { color: var(--link); }
  .inside { background: var(--grp-bg); border-radius: 0; margin-top: -4px; }
  .inside .pick { padding-left: 18px; }
  .last { border-radius: 0 0 10px 10px; margin-bottom: 6px; }
  .last .pick { border-radius: 0 0 10px 10px; }
  .selected, .inside:hover { background: var(--step); }
  .row.drop { background: var(--live-bg); box-shadow: inset 0 0 0 1.5px var(--link); }
</style>
