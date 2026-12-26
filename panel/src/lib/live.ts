// The one WebSocket of the page to the service of the local panel: the state of the board, first whole and then only what
// has changed, and the events of every open chat. The server has no such socket: there the store polls.
import { isSilent, type Api } from "./api.ts";
import type { Connection, Connections, Socket } from "./connections.ts";
import { parseJson } from "./storage.ts";
import type { LiveMessage, PanelState, Project, RowPatch, StatePatch, Task } from "./types.ts";

/** Before the first, the second and each later attempt to connect again. */
const RETRY_MS = [1_000, 2_000, 5_000];
/** The service builds the state so often while the page is visible, and while it is hidden. */
const BUILD_MS = 5_000;
const HIDDEN_BUILD_MS = 15_000;
/** A service that does not answer for so long hangs. */
const ANSWER_MS = 60_000;
const CHECK_MS = 10_000;

export interface Board {
  state(now: PanelState): void;
  /** Null: the service does not answer. */
  failed(message: string | null): void;
  /** When the next state or the next attempt to connect is due. */
  next(at: number): void;
}

export interface ChatListener {
  /** The new events of one step, in their order. */
  events(events: unknown[]): void;
  session(status: unknown): void;
  /** The service has no such session. */
  gone(): void;
}

function withFields<T extends object>(old: T, { set, unset = [] }: Pick<RowPatch, "set" | "unset">): T {
  const next = { ...old, ...set };
  for (const name of unset) delete next[name as keyof T];
  return next;
}

/** `order` comes only when the list or its order has changed; a row that it does not name is gone. */
function withRows<R>(old: R[], changed: R[], order: string[] | undefined, nameOf: (row: R) => string): R[] {
  if (!changed.length && !order) return old;
  const rows = new Map([...old, ...changed].map((row) => [nameOf(row), row]));
  return (order ?? old.map(nameOf)).flatMap((name) => rows.get(name) ?? []);
}

/** The state after a patch. The projects and tasks that did not change are the same objects; `state` stays as it was. */
export function applyPatch(state: PanelState, patch: StatePatch): PanelState {
  const next = withFields(state, patch);
  const known = new Map(state.projects.map((project) => [project.key, project]));
  const projects = patch.projects.map((change): Project => {
    const old = known.get(change.key);
    const project = withFields(old ?? ({ key: change.key } as Project), change);
    if (change.tasks || change.order) project.tasks = withRows<Task>(old?.tasks ?? [], change.tasks ?? [], change.order, ({ id }) => id);
    return project;
  });
  next.projects = withRows(state.projects, projects, patch.order, ({ key }) => key);
  return next;
}

export class Live {
  /** Who shows the state: the store. */
  board: Board = { state: () => undefined, failed: () => undefined, next: () => undefined };

  readonly #connections: Connections;
  readonly #path: string;
  readonly #api: Api;
  #socket: Socket | null = null;
  #open = false;
  /** Nobody has asked for a connection yet, or the page has ended it. */
  #idle = true;
  /** Grows with each attempt: what an older one finds out is of no use. */
  #attempt = 0;
  /** The attempts since the last message of the service. */
  #tries = 0;
  #retry: ReturnType<typeof setTimeout> | undefined;
  #state: PanelState | null = null;
  #rev = 0;
  /** The calls of `load` without an answer, by the id of their `refresh`. */
  readonly #loads = new Map<number, () => void>();
  #lastLoad = 0;
  /** The calls up to this one are older than the connection: its first state is their answer. */
  #early = 0;
  readonly #chats = new Map<number, { sid: string; after: () => number; listener: ChatListener }>();
  #lastChat = 0;

  constructor(connections: Connections, token: string, api: Api) {
    this.#connections = connections;
    this.#path = `/api/live?token=${encodeURIComponent(token)}`;
    this.#api = api;
  }

  /**
   * Gets a state that was asked for after this call; without a connection it connects at once. It always ends and does not
   * reject: a failure goes to the board.
   */
  readonly load = (): Promise<void> => new Promise((resolve) => {
    const id = ++this.#lastLoad;
    const limit = setTimeout(() => {
      this.#cut();
      this.#fail(null);
      this.#connect();
    }, ANSWER_MS);
    this.#loads.set(id, () => {
      clearTimeout(limit);
      this.#loads.delete(id);
      resolve();
    });
    if (this.#open) this.#send({ type: "refresh", id });
    else this.#connect();
  });

  /** The page is on screen again or not: the service builds the state less often for a hidden one. */
  readonly show = (): void => this.#send({ type: "state", visible: !document.hidden });

  /** The events of a session with a `seq` above `after()`, until the chat closes; a new connection goes on from there. */
  chat(sid: string, after: () => number, listener: ChatListener): Connection {
    const sub = ++this.#lastChat;
    this.#chats.set(sub, { sid, after, listener });
    if (this.#idle) this.#connect();
    this.#send({ type: "chat", sub, sid, after: after() });
    return { close: () => { if (this.#chats.delete(sub)) this.#send({ type: "chat_end", sub }); } };
  }

  stop(): void {
    this.#cut();
    this.#idle = true;
    this.#answerAll();
  }

  #send(message: object): void {
    if (this.#open) this.#socket?.send(JSON.stringify(message));
  }

  #connect(): void {
    if (this.#socket) return;
    this.#cut();
    this.#idle = false;
    this.board.next(Date.now() + this.#delay);
    this.#socket = this.#connections.socket(this.#path, {
      opened: () => {
        this.#open = true;
        this.#early = this.#lastLoad;
        this.show();
        for (const [sub, { sid, after }] of this.#chats) this.#send({ type: "chat", sub, sid, after: after() });
      },
      message: (data) => {
        const message = typeof data === "string" ? parseJson(data) : null;
        if (message) this.#take(message as LiveMessage);
      },
      closed: () => {
        const refused = !this.#open;
        this.#cut();
        if (refused) void this.#check();
        else this.#lost();
      },
    });
  }

  /** Ends the connection and everything that waits to open one. */
  #cut(): void {
    this.#attempt++;
    this.#socket?.close();
    this.#socket = null;
    this.#open = false;
    this.#state = null;
    this.#early = 0;
    clearTimeout(this.#retry);
  }

  get #delay(): number {
    return RETRY_MS[Math.min(this.#tries, RETRY_MS.length - 1)]!;
  }

  #lost(message?: "silent"): void {
    if (message !== "silent") this.board.failed(null);
    this.board.next(Date.now() + this.#delay);
    this.#retry = setTimeout(() => this.#connect(), this.#delay);
    this.#tries++;
    this.#answerAll();
  }

  /** The browser does not tell why a socket did not open: another request finds out whether the token is stale. */
  async #check(): Promise<void> {
    const attempt = this.#attempt;
    const stale = await this.#api.request("GET", "/api/version", undefined, AbortSignal.timeout(CHECK_MS)).then(() => false, isSilent);
    if (this.#attempt === attempt) this.#lost(stale ? "silent" : undefined);
  }

  #take(message: LiveMessage): void {
    this.#tries = 0;
    switch (message.type) {
      case "state":
        return this.#show(message.state, message.rev);
      case "patch":
        if (this.#state && message.from === this.#rev) return this.#show(applyPatch(this.#state, message), message.rev);
        this.#cut(); // a new connection starts with the whole state
        return this.#connect();
      case "refreshed":
        return this.#loads.get(message.id)?.();
      case "error":
        this.board.next(this.#nextBuild());
        return this.#fail(message.message);
      case "events":
        return this.#chats.get(message.sub)?.listener.events(message.events);
      case "session":
        return this.#chats.get(message.sub)?.listener.session(message.status);
      case "gone":
        return this.#chats.get(message.sub)?.listener.gone();
    }
  }

  #show(state: PanelState, rev: number): void {
    this.#state = state;
    this.#rev = rev;
    const early = this.#early;
    this.#early = 0;
    this.board.next(this.#nextBuild());
    this.board.state(state);
    for (const [id, answer] of this.#loads) if (id <= early) answer();
  }

  #nextBuild = (): number => Date.now() + (document.hidden ? HIDDEN_BUILD_MS : BUILD_MS);

  #fail(message: string | null): void {
    this.board.failed(message);
    this.#answerAll();
  }

  #answerAll(): void {
    for (const answer of this.#loads.values()) answer();
  }
}
