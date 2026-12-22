import { randomBytes } from "node:crypto";
import type { Adapter, Ask, Server, Sink, Source } from "./adapter";
import { Antigravity } from "./antigravity";
import { Channel, ChannelProtocol, type Command, type Reply, channelPath } from "./channel";
import { type Event, EventLog } from "./events";
import { Opencode1 } from "./opencode1";
import { Opencode2 } from "./opencode2";
import { harnessOf, type Launch, type RecordStore, type SessionRecord } from "./record";
import { startServer } from "./server";

/** What the holder needs from the world; tests put fakes in. */
export interface HolderDeps {
  /** Starts the agent's server for this launch; null for a harness whose adapter starts the agent itself. */
  startServer(launch: Launch): Promise<Server | null>;
  /** The adapter for the harness and its version; `state` is `adapter_state` of the record. */
  adapter(launch: Launch, server: Server | null, state: Record<string, unknown>): Adapter;
  /** The channel address. */
  channelPath(sid: string): string;
  /** Called once when the holder has ended. */
  exit(code: number): void;
}

/** The adapter for `launch.harness` and `launch.major`; an unknown one is a clear launch error. */
export function adapterFor(launch: Launch, server: Server | null, state: Record<string, unknown> = {}): Adapter {
  const harness = harnessOf(launch);
  if (harness === "antigravity") {
    return new Antigravity(launch, state);
  }
  if (harness !== "opencode") {
    throw new Error(`the harness ${String(harness)} is not supported by this aiflow-holder (supported: opencode, antigravity)`);
  }
  if (!server) {
    throw new Error("opencode needs its server");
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

/** What the harness runs, for messages: the opencode server or the agy process. */
function agentName(launch: Launch | null): string {
  return launch && harnessOf(launch) === "antigravity" ? "agy" : "the opencode server";
}

export const defaultDeps: HolderDeps = {
  startServer: async (launch) =>
    harnessOf(launch) === "opencode"
      ? startServer(launch.serve_argv, launch.cwd, launch.env, (launch.major ?? 0) >= 2)
      : null,
  adapter: adapterFor,
  channelPath,
  exit: (code) => process.exit(code),
};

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
      const started = await this.deps.startServer(launch);
      this.server = started;
      this.adapter = this.deps.adapter(launch, started, { ...(record.adapter_state ?? {}) });
      this.server = started ?? this.adapter.server ?? null;
      if (!this.server) {
        throw new Error("the adapter started no agent");
      }
      const thread = (await this.adapter.open(record.thread_id ?? null)) ?? record.thread_id ?? null;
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
      const source = (record.pending_source as Source | null) ?? "queue";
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
  async send(text: string, source: Source): Promise<void> {
    const adapter = this.need();
    if (this.pendingAsk) {
      const ask = this.pendingAsk;
      await this.answer(ask.id, ask.kind === "permission" ? "reject" : [], text);
      return;
    }
    this.disarmIdle();
    const busy = this.inTurn;
    if (busy) {
      // into the running turn, or queued by the adapter: then it is logged when the agent takes it (`delivered`)
      if ((await adapter.send(text, busy, source)) === "sent") {
        this.write({ kind: "user", text, source });
      }
      return;
    }
    this.beginTurn();
    this.write({ kind: "user", text, source });
    try {
      if ((await adapter.send(text, busy, source)) === "queued") {
        process.stderr.write("the adapter queued a message to an idle session\n");
      }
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

  get turn(): number {
    return this.log.turn;
  }

  thread(id: string): void {
    void this.save((r) => {
      r.thread_id = id;
    });
  }

  state(patch: Record<string, unknown>): void {
    void this.save((r) => {
      r.adapter_state = { ...(r.adapter_state ?? {}), ...patch };
    });
  }

  delivered(text: string, source: Source): void {
    if (!this.inTurn) {
      this.disarmIdle();
      this.beginTurn();
    }
    this.write({ kind: "user", text, source });
  }

  process(pid: number): void {
    if (this.ending) {
      return;
    }
    void this.save((r) => {
      r.server_pid = pid;
    });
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
      const error = `${agentName(this.launch)} exited (code ${code}) during the turn${tail ? `: ${tail.slice(-400)}` : ""}`;
      this.turnEnded("error", error);
    }
    // an exit while idle loses nothing: the record stays idle and the next message starts a new holder
    await this.end(`${agentName(this.launch)} exited (code ${code})`, true);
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
    this.channel?.close();
    try {
      // an adapter that owns the agent's process ends it here (agy: stdin closed, then a kill after a wait)
      await this.adapter?.close();
    } catch (e) {
      process.stderr.write(`close: ${String(e)}\n`);
    }
    if (!serverGone && !this.adapter?.server) {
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
