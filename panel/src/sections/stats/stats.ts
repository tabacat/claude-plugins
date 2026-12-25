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
  /** The tasks finished in the period. */
  finished_tasks?: TaskUse[];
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
  /** The spending of the day by role and model. */
  models?: ByModel<ModelSpend>;
  cache?: InputTokens;
  cache_claude?: InputTokens;
  cache_reviewer?: InputTokens;
  /** `kinds`: the added lines by the kind of the file; a PR without the split is only in the totals, see `unsplit`. */
  lines?: { added: number; deleted: number; prs: number; kinds?: Partial<Record<LineKind, number>> };
}

export const LINE_KINDS = ["code", "tests", "docs", "other"] as const;
export type LineKind = (typeof LINE_KINDS)[number];

export const total = (values: Partial<Record<string, number>> | undefined): number => Object.values(values ?? {}).reduce<number>((all, value) => all + finite(value), 0);
const over = (rows: DailyRow[], value: (row: DailyRow) => number | undefined): number => rows.reduce((all, row) => all + finite(value(row)), 0);

/** The added lines of a day in PRs without the split by kind. */
export const unsplit = (row: DailyRow): number => Math.max(0, finite(row.lines?.added) - total(row.lines?.kinds));

/** The tokens of a day with the cache reads. */
export const allTokens = (row: DailyRow): number => total(row.tokens) + finite(row.cache?.cache_read);

export interface Totals {
  cost: number;
  /** Days on which something was spent. */
  workingDays: number;
  tokens: number;
  /** With cache reads. */
  allTokens: number;
  created: number;
  finished: number;
  cancelled: number;
  added: number;
  deleted: number;
  prs: number;
  /** The added lines by kind. */
  kinds: Record<LineKind, number>;
  unsplit: number;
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
    allTokens: over(rows, allTokens),
    created: over(rows, (row) => row.created),
    finished: over(rows, (row) => row.finished),
    cancelled: over(rows, (row) => row.cancelled),
    added: over(rows, (row) => row.lines?.added),
    deleted: over(rows, (row) => row.lines?.deleted),
    prs: over(rows, (row) => row.lines?.prs),
    kinds: Object.fromEntries(LINE_KINDS.map((kind) => [kind, over(rows, (row) => row.lines?.kinds?.[kind])])) as Record<LineKind, number>,
    unsplit: over(rows, unsplit),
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

/** The parts of one bar: together as high as their sum, so a part that is too small for a pixel has none. */
function partHeights(day: (number | null)[], peak: number, height: number): number[] {
  const sum = day.reduce<number>((all, value) => all + (value ?? 0), 0);
  if (!sum) return day.map(() => 0);
  const full = Math.max(2, Math.round((sum / peak) * height));
  let below = 0;
  return day.map((value) => {
    const from = Math.round((below / sum) * full);
    below += value ?? 0;
    return Math.round((below / sum) * full) - from;
  });
}

/** `max`: the top of the scale, else the highest bar is. A bar that is not zero is at least 2 px high. */
export function chartShape(values: (number | null)[][], stacked: boolean, height: number, max?: number): ChartShape {
  const n = values.length;
  const peak = max ?? Math.max(1e-9, peakOf(values, stacked));
  const step = n <= 14 ? 1 : n <= 30 ? 5 : 14;
  return {
    heights: values.map((day) => stacked ? partHeights(day, peak, height) : day.map((value) => (value ? Math.max(2, Math.round((value / peak) * height)) : 0))),
    numbers: n <= 14,
    labelled: values.map((_, index) => (n - 1 - index) % step === 0),
    gap: n <= 7 ? 10 : n <= 30 ? 3 : 1,
    week: n <= 7,
  };
}

// ---------- models ----------

/** Role, then model. */
export type ByModel<V> = Partial<Record<Role, Record<string, V>>>;

export interface ModelSpend {
  /** Input + output + cache write. */
  tokens: number;
  cost: number;
}

/** A finished task: what each model used in each role. */
export interface TaskUse {
  /** When it finished. */
  at: string;
  /** `all_tokens`: with cache reads; `cost`: null without a price. */
  models: ByModel<{ output: number; tokens: number; all_tokens: number; cost: number | null }>;
}

/** The key of all the models that have no colour of their own. */
export const REST = "";
const COLOURS = 6;

/** The models with the most tokens of the period in all the roles: a filter by role does not change their colours. */
export function topModels(days: ByModel<ModelSpend>[]): string[] {
  const sums = new Map<string, number>();
  for (const [model, { tokens }] of days.flatMap((day) => Object.values(day).flatMap((models) => Object.entries(models)))) sums.set(model, (sums.get(model) ?? 0) + tokens);
  const models = [...sums].sort((a, b) => b[1] - a[1]).map(([model]) => model);
  return models.length > COLOURS ? [...models.slice(0, COLOURS), REST] : models;
}

/** The spending of a day in these roles, for each of `models`. */
export function spendOf(day: ByModel<ModelSpend>, roles: Role[], models: string[], key: keyof ModelSpend): number[] {
  const sums = models.map(() => 0);
  for (const [model, spend] of roles.flatMap((role) => Object.entries(day[role] ?? {}))) {
    const at = models.indexOf(model);
    const place = at < 0 ? models.indexOf(REST) : at;
    if (place >= 0) sums[place]! += spend[key];
  }
  return sums;
}

/** The finished tasks in which `model` did most of the work of the chosen roles. The numbers are medians per task, for all the work in these roles. */
export interface ModelUse {
  model: string;
  tasks: number;
  tokens: number;
  all_tokens: number;
  cost: number | null;
}

const median = (values: number[]): number | null => {
  const sorted = values.toSorted((a, b) => a - b);
  const middle = sorted.length >> 1;
  return sorted.length ? (sorted.length % 2 ? sorted[middle]! : (sorted[middle - 1]! + sorted[middle]!) / 2) : null;
};

/** The model whose last task finished latest is the first. */
export function modelUses(tasks: TaskUse[], roles: Role[]): ModelUse[] {
  const found = new Map<string, { at: string; tokens: number; all_tokens: number; cost: number | null }[]>();
  for (const { at, models } of tasks) {
    const used = roles.flatMap((role) => Object.entries(models[role] ?? {}));
    if (!used.length) continue;
    const outputs = new Map<string, number>();
    for (const [model, { output }] of used) outputs.set(model, (outputs.get(model) ?? 0) + output);
    const main = [...outputs].reduce((best, one) => (one[1] > best[1] ? one : best))[0];
    const sum = (key: "tokens" | "all_tokens") => used.reduce((all, [, use]) => all + use[key], 0);
    const cost = used.reduce<number | null>((all, [, use]) => (all === null || use.cost === null ? null : all + use.cost), 0);
    found.set(main, [...(found.get(main) ?? []), { at, tokens: sum("tokens"), all_tokens: sum("all_tokens"), cost }]);
  }
  const last = (list: { at: string }[]) => list.reduce((latest, { at }) => (at > latest ? at : latest), "");
  return [...found].sort((a, b) => last(b[1]).localeCompare(last(a[1]))).map(([model, list]) => ({
    model,
    tasks: list.length,
    tokens: median(list.map(({ tokens }) => tokens))!,
    all_tokens: median(list.map(({ all_tokens }) => all_tokens))!,
    cost: median(list.flatMap(({ cost }) => (cost === null ? [] : [cost]))),
  }));
}

/** With fewer tasks a median says little: no comparison. */
export const ENOUGH_TASKS = 5;

/** The name without the version: claude-opus-5-6 and claude-opus-5-5 are one family. */
const familyOf = (model: string): string => model.split("-").map((part) => part.replace(/v?\d+(\.\d+)*$/, "")).filter(Boolean).join("-");

/**
 * The change of the tokens from the version of the same model used before it that has enough tasks, in percent; null when there is
 * nothing to compare. Another model that worked at the same time does other work: it is not what this one replaced.
 */
export function change(uses: ModelUse[], index: number): number | null {
  const now = uses[index]!;
  const before = uses.slice(index + 1).find(({ model, tasks }) => tasks >= ENOUGH_TASKS && familyOf(model) === familyOf(now.model));
  return now.tasks >= ENOUGH_TASKS && before?.tokens ? Math.round((now.tokens / before.tokens - 1) * 100) : null;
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
