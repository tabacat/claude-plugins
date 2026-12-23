// What the user can do with a task, and what the windows of a task start with.
import { isClosed, isEnded } from "../../../lib/tasks.ts";
import type { Project, Task } from "../../../lib/types.ts";
import type { Access } from "./access.ts";
import type { Deps } from "./deps.ts";
import { newestFirst } from "./live.ts";

export type WaitAction = "approve" | "answer" | "retry" | "paths" | "open";

/** The open questions of the planner: a plan with them cannot be approved. */
export const questionsOf = (task: Task): string[] => (task.state === "plan_review" ? (task.questions ?? []) : []);

const PATHS = /защищ|protected|allow-path/i;
/** The words "permission denied" of the model's own rules are not about the paths of the queue. */
const NOT_PATHS = /classifier (denied|blocked)|auto[- ]mode classifier|permission (rule )?denied/i;

/** The buttons of a task that waits for the user, in their order. */
export function waitActions(task: Task, access: Access): WaitAction[] {
  const questions = questionsOf(task).length > 0;
  const session = access.sessions && !!task.session?.id;
  const needs = task.needs ?? "";
  const actions: WaitAction[] = [];
  if (task.state === "plan_review" && !questions && !task.plan_approved) actions.push("approve");
  if (questions && session) actions.push("answer");
  if (task.state === "needs_human") actions.push("retry");
  if (access.paths && (task.asks_paths || (PATHS.test(needs) && !NOT_PATHS.test(needs)))) actions.push("paths");
  if (session && !questions) actions.push("open");
  return actions;
}

export type MenuAction = "reviewer" | "terminal" | "paths" | "after" | "files" | "amend" | "pause" | "resume" | "cancel";

/** The items of the row menu by groups. `terminal`: the id of the session that a terminal can open. */
export function menuActions(task: Task, access: Access, terminal: string): MenuAction[][] {
  const sessions: MenuAction[] = [];
  if (access.sessions && task.reviewer_session) sessions.push("reviewer");
  if (access.sessions && terminal) sessions.push("terminal");
  if (isClosed(task)) return [sessions].filter((group) => group.length);
  const change: MenuAction[] = [];
  if (task.asks_paths && access.paths) change.push("paths");
  if (["new", "designing", "planning", "plan_check", "plan_review", "approved", "discussing", "needs_human"].includes(task.state)) change.push("after");
  if (access.files) change.push("files");
  change.push("amend", task.hold ? "resume" : "pause");
  return [sessions, change, ["cancel" as const]].filter((group) => group.length);
}

/** The paths in quotes in the text of a task that asks for them. */
export function pathsIn(text: string | null | undefined): string[] {
  const found = [...(text ?? "").matchAll(/[`"']([^`"'\s]+\/[^`"'\s]*)[`"']/g)].map(([, path]) => path!.replace(/^\.\//, "")).map((path) => (path.endsWith("/") ? path + "**" : path));
  return [...new Set(found)];
}

export const wantedPaths = (task: Task): string[] => (task.wants_paths?.length ? task.wants_paths : pathsIn(task.needs));

export const commaList = (text: string): string[] =>
  text
    .split(",")
    .map((item) => item.trim())
    .filter(Boolean);

export interface AfterOption {
  id: string;
  title: string;
  /** Null: the task is not in the panel. */
  label: string | null;
  chosen: boolean;
}

/** The tasks that this one can start after: the live ones of the project and everything it already waits for. */
export function afterOptions(deps: Deps, project: Project, task: Task): AfterOption[] {
  const chosen = new Set(task.depends_on ?? []);
  const local = (project.tasks ?? []).filter((one) => one.id !== task.id && (!isEnded(one) || chosen.has(one.id))).toSorted(newestFirst);
  const others = [...chosen].filter((id) => !local.some((one) => one.id === id));
  return [
    ...local.map((one) => ({ id: one.id, title: one.title, label: one.label, chosen: chosen.has(one.id) })),
    ...others.map((id) => ({ id, title: "", label: deps.taskOf(project, id)?.label ?? null, chosen: true })),
  ];
}

/** One request for each change: "id" adds a dependency, "-id" removes it. */
export function afterChanges(before: string[], now: string[]): string[] {
  return [...new Set(now)].filter((id) => !before.includes(id)).concat(before.filter((id) => !now.includes(id)).map((id) => "-" + id));
}

/** How many sessions of a project work at this moment. */
export const workingSessions = (project: Project): number =>
  (project.tasks ?? []).filter((task) => !isEnded(task)).reduce((sum, task) => sum + (task.sessions ?? []).filter((one) => one.state === "working").length, 0);

/** "github.com/acme/webshop" from the address of a git remote. */
export const shortOrigin = (url: string): string =>
  url
    .replace(/^[a-z+]+:\/\//i, "")
    .replace(/^[^@/]+@/, "")
    .replace(/^([^/:]+):(?!\d)/, "$1/")
    .replace(/\.git$/, "");
