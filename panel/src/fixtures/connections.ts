// Connections that a test or a story drives by hand: what the page opened, what it sent, and what comes to it.
import type { Connections, SocketListener } from "../lib/connections.ts";
import type { LiveMessage, PanelState } from "../lib/types.ts";

/** The events of one chat, from the moment when the page asked for them. */
export interface FakeChat {
  sid: string;
  /** The page has the events up to this one. */
  after: number;
  open: boolean;
  events(...events: object[]): void;
  session(status: object): void;
  gone(): void;
}

export interface FakeSocket {
  path: string;
  open: boolean;
  /** JSON messages as objects, bytes as text. */
  sent: unknown[];
  accept(): void;
  /** An object goes as a JSON message, a text as the bytes of the program. */
  message(data: object | string | Uint8Array): void;
  /** The service or the network closes it. */
  drop(): void;
}

const BUILD_MS = 5_000;
const HIDDEN_BUILD_MS = 15_000;
const LOADING_MS = 1_000;

/**
 * The service at the other end of the socket of the page. Its state is the answer of `GET /api/state` of the panel's own
 * transport, so a story or a test says it in one place for both modes: a failure of the network breaks the socket, an error
 * becomes `error`, and without an answer nothing comes. The chats get what the test sends.
 */
export class FakeLive {
  transport: typeof fetch = () => Promise.reject(new TypeError("no transport"));
  /** Each subscription of a chat, also those that have ended. */
  readonly chats: FakeChat[] = [];
  readonly sockets: FakeSocket[] = [];

  get openChats(): FakeChat[] {
    return this.chats.filter((chat) => chat.open);
  }
  get openSockets(): FakeSocket[] {
    return this.sockets.filter((socket) => socket.open);
  }

  /** The service ends or the network breaks. */
  drop(): void {
    for (const socket of this.openSockets) socket.drop();
  }

  socket: Connections["socket"] = (path, listener) => {
    const end = new LiveEnd(path, listener, this);
    this.sockets.push(end);
    return { send: (data) => end.receive(JSON.parse(data as string)), close: () => end.end() };
  };
}

type PageMessage =
  | { type: "state"; visible: boolean }
  | { type: "refresh"; id: number }
  | { type: "chat"; sub: number; sid: string; after: number }
  | { type: "chat_end"; sub: number };

class LiveEnd implements FakeSocket {
  readonly path: string;
  open = true;
  readonly sent: PageMessage[] = [];
  readonly #listener: SocketListener;
  readonly #live: FakeLive;
  readonly #chats = new Map<number, FakeChat>();
  #accepted = false;
  #visible: boolean | null = null;
  #rev = 0;
  #building = false;
  #again = false;
  #refreshes: number[] = [];
  #timer: ReturnType<typeof setTimeout> | undefined;

  constructor(path: string, listener: SocketListener, live: FakeLive) {
    this.path = path;
    this.#listener = listener;
    this.#live = live;
    void this.#build();
  }

  accept(): void {
    if (!this.open || this.#accepted) return;
    this.#accepted = true;
    this.#listener.opened();
  }

  message(data: object | string | Uint8Array): void {
    if (this.open) this.#listener.message(JSON.stringify(data));
  }

  drop(): void {
    if (!this.open) return;
    this.end();
    this.#listener.closed();
  }

  end(): void {
    this.open = false;
    clearTimeout(this.#timer);
    for (const chat of this.#chats.values()) chat.open = false;
  }

  receive(message: PageMessage): void {
    if (!this.open || !this.#accepted) return;
    this.sent.push(message);
    if (message.type === "state") {
      const shown = message.visible && this.#visible === false;
      this.#visible = message.visible;
      if (shown) void this.#build();
    } else if (message.type === "refresh") {
      this.#refreshes.push(message.id);
      void this.#build();
    } else if (message.type === "chat_end") this.#endChat(message.sub);
    else {
      this.#endChat(message.sub);
      const { sub, sid, after } = message;
      const chat: FakeChat = {
        sid, after, open: true,
        events: (...events) => { if (chat.open) this.#say({ type: "events", sub, events: structuredClone(events) }); },
        session: (status) => { if (chat.open) this.#say({ type: "session", sub, status }); },
        gone: () => { if (chat.open) this.#say({ type: "gone", sub }); },
      };
      this.#chats.set(sub, chat);
      this.#live.chats.push(chat);
    }
  }

  #endChat(sub: number): void {
    const chat = this.#chats.get(sub);
    if (chat) chat.open = false;
    this.#chats.delete(sub);
  }

  #say(message: LiveMessage): void {
    this.message(message);
  }

  /** The first state is asked for before the socket opens: a service that is not there does not open it. */
  async #build(): Promise<void> {
    if (this.#building) {
      this.#again = true;
      return;
    }
    this.#building = true;
    clearTimeout(this.#timer);
    const refreshes = this.#refreshes.splice(0);
    let answer: Response;
    try {
      answer = await this.#live.transport("/api/state", { method: "GET" });
    } catch {
      return this.drop();
    }
    if (answer.status === 403) return this.drop();
    const data = (await answer.json().catch(() => ({}))) as PanelState & { error?: string };
    if (!this.open) return;
    this.accept();
    if (answer.ok) {
      this.#say({ type: "state", rev: ++this.#rev, state: data });
      for (const id of refreshes) this.#say({ type: "refreshed", id });
    } else this.#say({ type: "error", message: data.error ?? answer.statusText });
    if (!this.open) return;
    this.#building = false;
    const loading = answer.ok && data.projects?.some((project) => project.sessions_loading);
    if (this.#again) {
      this.#again = false;
      void this.#build();
    } else this.#timer = setTimeout(() => void this.#build(), loading ? LOADING_MS : this.#visible === false ? HIDDEN_BUILD_MS : BUILD_MS);
  }
}

export class FakeConnections implements Connections {
  /** `fakePanel` gives it the socket of the page; `sockets` has only the others, of the terminals. */
  readonly live = new FakeLive();
  readonly sockets: FakeSocket[] = [];
  /** What the page has posted to the other windows. */
  posted: Record<string, unknown>[] = [];
  /** Another window: it can answer what the page posts. */
  onpost: (message: Record<string, unknown>) => void = () => undefined;
  channels = 0;
  readonly #listeners = new Set<(message: unknown) => void>();

  get openSockets(): FakeSocket[] {
    return this.sockets.filter((socket) => socket.open);
  }

  /** A message of another window. */
  receive(message: object): void {
    for (const listener of this.#listeners) listener(message);
  }

  socket: Connections["socket"] = (path, listener) => {
    let accepted = false;
    const socket: FakeSocket = {
      path,
      open: true,
      sent: [],
      accept: () => {
        accepted = true;
        listener.opened();
      },
      message: (data) => {
        if (!socket.open) return;
        listener.message(typeof data === "string" ? new TextEncoder().encode(data) : data instanceof Uint8Array ? data : JSON.stringify(data));
      },
      drop: () => {
        if (!socket.open) return;
        socket.open = false;
        listener.closed();
      },
    };
    this.sockets.push(socket);
    return {
      send: (data) => { if (accepted && socket.open) socket.sent.push(typeof data === "string" ? JSON.parse(data) : new TextDecoder().decode(data)); },
      close: () => { socket.open = false; },
    };
  };

  channel: Connections["channel"] = (_name, onmessage) => {
    this.channels++;
    this.#listeners.add(onmessage);
    return {
      post: (message) => {
        this.posted.push(message as Record<string, unknown>);
        this.onpost(message as Record<string, unknown>);
      },
      close: () => {
        this.channels--;
        this.#listeners.delete(onmessage);
      },
    };
  };
}
