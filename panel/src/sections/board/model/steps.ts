// The steps of a task and the sessions that worked on each of them.
import { duration, shortModel, time } from "../../../lib/format.ts";
import { T } from "../../../lib/lang.svelte.ts";
import { currentSession, isEnded, shownStep } from "../../../lib/tasks.ts";
import type { ReviewRound, SessionStep, Task } from "../../../lib/types.ts";
import type { Access } from "./access.ts";
import { describe, type TaskLook } from "./look.ts";

const PLAN = 1;
const DISCUSSION = 2;
const CODING = 3;
const DESIGNER = "designer";
export const AWAITING_REVIEW = 4;
export const REVIEW = 5;

export const stepNames = (): string[] =>
  T("В очереди|План|Обсуждение|Реализация|Ждёт ревью|Ревью|Мерж|Готово", "Queued|Plan|Discussion|Coding|Awaiting review|Review|Merge|Done").split("|");
const STEPS = 8;

/** "3/6": the current step among those that the task does not skip. Null: this panel does not know the step. */
export function stepNumber(task: Task): { n: number; total: number } | null {
  const { stage, skipped = [] } = task;
  if (!Number.isInteger(stage) || stage < 0 || stage >= STEPS || skipped.includes(stage)) return null;
  const steps = Array.from({ length: STEPS }, (_, step) => step).filter((step) => !skipped.includes(step));
  return { n: steps.filter((step) => step <= stage).length, total: steps.length };
}

// ---- sessions ----

const sessionsOf = (task: Task, access: Access): SessionStep[] => (access.sessions ? (task.session_steps?.items ?? []) : []);
const sessionsOn = (task: Task, step: number, access: Access) => sessionsOf(task, access).filter((one) => one.step === step);
const roundsOf = (task: Task): ReviewRound[] => task.session_steps?.rounds ?? [];

/** The session that the head of a row opens. */
export const headSession = (task: Task, access: Access): SessionStep | null => (access.sessions ? currentSession(task) : null);

/** The session that a terminal can open: one of Claude, not of the reviewer. */
export function terminalSession(task: Task, access: Access): string {
  const last = (list: SessionStep[]) => list.findLast((one) => one.kind === "claude");
  return (last(sessionsOn(task, shownStep(task), access)) ?? last(sessionsOf(task, access)))?.sid || task.session?.id || "";
}

export function roleName(role: string): string {
  if (role === "planner") return T("планировщик", "planner");
  if (role === DESIGNER) return T("дизайнер", "designer");
  if (role === "worker") return T("исполнитель", "worker");
  return role === "reviewer" ? T("ревьюер opencode", "opencode reviewer") : role || "";
}

/** `idle`: the session has ended its turn. `next`: not started. `ok`: the round is approved and needs no fixes. */
export type MarkTone = "done" | "idle" | "run" | "wait" | "fail" | "next" | "ok";

const SIGN: Record<MarkTone, string> = { done: " ✓", idle: " ✓", run: " ●", wait: " !", fail: " ✗", next: "", ok: " ✓" };

function markWord(tone: MarkTone): string {
  switch (tone) {
    case "done":
      return T("пройдено", "passed");
    case "idle":
      return T("ждёт хода", "idle");
    case "run":
      return T("идёт", "running");
    case "wait":
      return T("ждёт вас", "waits for you");
    case "fail":
      return T("упало", "failed");
    case "next":
      return T("впереди", "ahead");
    case "ok":
      return T("одобрено", "approved");
  }
}

/** A small button inside a card: a session or half of a review round. */
export interface Mark {
  tone: MarkTone;
  /** The session to open. Null: there is none. */
  key: string | null;
  label: string;
  text: string;
  tip: string;
}

const openHint = (): string => T(" — открыть консоль", " — open the console");

const toTone = (state: string): MarkTone => (state in SIGN ? (state as MarkTone) : "done");

function halves(round: ReviewRound, access: Access): Mark[] {
  const half = (part: ReviewRound["review"], label: string, name: string): Mark => {
    const tone = part ? toTone(part.state) : "next";
    const key = (access.sessions && part?.key) || null;
    return {
      tone,
      key,
      label,
      text: label + SIGN[tone],
      tip: T(`Раунд ${round.n}, ${name}: ${markWord(tone)}`, `Round ${round.n}, ${name}: ${markWord(tone)}`) + (key ? openHint() : ""),
    };
  };
  const review = half(round.review, T("ревью", "review"), T("ревью (ревьюер opencode)", "review (opencode reviewer)"));
  if (!round.approved) return [review, half(round.fix, T("правки", "fixes"), T("правки (исполнитель)", "fixes (worker)"))];
  const label = T("одобрено", "approved");
  return [review, { tone: "ok", key: null, label, text: label + SIGN.ok, tip: T(`Раунд ${round.n}: одобрено, правок нет`, `Round ${round.n}: approved, no fixes`) }];
}

const SESSION_TONE: Record<string, MarkTone> = { working: "run", waiting: "wait", failed: "fail", idle: "idle" };

/** Sessions of earlier steps that the user needs on this one: the code during the review, the plan and its reviews during
 *  the discussion. On the step "Plan" the card itself opens the last session, so they are there only when the plan was
 *  reviewed or the interface was designed beside it. */
function leads(task: Task, step: number, access: Access): Mark[] {
  const found: [SessionStep, string][] = [];
  if (step === REVIEW) {
    const coding = sessionsOn(task, CODING, access).findLast((one) => !one.half);
    if (coding) found.push([coding, T("разработка", "development")]);
  } else if (step === PLAN || step === DISCUSSION) {
    const onPlan = sessionsOn(task, PLAN, access);
    const plan = onPlan.findLast((one) => one.kind === "claude" && one.role !== DESIGNER);
    const design = onPlan.findLast((one) => one.role === DESIGNER);
    const reviews = onPlan.filter((one) => one.kind === "reviewer");
    if (plan && (step === DISCUSSION || reviews.length || design)) {
      if (design) found.push([design, T("дизайн", "design")]);
      found.push([plan, T("план", "plan")]);
      reviews.forEach((one, index) => found.push([one, T("ревью плана", "plan review") + (reviews.length > 1 ? ` ${index + 1}` : "")]));
    }
  }
  return found.map(([session, label]) => {
    const tone = SESSION_TONE[session.state] ?? "done";
    const since = session.started_at ? " · " + time(session.started_at) : "";
    return { tone, key: session.key, label, text: label + SIGN[tone], tip: `${label}: ${markWord(tone)} · ${roleName(session.role)}${since}${openHint()}` };
  });
}

// ---- time and cycles ----

const minutesOn = (task: Task, step: number): number => task.steps?.find((one) => one.step === step)?.minutes ?? 0;

function cycleRole(role: string): string {
  if (role === "planner") return T("планировщик", "planner");
  if (role === DESIGNER) return T("дизайнер", "designer");
  if (role === "worker") return T("исполнитель", "worker");
  if (role === "reviewer") return T("ревьюер", "reviewer");
  return role === "subagents" ? T("сабагенты", "subagents") : role;
}

const byRole = (cycles: Record<string, number>): string =>
  Object.entries(cycles)
    .map(([role, n]) => `${cycleRole(role)} ${n}`)
    .join(", ");

export const cyclesTotal = (task: Task): number => Object.values(task.cycles ?? {}).reduce((sum, n) => sum + n, 0);

export const cyclesTip = (task: Task): string =>
  T(
    "Циклы модели — сколько раз весь контекст ушёл на сервер и вернулся ответ: ",
    "Model cycles — how many times the whole context went to the server and a reply came back: ",
  ) + byRole(task.cycles ?? {});

/** How long the task was on a step, and the model cycles there. */
export function stepSpent(task: Task, step: number): string {
  const spent = task.steps?.find((one) => one.step === step);
  if (!spent) return "";
  const waited =
    spent.human_minutes >= 1 ? T(` (из них ждала вас ${duration(spent.human_minutes)})`, ` (${duration(spent.human_minutes)} of it waiting for you)`) : "";
  const cycles = byRole(spent.cycles ?? {});
  const parts = [spent.minutes ? duration(spent.minutes) + waited : "", cycles && T("циклы модели — ", "model cycles: ") + cycles].filter(Boolean);
  return parts.length ? `${stepNames()[step]}: ${parts.join(" · ")}` : "";
}

/** How long the task is on its step; of a closed task when it closed. */
function whenOn(task: Task, step: number): string {
  const closedAt = task.state_at || task.updated_at;
  if (isEnded(task)) return task.state === "merged" || task.state === "cancelled" ? time(closedAt) : "";
  const minutes = minutesOn(task, step);
  return [minutes ? duration(minutes) : "", !task.rounds && task.review_lock ? T("на ревью", "in review") : ""].filter(Boolean).join(" · ");
}

/** The time in "Current steps": how long the step lasts, or when it began if that is not known. */
export function stepSince(task: Task): string {
  const minutes = Number.isInteger(task.stage) ? minutesOn(task, task.stage) : 0;
  return minutes ? duration(minutes) : time(task.state_at || task.updated_at);
}

// ---- the card of the current step ----

/** "claude/opus · high": the CLI, the model and the effort of a session. What is not known, or is the default of the CLI, is left out. */
function modelText({ tool, model, effort }: SessionStep): string {
  // the CLI already says "claude"; the same models in another CLI keep their name
  const name = model && (!tool || tool === "claude") ? shortModel(model) : model;
  return [[tool, name].filter(Boolean).join("/"), effort].filter(Boolean).join(" · ");
}

/** The model that works on the step. A session of an earlier step counts only while it works on this one: else the brick would
 *  promise its model for a step that another session does. */
function modelOn(task: Task, step: number): string {
  const session = isEnded(task) ? null : currentSession(task);
  const here = session && (session.step === step || step === DISCUSSION || ["working", "waiting"].includes(session.state));
  return here ? modelText(session) : "";
}

export interface StepCard {
  name: string;
  when: string;
  /** With its CLI and effort. */
  model: string;
  /** What a click opens. */
  session: SessionStep | null;
  openTip: string;
  spent: string;
  /** The sessions of the step itself, without the halves of the rounds. */
  own: SessionStep[];
  leads: Mark[];
  rounds: { n: number; halves: Mark[] }[];
}

export function stepCard(task: Task, access: Access): StepCard {
  const step = shownStep(task);
  const own = sessionsOn(task, step, access).filter((one) => !one.half);
  const session = headSession(task, access);
  let openTip = "";
  if (session) {
    const role = roleName(session.role);
    const at = session.started_at ? " · " + time(session.started_at) : "";
    const count = own.length > 1 ? T(` (сессий шага: ${own.length})`, ` (step sessions: ${own.length})`) : "";
    openTip = T("Открыть консоль — ", "Open the console — ") + role + at + count;
  }
  let name = stepNames()[step]!;
  if (task.state === "merged") name = T("Смержена", "Merged");
  if (task.state === "cancelled") {
    const at = ["очереди", "плане", "обсуждении", "реализации", "ожидании ревью", "ревью", "мерже", "готовности"][step];
    name = T(`Снята на ${at}`, `Cancelled at ${name}`);
  }
  return {
    name,
    when: whenOn(task, step),
    model: modelOn(task, step),
    session,
    openTip,
    spent: stepSpent(task, step),
    own,
    leads: leads(task, step, access),
    rounds: step === REVIEW ? roundsOf(task).map((round) => ({ n: round.n, halves: halves(round, access) })) : [],
  };
}

// ---- the window "All steps" ----

export interface StepRow {
  step: number;
  name: string;
  when: "past" | "current" | "future";
  /** The colour of the current step. */
  tone: "run" | "wait" | "fail" | "idle" | "ink" | "";
  text: string;
  spent: string;
  links: { key: string | null; label: string; tip: string; live: boolean }[];
}

const ROW_TONE: Partial<Record<TaskLook["kind"], StepRow["tone"]>> = { run: "run", wait: "wait", fail: "fail", hold: "idle", queue: "idle", blocked: "idle" };

/** Empty when the task has only one step. */
export function stepRows(task: Task, look: TaskLook, access: Access): StepRow[] {
  const shown = shownStep(task);
  const ended = isEnded(task);
  const names = stepNames();
  const rows: StepRow[] = [];
  for (let step = 0; step < STEPS; step++) {
    if (step !== shown && task.skipped?.includes(step)) continue;
    const when = ended || step < shown ? "past" : step === shown ? "current" : "future";
    const own = sessionsOn(task, step, access).filter((one) => !one.half);
    const links: StepRow["links"] = own.map((one, index) => ({
      key: one.key,
      label: roleName(one.role) + (own.length > 1 ? ` ${index + 1}` : ""),
      tip: roleName(one.role) + (one.started_at ? " · " + time(one.started_at) : "") + openHint(),
      live: one.state === "working",
    }));
    if (step === REVIEW) {
      for (const round of roundsOf(task)) {
        for (const half of halves(round, access)) {
          if (half.tone === "next") continue;
          links.push({ key: half.key, label: T("р", "r") + `${round.n} ${half.tone === "ok" ? half.label : half.text}`, tip: half.tip, live: half.tone === "run" });
        }
      }
    }
    const minutes = minutesOn(task, step);
    const text = when === "current" ? [whenOn(task, step), describe(task, look)].filter(Boolean).join(" · ") : minutes ? duration(minutes) : "";
    rows.push({ step, name: names[step]!, when, tone: when === "current" ? (ROW_TONE[look.kind] ?? "ink") : "", text, spent: stepSpent(task, step), links });
  }
  return rows.length > 1 ? rows : [];
}

/** The console shows a session of a step that the row does not show. */
export const opensOtherStep = (task: Task, opened: string, access: Access): boolean =>
  !!opened && sessionsOf(task, access).some((one) => one.key === opened && one.step !== shownStep(task));
