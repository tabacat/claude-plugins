import { randomBytes } from "node:crypto";
import type { Adapter, Ask, Server, Sink } from "./adapter";
import { Channel, ChannelProtocol, type Command, type Reply, channelPath } from "./channel";
import { Codex } from "./codex";
import { type Event, EventLog } from "./events";
import { Opencode1 } from "./opencode1";
import { Opencode2 } from "./opencode2";
import type { Launch, RecordStore, SessionRecord } from "./record";
import { startServer } from "./server";
import { startStdio } from "./stdio";

/** What the holder needs from the world; tests put fakes in. */
export interface HolderDeps {
  /** Starts the agent's server for this launch. */
  startServer(launch: Launch): Promise<Server>;
  /** The adapter for the harness version. */
  adapter(launch: Launch, server: Server): Adapter;
  /** The channel address. */
  channelPath(sid: string): string;
  /** Called once when the holder has ended. */
  exit(code: number): void;
}

/** The agent of a launch: "opencode" when the launch names none. */
export function harnessOf(launch: Launch): string {
  return launch.harness || "opencode";
}

function unknownHarness(launch: Launch): Error {
  return new Error(`the harness "${launch.harness}" is not supported by this aiflow-holder (supported: opencode, codex)`);
}

/** The adapter for `launch.harness` and `launch.major`; an unknown harness or major is a clear launch error. */
export function adapterFor(launch: Launch, server: Server): Adapter {
  switch (harnessOf(launch)) {
    case "codex":
      return new Codex(launch, server);
    case "opencode":
      break;
    default:
      throw unknownHarness(launch);
  }
  switch (launch.major) {
    case 2:
      return new Opencode2(launch, server);
    case 1:
      return new Opencode1(launch, server);
    default:
      throw new Error(`opencode ${launch.major}.x is not supported by this aiflow-holder (supported: 1.x, 2.x)`);
  }
}

/** Starts the agent's server: codex app-server speaks on stdio, opencode serves HTTP. */
export async function serverFor(launch: Launch): Promise<Server> {
  switch (harnessOf(launch)) {
    case "codex":
      return startStdio(launch.serve_argv, launch.cwd, launch.env);
    case "opencode":
      return startServer(launch.serve_argv, launch.cwd, launch.env, launch.major >= 2);
    default:
      throw unknownHarness(launch);
  }
}

export const defaultDeps: HolderDeps = {
  startServer: serverFor,
  adapter: adapterFor,
  channelPath,
  exit: (code) => process.exit(code),
};

/** The words of a server exit for the log and the record, with the full version of the CLI when the launch has it. */
function exitText(launch: Launch | null, code: number | null, tail: string): string {
  const version = launch?.version?.trim();
  return `the ${launch ? harnessOf(launch) : "agent"} server${version ? ` (${version})` : ""} exited (code ${code}) during the turn${tail ? `: ${tail.slice(-400)}` : ""}`;
}

export interface OnceResult {
  /** The last text of the turn: the agent's answer. */
  text: string;
  /** Why the turn did not end well; null when it did. */
  error: string | null;
}

/**
 * One turn without a session record or a channel (a one-shot reviewer): starts the server, opens a new thread, sends
 * the prompt, writes the events to `logPath` and ends with the server. Asks are declined at once and logged.
 */
export async function runOnce(
  launch: Launch,
  logPath: string,
  prompt: string,
  deps: Pick<HolderDeps, "startServer" | "adapter"> = defaultDeps,
): Promise<OnceResult> {
  const log = new EventLog(logPath);
  const write = (event: Event) => {
    try {
      log.write(event);
    } catch (e) {
      process.stderr.write(`event log: ${String(e)}\n`);
    }
  };
  let server: Server | null = null;
  let adapter: Adapter;
  try {
    server = await deps.startServer(launch);
    adapter = deps.adapter(launch, server);
    await adapter.open(null);
  } catch (e) {
    const error = e instanceof Error ? e.message : String(e);
    write({ kind: "system", code: "holder_error", text: error });
    server?.kill();
    return { text: "", error };
  }
  const running = server;
  log.turn += 1;
  write({ kind: "turn_start", model: launch.model ?? null, effort: launch.effort ?? launch.variant ?? null, agent: launch.agent ?? null });
  write({ kind: "user", text: prompt, source: "queue" });
  let last = "";
  const ended = new Promise<{ reason: "stop" | "interrupted" | "error"; error?: string }>((resolve) => {
    adapter.watch({
      turnStarted: () => {},
      turnEnded: (reason, error) => resolve({ reason, error }),
      part: (event) => {
        write(event);
        if (event.kind === "text" && event.text.trim()) {
          last = event.text;
        }
      },
      asked: (ask) => {
        write({ kind: "ask", id: ask.id, ask_kind: ask.kind, text: ask.text, options: ask.options, ...(ask.questions ? { questions: ask.questions } : {}) });
        const reply = ask.kind === "permission" ? "reject" : [];
        write({ kind: "answer", ask_id: ask.id, reply: ask.kind === "permission" ? "reject" : "" });
        adapter.reply(ask, reply).catch((e) => process.stderr.write(`answer: ${String(e)}\n`));
      },
      answered: () => {},
      reconnecting: (error) => process.stderr.write(`event stream: ${error}; reconnecting\n`),
    });
    void running.exited.then(({ code, tail }) => resolve({ reason: "error", error: exitText(launch, code, tail) }));
  });
  let end: { reason: "stop" | "interrupted" | "error"; error?: string };
  try {
    await adapter.send(prompt, false);
    end = await ended;
  } catch (e) {
    end = { reason: "error", error: `could not send the prompt: ${e instanceof Error ? e.message : String(e)}` };
  }
  write({ kind: "turn_end", reason: end.reason, ...(end.error ? { error: end.error } : {}) });
  adapter.close();
  running.kill();
  const error = end.reason === "error" ? (end.error ?? "the turn failed") : end.reason === "interrupted" ? "the turn was interrupted" : null;
  return { text: last, error };
}

type Status = "idle" | "running" | "waiting";

/**
 * One session: owns the agent server, writes the event log and the record status, takes commands over the channel
 * and ends after `idle_minutes` without a turn.
 */
export class Holder implements Sink {
  private adapter: Adapter | null = null;
  private server: Server | null = null;
  private channel: Channel | null = null;
  private launch: Launch | null = null;
  private inTurn = false;
  private turnStartedAt = 0;
  private interrupting = false;
  private pendingAsk: Ask | null = null;
  private idleTimer: ReturnType<typeof setTimeout> | null = null;
  private ending = false;
  private writes: Promise<unknown> = Promise.resolve();
  readonly log: EventLog;

  constructor(
    readonly store: RecordStore,
    readonly deps: HolderDeps = defaultDeps,
  ) {
    this.log = new EventLog(store.log);
  }

  get status(): Status {
    return this.pendingAsk ? "waiting" : this.inTurn ? "running" : "idle";
  }

  /** Starts the server, opens the session, takes the channel and sends the pending prompt. */
  async start(): Promise<void> {
    const record = this.store.read();
    if (!record) {
      throw new Error(`no session record ${this.store.path}`);
    }
    const launch = record.launch;
    if (!launch || !Array.isArray(launch.serve_argv)) {
      throw new Error("the record has no launch.serve_argv");
    }
    this.launch = launch;
    try {
      this.server = await this.deps.startServer(launch);
      this.adapter = this.deps.adapter(launch, this.server);
      const thread = await this.adapter.open(record.thread_id ?? null);
      const token = randomBytes(24).toString("base64url");
      const path = this.deps.channelPath(this.store.sid);
      this.channel = new Channel(path, token, (c) => this.command(c));
      await this.channel.listen();
      await this.save((r) => {
        r.thread_id = thread;
        r.pid = process.pid;
        r.server_pid = this.server?.pid ?? null;
        r.holder = { pid: process.pid, channel: path, protocol: ChannelProtocol, exe: process.execPath, token };
        r.ended_at = null;
        r.error = null;
        r.waiting_for = null;
        if (r.status !== "running") {
          r.status = "idle";
        }
      });
    } catch (e) {
      await this.fail(e instanceof Error ? e.message : String(e));
      return;
    }

    void this.server.exited.then(({ code, tail }) => this.serverExited(code, tail));
    this.adapter.watch(this);

    const pending = record.pending_prompt;
    if (pending) {
      const source = (record.pending_source as "queue" | "panel" | "answer" | null) ?? "queue";
      await this.save((r) => {
        r.pending_prompt = null;
        r.pending_source = null;
      });
      await this.send(pending, source);
    } else {
      await this.save((r) => {
        r.status = "idle";
      });
      this.armIdle();
    }
  }

  /** A command from the channel. */
  async command(c: Command): Promise<Reply> {
    switch (c.cmd) {
      case "send":
        if (typeof c.text !== "string" || !c.text.trim()) {
          return { ok: false, error: "send needs text" };
        }
        await this.send(c.text, c.source ?? "panel");
        return { ok: true };
      case "answer":
        return this.answer(String(c.ask_id ?? ""), c.reply, c.text);
      case "interrupt":
        await this.interrupt();
        return { ok: true };
      case "close":
        setTimeout(() => void this.end("closed"), 10);
        return { ok: true };
      case "status":
        return { ok: true, status: this.status, turn: this.log.turn, waiting_for: this.pendingAsk };
      default:
        return { ok: false, error: `unknown command ${(c as { cmd?: string }).cmd}` };
    }
  }

  /**
   * A user message: an answer while an ask waits (a question gets it as a custom answer, a permission is rejected
   * with it as the message), a message into the running turn, or a new turn.
   */
  async send(text: string, source: "queue" | "panel" | "answer"): Promise<void> {
    const adapter = this.need();
    if (this.pendingAsk) {
      const ask = this.pendingAsk;
      await this.answer(ask.id, ask.kind === "permission" ? "reject" : [], text);
      return;
    }
    this.disarmIdle();
    const busy = this.inTurn;
    if (!busy) {
      this.beginTurn();
    }
    this.write({ kind: "user", text, source });
    try {
      await adapter.send(text, busy);
    } catch (e) {
      if (!busy) {
        this.turnEnded("error", `could not send the prompt: ${e instanceof Error ? e.message : String(e)}`);
      }
      throw e;
    }
  }

  async answer(askId: string, reply: string | string[] | undefined, text?: string): Promise<Reply> {
    const ask = this.pendingAsk;
    if (!ask || ask.id !== askId) {
      return { ok: false, error: ask ? `the pending ask is ${ask.id}, not ${askId}` : "no ask is pending" };
    }
    const value = reply ?? (ask.kind === "permission" ? "reject" : []);
    await this.need().reply(ask, value, text);
    if (text) {
      this.write({ kind: "user", text, source: "answer" });
    }
    const shown = Array.isArray(value) ? value.join(", ") : value;
    this.write({ kind: "answer", ask_id: ask.id, reply: shown || (text ? "custom" : ""), ...(text ? { text } : {}) });
    this.pendingAsk = null;
    await this.save((r) => {
      r.waiting_for = null;
      r.status = this.inTurn ? "running" : "idle";
    });
    return { ok: true };
  }

  async interrupt(): Promise<void> {
    if (!this.inTurn) {
      return;
    }
    this.interrupting = true;
    await this.need().interrupt();
  }

  // --- Sink: what the adapter reports ---

  turnStarted(): void {
    if (!this.inTurn) {
      this.disarmIdle();
      this.beginTurn();
    }
  }

  turnEnded(reason: "stop" | "interrupted" | "error", error?: string, at?: number): void {
    if (!this.inTurn || (at !== undefined && at < this.turnStartedAt)) {
      return;
    }
    const why = this.interrupting && reason !== "error" ? "interrupted" : reason;
    this.inTurn = false;
    this.interrupting = false;
    this.pendingAsk = null;
    this.write({ kind: "turn_end", reason: why, ...(error ? { error } : {}) });
    const failed = why === "error";
    void this.save((r) => {
      r.status = failed ? "failed" : "idle";
      r.error = failed ? (error ?? "the turn failed") : null;
      r.waiting_for = null;
      r.ended_at = new Date().toISOString();
    });
    this.armIdle();
  }

  part(event: Event): void {
    this.write(event);
  }

  asked(ask: Ask): void {
    if (this.pendingAsk?.id === ask.id) {
      return;
    }
    this.pendingAsk = ask;
    this.write({
      kind: "ask",
      id: ask.id,
      ask_kind: ask.kind,
      text: ask.text,
      options: ask.options,
      ...(ask.questions ? { questions: ask.questions } : {}),
    });
    void this.save((r) => {
      r.status = "waiting";
      r.waiting_for = { id: ask.id, kind: ask.kind, text: ask.text, options: ask.options };
    });
  }

  answered(askId: string, reply: string): void {
    if (this.pendingAsk?.id !== askId) {
      return; // the holder's own answer, already logged
    }
    this.pendingAsk = null;
    this.write({ kind: "answer", ask_id: askId, reply });
    void this.save((r) => {
      r.waiting_for = null;
      r.status = this.inTurn ? "running" : "idle";
    });
  }

  reconnecting(error: string): void {
    process.stderr.write(`event stream: ${error}; reconnecting\n`);
  }

  // --- internals ---

  private beginTurn(): void {
    this.inTurn = true;
    this.turnStartedAt = Date.now();
    this.interrupting = false;
    this.log.turn += 1;
    const launch = this.launch;
    this.write({
      kind: "turn_start",
      model: launch?.model ?? null,
      effort: launch?.effort ?? launch?.variant ?? null,
      agent: launch?.agent ?? null,
    });
    const at = new Date().toISOString();
    void this.save((r) => {
      r.status = "running";
      r.turn_at = at;
      r.ended_at = null;
      r.error = null;
    });
  }

  private write(event: Event): void {
    try {
      this.log.write(event);
    } catch (e) {
      process.stderr.write(`event log: ${String(e)}\n`);
    }
  }

  private need(): Adapter {
    if (!this.adapter) {
      throw new Error("the session is not open");
    }
    return this.adapter;
  }

  /** Record writes go one after another, in the order the holder makes them. */
  private save(change: (r: SessionRecord) => void): Promise<unknown> {
    this.writes = this.writes
      .then(() => this.store.update(change))
      .catch((e) => process.stderr.write(`record: ${String(e)}\n`));
    return this.writes;
  }

  private armIdle(): void {
    this.disarmIdle();
    const minutes = Number(this.launch?.idle_minutes ?? 30);
    if (!(minutes > 0) || this.ending) {
      return;
    }
    this.idleTimer = setTimeout(() => {
      if (!this.inTurn && !this.pendingAsk) {
        void this.end("idle");
      }
    }, minutes * 60_000);
  }

  private disarmIdle(): void {
    if (this.idleTimer) {
      clearTimeout(this.idleTimer);
      this.idleTimer = null;
    }
  }

  private async serverExited(code: number | null, tail: string): Promise<void> {
    if (this.ending) {
      return;
    }
    if (this.inTurn) {
      this.turnEnded("error", exitText(this.launch, code, tail));
    }
    await this.end("server exited", true);
  }

  private async fail(error: string): Promise<void> {
    process.stderr.write(`${error}\n`);
    this.write({ kind: "system", code: "holder_error", text: error });
    await this.save((r) => {
      r.status = "failed";
      r.error = error;
      r.holder = null;
      r.pid = null;
      r.ended_at = new Date().toISOString();
    });
    this.server?.kill();
    this.deps.exit(1);
  }

  /**
   * Ends the holder: the record keeps the session (status idle with its thread_id, or the failed/stopped status
   * that it has), so the next turn starts a new holder on the same session.
   */
  async end(why: string, serverGone = false): Promise<void> {
    if (this.ending) {
      return;
    }
    this.ending = true;
    this.disarmIdle();
    if (this.inTurn) {
      this.turnEnded("interrupted");
    }
    this.write({ kind: "system", code: "holder_end", text: why });
    this.adapter?.close();
    this.channel?.close();
    if (!serverGone) {
      this.server?.kill();
    }
    await this.save((r) => {
      r.holder = null;
      r.server_pid = null;
      r.ended_at = new Date().toISOString();
      if (r.status === "running" || r.status === "waiting") {
        r.status = "idle";
      }
      r.waiting_for = null;
    });
    await this.writes;
    this.deps.exit(0);
  }
}
