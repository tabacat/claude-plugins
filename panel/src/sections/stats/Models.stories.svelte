<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { T } from "../../lib/lang.svelte.ts";
  import RoleChart from "./RoleChart.svelte";
  import { byRole, compact, REST, usd, type ModelUse, type Role, type Series } from "./stats.ts";
  import Tiles, { type Tile } from "./Tiles.svelte";

  // A draft with example numbers: the models inside the roles, the axis of the charts, two tiles of tokens.
  const { Story } = defineMeta({ title: "Sections/Statistics by model" });

  const ROLES = (): (Series & { key: Role })[] => [
    { key: "planner", name: T("Планировщик", "Planner"), color: "var(--role-planner)" },
    { key: "designer", name: T("Дизайнер", "Designer"), color: "var(--role-designer)" },
    { key: "worker", name: T("Исполнитель", "Worker"), color: "var(--role-worker)" },
    { key: "reviewer", name: T("Ревьюер", "Reviewer"), color: "var(--role-reviewer)" },
  ];
  const MODELS = [
    ["claude-opus-5-6", "claude-opus-5-5"],
    ["claude-opus-5-6"],
    ["claude-opus-5-6", "claude-opus-5-5", "claude-sonnet-5-5", REST],
    ["deepseek-v4.1-flash", "glm-5"],
  ];
  const use = (role: Role, model: string, tasks: number, tokens: number, all_tokens: number, cost: number): ModelUse => ({ role, model, tasks, tokens, all_tokens, cost });
  const USES = byRole([
    use("planner", "claude-opus-5-6", 9, 96_000, 1_900_000, 1.32),
    use("planner", "claude-opus-5-5", 21, 118_000, 2_400_000, 1.61),
    use("designer", "claude-opus-5-6", 3, 140_000, 3_100_000, 2.05),
    use("worker", "claude-opus-5-6", 14, 212_000, 5_100_000, 3.1),
    use("worker", "claude-opus-5-5", 26, 268_000, 6_900_000, 3.95),
    use("worker", "claude-sonnet-5-5", 8, 231_000, 6_200_000, 1.74),
    use("reviewer", "deepseek-v4.1-flash", 38, 74_000, 620_000, 0.02),
    use("reviewer", "glm-5", 7, 61_000, 540_000, 0.09),
  ], ["planner", "designer", "worker", "reviewer"]);

  const daysOf = (count: number) => Array.from({ length: count }, (_, index) => new Date(Date.UTC(2026, 11, 21 - count + index)).toISOString().slice(0, 10));
  /** The switch to the new model is in the middle of the period. */
  const tokensOf = (count: number) => daysOf(count).map((_, day) => {
    const wave = 1 + ((day * 7) % 5) * 0.12;
    const fresh = day < count * 0.45 ? 0 : day < count * 0.6 ? 0.55 : 0.95;
    return [
      [90_000 * wave * fresh, 125_000 * wave * (1 - fresh)],
      [day % 3 ? 0 : 60_000],
      [250_000 * wave * fresh, 340_000 * wave * (1 - fresh), (day % 2) * 60_000, (day % 4 === 3 ? 1 : 0) * 25_000],
      [110_000 * wave, day % 3 === 1 ? 30_000 : 0],
    ];
  });
  const RATES = [12, 13, 14, 0.4];
  const costOf = (count: number) => tokensOf(count).map((day) => day.map((role, at) => role.map((value) => (value / 1e6) * RATES[at]!)));

  const tiles = (): Tile[] => [
    { label: T("Цена за 7 дн.", "Cost over 7 days"), value: "$61.40", text: T("в среднем $8.77 в рабочий день", "$8.77 per working day on average") },
    { label: T("Всего токенов", "All tokens"), value: "118.6M", text: T("вместе с чтением из кэша", "with cache reads") },
    { label: T("Без чтения кэша", "Without cache reads"), value: "4.8M", text: T("вход + выход + запись в кэш", "input + output + cache write") },
    { label: T("Попадание в кэш", "Cache hit rate"), value: "96%", text: `Claude 97% · ${T("ревьюер", "reviewer")} 88%` },
    { label: T("Задач поставлено", "Tasks given"), value: "31", text: T("без вопросов и обсуждений", "without questions and discussions") },
    { label: T("Закончено", "Finished"), value: "27", text: T("ни одной не сняли", "none cancelled"), tone: "good" },
    { label: T("Строки кода", "Lines of code"), value: "+12.4K / −3.9K", text: T("смержено PR: 25", "merged PRs: 25") },
  ];
  const money = { unit: "$", tick: (value: number) => "$" + compact(value) };
  const tokens = () => ({ unit: T("токенов", "tokens"), tick: compact });
</script>

{#snippet charts(count: number)}
  <div class="page">
    <Tiles tiles={tiles()} />
    <RoleChart title={T("Токены на задачу", "Tokens per task")} note={T("без чтения кэша · у модели — медиана на задачу и изменение к прежней модели роли", "without cache reads · at a model, the median per task and the change from the model the role used before")}
      series={ROLES()} models={MODELS} uses={USES} days={daysOf(count)} values={tokensOf(count).map((day) => day.map((role) => role.map((value) => value * 0.7)))} height={230}
      axis={tokens()} format={(value) => compact(value ?? 0)} short={compact} extra={(day) => ({ value: String(1 + (day % 4)), name: T("задач закончено", "tasks finished") })} />
    <div class="two">
      <RoleChart title={T("Цена по дням", "Cost by day")} series={ROLES()} models={MODELS} days={daysOf(count)} values={costOf(count)} height={190} axis={money}
        format={(value) => usd(value ?? 0)} short={(value) => "$" + compact(value)} />
      <RoleChart title={T("Токены по дням", "Tokens by day")} note={T("без чтения кэша", "without cache reads")} series={ROLES()} models={MODELS} days={daysOf(count)} values={tokensOf(count)}
        height={190} axis={tokens()} format={(value) => compact(value ?? 0)} short={compact} />
    </div>
  </div>
{/snippet}

<Story name="Week" asChild>{@render charts(7)}</Story>
<Story name="Month" asChild>{@render charts(30)}</Story>
<Story name="Three months" asChild>{@render charts(90)}</Story>
<Story name="Without data" asChild>
  <div class="page">
    <RoleChart title={T("Токены по дням", "Tokens by day")} series={ROLES()} models={MODELS} days={daysOf(7)} values={daysOf(7).map(() => MODELS.map((role) => role.map(() => 0)))} axis={tokens()}
      format={(value) => compact(value ?? 0)} short={compact} />
  </div>
</Story>

<style>
  .page { display: flex; flex-direction: column; gap: 14px; max-width: 1400px; margin: 0 auto; padding: 20px; }
  .two { display: grid; grid-template-columns: repeat(auto-fit, minmax(420px, 1fr)); gap: 12px; }
</style>
