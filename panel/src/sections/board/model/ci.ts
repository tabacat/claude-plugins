// The checks: of a pull request, of the base branch, of a group, and the scripts after the merge.
import type { CiCounts } from "../../../kit/CiChip.svelte";
import { duration, time } from "../../../lib/format.ts";
import { T } from "../../../lib/lang.svelte.ts";
import type { CiJob, Project, StepScripts, Task } from "../../../lib/types.ts";

/** In the order of the bar and of the counts in the window. */
const BUCKETS = ["fail", "action", "run", "queue", "ok", "cancel", "skip"] as const;
export type Bucket = (typeof BUCKETS)[number];

export function bucketOf(status: string | null | undefined): Bucket {
  switch (String(status ?? "").toLowerCase()) {
    case "failure":
    case "timed_out":
    case "startup_failure":
      return "fail";
    case "in_progress":
      return "run";
    case "action_required":
      return "action";
    case "success":
      return "ok";
    case "cancelled":
      return "cancel";
    case "skipped":
    case "neutral":
    case "stale":
      return "skip";
    default:
      return "queue";
  }
}

export function bucketWord(bucket: Bucket): string {
  const words: Record<Bucket, string> = {
    fail: T("упало", "failed"),
    action: T("ждёт действия", "needs action"),
    run: T("идёт", "running"),
    queue: T("в очереди", "queued"),
    ok: T("прошло", "passed"),
    cancel: T("отменено", "cancelled"),
    skip: T("пропущено", "skipped"),
  };
  return words[bucket];
}

function statusWord(status: string): string {
  const words: Record<string, string> = {
    success: T("прошла", "passed"),
    failure: T("упала", "failed"),
    timed_out: T("время вышло", "timed out"),
    startup_failure: T("не запустилась", "failed to start"),
    in_progress: T("идёт", "running"),
    queued: T("в очереди", "queued"),
    waiting: T("ждёт", "waiting"),
    pending: T("ожидает", "pending"),
    requested: T("запрошена", "requested"),
    action_required: T("нужно действие", "action required"),
    cancelled: T("отменена", "cancelled"),
    skipped: T("пропущена", "skipped"),
    neutral: T("нейтрально", "neutral"),
    stale: T("устарела", "stale"),
  };
  return words[String(status ?? "").toLowerCase()] ?? String(status ?? "");
}

type Counts = Partial<Record<Bucket, number>>;

function countOf(buckets: Bucket[]): Counts {
  const counts: Counts = {};
  for (const bucket of buckets) counts[bucket] = (counts[bucket] ?? 0) + 1;
  return counts;
}

/** Skipped jobs are not in the total. */
function passed(counts: Counts): { ok: number; total: number } {
  const total = Object.entries(counts).reduce((sum, [bucket, n]) => sum + (bucket === "skip" ? 0 : n), 0);
  return { ok: counts.ok ?? 0, total };
}

function passedText(counts: Counts): string {
  const { ok, total } = passed(counts);
  return total ? T(` (прошло ${ok} из ${total})`, ` (${ok} of ${total} passed)`) : "";
}

// ---- chips ----

export type ChipState = "ok" | "fail" | "run" | "wait";

/** What a chip shows: a ring with counts, or one mark. */
export interface ChipView {
  state: ChipState;
  label: string;
  name: string;
  counts?: CiCounts;
  mark?: string;
}

const MARK: Record<ChipState, string> = { ok: "✓", fail: "✗", run: "…", wait: "?" };

export function prState(task: Task): { state: ChipState; text: string } {
  const buckets = (task.ci_checks?.jobs ?? []).map((job) => bucketOf(job.status));
  if (!buckets.length) return { state: "wait", text: T("проверок пока нет", "no checks yet") };
  if (buckets.includes("fail")) return { state: "fail", text: T("есть упавшие проверки", "some checks failed") };
  if (buckets.some((one) => one === "run" || one === "queue" || one === "action")) return { state: "run", text: T("проверки идут", "checks are running") };
  return { state: "ok", text: T("проверки прошли", "checks passed") };
}

export function prChip(task: Task): ChipView {
  const { state, text } = prState(task);
  const counts = countOf((task.ci_checks?.jobs ?? []).map((job) => bucketOf(job.status)));
  return { state, name: "CI", counts, label: T("Проверки CI: ", "CI checks: ") + text + passedText(counts) };
}

type BaseState = "ok" | "fail" | "run";
type BaseCi = NonNullable<Project["base_ci"]> & { state: BaseState };

const isBaseState = (state: string): state is BaseState => state === "ok" || state === "fail" || state === "run";

function baseCi(project: Project): BaseCi | null {
  const ci = project.base_ci;
  return ci && isBaseState(ci.state) ? ci : null;
}

const baseBuckets = (ci: BaseCi): Bucket[] => (ci.workflows?.length ? ci.workflows.map((one) => one.state) : [ci.state]).map((state) => (isBaseState(state) ? state : "queue"));

const colour = (state: BaseState): string => (state === "ok" ? T("зелёный", "green") : state === "fail" ? T("красный", "red") : T("идёт", "running"));
const verb = (state: BaseState): string => (state === "ok" ? T("прошёл", "passed") : state === "fail" ? T("упал", "failed") : T("идёт", "running"));

/** In the header of a project. Null: the branch has no checks. */
export function baseChip(project: Project): ChipView | null {
  const ci = baseCi(project);
  if (!ci) return null;
  const counts = countOf(baseBuckets(ci));
  return { state: ci.state, name: "CI", counts, label: T(`CI/CD ветки ${ci.branch}: `, `CI/CD of branch ${ci.branch}: `) + colour(ci.state) + passedText(counts) };
}

/** In the row of a project: a short text for the tooltip. */
export function rowChip(project: Project): ChipView | null {
  const ci = baseCi(project);
  return ci && { state: ci.state, name: "CI", counts: countOf(baseBuckets(ci)), label: `CI ${ci.branch}: ${verb(ci.state)}` };
}

/** Of a collapsed group: the worst state of its projects and all their checks. */
export function groupChip(projects: Project[]): ChipView | null {
  const found = projects.flatMap((project) => {
    const ci = baseCi(project);
    return ci ? [{ key: project.key, ci }] : [];
  });
  if (!found.length) return null;
  const state = (["fail", "run"] as const).find((one) => found.some(({ ci }) => ci.state === one)) ?? "ok";
  const list = found.map(({ key, ci }) => `${key} — ${verb(ci.state)}`).join(", ");
  return { state, name: "CI", counts: countOf(found.flatMap(({ ci }) => baseBuckets(ci))), label: T("CI проектов группы: ", "CI of the group projects: ") + list };
}

/** The workflow after the last merge. */
export function cdChip(project: Project): ChipView | null {
  if (!project.cd) return null;
  const state = project.cd === "running" ? "run" : project.cd;
  if (!isBaseState(state)) return null;
  return { state, name: "CD", mark: MARK[state], label: T(`CD после последнего мержа в ${project.base}: `, `CD after the last merge into ${project.base}: `) + verb(state) };
}

export const afterMerge = (task: Task): StepScripts | undefined => task.step_scripts?.find((one) => one.hook === "after_merge");

function scriptsText(status: string): string {
  if (status === "ok") return T("скрипты прошли", "scripts passed");
  if (status === "fail") return T("скрипт не прошёл", "a script failed");
  return status === "run" ? T("скрипты идут", "scripts are running") : T("скрипты ждут запуска", "scripts are waiting to start");
}

export function scriptsChip(task: Task): ChipView | null {
  const scripts = afterMerge(task);
  if (!scripts) return null;
  const state = scripts.status in MARK ? (scripts.status as ChipState) : "wait";
  return { state, name: "after_merge", mark: MARK[state], label: T("Скрипты шага: ", "Step scripts: ") + scriptsText(scripts.status) };
}

// ---- the window ----

/** What the window shows: the checks of a pull request, of the base branch, or the scripts after the merge. */
export type CiTarget = { kind: "pr" | "scripts"; project: string; task: string } | { kind: "base"; project: string };

export interface CiRow {
  bucket: Bucket;
  name: string;
  /** The name is a command. */
  code?: boolean;
  url?: string | null;
  note: string;
  status: string;
  /** A script after the merge: its number, whether it has output and whether it can run again now. */
  script?: { index: number; output: boolean; busy: boolean };
}

export interface CiView {
  title: string;
  sha: string;
  when: string;
  counts: [Bucket, number][];
  groups: { name: string; event: string; rows: CiRow[] }[];
  url: string | null;
  failedRuns: boolean;
}

const web = (url: string | null | undefined): string | null => (url && /^https?:\/\//.test(url) ? url : null);

function between(from: string | null, to: string | null): string {
  const seconds = Math.round((Date.parse(to ?? "") - Date.parse(from ?? "")) / 1000);
  if (!(seconds >= 0)) return "";
  if (seconds < 60) return seconds + T(" с", " s");
  return Math.floor(seconds / 60) + T(" мин", " min") + (seconds % 60 ? ` ${seconds % 60}` + T(" с", " s") : "");
}

function started(at: string | null | undefined): string {
  const passedMs = Date.now() - Date.parse(at ?? "");
  if (Number.isNaN(passedMs)) return "";
  const ago = duration(Math.max(0, passedMs / 60_000));
  return T(`запущен ${ago} назад`, `started ${ago} ago`);
}

const shortSha = (sha: string | null | undefined): string => String(sha ?? "").slice(0, 7);
const joined = (...parts: string[]): string => parts.filter(Boolean).join(" · ");

export function prView(task: Task): CiView {
  const jobs = task.ci_checks?.jobs ?? [];
  const counts = countOf(jobs.map((job) => bucketOf(job.status)));
  const groups = new Map<string, CiJob[]>();
  for (const job of jobs) {
    const name = joined(job.workflow ?? "", job.event ?? "");
    const list = groups.get(name);
    if (list) list.push(job);
    else groups.set(name, [job]);
  }
  return {
    title: joined("CI", task.pr ? `PR #${task.pr}` : ""),
    sha: shortSha(task.ci_checks?.sha),
    when: started(task.ci_checks?.started_at),
    counts: BUCKETS.filter((bucket) => counts[bucket]).map((bucket) => [bucket, counts[bucket]!]),
    groups: [...groups.values()].map((list) => {
      const { workflow, event } = list[0]!;
      return {
        name: workflow || event || T("статусы", "statuses"),
        event: (workflow && event) || "",
        rows: list.map((job) => ({
          bucket: bucketOf(job.status),
          name: job.name,
          note: job.note ?? "",
          status: joined(statusWord(job.status), between(job.started_at, job.completed_at)),
        })),
      };
    }),
    url: web(task.ci_checks?.url),
    failedRuns: jobs.some((job) => bucketOf(job.status) === "fail" && job.run_id),
  };
}

export function baseView(project: Project): CiView | null {
  const ci = project.base_ci;
  if (!ci) return null;
  const rows = (ci.workflows ?? []).map((one) => ({
    bucket: isBaseState(one.state) ? one.state : ("queue" as const),
    name: one.name,
    url: web(one.url),
    note: started(one.at),
    status: isBaseState(one.state) ? colour(one.state) : "",
  }));
  return {
    title: `CI/CD · ${ci.branch}`,
    sha: shortSha(ci.sha),
    when: ci.checked_at ? T("проверено ", "checked ") + time(ci.checked_at) : "",
    counts: [],
    groups: [{ name: "", event: "", rows }],
    url: web(ci.url),
    failedRuns: false,
  };
}

/** `running`: the user has asked for one of the scripts, and the queue has not answered yet. */
export function scriptsView(task: Task, running: boolean): CiView | null {
  const step = afterMerge(task);
  if (!step) return null;
  const words: Record<string, [Bucket, string]> = {
    ok: ["ok", T("выполнен", "done")],
    fail: ["fail", T("не прошёл", "failed")],
    run: ["run", T("выполняется…", "running…")],
    wait: ["queue", T("ждёт", "waiting")],
    skip: ["skip", T("пропущен", "skipped")],
  };
  const rows = step.scripts.map((script, index): CiRow => {
    const [bucket, word] = words[script.status] ?? words.wait!;
    const finished = script.status === "ok" || script.status === "fail";
    const note = joined(
      word,
      finished && script.code !== null && script.code !== undefined ? T("код ", "code ") + script.code : "",
      script.status !== "wait" ? time(script.at) : "",
      finished ? between(script.started, script.at) : "",
    );
    return { bucket, name: script.cmd, code: true, note, status: "", script: { index, output: script.status !== "wait", busy: step.busy || running } };
  });
  const done = step.scripts.filter((one) => one.status === "ok").length;
  return {
    title: "after_merge",
    sha: "",
    when: joined(T(`${done}/${rows.length} прошли`, `${done}/${rows.length} passed`), scriptsText(step.status)),
    counts: [],
    groups: [{ name: "", event: "", rows }],
    url: null,
    failedRuns: false,
  };
}
