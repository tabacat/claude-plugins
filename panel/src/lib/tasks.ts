// Questions about the tasks of a state that more than one part of the page asks.
import type { PanelState, Project, SessionStep, Task } from "./types.ts";

export const findProject = (state: PanelState | null, key: string): Project | undefined => state?.projects.find((project) => project.key === key);

export const findTask = (state: PanelState | null, key: string, id: string): Task | undefined =>
  findProject(state, key)?.tasks?.find((task) => task.id === id);

export const isClosed = (task: Task): boolean => ["merged", "done", "cancelled"].includes(task.state);

/** Nothing more will happen to it: a merged task still has the scripts after the merge. */
export const isEnded = (task: Task): boolean => (isClosed(task) && !task.scripts_pending) || task.state === "answered";

const LAST_STAGE = 7;

/** The step that the board shows for a task: the current one, of a closed task the last one. */
export const shownStep = (task: Task): number => Math.max(0, Math.min(task.stage ?? 0, LAST_STAGE));

/**
 * The session that a task opens when the user names none. The task's own session goes first while it waits for the user
 * and while the task needs a human: the question is there, also when the session reported it and ended its turn. The chat
 * of a reviewer takes no answer. Else the last one of the step. A step can have none, as the discussion of a plan: then
 * the task's own session again, because the last one that started can be the reviewer of the plan.
 */
export function currentSession(task: Task | undefined): SessionStep | null {
  if (!task) return null;
  const items = task.session_steps?.items ?? [];
  const id = task.session?.id;
  const own = id ? items.findLast((item) => item.kind === "claude" && item.sid === id) : undefined;
  if (own && (own.state === "waiting" || task.state === "needs_human")) return own;
  return items.findLast((item) => item.step === shownStep(task)) ?? own ?? items.at(-1) ?? null;
}

/** On the server two nodes can have projects of the same name. */
export const projectName = (project: Project): string =>
  project.node ? `${project.node.name || project.node.id} / ${project.name}` : project.name;

/** How many tasks wait for the user: the count on the tab and on the icon of the app. */
export const waitingCount = (state: PanelState | null): number =>
  state?.projects.reduce((sum, project) => sum + (project.tasks ?? []).filter((task) => task.needs).length, 0) ?? 0;

/** The task whose merge left no live task: the board becomes empty, and the user should know why. */
export function lastMerged(before: PanelState | null, now: PanelState): string | null {
  const key = (project: Project, task: Task) => `${project.key}|${task.id}`;
  const all = (state: PanelState | null) => state?.projects.flatMap((project) => (project.tasks ?? []).map((task) => ({ task, key: key(project, task) }))) ?? [];
  const live = new Set(all(before).filter(({ task }) => !isEnded(task)).map((row) => row.key));
  const rows = all(now);
  if (!live.size || rows.some(({ task }) => !isEnded(task))) return null;
  return rows.findLast((row) => row.task.state === "merged" && live.has(row.key))?.task.id ?? null;
}
