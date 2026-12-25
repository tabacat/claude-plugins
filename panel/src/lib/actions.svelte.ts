// Actions of the panel. A button that the queue still has to obey stays busy until its task (or queue) changes: in this
// window, after a reload and in the other windows of the panel.
import { SvelteMap, SvelteSet } from "svelte/reactivity";
import { toast, toastError } from "../kit/toast.svelte.ts";
import { ApiError, isSilent, type Api } from "./api.ts";
import { T } from "./lang.svelte.ts";
import { parseJson, readJson, writeJson } from "./storage.ts";
import type { Store } from "./store.svelte.ts";
import { findProject, findTask } from "./tasks.ts";
import type { ActionRequest, ActionResult } from "./types.ts";

const BUSY_KEY = "aiflow.busy";
const BUSY_MS = 3 * 60_000;
const RELOAD_MS = 600;

/** Actions of the whole queue of a project: they share one busy mark. */
const QUEUE_ACTIONS = new Set(["pause", "resume", "accept_red", "fix_base"]);
/** Actions that the queue does on its next pass. */
const QUEUED_ACTIONS = new Set([...QUEUE_ACTIONS, "approve", "retry", "allow_paths", "cancel", "hold", "unhold"]);

interface Busy {
  /** What the task or the queue was like at the press. */
  sig: string;
  until: number;
}

const busyKey = (project: string, id?: string | null): string => `${project}:${id || "queue"}`;

function readBusy(saved: unknown): [string, Busy][] {
  if (!Array.isArray(saved)) return [];
  return saved.filter((entry): entry is [string, Busy] =>
    Array.isArray(entry) && typeof entry[0] === "string" && typeof entry[1]?.sig === "string" && entry[1].until > Date.now());
}

export class Actions {
  readonly #api: Api;
  readonly #store: Store;
  readonly #busy = new SvelteMap<string, Busy>();
  /** Commands of the server that have no result yet. */
  readonly #running = new SvelteSet<string>();

  constructor(api: Api, store: Store) {
    this.#api = api;
    this.#store = store;
    for (const [key, busy] of readBusy(readJson(BUSY_KEY))) this.#busy.set(key, busy);
  }

  /** Follows the snapshots and the other windows, until the returned function stops it. */
  start(): () => void {
    const unsubscribe = this.#store.subscribe(() => this.#sweep());
    const otherWindow = (event: StorageEvent) => {
      if (event.key !== BUSY_KEY) return;
      this.#busy.clear();
      for (const [key, busy] of readBusy(parseJson(event.newValue))) this.#busy.set(key, busy);
    };
    addEventListener("storage", otherWindow);
    return () => {
      unsubscribe();
      removeEventListener("storage", otherWindow);
    };
  }

  /** The buttons of a task (or of the queue of a project, without `id`) wait for the last press. */
  isBusy(project: string, id?: string | null): boolean {
    const key = busyKey(project, id);
    if (this.#running.has(key)) return true;
    if (id && findTask(this.#store.state, project, id)?.pending?.length) return true;
    return this.#holds(key, this.#busy.get(key));
  }

  #holds(key: string, busy: Busy | undefined): boolean {
    return !!busy && Date.now() <= busy.until && this.#sig(key) === busy.sig;
  }

  /**
   * The change that ends the wait. For a task: its state, questions, pause and approval, not just any field, because the
   * press itself changes some of them at once (the allowed paths, the text of what is needed).
   */
  #sig(key: string): string {
    const at = key.lastIndexOf(":");
    const project = key.slice(0, at);
    const id = key.slice(at + 1);
    const task = findTask(this.#store.state, project, id);
    if (task) return `${task.state}|${(task.questions ?? []).length}|${!!task.hold}|${!!task.plan_approved}`;
    return id === "queue" ? JSON.stringify(findProject(this.#store.state, project)?.paused ?? null) : "gone";
  }

  #sweep(): void {
    const ended = [...this.#busy].filter(([key, busy]) => !this.#holds(key, busy));
    this.#release(ended.map(([key]) => key));
  }

  #hold(keys: string[]): void {
    for (const key of keys) this.#busy.set(key, { sig: this.#sig(key), until: Date.now() + BUSY_MS });
    this.#save();
  }

  #release(keys: string[]): void {
    if (!keys.length) return;
    for (const key of keys) this.#busy.delete(key);
    this.#save();
  }

  #save(): void {
    writeJson(BUSY_KEY, [...this.#busy]);
  }

  /** Does the action and tells the user the result. Never throws. */
  async act(request: ActionRequest): Promise<void> {
    const { action, project = "", id } = request;
    const key = busyKey(project, QUEUE_ACTIONS.has(action) ? null : id);
    const held = QUEUED_ACTIONS.has(action) ? [key, ...cancelledAlong(request).map((task) => busyKey(project, task))] : [];
    this.#hold(held);
    try {
      const waits = !!id || QUEUE_ACTIONS.has(action);
      const result = await this.#api.action(request, () => { if (waits) this.#running.add(key); });
      const undo = request.later && result.undo;
      toast(this.#done(request, result), undo ? { label: T("Отменить", "Cancel"), run: () => void this.#undo(project, id, undo, key) } : null);
      setTimeout(this.#store.load, RELOAD_MS);
    } catch (error) {
      this.#release(held);
      if (isSilent(error)) return;
      const { message } = error as Error;
      // The terminal did not open: the service names the command that opens the session by hand.
      const command = error instanceof ApiError ? error.data.command : undefined;
      if (!command) return toastError(T("Не получилось: ", "Failed: ") + message);
      void navigator.clipboard?.writeText(command);
      toastError(T(`Не открылось (${message}). Команда скопирована: ${command}`, `Did not open (${message}). Command copied: ${command}`));
    } finally {
      this.#running.delete(key);
    }
  }

  /** Until the queue has done it, an action from a notification can be taken back. */
  async #undo(project: string, id: string | undefined, command: string, key: string): Promise<void> {
    try {
      const result = await this.#api.action({ action: "undo", project, ...(id ? { id } : {}), value: command });
      this.#release([key]);
      toast(result.cmd === "approve" ? T("Одобрение плана отменено", "Plan approval cancelled") : T("Повтор отменён", "Retry cancelled"));
    } catch (error) {
      if (!isSilent(error)) toast(T("Отменить не получилось: ", "Could not cancel: ") + (error as Error).message);
    }
  }

  #done({ action, project = "", later }: ActionRequest, result: ActionResult): string {
    // The tab was already open: its window came to the front.
    const focused = /уже открыт|already open/.test(result.where ?? "");
    if (action === "open_orchestrator") {
      if (focused) return T("Чат с координатором уже открыт — вывел его на передний план", "The coordinator chat is already open — brought it to the front");
      return (result.started ? T("Запустил координатора и открыл чат", "Started the coordinator and opened the chat") : T("Открыл чат с координатором", "Opened the coordinator chat"))
        + T(": напишите в нём, что сделать", ": write there what to do");
    }
    if (action === "open_session" || action === "open_reviewer") {
      if (focused) return T("Вкладка сессии уже открыта — вывел её на передний план", "The session tab is already open — brought it to the front");
      return result.moved
        ? T(`Эта сессия остановлена: открыто её продолжение — ${result.where}`, `That session is stopped: its continuation is opened — ${result.where}`)
        : T(`Сессия открыта: ${result.where}`, `Session opened: ${result.where}`);
    }
    if (later && result.undo)
      return action === "approve"
        ? T("План будет одобрен на ближайшем проходе очереди", "The plan will be approved on the next queue pass")
        : T("Повтор поставлен в очередь", "Retry queued");
    if (action === "cancel") {
      if (result.queued) return T("Снятие применится после текущего прохода очереди", "The cancel applies after the current queue pass");
      if (result.warnings?.length) return T("Снята, но: ", "Cancelled, but: ") + result.warnings.join("; ");
      const count = result.cancelled?.length ?? 0;
      return count > 1 ? T(`Снято задач: ${count}`, `Tasks cancelled: ${count}`) : T("Задача снята", "Task cancelled");
    }
    if (action === "resume") {
      // "Resume" does not lift every pause: when a reason stays, say it.
      const kept = findProject(this.#store.state, project)?.paused?.kept ?? [];
      const held = this.#store.state?.limits?.holds?.map(({ name }) => name).join(", ");
      return (kept.length ? T("Очередь всё ещё стоит: ", "The queue is still stopped: ") + kept.map(({ lifts }) => lifts).join("; ")
        : T("Очередь продолжает", "Queue resumed"))
        + (held ? T(`. По лимиту ждут разрешения: ${held} — «Разрешить работу» под списком проектов`, `. At a limit, waiting for your permission: ${held} — “Allow the work” below the list of projects`) : "");
    }
    switch (action) {
      case "add_files": return T("Файлы приложены — их пути получит сессия задачи", "Files attached — the task session will get their paths");
      case "after": return T("Порядок задач изменён", "Task order changed");
      case "amend": return T("Дополнение принято — его получит сессия задачи", "Amendment accepted — the task session will get it");
      case "allow_paths": return T("Пути разрешены, задача продолжит работу", "Paths allowed, the task continues");
      case "hold": return T("Задача на паузе", "Task paused");
      case "unhold": return T("Задача продолжает", "Task resumed");
      case "approve": return T("План одобрен", "Plan approved");
      case "retry": return T("Повтор поставлен", "Retry queued");
      case "pause": return T("Очередь на паузе", "Queue paused");
      case "forget": return T("Проект убран из службы", "Project removed from the service");
      case "accept_red": return T("Ревью и мерж продолжают: покраснеет следующий коммит — пауза вернётся", "Review and merge continue: if the next commit turns red, the pause returns");
      case "fix_base": return T("Задача на починку будет поставлена на ближайшем проходе очереди", "The fix task is added on the next queue pass");
      default: return T("Готово", "Done");
    }
  }
}

/** The dependent tasks of this project that a cancel takes with it. One of another project is written as `project/task`. */
function cancelledAlong({ action, value }: ActionRequest): string[] {
  if (action !== "cancel" || typeof value !== "string") return [];
  const { confirmed } = (parseJson(value) ?? {}) as { confirmed?: unknown[] };
  return (confirmed ?? []).map(String).filter((id) => !id.includes("/"));
}
