<script lang="ts">
  import { SvelteMap } from "svelte/reactivity";
  import Button from "../../kit/Button.svelte";
  import DataTable from "../../kit/DataTable.svelte";
  import Segments from "../../kit/Segments.svelte";
  import { cacheHit, clock, finite, modelName, number } from "../../lib/format.ts";
  import { pl, plRu, T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { Polled } from "../../lib/polled.svelte.ts";
  import { readText, writeText } from "../../lib/storage.ts";
  import { findProject, projectName } from "../../lib/tasks.ts";
  import type { Usage } from "../../lib/types.ts";
  import { ProviderCards, subscriptionsOf } from "../limits/index.ts";
  import type { WindowEfficiency } from "../limits/ProviderCards.svelte";
  import type { LimitEfficiencyData } from "../stats/LimitEfficiency.svelte";
  import { usageColumns } from "./columns.ts";
  import { cents, longTokens, projectModels, sum, unpricedText, type Period, type UsageReport } from "./usage.ts";

  const PERIODS: Period[] = ["week", "month", "all"];
  const STORED = "takt.usagePeriod";

  const { api, store, ui } = getPanel();
  let period = $state<Period>(PERIODS.find((value) => value === readText(STORED)) ?? "week");
  const report = new Polled<UsageReport>(api, () => (ui.isTabVisible("usage") && store.state ? `/api/usage?period=${period}&project=${encodeURIComponent(ui.project)}` : null));
  const subscriptions = $derived(subscriptionsOf(store.state));
  const efficiencyReport = new Polled<LimitEfficiencyData>(api, () => (ui.isTabVisible("usage") && store.state && subscriptions ? "/api/limit_efficiency?days=7" : null));
  const windowEfficiency = $derived.by(() => {
    const map: Record<string, WindowEfficiency> = {};
    for (const row of efficiencyReport.data?.summary ?? []) {
      if (row.current_cost_per_percent != null || row.current_tokens_no_cache_per_percent != null) {
        map[`${row.provider}:${row.window}`] = {
          costPerPercent: row.current_cost_per_percent,
          tokensNoCachePerPercent: row.current_tokens_no_cache_per_percent,
        };
      }
    }
    return map;
  });
  const project = $derived(ui.project ? findProject(store.state, ui.project) : undefined);
  const rows = $derived(report.data?.rows ?? []);
  const totals = $derived(report.data?.totals);

  /** What the user opened or closed; else the selected project or the first two are open. */
  const chosen = new SvelteMap<string, boolean>();
  const isOpen = (key: string, index: number): boolean => chosen.get(key) ?? (ui.project ? key === ui.project : index < 2);

  function choose(value: Period): void {
    period = value;
    writeText(STORED, value);
  }

  const tiles = $derived.by(() => {
    const reviews = finite(totals?.opencode_tasks);
    return [
      {
        label: T("Токены сессий", "Session tokens"), value: longTokens(totals?.claude_tokens), text: T("вход + выход + запись в кэш", "input + output + cache write"),
        title: T("Без чтения из кэша: оно почти не тратит лимит", "Without cache reads: they barely use the limit"),
      },
      {
        label: T("Токены opencode", "opencode tokens"), value: longTokens(totals?.opencode_tokens),
        text: T(`ревью: ${reviews} ${plRu(reviews, "задача", "задачи", "задач")}`, `review: ${reviews} ${pl(reviews, "task", "tasks")}`),
        title: T("Ревьюер opencode по всем задачам периода", "The opencode reviewer over all tasks of the period"),
      },
      {
        label: T("Кэш, %", "Cache hit %"), value: finite(totals?.cache_percent) + "%", text: T("доля входа из кэша", "share of input from the cache"),
        title: T("чтение / (вход + чтение + запись)", "read / (input + read + write)"),
      },
      {
        label: T("Цена по тарифам API", "Cost at API prices"), value: cents(totals?.cost), text: T("оценка; на подписке не платится", "an estimate; not paid on a subscription"),
        title: T("Для сравнения задач между собой", "To compare tasks with each other"),
      },
    ];
  });
</script>

{#snippet cells(usage: Usage)}
  <td>{usage.cycles ? number(usage.cycles) : "—"}</td>
  <td>{longTokens(usage.input)}</td>
  <td>{longTokens(usage.output)}</td>
  <td>{longTokens(usage.cache_read)}</td>
  <td>{longTokens(usage.cache_write)}</td>
  <td>{cacheHit(usage)}</td>
  <td class="cost">{cents(usage.cost)}</td>
{/snippet}

<div class="page">
  <div class="head">
    <h1>{T("Расход", "Usage")}{project ? ` — ${projectName(project)}` : ""}</h1>
    {#if project}<Button variant="link" class="all" onclick={() => ui.select(null)}>{T("Все проекты", "All projects")}</Button>{/if}
    {#if report.data}<span class="at">{T("обновлено в ", "updated at ")}{clock(report.at)}</span>{/if}
  </div>

  {#if subscriptions}
    <section>
      <h2>{T("Лимиты", "Limits")}</h2>
      <ProviderCards {subscriptions} efficiency={windowEfficiency} />
    </section>
  {/if}

  <section>
    <div class="head">
      <h2>{T("Расход токенов", "Token usage")}</h2>
      <span class="period">
        <Segments label={T("Период", "Period")} value={period} onchange={choose} options={[
          { value: "week", label: T("Эта неделя", "This week") }, { value: "month", label: T("30 дней", "30 days") }, { value: "all", label: T("Всё время", "All time") },
        ]} />
      </span>
    </div>
    <div class="tiles">
      {#each tiles as { label, value, text, title } (label)}
        <div {title}><span class="label">{label}</span><span class="value">{value}</span><span class="text">{text}</span></div>
      {/each}
    </div>
    {#if report.error}<p class="error" role="alert">{T("Не удалось получить расход: ", "Could not get the usage: ")}{report.error}</p>{/if}
    <DataTable columns={usageColumns()} left={2} card cell="7px 12px" dim={report.busy && !!report.data}>
      {#each rows as row, index (row.project)}
        {const open = $derived(isOpen(row.project, index))}
        <tr class="project">
          <td><button type="button" aria-expanded={open} onclick={() => chosen.set(row.project, !open)}><i class={{ open }}>›</i>{row.name || row.project}</button></td>
          <td>{projectModels(row.tasks)}</td>
          {@render cells(sum(row.tasks))}
        </tr>
        {#if open}
          {#each row.tasks as task, at (`${task.kind} ${task.id ?? at} ${task.model}`)}
            <tr class={["task", task.kind === "reviewer" && "reviewer"]}><td>{task.label || task.id}</td><td>{modelName(task.model)}</td>{@render cells(task)}</tr>
          {/each}
        {/if}
      {:else}
        {#if report.data || !report.error}
          <tr><td class="empty" colspan="9">{report.data ? T("Нет расхода за период", "No usage in this period") : T("Загрузка…", "Loading…")}</td></tr>
        {/if}
      {/each}
      {#if rows.length}
        <tr class="total"><td>{T("Итого", "Total")}</td><td></td>{@render cells({ ...sum(rows.flatMap((row) => row.tasks)), cost: totals?.cost ?? null })}</tr>
      {/if}
    </DataTable>
    <p class="note">
      {T("Учитываются сессии задачи, их сабагенты и ревьюер opencode. «Циклы» — сколько раз модель получила весь контекст сессии и ответила; у ревьюера это шаги opencode. Цена — оценка по тарифам API с учётом модели и кэша: на подписке вы платите не за токены, поэтому важнее лимиты выше. Свои тарифы — ",
        "Counts the task's sessions, their subagents and the opencode reviewer. “Cycles” is how many times the model got the whole session context and answered; for the reviewer these are opencode steps. Cost is an estimate at API prices by model and cache: on a subscription you do not pay per token, so the limits above matter more. Your own prices: ")}<code>prices</code>{T(" в ", " in ")}<code>~/.takt/config.json</code>.{unpricedText(report.data?.unpriced ?? [])}
    </p>
  </section>
</div>

<style>
  .page { display: flex; flex-direction: column; gap: 22px; max-width: 1400px; margin: 0 auto; line-height: normal; }
  section { display: flex; flex-direction: column; gap: 10px; min-width: 0; }
  .head { display: flex; align-items: center; flex-wrap: wrap; gap: 12px 16px; }
  h1 { font-size: 20px; font-weight: 650; margin: 0; }
  h2 { font-size: 15px; font-weight: 650; margin: 0; }
  .head :global(.all) { font-size: 13px; font-weight: 400; color: var(--link); text-decoration: none; }
  .head :global(.all:hover) { text-decoration: underline; }
  .at { font-size: 12.5px; color: var(--muted); margin-left: auto; }
  .period { margin-left: auto; }
  .tiles { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 12px; }
  @media (max-width: 1100px) { .tiles { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
  .tiles div { background: var(--surface); border-radius: 12px; padding: 12px 16px; display: flex; flex-direction: column; gap: 2px; }
  .label { font-size: 12.5px; color: var(--muted); }
  .value { font-size: 20px; font-weight: 650; font-variant-numeric: tabular-nums; }
  .text { font-size: 12px; color: var(--faint); }
  .error { color: var(--w-fail); font-size: 13.5px; margin: 0; }
  td:nth-child(2) { color: var(--ink-2); }
  tr td.cost { font-weight: 600; }
  .project { background: var(--u-proj); }
  .project td, .total td { font-weight: 650; }
  .project button { font: inherit; text-align: start; color: inherit; background: none; border: 0; padding: 0; cursor: pointer; }
  .project i { font-style: normal; display: inline-block; width: 10px; margin-right: 6px; transition: transform .15s; }
  .project i.open { transform: rotate(90deg); }
  .task td:first-child { padding-left: 30px; font-weight: 500; }
  .reviewer td:first-child, .total td:first-child, .empty { color: var(--muted); }
  .note { color: var(--muted); font-size: 13px; line-height: 1.5; margin: 0; max-width: 900px; }
</style>
