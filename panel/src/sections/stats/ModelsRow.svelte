<script lang="ts">
  import Checkbox from "../../kit/Checkbox.svelte";
  import { modelName } from "../../lib/format.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import Change from "./Change.svelte";
  import Chart from "./Chart.svelte";
  import { change, compact, modelUses, REST, spendOf, topModels, usd, type ByModel, type ModelSpend, type Role, type Series, type TaskUse } from "./stats.ts";

  /** Spending by model over the roles that are checked, and the tokens of a finished task for each model. */
  interface Props {
    days: string[];
    /** For each day. */
    spend: ByModel<ModelSpend>[];
    tasks: TaskUse[];
    roles: (Series & { key: Role })[];
    chosen: Role[];
    onchange: (chosen: Role[]) => void;
  }
  let { days, spend, tasks, roles, chosen, onchange }: Props = $props();

  const nameOf = (model: string) => (model === REST ? T("Другие", "Others") : model === "?" ? T("неизвестная модель", "unknown model") : modelName(model.split("/").at(-1)!));
  const models = $derived(topModels(spend));
  const colorOf = (model: string) => (model !== REST && models.includes(model) ? `var(--model-${models.indexOf(model) + 1})` : "var(--model-rest)");
  /** Only the models that worked in the checked roles. */
  const shown = $derived(models.filter((_, at) => spend.some((day) => spendOf(day, chosen, models, "tokens")[at]! > 0)));
  const series = $derived<Series[]>(shown.map((model) => ({ key: model, name: nameOf(model), color: colorOf(model) })));
  const valuesOf = (key: keyof ModelSpend) => spend.map((day) => { const all = spendOf(day, chosen, models, key); return shown.map((model) => all[models.indexOf(model)]!); });

  const uses = $derived(modelUses(tasks, chosen));
  const longest = $derived(Math.max(1, ...uses.map(({ tokens }) => tokens)));
  const toggle = (role: Role, on: boolean) => onchange(roles.map(({ key }) => key).filter((key) => (key === role ? on : chosen.includes(key))));
</script>

<section aria-labelledby="by-model">
  <div class="head">
    <h2 id="by-model">{T("По моделям", "By model")}</h2>
    <div class="roles" role="group" aria-label={T("Роли", "Roles")}>
      {#each roles as { key, name } (key)}<Checkbox checked={chosen.includes(key)} onchange={(event) => toggle(key, event.currentTarget.checked)}>{name}</Checkbox>{/each}
    </div>
  </div>
  {#if chosen.length}
    <div class="row">
      <Chart title={T("Цена по моделям", "Cost by model")} {series} {days} values={valuesOf("cost")} stacked axis={{ unit: "$", tick: (value) => "$" + compact(value) }}
        format={(value) => usd(value ?? 0)} short={(value) => "$" + compact(value)} />
      <Chart title={T("Токены по моделям", "Tokens by model")} note={T("без чтения кэша", "without cache reads")} {series} {days} values={valuesOf("tokens")} stacked
        axis={{ unit: T("токенов", "tokens"), tick: compact }} format={(value) => compact(value ?? 0)} short={compact} />
      <section class="card" aria-labelledby="per-task">
        <div class="title"><h3 id="per-task">{T("Токены на задачу", "Tokens per task")}</h3><span>{T("медиана, без чтения кэша", "median, without cache reads")}</span></div>
        {#each uses as use, index (use.model)}
          <div class="use">
            <span class="name">{nameOf(use.model)}</span>
            <span class="value"><Change value={change(uses, index)} /> {compact(use.tokens)}</span>
            <span class="track"><i style:width="{(use.tokens / longest) * 100}%" style:background={colorOf(use.model)}></i></span>
            <span class="more">{T(`задач: ${use.tasks}`, `tasks: ${use.tasks}`)}</span>
            <span class="more end">{T(`с кэшем ${compact(use.all_tokens)}`, `${compact(use.all_tokens)} with cache`)}{use.cost === null ? "" : ` · ${usd(use.cost)}`}</span>
          </div>
        {:else}
          <p>{T("За это время в этих ролях нет законченных задач", "No finished tasks with these roles in this period")}</p>
        {/each}
      </section>
    </div>
  {:else}
    <p class="card">{T("Выберите хотя бы одну роль", "Choose at least one role")}</p>
  {/if}
</section>

<style>
  section { display: flex; flex-direction: column; gap: 10px; min-width: 0; }
  .head { display: flex; align-items: center; gap: 6px 20px; flex-wrap: wrap; }
  h2, h3 { margin: 0; font-size: 15px; font-weight: 650; }
  .roles { display: flex; gap: 2px 14px; flex-wrap: wrap; }
  .roles :global(label) { gap: 5px; font-size: 13px; }
  .row { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 12px; }
  .card { background: var(--surface); border-radius: 12px; padding: 14px 16px 12px; }
  .title { display: flex; align-items: baseline; gap: 4px 12px; flex-wrap: wrap; }
  .title span { font-size: 12.5px; color: var(--muted); }
  .use { display: grid; grid-template-columns: minmax(0, 1fr) auto; gap: 3px 10px; font-size: 13px; }
  .use + .use { margin-top: 4px; }
  .name { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .value { font-weight: 650; text-align: right; font-variant-numeric: tabular-nums; }
  .track { grid-column: 1 / -1; height: 10px; display: flex; }
  .track i { border-radius: 2px 4px 4px 2px; }
  .more { font-size: 12px; color: var(--muted); }
  .end { text-align: right; }
  p { margin: 0; font-size: 13px; color: var(--muted); }
  @media (max-width: 1100px) { .row { grid-template-columns: minmax(0, 1fr); } }
</style>
