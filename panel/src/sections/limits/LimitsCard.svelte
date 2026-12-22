<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { hasData, isLive, percent, providers, tone, WARN, windowLabel, windowTip } from "./limits.ts";

  /** The percents of all windows, a line for each provider. An older service has no limits: then there is no card. */
  const { store, ui } = getPanel();
  const limits = $derived(store.state?.limits);
  const warnAt = $derived(limits?.warn_percent || WARN);
</script>

{#if limits !== undefined}
  <section aria-labelledby="limits-title">
    <div class="head">
      <h2 id="limits-title">{T("Лимиты", "Limits")}</h2>
      <button type="button" onclick={() => ui.showTab("usage")}
        title={T("Расход токенов и лимиты подробно: шкалы, цель на сейчас, прогноз", "Token usage and limits in detail: bars, target for now, forecast")}>{T("Подробно ›", "Details ›")}</button>
    </div>
    {#each providers(limits) as provider (provider.id)}
      {const name = $derived(provider.name || provider.id)}
      <div class="row">
        <span class="name" title={name}>{name}</span>
        <span class="windows">
          {#if hasData(provider)}
            {#each provider.windows as window (window.id)}
              <span title={windowTip(window)}><i>{windowLabel(window.id, true)}</i> <b class={tone(window, warnAt)}>{isLive(window) ? percent(window.used_percent) : "—"}</b></span>
            {/each}
          {:else}
            <i title={provider.note}>{T("нет данных", "no data")}</i>
          {/if}
        </span>
      </div>
    {/each}
  </section>
{/if}

<style>
  section { flex: none; display: flex; flex-direction: column; gap: 5px; padding: 9px 12px 11px; border-top: 1px solid var(--rule); }
  .head, .row { display: flex; align-items: baseline; gap: 8px; min-width: 0; font-size: 12px; }
  h2 { font-size: 12px; font-weight: 600; color: var(--muted); margin: 0; flex: 1; }
  button { font: inherit; font-size: 12px; border: 0; background: none; padding: 0; color: var(--link); cursor: pointer; }
  button:hover { text-decoration: underline; }
  .name { font-size: 12.5px; font-weight: 600; flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .windows { display: flex; gap: 8px; flex: none; font-variant-numeric: tabular-nums; }
  i { font-style: normal; color: var(--faint); }
  b { font-weight: 600; }
  .pace { color: var(--w-wait); }
  .out { color: var(--w-fail); }
  .none { color: var(--faint); }
</style>
