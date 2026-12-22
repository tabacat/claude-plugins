<script lang="ts">
  import { SvelteSet } from "svelte/reactivity";
  import DataTable from "../../kit/DataTable.svelte";
  import { cacheHit, money, number, shortModel } from "../../lib/format.ts";
  import { pl, T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { readJson, writeJson } from "../../lib/storage.ts";
  import type { Usage } from "../../lib/types.ts";
  import { usageColumns } from "./columns.ts";
  import { serverUsage, unpricedText, type ModelRow } from "./usage.ts";

  const STORED = "aiflow.usageClosed";

  const { store, ui } = getPanel();
  const usage = $derived(store.state && serverUsage(store.state, ui.projectSort));

  const saved = readJson(STORED);
  const closed = new SvelteSet<string>(Array.isArray(saved) ? saved.map(String) : []);
  function toggle(key: string): void {
    if (!closed.delete(key)) closed.add(key);
    writeJson(STORED, [...closed]);
  }
</script>

{#snippet cells(usage: Usage)}
  <td>{usage.cycles ? number(usage.cycles) : "—"}</td>
  <td>{number(usage.input)}</td>
  <td>{number(usage.output)}</td>
  <td>{number(usage.cache_read)}</td>
  <td>{number(usage.cache_write)}</td>
  <td>{cacheHit(usage)}</td>
  <td class="cost">{money(usage.cost)}</td>
{/snippet}

{#snippet models(name: string, rows: ModelRow[], kind: string)}
  {#each rows as { model, usage }, index (model)}
    <tr class={kind}><td>{index ? "" : name}</td><td>{shortModel(model)}</td>{@render cells(usage)}</tr>
  {/each}
{/snippet}

{#if usage && !usage.projects.length}
  <p class="empty">{T("Расхода токенов пока нет.", "No token usage yet.")}</p>
{:else if usage}
  <section>
    <h2>{T("Расход токенов", "Token usage")}</h2>
    <DataTable columns={usageColumns()} left={2}>
      {#each usage.projects as project (project.key)}
        {const open = $derived(!closed.has(project.key))}
        <tr class="project">
          <td><button type="button" aria-expanded={open} onclick={() => toggle(project.key)}><i class={{ open }}>▸</i> {project.name}</button></td>
          <td>{T("задач", pl(project.tasks.length, "task", "tasks"))}: {project.tasks.length}</td>
          {@render cells(project.total)}
        </tr>
        {#if open}
          {@render models(T("по моделям", "by model"), project.byModel, "task sum")}
          {@render models(T("координатор (чат «Дать задачу»)", "coordinator (“Give a task” chat)"), project.coordinator, "task")}
          {#each project.tasks as task (task.id)}{@render models(task.id, task.rows, "task")}{/each}
        {/if}
      {/each}
      {#if usage.total}
        <tr class="sum"><td>{T("Всего", "Total")}</td><td></td>{@render cells(usage.total)}</tr>
        {@render models(T("по моделям", "by model"), usage.byModel, "sum")}
      {/if}
    </DataTable>
    <p class="note">
      {T("Учитываются сессии задачи и их сабагенты; ревьюер opencode сюда не входит. «Циклы» — сколько раз модель получила весь контекст сессии и ответила (текстом или вызовами инструментов); у ревьюера это шаги opencode. У задач, законченных до версии 0.2.124, циклов нет. «Токены» на доске — вход + выход + запись в кэш. Цена — оценка по тарифам API Anthropic с учётом модели и кэша (чтение из кэша дешевле входа, запись дороже): на подписке вы платите не за токены. Свои тарифы — ",
        "Counts the task's sessions and their subagents; the opencode reviewer is not included. “Cycles” is how many times the model got the whole session context and answered (with text or tool calls); for the reviewer these are opencode steps. Tasks finished before version 0.2.124 have no cycles. “Tokens” on the board are input + output + cache write. Cost is an estimate at Anthropic API prices, by model and cache (cache reads cost less than input, cache writes more): on a subscription you do not pay per token. Your own prices: ")}<code>prices</code>{T(" в ", " in ")}<code>~/.aiflow/config.json</code>.{unpricedText(usage.unpriced)}
    </p>
  </section>
{/if}

<style>
  section { margin-bottom: 36px; }
  .empty { color: var(--muted); margin: 0; }
  h2 { font-size: 15px; font-weight: 650; margin: 0 0 10px; }
  .cost { font-weight: 600; }
  .project td, .sum td { font-weight: 650; }
  .project { background: color-mix(in srgb, var(--rule) 35%, transparent); }
  .project button { font: inherit; color: inherit; background: none; border: 0; padding: 0; cursor: pointer; }
  .project i { font-style: normal; display: inline-block; width: 1em; transition: transform .15s; }
  .project i.open { transform: rotate(90deg); }
  .task td:first-child { padding-left: 26px; font-weight: 500; }
  .sum td:first-child { color: var(--muted); }
  .note { color: var(--muted); font-size: 13px; margin: 8px 0 0; max-width: 760px; }
</style>
