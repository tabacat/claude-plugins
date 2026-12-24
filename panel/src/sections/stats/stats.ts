// The numbers of the statistics page: sums, texts, the shape of the charts, time by stage.
import { cacheHit, finite, type InputTokens } from "../../lib/format.ts";
import { locale, T } from "../../lib/lang.svelte.ts";
import type { Project } from "../../lib/types.ts";

export const PERIODS = [7, 30, 90] as const;
export type Period = (typeof PERIODS)[number];

export type Role = "planner" | "designer" | "worker" | "reviewer" | "coordinator";
type ByRole = Partial<Record<Role, number>>;

/** GET /api/daily?days=&project= */
export interface DailyReport {
  days: number;
  projects?: { key: string; name: string }[];
  unpriced?: string[];
  rows: DailyRow[];
}

export interface DailyRow {
  /** A local day: 2026-12-19. */
  date: string;
  created: number;
  finished: number;
  cancelled: number;
  cost?: ByRole;
  tokens?: ByRole;
  finished_tokens?: ByRole;
  cache?: InputTokens;
  cache_claude?: InputTokens;
  cache_reviewer?: InputTokens;
  lines?: { added: number; deleted: number; prs: number };
}

export const total = (values: ByRole | undefined): number => Object.values(values ?? {}).reduce((all, value) => all + finite(value), 0);
const over = (rows: DailyRow[], value: (row: DailyRow) => number | undefined): number => rows.reduce((all, row) => all + finite(value(row)), 0);

export interface Totals {
  cost: number;
  /** Days on which something was spent. */
  workingDays: number;
  tokens: number;
  created: number;
  finished: number;
  cancelled: number;
  added: number;
  deleted: number;
  prs: number;
  cache: string;
  cacheClaude: string;
  cacheReviewer: string;
}

export function totals(rows: DailyRow[]): Totals {
  const hit = (key: "cache" | "cache_claude" | "cache_reviewer") => cacheHit({
    input: over(rows, (row) => row[key]?.input),
    cache_read: over(rows, (row) => row[key]?.cache_read),
    cache_write: over(rows, (row) => row[key]?.cache_write),
  });
  return {
    cost: over(rows, (row) => total(row.cost)),
    workingDays: rows.filter((row) => total(row.cost) > 0).length,
    tokens: over(rows, (row) => total(row.tokens)),
    created: over(rows, (row) => row.created),
    finished: over(rows, (row) => row.finished),
    cancelled: over(rows, (row) => row.cancelled),
    added: over(rows, (row) => row.lines?.added),
    deleted: over(rows, (row) => row.lines?.deleted),
    prs: over(rows, (row) => row.lines?.prs),
    cache: hit("cache"),
    cacheClaude: hit("cache_claude"),
    cacheReviewer: hit("cache_reviewer"),
  };
}

// ---------- texts ----------

const dateOf = (day: string): Date => new Date(day + "T12:00:00");
export const dayLong = (day: string): string => dateOf(day).toLocaleDateString(locale(), { weekday: "short", day: "numeric", month: "long" });

/** Under a bar: the weekday in a week, else the month. */
export function dayShort(day: string, week: boolean): string {
  const date = dateOf(day);
  return `${date.getDate()} ${date.toLocaleDateString(locale(), week ? { weekday: "short" } : { month: "short" }).replace(/\.$/, "")}`;
}

/** 950, 1.2K, 34K, 5.6M. */
export function compact(n: number): string {
  if (n >= 1e9) return Number((n / 1e9).toFixed(1)) + "B";
  if (n >= 1e6) return Number((n / 1e6).toFixed(1)) + "M";
  if (n >= 1e4) return Math.round(n / 1e3) + "K";
  return n >= 1e3 ? Number((n / 1e3).toFixed(1)) + "K" : String(Number(n.toFixed(2)));
}

export const usd = (value: number): string => (value >= 1000 ? "$" + compact(value) : value >= 100 ? "$" + value.toFixed(0) : "$" + value.toFixed(2));
export const decimal = (value: number): string => T(value.toFixed(1).replace(".", ","), value.toFixed(1));

/** Minutes below an hour, else hours: never days. */
export function hours(value: number | null | undefined): string {
  if (value == null || !Number.isFinite(value)) return "—";
  return value < 1 ? Math.round(value * 60) + T(" мин", " min") : decimal(value) + T(" ч", " h");
}

// ---------- charts ----------

export interface Series {
  key: string;
  name: string;
  color: string;
}

/** The bars of one day, from the lowest: `values` in the order of the series, null without data. */
export interface ChartShape {
  heights: number[][];
  /** A number over the bars has place. */
  numbers: boolean;
  /** The days that have a label under them; the last one always has. */
  labelled: boolean[];
  gap: number;
  week: boolean;
}

/** The highest bar. */
export const peakOf = (values: (number | null)[][], stacked: boolean): number =>
  Math.max(0, ...values.map((day) => (stacked ? day.reduce<number>((all, value) => all + (value ?? 0), 0) : Math.max(0, ...day.map((value) => value ?? 0)))));

/** The marks of the Y axis from 0: at most six, a step of 1, 2 or 5 with zeros; the last one is not below the peak. `whole`: no fractions. */
export function axisTicks(peak: number, whole = false): number[] {
  if (!(peak > 0)) return [0];
  const raw = peak / 5;
  const power = 10 ** Math.floor(Math.log10(raw));
  const nice = [1, 2, 5, 10].map((times) => times * power).find((step) => step >= raw * (1 - 1e-9))!;
  const step = whole ? Math.max(1, nice) : nice;
  return Array.from({ length: Math.ceil(peak / step - 1e-9) + 1 }, (_, index) => Number((index * step).toPrecision(12)));
}

/** `max`: the top of the scale, else the highest bar is. A value that is not zero is at least 2 px high. */
export function chartShape(values: (number | null)[][], stacked: boolean, height: number, max?: number): ChartShape {
  const n = values.length;
  const peak = max ?? Math.max(1e-9, peakOf(values, stacked));
  const step = n <= 14 ? 1 : n <= 30 ? 5 : 14;
  return {
    heights: values.map((day) => day.map((value) => (value ? Math.max(2, Math.round((value / peak) * height)) : 0))),
    numbers: n <= 14,
    labelled: values.map((_, index) => (n - 1 - index) % step === 0),
    gap: n <= 7 ? 10 : n <= 30 ? 3 : 1,
    week: n <= 7,
  };
}

// ---------- tokens of a task by model ----------

/** The finished tasks in which `model` did most of the work of `role`. The numbers are medians per task, for the whole role. */
export interface ModelUse {
  role: Role;
  model: string;
  tasks: number;
  /** Input + output + cache write. */
  tokens: number;
  /** The same with cache reads. */
  all_tokens: number;
  cost: number;
}

export interface RoleModels {
  role: Role;
  /** The model used last is the first. */
  models: ModelUse[];
}

/** The key of all the models of a role after the third. */
export const REST = "";

export const byRole = (rows: ModelUse[], roles: Role[]): RoleModels[] =>
  roles.map((role) => ({ role, models: rows.filter((row) => row.role === role) })).filter(({ models }) => models.length > 0);

/** With fewer tasks a median says little: no comparison. */
export const ENOUGH_TASKS = 5;

/** The change from the model that the role used before, in percent; null when there is nothing to compare. */
export function change(models: ModelUse[], index: number, key: "tokens" | "all_tokens" | "cost"): number | null {
  const [now, before] = [models[index], models[index + 1]];
  if (!now || !before || now.tasks < ENOUGH_TASKS || before.tasks < ENOUGH_TASKS || !before[key]) return null;
  return Math.round((now[key] / before[key] - 1) * 100);
}

// ---------- where tasks spend their time ----------

const STAGES = [
  { id: "design", states: ["designing"] },
  { id: "plan", states: ["planning", "plan_check", "plan_review", "approved"] },
  { id: "human", states: ["needs_human"] },
  { id: "work", states: ["in_progress"] },
  { id: "ready", states: ["ready"] },
  { id: "review", states: ["in_review"] },
  { id: "merge", states: ["merge"] },
] as const;
export type StageId = (typeof STAGES)[number]["id"];

export interface StageTime {
  id: StageId;
  /** Median hours for a task; null: no task was there. */
  hours: number | null;
}

/**
 * Hours in each stage. For a state: the mean of the projects' medians, weighted by the number of tasks; a stage is the sum
 * of its states. Stages without data are left out, except the merge.
 */
export function stageTimes(projects: Project[]): StageTime[] {
  const states = new Map<string, { tasks: number; sum: number }>();
  for (const stage of projects.flatMap((project) => project.stats?.stages ?? [])) {
    const state = states.get(stage.state) ?? { tasks: 0, sum: 0 };
    state.tasks += finite(stage.tasks);
    state.sum += finite(stage.median) * finite(stage.tasks);
    states.set(stage.state, state);
  }
  return STAGES.map(({ id, states: names }) => {
    const known = names.map((name) => states.get(name)).filter((state) => state && state.tasks > 0);
    return { id, hours: known.length ? known.reduce((all, state) => all + state!.sum / state!.tasks, 0) : null };
  }).filter((stage) => stage.hours !== null || stage.id === "merge");
}
