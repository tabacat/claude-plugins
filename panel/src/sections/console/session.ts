// What a console tab needs to know about the sessions of its task: `session_steps` of the state.
import { T } from "../../lib/lang.svelte.ts";
import type { ConsoleKind, SessionStep, Task } from "../../lib/types.ts";

/** The shared coordinator belongs to no project: its consoles in the service have this one. */
export const HOME = "~home";
const LAST_STAGE = 7;
const CHAIN_MAX = 50;

/** One tab for the shared coordinator, for the chat of a project and for a task. */
export const tabKey = (project: string, task?: string | null): string => (project === HOME ? "h" : task ? `t|${project}|${task}` : `c|${project}`);

export const sessionItems = (task: Task | undefined): SessionStep[] => task?.session_steps?.items ?? [];

export const isLive = (item: SessionStep | null | undefined): boolean => !!item && ["working", "waiting", "idle"].includes(item.state);

/**
 * The session that a tab of the task shows. A chat is of a task session or of a reviewer. A reviewer session runs several
 * rounds: the last one says its state.
 */
export function itemOf(items: SessionStep[], kind: ConsoleKind, sid: string | null): SessionStep | null {
  const last = (of: SessionStep["kind"]) => items.findLast((item) => item.kind === of && item.sid === sid) ?? null;
  if (kind === "chat") return last("claude") ?? last("reviewer");
  return last(kind === "reviewer" ? "reviewer" : "claude");
}

/** The session that goes on with the work of `sid`, at the end of the chain; null when there is none. */
export function continuation(items: SessionStep[], sid: string | null): string | null {
  let at = sid;
  let last: string | null = null;
  for (let i = 0; i < CHAIN_MAX && at; i++) {
    const next = items.find((item) => item.kind === "claude" && item.continues === at);
    if (!next || next.sid === sid) break;
    last = at = next.sid;
  }
  return last;
}

/** The current session of a task: the last one of its step, else the last one that it had. */
export function currentItem(task: Task | undefined): SessionStep | null {
  const items = sessionItems(task);
  const step = Math.max(0, Math.min(task?.stage ?? 0, LAST_STAGE));
  return items.findLast((item) => item.step === step) ?? items.at(-1) ?? null;
}

/** The names of the unfinished tasks that this one waits for. */
export const blockers = (task: Task | undefined): string[] => (task?.waits_for ?? []).map((name) => name.replace(/ \([^()]*\)$/, ""));

const ROLES: Record<string, () => string> = {
  planner: () => T("планировщик", "planner"),
  designer: () => T("дизайнер", "designer"),
  worker: () => T("исполнитель", "worker"),
  reviewer: () => T("ревьюер opencode", "opencode reviewer"),
};
export const roleName = (role: string): string => ROLES[role]?.() ?? role;

/** The role of a session that is not in `session_steps`, as the task itself names it. */
const TASK_ROLES: Record<string, () => string> = {
  planner: () => T("планировщик", "planner"),
  designer: () => T("дизайнер", "designer"),
  worker: () => T("исполнитель", "worker"),
  reviewer: () => T("ревьюер", "reviewer"),
  coordinator: () => T("координатор", "coordinator"),
};
export const taskRole = (role: string | null | undefined): string => TASK_ROLES[role ?? ""]?.() ?? "";

const decides = (task: Task | undefined, item: SessionStep): boolean => task?.kind === "goal" && item.role === "planner";

export const itemRole = (task: Task | undefined, item: SessionStep): string =>
  decides(task, item) ? T("сессия цели", "goal session") : roleName(item.role);

/** The planner of a goal decides after each round: its sessions are rounds. */
export function itemLabel(task: Task | undefined, item: SessionStep): string {
  if (!decides(task, item)) return item.label || "";
  const round = sessionItems(task).filter((other) => decides(task, other)).indexOf(item) + 1;
  return T(`Круг ${round} · решение`, `Round ${round} · decision`);
}

export interface SessionGroup {
  name: string;
  rows: { item: SessionStep; label: string; role: string }[];
}

/** The sessions of a task under the names of their steps, in their order. */
export function sessionGroups(task: Task | undefined): SessionGroup[] {
  const groups: SessionGroup[] = [];
  for (const item of sessionItems(task)) {
    const name = item.half && item.round ? T(`Ревью, раунд ${item.round}`, `Review, round ${item.round}`)
      : decides(task, item) ? itemLabel(task, item)
      : (item.label || "").split(" · ")[0]!.replace(/\s+\d+$/, "");
    if (groups.at(-1)?.name !== name) groups.push({ name, rows: [] });
    const label = decides(task, item) ? T("решение", "decision") : (item.label || "").replace(/^[рr]\d+ · /, "");
    groups.at(-1)!.rows.push({ item, label, role: itemRole(task, item) });
  }
  return groups;
}
