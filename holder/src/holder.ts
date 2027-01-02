import { randomBytes } from "node:crypto";
import { Acp, type AcpDialect } from "./acp";
import { declarativeAcp } from "./acp-declarative";
import { type Adapter, type Ask, type Rewound, type Server, type Sink, type Source, type UsageLimit, Withdrawn } from "./adapter";
import { Channel, ChannelProtocol, type Command, type Reply, channelPath } from "./channel";
import { type Event, EventLog } from "./events";
import {
  agentVersion,
  type EditRef,
  forgetRewind,
  harnessOf,
  joined,
  kept,
  type Launch,
  type PendingMessage,
  pendingOf,
  type RecordStore,
  type SessionRecord,
  setPending,
  Stopped,
  takeQueued,
} from "./record";
import { startLines } from "./stdio";
import { StdioAdapter } from "./stdio-adapter";

/** What the holder needs from the world; tests put fakes in. */
export interface HolderDeps {
  /** Starts the agent's server for this launch. */
  startServer(launch: Launch): Promise<Server>;
  /** The adapter for the harness and its version; `state` is `adapter_state` of the record. */
  adapter(launch: Launch, server: Server, state: Record<string, unknown>): Adapter;
  /** The channel address. */
  channelPath(sid: string): string;
  /** Called once when the holder has ended. */
  exit(code: number): void;
}

function unknownHarness(launch: Launch): Error {
  return new Error(`the harness "${launch.harness}" is not supported by this takt-holder (supported: acp, adapter)`);
}

function acpDialect(launch: Launch): AcpDialect {
  if (!launch.acp) {
    throw new Error("ACP launch requires launch.acp options");
  }
  return declarativeAcp(launch.acp);
}

/** The adapter for `launch.harness`; an unknown harness is a clear launch error. */
export function adapterFor(launch: Launch, server: Server, state: Record<string, unknown> = {}): Adapter {
  switch (harnessOf(launch)) {
    case "adapter":
      return new StdioAdapter(launch, server, state);
    case "acp":
      return new Acp(launch, server, acpDialect(launch), state);
    default:
      throw unknownHarness(launch);
  }
}

/** Starts the agent's stdio process for ACP agents and detached plugin adapters. */
export async function serverFor(launch: Launch): Promise<Server> {
  switch (harnessOf(launch)) {
    case "adapter":
      return startLines(launch.adapter_argv?.length ? launch.adapter_argv : launch.serve_argv, launch.cwd, launch.env);
    case "acp":
      acpDialect(launch); // an unknown dialect starts nothing
      return startLines(launch.serve_argv, launch.cwd, launch.env);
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
  const adapterName = typeof launch.adapter_config?.name === "string" ? launch.adapter_config.name.trim() : "";
  const names: Partial<Record<string, string>> = {
    acp: launch.acp?.name?.trim() || "the agent",
    adapter: adapterName || "the agent",
  };
  const name = names[harness] ?? `the ${harness} server`;
  return `${name}${version ? ` (${version})` : ""}`;
}

export const defaultDeps: HolderDeps = {
  startServer: serverFor,
  adapter: adapterFor,
  channelPath,
  exit: (code) => process.exit(code),
};

/** A message for the agent: what the log gets (`text`) and what only the agent gets (`note`, the words of a correction). */
type Message = Omit<PendingMessage, "id" | "source"> & {
  source: Source;
  /** The id that it has in `queued` while it waits; without it the message gets one there. */
  id?: string;
  /** Its id in `pending` of the record. */
  pendingId?: string;
};

/** A message that waits until the agent can take it. */
interface Queued extends Message {
  id: string;
  /** It is on its way: the user cannot take it back any more. */
  going?: boolean;
}

/** What the agent gets with a changed message when it still knows the earlier one. */
export const CorrectionNote =
  "[takt] This message replaces the user's previous message, whose answer they stopped. Follow this version instead of that one.";

/** What the agent gets with a message whose first attempt ended at the usage limit after a part of the work. */
export const LimitNote = "[takt] the usage limit was reset, continue from where you stopped, do not repeat what is done";

/** The words of a usage limit in an error, for a CLI that does not name the cause; the same as `Comments.LimitRegex` of takt. */
const LimitWords =
  /(usage|rate)[ -]?limit|limit (reached|exceeded)|out of (usage|credits)|hit your (\w+ )?limit|resets? (at|in) |too many requests|(error|status|http)\W{0,3}429\b/i;

const newId = () => randomBytes(8).toString("hex");

/** The ids by which a reader of the log knows a message of the record: those of `pending` and of `with_answer` messages. */
const idsOf = (messages: Message[]) => messages.flatMap((m) => m.pendingId ?? (m.with_answer && m.id ? m.id : []));

/** The words for the agent only that go with a message. */
const noteOf = ({ note, edits }: Message) => (edits && !edits.ref ? CorrectionNote : note);

/**
 * The messages as the one text that the agent gets. A note goes after its message, because a slash command must stay at
 * the start; the same note of several messages goes once, after the last of them.
 */
function forAgent(messages: Message[]): string {
  return messages
    .flatMap((m, i) => {
      const note = noteOf(m);
      return note && !messages.slice(i + 1).some((later) => noteOf(later) === note) ? [m.text, note] : [m.text];
    })
    .join("\n\n");
}

const messageOf = (e: unknown) => (e instanceof Error ? e.message : String(e));

const notSent = (e: unknown) => `could not send the prompt: ${messageOf(e)}`;

/** The agent does not know the request of a compaction: HTTP 404/405, or codex's answer to an unknown method. */
const NoCompactRoute = / HTTP 40[45]\b|unknown variant `thread\/compact\/start`/;

/** During a turn the agent tells what fills the context at most this often. */
const SnapshotMs = 60_000;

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
    running = server = await deps.startServer(launch);
    adapter = deps.adapter(launch, running, {});
    await adapter.open(null, log.turn);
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
      logged: (id) => log.has(id),
      // one turn, no record: nothing to keep
      state: () => {},
      delivered: () => {},
      free: async () => false,
    });
    void running.exited.then(({ code, tail }) => resolve({ reason: "error", error: exitText(launch, code, tail) }));
  });
  let end: { reason: "stop" | "interrupted" | "error"; error?: string };
  try {
    await adapter.send(prompt, false, "queue");
    end = await ended;
  } catch (e) {
    end = { reason: "error", error: notSent(e) };
  }
  write({ kind: "turn_end", reason: end.reason, ...(end.error ? { error: end.error } : {}) });
  await adapter.close().catch((e) => process.stderr.write(`close: ${String(e)}\n`));
  running.kill();
  const error = end.reason === "error" ? (end.error ?? "the turn failed") : end.reason === "interrupted" ? "the turn was interrupted" : null;
  return { text: last, error };
}

type Status = "idle" | "running" | "waiting";

/**
 * One session: owns the agent server, writes the event log and the record status, takes commands over the channel
 * and ends after `idle_minutes` without a turn. After a turn whose context reached the session's threshold (the
 * record's `window`, else `window_default`) it asks the agent to compact once.
 *
 * The service starts it with the id of a claim (`starting` of the record). Until the agent has accepted every message
 * of `pending`, the session belongs to that claim and `holder` is not in the record, so new messages go into `pending`
 * and not to the channel. A holder whose claim was replaced or whose session was stopped changes nothing and ends.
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
  /** The ask that this holder answers now. `ended`: the adapter has told its end meanwhile. */
  private answering: { id: string; ended?: string } | null = null;
  private idleTimer: ReturnType<typeof setTimeout> | null = null;
  private ending = false;
  /** The session belongs to another holder: nothing more goes into its log. */
  private left = false;
  private readonly token = randomBytes(24).toString("base64url");
  /** The messages of `pending` that the agent has accepted. */
  private readonly accepted = new Set<string>();
  /** The compaction that runs now. */
  private compaction: object | null = null;
  /** The last compaction, to its end. */
  private compacted: Promise<void> = Promise.resolve();
  /**
   * The messages that wait: those of the user during a turn, those `with_answer` during an ask, and all during a
   * compaction. One leaves the queue when the agent has accepted it.
   */
  private queue: Queued[] = [];
  /** The messages that go into the running turn, to their end. */
  private releasing: Promise<unknown> = Promise.resolve();
  /** The agent is gone or takes no messages: the queue stays for the next holder. */
  private closing = false;
  /** A client was told that this holder closes, because the session was idle: a new message would be cut off. */
  private agreed = false;
  /** Who the messages of the turn are from. */
  private readonly sources = new Set<Source>();
  /** The turn began with a message of this holder, not by the agent itself. */
  private asWritten = false;
  /** `edit` of the record: the stopped turn that the user can change. */
  private edit: EditRef | null = null;
  /** The messages that the agent got in this turn. */
  private given: Message[] = [];
  /** The messages that the adapter keeps for a later turn, with the text it got. */
  private handed: { text: string; messages: Message[] }[] = [];
  /** The agent wrote something or used a tool in this turn. */
  private worked = false;
  /** The record has `limit_wait`: the end of a turn clears it. */
  private limited = false;
  /** The usage limit has ended this holder: the messages of its last turn go back to the record. */
  private held = false;
  /** The launch is a reviewer's: its owner repeats a failed turn. */
  private fixed = false;
  /** The process of the agent has ended. */
  private serverGone = false;
  /** The tools of the turn that run now. */
  private readonly tools = new Set<string>();
  /** The adapter has `compact` and this version of the agent has not refused it as unknown. */
  private canCompact = false;
  /** The context of the last model step of the turn. */
  private lastContext = 0;
  /** When the agent was last asked what fills the context. */
  private snapshotAt = 0;
  private writes: Promise<unknown> = Promise.resolve();
  readonly log: EventLog;

  constructor(
    readonly store: RecordStore,
    readonly deps: HolderDeps = defaultDeps,
    /** The id of the claim that this holder was started for; without it the claim is not checked. */
    readonly startId?: string,
  ) {
    this.log = new EventLog(store.log);
  }

  get status(): Status {
    return this.pendingAsk ? "waiting" : this.inTurn ? "running" : "idle";
  }

  /** Starts the server, opens the session, sends the pending messages and takes the channel into the record. */
  async start(): Promise<void> {
    const record = this.store.read();
    if (!record) {
      throw new Error(`no session record ${this.store.path}`);
    }
    const launch = record.launch;
    const isAdapter = launch && harnessOf(launch) === "adapter";
    const hasArgv =
      launch &&
      (Array.isArray(launch.serve_argv) ||
        (isAdapter && Array.isArray(launch.adapter_argv) && launch.adapter_argv.length > 0));
    if (!hasArgv) {
      throw new Error(isAdapter ? "the record has no launch.adapter_argv" : "the record has no launch.serve_argv");
    }
    this.launch = launch;
    this.edit = record.edit ?? null;
    this.fixed = record.launch_fixed === true;
    let pending: PendingMessage[];
    try {
      const session = await this.openSession(launch, record);
      if (!session) {
        return;
      }
      const { server, adapter, thread, state } = session;
      const version = agentVersion(launch);
      this.canCompact = adapter.compact !== undefined && record.compact_missing !== version;
      const opened = await this.commit((r) => {
        if (this.ending) {
          return false;
        }
        r.thread_id = thread;
        if (state) {
          r.adapter_state = { ...(r.adapter_state ?? {}), ...state };
        }
        r.pid = process.pid;
        r.server_pid = server.pid;
        r.ended_at = null;
        r.error = null;
        r.waiting_for = null;
        r.compact = this.canCompact;
        if (r.compact_missing !== version) {
          r.compact_missing = null; // another version of the agent: its route is tried again
        }
        r.compacting = false;
        takeQueued(r);
        if (r.status !== "running") {
          r.status = "idle";
        }
      });
      if (this.ending) {
        return;
      }
      if (!opened) {
        await this.leave();
        return;
      }
      pending = pendingOf(opened);
      this.limited = Boolean(opened.limit_wait);
      this.channel = new Channel(this.deps.channelPath(this.store.sid), this.token, (c) => this.command(c));
      await this.channel.listen();
      void server.exited.then(({ code, tail }) => this.serverExited(code, tail));
      adapter.watch(this);
    } catch (e) {
      await this.fail(messageOf(e));
      return;
    }
    try {
      await this.deliver(pending);
    } catch (e) {
      await this.giveUp(notSent(e));
    }
  }

  /** Starts the agent's server and makes its adapter; null when the holder has ended meanwhile. */
  private async connect(launch: Launch, record: SessionRecord): Promise<{ server: Server; adapter: Adapter } | null> {
    const server = await this.deps.startServer(launch);
    this.server = server;
    if (this.ending) {
      server.kill(); // ended before there was a server to stop
      return null;
    }
    const adapter = this.deps.adapter(launch, server, { ...(record.adapter_state ?? {}) });
    this.adapter = adapter;
    return { server, adapter };
  }

  /**
   * Opens the session of the record. When a changed message waits that takes the place of the one before it, the session is
   * opened as it was before that one; when the agent cannot do it, the message becomes a correction. Null: the holder has
   * ended or the session is not its own any more.
   */
  private async openSession(launch: Launch, record: SessionRecord): Promise<({ server: Server; adapter: Adapter } & Omit<Rewound, "rewound">) | null> {
    const first = await this.connect(launch, record);
    if (!first) {
      return null;
    }
    const thread = record.thread_id ?? null;
    const ref = [...(record.queued ?? []), ...pendingOf(record)].find((m) => m.edits?.ref)?.edits?.ref;
    if (!thread || !ref) {
      return { ...first, thread: await first.adapter.open(thread, this.log.turn) };
    }
    let opened: Rewound | null = null;
    let error = `${agentName(launch)} cannot do it`;
    if (first.adapter.rewind) {
      try {
        opened = await first.adapter.rewind(thread, ref);
        if (opened.rewound) {
          return { ...first, ...opened };
        }
        error = opened.error ?? error;
      } catch (e) {
        error = messageOf(e);
      }
    } else {
      opened = { thread: await first.adapter.open(thread, this.log.turn), rewound: false };
    }
    // written before the session goes on: a start that comes after a crash does not try the rewind again
    const written = this.ending ? null : await this.commit((r) => (this.ending ? false : forgetRewind(r)));
    if (this.ending) {
      return null;
    }
    if (!written) {
      await this.leave();
      return null;
    }
    this.edit = written.edit ?? null;
    this.write({
      kind: "system",
      code: "rewind_failed",
      text: `Агент помнит прежний вариант сообщения, новый текст отправлен как поправка: ${error}`,
    });
    if (opened) {
      return { ...first, ...opened };
    }
    await this.closeAdapter(); // the attempt has used up this process of the agent
    first.server.kill();
    const again = await this.connect(launch, record);
    return again && { ...again, thread: await again.adapter.open(thread, this.log.turn) };
  }

  /**
   * Sends the pending messages, also those that come meanwhile, and publishes the channel once the agent has accepted
   * all of them. They leave the record only after that: a crash before it leaves them to the next holder.
   */
  private async deliver(pending: PendingMessage[]): Promise<void> {
    let batch = pending;
    while (!this.ending) {
      if (batch.length) {
        if (this.compaction) {
          await this.compacted; // the agent has not accepted a text that waits in the queue
          continue;
        }
        await this.pass(batch.map(({ id, ...m }) => ({ ...m, source: m.source as Source, pendingId: id, ...(m.with_answer ? { id } : {}) })));
        for (const m of batch) {
          this.accepted.add(m.id);
        }
      }
      let left: PendingMessage[] = [];
      const written = await this.commit((r) => {
        if (this.ending) {
          return false; // `end` writes what was accepted
        }
        left = this.waiting(r);
        setPending(r, left);
        if (!left.length) {
          r.holder = {
            pid: process.pid,
            channel: this.channel?.path ?? "",
            protocol: ChannelProtocol,
            exe: process.execPath,
            token: this.token,
          };
          r.starting = null;
          if (!this.inTurn && r.status === "running") {
            r.status = "idle";
          }
        }
      });
      if (this.ending) {
        return;
      }
      if (!written) {
        await this.leave();
        return;
      }
      if (!left.length) {
        if (!this.inTurn) {
          this.armIdle();
        }
        return;
      }
      batch = left;
    }
  }

  /** The messages of the record that the agent has not accepted. */
  private waiting(r: SessionRecord): PendingMessage[] {
    return pendingOf(r).filter((m) => !this.accepted.has(m.id));
  }

  /** A command from the channel. */
  async command(c: Command): Promise<Reply> {
    switch (c.cmd) {
      case "send":
        if (typeof c.text !== "string" || !c.text.trim()) {
          return { ok: false, error: "send needs text" };
        }
        if (this.agreed) {
          return { ok: false, error: "the session is closing: send the message again in a moment" };
        }
        if (c.edits) {
          return this.correct(c.text, c.edits.turn);
        }
        return this.give({
          text: c.text,
          source: c.source ?? "panel",
          ...(typeof c.id === "string" && c.id ? { id: c.id } : {}),
          ...(c.with_answer === true ? { with_answer: true } : {}),
        });
      case "send_now":
        return this.sendNow();
      case "unsend":
        return this.unsend(String(c.id ?? ""));
      case "answer":
        return this.answer(String(c.ask_id ?? ""), c.reply, c.text);
      case "interrupt":
        await this.interrupt();
        return { ok: true };
      case "close":
        return this.close(
          c.if_idle === true,
          typeof c.why === "string" && c.why.trim() ? c.why : "closed",
          c.allow_waiting === true,
        );
      case "status":
        return { ok: true, status: this.status, turn: this.log.turn, waiting_for: this.pendingAsk };
      case "window":
        return this.window(c.tokens);
      default:
        return { ok: false, error: `unknown command ${(c as { cmd?: string }).cmd}` };
    }
  }

  /**
   * A user message: an answer while an ask waits (a single question gets it as a custom answer, a permission is rejected
   * with it as the message; it is no answer to several questions, so it withdraws them and goes into the turn at once, or
   * after it when the agent takes nothing in mid-turn), a message into the running turn, or a new turn. During a turn a
   * message of the user waits until the agent can take it, during a compaction every message waits for its end. A message of the queue is never
   * the user's answer: it withdraws an open question and goes into the turn; one `with_answer` waits for the answer.
   */
  send(text: string, source: Source): Promise<void> {
    return this.pass([{ text, source }]);
  }

  /** `send` over the channel. */
  private async give(message: Message): Promise<Reply> {
    if (!message.with_answer) {
      await this.pass([message]);
      return { ok: true };
    }
    const id = message.id ?? newId();
    await this.pass([{ ...message, id }]);
    if (!this.keeps(id)) {
      return { ok: true };
    }
    // its sender looks for the id in the record, so the record has it before the reply
    if (!(await this.publish())) {
      const waits = this.queue.find((m) => m.id === id && !m.going);
      if (waits) {
        this.queue = this.queue.filter((m) => m !== waits);
        return { ok: false, error: "the record of the session was not written: send the message again" };
      }
    }
    return { ok: true, held: true };
  }

  /** The agent has not accepted the `with_answer` message yet. */
  private keeps(id: string): boolean {
    return this.queue.some((m) => m.id === id) || this.keptByAdapter().some((m) => m.id === id);
  }

  /** The `with_answer` messages that the adapter keeps for a later turn. */
  private keptByAdapter(): PendingMessage[] {
    return this.handed.flatMap(({ messages }) => messages).filter((m): m is Queued => m.with_answer === true && m.id !== undefined);
  }

  /** A changed message for an agent that keeps the earlier one: a new turn, only when no other has come in between. */
  private async correct(text: string, turn: number): Promise<Reply> {
    if (this.busy()) {
      return { ok: false, busy: true, error: "the agent is working: a turn, a question or a compaction is in progress" };
    }
    if (this.edit?.turn !== turn) {
      return { ok: false, busy: true, error: `turn ${turn} is not the stopped turn at the end of the session` };
    }
    await this.pass([{ text, source: "panel", edits: { turn, ref: null } }]);
    return { ok: true };
  }

  /** `send` for messages that go to the agent as one text. */
  private async pass(all: Message[]): Promise<void> {
    const adapter = this.need();
    if (this.compaction) {
      this.enqueue(all);
      return;
    }
    // in the queue of the holder and not in that of the adapter: there the record has it
    const hold = this.pendingAsk !== null || (this.inTurn && (adapter.midTurn === "never" || this.interrupting));
    const messages = hold ? all.filter((m) => !m.with_answer) : all;
    if (messages.length < all.length) {
      this.enqueue(all.filter((m) => m.with_answer));
    }
    if (!messages.length) {
      return;
    }
    const text = messages.map((m) => m.text).join("\n\n");
    const full = forAgent(messages);
    const source = messages[0].source;
    const ids = idsOf(messages);
    let atOnce = false;
    if (this.pendingAsk) {
      const ask = this.pendingAsk;
      const several = (ask.questions?.length ?? 0) > 1;
      if (ask.kind === "permission" || (source !== "queue" && !several)) {
        await this.answer(ask.id, ask.kind === "permission" ? "reject" : [], text);
        return;
      }
      await this.withdraw(ask);
      await this.releasing; // the messages that waited for the end of the question came first
      atOnce = adapter.midTurn !== "never"; // the agent was told that a message follows
    }
    this.disarmIdle();
    const busy = this.inTurn;
    if (busy && source === "panel" && !atOnce && !adapter.waits?.()) {
      this.enqueue(messages);
      return;
    }
    if (busy) {
      // into the running turn, or queued by the adapter: then it is logged when the agent takes it (`delivered`)
      if ((await adapter.send(full, busy, source)) === "sent") {
        this.said(text, source, ids);
        this.gave(messages);
      } else {
        this.hand(full, messages);
      }
      return;
    }
    this.beginTurn(messages.find((m) => m.edits)?.edits);
    this.asWritten = true;
    for (const m of messages) {
      this.sources.add(m.source); // the log names only the first one
    }
    this.said(text, source, ids);
    this.gave(messages);
    try {
      if ((await adapter.send(full, busy, source)) === "queued") {
        process.stderr.write("the adapter queued a message to an idle session\n");
      }
    } catch (e) {
      if (!busy) {
        this.turnEnded("error", notSent(e));
      }
      throw e;
    }
  }

  /** The agent has a message of a person or of the queue. `ids`: those of `pending`, by which the panel knows that it is in the log. */
  private said(text: string, source: Source, ids: string[] = []): void {
    this.sources.add(source);
    this.write({ kind: "user", text, source, ...(ids.length ? { messages: ids } : {}) });
  }

  /** The adapter keeps these messages for a later turn. */
  private hand(text: string, messages: Message[]): void {
    this.handed.push({ text, messages });
    if (messages.some((m) => m.with_answer)) {
      void this.publish();
    }
  }

  /** The agent has these messages in the running turn. */
  private gave(messages: Message[]): void {
    if (this.held) {
      this.queue.push(...this.again(messages)); // the turn ended at the limit while they were on their way
    } else {
      this.given.push(...messages);
    }
  }

  /**
   * The user's messages of a turn that ended at the usage limit, to be sent once more. One that changed an earlier message
   * is a plain one now: the conversation has it in the place of that message already. The queue resumes its session itself.
   */
  private again(messages: Message[]): Queued[] {
    return messages
      .filter((m) => m.source === "panel")
      .map(({ text, source, note }) => {
        const words = this.worked ? LimitNote : note;
        return { id: newId(), text, source, ...(words ? { note: words } : {}) };
      });
  }

  private enqueue(messages: Message[]): void {
    for (const m of messages) {
      this.queue.push({ ...m, id: m.id ?? newId() });
    }
    void this.publish();
  }

  /**
   * The queue in the record is what the panel shows. A message on its way is not there any more, but one `with_answer` stays
   * until the agent has accepted it: its sender takes a missing id as delivered. Resolves with the record, or with nothing
   * when it was not written.
   */
  private publish(): Promise<unknown> {
    const queued = joined(this.keptByAdapter(), this.queue.filter((m) => !m.going || m.with_answer)).map(kept);
    return this.save((r) => {
      r.queued = queued;
    });
  }

  /** The agent has accepted these messages of the queue. */
  private leaveQueue(messages: Queued[]): void {
    this.queue = this.queue.filter((m) => !messages.includes(m));
    if (messages.some((m) => m.with_answer)) {
      void this.publish();
    }
  }

  /** Takes a message of the user back that has not gone to the agent; the reply has its text. */
  private unsend(id: string): Reply {
    const message = this.queue.find((m) => m.id === id && !m.going);
    if (!message) {
      return { ok: false, error: "the agent has this message already" };
    }
    if (message.source !== "panel") {
      return { ok: false, error: "only a message of the user can be taken back" };
    }
    this.queue = this.queue.filter((m) => m !== message);
    void this.publish();
    return { ok: true, text: message.text };
  }

  /**
   * The messages that wait go at once: every open ask is closed without an answer, or the running turn is stopped and they
   * begin the next one.
   */
  private async sendNow(): Promise<Reply> {
    if (this.compaction) {
      return { ok: false, busy: true, error: "the context is being compacted: the messages go after it" };
    }
    if (!this.queue.length && !this.keptByAdapter().length) {
      return { ok: false, error: "no message waits" };
    }
    if (this.pendingAsk) {
      // parallel tools ask one after another: the next ask would hold the messages back again
      while (this.pendingAsk && this.queue.length) {
        const ask: Ask = this.pendingAsk;
        if (ask.kind === "question") {
          await this.withdraw(ask);
        } else {
          await this.answer(ask.id, "reject");
        }
        await this.releasing;
      }
    } else if (!this.interrupting) {
      await this.interrupt();
    }
    return { ok: true };
  }

  /** The messages that wait, marked as on their way. */
  private take(): Queued[] {
    const batch = this.queue.filter((m) => !m.going);
    for (const m of batch) {
      m.going = true;
    }
    if (batch.length) {
      void this.publish();
    }
    return batch;
  }

  /** An ask has ended: the messages that waited for it go into the turn, unless the adapter raises its next ask. */
  private askEnded(): void {
    const earlier = this.releasing;
    this.releasing = (async () => {
      await new Promise((resolve) => setTimeout(resolve, 0)); // an adapter raises the next ask of parallel tools in this time
      await earlier;
      if (this.inTurn) {
        // without a way into the turn they stay in the queue, which starts the next one
        return this.adapter?.midTurn !== "never" && this.free();
      }
      if (this.queue.length && !this.pendingAsk && !this.compaction && !this.closing) {
        void this.next(() => {});
      }
      return false;
    })();
  }

  free(): Promise<boolean> {
    if (!this.inTurn || this.compaction || this.pendingAsk || this.interrupting || this.ending) {
      return Promise.resolve(false);
    }
    const batch = this.take();
    if (!batch.length) {
      return Promise.resolve(false);
    }
    const done = this.release(batch);
    this.releasing = done;
    return done;
  }

  /** Sends messages into the running turn. One that the agent refuses waits again, and so do the rest when the agent asks something. */
  private async release(batch: Queued[]): Promise<boolean> {
    const waitAgain = () => {
      for (const m of batch) {
        m.going = false; // those that the agent has are not in the queue
      }
      void this.publish();
    };
    for (const message of batch) {
      if (this.pendingAsk) {
        waitAgain();
        return message !== batch[0];
      }
      try {
        const text = forAgent([message]);
        if ((await this.need().send(text, this.inTurn, message.source)) === "sent") {
          this.said(message.text, message.source, idsOf([message]));
          this.gave([message]);
        } else {
          this.hand(text, [message]);
        }
      } catch (e) {
        process.stderr.write(`${notSent(e)}\n`);
        waitAgain();
        return false;
      }
      this.leaveQueue([message]);
    }
    return true;
  }

  /** The agent has nothing to do: the messages that wait become one new turn; without any the session rests. */
  private async next(rest: () => void): Promise<void> {
    await this.releasing;
    if (this.ending || this.inTurn) {
      return; // a turn that has started meanwhile takes them
    }
    const batch = this.take();
    if (!batch.length) {
      rest();
      return;
    }
    try {
      await this.pass(batch);
    } catch (e) {
      await this.giveUp(notSent(e)); // its sender was told that the session has it: the next holder sends it
      return;
    }
    this.leaveQueue(batch);
  }

  async answer(askId: string, reply: string | string[] | undefined, text?: string): Promise<Reply> {
    const ask = this.pendingAsk;
    if (!ask || ask.id !== askId) {
      return { ok: false, error: ask ? `the pending ask is ${ask.id}, not ${askId}` : "no ask is pending" };
    }
    const value = reply ?? (ask.kind === "permission" ? "reject" : []);
    await this.reply(ask, value, text);
    if (text) {
      this.said(text, "answer");
    }
    const shown = Array.isArray(value) ? value.filter(Boolean).join(", ") : value; // a skipped question has an empty entry
    const parts = ask.questions?.length ?? 0;
    const replies = !text && parts > 1 && Array.isArray(value) && value.length === parts ? { replies: value } : {};
    this.write({ kind: "answer", ask_id: ask.id, reply: shown || (text ? "custom" : ""), ...replies, ...(text ? { text } : {}) });
    await this.resolved(ask);
    return { ok: true };
  }

  /** Gives the agent the answer. What the adapter tells of the end of this ask meanwhile is this answer. */
  private async reply(ask: Ask, value: string | string[], text?: string): Promise<void> {
    const mine: { id: string; ended?: string } = { id: ask.id };
    this.answering = mine;
    let failed = true;
    try {
      await this.need().reply(ask, value, text);
      failed = false;
    } finally {
      if (this.answering === mine) {
        this.answering = null;
      }
      if (failed && mine.ended !== undefined) {
        this.answered(ask.id, mine.ended);
      }
    }
  }

  /** Takes an open question back: the agent is told why, the log has `cancel` and nothing of the user. */
  private async withdraw(ask: Ask): Promise<void> {
    await this.reply(ask, [], Withdrawn);
    this.write({ kind: "answer", ask_id: ask.id, reply: "cancel" });
    await this.resolved(ask);
  }

  private async resolved(ask: Ask): Promise<void> {
    if (this.pendingAsk && this.pendingAsk.id !== ask.id) {
      return; // the agent has asked again already, and the record says so
    }
    this.pendingAsk = null;
    const written = this.save((r) => {
      r.waiting_for = null;
      r.status = this.inTurn ? "running" : "idle";
    });
    this.askEnded();
    await written;
  }

  async interrupt(): Promise<void> {
    if (!this.inTurn) {
      return;
    }
    this.interrupting = true;
    try {
      await this.need().interrupt();
    } catch (e) {
      this.interrupting = false; // the turn goes on
      throw e;
    }
  }

  /** A compaction counts as a turn here; what waits in the queue starts the next turn at once. */
  private busy(allowWaiting = false): boolean {
    if (this.compaction !== null || this.queue.length > 0) {
      return true;
    }
    return allowWaiting ? this.inTurn && this.pendingAsk === null : this.inTurn || this.pendingAsk !== null;
  }

  /** Ends the holder after the reply. With `ifIdle` only between turns (or while waiting on an ask if `allowWaiting`): nothing of the agent's work is cut off. */
  private close(ifIdle: boolean, why: string, allowWaiting = false): Reply {
    if (ifIdle) {
      if (this.busy(allowWaiting)) {
        return { ok: false, busy: true, error: "the agent is working: a turn, a question or a compaction is in progress" };
      }
      this.agreed = true;
    }
    setTimeout(() => void this.end(why), 10);
    return { ok: true };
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
    if (!this.inTurn && !this.held) {
      this.disarmIdle();
      this.beginTurn();
    }
  }

  turnEnded(reason: "stop" | "interrupted" | "error", error?: string, at?: number, limit?: UsageLimit | null): void {
    if (this.compaction || !this.inTurn || (at !== undefined && at < this.turnStartedAt)) {
      return;
    }
    const why = this.interrupting && reason !== "error" ? "interrupted" : reason;
    const words = error ?? "";
    const atLimit = why === "error" && !this.interrupting && !this.ending && !this.fixed && (limit === undefined ? LimitWords.test(words) : limit !== null);
    this.inTurn = false;
    this.interrupting = false;
    if (this.pendingAsk) {
      this.write({ kind: "answer", ask_id: this.pendingAsk.id, reply: "cancel" }); // nobody waits for it any more
      this.pendingAsk = null;
    }
    this.write({ kind: "turn_end", reason: why, ...(error ? { error } : {}) });
    if (atLimit) {
      this.hold(words || "the usage limit is reached", limit?.resets_at);
      return;
    }
    if (this.limited && !this.ending) {
      this.limited = false;
      void this.save((r) => {
        r.limit_wait = null;
      });
    }
    if (why === "stop" && !this.ending && this.overThreshold()) {
      this.compacted = this.compact(this.lastContext);
      return;
    }
    if (!this.ending) {
      void this.snapshot();
    }
    const failed = why === "error";
    const stopped = why === "interrupted" ? this.editable() : null;
    const rest = () => {
      const edit = this.queue.length ? null : stopped;
      this.edit = edit;
      void this.save((r) => {
        if (edit) {
          r.edit = this.waiting(r).length ? null : edit; // a message that waits comes after the stopped one
        }
        r.status = failed ? "failed" : "idle";
        r.error = failed ? (error ?? "the turn failed") : null;
        r.waiting_for = null;
        r.ended_at = new Date().toISOString();
      });
      this.armIdle();
    };
    if (this.queue.length && !this.ending && !this.closing) {
      void this.next(rest); // the session stays busy for its clients
    } else {
      rest();
    }
  }

  /**
   * The turn ended at the usage limit: its messages go back to the record with `limit_wait`, and the holder ends. The
   * service sends them after the reset.
   */
  private hold(error: string, resetsAt?: number): void {
    this.held = true;
    this.agreed = true; // a message that comes now would be cut off
    const later = this.handed.flatMap(({ messages }) => messages.map((m) => ({ ...m, id: (m.with_answer && m.id) || newId() })));
    this.handed = [];
    const waits = this.queue.filter((m) => !this.given.includes(m));
    for (const { pendingId } of [...this.given, ...later]) {
      if (pendingId) {
        this.accepted.add(pendingId); // what goes back is in the queue, most under a new id: the log has the line of this one
      }
    }
    this.queue = [...this.again(this.given), ...later, ...waits];
    void this.save((r) => {
      if (r.status === Stopped) {
        return;
      }
      r.limit_wait = {
        at: new Date().toISOString(),
        text: error,
        ...(resetsAt ? { resets_at: resetsAt } : {}),
        tries: Math.max(1, r.limit_wait?.tries ?? 0),
      };
      setPending(r, this.waiting(r));
      r.queued = this.queue.map(kept);
    });
    void this.end("the usage limit is reached", this.serverGone, error);
  }

  /** The turn as one that the user can change, when it has a message of theirs. */
  private editable(): EditRef | null {
    if (!this.sources.has("panel")) {
      return null;
    }
    // a rewind would also remove the instructions of the queue
    const own = this.asWritten && !this.sources.has("queue") && this.adapter?.rewind !== undefined;
    return { turn: this.log.turn, ref: own ? (this.adapter?.turnRef?.() ?? null) : null };
  }

  part(event: Event): void {
    if (this.held && event.kind === "system" && event.code === "message_not_delivered") {
      return; // the record keeps it
    }
    if (event.kind === "text" || event.kind === "tool" || event.kind === "plan") {
      this.worked = true;
    }
    if (this.write(event) && event.kind === "usage") {
      this.lastContext = event.context;
      // a turn can take hours: its reader does not wait for the end to see what fills the context
      if (this.inTurn && !this.compaction && Date.now() - this.snapshotAt >= SnapshotMs) {
        void this.snapshot();
      }
    }
    if (event.kind !== "tool" || !event.id) {
      return;
    }
    if (event.status === "running") {
      this.tools.add(event.id);
      return;
    }
    this.tools.delete(event.id);
    if (!this.tools.size && !this.adapter?.midTurn) {
      void this.free();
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
    if (this.answering?.id === askId) {
      this.answering.ended = reply; // the holder's own answer, which it logs itself
      return;
    }
    if (this.pendingAsk?.id !== askId) {
      return; // the holder's own answer, already logged
    }
    this.pendingAsk = null;
    this.write({ kind: "answer", ask_id: askId, reply });
    void this.save((r) => {
      r.waiting_for = null;
      r.status = this.inTurn ? "running" : "idle";
    });
    this.askEnded();
  }

  reconnecting(error: string): void {
    process.stderr.write(`event stream: ${error}; reconnecting\n`);
  }

  get turn(): number {
    return this.log.turn;
  }

  logged(id: string): boolean {
    return this.log.has(id);
  }

  state(patch: Record<string, unknown>): void {
    void this.save((r) => {
      r.adapter_state = { ...(r.adapter_state ?? {}), ...patch };
    });
  }

  delivered(text: string, source: Source): void {
    if (this.held) {
      return;
    }
    if (!this.inTurn) {
      this.disarmIdle();
      this.beginTurn();
    }
    const at = this.handed.findIndex((h) => h.text === text);
    const messages = at >= 0 ? this.handed.splice(at, 1)[0].messages : [];
    this.gave(messages);
    this.said(text, source, idsOf(messages));
    if (messages.some((m) => m.with_answer)) {
      void this.publish();
    }
  }

  // --- internals ---

  private overThreshold(): boolean {
    if (!this.canCompact) {
      return false;
    }
    let r: SessionRecord | null;
    try {
      r = this.store.read();
    } catch (e) {
      process.stderr.write(`record: ${String(e)}\n`); // the next turn end looks again
      return false;
    }
    const threshold = Number(r?.window || r?.window_default || 0);
    return threshold > 0 && this.lastContext >= threshold;
  }

  /**
   * One compaction between turns: the session is busy for its clients, but the log gets no turn lines. A failure is
   * logged and not tried again until the next turn end; without a route for it, not until another version of the agent.
   */
  private async compact(before: number): Promise<void> {
    const mine = {};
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
      const res = (await this.need().compact?.()) ?? {};
      if (res.unsupported) {
        this.canCompact = false;
        if (this.compaction === mine) {
          this.write({ kind: "system", code: "compact_failed", text: "Не удалось сжать контекст: агент не поддерживает сжатие" });
        }
      } else if (this.compaction === mine) {
        const to = res.after ? ` → ${short(res.after)}` : "";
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
    const more = this.queue.length > 0;
    void this.save((r) => {
      if (!more) {
        r.status = "idle";
      }
      r.compacting = false;
      r.ended_at = new Date().toISOString();
      if (!this.canCompact) {
        r.compact = false;
        r.compact_missing = this.launch ? agentVersion(this.launch) : null;
      }
    });
    await this.next(() => this.armIdle());
  }

  /** Logs what fills the context now, when the agent tells. */
  private async snapshot(): Promise<void> {
    this.snapshotAt = Date.now();
    try {
      const event = await this.adapter?.contextUsage?.();
      if (event && !this.ending) {
        this.write(event);
      }
    } catch (e) {
      process.stderr.write(`context usage: ${String(e)}\n`);
    }
  }

  /** `replaced`: the stopped turn whose place the new one takes. */
  private beginTurn(replaced?: EditRef): void {
    this.lastContext = 0;
    this.tools.clear();
    this.sources.clear();
    this.asWritten = false;
    this.edit = null;
    this.given = [];
    this.worked = false;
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
      ...(replaced ? { replaces: replaced.turn, rewound: replaced.ref !== null } : {}),
    });
    const at = new Date().toISOString();
    void this.save((r) => {
      r.edit = null;
      r.status = "running";
      r.turn_at = at;
      r.ended_at = null;
      r.error = null;
    });
  }

  /** False when the log already has the same part, or on a write error. */
  private write(event: Event): boolean {
    if (this.left) {
      return false;
    }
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

  /** The session is this holder's: its channel is in the record, or the record has its claim and was not stopped. */
  private owns(r: SessionRecord): boolean {
    return (
      this.startId === undefined ||
      r.holder?.token === this.token ||
      (r.starting?.id === this.startId && r.status !== Stopped)
    );
  }

  /**
   * Changes the record while the session is this holder's; null when it is not, or when `change` returned false.
   * Rejects when the change could not be written. The changes go one after another, in the order they are made.
   */
  private commit(change: (r: SessionRecord) => void | false): Promise<SessionRecord | null> {
    const written = this.writes.then(() => this.store.update((r) => (this.owns(r) ? change(r) : false)));
    this.writes = written.catch(() => {});
    return written;
  }

  /** `commit` for a change that nobody waits for: a failure is only reported. */
  private save(change: (r: SessionRecord) => void): Promise<unknown> {
    return this.commit(change).catch((e) => {
      process.stderr.write(`record: ${String(e)}\n`);
      return null;
    });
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
    this.closing = true;
    this.serverGone = true;
    if (this.compaction) {
      const text = `Не удалось сжать контекст: ${exitText(this.launch, code, tail, "the compaction")}`;
      this.write({ kind: "system", code: "compact_failed", text });
    } else if (this.inTurn) {
      this.turnEnded("error", exitText(this.launch, code, tail));
    }
    // an exit while idle loses nothing: the record stays idle and the next message starts a new holder
    await this.end(`${agentName(this.launch)} exited (code ${code})`, true);
  }

  /** The session did not open: the record gets the error and keeps the messages. */
  private async fail(error: string): Promise<void> {
    if (this.ending) {
      return;
    }
    this.ending = true;
    process.stderr.write(`${error}\n`);
    await this.save((r) => {
      // here: only the owner of the session writes its log, and a reader of the status finds the event there
      this.write({ kind: "system", code: "holder_error", text: error });
      r.status = "failed";
      r.error = error;
      r.holder = null;
      r.starting = null;
      r.pid = null;
      r.server_pid = null;
      r.ended_at = new Date().toISOString();
    });
    this.channel?.close();
    await this.closeAdapter();
    this.server?.kill();
    this.deps.exit(1);
  }

  /** A message was not accepted: the holder ends, the session is failed and the record keeps the message. */
  private async giveUp(error: string): Promise<void> {
    if (this.ending) {
      return;
    }
    process.stderr.write(`${error}\n`);
    this.closing = true;
    this.turnEnded("error", error);
    await this.end(error, false, error);
  }

  /** Ends without a change of the record or the log: the session was stopped or belongs to another holder. */
  private async leave(): Promise<void> {
    if (this.ending) {
      return;
    }
    this.ending = true;
    this.left = true;
    this.pendingAsk = null;
    this.disarmIdle();
    process.stderr.write(`session ${this.store.sid}: this start is not valid any more\n`);
    // the channel goes with the process: closing it would remove the socket, which can be the other holder's by now
    await this.closeAdapter();
    this.server?.kill();
    this.deps.exit(0);
  }

  private async closeAdapter(): Promise<void> {
    try {
      await this.adapter?.close();
    } catch (e) {
      process.stderr.write(`close: ${String(e)}\n`);
    }
  }

  /**
   * Ends the holder: the record keeps the session (status idle with its thread_id, or the failed/stopped status
   * that it has) and the messages that the agent has not accepted, so the next turn starts a new holder on the same
   * session. With `error` the session is failed. A `serverGone` process is not killed.
   */
  async end(why: string, serverGone = false, error?: string): Promise<void> {
    if (this.ending) {
      return;
    }
    this.ending = true;
    this.disarmIdle();
    if (this.compaction) {
      this.compaction = null; // no turn runs, so there is no turn to end
      this.inTurn = false;
    }
    if (this.inTurn) {
      this.turnEnded("interrupted");
    }
    this.write({ kind: "system", code: "holder_end", text: why });
    this.channel?.close();
    await this.closeAdapter();
    if (!serverGone) {
      this.server?.kill();
    }
    await this.save((r) => {
      r.holder = null;
      r.starting = null;
      r.server_pid = null;
      r.compacting = false;
      r.ended_at = new Date().toISOString();
      let messages = this.waiting(r);
      if (r.status !== Stopped) {
        const own = joined(this.keptByAdapter(), this.queue).map(kept);
        // the ones of the turn that ended at the limit are older than those that came during the start
        messages = this.held ? joined(own, messages) : joined(messages, own);
      }
      r.queued = [];
      setPending(r, messages); // the next holder of the session sends them
      if (error) {
        r.status = "failed";
        r.error = error;
      } else if (r.status === "running" || r.status === "waiting") {
        r.status = "idle";
      }
      r.waiting_for = null;
    });
    await this.writes;
    this.deps.exit(error ? 1 : 0);
  }
}
