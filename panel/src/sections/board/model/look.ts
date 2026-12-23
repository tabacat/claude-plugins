// What a task is now: one decision for the dot, the word in the row and the colour of the card of its step.
import { time } from "../../../lib/format.ts";
import { T } from "../../../lib/lang.svelte.ts";
import type { Project, Task } from "../../../lib/types.ts";
import { type Blocker, type Deps, worstBlocker } from "./deps.ts";

export type TaskKind = "run" | "wait" | "fail" | "hold" | "queue" | "blocked" | "merged" | "ok" | "cancelled";
export type WordTone = "moving" | "waiting" | "fail" | "idle" | "merged" | "ok" | "goal";
export type DotTone = "moving" | "waiting" | "fail" | "idle" | "merged" | "ok" | "blocked" | "cancelled" | "goal";

export interface TaskLook {
  kind: TaskKind;
  word: string;
  tone: WordTone;
  dot: DotTone;
  /** Only of a task that has not started. */
  blockers: Blocker[];
  worst: "fail" | "wait" | "run" | "";
}

export function lookOf(deps: Deps, project: Project, task: Task): TaskLook {
  const { state } = task;
  const waiting = state === "new" || state === "approved";
  const blockers = waiting ? deps.blockers(project, task) : [];
  const worst = worstBlocker(blockers);
  const look = (kind: TaskKind, word: string, tone: WordTone, dot: DotTone = tone): TaskLook => ({ kind, word, tone, dot, blockers, worst });

  if (state === "merged") return look("merged", T("смержена", "merged"), "merged");
  if (state === "done") return look("ok", T("выполнена", "done"), "ok");
  if (state === "answered") return look("ok", T("ответ дан", "answered"), "ok");
  if (state === "cancelled") return look("cancelled", T("снята", "cancelled"), "fail", "cancelled");
  if (state === "needs_human") return look("fail", T("застряла", "stuck"), "fail");
  if (task.hold) return look("hold", T("на паузе", "paused"), "idle");
  if (task.needs) return look("wait", T("ждёт вас", "waiting for you"), "waiting");
  if (blockers.length) return look("blocked", T("ждёт задачу", "waiting for a task"), worst === "fail" ? "fail" : "idle", "blocked");
  if (waiting) return look("queue", T("в очереди", "queued"), "idle");
  return look("run", T("идёт", "running"), "moving");
}

export const capital = (text: string): string => text.slice(0, 1).toUpperCase() + text.slice(1);

/** What happens to the task, in plain words. Empty: a state that this panel does not know. */
export function describe(task: Task, look: TaskLook): string {
  if (task.state === "needs_human")
    return capital(task.needs || T("нужен человек", "needs you")) + (task.action ? "\n" + T("Что сделать: ", "What to do: ") + task.action : "");
  if (task.needs) return capital(task.needs);
  if (look.blockers.length) return T("Начнётся после:", "Starts after:");
  const at = time(task.state_at || task.updated_at);
  switch (task.state) {
    case "merged":
      return T(`Смержена ${at}`, `Merged ${at}`);
    case "done":
      return T(`Выполнена ${at}`, `Done ${at}`);
    case "answered":
      return T(`Ответ дан ${at}`, `Answered ${at}`);
    case "cancelled":
      return T(`Снята ${at}`, `Cancelled ${at}`);
  }
  if (task.activity) return capital(task.activity);
  switch (task.state) {
    case "new":
      return T("Ждёт свободного места в очереди.", "Waiting for a free slot in the queue.");
    case "designing":
      return T("Дизайнер делает интерфейс: он виден в предпросмотре проекта.", "The designer works on the interface: the project's preview shows it.");
    case "planning":
      return T("Планировщик изучает код и пишет план.", "The planner reads the code and writes the plan.");
    case "approved":
      return T("План одобрен, ждёт свободного исполнителя.", "The plan is approved, waiting for a free worker.");
    case "in_progress":
      return T("Исполнитель пишет код и прогоняет проверки.", "The worker writes the code and runs the checks.");
    case "ready":
      return T("PR ждёт ревьюера.", "The PR is waiting for the reviewer.");
    case "in_review":
      return task.rounds
        ? T(`Ревьюер читает изменения, раунд ${task.rounds} из ${task.max_rounds}.`, `The reviewer reads the changes, round ${task.rounds} of ${task.max_rounds}.`)
        : T("Ревьюер читает изменения.", "The reviewer reads the changes.");
    case "discussing":
      return T("Идёт обсуждение в сессии.", "A discussion is going on in the session.");
  }
  return "";
}
