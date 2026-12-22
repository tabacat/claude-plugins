<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import type { Limits } from "../../lib/types.ts";
  import { forecast, hasData, isLive, percent, providers, resetText, scale, status, statusWord, verdict, windowLabel, windowTip } from "./limits.ts";

  /** The usage page: a card for each provider with the verdict and the scale of each window. `narrow`: one under another. */
  let { limits, narrow = false }: { limits: Limits | null; narrow?: boolean } = $props();
  /** The caption of the mark does not go over the ends of the scale. */
  const shift = (target: number) => (target < 12 ? "0" : target > 88 ? "-100%" : "-50%");
</script>

<div class={["cards", narrow && "narrow"]}>
  {#each providers(limits) as provider (provider.id)}
    {const state = $derived(status(provider))}
    {const data = $derived(hasData(provider))}
    <section>
      <div class="head">
        <h3>{provider.name || provider.id}</h3>
        <span class="plan">{[provider.plan, provider.status === "error" && data && T("данные не обновились", "data not refreshed")].filter(Boolean).join(" · ")}</span>
        <span class={["status", state]} title={provider.note}>{statusWord(state)}</span>
      </div>
      <p class={["verdict", state]}>{verdict(provider)}</p>
      {#each data ? provider.windows : [] as window (window.id)}
        {const { used, target, caption } = $derived(scale(window))}
        {const ahead = $derived(forecast(window))}
        <div class="window" title={windowTip(window)}>
          <div class="text">
            <span class="label">{windowLabel(window.id)}</span>
            <span class="reset">{resetText(window)}</span>
            {#if ahead}<span class={["forecast", window.state]}>{ahead}</span>{/if}
          </div>
          <div class="bar">
            <div class="track">
              {#if used > 0}<i class={["fill", window.state]} style:width="{used}%"></i>{/if}
              {#if target !== null}<i class="target" style:left="{target}%"></i>{/if}
            </div>
            <div class="caption">{#if target !== null}<span style:left="{target}%" style:transform="translateX({shift(target)})">{caption}</span>{/if}</div>
          </div>
          <div class={["percent", window.state]}>{isLive(window) ? percent(window.used_percent) : "—"}</div>
        </div>
      {/each}
      {#if !data && provider.note}<p class="note">{provider.note}</p>{/if}
    </section>
  {/each}
</div>

<style>
  .cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(420px, 1fr)); gap: 16px; }
  .narrow { grid-template-columns: minmax(0, 1fr); }
  @media (max-width: 1100px) { .cards { grid-template-columns: minmax(0, 1fr); } }
  section { background: var(--surface); border-radius: 12px; padding: 16px 20px 18px; display: flex; flex-direction: column; gap: 14px; min-width: 0; }
  .head { display: flex; align-items: baseline; gap: 8px; min-width: 0; }
  h3 { font-size: 15px; font-weight: 650; margin: 0; }
  .plan { font-size: 13px; color: var(--faint); }
  .status { margin-left: auto; font-size: 12.5px; font-weight: 600; white-space: nowrap; }
  .status.ok { color: var(--lim-good); }
  .status.none { color: var(--faint); }
  .status.pace, .verdict.pace, .forecast.pace { color: var(--w-wait); }
  .status:is(.high, .out), .verdict:is(.high, .out), .forecast.high, .percent:is(.high, .out) { color: var(--w-fail); }
  .verdict { font-size: 14px; font-weight: 600; line-height: 1.4; padding-bottom: 12px; border-bottom: 1px solid var(--line); margin: 0; }
  .note { font-size: 13px; line-height: 1.45; color: var(--muted); margin: 0; }
  .window { display: grid; grid-template-columns: 170px minmax(0, 1fr) 52px; column-gap: 20px; align-items: start; padding: 2px 0 6px; }
  .text { display: flex; flex-direction: column; gap: 2px; min-width: 0; font-size: 12.5px; }
  .label { font-size: 14px; }
  .reset { color: var(--faint); }
  .bar { padding-top: 7px; }
  .track { position: relative; height: 8px; border-radius: 4px; background: var(--lim-track); }
  .fill { position: absolute; inset: 0 auto 0 0; min-width: 4px; border-radius: 3px; background: var(--lim-ok); }
  .fill.pace { background: var(--lim-pace); }
  .fill:is(.high, .out) { background: var(--lim-out); }
  .target { position: absolute; top: -3px; bottom: -3px; width: 2px; margin-left: -1px; border-radius: 1px; background: var(--ink); }
  .caption { position: relative; height: 18px; font-size: 12px; color: var(--muted); margin-top: 6px; }
  .caption span { position: absolute; top: 0; white-space: nowrap; }
  .percent { font-size: 14px; font-weight: 600; text-align: right; font-variant-numeric: tabular-nums; padding-top: 1px; }
</style>
