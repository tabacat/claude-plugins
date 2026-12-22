import { randomBytes } from "node:crypto";
import { Acp, type AcpDialect } from "./acp";
import { cursor } from "./acp-cursor";
import { qwen } from "./acp-qwen";
import type { Adapter, Ask, Server, Sink, Source } from "./adapter";
import { Antigravity } from "./antigravity";
import { Channel, ChannelProtocol, type Command, type Reply, channelPath } from "./channel";
import { Codex } from "./codex";
import { type Event, EventLog } from "./events";
import { Opencode1 } from "./opencode1";
import { Opencode2 } from "./opencode2";
import { agentVersion, harnessOf, type Launch, type RecordStore, type SessionRecord } from "./record";
import { startServer } from "./server";
import { startLines, startStdio } from "./stdio";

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

function unknownHarness(launch: Launch): Error {
  return new Error(`the harness "${launch.harness}" is not supported by this aiflow-holder (supported: opencode, codex, antigravity, acp)`);
}

const AcpDialects: Record<string, () => AcpDialect> = { cursor, qwen };

function acpDialect(launch: Launch): AcpDialect {
  const make = AcpDialects[launch.dialect ?? ""];
  if (!make) {
    throw new Error(`the ACP dialect "${launch.dialect}" is not supported by this aiflow-holder (supported: ${Object.keys(AcpDialects).join(", ")})`);
  }
  return make();
}

/** The adapter for `launch.harness` and `launch.major`; an unknown harness or major is a clear launch error. */
export function adapterFor(launch: Launch, server: Server | null, state: Record<string, unknown> = {}): Adapter {
  const harness = harnessOf(launch);
  switch (harness) {
    case "antigravity":
      return new Antigravity(launch, state);
    case "codex":
    case "opencode":
    case "acp":
      break;
    default:
      throw unknownHarness(launch);
  }
  if (!server) {
    throw new Error(`${harness} needs its server`);
  }
  if (harness === "codex") {
    return new Codex(launch, server);
  }
  if (harness === "acp") {
    return new Acp(launch, server, acpDialect(launch), state);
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

/**
 * Starts the agent's server: codex app-server and the ACP agents speak on stdio, opencode serves HTTP; the antigravity
 * adapter starts agy itself.
 */
export async function serverFor(launch: Launch): Promise<Server | null> {
  switch (harnessOf(launch)) {
    case "codex":
      return startStdio(launch.serve_argv, launch.cwd, launch.env);
    case "acp":
      acpDialect(launch); // an unknown dialect starts nothing
      return startLines(launch.serve_argv, launch.cwd, launch.env);
    case "opencode":
      return startServer(launch.serve_argv, launch.cwd, launch.env, (launch.major ?? 0) >= 2);
    case "antigravity":
      return null;
    default:
      throw unknownHarness(launch);
  }
}

/** What the harness runs, for messages, with the full version of the CLI when the launch has it. */
function agentName(launch: Launch | null): string {
  if (!launch) {
    return "the agent server";
  }
  const harness = harnessOf(launch);
  const version = launch.version?.trim();
  const name =
    harness === "antigravity" ? "agy" : harness === "acp" ? (AcpDialects[launch.dialect ?? ""]?.().name ?? "the agent") : `the ${harness} server`;
  return `${name}${version ? ` (${version})` : ""}`;
}

export const defaultDeps: HolderDeps = {
  startServer: serverFor,
  adapter: adapterFor,
  channelPath,
  exit: (code) => process.exit(code),
};

/** Texts that came while the context was compacted; they go as one new turn after it. */
interface Compaction {
  held: { text: string; source: Source } | null;
}

/** The agent does not know the request of a compaction: HTTP 404/405, or codex's answer to an unknown method. */
const NoCompactRoute = / HTTP 40[45]\b|unknown variant `thread\/compact\/start`/;

/** 18400 as 18.4K. */
export function short(tokens: number): string {
  const fixed = (n: number) => n.toFixed(1).replace(/\.0$/, "");
  return tokens >= 1_000_000 ? `${fixed(tokens / 1_000_000)}M` : tokens >= 1000 ? `${fixed(tokens / 1000)}K` : String(tokens);
}

/** The words of an exit of the agent during its work, for the log and the record. */
function exitText(launch: Launch | null, code: number | null, tail: string, during = "the turn"): string {
  return `${agentName(launch)} exited (code ${code}) during ${during}${tail ? `: ${tail.slice(-400)}` : ""}`;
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
  let running: Server;
  try {
    server = await deps.startServer(launch);
    adapter = deps.adapter(launch, server, {});
    server = server ?? adapter.server ?? null;
    if (!server) {
      throw new Error("the adapter started no agent");
    }
    running = server;
    await adapter.open(null);
  } catch (e) {
    const error = e instanceof Error ? e.message : String(e);
    write({ kind: "system", code: "holder_error", text: error });
    server?.kill();
    return { text: "", error };
  }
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
      turn: log.turn,
      // one turn, no record: nothing to keep
      thread: () => {},
      state: () => {},
      delivered: () => {},
      process: () => {},
    });
    void running.exited.then(({ code, tail }) => resolve({ reason: "error", error: exitText(launch, code, tail) }));
  });
  let end: { reason: "stop" | "interrupted" | "error"; error?: string };
  try {
    await adapter.send(prompt, false, "queue");
    end = await ended;
  } catch (e) {
    end = { reason: "error", error: `could not send the prompt: ${e instanceof Error ? e.message : String(e)}` };
  }
  write({ kind: "turn_end", reason: end.reason, ...(end.error ? { error: end.error } : {}) });
  await adapter.close().catch((e) => process.stderr.write(`close: ${String(e)}\n`));
  if (!adapter.server) {
    running.kill(); // an adapter that owns the agent's process has ended it in close
  }
  const error = end.reason === "error" ? (end.error ?? "the turn failed") : end.reason === "interrupted" ? "the turn was interrupted" : null;
  return { text: last, error };
}

type Status = "idle" | "running" | "waiting";

/**
 * One session: owns the agent server, writes the event log and the record status, takes commands over the channel
 * and ends after `idle_minutes` without a turn. After a turn whose context reached the session's threshold (the
 * record's `window`, else `window_default`) it asks the agent to compact once.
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
  private compaction: Compaction | null = null;
  /** The adapter has `compact` and this version of the agent has not refused it as unknown. */
  private canCompact = false;
  /** The context of the last model step of the turn. */
  private lastContext = 0;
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
      const version = agentVersion(launch);
      this.canCompact = this.adapter.compact !== undefined && record.compact_missing !== version;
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
        r.compact = this.canCompact;
        if (r.compact_missing !== version) {
          r.compact_missing = null; // another version of the agent: its route is tried again
        }
        r.compacting = false;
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
      case "window":
        return this.window(c.tokens);
      default:
        return { ok: false, error: `unknown command ${(c as { cmd?: string }).cmd}` };
    }
  }

  /**
   * A user message: an answer while an ask waits (a question gets it as a custom answer, a permission is rejected
   * with it as the message), a message into the running turn, or a new turn. A message during a compaction waits
   * for its end.
   */
  async send(text: string, source: Source): Promise<void> {
    const adapter = this.need();
    if (this.compaction) {
      const held = this.compaction.held;
      this.compaction.held = held ? { ...held, text: `${held.text}\n\n${text}` } : { text, source };
      return;
    }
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

  /** Sets the compaction threshold of this session; it applies from the next turn end. */
  private async window(tokens: unknown): Promise<Reply> {
    if (typeof tokens !== "number" || !Number.isInteger(tokens) || tokens <= 0) {
      return { ok: false, error: "window needs tokens, a positive integer" };
    }
    if (!this.canCompact) {
      return { ok: false, error: "this agent sets its compaction threshold itself" };
    }
    await this.save((r) => {
      r.window = tokens;
      r.window_source = "session";
    });
    return { ok: true };
  }

  // --- Sink: what the adapter reports ---

  turnStarted(): void {
    if (!this.inTurn) {
      this.disarmIdle();
      this.beginTurn();
    }
  }

  turnEnded(reason: "stop" | "interrupted" | "error", error?: string, at?: number): void {
    if (this.compaction || !this.inTurn || (at !== undefined && at < this.turnStartedAt)) {
      return;
    }
    const why = this.interrupting && reason !== "error" ? "interrupted" : reason;
    this.inTurn = false;
    this.interrupting = false;
    this.pendingAsk = null;
    this.write({ kind: "turn_end", reason: why, ...(error ? { error } : {}) });
    if (why === "stop" && !this.ending && this.overThreshold()) {
      void this.compact(this.lastContext);
      return;
    }
    if (!this.ending) {
      void this.snapshot();
    }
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
    if (this.write(event) && event.kind === "usage") {
      this.lastContext = event.context;
    }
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

  private overThreshold(): boolean {
    if (!this.canCompact) {
      return false;
    }
    const r = this.store.read();
    const threshold = Number(r?.window || r?.window_default || 0);
    return threshold > 0 && this.lastContext >= threshold;
  }

  /**
   * One compaction between turns: the session is busy for its clients, but the log gets no turn lines. A failure is
   * logged and not tried again until the next turn end; without a route for it, not until another version of the agent.
   */
  private async compact(before: number): Promise<void> {
    const mine: Compaction = { held: null };
    this.compaction = mine;
    this.inTurn = true;
    this.disarmIdle();
    void this.save((r) => {
      r.status = "running";
      r.error = null;
      r.waiting_for = null;
      r.compacting = true;
    });
    try {
      const { after } = (await this.need().compact?.()) ?? {};
      if (this.compaction === mine) {
        const to = after ? ` → ${short(after)}` : "";
        this.write({ kind: "system", code: "compacted", text: `Контекст сжат: ${short(before)}${to}` });
      }
    } catch (e) {
      const error = e instanceof Error ? e.message : String(e);
      if (NoCompactRoute.test(error)) {
        this.canCompact = false;
      }
      if (this.compaction === mine) {
        this.write({ kind: "system", code: "compact_failed", text: `Не удалось сжать контекст: ${error}` });
      }
    }
    if (this.compaction !== mine) {
      return; // the holder ended meanwhile
    }
    this.compaction = null;
    this.inTurn = false;
    this.interrupting = false;
    void this.snapshot();
    void this.save((r) => {
      r.status = "idle";
      r.compacting = false;
      r.ended_at = new Date().toISOString();
      if (!this.canCompact) {
        r.compact = false;
        r.compact_missing = this.launch ? agentVersion(this.launch) : null;
      }
    });
    if (mine.held) {
      await this.send(mine.held.text, mine.held.source).catch((e) => process.stderr.write(`held message: ${String(e)}\n`));
    } else {
      this.armIdle();
    }
  }

  /** Logs what fills the context now, when the agent tells. */
  private async snapshot(): Promise<void> {
    try {
      const event = await this.adapter?.contextUsage?.();
      if (event && !this.ending) {
        this.write(event);
      }
    } catch (e) {
      process.stderr.write(`context usage: ${String(e)}\n`);
    }
  }

  private beginTurn(): void {
    this.lastContext = 0;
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

  /** False when the log already has the same part, or on a write error. */
  private write(event: Event): boolean {
    try {
      return this.log.write(event);
    } catch (e) {
      process.stderr.write(`event log: ${String(e)}\n`);
      return false;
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
    if (this.compaction) {
      const text = `Не удалось сжать контекст: ${exitText(this.launch, code, tail, "the compaction")}`;
      this.write({ kind: "system", code: "compact_failed", text });
    } else if (this.inTurn) {
      this.turnEnded("error", exitText(this.launch, code, tail));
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
    const held = this.compaction?.held;
    if (this.compaction) {
      this.compaction = null; // no turn runs, so there is no turn to end
      this.inTurn = false;
    }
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
      r.compacting = false;
      r.ended_at = new Date().toISOString();
      if (held && !r.pending_prompt) {
        r.pending_prompt = held.text; // the next holder of the session sends it
        r.pending_source = held.source;
      }
      if (r.status === "running" || r.status === "waiting") {
        r.status = "idle";
      }
      r.waiting_for = null;
    });
    await this.writes;
    this.deps.exit(0);
  }
}
