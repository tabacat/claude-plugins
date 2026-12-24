<script lang="ts">
  import type { ComponentProps } from "svelte";
  import { modelName } from "../../lib/format.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import Change from "./Change.svelte";
  import Chart from "./Chart.svelte";
  import { change, compact, REST, usd, type ModelUse, type RoleModels, type Series } from "./stats.ts";

  /**
   * Bars by day with two levels: a day is a stack of the roles, each a box with an outline in the colour of the role, and in the
   * box are its models in shades of that colour, the model used last the strongest.
   */
  interface Props extends Pick<ComponentProps<typeof Chart>, "title" | "note" | "days" | "axis" | "height" | "format" | "short" | "extra"> {
    series: Series[];
    /** The models of each role, in the order of the series. The last one can be `REST`. */
    models: string[][];
    /** Day, role, model. */
    values: number[][][];
    /** The legend also gives the median per task of each model. */
    uses?: RoleModels[];
  }
  let { series, models, values, uses, ...rest }: Props = $props();

  const sum = (numbers: number[]) => numbers.reduce((all, value) => all + value, 0);
  const roles = $derived(values.map((day) => day.map(sum)));
  const week = $derived(values.length <= 7);
  const shade = (at: number) => `color-mix(in srgb, var(--role) ${[72, 42, 20][at] ?? 10}%, var(--surface))`;
  const nameOf = (model: string) => (model === REST ? T("другие", "others") : modelName(model));
  const about = ({ tasks, all_tokens, cost }: ModelUse) =>
    T(`Задач: ${tasks} · медиана на задачу с чтением из кэша: ${compact(all_tokens)} · цена: ${usd(cost)}`, `Tasks: ${tasks} · median per task with cache reads: ${compact(all_tokens)} · cost: ${usd(cost)}`);
  const present =$derived(series.map((_, role) => roles.some((day) => day[role]! > 0)));
  const usesOf = (role: string): ModelUse[] => uses?.find((one) => one.role === role)?.models ?? [];
</script>

<Chart {...rest} {series} values={roles} stacked>
  {#snippet legendOf()}
    <div class="legend">
      {#each series as { key, name, color }, role (key)}
        {#if present[role]}
          <div class="role" style:--role={color}>
            <span class="name">{name}</span>
            {#each models[role]! as model, at (model)}
              {const found = $derived(usesOf(key).findIndex((use) => use.model === model))}
              <span class="model" title={found >= 0 ? about(usesOf(key)[found]!) : undefined}><i style:background={shade(at)}></i>{nameOf(model)}{#if found >= 0}<b>{compact(usesOf(key)[found]!.tokens)}</b><Change value={change(usesOf(key), found, "tokens")} />{/if}</span>
            {/each}
          </div>
        {/if}
      {/each}
    </div>
  {/snippet}

  {#snippet part(day, role, height)}
    {const shares = $derived(values[day]![role]!)}
    {const boxed = $derived(height >= 10 && values.length <= 30)}
    <span class={["box", boxed && "boxed"]} style:height="{height}px" style:--role={series[role]!.color}>
      {#each models[role]! as model, at (model)}
        {const own = $derived((shares[at]! / Math.max(1e-9, sum(shares))) * height)}
        {#if shares[at]}<span class="fill" style:flex-grow={shares[at]} style:background={shade(at)}>{#if week && own >= 17}<span>{nameOf(model)}</span>{/if}</span>{/if}
      {/each}
    </span>
  {/snippet}

  {#snippet lines(day)}
    {#each series as { key, name, color }, role (key)}
      {#if roles[day]![role]}
        <div class="line head" style:--role={color}><i class="outline"></i><b>{rest.format(roles[day]![role]!)}</b>{name}</div>
        {#each models[role]! as model, at (model)}
          {#if values[day]![role]![at]}
            <div class="line sub" style:--role={color}><i style:background={shade(at)}></i><b>{rest.format(values[day]![role]![at]!)}</b>{nameOf(model)}</div>
          {/if}
        {/each}
      {/if}
    {/each}
  {/snippet}
</Chart>

<style>
  .legend { display: flex; gap: 8px; flex-wrap: wrap; font-size: 12px; color: var(--ink-2); }
  .role { display: flex; align-items: center; gap: 4px 10px; flex-wrap: wrap; border: 1.5px solid var(--role); border-radius: 7px; padding: 3px 8px; }
  .name { font-weight: 650; color: var(--ink); }
  .model { display: inline-flex; align-items: center; gap: 5px; white-space: nowrap; }
  i { width: 10px; height: 10px; border-radius: 3px; flex: none; }
  .model b { font-weight: 600; color: var(--ink); font-variant-numeric: tabular-nums; }
  .box { flex: none; box-sizing: border-box; display: flex; flex-direction: column; gap: 1px; overflow: hidden; }
  .boxed { border: 1.5px solid var(--role); border-radius: 4px; padding: 1px; }
  .fill { flex: 0 1 0; min-height: 1px; display: flex; align-items: center; justify-content: center; overflow: hidden; border-radius: 2px; }
  .fill span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; padding: 0 3px; font-size: 10.5px; line-height: 13px; color: var(--ink); }
  .line { display: flex; align-items: center; gap: 6px; white-space: nowrap; }
  .line b { font-weight: 600; min-width: 52px; text-align: right; font-variant-numeric: tabular-nums; }
  .head { margin-top: 3px; font-weight: 600; }
  .sub { padding-left: 12px; color: var(--ink-2); }
  .outline { box-sizing: border-box; border: 2px solid var(--role); }
</style>
