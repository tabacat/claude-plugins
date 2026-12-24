// The tasks that have not ended: one list for the cards of "Current steps", the counts of the frame and the rows of the
// projects, so that the numbers agree everywhere.
import { T } from "../../../lib/lang.svelte.ts";
import { isEnded, projectName } from "../../../lib/tasks.ts";
import type { PanelState, Project, ProjectGroup, Task } from "../../../lib/types.ts";
import { type ProjectSort, sortProjects } from "../../../lib/ui.svelte.ts";
import { Deps, type Ref, refOf } from "./deps.ts";
import { currentRound, goalNeedsYou, type GoalTask, isGoal, isGoalChild, roundCount } from "./goals.ts";
import { lookOf, type TaskKind, type TaskLook } from "./look.ts";

const DEPS = new WeakMap<PanelState, Deps>();

/** A state never changes, so its dependencies are built once. */
export function depsOf(state: PanelState | null): Deps {
  if (!state) return new Deps(null);
  let deps = DEPS.get(state);
  if (!deps) DEPS.set(state, (deps = new Deps(state)));
  return deps;
}

export type LiveKind = TaskKind | "goal";
export type LiveGroup = "goal" | "wait" | "run" | "rest";

export interface LiveTask {
  project: Project;
  task: Task;
  ref: Ref;
  look: TaskLook;
  /** A task that waits for the user is "wait" even when it is paused: its buttons must not be lost. */
  kind: LiveKind;
  group: LiveGroup;
}

export function liveTasks(deps: Deps, project: Project): LiveTask[] {
  if (project.error) return [];
  return (project.tasks ?? [])
    .filter((task) => !isEnded(task))
    .map((task) => {
      const look = lookOf(deps, project, task);
      let kind: LiveKind = look.kind === "fail" ? "fail" : task.needs ? "wait" : look.kind;
      if (isGoal(task)) kind = !goalNeedsYou(task) ? "goal" : task.goal_info.state === "out" ? "fail" : "wait";
      const group: LiveGroup =
        kind === "goal" ? "goal" : kind === "fail" || kind === "wait" ? "wait" : kind === "queue" || kind === "hold" || kind === "blocked" ? "rest" : "run";
      return { project, task, ref: refOf(project.key, task.id), look, kind, group };
    });
}

export const newestFirst = (a: Task, b: Task): number => (b.created_at || b.updated_at || "").localeCompare(a.created_at || a.updated_at || "");

const lastChangedFirst = (a: Task, b: Task): number => (b.updated_at || b.created_at || "").localeCompare(a.updated_at || a.created_at || "");

export interface Rows {
  active: Task[];
  ended: Task[];
  /** The line that opens and folds `ended`. */
  endedText: string;
}

function endedLine(ended: Task[]): string {
  const words = { merged: T("смержено", "merged"), done: T("выполнено", "done"), answered: T("ответ дан", "answered"), cancelled: T("снято", "cancelled") };
  const parts = Object.entries(words).flatMap(([state, word]) => {
    const count = ended.filter((task) => task.state === state).length;
    return count ? `${word} ${count}` : [];
  });
  return T(`Завершённые задачи: ${ended.length} (${parts.join(", ")})`, `Finished tasks: ${ended.length} (${parts.join(", ")})`);
}

/** The rows of a project: a task of a goal is inside the row of the goal. */
export function boardRows(project: Project): Rows {
  const top = (project.tasks ?? []).filter((task) => !isGoalChild(project, task));
  // By creation: by the last change the rows would jump at each new step.
  const active = top.filter((task) => !isEnded(task)).sort((a, b) => Number(isGoal(b)) - Number(isGoal(a)) || newestFirst(a, b));
  const ended = top.filter(isEnded).sort(lastChangedFirst);
  return { active, ended, endedText: endedLine(ended) };
}

/** Why the current round has no rows. */
function noTasks(project: Project, goal: GoalTask, round: number): string {
  switch (goal.goal_info.state) {
    case "reached":
      return T("Все круги закрыты.", "All rounds are closed.");
    case "human":
      return T(`Круг ${round} начнётся после вашего ответа.`, `Round ${round} starts after your answer.`);
    case "deciding":
      return T(`Задачи круга ${round} появятся, когда сессия цели их поставит.`, `The tasks of round ${round} appear when the goal session queues them.`);
    case "waiting": {
      const { running } = roundCount(project, goal, round);
      return T(`Задачи круга ${round} идут: ${running}.`, `The tasks of round ${round} are running: ${running}.`);
    }
    default:
      return T("Задач в этом круге нет.", "No tasks in this round.");
  }
}

/** The rows of the current round, with the tasks of earlier rounds that still run; `none` says why there are no rows. */
export function goalTasks(project: Project, goal: GoalTask): Rows & { none: string } {
  const round = currentRound(goal);
  const children = (project.tasks ?? []).filter((task) => task.goal === goal.id && isGoalChild(project, task));
  const active = children.filter((task) => !isEnded(task)).sort(newestFirst);
  const ended = children.filter((task) => isEnded(task) && (task.goal_round || 1) === round).sort(lastChangedFirst);
  return { active, ended, endedText: endedLine(ended), none: noTasks(project, goal, round) };
}

export interface Selection {
  scoped: boolean;
  project: string;
  group: string;
  projectSort: ProjectSort;
}

export const selectedGroup = (state: PanelState | null, selection: Pick<Selection, "group">): ProjectGroup | undefined =>
  selection.group ? state?.project_groups?.find((one) => one.id === selection.group) : undefined;

/** What the selection on the left leaves. */
export function projectsIn(state: PanelState | null, selection: Pick<Selection, "project" | "group">): Project[] {
  const group = selectedGroup(state, selection);
  return (state?.projects ?? []).filter((project) => (selection.project ? project.key === selection.project : !group || group.keys.includes(project.key)));
}

export const LIVE_GROUPS: LiveGroup[] = ["goal", "wait", "run", "rest"];

/** The cards of "Current steps": goals first, then what is stuck, then in the order of the projects and the newest first. */
export function currentSteps(state: PanelState | null, selection: Selection): LiveTask[] {
  const deps = depsOf(state);
  const projects = selection.scoped ? projectsIn(state, selection) : (state?.projects ?? []);
  const order = new Map(sortProjects(projects, selection.projectSort).map((project, index) => [project.key, index]));
  const first = (is: boolean) => (is ? 0 : 1);
  return projects
    .flatMap((project) => liveTasks(deps, project))
    .sort(
      (a, b) =>
        LIVE_GROUPS.indexOf(a.group) - LIVE_GROUPS.indexOf(b.group) ||
        first(isGoal(a.task)) - first(isGoal(b.task)) ||
        first(a.kind === "fail") - first(b.kind === "fail") ||
        order.get(a.project.key)! - order.get(b.project.key)! ||
        newestFirst(a.task, b.task),
    );
}

export interface Counts {
  fail: number;
  wait: number;
  run: number;
  goal: number;
  rest: number;
  /** All tasks. A goal is not one: its tasks are. */
  live: number;
  /** Tasks and goals that need the user. */
  needs: number;
}

export function countTasks(tasks: LiveTask[]): Counts {
  const counts: Counts = { fail: 0, wait: 0, run: 0, goal: 0, rest: 0, live: 0, needs: 0 };
  for (const { task, kind, group } of tasks) {
    if (group === "wait") counts.needs++;
    if (isGoal(task)) continue;
    counts.live++;
    if (kind === "fail") counts.fail++;
    else if (group === "wait") counts.wait++;
    else if (group === "rest") counts.rest++;
    else if (task.goal) counts.goal++;
    else counts.run++;
  }
  return counts;
}

export type BarPart = "fail" | "wait" | "run" | "goal" | "rest";

/** The bar in the row of a project. */
export function barParts(counts: Counts): { parts: [BarPart, number][]; label: string } {
  const words: Record<BarPart, string> = {
    fail: T("застряли", "stuck"),
    wait: T("ждут вас", "waiting for you"),
    run: T("идут", "running"),
    goal: T("ведёт цель", "led by a goal"),
    rest: T("в очереди или на паузе", "queued or paused"),
  };
  const parts = (Object.keys(words) as BarPart[]).filter((part) => counts[part]).map((part): [BarPart, number] => [part, counts[part]]);
  return { parts, label: parts.map(([part, n]) => `${words[part]}: ${n}`).join(" · ") || T("задач нет", "no tasks") };
}

export interface Summary {
  tone: "" | "fail" | "wait" | "goal" | "none";
  text: string;
}

/** The one thing about a project that matters most now. */
export function projectSummary(project: Project, counts: Counts): Summary {
  if (project.error) return { tone: "fail", text: project.error };
  if (project.paused) return { tone: "", text: T("очередь на паузе", "queue paused") };
  const hold = project.review_hold;
  // The server names each cause that is not a red branch: runners offline, a GitHub outage.
  if (hold?.title) return { tone: "wait", text: hold.title };
  if (hold)
    return hold.rerun
      ? { tone: "", text: T(`перезапуск сборки ${project.base}`, `rerun of the ${project.base} build`) }
      : { tone: "fail", text: T(`${project.base} красная`, `${project.base} is red`) };
  const goal = project.tasks?.find((task) => isGoal(task) && !isEnded(task));
  if (goal && isGoal(goal) && goalNeedsYou(goal)) return { tone: "wait", text: T("цель ждёт вас", "the goal is waiting for you") };
  if (counts.needs) return { tone: "wait", text: T(`ждут вас: ${counts.needs} из ${counts.live}`, `waiting for you: ${counts.needs} of ${counts.live}`) };
  if (goal && isGoal(goal)) {
    const { round, max } = goal.goal_info;
    return { tone: "goal", text: T(`цель: круг ${round}/${max} · задач: ${counts.live}`, `goal: round ${round}/${max} · tasks: ${counts.live}`) };
  }
  if (counts.live) return { tone: "", text: T(`задач: ${counts.live}`, `tasks: ${counts.live}`) };
  return { tone: "none", text: T("задач нет", "no tasks") };
}

export function groupSummary(projects: Project[], counts: Counts): Summary {
  const red = projects.filter(({ review_hold: hold }) => hold && !hold.rerun && !hold.title).map(projectName);
  if (red.length) return { tone: "fail", text: red.join(", ") + T(": ветка красная", ": the branch is red") };
  const causes = new Set(projects.flatMap((project) => project.review_hold?.title || []));
  if (causes.size) {
    const held = (cause: string) => projects.filter((project) => project.review_hold?.title === cause).map(projectName);
    return { tone: "wait", text: [...causes].map((cause) => `${held(cause).join(", ")}: ${cause}`).join("; ") };
  }
  if (counts.needs) return { tone: "wait", text: T(`ждут вас: ${counts.needs} · задач: ${counts.live}`, `waiting for you: ${counts.needs} · tasks: ${counts.live}`) };
  const running = counts.run + counts.goal;
  if (counts.live) return { tone: "", text: T(`задач: ${counts.live}`, `tasks: ${counts.live}`) + (running ? T(` · идут ${running}`, ` · ${running} running`) : "") };
  return { tone: "none", text: T("задач нет", "no tasks") };
}

export const allSummary = (counts: Counts): Summary => ({
  tone: counts.needs ? "wait" : "",
  text: T(`задач в работе: ${counts.live}`, `tasks in progress: ${counts.live}`) + (counts.needs ? T(` · ждут вас: ${counts.needs}`, ` · waiting for you: ${counts.needs}`) : ""),
});
