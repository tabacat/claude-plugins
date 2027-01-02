// The whole service for a story of a page: every tab has its data, and the sessions open as chats, as in the real service. A story of one
// section gives only its own routes.
import type { ConsoleKind, PanelState, Task } from "../lib/types.ts";
import { tabKey } from "../sections/console/session.ts";
import type { TerminalInfo } from "../sections/console/tab.svelte.ts";
import { StoryChats } from "./chats.ts";
import { FakeConnections } from "./connections.ts";
import { answer, json, type Routes } from "./index.ts";
import { audit, nodes, pairings } from "./server.ts";
import { settingsActions, settingsRoutes } from "./settings.ts";

/** The project of the shared coordinator. */
const HOME = "~home";
const OPEN_TASKS = 3;

/** What a program has drawn into its terminal. */
export const OUTPUT = `\x1b[1mclaude\x1b[0m \x1b[90m· worker\x1b[0m

\x1b[94m●\x1b[0m I read the plan and the code of the cart: the totals are in cart/totals.py.
  \x1b[90m└ Read cart/totals.py (212 lines)\x1b[0m
\x1b[94m●\x1b[0m I add totals_cache.py with a cache for each cart.
  \x1b[90m└ Edit cart/totals_cache.py\x1b[0m
\x1b[92m●\x1b[0m Tests: \x1b[32m14 passed\x1b[0m, \x1b[31m1 failed\x1b[0m
\x1b[7m ▐▛███▜▌ \x1b[0m █▓▒░ ─┼─ Кириллица
> `;

/** The days of the example repeat for a longer period; a shorter one is their middle, where the models change. */
export function daily(url: string) {
  const count = Number(new URL(url, "http://panel").searchParams.get("days"));
  const { rows, ...rest } = answer("daily");
  const now = Date.now();
  const first = Math.max(0, Math.floor((rows.length - count) / 2));
  return { ...rest, days: count, rows: Array.from({ length: count }, (_, index) => ({ ...rows[(first + index) % rows.length]!,date: new Date(now - (count - 1 - index) * 864e5).toLocaleDateString("sv") })) };
}

function limitEfficiency() {
  const now = Date.now();
  const hoursAgo = (hours: number) => new Date(now - hours * 3600_000).toISOString();
  return {
    min_percent: 5,
    summary: [
      {
        provider: "claude",
        provider_name: "Claude",
        plan: "Max",
        window: "five_hour",
        windows_count: 6,
        median_cost_per_percent: 1.84,
        median_tokens_no_cache_per_percent: 112_000,
        median_tokens_all_per_percent: 1_950_000,
        current_used_percent: 34,
        current_cost_per_percent: 1.91,
        current_tokens_no_cache_per_percent: 118_000,
        models: [
          { model: "claude-opus-5-5", share: 0.72 },
          { model: "claude-sonnet-5-5", share: 0.28 },
        ],
      },
      {
        provider: "claude",
        provider_name: "Claude",
        plan: "Max",
        window: "week",
        windows_count: 3,
        median_cost_per_percent: 14.2,
        median_tokens_no_cache_per_percent: 890_000,
        median_tokens_all_per_percent: 16_400_000,
        current_used_percent: 62,
        current_cost_per_percent: 13.8,
        current_tokens_no_cache_per_percent: 860_000,
        models: [
          { model: "claude-opus-5-5", share: 0.65 },
          { model: "claude-sonnet-5-5", share: 0.35 },
        ],
      },
    ],
    windows: [
      {
        provider: "claude",
        provider_name: "Claude",
        plan: "Max",
        window: "five_hour",
        started_at: hoursAgo(3),
        resets_at: hoursAgo(-2),
        current: true,
        used_percent: 34,
        tokens_no_cache: 4_012_000,
        tokens_all: 68_000_000,
        cost: 64.94,
        cost_per_percent: 1.91,
        tokens_no_cache_per_percent: 118_000,
        tokens_all_per_percent: 2_000_000,
        unexplained_percent: 0,
        models: [
          { model: "claude-opus-5-5", share: 0.78 },
          { model: "claude-sonnet-5-5", share: 0.22 },
        ],
      },
    ],
  };
}

export const terminalId = (task: string | null, project = HOME): string => `t-${task ?? (project === HOME ? "home" : project)}`;

export const terminal = (project: string, task: string | null, more: Partial<TerminalInfo> = {}): TerminalInfo => ({
  id: terminalId(task, project), kind: task ? "attach" : "coordinator", project, task, sid: task && `c-${task}-work`, state: "running", exitCode: null, ...more,
});

interface Options {
  /** The sessions that run in a terminal. All the others are chats; without this option some of them are open already. */
  terminals?: TerminalInfo[];
  output?: string;
  /** The connection to these terminals breaks. */
  broken?: string[];
  /** The task of the designer whose chat is on screen, with the preview of this address open. */
  preview?: { project: string; task: string; url: string };
}

export class StoryService {
  readonly connections = new FakeConnections();
  readonly #chats = new StoryChats(this.connections);
  readonly #state: () => PanelState;
  readonly #output: string;
  readonly #broken: string[];
  #terminals: TerminalInfo[];
  #coordinators = 0;

  constructor(state: () => PanelState, { terminals, output = OUTPUT, broken = [], preview }: Options = {}) {
    this.#state = () => withPreview(ownSessions(state()), preview);
    this.#output = output;
    this.#broken = broken;
    this.#terminals = terminals ?? [];
    const { socket } = this.connections;
    this.connections.socket = (path, listener) => {
      const opened = socket(path, listener);
      this.#draw(path);
      return opened;
    };
    // The tabs and the layout of an earlier story are in localStorage.
    localStorage.removeItem("takt.dock");
    localStorage.setItem("takt.consoles", JSON.stringify({
      tabs: terminals ? [] : openChats(this.#state(), preview), active: preview ? tabKey(preview.project, preview.task) : null, wide: false, mode: preview ? "tabs" : "steps",
    }));
    localStorage.removeItem("takt.consoles.out");
    localStorage.setItem("takt.preview", JSON.stringify(preview ? [{ project: preview.project, task: preview.task, open: true }] : []));
  }

  /** The program has already drawn when the page connects. */
  #draw(path: string): void {
    const fake = this.connections.sockets.at(-1)!;
    const id = decodeURIComponent(path.split("/")[3]!);
    setTimeout(() => {
      if (!fake.open) return;
      fake.accept();
      fake.message(this.#output.replaceAll("\n", "\r\n"));
      if (this.#broken.includes(id) || this.#terminals.find((one) => one.id === id)?.state === "exited") fake.drop();
    });
  }

  get routes(): Routes {
    const actions = { ...settingsActions(), ...this.#chats.actions };
    return {
      ...settingsRoutes(),
      "GET /api/state": () => this.#state(),
      "GET /api/usage": () => (this.#state().projects.length ? answer("usage") : { ...answer("usage"), rows: [], unpriced: [], totals: {} }),
      "GET /api/daily": ({ url }) => (this.#state().projects.length ? daily(url) : { ...daily(url), rows: [] }),
      "GET /api/limit_efficiency": () => (this.#state().projects.length ? limitEfficiency() : { min_percent: 5, summary: [], windows: [] }),
      "GET /api/script_log": () => ({ text: "> build\n> vite build\n\nbuilt in 1.2 s\n", truncated: false }),
      "GET /api/agent_result": () => ({ state: "done", format: "markdown", result: "# The order of ideas\n\n1. Fast search\n2. Export to CSV\n", attempt: 1, attempts: 3, refusal: null }),
      "GET /api/nodes": nodes,
      ...pairings(),
      "POST /api/nodes/*": () => ({}),
      "GET /api/audit": ({ url }) => audit(new URL(url, "http://panel").searchParams.get("before")),
      "GET /api/terminals": () => ({ terminals: this.#terminals }),
      "DELETE /api/terminal/*": ({ url }) => {
        const id = decodeURIComponent(url.split("/").at(-1)!);
        this.#terminals = this.#terminals.filter((one) => one.id !== id);
        return {};
      },
      "GET /api/session/*": ({ url }) => {
        const sid = decodeURIComponent(url.split("/")[3]!);
        const task = this.#state().projects.flatMap((project) => project.tasks ?? []).find((one) => sidsOf(one).includes(sid));
        return task || sid.startsWith(COORDINATOR) || this.#chats.has(sid) ? this.#chats.history(sid, task) : json({ error: "no session" }, 404);
      },
      "POST /api/files": () => ({ file: "f1" }),
      "POST /api/panel-log": () => ({}),
      "POST /api/logout": () => ({}),
      "POST /api/action": ({ body }) => {
        const request = body as Record<string, unknown>;
        const action = String(request.action);
        if (["open_session", "open_reviewer", "open_orchestrator"].includes(action)) return this.#open(request);
        if (action === "serve_ready") return { ok: true, ready: true };
        if (action === "run_workflow") return { ok: true, url: "https://github.com/acme/webshop/actions/runs/1" };
        if (action === "get_task_review") {
          const id = request.id ? String(request.id) : null;
          const task = id ? this.#state().projects.flatMap((project) => project.tasks ?? []).find((one) => one.id === id) : undefined;
          return {
            pr: task?.pr ?? null,
            pr_url: task?.pr_url ?? null,
            pr_state: task?.pr_state ?? null,
            fetched_at: null,
            active_round: null,
            rounds: [],
            plan_review: null,
          };
        }
        return actions[action]?.(request) ?? { ok: true };
      },
    };
  }

  /** As the service answers: a chat, a terminal, or nothing for a task without a session. */
  #open(request: Record<string, unknown>): object {
    if (request.target !== "panel") return { ok: true, where: "Windows Terminal" };
    const id = request.id ? String(request.id) : null;
    const project = request.home || !request.project ? HOME : String(request.project);
    const running = this.#terminals.find((one) => one.id === terminalId(id, project));
    if (running) {
      Object.assign(running, { state: "running", exitCode: null });
      return { ok: true, terminal: running.id, kind: running.kind, sid: running.sid };
    }
    if (!id) return { ok: true, kind: "chat", sid: coordinatorSid(project) + (request.fresh ? `-${++this.#coordinators}` : ""), role: "coordinator" };
    const task = this.#state().projects.find((one) => one.key === project)?.tasks?.find((one) => one.id === id);
    const sid = request.sid ? String(request.sid) : task && currentSid(task);
    if (!task || !sid) return { ok: true, terminal: null, kind: "none" };
    return { ok: true, kind: "chat", sid, role: roleOf(task, sid) };
  }
}

const COORDINATOR = "claude-coordinator-";
const coordinatorSid = (project: string): string => COORDINATOR + (project === HOME ? "home" : project);

/** The demo gives the same session to several tasks: here each task has its own, or their chats would be one. */
function ownSessions(state: PanelState): PanelState {
  for (const task of state.projects.flatMap((project) => project.tasks ?? [])) {
    const own = <S extends string | null | undefined>(sid: S) => (sid?.startsWith("demo-") && !sid.endsWith(`-${task.id}`) ? `${sid}-${task.id}` : sid);
    if (task.session) task.session.id = own(task.session.id);
    for (const item of task.session_steps?.items ?? []) Object.assign(item, { sid: own(item.sid), continues: own(item.continues) });
  }
  return state;
}

/** The task is with the designer, and its `takt serve` runs at the address. */
function withPreview(state: PanelState, preview: Options["preview"]): PanelState {
  const task = preview && state.projects.find((one) => one.key === preview.project)?.tasks?.find((one) => one.id === preview.task);
  if (!task) return state;
  task.serve = [{ name: "preview", port: Number(new URL(preview.url).port), url: preview.url, alive: true, status: "running", at: "2026-01-01T10:00:00Z" }];
  if (task.session) task.session.role = "designer";
  return state;
}

const sidsOf = (task: Task): (string | null | undefined)[] => [task.session?.id, ...(task.session_steps?.items ?? []).map((item) => item.sid)];
const currentSid = (task: Task): string | null => task.session?.id ?? task.session_steps?.items.at(-1)?.sid ?? null;
const roleOf = (task: Task, sid: string): string | null =>
  task.session_steps?.items.findLast((item) => item.sid === sid)?.role ?? (task.session?.id === sid ? task.session.role : null);

/** The tabs that the page finds from the last time: the coordinator, the task with the preview and the first tasks with a live session. */
function openChats({ projects }: PanelState, preview: Options["preview"]): object[] {
  const tab = (project: string, task: string | null, sid: string, role: string | null) =>
    ({ project, task, sid, role, kind: "chat" satisfies ConsoleKind, terminal: null, live: false, pinned: false });
  const shown = (project: string, task: Task) => preview?.project === project && preview.task === task.id;
  const live = projects.flatMap(({ key, tasks }) => (tasks ?? []).filter((task) => shown(key, task) || ["working", "waiting"].includes(task.session?.state ?? ""))
    .flatMap((task) => (task.session?.id ? [{ first: shown(key, task), tab: tab(key, task.id, task.session.id, task.session.role ?? null) }] : [])));
  live.sort((a, b) => Number(b.first) - Number(a.first));
  return projects.length ? [tab(HOME, null, coordinatorSid(HOME), "coordinator"), ...live.slice(0, OPEN_TASKS).map((one) => one.tab)] : [];
}
