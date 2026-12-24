<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { T } from "../../lib/lang.svelte.ts";
  import Chart from "./Chart.svelte";
  import ModelsRow from "./ModelsRow.svelte";
  import { compact, usd, type ByModel, type ModelSpend, type Role, type Series, type TaskUse } from "./stats.ts";
  import Tiles, { type Tile } from "./Tiles.svelte";

  // A draft with example numbers: the charts by role, the charts by model with the roles to choose, the axis, two tiles of tokens.
  const { Story } = defineMeta({ title: "Sections/Statistics by model" });

  const ROLES = (): (Series & { key: Role })[] => [
    { key: "planner", name: T("Планировщик", "Planner"), color: "var(--role-planner)" },
    { key: "designer", name: T("Дизайнер", "Designer"), color: "var(--role-designer)" },
    { key: "worker", name: T("Исполнитель", "Worker"), color: "var(--role-worker)" },
    { key: "reviewer", name: T("Ревьюер", "Reviewer"), color: "var(--role-reviewer)" },
    { key: "coordinator", name: T("Координатор", "Coordinator"), color: "var(--role-coordinator)" },
  ];
  const ALL = ROLES().map(({ key }) => key);
  const RATES: Record<string, number> = { "claude-opus-5-6": 14, "claude-opus-5-5": 15, "claude-sonnet-5-5": 8, "opencode-go/deepseek-v4.1-flash": 0.3 };

  const daysOf = (count: number) => Array.from({ length: count }, (_, index) => new Date(Date.UTC(2026, 11, 21 - count + index)).toISOString().slice(0, 10));
  /** The move to the new model is in the middle of the period. */
  const tokensOf = (day: number, count: number): ByModel<number> => {
    const wave = 1 + ((day * 7) % 5) * 0.12;
    const fresh = day < count * 0.45 ? 0 : day < count * 0.6 ? 0.55 : 1;
    const opus = (now: number, before: number) => ({ "claude-opus-5-6": now * wave * fresh, "claude-opus-5-5": before * wave * (1 - fresh) });
    return {
      planner: opus(90_000, 125_000),
      designer: day % 3 ? {} : opus(60_000, 70_000),
      worker: { ...opus(250_000, 340_000), "claude-sonnet-5-5": (day % 2) * 60_000 },
      reviewer: { "opencode-go/deepseek-v4.1-flash": 110_000 * wave },
      coordinator: { "claude-sonnet-5-5": 12_000 * wave },
    };
  };
  const each = <V, R>(models: ByModel<V>, change: (value: V, model: string) => R): ByModel<R> =>
    Object.fromEntries(Object.entries(models).map(([role, byModel]) => [role, Object.fromEntries(Object.entries(byModel).filter(([, value]) => value).map(([model, value]) => [model, change(value, model)]))]));
  const spendOf = (count: number): ByModel<ModelSpend>[] =>
    daysOf(count).map((_, day) => each(tokensOf(day, count), (tokens, model) => ({ tokens, cost: (tokens / 1e6) * RATES[model]! })));
  const tasksOf = (count: number): TaskUse[] =>
    daysOf(count).flatMap((date, day) => [0.55, 0.7, 0.9].map((size, index) => {
      const { coordinator: _, ...models } = tokensOf(day, count);
      return { at: `${date}T1${index}:00:00Z`, models: each(models, (tokens, model) => ({ output: tokens * size * 0.2, tokens: tokens * size, all_tokens: tokens * size * 24, cost: ((tokens * size) / 1e6) * RATES[model]! })) };
    }));
  const sum = (values: object | undefined, key: keyof ModelSpend) => Object.values(values ?? {}).reduce((all: number, one: ModelSpend) => all + one[key], 0);

  const tiles = (): Tile[] => [
    { label: T("Цена за 7 дн.", "Cost over 7 days"), value: "$61.40", text: T("в среднем $8.77 в рабочий день", "$8.77 per working day on average") },
    { label: T("Всего токенов", "All tokens"), value: "118.6M", text: T("вместе с чтением из кэша", "with cache reads") },
    { label: T("Без чтения кэша", "Without cache reads"), value: "4.8M", text: T("вход + выход + запись в кэш", "input + output + cache write") },
    { label: T("Попадание в кэш", "Cache hit rate"), value: "96%", text: `Claude 97% · ${T("ревьюер", "reviewer")} 88%` },
    { label: T("Задач поставлено", "Tasks given"), value: "31", text: T("без вопросов и обсуждений", "without questions and discussions") },
    { label: T("Закончено", "Finished"), value: "27", text: T("ни одной не сняли", "none cancelled"), tone: "good" },
    { label: T("Строки кода", "Lines of code"), value: "+12.4K / −3.9K", text: T("смержено PR: 25", "merged PRs: 25") },
  ];
  const tokens = () => ({ unit: T("токенов", "tokens"), tick: compact });
  let chosen = $state<Role[]>(ALL);
</script>

{#snippet page(count: number, roles: Role[], choose: (roles: Role[]) => void)}
  {const spend = $derived(spendOf(count))}
  {const taskRoles = $derived(ROLES().filter(({ key }) => key !== "coordinator"))}
  <div class="page">
    <Tiles tiles={tiles()} />
    <h2>{T("По ролям", "By role")}</h2>
    <div class="three">
      <Chart title={T("Цена по ролям", "Cost by role")} series={ROLES()} days={daysOf(count)} values={spend.map((day) => ALL.map((role) => sum(day[role], "cost")))} stacked
        axis={{ unit: "$", tick: (value) => "$" + compact(value) }} format={(value) => usd(value ?? 0)} short={(value) => "$" + compact(value)} />
      <Chart title={T("Токены по ролям", "Tokens by role")} note={T("без чтения кэша", "without cache reads")} series={ROLES()} days={daysOf(count)} values={spend.map((day) => ALL.map((role) => sum(day[role], "tokens")))}
        stacked axis={tokens()} format={(value) => compact(value ?? 0)} short={compact} />
      <Chart title={T("Токены на задачу", "Tokens per task")} note={T("закончившиеся в этот день", "finished that day")} series={taskRoles} days={daysOf(count)}
        values={spend.map((day) => taskRoles.map(({ key }) => sum(day[key], "tokens") * 0.7))} stacked axis={tokens()} format={(value) => compact(value ?? 0)} short={compact} />
    </div>
    <ModelsRow days={daysOf(count)} {spend} tasks={tasksOf(count)} roles={ROLES()} chosen={roles} onchange={choose} />
  </div>
{/snippet}

<Story name="Week" asChild>{@render page(7, chosen, (roles) => (chosen = roles))}</Story>
<Story name="Month" asChild>{@render page(30, chosen, (roles) => (chosen = roles))}</Story>
<Story name="Three months" asChild>{@render page(90, chosen, (roles) => (chosen = roles))}</Story>
<Story name="Only the worker" asChild>{@render page(30, ["worker"], () => undefined)}</Story>
<Story name="No role" asChild>{@render page(7, [], () => undefined)}</Story>
<Story name="Without data" asChild>
  <div class="page"><ModelsRow days={daysOf(7)} spend={daysOf(7).map(() => ({}))} tasks={[]} roles={ROLES()} chosen={ALL} onchange={() => undefined} /></div>
</Story>

<style>
  .page { display: flex; flex-direction: column; gap: 14px; max-width: 1400px; margin: 0 auto; padding: 20px; }
  .three { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 12px; }
  h2 { margin: 4px 0 -4px; font-size: 15px; font-weight: 650; }
  @media (max-width: 1100px) { .three { grid-template-columns: minmax(0, 1fr); } }
</style>
