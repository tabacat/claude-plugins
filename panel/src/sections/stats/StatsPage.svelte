<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import DataTable, { type Column } from "../../kit/DataTable.svelte";
  import Icon from "../../kit/Icon.svelte";
  import Segments from "../../kit/Segments.svelte";
  import { cacheHit, cacheShare, finite, number } from "../../lib/format.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { Polled } from "../../lib/polled.svelte.ts";
  import { readText, writeText } from "../../lib/storage.ts";
  import { findProject, projectName } from "../../lib/tasks.ts";
  import Chart from "./Chart.svelte";
  import ProjectsTable from "./ProjectsTable.svelte";
  import StagesCard from "./StagesCard.svelte";
  import { compact, dayLong, PERIODS, total, totals, usd, type DailyReport, type Period, type Role, type Series } from "./stats.ts";

  const STORED = "aiflow.statsDays";

  const { api, store, ui } = getPanel();
  let period = $state<Period>(PERIODS.find((days) => String(days) === readText(STORED)) ?? 7);
  /** A project that is gone counts as all projects. */
  const project = $derived(ui.project ? findProject(store.state, ui.project) : undefined);
  const report = new Polled<DailyReport>(api, () => (ui.tab === "stats" && store.state ? `/api/daily?days=${period}&project=${encodeURIComponent(project?.key ?? "")}` : null));

  const rows = $derived(report.data?.rows ?? []);
  const dates = $derived(rows.map((row) => row.date));
  /** The answer that is shown can still be for the period before. */
  const days = $derived(report.data?.days || period);
  const sums = $derived(totals(rows));
  const projects = $derived(project ? [project] : store.state?.projects ?? []);

  function choose(value: string): void {
    period = PERIODS.find((days) => String(days) === value)!;
    writeText(STORED, value);
  }

  const claude = $derived<Series>({ key: "cache_claude", name: "Claude", color: "var(--role-planner)" });
  const ROLES = $derived<(Series & { key: Role })[]>([
    { key: "planner", name: T("Планировщик", "Planner"), color: "var(--role-planner)" },
    { key: "designer", name: T("Дизайнер", "Designer"), color: "var(--role-designer)" },
    { key: "worker", name: T("Исполнитель", "Worker"), color: "var(--role-worker)" },
    { key: "reviewer", name: T("Ревьюер", "Reviewer"), color: "var(--role-reviewer)" },
    { key: "coordinator", name: T("Координатор", "Coordinator"), color: "var(--role-coordinator)" },
  ]);
  /** The coordinator belongs to no task. */
  const taskRoles = $derived(ROLES.filter(({ key }) => key !== "coordinator"));
  const TASKS = $derived<Series[]>([
    { key: "created", name: T("Поставлено", "Given"), color: "var(--role-planner)" },
    { key: "finished", name: T("Закончено", "Finished"), color: "var(--hook-ok)" },
    { key: "cancelled", name: T("Снято", "Cancelled"), color: "var(--fail-ring)" },
  ]);
  const CACHE = $derived<Series[]>([claude, { key: "cache_reviewer", name: T("Ревьюер", "Reviewer"), color: "var(--role-reviewer)" }]);
  const LINES = $derived<Series[]>([
    { key: "added", name: T("Добавлено", "Added"), color: "var(--hook-ok)" },
    { key: "deleted", name: T("Удалено", "Deleted"), color: "var(--fail-ring)" },
  ]);

  interface Tile {
    label: string;
    value: string;
    text: string;
    title?: string;
    tone?: "good" | "bad";
  }
  const tiles = $derived<Tile[]>([
    {
      label: T(`Цена за ${days} дн.`, `Cost over ${days} days`), value: usd(sums.cost),
      text: sums.workingDays ? T(`в среднем ${usd(sums.cost / sums.workingDays)} в рабочий день`, `${usd(sums.cost / sums.workingDays)} per working day on average`) : "",
      title: T("Оценка по тарифам API; на подписке не платится", "An estimate at API prices; not paid on a subscription"),
    },
    { label: T("Токенов", "Tokens"), value: compact(sums.tokens), text: T("вход + выход + запись в кэш", "input + output + cache write"), title: T("Без чтения из кэша", "Without cache reads") },
    {
      label: T("Попадание в кэш", "Cache hit rate"), value: sums.cache, text: `Claude ${sums.cacheClaude} · ${T("ревьюер", "reviewer")} ${sums.cacheReviewer}`,
      title: T("Доля входа из кэша: чтение / (вход + чтение + запись)", "Share of input from the cache: read / (input + read + write)"),
    },
    { label: T("Задач поставлено", "Tasks given"), value: String(sums.created), text: T("без вопросов и обсуждений", "without questions and discussions") },
    {
      label: T("Закончено", "Finished"), value: String(sums.finished), text: sums.cancelled ? T(`ещё снято: ${sums.cancelled}`, `cancelled too: ${sums.cancelled}`) : T("ни одной не сняли", "none cancelled"),
      title: T("Смержено или выполнено", "Merged or done"), tone: sums.cancelled ? "bad" : "good",
    },
    {
      label: T("Строки кода", "Lines of code"), value: `+${compact(sums.added)} / −${compact(sums.deleted)}`, text: T(`смержено PR: ${sums.prs}`, `merged PRs: ${sums.prs}`),
      title: T("Из смерженных PR задач", "From the merged PRs of tasks"),
    },
  ]);

  const columns = $derived<Column[]>([
    T("День", "Day"), ...TASKS.map(({ name }) => name), ...ROLES.map(({ name }) => `${name}, $`), T("Цена, $", "Cost, $"), T("Токены", "Tokens"), T("Кэш, %", "Cache hit %"),
    T("Кэш Claude, %", "Claude cache hit %"), T("Кэш ревьюера, %", "Reviewer cache hit %"), T("Строк +", "Lines +"), T("Строк −", "Lines −"),
  ].map((label) => ({ label })));

  const percent = (value: number | null) => (value === null ? "—" : Math.round(value) + "%");
</script>

<div class="page">
  <div class="head">
    <h1>{project ? T("Статистика — ", "Statistics — ") + projectName(project) : T("Статистика", "Statistics")}</h1>
    {#if project}<Button variant="link" class="all" onclick={() => ui.select(null)}>{T("Все проекты", "All projects")}</Button>{/if}
    <span class="period">
      <Segments label={T("Период", "Period")} value={String(period)} onchange={choose}
        options={[{ value: "7", label: T("Эта неделя", "This week") }, { value: "30", label: T("30 дней", "30 days") }, { value: "90", label: T("90 дней", "90 days") }]} />
    </span>
  </div>

  <div class="tiles">
    {#each tiles as { label, value, text, title, tone } (label)}
      <div {title}><span class="label">{label}</span><span class="value">{value}</span><span class={["text", tone]}>{text}</span></div>
    {/each}
  </div>

  <div class={["charts", report.busy && report.data && "dim"]}>
    <div class="row wide">
      <Chart title={T("Задачи по дням", "Tasks by day")} note={T(`последние ${days} дней`, `last ${days} days`)} series={TASKS} days={dates}
        values={rows.map((row) => [row.created, row.finished, row.cancelled])} height={170} flat beside format={(value) => String(value ?? 0)} short={String} />
      <StagesCard {projects} />
    </div>
    <div class="row three">
      <Chart title={T("Цена по дням", "Cost by day")} note="$" series={ROLES} days={dates} values={rows.map((row) => ROLES.map(({ key }) => finite(row.cost?.[key])))} stacked
        format={(value) => usd(value ?? 0)} short={(value) => "$" + compact(value)} />
      <Chart title={T("Токены по дням", "Tokens by day")} series={ROLES} days={dates} values={rows.map((row) => ROLES.map(({ key }) => finite(row.tokens?.[key])))} stacked
        format={(value) => compact(value ?? 0)} short={compact} />
      <Chart title={T("Токены на задачу", "Tokens per task")} note={T("закончившиеся в этот день", "finished that day")} series={taskRoles} days={dates}
        values={rows.map((row) => taskRoles.map(({ key }) => (row.finished > 0 ? finite(row.finished_tokens?.[key]) / row.finished : 0)))} stacked
        format={(value) => compact(value ?? 0)} short={compact} extra={(day) => ({ value: String(finite(rows[day]?.finished)), name: T("задач закончено", "tasks finished") })} />
    </div>
    <div class="row two">
      <Chart title={T("Попадание в кэш по дням", "Cache hit rate by day")} note="%" series={CACHE} days={dates}
        values={rows.map((row) => [cacheShare(row.cache_claude), cacheShare(row.cache_reviewer)])} max={100} beside format={percent} short={(value) => String(Math.round(value))} />
      <Chart title={T("Строки кода по дням", "Lines of code by day")} note={T("в смерженных PR", "in merged PRs")} series={LINES} days={dates}
        values={rows.map((row) => [finite(row.lines?.added), finite(row.lines?.deleted)])} beside format={number} short={compact} />
    </div>
  </div>

  <ProjectsTable {projects} />

  <details>
    <summary><i><Icon name="chevron" size={10} /></i>{T("Таблица по дням", "Table by day")}<span>{T(`· ${days} дн.`, `· ${days} days`)}</span></summary>
    <div class="days">
      <DataTable {columns} card>
        {#each rows.toReversed() as row (row.date)}
          <tr>
            <td>{dayLong(row.date)}</td>
            <td>{finite(row.created)}</td>
            <td>{finite(row.finished)}</td>
            <td>{finite(row.cancelled)}</td>
            {#each ROLES as { key } (key)}<td>{finite(row.cost?.[key]).toFixed(2)}</td>{/each}
            <td><b>{total(row.cost).toFixed(2)}</b></td>
            <td>{number(total(row.tokens))}</td>
            <td>{cacheHit(row.cache)}</td>
            <td>{cacheHit(row.cache_claude)}</td>
            <td>{cacheHit(row.cache_reviewer)}</td>
            <td>{number(row.lines?.added)}</td>
            <td>{number(row.lines?.deleted)}</td>
          </tr>
        {/each}
      </DataTable>
    </div>
  </details>

  <p class="note">
    {#if report.error}<span class="error" role="alert">{T("Не удалось получить статистику: ", "Could not get the statistics: ")}{report.error}</span>{" "}{/if}
    {T("Цена — оценка по тарифам API Anthropic для сессий Claude и цена от самого opencode для ревьюера; на подписке вы платите не за токены. Дни — по местному времени. Задачи без вопросов и обсуждений; «закончено» — смержено или выполнено. Время на шаг — медиана по задачам, которые в нём были. За другой срок по одному проекту — ",
      "Cost is an estimate at Anthropic API prices for Claude sessions and opencode's own price for the reviewer; on a subscription you do not pay per token. Days are in local time. Tasks without questions and discussions; “finished” is merged or done. Time per stage is the median over the tasks that were in it. For another period of one project: ")}<code>aiflow stats --days N</code>.{#if report.data?.unpriced?.length}{T(" Без цены: ", " No price for: ")}{report.data.unpriced.join(", ")}.{/if}
  </p>
</div>

<style>
  .page { display: flex; flex-direction: column; gap: 22px; max-width: 1400px; margin: 0 auto 36px; }
  .head { display: flex; align-items: center; gap: 16px; flex-wrap: wrap; }
  h1 { margin: 0; font-size: 20px; font-weight: 650; }
  .head :global(.all) { font-size: 13px; font-weight: 400; color: var(--link); text-decoration: none; }
  .head :global(.all:hover) { text-decoration: underline; }
  .period { margin-left: auto; }
  .period :global(button) { line-height: 1; }
  .tiles { display: grid; grid-template-columns: repeat(6, minmax(0, 1fr)); gap: 12px; }
  .tiles div { background: var(--surface); border-radius: 12px; padding: 12px 16px; display: flex; flex-direction: column; gap: 2px; min-width: 0; }
  .label { font-size: 12.5px; color: var(--muted); }
  .value { font-size: 22px; font-weight: 650; font-variant-numeric: tabular-nums; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .text { font-size: 12px; color: var(--faint); min-height: 1em; }
  .text.bad { color: var(--fail-ring); }
  .text.good { color: var(--stat-good); }
  .charts { display: flex; flex-direction: column; gap: 12px; transition: opacity .15s; }
  .dim { opacity: .55; }
  .row { display: grid; gap: 12px; }
  .wide { grid-template-columns: minmax(0, 3fr) minmax(0, 2fr); }
  .three { grid-template-columns: repeat(3, minmax(0, 1fr)); }
  .two { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  details { background: var(--surface); border-radius: 12px; }
  summary { list-style: none; display: flex; align-items: center; gap: 8px; padding: 12px 16px; font-size: 13.5px; font-weight: 600; cursor: pointer; }
  summary::-webkit-details-marker { display: none; }
  summary i { display: flex; transition: transform .15s; }
  details[open] summary i { transform: rotate(90deg); }
  summary span { font-weight: 400; color: var(--faint); }
  .days { padding: 0 8px 8px; }
  .days :global(table :is(th, td)) { font-size: 13px; }
  .note { margin: 0; font-size: 13px; line-height: 1.5; color: var(--muted); max-width: 900px; }
  .note code { font-size: 12px; background: var(--surface-2); border-radius: 4px; padding: 1px 5px; }
  .error { color: var(--fail-ring); }
  @media (max-width: 1500px) { .tiles { grid-template-columns: repeat(3, minmax(0, 1fr)); } }
  @media (max-width: 1100px) { .wide, .three, .two { grid-template-columns: minmax(0, 1fr); } }
</style>
