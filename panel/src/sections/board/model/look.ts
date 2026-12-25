// What a task is now: one decision for the dot, the word in the row and the colour of the card of its step.
import { isLostConnection } from "../../../lib/connection.ts";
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
  if (task.limit_hold) return look("hold", T("ждёт разрешения", "needs permission"), "idle");
  if (blockers.length) return look("blocked", T("ждёт задачу", "waiting for a task"), worst === "fail" ? "fail" : "idle", "blocked");
  if (waiting) return look("queue", T("в очереди", "queued"), "idle");
  // In other states (ready, in_review) the reviewer works without this session: only the line of `describe` tells.
  if (OWN_SESSION.has(state) && isLostConnection(task.session_error?.text)) return look("run", T("нет связи", "no connection"), "fail");
  return look("run", T("идёт", "running"), "moving");
}

/** The states in which the work is the current session itself. */
const OWN_SESSION = new Set(["designing", "planning", "in_progress", "discussing"]);

export const capital = (text: string): string => text.slice(0, 1).toUpperCase() + text.slice(1);

/** The error that stopped the session of the task, in plain words; empty without one. */
export function sessionErrorLine({ session_error: error }: Task): string {
  if (!error) return "";
  const at = time(error.at);
  if (isLostConnection(error.text))
    return T(`Связь с API пропала в ${at}, сессия агента остановилась`, `The connection to the API was lost at ${at}, the agent's session stopped`);
  return T(`Ход агента в ${at} закончился ошибкой: ${error.text}`, `The agent's turn ended with an error at ${at}: ${error.text}`);
}

/**
 * What happens to the task, in plain words. Empty: a state that this panel does not know. A session error comes first: the
 * card cuts off a long text.
 */
export function describe(task: Task, look: TaskLook): string {
  return [sessionErrorLine(task), stateText(task, look)].filter(Boolean).join("\n");
}

/** Which limit stops a task that needs the user for another reason too, for example after his "Retry"; empty without one. */
export const limitLine = ({ limit_hold: hold, needs, activity }: Task): string => (hold && needs && activity ? capital(activity) : "");

function stateText(task: Task, look: TaskLook): string {
  if (task.state === "needs_human")
    return [capital(task.needs || T("нужен человек", "needs you")), task.action && T("Что сделать: ", "What to do: ") + task.action, limitLine(task)].filter(Boolean).join("\n");
  if (task.needs) return [capital(task.needs), limitLine(task)].filter(Boolean).join("\n");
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
