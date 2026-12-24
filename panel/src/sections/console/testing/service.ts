// The service of a test: a state, the terminals that it keeps, and the answers to actions.
import { vi } from "vitest";
import { FakeConnections } from "../../../fixtures/connections.ts";
import { fakePanel, fixture, json } from "../../../fixtures/index.ts";
import type { Panel, PanelOptions } from "../../../lib/panel.svelte.ts";
import type { PanelState, SessionStep, Task } from "../../../lib/types.ts";
import type { History, SessionEvent, SessionStatus } from "../chat/types.ts";
import type { TerminalInfo } from "../tab.svelte.ts";
import { page, terminals } from "./xterm.ts";

type Body = Record<string, unknown>;
export interface Call {
  route: string;
  body: Body;
  keepalive: boolean;
}

export class Service {
  state: PanelState = fixture("console");
  /** Null: the service does not answer. */
  terminals: TerminalInfo[] | null = [];
  /** By the id of the session; without one the answer is 404. */
  histories: Record<string, History | Response> = {};
  calls: Call[] = [];
  readonly connections = new FakeConnections();
  readonly panel: Panel;
  /** The answer to an action; it can also be an error or a promise. */
  action: (body: Body) => object | Promise<object> = () => ({});

  /** The service closes a terminal only after this. */
  closing: Promise<void> | null = null;

  constructor(options: Partial<PanelOptions> = {}) {
    this.panel = fakePanel({}, { connections: this.connections, transport: this.#answer, ...options });
  }

  readonly #answer: typeof fetch = async (input, init) => {
    const route = `${init?.method ?? "GET"} ${String(input).split("?")[0]}`;
    this.calls.push({ route, body: typeof init?.body === "string" ? JSON.parse(init.body) : {}, keepalive: !!init?.keepalive });
    const { body } = this.calls.at(-1)!;
    if (route === "GET /api/state") return json(structuredClone(this.state));
    if (route === "GET /api/wait") return new Promise(() => undefined);
    if (route === "GET /api/terminals") {
      if (!this.terminals) throw new TypeError("no connection");
      return json({ terminals: this.terminals });
    }
    if (route === "POST /api/action") {
      const answer = await this.action(body);
      return answer instanceof Response ? answer : json(answer);
    }
    if (route.startsWith("DELETE /api/terminal/")) {
      await this.closing;
      const id = decodeURIComponent(route.split("/").at(-1)!);
      this.terminals = this.terminals?.filter((one) => one.id !== id) ?? null;
      return new Response("{}");
    }
    const sid = /^GET \/api\/session\/([^/]+)\/history$/.exec(route)?.[1];
    if (sid) {
      const history = this.histories[sid];
      return history instanceof Response ? history.clone() : json(history ?? { error: "unknown session" }, history ? 200 : 404);
    }
    return json({});
  };

  /** The actions that the page asked for, without the answers that the test does not look at. */
  get actions(): Body[] {
    return this.calls.filter((call) => call.route === "POST /api/action").map((call) => call.body);
  }
  get closed(): string[] {
    return this.calls.filter((call) => call.route.startsWith("DELETE ")).map((call) => call.route.split("/").at(-1)!);
  }

  task(id: string): Task {
    return this.state.projects.flatMap((project) => project.tasks ?? []).find((task) => task.id === id)!;
  }
  /** The sessions of a task. */
  items(id: string): SessionStep[] {
    return this.task(id).session_steps!.items;
  }
  /** The state as it is now comes to the page. */
  async tick(): Promise<void> {
    await this.panel.store.load();
    await settle();
  }
}

export const terminal = (id: string, task: string | null, more: Partial<TerminalInfo> = {}): TerminalInfo =>
  ({ id, kind: "attach", project: "shop-api", task, sid: task && `c-${task}-work`, state: "running", exitCode: null, ...more });

let seq = 0;
type NewEvent<E> = E extends SessionEvent ? Omit<E, "v" | "seq" | "at" | "turn"> & { seq?: number } : never;
/** An event with the next number. */
export function event(body: NewEvent<SessionEvent>): SessionEvent {
  seq = body.seq ?? seq + 1;
  return { v: 1, at: "2026-01-01T00:00:00Z", turn: 1, ...body, seq } as SessionEvent;
}
export const history = (events: SessionEvent[], status: Partial<SessionStatus> = {}): History => ({ sid: "s1", status: { status: "idle", ...status }, events });

/** Everything that is on its way comes, also the part of the page with xterm.js; no timer of the page runs. */
export async function settle(ms = 0): Promise<void> {
  await vi.advanceTimersByTimeAsync(ms);
  await vi.dynamicImportSettled();
  await vi.advanceTimersByTimeAsync(0);
}

/** For beforeEach, after `vi.mock` of ../terminal/xterm.ts. */
export function resetPage(): void {
  vi.useFakeTimers();
  localStorage.clear();
  sessionStorage.clear();
  document.body.innerHTML = "";
  window.history.replaceState(null, "", "/");
  seq = 0;
  terminals.length = 0;
  Object.assign(page, { cols: 100, rows: 30, fails: false });
  vi.stubGlobal("innerWidth", 1920);
  vi.stubGlobal("matchMedia", () => ({ addEventListener: () => undefined, removeEventListener: () => undefined }));
  Element.prototype.scrollIntoView = () => undefined; // jsdom has none
  vi.stubGlobal("ResizeObserver", class { observe() {} unobserve() {} disconnect() {} });
  vi.spyOn(document, "hasFocus").mockReturnValue(true);
}
