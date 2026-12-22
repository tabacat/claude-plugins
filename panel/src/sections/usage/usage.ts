// The numbers of the usage page: the answer of /api/usage and the server's table, which is made from the state.
import { finite, number, shortModel } from "../../lib/format.ts";
import { locale, T } from "../../lib/lang.svelte.ts";
import { projectName } from "../../lib/tasks.ts";
import type { PanelState, Task, Usage, UsageByModel } from "../../lib/types.ts";
import { sortProjects, type ProjectSort } from "../../lib/ui.svelte.ts";

export type Period = "week" | "month" | "all";

/** GET /api/usage?period=&project= */
export interface UsageReport {
  period: Period;
  since: string | null;
  projects: { key: string; name: string }[];
  unpriced: string[];
  totals: {
    claude_tokens: number;
    opencode_tokens: number;
    opencode_tasks: number;
    input: number;
    output: number;
    cache_read: number;
    cache_write: number;
    cache_percent: number;
    cost: number;
  };
  rows: UsageProject[];
}

export interface UsageProject {
  project: string;
  name: string;
  tasks: UsageTask[];
}

export interface UsageTask extends Usage {
  id: string | null;
  label: string;
  kind: "task" | "coordinator" | "reviewer" | (string & {});
  model: string;
}

type Sum = Required<Omit<Usage, "cache_write_1h" | "cost">> & { cost: number };

/** The sum of rows; a row without a price adds nothing to the cost. */
export function sum(rows: Usage[]): Sum {
  const total: Sum = { cycles: 0, input: 0, output: 0, cache_read: 0, cache_write: 0, cost: 0 };
  for (const row of rows) for (const key of Object.keys(total) as (keyof Sum)[]) total[key] += finite(row[key]);
  return total;
}

/** 1,2 млн, 340 тыс; less than a thousand as it is. */
export function longTokens(value: number | undefined): string {
  const n = finite(value);
  if (n >= 1e6) return (n / 1e6).toLocaleString(locale(), { minimumFractionDigits: 1, maximumFractionDigits: 1 }) + T(" млн", " M");
  if (n >= 1e3) return Math.round(n / 1e3).toLocaleString(locale()) + T(" тыс", " k");
  return number(n);
}

export const cents = (value: number | null | undefined): string =>
  "$" + finite(value).toLocaleString(locale(), { minimumFractionDigits: 2, maximumFractionDigits: 2 });

/** "claude-opus-5-5" as "opus 5.5", "deepseek-v4 · opencode" as "deepseek v4 · opencode". */
export const modelName = (model: string): string =>
  model.replace(/(^|\s)claude-/g, "$1").replace(/-(\d+)-(\d+)(?=$|\s|-)/g, " $1.$2").replace(/(\S)-(?=\S)/g, "$1 ");

/** The models of a project; which of them ran in opencode is in the rows of the reviewer. */
export const projectModels = (tasks: UsageTask[]): string =>
  [...new Set(tasks.map((task) => modelName(task.model).replace(/ · opencode$/, "")).filter(Boolean))].join(", ");

export const unpricedText = (models: string[]): string =>
  models.length ? T(" Без цены (не вошли в сумму): ", " No price (not in the total): ") + models.map(shortModel).join(", ") + "." : "";

export interface ModelRow {
  model: string;
  usage: Usage;
}

export interface ServerProject {
  key: string;
  name: string;
  tasks: { id: string; rows: ModelRow[] }[];
  total: Usage;
  /** Only when there are several models. */
  byModel: ModelRow[];
  coordinator: ModelRow[];
}

export interface ServerUsage {
  projects: ServerProject[];
  /** Only when there are several projects. */
  total: Usage | null;
  byModel: ModelRow[];
  unpriced: string[];
}

const byOutput = (models: UsageByModel | undefined): ModelRow[] =>
  Object.entries(models ?? {}).map(([model, usage]) => ({ model, usage })).sort((a, b) => b.usage.output - a.usage.output);

/** The server has no /api/usage: its table is made from the state of the projects. */
export function serverUsage(state: PanelState, sort: ProjectSort): ServerUsage {
  const updated = (task: Task) => task.updated_at || task.created_at || "";
  const all: UsageByModel = {};
  const unpriced = new Set<string>();
  const projects: ServerProject[] = [];
  let cost = 0;
  for (const project of sortProjects(state.projects, sort)) {
    const tasks = (project.tasks ?? []).filter((task) => Object.keys(task.usage ?? {}).length);
    const coordinator = byOutput(project.coordinator?.usage);
    if (!tasks.length && !coordinator.length) continue;
    const models = byOutput(project.usage);
    cost += finite(project.cost);
    for (const model of project.unpriced ?? []) unpriced.add(model);
    for (const { model, usage } of models) {
      const before = all[model];
      const priced = usage.cost != null && before?.cost !== null;
      all[model] = { ...sum(before ? [before, usage] : [usage]), ...(!priced && { cost: null }) };
    }
    projects.push({
      key: project.key,
      name: projectName(project),
      tasks: tasks.toSorted((a, b) => updated(b).localeCompare(updated(a))).map((task) => ({ id: task.id, rows: byOutput(task.usage) })),
      total: { ...sum(models.map((row) => row.usage)), cost: project.cost ?? null },
      byModel: models.length > 1 ? models : [],
      coordinator,
    });
  }
  const several = projects.length > 1;
  return {
    projects,
    total: several ? { ...sum(Object.values(all)), cost } : null,
    byModel: several ? byOutput(all) : [],
    unpriced: [...unpriced],
  };
}
