<script lang="ts">
  import DataTable, { type Column } from "../../kit/DataTable.svelte";
  import { finite } from "../../lib/format.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { projectName } from "../../lib/tasks.ts";
  import type { Project, Stats } from "../../lib/types.ts";
  import { decimal, hours } from "./stats.ts";

  /** The tasks of the last 30 days, a row for each project that had some. */
  let { projects }: { projects: Project[] } = $props();
  const rows = $derived(
    projects.flatMap((project) => (project.stats?.tasks ? [{ key: project.key, name: projectName(project), stats: project.stats }] : []))
      .sort((a, b) => b.stats.tasks - a.stats.tasks),
  );

  const columns = $derived<Column[]>([
    { label: T("Проект", "Project") }, { label: T("Задач", "Tasks") }, { label: T("Выполнено", "Done") }, { label: T("Снято", "Cancelled") }, { label: T("Идут", "Running") },
    { label: T("Уходили к вам", "Needed you"), title: T("Сколько задач хоть раз уходили к человеку; причины — при наведении", "How many tasks went to a human at least once; the reasons on hover") },
    { label: T("До готовности", "Lead time"), title: T("От постановки до готовности, медиана; в скобках — 90% задач", "From queued to done, the median; in brackets, 90% of tasks") },
    { label: T("Раунды ревью", "Review rounds"), title: T("Раундов ревью до одобрения в среднем", "Review rounds before approval on average") },
    { label: T("Цена задачи", "Task cost"), title: T("Медиана цены выполненной задачи", "The median cost of a done task") },
    { label: T("Всего", "Total") },
  ]);

  const asked = ({ human, tasks }: Stats) => (human?.tasks ? T(`${human.tasks} из ${tasks}`, `${human.tasks} of ${tasks}`) + ` · ${Math.floor((human.tasks * 100) / tasks)}%` : "—");
  const reasons = ({ human }: Stats) =>
    human?.tasks ? T(`Всего ${human.times} раз: `, `${human.times} times in all: `) + (human.codes ?? []).map(({ n, label }) => `${n} — ${label}`).join(" · ") : T("ни разу", "never");
  const all = (cost: number) => "$" + cost.toFixed(cost >= 100 ? 0 : 2);
</script>

{#if rows.length}
  <section aria-labelledby="by-project">
    <h2 id="by-project">{T("По проектам", "By project")} <span>{T("· задачи за 30 дней", "· tasks of the last 30 days")}</span></h2>
    <DataTable {columns} card cell="8px 12px">
      {#each rows as { key, name, stats } (key)}
        <tr>
          <td class="name">{name}</td>
          <td>{stats.tasks}</td>
          <td>{finite(stats.finished)}</td>
          <td class={stats.cancelled ? "bad" : "none"}>{stats.cancelled || "—"}</td>
          <td>{finite(stats.active)}</td>
          <td title={reasons(stats)} class={{ often: finite(stats.human?.tasks) / stats.tasks > 0.3 }}>{asked(stats)}</td>
          <td>{stats.hours?.tasks ? `${hours(stats.hours.median)} (${hours(stats.hours.p90)})` : "—"}</td>
          <td>{stats.rounds?.average == null ? "—" : decimal(stats.rounds.average)}</td>
          <td>{stats.cost?.median == null ? "—" : "$" + stats.cost.median.toFixed(2)}</td>
          <td class="total">{all(finite(stats.cost?.total))}</td>
        </tr>
      {/each}
    </DataTable>
  </section>
{/if}

<style>
  section { display: flex; flex-direction: column; gap: 10px; }
  h2 { margin: 0; font-size: 15px; font-weight: 650; }
  h2 span { font-weight: 500; font-size: 13px; color: var(--faint); }
  .name { font-weight: 650; }
  .total { font-weight: 600; }
  .bad { color: var(--fail-ring); }
  .none { color: var(--faint); }
  .often { color: var(--w-wait); }
</style>
