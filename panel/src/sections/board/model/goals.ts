// A goal (a task of kind "goal"): its session sets the tasks of a round, waits for them and decides the next round.
import { duration } from "../../../lib/format.ts";
import { pl, plRu, T } from "../../../lib/lang.svelte.ts";
import { isClosed, isEnded } from "../../../lib/tasks.ts";
import type { GoalInfo, GoalRound, Project, Task } from "../../../lib/types.ts";
import type { WordTone } from "./look.ts";

export type GoalTask = Task & { goal_info: GoalInfo };

export const isGoal = (task: Task): task is GoalTask => task.kind === "goal" && !!task.goal_info;

export const tasksWord = (n: number): string => T(`${n} ${plRu(n, "задача", "задачи", "задач")}`, `${n} ${pl(n, "task", "tasks")}`);
export const roundsWord = (n: number): string => T(`${n} ${plRu(n, "круг", "круга", "кругов")}`, `${n} ${pl(n, "round", "rounds")}`);

/** The goal waits for an answer, or its rounds are used up. */
export const goalNeedsYou = (goal: GoalTask): boolean => goal.goal_info.state === "human" || goal.goal_info.state === "out";
export const goalEnded = (goal: GoalTask): boolean => goal.goal_info.state === "reached" || goal.goal_info.state === "stopped";

/** A task that a goal set. It is in the row of the goal while the goal runs, and until it ends itself. */
export function isGoalChild(project: Project, task: Task): boolean {
  const goal = task.goal ? project.tasks?.find((one) => one.id === task.goal) : undefined;
  return !!goal && isGoal(goal) && (!isEnded(goal) || isEnded(task));
}

/** The round that the goal shows: while its session decides, that is the round after the last one. */
export function currentRound(goal: GoalTask): number {
  const { state, round, max } = goal.goal_info;
  const next = state === "deciding" || (state === "human" && goal.state === "goal_working");
  return Math.max(1, next ? Math.min((round || 0) + 1, max || (round || 0) + 1) : round || 0);
}

export interface RoundCount {
  round: number;
  summary: string;
  tasks: string[];
  total: number;
  merged: number;
  running: number;
  human: number;
}

const counted = (entry: GoalRound): RoundCount => ({
  round: entry.round,
  summary: entry.summary || "",
  tasks: entry.tasks ?? [],
  total: entry.total ?? 0,
  merged: entry.merged ?? 0,
  running: entry.running ?? 0,
  human: entry.human ?? 0,
});

/** From the log of the goal; a round that is not there yet is counted from the tasks of the board. */
export function roundCount(project: Project, goal: GoalTask, round: number): RoundCount {
  const entry = goal.goal_info.log?.find((one) => one.round === round);
  if (entry) return counted(entry);
  const tasks = (project.tasks ?? []).filter((task) => task.goal === goal.id && (task.goal_round || 1) === round);
  const count = (is: (task: Task) => boolean) => tasks.filter(is).length;
  return {
    round,
    summary: "",
    tasks: tasks.map((task) => task.id),
    total: tasks.length,
    merged: count((task) => task.state === "merged" || task.state === "done"),
    running: count((task) => !isClosed(task) && task.state !== "needs_human"),
    human: count((task) => task.state === "needs_human"),
  };
}

/** The rounds of the log in order, with the current one even when its session still sets the tasks. */
export function roundLog(project: Project, goal: GoalTask): RoundCount[] {
  const round = currentRound(goal);
  const log = (goal.goal_info.log ?? []).map(counted).sort((a, b) => a.round - b.round);
  return log.some((one) => one.round === round) ? log : [...log, roundCount(project, goal, round)];
}

/** `human`: the goal itself waits for the user in this round. */
export function roundResult(round: RoundCount, human = false): string {
  if (round.running > 0) return T(`идут ${round.running}`, `${round.running} running`);
  if (round.human > 0 || (!round.total && human)) return T("ждёт человека", "waits for a human");
  if (!round.total) return T("решает", "deciding");
  if (round.merged === round.total) return round.total === 1 ? T("смержена", "merged") : T("все смержены", "all merged");
  return T(`смержено ${round.merged} из ${round.total}`, `${round.merged} of ${round.total} merged`);
}

export interface RoundRow {
  round: number;
  when: "past" | "current" | "future";
  summary: string;
  result: string;
  /** What is in an open past round. A task that the board no longer has is null. */
  tasks: { id: string; task: Task | null }[];
}

/** Every round of the goal: the past ones, the current one and those up to the limit. A goal that ended has no future rounds. */
export function roundRows(project: Project, goal: GoalTask): RoundRow[] {
  const { state, max } = goal.goal_info;
  const now = currentRound(goal);
  const log = new Map(roundLog(project, goal).map((one) => [one.round, one]));
  const known = Math.max(now, ...log.keys());
  const last = state === "stopped" ? now : state === "reached" ? known : Math.max(max || 0, known);
  return Array.from({ length: last }, (_, index) => {
    const round = index + 1;
    const when = state === "reached" || round < now ? "past" : round === now ? "current" : "future";
    const entry = log.get(round);
    if (when === "future" || !entry) return { round, when, summary: when === "future" ? T("впереди", "ahead") : "", result: "", tasks: [] };
    const result =
      when === "past" && !entry.total
        ? T("задач не было", "no tasks")
        : roundResult(entry, when === "current" && state === "human") + (entry.total ? " · " + tasksWord(entry.total) : "");
    const tasks = entry.tasks
      .map((id) => ({ id, task: project.tasks?.find((one) => one.id === id) ?? null }))
      .filter(({ task }) => !task || task.state === "merged" || task.state === "done");
    return { round, when, summary: entry.summary || entry.tasks.join(", "), result, tasks };
  });
}

export function goalLabel(goal: GoalTask): string {
  const { max, finished, tasks } = goal.goal_info;
  const round = currentRound(goal);
  return T(`цель · круг ${round} из ${max} · сделано ${finished}/${tasks}`, `goal · round ${round} of ${max} · done ${finished}/${tasks}`);
}

export function goalWord(goal: GoalTask): { word: string; tone: WordTone } {
  switch (goal.goal_info.state) {
    case "waiting":
      return { word: T("идёт", "running"), tone: "goal" };
    case "human":
      return { word: T("ждёт вас", "waiting for you"), tone: "waiting" };
    case "reached":
      return { word: T("достигнута", "reached"), tone: "ok" };
    case "out":
      return { word: T("застряла", "stuck"), tone: "fail" };
    case "stopped":
      return { word: T("снята", "cancelled"), tone: "fail" };
    default:
      return { word: T("решает круг", "deciding"), tone: "goal" };
  }
}

const waitedMinutes = (task: Task): number => Math.max(0, (Date.now() - Date.parse(task.state_at || task.updated_at)) / 60_000) || 0;

/** The card of a goal in "Current steps": how far it is. */
export function goalStep(project: Project, goal: GoalTask): { name: string; when: string; note: string } {
  const { state, max, log, text } = goal.goal_info;
  const card = goalCard(project, goal);
  if (state === "out") return card;
  if (state === "human") return { ...card, name: T("Цели нужен человек", "The goal needs a human") };
  const now = currentRound(goal);
  const { running } = roundCount(project, goal, now);
  return {
    name: T(`Круг ${now} из ${max}`, `Round ${now} of ${max}`),
    when: state === "waiting" ? T(`идут ${tasksWord(running)}`, `${tasksWord(running)} running`) : T("решает круг", "deciding the round"),
    note: (log ?? []).toSorted((a, b) => a.round - b.round).findLast((one) => one.summary)?.summary || text || "",
  };
}

/** The card of the goal session: what it does now. */
export function goalCard(project: Project, goal: GoalTask): { name: string; when: string; note: string } {
  const { state, round, max, log } = goal.goal_info;
  const now = currentRound(goal);
  switch (state) {
    case "waiting": {
      const { running, total } = roundCount(project, goal, now);
      return {
        name: T(`Ждёт круг ${now}`, `Waits for round ${now}`),
        when: T(`идут ${running} из ${total}`, `${running} of ${total} running`),
        note: T("Когда задачи круга закончатся, сессию цели разбудят с их итогами.", "When the round's tasks finish, the goal session is woken with their results."),
      };
    }
    case "human":
      return {
        name: T("Нужен человек", "A human is needed"),
        when: T("ждёт ", "waiting ") + duration(waitedMinutes(goal)),
        note: goal.needs || T("Цели нужен ваш ответ.", "The goal needs your answer."),
      };
    case "reached":
      return {
        name: T("Цель достигнута", "Goal reached"),
        when: T("за ", "in ") + roundsWord(round),
        note:
          goal.answer ||
          (log ?? []).toSorted((a, b) => a.round - b.round).findLast((one) => one.summary)?.summary ||
          T("Сессия цели подтвердила результат.", "The goal session confirmed the result."),
      };
    case "out":
      return {
        name: T("Круги кончились", "Out of rounds"),
        when: T(`${round} из ${max}`, `${round} of ${max}`),
        note: T(
          `Цель не достигнута за ${roundsWord(max)}: можно дать ещё круги или снять цель.`,
          `The goal was not reached in ${roundsWord(max)}: you can give more rounds or cancel the goal.`,
        ),
      };
    case "stopped":
      return {
        name: T("Цель снята", "Goal cancelled"),
        when: roundsWord(round),
        note: T("Сессия цели остановлена: новых кругов не будет.", "The goal session is stopped: no more rounds."),
      };
    default:
      return {
        name: T(`Решает круг ${now}`, `Deciding round ${now}`),
        when: T("сессия цели работает", "the goal session is working"),
        note:
          now > 1
            ? T(`Смотрит итоги круга ${now - 1} и ставит задачи следующего.`, `Reviews the results of round ${now - 1} and queues the tasks of the next one.`)
            : T("Сессия цели изучает проект и ставит задачи первого круга.", "The goal session studies the project and queues the tasks of the first round."),
      };
  }
}
