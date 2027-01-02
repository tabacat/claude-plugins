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
  import AgentsRow from "./AgentsRow.svelte";
  import Chart from "./Chart.svelte";
  import LimitEfficiency, { type LimitEfficiencyData } from "./LimitEfficiency.svelte";
  import ModelsRow from "./ModelsRow.svelte";
  import PluginAgentsRow from "./PluginAgentsRow.svelte";
  import ProjectsTable from "./ProjectsTable.svelte";
  import StagesCard from "./StagesCard.svelte";
  import { allTokens, compact, dayLong, duration, EVERY_ROLE, PERIODS, total, totals, unsplit, usd, type DailyReport, type DailyRow, type LineKind, type Period, type Role, type Series } from "./stats.ts";
  import Tiles, { type Tile } from "./Tiles.svelte";

  const STORED = "takt.statsDays";
  const STORED_ROLES = "takt.statsRoles";

  const { api, store, ui } = getPanel();
  let period = $state<Period>(PERIODS.find((days) => String(days) === readText(STORED)) ?? 7);
  /** A project that is gone counts as all projects. */
  const project = $derived(ui.project ? findProject(store.state, ui.project) : undefined);
  const report = new Polled<DailyReport>(api, () => (ui.isTabVisible("stats") && store.state ? `/api/daily?days=${period}&project=${encodeURIComponent(project?.key ?? "")}` : null));
  const efficiency = new Polled<LimitEfficiencyData>(api, () => (ui.isTabVisible("stats") && store.state ? `/api/limit_efficiency?days=${period}` : null));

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

  /** No stored value: all roles; an empty one: none. */
  const stored = readText(STORED_ROLES);
  let chosen = $state<Role[]>(stored === null ? EVERY_ROLE : EVERY_ROLE.filter((role) => stored.split(",").includes(role)));
  function chooseRoles(roles: Role[]): void {
    chosen = roles;
    writeText(STORED_ROLES, roles.join(","));
  }

  const spend = $derived(rows.map((row) => row.models ?? {}));
  const money = { unit: "$", tick: (value: number) => "$" + compact(value) };
  const tokenAxis = $derived({ unit: T("токенов", "tokens"), tick: compact });
  const counted = $derived({ unit: T("задач", "tasks"), tick: String, whole: true });

  const sessionsCache = $derived<Series>({ key: "cache_claude", name: T("Сессии", "Sessions"), color: "var(--role-planner)" });
  const ROLES = $derived<(Series & { key: Role })[]>([
    { key: "planner", name: T("Планировщик", "Planner"), color: "var(--role-planner)" },
    { key: "designer", name: T("Дизайнер", "Designer"), color: "var(--role-designer)" },
    { key: "worker", name: T("Исполнитель", "Worker"), color: "var(--role-worker)" },
    { key: "agent", name: T("Агент плагина", "Plugin agent"), color: "var(--role-agent)" },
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
  const CACHE = $derived<Series[]>([sessionsCache, { key: "cache_reviewer", name: T("Ревьюер", "Reviewer"), color: "var(--role-reviewer)" }]);
  const LINES = $derived<Series[]>([
    { key: "added", name: T("Добавлено", "Added"), color: "var(--hook-ok)" },
    { key: "deleted", name: T("Удалено", "Deleted"), color: "var(--fail-ring)" },
  ]);
  const KINDS = $derived<(Series & { key: LineKind })[]>([
    { key: "code", name: T("Код", "Code"), color: "var(--model-1)" },
    { key: "tests", name: T("Тесты", "Tests"), color: "var(--model-3)" },
    { key: "docs", name: T("Документация", "Docs"), color: "var(--model-4)" },
    { key: "other", name: T("Прочее", "Other"), color: "var(--model-rest)" },
  ]);
  /** All the added lines: the kinds, and the lines of the PRs without the split while there are any. */
  const ADDED = $derived<(Series & { value: (row: DailyRow) => number })[]>([
    ...KINDS.map((kind) => ({ ...kind, value: (row: DailyRow) => finite(row.lines?.kinds?.[kind.key]) })),
    ...(sums.unsplit ? [{ key: "unsplit", name: T("Без разбивки", "Not split"), color: "var(--line-strong)", value: unsplit }] : []),
  ]);
  /** The merged PRs, and the added lines by kind when there are any. */
  const linesText = $derived([
    T(`смержено PR: ${sums.prs}`, `merged PRs: ${sums.prs}`),
    ...(total(sums.kinds) ? KINDS.filter(({ key }) => key !== "other" || sums.kinds.other).map(({ key, name }) => `${name.toLowerCase()} ${compact(sums.kinds[key])}`) : []),
    ...(total(sums.kinds) && sums.unsplit ? [T(`без разбивки ${compact(sums.unsplit)}`, `not split ${compact(sums.unsplit)}`)] : []),
  ].join(" · "));

  /** The three roles with the most compactions. */
  const compactionsText = $derived(ROLES.filter(({ key }) => sums.compactions[key]).sort((a, b) => sums.compactions[b.key] - sums.compactions[a.key]).slice(0, 3)
    .map(({ key, name }) => `${name.toLowerCase()} ${sums.compactions[key]}`).join(" · "));
  const dailyWork = $derived(duration(sums.workMinutes / (sums.daysWithWork || 1)));

  const tiles = $derived<Tile[]>([
    {
      label: T(`Цена за ${days} дн.`, `Cost over ${days} days`), value: usd(sums.cost),
      text: sums.workingDays ? T(`в среднем ${usd(sums.cost / sums.workingDays)} в рабочий день`, `${usd(sums.cost / sums.workingDays)} per working day on average`) : "",
      title: T("Оценка по тарифам API; на подписке не платится", "An estimate at API prices; not paid on a subscription"),
    },
    { label: T("Всего токенов", "All tokens"), value: compact(sums.allTokens), text: T("вместе с чтением из кэша", "with cache reads") },
    { label: T("Без чтения кэша", "Without cache reads"), value: compact(sums.tokens), text: T("вход + выход + запись в кэш", "input + output + cache write") },
    {
      label: T("Попадание в кэш", "Cache hit rate"), value: sums.cache, text: `${T("сессии", "sessions")} ${sums.cacheClaude} · ${T("ревьюер", "reviewer")} ${sums.cacheReviewer}`,
      title: T("Доля входа из кэша: чтение / (вход + чтение + запись)", "Share of input from the cache: read / (input + read + write)"),
    },
    {
      label: T("Сжатия контекста", "Context compactions"), value: String(total(sums.compactions)), text: compactionsText,
      title: T("Сколько раз сжимался контекст сессий; сабагенты не в счёт", "How often the context of the sessions was compacted; subagents do not count"),
    },
    { label: T("Задач поставлено", "Tasks given"), value: String(sums.created), text: T("без вопросов и обсуждений", "without questions and discussions") },
    {
      label: T("Закончено", "Finished"), value: String(sums.finished), text: sums.cancelled ? T(`ещё снято: ${sums.cancelled}`, `cancelled too: ${sums.cancelled}`) : T("ни одной не сняли", "none cancelled"),
      title: T("Смержено или выполнено", "Merged or done"), tone: sums.cancelled ? "bad" : "good",
    },
    {
      label: T("Строки", "Lines"), value: `+${compact(sums.added)} / −${compact(sums.deleted)}`, text: linesText,
      title: T("Из смерженных PR задач; виды — для добавленных строк", "From the merged PRs of tasks; the kinds are of the added lines"),
    },
    {
      label: T("Агенты работали", "Agents worked"), value: duration(sums.workMinutes),
      text: sums.daysWithWork ? T(`в среднем ${dailyWork} в рабочий день`, `${dailyWork} per working day on average`) : "",
      title: T("Сумма по всем сессиям, без ожидания ваших ответов", "The sum over all sessions, without waiting for your answers"),
    },
    {
      label: T("Обращения к вам", "Calls to you"), value: String(sums.humanCalls), text: T("без одобрения планов", "without plan approvals"),
      title: T("Сколько раз задача остановилась и ждала вас", "How often a task stopped and waited for you"),
    },
  ]);

  const columns = $derived<Column[]>([
    T("День", "Day"), ...TASKS.map(({ name }) => name), ...ROLES.map(({ name }) => `${name}, $`), T("Цена, $", "Cost, $"), T("Всего токенов", "All tokens"), T("Без чтения кэша", "Without cache reads"), T("Кэш, %", "Cache hit %"),
    T("Кэш сессий, %", "Session cache hit %"), T("Кэш ревьюера, %", "Reviewer cache hit %"),
    T("Сжатия контекста", "Context compactions"), T("Работа агентов, ч", "Agents worked, h"), T("Обращения к вам", "Calls to you"), T("Строк +", "Lines +"), T("Строк −", "Lines −"),
    ...ADDED.map(({ name }) => `${name}, +`),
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

  <Tiles {tiles} />

  <div class={["charts", report.busy && report.data && "dim"]}>
    <div class="row wide">
      <Chart title={T("Задачи по дням", "Tasks by day")} note={T(`последние ${days} дней`, `last ${days} days`)} series={TASKS} days={dates}
        values={rows.map((row) => [row.created, row.finished, row.cancelled])} height={170} flat beside axis={counted} format={(value) => String(value ?? 0)} short={String} />
      <StagesCard {projects} />
    </div>
    <h2>{T("По ролям", "By role")}</h2>
    <div class="row three">
      <Chart title={T("Цена по ролям", "Cost by role")} series={ROLES} days={dates} values={rows.map((row) => ROLES.map(({ key }) => finite(row.cost?.[key])))} stacked
        axis={money} format={(value) => usd(value ?? 0)} short={(value) => "$" + compact(value)} />
      <Chart title={T("Токены по ролям", "Tokens by role")} note={T("без чтения кэша", "without cache reads")} series={ROLES} days={dates}
        values={rows.map((row) => ROLES.map(({ key }) => finite(row.tokens?.[key])))} stacked axis={tokenAxis} format={(value) => compact(value ?? 0)} short={compact} />
      <Chart title={T("Токены на задачу", "Tokens per task")} note={T("закончившиеся в этот день", "finished that day")} series={taskRoles} days={dates}
        values={rows.map((row) => taskRoles.map(({ key }) => (row.finished > 0 ? finite(row.finished_tokens?.[key]) / row.finished : 0)))} stacked
        axis={tokenAxis} format={(value) => compact(value ?? 0)} short={compact} extra={(day) => ({ value: String(finite(rows[day]?.finished)), name: T("задач закончено", "tasks finished") })} />
    </div>
    <PluginAgentsRow days={dates} spend={rows.map((row) => row.agents ?? {})} pluginName={(id) => store.state?.app_plugins?.find((plugin) => plugin.id === id)?.name ?? id} />
    <ModelsRow days={dates} {spend} tasks={report.data?.finished_tasks ?? []} roles={ROLES} {chosen} onchange={chooseRoles} />
    <AgentsRow days={dates} activity={rows} roles={ROLES} />
    <div class="row three">
      <Chart title={T("Попадание в кэш по дням", "Cache hit rate by day")} series={CACHE} days={dates}
        values={rows.map((row) => [cacheShare(row.cache_claude), cacheShare(row.cache_reviewer)])} max={100} beside axis={{ unit: "%", tick: String }} format={percent} short={(value) => String(Math.round(value))} />
      <Chart title={T("Строки кода по дням", "Lines of code by day")} note={T("в смерженных PR", "in merged PRs")} series={LINES} days={dates}
        values={rows.map((row) => [finite(row.lines?.added), finite(row.lines?.deleted)])} beside axis={{ unit: T("строк", "lines"), tick: compact, whole: true }} format={number} short={compact} />
      <Chart title={T("Добавлено строк по видам", "Lines added by kind")} series={ADDED} days={dates}
        values={rows.map((row) => ADDED.map(({ value }) => value(row)))} stacked beside axis={{ unit: T("строк", "lines"), tick: compact, whole: true }} format={number} short={compact} />
    </div>
  </div>

  <ProjectsTable {projects} />

  <LimitEfficiency data={efficiency.data} loading={efficiency.busy} error={efficiency.error} />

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
            <td>{number(allTokens(row))}</td>
            <td>{number(total(row.tokens))}</td>
            <td>{cacheHit(row.cache)}</td>
            <td>{cacheHit(row.cache_claude)}</td>
            <td>{cacheHit(row.cache_reviewer)}</td>
            <td>{total(row.compactions)}</td>
            <td>{(total(row.work_minutes) / 60).toFixed(1)}</td>
            <td>{finite(row.human_calls)}</td>
            <td>{number(row.lines?.added)}</td>
            <td>{number(row.lines?.deleted)}</td>
            {#each ADDED as { key, value } (key)}<td>{number(value(row))}</td>{/each}
          </tr>
        {/each}
      </DataTable>
    </div>
  </details>

  <p class="note">
    {#if report.error}<span class="error" role="alert">{T("Не удалось получить статистику: ", "Could not get the statistics: ")}{report.error}</span>{" "}{/if}
    {T("Цена — оценка по тарифам API для сессий и цена от самого opencode для ревьюера; на подписке вы платите не за токены. Дни — по местному времени. Задачи без вопросов и обсуждений; «закончено» — смержено или выполнено. Время на шаг — медиана по задачам, которые в нём были. В блоке «По моделям» задача относится к модели, которая написала в выбранных ролях больше всего (сабагенты не в счёт), а её число — все токены задачи в этих ролях. Время работы — ходы сессий без ожидания ваших ответов, сумма по всем агентам; ход относится ко дню, в который начался. За другой срок по одному проекту —",
      "Cost is an estimate at API prices for sessions and opencode's own price for the reviewer; on a subscription you do not pay per token. Days are in local time. Tasks without questions and discussions; “finished” is merged or done. Time per stage is the median over the tasks that were in it. In “By model” a task belongs to the model that wrote the most in the chosen roles (subagents do not count), and its number is all the tokens of the task in these roles. Working time is the turns of the sessions without waiting for your answers, summed over all agents; a turn belongs to the day it started. For another period of one project:")}<code>takt stats --days N</code>.{#if report.data?.unpriced?.length}{T(" Без цены: ", " No price for: ")}{report.data.unpriced.join(", ")}.{/if}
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
  h2 { margin: 4px 0 -4px; font-size: 15px; font-weight: 650; }
  .charts { display: flex; flex-direction: column; gap: 12px; transition: opacity .15s; }
  .dim { opacity: .55; }
  .row { display: grid; gap: 12px; }
  .wide { grid-template-columns: minmax(0, 3fr) minmax(0, 2fr); }
  .three { grid-template-columns: repeat(3, minmax(0, 1fr)); }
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
  @media (max-width: 1100px) { .wide, .three { grid-template-columns: minmax(0, 1fr); } }
</style>
