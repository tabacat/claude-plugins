// The words and the colour of a tab, the same in the strip, in the header and in the collapsed column.
import { T } from "../../lib/lang.svelte.ts";
import type { Panel } from "../../lib/panel.svelte.ts";
import { projectName, findProject } from "../../lib/tasks.ts";
import type { SessionStep, Task } from "../../lib/types.ts";
import type { Chat } from "./chat/chat.svelte.ts";
import { modelOf } from "./chat/feed.ts";
import { blockers, HOME, itemLabel, itemRole, roleName, taskRole } from "./session.ts";
import type { Tab } from "./tab.svelte.ts";

export type Tone = "" | "run" | "wait" | "fail";

export interface TabInfo {
  role: string;
  word: string;
  tone: Tone;
}

/** The state of a session in the list of the task. */
export const itemTone = ({ state }: SessionStep): Tone => (state === "working" ? "run" : state === "waiting" ? "wait" : state === "failed" ? "fail" : "");

export const tabName = (tab: Tab): string => tab.task ?? T("Координатор", "Coordinator");

const waitsForTurn = () => T("ждёт хода", "idle");
const running = () => T("идёт", "running");
const waitsForAnswer = () => T("ждёт ответа", "waiting for your answer");

function chatState({ phase, status }: Chat): Omit<TabInfo, "role"> {
  if (phase === "gone") return { word: T("сессии нет", "no session"), tone: "fail" };
  if (phase === "error") return { word: T("нет связи", "disconnected"), tone: "fail" };
  if (phase !== "ready") return { word: T("подключение…", "connecting…"), tone: "" };
  switch (status?.status) {
    case "running": return { word: running(), tone: "run" };
    case "waiting": return { word: waitsForAnswer(), tone: "wait" };
    case "failed": return { word: T("упала", "failed"), tone: "fail" };
    case "stopped": return { word: T("завершена", "ended"), tone: "" };
    default: return { word: waitsForTurn(), tone: "" };
  }
}

function tabState(tab: Tab, task: Task | undefined, item: SessionStep | null): Omit<TabInfo, "role"> {
  if (tab.state === "none") return { word: T("сессии ещё нет", "no session yet"), tone: "" };
  if (tab.kind === "chat" && tab.chat) return chatState(tab.chat);
  if (tab.conn === "connecting") return { word: T("подключение…", "connecting…"), tone: "" };
  if (tab.conn === "stale") return { word: T("панель обновилась", "panel updated"), tone: "fail" };
  if (tab.conn === "error") return { word: T("нет связи", "disconnected"), tone: "fail" };
  if (tab.state === "exited") return { word: T("завершена", "ended"), tone: tab.exitCode ? "fail" : "" };
  // Only the session itself says that it waits: the task can wait for the user for other reasons.
  if (task?.session && task.session.id === tab.sid && task.session.waiting) return { word: waitsForAnswer(), tone: "wait" };
  return item?.state === "idle" ? { word: waitsForTurn(), tone: "" } : { word: running(), tone: "run" };
}

export function tabInfo(tab: Tab): TabInfo {
  const { taskData: task, item } = tab;
  const seen = task?.session?.id === tab.sid ? task?.session : task?.sessions?.find((session) => session.id === tab.sid);
  const role = !tab.task ? T("чат", "chat") : item ? itemRole(task, item) : taskRole(seen?.role ?? (tab.kind === "chat" ? tab.role : null));
  return { role, ...tabState(tab, task, item) };
}

/** The model of the session in the tab. A terminal does not tell it: the task knows the one of its session. */
export function tabModel({ kind, chat, sid, taskData }: Tab): string {
  const own = kind === "chat" && chat ? modelOf(chat.events, chat.status) : "";
  return own || (sid && taskData?.sessions?.find((session) => session.id === sid)?.model) || "";
}

export type DotTone = Tone | "coordinator";

/** The coordinator has a colour of its own while it runs. */
export const tabDot = (tab: Tab, { tone }: TabInfo): DotTone => (tab.kind === "coordinator" && tone === "run" ? "coordinator" : tone);

/** What stands after the name in the strip: which session of the task it is. */
export const tabSession = (tab: Tab): string => (tab.item ? itemLabel(tab.taskData, tab.item) : "");

/** The role in the header; a task without a session has the role of its first one. */
export function headRole(panel: Panel, tab: Tab, { role }: TabInfo): string {
  if (tab.project === HOME) return T("общий чат aiflow · все проекты", "the shared aiflow chat · all projects");
  if (tab.task && tab.state === "none") {
    const state = tab.taskData?.state ?? "";
    const first = state === "designing" ? "designer" : ["new", "planning"].includes(state) ? "planner" : "worker";
    return (role || roleName(first)) + T(" · ещё не начат", " · not started yet");
  }
  const project = tab.task ? undefined : findProject(panel.store.state, tab.project);
  return [role, project && projectName(project)].filter(Boolean).join(" · ");
}

export interface Note {
  text: string;
  /** The task waits for other ones. */
  blocked?: boolean;
  /** Only a reload of the page helps. */
  reload?: boolean;
}

/** What a console says while it has nothing to show, or when the user has to do something. */
export function tabNote(tab: Tab): Note | null {
  // First: without the terminal there is no prompt to answer and no session to continue.
  if (tab.conn === "stale")
    return { text: T("Панель обновилась, пока эта страница была открыта. Перезагрузите её, чтобы открыть консоль.",
      "The panel was updated while this page was open. Reload it to open the console."), reload: true };
  if (tab.kind === "trust" && tab.state === "running")
    return { text: T("Claude Code ещё не доверяет папке aiflow: ответьте на запрос в консоли ниже — координатор откроется сам",
      "Claude Code does not trust the aiflow folder yet: answer the prompt in the console below — the coordinator opens by itself") };
  if (tab.state === "none") {
    const names = blockers(tab.taskData);
    if (names.length) return { text: T("Не начнётся, пока не готова: ", "Does not start until this is ready: ") + names.join(", "), blocked: true };
    return { text: T("У задачи ещё нет сессии — вкладка сама оживёт, когда сессия начнётся.", "The task has no session yet — the tab comes alive by itself when the session starts.") };
  }
  if (tab.state === "exited" && !tab.busy)
    return { text: T("Сессия завершена: служба перезапускалась или процесс закончился. «Продолжить» откроет её снова.",
      "The session has ended: the service restarted or the process finished. “Continue” opens it again.") };
  if (!tab.hasScreen && tab.conn === "error") return { text: T("Нет связи с консолью службы.", "No connection to the service console.") };
  return null;
}
