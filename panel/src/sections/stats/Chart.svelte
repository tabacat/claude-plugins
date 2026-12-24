<script lang="ts">
  import type { Snippet } from "svelte";
  import type { Attachment } from "svelte/attachments";
  import { T } from "../../lib/lang.svelte.ts";
  import { axisTicks, chartShape, dayLong, dayShort, peakOf, type Series } from "./stats.ts";

  /** Bars by day. The numbers of a day are in a tip over it; the table under the charts has the same without a pointer. */
  interface Props {
    title: string;
    note?: string;
    series: Series[];
    days: string[];
    /** For each day, in the order of the series; null without data. */
    values: (number | null)[][];
    /** The series of a day in one bar, with their sum. */
    stacked?: boolean;
    height?: number;
    max?: number;
    /** The Y axis: what it counts, the text of a mark; `whole`: marks without fractions. */
    axis?: { unit: string; tick: (value: number) => string; whole?: boolean };
    /** A day without anything has a flat bar. */
    flat?: boolean;
    /** The legend is beside the title. */
    beside?: boolean;
    /** A number in the tip and over a bar. */
    format: (value: number | null) => string;
    short: (value: number) => string;
    /** One more line of the tip. */
    extra?: (day: number) => { value: string; name: string };
    /** In place of the legend, of one part of a stacked bar (its height is given) and of the lines of the series in the tip. */
    legendOf?: Snippet;
    part?: Snippet<[day: number, at: number, height: number]>;
    lines?: Snippet<[day: number]>;
  }
  let { legendOf, part, lines, title, note, series, days, values, stacked = false, height = 150, max, axis, flat = false, beside = false, format, short, extra }: Props = $props();

  const ticks = $derived(axis ? axisTicks(max ?? peakOf(values, stacked), axis.whole) : []);
  const shape = $derived(chartShape(values, stacked, height, ticks.at(-1) || max));
  const sum = (day: (number | null)[]) => day.reduce<number>((all, value) => all + (value ?? 0), 0);

  let pointed = $state<string | null>(null);
  const shown = $derived(pointed === null ? -1 : days.indexOf(pointed));

  /** Beside the day, inside the window. */
  const place = (day: string): Attachment<HTMLElement> => (tip) => {
    const at = tip.parentElement!.querySelector(`[data-day="${day}"]`)!.getBoundingClientRect();
    const right = at.right + 8;
    const left = right + tip.offsetWidth > innerWidth - 4 ? at.left - tip.offsetWidth - 8 : right;
    tip.style.left = Math.max(4, left) + "px";
    tip.style.top = Math.max(4, Math.min(at.top + 10, innerHeight - tip.offsetHeight - 4)) + "px";
  };
</script>

{#snippet legend()}
  <span class="legend">{#each series as { key, name, color } (key)}<span><i style:background={color}></i>{name}</span>{/each}</span>
{/snippet}

<section aria-label={title}>
  <div class={["head", beside && "beside"]}>
    <h2>{title}</h2>
    {#if note}<span class="note">{note}</span>{/if}
    {#if beside}{@render legend()}{/if}
  </div>
  {#if legendOf}{@render legendOf()}{:else if !beside}{@render legend()}{/if}
  <div class={["field", axis && "scaled"]}>
  {#if axis}
    <div class="scale" aria-hidden="true" style:height="{height + 18}px">
      <span class="unit">{axis.unit}</span>
      {#each ticks as value (value)}<span class="tick" style:bottom="{(value / (ticks.at(-1) || 1)) * height}px"><span>{axis.tick(value)}</span></span>{/each}
    </div>
  {/if}
  <div class="plot" style:gap="{shape.gap}px" style:height="{height + 18}px">
    {#each days as day, index (day)}
      {const bars = $derived(values[index]!)}
      {const heights = $derived(shape.heights[index]!)}
      <!-- svelte-ignore a11y_no_static_element_interactions -->
      <div class={["day", day === pointed && "on"]} data-day={day} onpointerenter={() => (pointed = day)} onpointerleave={() => (pointed = null)}>
        {#if stacked}
          <div class="bar stacked" style:max-width={shape.week ? (part ? "104px" : "64px") : "28px"}>
            <span class="number">{shape.numbers && sum(bars) ? short(sum(bars)) : ""}</span>
            {#each series.toReversed() as { key, color } (key)}
              {const at = $derived(series.findIndex((one) => one.key === key))}
              {const size = $derived(heights[at]!)}
              {#if size && part}{@render part(index, at, size)}{:else if size}<span class="part" style:height="{size}px" style:background={color}></span>{/if}
            {/each}
          </div>
        {:else}
          {#each series as { key, color }, at (key)}
            <div class="bar" style:max-width={shape.week ? "26px" : "12px"}>
              <span class="number">{shape.week && bars[at] ? short(bars[at]) : ""}</span>
              <span class="part" style:height="{heights[at] || (flat ? 2 : 0)}px" style:background={bars[at] ? color : "var(--line)"}></span>
            </div>
          {/each}
        {/if}
      </div>
    {/each}
  </div>
  <div class="days" style:gap="{shape.gap}px">
    {#each days as day, index (day)}<span class={{ today: index === days.length - 1 }}>{shape.labelled[index] ? dayShort(day, shape.week) : ""}</span>{/each}
  </div>
  </div>
  {#if shown >= 0}
    <div class="tip" role="tooltip" {@attach place(days[shown]!)}>
      <div class="date">{dayLong(days[shown]!)}</div>
      {#if lines}{@render lines(shown)}{:else}
        {#each series as { key, name, color }, at (key)}
          <div class="line"><i style:background={color}></i><b>{format(values[shown]![at] ?? null)}</b>{name}</div>
        {/each}
      {/if}
      {#if stacked}<div class="line total"><i></i><b>{format(sum(values[shown]!))}</b>{T("Всего", "Total")}</div>{/if}
      {#if extra}{const more = $derived(extra(shown))}<div class="line"><i></i><b>{more.value}</b>{more.name}</div>{/if}
    </div>
  {/if}
</section>

<style>
  section { background: var(--surface); border-radius: 12px; padding: 14px 16px 12px; display: flex; flex-direction: column; gap: 10px; min-width: 0; }
  .head { display: flex; align-items: baseline; gap: 10px 12px; flex-wrap: wrap; }
  h2 { margin: 0; font-size: 15px; font-weight: 650; }
  .note { font-size: 12.5px; color: var(--muted); }
  .legend { display: flex; gap: 12px; flex-wrap: wrap; font-size: 12px; color: var(--ink-2); }
  .beside .legend { margin-left: auto; gap: 14px; }
  .legend span { display: inline-flex; align-items: center; gap: 6px; }
  i { width: 10px; height: 10px; border-radius: 3px; flex: none; }
  .field { position: relative; display: flex; flex-direction: column; gap: 10px; }
  .scaled { --axis: 46px; padding: 8px 0 0 var(--axis); }
  .scale { position: absolute; left: 0; right: 0; font-size: 11px; line-height: 1; color: var(--faint); font-variant-numeric: tabular-nums; }
  .unit { position: absolute; top: -8px; left: 0; color: var(--muted); }
  .tick { position: absolute; left: var(--axis); right: 0; border-top: 1px solid var(--line); }
  .tick span { position: absolute; right: calc(100% + 8px); top: 0; transform: translateY(-50%); white-space: nowrap; }
  .plot { position: relative; display: flex; align-items: flex-end; border-bottom: 1px solid var(--line-strong); }
  .day { flex: 1; min-width: 0; height: 100%; display: flex; align-items: flex-end; justify-content: center; gap: 2px; border-radius: 4px 4px 0 0; }
  .on { background: color-mix(in srgb, var(--ink) 5%, transparent); }
  .bar { flex: 1; min-width: 0; display: flex; flex-direction: column; justify-content: flex-end; font-size: 10.5px; }
  .stacked { gap: 1px; font-size: 11px; }
  .number { flex: none; display: flex; justify-content: center; margin-bottom: 2px; color: var(--muted); font-variant-numeric: tabular-nums; white-space: nowrap; }
  .part { display: block; flex: none; }
  .number + .part { border-radius: 3px 3px 0 0; }
  .days { display: flex; font-size: 11px; color: var(--faint); }
  .days span { flex: 1; min-width: 0; display: flex; justify-content: center; white-space: nowrap; }
  .days .today { color: var(--ink); font-weight: 650; }
  .tip {
    position: fixed; z-index: 40; pointer-events: none; min-width: 150px; padding: 8px 10px; font-size: 12.5px; background: var(--surface);
    border: 1px solid var(--rule); border-radius: 8px; box-shadow: var(--sh-tip);
  }
  .date { color: var(--muted); margin-bottom: 2px; }
  .line { display: flex; align-items: center; gap: 6px; white-space: nowrap; }
  .line b { font-weight: 600; min-width: 52px; text-align: right; font-variant-numeric: tabular-nums; }
  .total { border-top: 1px solid var(--rule); margin-top: 3px; padding-top: 3px; }
</style>
