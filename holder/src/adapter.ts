import type { SpawnedProcess, SpawnOptions } from "@anthropic-ai/claude-agent-sdk";
import type { ContextEvent, Event, Question } from "./events";
import type { Launch } from "./record";
import type { JsonRpc, Wire } from "./stdio";

/** A question or a permission that the agent waits on. */
export interface Ask {
  id: string;
  kind: "permission" | "question";
  text: string;
  options: string[];
  questions?: Question[];
}

/**
 * The custom text of `reply` to a question that is taken back because a message came. An adapter whose CLI can refuse a
 * question with a reason does that instead of giving it as an answer.
 */
export const Withdrawn =
  "The question was withdrawn, the user did not answer it: a message came meanwhile and follows. Read it and act on it. " +
  "If you still need the answer after that, ask again.";

/** The usage limit of the account is reached. */
export interface UsageLimit {
  /** When it is reset, in Unix seconds, if the CLI tells. */
  resets_at?: number;
}

/** What an adapter reports from the agent's server; the holder turns it into log lines and record status. */
export interface Sink {
  /** The agent started to work (also on a prompt that the holder did not send). */
  turnStarted(): void;
  /**
   * The agent stopped: done, interrupted, or an error. `at` (ms) is when it stopped, when that is known from a re-read:
   * an end older than the current turn is not its end. `limit` tells whether the error is the usage limit; null: the CLI
   * named another cause, absent: it did not say.
   */
  turnEnded(reason: "stop" | "interrupted" | "error", error?: string, at?: number, limit?: UsageLimit | null): void;
  /** A complete part: text, reasoning, tool, usage. */
  part(event: Event): void;
  asked(ask: Ask): void;
  /** An ask was answered, by the holder or by another client of the server. */
  answered(askId: string, reply: string): void;
  /** The event stream was lost and is being opened again. */
  reconnecting(error: string): void;
  /** The number of the current turn of the log (ids of parts that must not collide across turns use it). */
  readonly turn: number;
  /** Whether the log of the session, with the turns of earlier holders, already has an event with this id. */
  logged(id: string): boolean;
  /** State of the adapter to keep across holder restarts; merged into `adapter_state` of the record. */
  state(patch: Record<string, unknown>): void;
  /** A message that `send` queued went to the agent now: it is logged and starts a turn. */
  delivered(text: string, source: Source): void;
  /**
   * The agent takes a message now: it is between two steps of its turn. Only an adapter with `midTurn` `"reported"` calls
   * it. Resolves when the messages that waited for this are sent; false: there were none.
   */
  free(): Promise<boolean>;
}

export type Source = "queue" | "panel" | "answer";

/** An open session after `rewind`. */
export interface Rewound {
  /** The id of the session from now on; it can be a new one. */
  thread: string;
  /** False: the session is open, but the agent still knows the message; `error` says why. */
  rewound: boolean;
  error?: string;
  /** Changes of `adapter_state` that must be written together with `thread`. */
  state?: Record<string, unknown>;
}

/** One agent server, one session in it. The same interface for every harness version. */
export interface Adapter {
  /** Opens the session `threadId`, or creates a new one; returns its id. */
  open(threadId: string | null): Promise<string>;
  /** Starts reading events into the sink; reconnects and re-reads the session after a drop. */
  watch(sink: Sink): void;
  /**
   * Sends a user message; `busy` is true when a turn runs. `sent`: the agent has it now (in the running turn, or as a
   * new turn); `queued`: the agent takes it later, and the adapter calls `Sink.delivered` when it does.
   */
  send(text: string, busy: boolean, source: Source): Promise<"sent" | "queued">;
  /**
   * When a message of the user can go into a running turn: when its tools have ended (absent), when the adapter calls
   * `Sink.free`, or never (the agent takes it after the turn).
   */
  readonly midTurn?: "reported" | "never";
  /** The turn runs, but the agent only waits for its background work: a message goes to it at once. */
  waits?(): boolean;
  interrupt(): Promise<void>;
  /** Answers an ask: once|always|reject for a permission, labels or a custom text for a question. */
  reply(ask: Ask, reply: string | string[], text?: string): Promise<void>;
  /**
   * Compacts the context of the idle session; resolves when the agent is done, with the context size after it when
   * the agent reports one, and rejects when it failed or was interrupted. Meanwhile the adapter reports no turn.
   * Absent: the agent cannot be asked to compact.
   */
  compact?(): Promise<{ after?: number }>;
  /**
   * The agent's id of the message that began the running turn, or the turn that has just ended; null when it is not known.
   * `rewind` takes it. Both absent: the agent cannot forget a message.
   */
  turnRef?(): string | null;
  /**
   * Opens the session `threadId`, in place of `open`, as it was before the message `ref`. A `ref` that the conversation
   * does not hold counts as removed already. Rejects when the session is not open and this adapter cannot be used again.
   */
  rewind?(threadId: string, ref: string): Promise<Rewound>;
  /** What fills the context now, told by the server or estimated (`estimated`); null when neither is possible. */
  contextUsage?(): Promise<ContextEvent | null>;
  /** Stops watching. */
  close(): Promise<void>;
}

/** A running agent server: where it listens (HTTP) or its JSON-RPC connection (stdio), and how to stop it. */
export interface Server {
  url: string;
  password: string | null;
  pid: number;
  /** Resolves with the exit code and the end of its output when the server process ends. */
  exited: Promise<{ code: number | null; tail: string }>;
  kill(): void;
  /** The JSON-RPC connection of a server that speaks on its stdin and stdout (codex app-server). */
  rpc?: JsonRpc;
  /** The lines of an agent on stdio, for an adapter that puts its own protocol on them (ACP). */
  wire?: Wire;
  /** Starts the process for the Claude Agent SDK, which speaks with it itself; `pid` is 0 until then. */
  spawn?: (options: SpawnOptions) => SpawnedProcess;
}

/** Makes the adapter of a launch for its started server; `state` is `adapter_state` of the record. */
export type AdapterFactory = (launch: Launch, server: Server, state: Record<string, unknown>) => Adapter;

/** How long the server of codex or opencode may take to answer a request, in ms. */
export interface RequestTimeouts {
  /** codex `initialize`. */
  handshake: number;
  /** Creating, reading or setting up a session. */
  open: number;
  /** Taking a user message. */
  accept: number;
  /** Any other short request, and the headers of the event stream. */
  call: number;
  /** A whole compaction of opencode. */
  compact: number;
}

export const DefaultRequestTimeouts: RequestTimeouts = {
  handshake: 60_000,
  open: 180_000,
  accept: 60_000,
  call: 60_000,
  compact: 10 * 60_000,
};

/** A server that did not answer a request in time; it may still act on it. */
export class NoAnswer extends Error {
  constructor(what: string, ms: number) {
    super(`${what}: no answer in ${ms / 1000} s`);
  }
}

// the runtime has a limit of its own for a silent connection, shorter than a compaction or a quiet event stream
const NoRuntimeLimit = { timeout: false } as RequestInit;

/** A JSON client of the agent's server with basic auth; `limitMs` is the time for an answer. */
export class Http {
  constructor(
    readonly base: string,
    readonly password: string | null,
    readonly limitMs = DefaultRequestTimeouts.call,
    readonly user = "opencode",
  ) {}

  headers(extra?: Record<string, string>): Record<string, string> {
    const h: Record<string, string> = { ...extra };
    if (this.password) {
      h.authorization = `Basic ${Buffer.from(`${this.user}:${this.password}`).toString("base64")}`;
    }
    return h;
  }

  /** Rejects with `NoAnswer` when the whole answer is not there in `ms`. */
  async call(method: string, path: string, body?: unknown, ms = this.limitMs): Promise<unknown> {
    const late = AbortSignal.timeout(ms);
    let res: Response;
    let text: string;
    try {
      res = await fetch(this.base + path, {
        ...NoRuntimeLimit,
        method,
        headers: this.headers(body === undefined ? {} : { "content-type": "application/json" }),
        body: body === undefined ? undefined : JSON.stringify(body),
        signal: late,
      });
      text = await res.text();
    } catch (e) {
      throw late.aborted ? new NoAnswer(`${method} ${path}`, ms) : e;
    }
    if (!res.ok) {
      throw new Error(`${method} ${path}: HTTP ${res.status} ${text.slice(0, 300)}`);
    }
    if (!text) {
      return null;
    }
    try {
      return JSON.parse(text);
    } catch {
      return text;
    }
  }

  /**
   * Reads a server-sent event stream until it ends or `signal` aborts; calls `onData` with each event's data.
   * Resolves when the stream ends; rejects on a connection error. Only the headers have a time limit: an open stream
   * may be silent for as long as the agent has nothing to say.
   */
  async stream(path: string, onOpen: () => void, onData: (data: string) => void, signal: AbortSignal): Promise<void> {
    const late = new AbortController();
    const timer = setTimeout(() => late.abort(), this.limitMs);
    let res: Response;
    try {
      res = await fetch(this.base + path, {
        ...NoRuntimeLimit,
        headers: this.headers({ accept: "text/event-stream" }),
        signal: AbortSignal.any([signal, late.signal]),
      });
    } catch (e) {
      throw late.signal.aborted ? new NoAnswer(`GET ${path}`, this.limitMs) : e;
    } finally {
      clearTimeout(timer);
    }
    if (!res.ok || !res.body) {
      throw new Error(`GET ${path}: HTTP ${res.status}`);
    }
    onOpen();
    const reader = res.body.getReader();
    const decoder = new TextDecoder();
    let buffer = "";
    let data: string[] = [];
    for (;;) {
      const { done, value } = await reader.read();
      if (done) {
        return;
      }
      buffer += decoder.decode(value, { stream: true });
      let nl = buffer.indexOf("\n");
      while (nl >= 0) {
        const line = buffer.slice(0, nl).replace(/\r$/, "");
        buffer = buffer.slice(nl + 1);
        if (line === "") {
          if (data.length) {
            onData(data.join("\n"));
            data = [];
          }
        } else if (line.startsWith("data:")) {
          data.push(line.slice(5).replace(/^ /, ""));
        }
        nl = buffer.indexOf("\n");
      }
    }
  }
}

/**
 * Keeps an event stream open: on a drop it waits, opens it again and calls `resync` once the stream is open, so
 * nothing between the drop and the new stream is lost.
 */
export function keepStreaming(
  http: Http,
  path: string,
  onEvent: (event: Record<string, unknown>) => void,
  resync: () => Promise<void>,
  sink: Sink,
  signal: AbortSignal,
  retryMs = 500,
): void {
  let first = true;
  const loop = async () => {
    while (!signal.aborted) {
      let error = "stream ended";
      try {
        await http.stream(
          path,
          () => {
            if (!first) {
              resync().catch((e) => sink.reconnecting(String(e)));
            }
            first = false;
          },
          (data) => {
            try {
              onEvent(JSON.parse(data));
            } catch (e) {
              sink.reconnecting(`bad event: ${String(e)}`);
            }
          },
          signal,
        );
      } catch (e) {
        error = String(e);
      }
      if (signal.aborted) {
        return;
      }
      sink.reconnecting(error);
      await new Promise((r) => setTimeout(r, retryMs));
    }
  };
  void loop();
}

export const sleep = (ms: number): Promise<void> => new Promise((resolve) => setTimeout(resolve, ms));

/** The error of a compaction that the user stopped. */
export const CompactionStopped = "сжатие прервано";

/** A short title of a tool call from its input: the command, the file, the pattern. */
export function toolTitle(name: string, input: unknown): string {
  const i = (input ?? {}) as Record<string, unknown>;
  for (const key of ["description", "command", "filePath", "file_path", "path", "pattern", "url", "query"]) {
    const value = i[key];
    if (typeof value === "string" && value.trim()) {
      const line = value.trim().split("\n")[0];
      return line.length > 120 ? `${line.slice(0, 117)}...` : line;
    }
  }
  return name;
}

export function num(value: unknown): number {
  return typeof value === "number" && Number.isFinite(value) ? value : 0;
}

/**
 * A usage event from opencode's token counts `{input, output, reasoning, cache: {read, write}}`. opencode's input does
 * not hold the cached tokens, the log's does: its input is input + cache read (the reader of the log counts
 * input - cache read as the fresh input), and the context is that + cache write. `window` is the model's context window,
 * when known.
 */
export function usageOf(tokens: unknown, cost: unknown, id?: string, window?: number): Event {
  const t = (tokens ?? {}) as Record<string, unknown>;
  const cache = (t.cache ?? {}) as Record<string, unknown>;
  const cacheRead = num(cache.read);
  const cacheWrite = num(cache.write);
  const input = num(t.input) + cacheRead;
  return {
    kind: "usage",
    ...(id ? { id } : {}),
    input,
    output: num(t.output),
    reasoning: num(t.reasoning),
    cache_read: cacheRead,
    cache_write: cacheWrite,
    cost: num(cost),
    context: input + cacheWrite,
    ...(window ? { window } : {}),
  };
}
