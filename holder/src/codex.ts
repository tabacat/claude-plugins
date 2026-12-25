import {
  type Adapter,
  type Ask,
  CompactionStopped,
  DefaultRequestTimeouts,
  NoAnswer,
  num,
  type RequestTimeouts,
  type Rewound,
  type Server,
  type Sink,
  toolTitle,
} from "./adapter";
import { type Diff, type Event, explained, type Question } from "./events";
import { perQuestion } from "./opencode2";
import type { Launch } from "./record";
import type { JsonRpc } from "./stdio";
import { Version } from "./version";

type Obj = Record<string, unknown>;

const obj = (v: unknown): Obj => (v && typeof v === "object" && !Array.isArray(v) ? (v as Obj) : {});
const str = (v: unknown): string => (typeof v === "string" ? v : v == null ? "" : String(v));
const list = (v: unknown): unknown[] => (Array.isArray(v) ? v : []);

/** The streamed chunks that the holder does not log: only complete items go into the event log. */
const QuietNotifications = [
  "item/agentMessage/delta",
  "item/reasoning/summaryTextDelta",
  "item/reasoning/summaryPartAdded",
  "item/reasoning/textDelta",
  "item/commandExecution/outputDelta",
  "item/fileChange/outputDelta",
  "item/plan/delta",
];

/** A request of the app-server that waits for an answer of a person. */
interface Pending {
  rpcId: number | string;
  method: string;
  params: Obj;
}

/** A compaction that the holder asked for: a turn of codex whose events are not a turn of the session. */
interface Compacting {
  turnId: string | null;
  stopped: boolean;
  /** The size of the context in the last usage update of the compaction. */
  after: number;
  /** Ends the wait, with the error if it failed. */
  done: (error?: string) => void;
}

interface Tokens {
  input: number;
  cached: number;
  cacheWrite: number;
  output: number;
  reasoning: number;
}

function tokens(v: unknown): Tokens {
  const t = obj(v);
  return {
    input: num(t.inputTokens),
    cached: num(t.cachedInputTokens),
    cacheWrite: num(t.cacheWriteInputTokens),
    output: num(t.outputTokens),
    reasoning: num(t.reasoningOutputTokens),
  };
}

/** The size of the context in the `last` usage; after a compaction codex reports only its estimate of the total. */
function contextOf(last: unknown): number {
  const t = tokens(last);
  return t.input + t.cacheWrite || num(obj(last).totalTokens);
}

function minus(a: Tokens, b: Tokens): Tokens {
  const d = (x: number, y: number) => Math.max(0, x - y);
  return {
    input: d(a.input, b.input),
    cached: d(a.cached, b.cached),
    cacheWrite: d(a.cacheWrite, b.cacheWrite),
    output: d(a.output, b.output),
    reasoning: d(a.reasoning, b.reasoning),
  };
}

/**
 * Codex through `codex app-server` (JSON-RPC on stdio, verified on codex-cli 0.179.0). The thread and turn settings
 * come ready from the service in `launch.codex` (`thread`: the params of `thread/start` / `thread/resume`; `turn`: the
 * extras of `turn/start`). Turns come from `turn/started` / `turn/completed`, complete parts from `item/completed`,
 * usage from `thread/tokenUsage/updated`, asks from the approval and user-input requests of the server.
 */
export class Codex implements Adapter {
  readonly rpc: JsonRpc;
  private thread = "";
  private turnId: string | null = null;
  /** The turn of the last `turn/start`; null until codex has told its id. */
  private ref: string | null = null;
  private sink: Sink | null = null;
  private readonly pending = new Map<string, Pending>();
  private askCount = 0;
  private lastTotal: Tokens | null = null;
  private usageTurn: string | null = null;
  private baseline: Tokens | null = null;
  private compacting: Compacting | null = null;

  constructor(
    readonly launch: Launch,
    server: Server,
    readonly timeouts: RequestTimeouts = DefaultRequestTimeouts,
  ) {
    if (!server.rpc) {
      throw new Error("the codex adapter needs a stdio server");
    }
    this.rpc = server.rpc;
    this.rpc.onNotification = (method, params) => this.onNotification(method, params);
    this.rpc.onRequest = (id, method, params) => this.onRequest(id, method, params);
  }

  private get version(): string {
    return str(this.launch.version).trim() || "codex";
  }

  // thread/start or turn/start; an error (a refusal, a server that has exited) names the codex version
  private async start(method: "thread/start" | "turn/start", params: Obj): Promise<Obj> {
    try {
      return obj(await this.rpc.request(method, params, method === "turn/start" ? this.timeouts.accept : this.timeouts.open));
    } catch (e) {
      throw new Error(`${this.version}: ${e instanceof Error ? e.message : String(e)}`);
    }
  }

  async open(threadId: string | null): Promise<string> {
    try {
      const hello = {
        clientInfo: { name: "aiflow-holder", title: "aiflow", version: Version },
        capabilities: { experimentalApi: true, optOutNotificationMethods: QuietNotifications },
      };
      await this.rpc.request("initialize", hello, this.timeouts.handshake);
    } catch (e) {
      throw new Error(`${this.version}: app-server failed: ${e instanceof Error ? e.message : String(e)}`);
    }
    this.rpc.notify("initialized");
    const params = obj(obj(this.launch.codex).thread);
    let result: Obj;
    if (threadId) {
      try {
        result = obj(await this.rpc.request("thread/resume", { ...params, threadId, excludeTurns: true }, this.timeouts.open));
      } catch (e) {
        throw new Error(`${this.version}: could not resume the thread ${threadId}: ${e instanceof Error ? e.message : String(e)}`);
      }
    } else {
      result = await this.start("thread/start", params);
    }
    this.thread = str(obj(result.thread).id) || threadId || "";
    if (!this.thread) {
      throw new Error("codex did not return a thread id");
    }
    return this.thread;
  }

  watch(sink: Sink): void {
    this.sink = sink;
  }

  turnRef(): string | null {
    return this.ref;
  }

  /** Codex drops the turn of the message and all after it; the id of the thread stays, and so do the files. */
  async rewind(threadId: string, ref: string): Promise<Rewound> {
    const thread = await this.open(threadId);
    try {
      await this.rpc.request("thread/revert", { threadId: thread, beforeTurnId: ref }, this.timeouts.open);
    } catch (e) {
      if (e instanceof NoAnswer) {
        throw e; // codex may still do it, under the next turn
      }
      const error = e instanceof Error ? e.message : String(e);
      if (!/turn not found/i.test(error)) {
        return { thread, rewound: false, error: `${this.version}: ${error}` };
      }
    }
    return { thread, rewound: true };
  }

  async send(text: string, busy: boolean): Promise<"sent"> {
    const input = [{ type: "text", text, text_elements: [] }];
    if (busy && this.turnId) {
      try {
        await this.rpc.request("turn/steer", { threadId: this.thread, expectedTurnId: this.turnId, input }, this.timeouts.accept);
        return "sent";
      } catch (e) {
        if (e instanceof NoAnswer) {
          throw e; // codex may still take it: a new turn would have the message twice
        }
        // the turn has just ended: the message starts the next one
      }
    }
    const extras = obj(obj(this.launch.codex).turn);
    this.ref = null;
    const result = await this.start("turn/start", { ...extras, threadId: this.thread, input });
    const id = str(obj(result.turn).id);
    if (id) {
      this.turnId = id;
      this.ref = id;
    }
    return "sent";
  }

  /** Compacts the thread; codex runs it as a turn of its own and answers the request before that turn starts. */
  async compact(): Promise<{ after?: number }> {
    let done: Compacting["done"] = () => {};
    const ended = new Promise<string | undefined>((resolve) => {
      done = resolve;
    });
    const state: Compacting = { turnId: null, stopped: false, after: 0, done };
    this.compacting = state;
    try {
      await this.rpc.request("thread/compact/start", { threadId: this.thread }, this.timeouts.call);
      const error = await ended;
      if (error !== undefined) {
        throw new Error(error);
      }
      return state.after ? { after: state.after } : {};
    } finally {
      this.compacting = null;
    }
  }

  async interrupt(): Promise<void> {
    this.cancelPending();
    if (this.compacting) {
      this.compacting.stopped = true;
      if (this.compacting.turnId) {
        await this.interruptTurn(this.compacting.turnId);
      }
      return; // a compaction whose turn has not started yet is interrupted at its start
    }
    if (this.turnId) {
      await this.interruptTurn(this.turnId);
    }
  }

  private interruptTurn(turnId: string): Promise<unknown> {
    return this.rpc.request("turn/interrupt", { threadId: this.thread, turnId }, this.timeouts.call);
  }

  async reply(ask: Ask, reply: string | string[], text?: string): Promise<void> {
    const p = this.pending.get(ask.id);
    if (!p) {
      throw new Error(`the ask ${ask.id} is no longer pending`);
    }
    this.pending.delete(ask.id);
    const choice = Array.isArray(reply) ? str(reply[0]) : reply;
    switch (p.method) {
      case "item/commandExecution/requestApproval":
      case "item/fileChange/requestApproval":
        this.rpc.respond(p.rpcId, {
          decision: choice === "once" ? "accept" : choice === "always" ? "acceptForSession" : "decline",
        });
        break;
      case "item/permissions/requestApproval":
        this.rpc.respond(
          p.rpcId,
          choice === "once" || choice === "always"
            ? { permissions: p.params.permissions ?? {}, scope: choice === "always" ? "session" : "turn" }
            : { permissions: {}, scope: "turn" },
        );
        break;
      default: {
        const answers: Obj = {};
        const declined = reply === "reject" || (Array.isArray(reply) && reply.length === 0);
        if (!(declined && !text)) {
          const questions = userQuestions(p.params);
          const per = perQuestion(questions, reply, text);
          questions.forEach((q, i) => {
            if (per[i]) {
              answers[q.key] = { answers: per[i] };
            }
          });
        }
        this.rpc.respond(p.rpcId, { answers });
        return;
      }
    }
    if (text && ask.kind === "permission") {
      // a text instead of a choice: the request is declined and the text goes into the turn
      await this.send(text, true);
    }
  }

  async close(): Promise<void> {
    this.cancelPending();
  }

  // closes the requests that wait for a person: a command or file approval gets the decision `cancel`, a permissions
  // approval grants nothing, a question gets an empty set of answers; the log has the answer "cancel" for each
  private cancelPending(): void {
    for (const [askId, p] of this.pending) {
      if (p.method === "item/tool/requestUserInput") {
        this.rpc.respond(p.rpcId, { answers: {} });
      } else if (p.method === "item/permissions/requestApproval") {
        this.rpc.respond(p.rpcId, { permissions: {}, scope: "turn" });
      } else {
        this.rpc.respond(p.rpcId, { decision: "cancel" });
      }
      this.sink?.answered(askId, "cancel");
    }
    this.pending.clear();
  }

  private mine(params: Obj): boolean {
    return !this.thread || params.threadId === undefined || params.threadId === this.thread;
  }

  onNotification(method: string, params: Obj): void {
    const sink = this.sink;
    if (!sink || !this.mine(params)) {
      return;
    }
    if (this.compacting && this.compactionEvent(this.compacting, method, params)) {
      return;
    }
    switch (method) {
      case "turn/started":
        this.turnId = str(obj(params.turn).id) || this.turnId;
        this.ref ??= str(obj(params.turn).id) || null;
        sink.turnStarted();
        break;
      case "turn/completed": {
        const turn = obj(params.turn);
        const id = str(turn.id);
        if (id && this.turnId && id !== this.turnId) {
          return; // the end of a turn before the current one
        }
        const status = str(turn.status);
        if (status === "failed") {
          const { message, codexErrorInfo: info } = obj(turn.error);
          const limit = info === "usageLimitExceeded" ? {} : info ? null : undefined;
          sink.turnEnded("error", str(message) || "codex reported a failed turn", undefined, limit);
        } else {
          sink.turnEnded(status === "interrupted" ? "interrupted" : "stop");
        }
        break;
      }
      case "item/started": {
        const event = itemEvent(obj(params.item), true);
        if (event) {
          sink.part(event);
        }
        break;
      }
      case "item/completed": {
        const event = itemEvent(obj(params.item), false);
        if (event) {
          sink.part(event);
        }
        break;
      }
      case "thread/tokenUsage/updated":
        this.usage(str(params.turnId), obj(params.tokenUsage));
        break;
      case "serverRequest/resolved": {
        const [askId] = [...this.pending].find(([, p]) => p.rpcId === params.requestId) ?? [];
        if (askId !== undefined) {
          this.pending.delete(askId);
          sink.answered(askId, "resolved");
        }
        break;
      }
    }
  }

  /** The events of a compaction are not a turn of the session; true when the event was one of them. */
  private compactionEvent(state: Compacting, method: string, params: Obj): boolean {
    switch (method) {
      case "turn/started":
        state.turnId = str(obj(params.turn).id) || null;
        if (state.stopped && state.turnId) {
          this.interruptTurn(state.turnId).catch((e) => process.stderr.write(`interrupt: ${String(e)}\n`));
        }
        return true;
      case "turn/completed": {
        const turn = obj(params.turn);
        const id = str(turn.id);
        if (id && id !== state.turnId) {
          return true; // the end of a turn before the compaction
        }
        const status = str(turn.status);
        if (status === "failed") {
          state.done(str(obj(turn.error).message) || "codex reported a failed compaction");
        } else {
          state.done(status === "interrupted" ? CompactionStopped : undefined);
        }
        return true;
      }
      case "thread/tokenUsage/updated": {
        const usage = obj(params.tokenUsage);
        this.lastTotal = tokens(usage.total); // the next turn does not count the tokens of the compaction
        state.after = contextOf(usage.last);
        return true;
      }
      case "item/started":
      case "item/completed":
        return str(obj(params.item).type) === "contextCompaction"; // the holder logs the result
      default:
        return false;
    }
  }

  /**
   * The usage of the turn so far: the thread total minus the total before the turn. codex's output holds the reasoning
   * and its input the cached tokens; the event keeps reasoning apart (the reader adds it to output) and input with
   * the cached part (the reader counts input - cache_read as fresh).
   */
  private usage(turnId: string, usage: Obj): void {
    const id = turnId || this.turnId;
    if (!id) {
      return;
    }
    const total = tokens(usage.total);
    const last = tokens(usage.last);
    if (this.usageTurn !== id) {
      this.usageTurn = id;
      this.baseline = this.lastTotal ?? minus(total, last);
    }
    this.lastTotal = total;
    const d = minus(total, this.baseline ?? total);
    const window = num(usage.modelContextWindow);
    this.sink?.part({
      kind: "usage",
      id: `${id}:usage`,
      input: d.input,
      output: Math.max(0, d.output - d.reasoning),
      reasoning: d.reasoning,
      cache_read: d.cached,
      cache_write: d.cacheWrite,
      cost: 0,
      context: contextOf(usage.last),
      ...(window > 0 ? { window } : {}),
    });
  }

  /**
   * An ask id that the log does not have: codex counts its request ids from the start again in each process, and the
   * reader matches answers to asks over the whole log.
   */
  private newAskId(): string {
    for (;;) {
      const id = `ask-${this.sink?.turn ?? 0}-${++this.askCount}`;
      if (!this.sink?.logged(id)) {
        return id;
      }
    }
  }

  onRequest(id: number | string, method: string, params: Obj): void {
    const askId = this.newAskId();
    let ask: Ask | null = null;
    switch (method) {
      case "item/commandExecution/requestApproval":
        ask = permission(askId, `run: ${str(params.command) || "a command"}`, params);
        break;
      case "item/fileChange/requestApproval":
        ask = permission(askId, `edit files${params.grantRoot ? ` under ${str(params.grantRoot)}` : ""}`, params);
        break;
      case "item/permissions/requestApproval":
        ask = permission(askId, `grant permissions: ${JSON.stringify(params.permissions ?? {})}`, params);
        break;
      case "item/tool/requestUserInput": {
        const questions = userQuestions(params);
        ask = {
          id: askId,
          kind: "question",
          text: questions.map((q) => q.text || q.header).join("\n"),
          options: questions[0]?.options ?? [],
          questions,
        };
        break;
      }
      case "mcpServer/elicitation/request":
        this.rpc.respond(id, { action: "decline" });
        this.sink?.part({
          kind: "system",
          code: "elicitation_declined",
          text: `declined a request of the MCP server ${str(params.serverName) || "?"}: aiflow does not answer MCP elicitations`,
        });
        return;
      default:
        this.rpc.respond(id, null);
        this.sink?.part({ kind: "system", code: "unsupported_request", text: `codex asked ${method}: not supported` });
        return;
    }
    this.pending.set(askId, { rpcId: id, method, params });
    this.sink?.asked(ask);
  }
}

function permission(id: string, what: string, params: Obj): Ask {
  const reason = str(params.reason).trim();
  return { id, kind: "permission", text: reason ? `${what} (${reason})` : what, options: ["once", "always", "reject"] };
}

function userQuestions(params: Obj): Question[] {
  return list(params.questions)
    .map(obj)
    .map((q) => {
      const options = list(q.options).map(obj).map((o) => str(o.label));
      return {
        key: str(q.id),
        header: str(q.header),
        text: str(q.question || q.header),
        options,
        ...explained(list(q.options)),
        multiple: false,
        custom: q.isOther === true || options.length === 0,
      };
    });
}

function toolStatus(status: string, running: boolean, failed = false): "running" | "done" | "error" {
  if (running || status === "inProgress") {
    return "running";
  }
  return failed || status === "failed" || status === "declined" ? "error" : "done";
}

/** The event of a thread item; null for an item that is not logged (the user's own message, deltas, others). */
export function itemEvent(item: Obj, started: boolean): Event | null {
  const id = str(item.id);
  const status = str(item.status);
  switch (str(item.type)) {
    case "agentMessage":
    case "plan":
      return started || !str(item.text) ? null : { kind: "text", id, text: str(item.text) };
    case "reasoning": {
      if (started) {
        return null;
      }
      const summary = list(item.summary).map(str).join("\n").trim();
      const text = summary || list(item.content).map(str).join("\n").trim();
      return text ? { kind: "reasoning", id, text } : null;
    }
    case "commandExecution": {
      const command = str(item.command);
      const code = typeof item.exitCode === "number" ? item.exitCode : null;
      return {
        kind: "tool",
        id,
        name: "shell",
        title: toolTitle("shell", { command }),
        input: { command, ...(item.cwd ? { cwd: str(item.cwd) } : {}) },
        status: toolStatus(status, started, code !== null && code !== 0),
        output: str(item.aggregatedOutput),
      };
    }
    case "fileChange": {
      const changes = list(item.changes).map(obj);
      const paths = changes.map((c) => str(c.path));
      const diff: Diff[] = changes.map((c) => ({ path: str(c.path), ...counts(str(c.diff)), patch: str(c.diff) || undefined }));
      return {
        kind: "tool",
        id,
        name: "apply_patch",
        title: paths.join(", ") || "apply_patch",
        input: { path: paths[0] ?? "", paths },
        status: toolStatus(status, started),
        output: "",
        ...(diff.length ? { diff } : {}),
      };
    }
    case "mcpToolCall": {
      const name = `${str(item.server)}.${str(item.tool)}`;
      const error = str(obj(item.error).message);
      return {
        kind: "tool",
        id,
        name,
        title: toolTitle(name, item.arguments),
        input: item.arguments ?? {},
        status: toolStatus(status, started, !!error),
        output: error || contentText(obj(item.result).content),
      };
    }
    case "dynamicToolCall": {
      const name = str(item.tool) || "tool";
      return {
        kind: "tool",
        id,
        name,
        title: toolTitle(name, item.arguments),
        input: item.arguments ?? {},
        status: toolStatus(status, started, item.success === false),
        output: list(item.contentItems)
          .map(obj)
          .filter((c) => c.type === "inputText")
          .map((c) => str(c.text))
          .join(""),
      };
    }
    case "webSearch":
      return {
        kind: "tool",
        id,
        name: "web_search",
        title: toolTitle("web_search", { query: item.query }),
        input: { query: str(item.query) },
        status: started ? "running" : "done",
        output: "",
      };
    case "contextCompaction":
      return started ? null : { kind: "system", id, code: "context_compaction", text: "codex compacted the context" };
    default:
      return null;
  }
}

function contentText(content: unknown): string {
  return list(content)
    .map(obj)
    .filter((c) => c.type === "text")
    .map((c) => str(c.text))
    .join("");
}

/** The added and removed lines of a unified diff. */
export function counts(diff: string): { added: number; removed: number } {
  let added = 0;
  let removed = 0;
  for (const line of diff.split("\n")) {
    if (line.startsWith("+") && !line.startsWith("+++")) {
      added++;
    } else if (line.startsWith("-") && !line.startsWith("---")) {
      removed++;
    }
  }
  return { added, removed };
}
