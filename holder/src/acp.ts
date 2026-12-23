import {
  type AnyMessage,
  type AuthMethod,
  type ClientConnection,
  type ContentBlock,
  client,
  type PermissionOption,
  type PromptResponse,
  type RequestPermissionRequest,
  type RequestPermissionResponse,
  type SessionConfigOption,
  type SessionConfigSelectOption,
  type SessionModeState,
  type SessionNotification,
  type SessionUpdate,
  type Stream,
  type ToolCallContent,
} from "@agentclientprotocol/sdk";
import { type Adapter, type Ask, num, type Server, type Sink, type Source, toolTitle, Withdrawn } from "./adapter";
import { lineDiff } from "./diff";
import type { Diff, PlanEntry } from "./events";
import type { Launch } from "./record";
import type { Wire } from "./stdio";
import { Version } from "./version";

type Obj = Record<string, unknown>;

export const obj = (v: unknown): Obj => (v && typeof v === "object" && !Array.isArray(v) ? (v as Obj) : {});
export const str = (v: unknown): string => (typeof v === "string" ? v : v == null ? "" : String(v));
export const list = (v: unknown): unknown[] => (Array.isArray(v) ? v : []);

/** The version of the protocol that the adapter speaks. */
export const Protocol = 1;
const AuthRequired = -32000;
const NotFound = -32002;

/** What an extension of a CLI may do with the session. */
export interface AcpHost {
  /**
   * Asks the person and resolves with the result for the agent: `answer` makes it from the answer, `cancelled` is the
   * result when the turn is interrupted.
   */
  ask(ask: Omit<Ask, "id">, answer: (reply: string | string[], text?: string) => unknown, cancelled: unknown): Promise<unknown>;
  plan(entries: PlanEntry[], text?: string): void;
}

/** The mode, the model and the effort that a session gets when it opens; an empty one stays as the agent has it. */
export interface AcpSettings {
  mode?: string | null;
  model?: string | null;
  effort?: string | null;
  /** Other names that the agent can have for a value: `{ xhigh: ["extra"] }`. */
  names?: Record<string, string[]>;
}

/** What differs between the CLIs that speak ACP. */
export interface AcpDialect {
  /** The name of the CLI for messages. */
  name: string;
  /** What the user does when the CLI is not logged in. */
  loginHint: string;
  /** The id of the login method to try without a person; null when there is none. */
  authMethod(methods: AuthMethod[]): string | null;
  /** The words that go to the agent for a message (a long one may go through a file). */
  prompt?(text: string, launch: Launch): string;
  /** A prompt during a turn joins that turn. Without it a message to a busy agent waits for the end of the turn. */
  steers?: boolean;
  /** A known session continues with `session/resume` when the agent offers it, else with `session/load`. */
  resumes?: boolean;
  /** The settings that go through the protocol, not through the command line. */
  settings?(launch: Launch): AcpSettings;
  /** What the user can do about an error of the agent; null when there is nothing to add. */
  advice?(error: string): string | null;
  /** The extension methods of the CLI; a message of the agent comes here as a request or as a notification. */
  extensions?: Record<string, (params: Obj, host: AcpHost) => unknown>;
}

interface Pending {
  ask: Ask;
  settle(result: unknown): void;
  answer(reply: string | string[], text?: string): unknown;
  cancelled: unknown;
}

interface Tool {
  /** The id in the log; the agent's own id can come again in a later turn. */
  id: string;
  name: string;
  title: string;
  status: string;
  input: unknown;
  output: string;
  path: string;
  diff: Diff[];
  /** The part that was written last, without the output. */
  written: string;
}

interface Timeouts {
  initialize: number;
  session: number;
  authenticate: number;
}

const DefaultTimeouts: Timeouts = { initialize: 60_000, session: 180_000, authenticate: 60_000 };

/**
 * An agent that speaks the Agent Client Protocol v1 on its stdin and stdout. One `session/prompt` is one turn; its
 * response ends the turn. ACP v1 has no way to add to a running turn, so a message to a busy agent waits and becomes
 * the next prompt. An agent whose dialect `steers` takes it at once: the turn ends when every open prompt has its
 * response.
 */
export class Acp implements Adapter {
  private readonly connection: ClientConnection;
  private session = "";
  private sink: Sink | null = null;
  /** The updates count: false while `session/load` replays the conversation. */
  private live = false;
  private prompting = false;
  /** The prompts of the turn without a response yet; more than one only when the dialect steers. */
  private openPrompts = 0;
  /** The error of the prompt that started the turn. */
  private failure: { error: unknown } | null = null;
  private cancelling = false;
  private closed = false;
  private gone = false;
  private readonly early: ((sink: Sink) => void)[] = [];
  private readonly asks: Pending[] = [];
  private raised: Pending | null = null;
  private askCount = 0;
  private readonly queue: { text: string; source: Source; logged: boolean }[] = [];
  private readonly tools = new Map<string, Tool>();
  private buffer: { kind: "text" | "reasoning"; text: string; message: string } | null = null;
  private partCount = 0;
  private prefaceDue: boolean;
  /** The cost of the session so far, and what it was when the current turn started. */
  private cost: number;
  private costBefore: number;

  constructor(
    readonly launch: Launch,
    server: Server,
    readonly dialect: AcpDialect,
    state: Record<string, unknown> = {},
    readonly timeouts: Timeouts = DefaultTimeouts,
  ) {
    if (!server.wire) {
      throw new Error("the ACP adapter needs a stdio agent");
    }
    this.prefaceDue = state.preface_due === true;
    this.cost = this.costBefore = num(state.cost);
    const app = client({ name: "aiflow-holder" })
      .onNotification("session/update", (ctx) => this.onUpdate(ctx.params))
      .onRequest("session/request_permission", (ctx) => this.onPermission(ctx.params, ctx.signal));
    const host: AcpHost = {
      ask: (ask, answer, cancelled) => this.ask(ask, answer, cancelled),
      plan: (entries, text) => this.plan(entries, text),
    };
    // a method that nobody registered is answered with "method not found" by the SDK
    for (const [method, run] of Object.entries(dialect.extensions ?? {})) {
      app.onRequest(method, obj, (ctx) => run(ctx.params, host));
      app.onNotification(method, obj, async (ctx) => {
        await run(ctx.params, host);
      });
    }
    this.connection = app.connect(streamOf(server.wire, server.exited));
    void server.exited.then(() => {
      this.gone = true;
    });
  }

  async open(threadId: string | null): Promise<string> {
    const init = await this.call("initialize", this.timeouts.initialize, () =>
      this.connection.agent.request("initialize", {
        protocolVersion: Protocol,
        clientCapabilities: { fs: { readTextFile: false, writeTextFile: false }, terminal: false },
        clientInfo: { name: "aiflow-holder", version: Version },
      }),
    );
    if (init.protocolVersion !== Protocol) {
      throw new Error(`${this.name} speaks ACP version ${init.protocolVersion}; this aiflow-holder needs version ${Protocol}`);
    }
    const methods = init.authMethods ?? [];
    const resume = !!this.dialect.resumes && !!init.agentCapabilities?.sessionCapabilities?.resume;
    let lost = "";
    if (threadId) {
      if (resume || init.agentCapabilities?.loadSession) {
        try {
          const known = { sessionId: threadId, cwd: this.launch.cwd, mcpServers: [] };
          const opened = await this.loggedIn<Opened>(methods, resume ? "session/resume" : "session/load", () =>
            resume ? this.connection.agent.request("session/resume", known) : this.connection.agent.request("session/load", known),
          );
          await tick(); // the replayed updates that came with the response are handled first
          await this.setUp(threadId, opened);
          this.session = threadId;
          this.live = true;
          return threadId;
        } catch (e) {
          if (codeOf(e) !== NotFound) {
            throw e;
          }
          lost = `${this.name} no longer has the session ${threadId}`;
        }
      } else {
        lost = `${this.name} cannot continue a session`;
      }
    }
    const created = await this.loggedIn(methods, "session/new", () =>
      this.connection.agent.request("session/new", { cwd: this.launch.cwd, mcpServers: [] }),
    );
    await this.setUp(created.sessionId, created);
    this.session = created.sessionId;
    this.live = true;
    this.cost = this.costBefore = 0;
    this.prefaceDue = !!this.launch.preface;
    const due = this.prefaceDue;
    this.report((sink) => sink.state({ preface_due: due, cost: 0 }));
    if (lost) {
      this.report((sink) =>
        sink.part({
          kind: "system",
          code: "resume_unsupported",
          text: `${lost}: a new session started without the earlier conversation`,
        }),
      );
    }
    return this.session;
  }

  get midTurn(): "never" | undefined {
    return this.dialect.steers ? undefined : "never";
  }

  watch(sink: Sink): void {
    this.sink = sink;
    for (const report of this.early.splice(0)) {
      report(sink);
    }
  }

  async send(text: string, busy: boolean, source: Source): Promise<"sent" | "queued"> {
    if (this.dialect.steers && this.prompting && !this.cancelling) {
      this.prompt(text, true);
      return "sent";
    }
    if (busy || this.prompting) {
      this.queue.push({ text, source, logged: false });
      return "queued";
    }
    this.start(text);
    return "sent";
  }

  async interrupt(): Promise<void> {
    if (!this.prompting) {
      return;
    }
    this.cancelling = true;
    this.cancelAsks();
    await this.connection.agent.notify("session/cancel", { sessionId: this.session });
  }

  async reply(ask: Ask, reply: string | string[], text?: string): Promise<void> {
    const pending = this.raised;
    if (!pending || pending.ask.id !== ask.id) {
      throw new Error(`the ask ${ask.id} is no longer pending`);
    }
    this.raised = null;
    pending.settle(pending.answer(reply, text));
    if (text === Withdrawn) {
      // the message must not wait behind the next question
      for (const next of this.asks.filter((p) => p.ask.kind === "question")) {
        this.asks.splice(this.asks.indexOf(next), 1);
        next.settle(next.answer(reply, text));
      }
    }
    // the holder notes the answer after this call; the next ask comes after that
    setTimeout(() => this.raise(), 0);
  }

  async close(): Promise<void> {
    this.closed = true;
    this.cancelAsks();
    for (const message of this.queue.splice(0)) {
      this.sink?.part({ kind: "system", code: "message_not_delivered", text: `the session ended before this message was sent: ${message.text}` });
    }
    await tick(); // the answers above go out before the caller stops the agent
    this.connection.close();
  }

  // --- the turn ---

  // starts a prompt and returns at once; the response of the prompt is the end of the turn
  private start(text: string): void {
    this.prompting = true;
    this.cancelling = false;
    this.failure = null;
    this.costBefore = this.cost;
    this.tools.clear();
    this.buffer = null;
    this.prompt(text, false);
  }

  private prompt(text: string, steering: boolean): void {
    this.openPrompts += 1;
    let words = this.dialect.prompt?.(text, this.launch) ?? text;
    if (this.prefaceDue) {
      words = `${this.launch.preface ?? ""}${words}`;
      this.prefaceDue = false;
      this.sink?.state({ preface_due: false });
    }
    void this.connection.agent
      .request("session/prompt", { sessionId: this.session, prompt: [{ type: "text", text: words }] })
      .then(
        async (response) => {
          await tick(); // the last updates of the turn came before the response
          this.responded(response);
        },
        async (e) => {
          await tick();
          if (!steering) {
            this.failure = { error: e };
          } else if (!this.closed && !this.gone) {
            // the turn itself goes on: only this message did not reach it
            this.sink?.part({ kind: "system", code: "message_not_delivered", text: `${this.name}: ${this.explained(e)}: ${text}` });
          }
          this.responded(null);
        },
      );
  }

  private responded(response: PromptResponse | null): void {
    this.openPrompts -= 1;
    if (this.openPrompts === 0) {
      this.finish(response, this.failure?.error ?? null);
    }
  }

  private finish(response: PromptResponse | null, error: unknown): void {
    this.prompting = false;
    if (this.closed || (error && this.gone)) {
      return; // the holder reports the exit of the agent itself, with the end of its stderr
    }
    const sink = this.sink;
    this.flush();
    this.cancelAsks();
    const stopped = this.cancelling || response?.stopReason === "cancelled";
    for (const tool of this.tools.values()) {
      if (tool.status === "pending" || tool.status === "in_progress") {
        tool.status = error || stopped ? "failed" : "completed";
        this.write(tool);
      }
    }
    if (error) {
      sink?.turnEnded("error", `${this.name}: ${this.explained(error)}`);
    } else if (stopped) {
      sink?.turnEnded("interrupted");
    } else {
      const why = response ? stopText(response.stopReason) : null;
      if (why) {
        sink?.part({ kind: "system", code: `stop_${response?.stopReason}`, text: `${this.name} ${why}` });
      }
      sink?.turnEnded("stop");
    }
    const next = this.queue.shift();
    if (next && sink) {
      if (next.logged) {
        sink.turnStarted();
      } else {
        sink.delivered(next.text, next.source);
      }
      this.start(next.text);
    }
  }

  // --- updates ---

  private onUpdate(params: SessionNotification): void {
    if (!this.live || params.sessionId !== this.session) {
      return;
    }
    const update = params.update;
    if (update.sessionUpdate === "usage_update") {
      this.usage(update.used, num(update.size), update.cost?.amount);
      return;
    }
    if (!this.prompting) {
      return; // the log has no turn that it belongs to
    }
    switch (update.sessionUpdate) {
      case "agent_message_chunk":
        this.chunk("text", update.content, str(update.messageId));
        break;
      case "agent_thought_chunk":
        this.chunk("reasoning", update.content, str(update.messageId));
        break;
      case "tool_call":
      case "tool_call_update":
        this.tool(update);
        break;
      case "plan":
        this.flush();
        this.plan(
          update.entries.map((e) => ({ content: e.content, status: e.status, ...(e.priority ? { priority: e.priority } : {}) })),
        );
        break;
    }
  }

  private chunk(kind: "text" | "reasoning", content: ContentBlock, message: string): void {
    const text = blockText(content);
    if (!text) {
      return;
    }
    if (this.buffer && (this.buffer.kind !== kind || this.buffer.message !== message)) {
      this.flush();
    }
    this.buffer ??= { kind, text: "", message };
    this.buffer.text += text;
  }

  // the log gets whole parts: the chunks so far are one when something else follows them
  private flush(): void {
    const part = this.buffer;
    this.buffer = null;
    if (part?.text.trim() && this.sink) {
      this.sink.part({ kind: part.kind, id: `${this.sink.turn}:${part.kind}:${++this.partCount}`, text: part.text.trim() });
    }
  }

  private tool(update: ToolFields): Tool {
    this.flush();
    let tool = this.tools.get(update.toolCallId);
    if (!tool) {
      tool = {
        id: `${this.sink?.turn ?? 0}:${update.toolCallId}`,
        name: "other",
        title: "",
        status: "pending",
        input: {},
        output: "",
        path: "",
        diff: [],
        written: "",
      };
      this.tools.set(update.toolCallId, tool);
    }
    // a missing field means "as before"; the content comes whole
    tool.name = update.kind || tool.name;
    tool.title = update.title || tool.title;
    tool.status = update.status || tool.status;
    tool.input = update.rawInput ?? tool.input;
    tool.path = str(update.locations?.[0]?.path) || tool.path;
    if (update.content) {
      tool.diff = update.content.flatMap((c) => (c.type === "diff" ? [lineDiff(c.path, c.oldText ?? null, c.newText)] : []));
      tool.output = update.content.map(outputText).filter(Boolean).join("\n");
    }
    if (!tool.output && update.rawOutput != null) {
      tool.output = rawText(update.rawOutput);
    }
    this.write(tool);
    return tool;
  }

  private write(tool: Tool): void {
    const status = tool.status === "completed" ? "done" : tool.status === "failed" ? "error" : "running";
    const input = Object.keys(obj(tool.input)).length || !tool.path ? tool.input : { path: tool.path };
    const part = {
      kind: "tool" as const,
      id: tool.id,
      name: tool.name,
      title: tool.title || toolTitle(tool.name, input),
      input,
      status: status as "running" | "done" | "error",
      ...(tool.diff.length ? { diff: tool.diff } : {}),
    };
    // the output of a running tool grows with each update: only a change of something else is worth a line
    const written = JSON.stringify(part);
    if (status === "running" && written === tool.written) {
      return;
    }
    tool.written = written;
    this.sink?.part({ ...part, output: tool.output });
  }

  private plan(entries: PlanEntry[], text?: string): void {
    this.sink?.part({ kind: "plan", id: "plan", entries, ...(text ? { text } : {}) });
  }

  // the agent reports the context and the cost of the whole session, no tokens; one line per turn, replaced as it grows
  private usage(used: number, window: number, amount: number | undefined): void {
    if (amount !== undefined && amount !== this.cost) {
      if (amount < this.cost) {
        this.costBefore = 0; // the agent counts from zero again (it was restarted)
      }
      this.cost = amount;
      this.sink?.state({ cost: amount });
    }
    this.sink?.part({
      kind: "usage",
      id: `${this.sink.turn}:usage`,
      input: 0,
      output: 0,
      reasoning: 0,
      cache_read: 0,
      cache_write: 0,
      cost: Math.max(0, this.cost - this.costBefore),
      context: num(used),
      ...(window > 0 ? { window } : {}),
    });
  }

  // --- asks ---

  private async onPermission(params: RequestPermissionRequest, withdrawn: AbortSignal): Promise<RequestPermissionResponse> {
    const tool = this.prompting ? this.tool(params.toolCall) : null;
    const title = tool?.title || str(params.toolCall.title);
    const what = title || (tool ? toolTitle(tool.name, tool.input) : "a tool");
    const kind = tool && tool.name !== "other" ? `${tool.name}: ` : "";
    const cancelled: RequestPermissionResponse = { outcome: { outcome: "cancelled" } };
    const result = await this.ask(
      { kind: "permission", text: `${kind}${what}`, options: ["once", "always", "reject"] },
      (reply, text) => {
        if (text) {
          // the protocol has no words for an answer: they go to the agent as the next prompt; the holder has logged them
          const words = { text, source: "answer" as const, logged: true };
          this.queue.push(words);
          if (this.dialect.steers) {
            setTimeout(() => this.steer(words), 0); // after the rejection
          }
        }
        const optionId = optionFor(params.options, Array.isArray(reply) ? str(reply[0]) : reply);
        return optionId ? { outcome: { outcome: "selected", optionId } } : cancelled;
      },
      cancelled,
      withdrawn,
    );
    return result as RequestPermissionResponse;
  }

  // the words of an answer join the turn; when it has ended meanwhile, they were taken as the next prompt
  private steer(words: { text: string; source: Source; logged: boolean }): void {
    const at = this.queue.indexOf(words);
    if (at >= 0 && this.prompting && !this.cancelling && !this.closed) {
      this.queue.splice(at, 1);
      this.prompt(words.text, true);
    }
  }

  // several asks can come at once (parallel tools); the person gets them one after another
  private ask(ask: Omit<Ask, "id">, answer: Pending["answer"], cancelled: unknown, withdrawn?: AbortSignal): Promise<unknown> {
    if (!this.prompting || this.cancelling || this.closed || withdrawn?.aborted) {
      return Promise.resolve(cancelled);
    }
    this.flush();
    return new Promise((settle) => {
      const pending = { ask: { ...ask, id: `ask-${this.sink?.turn ?? 0}-${++this.askCount}` }, settle, answer, cancelled };
      this.asks.push(pending);
      withdrawn?.addEventListener("abort", () => this.withdraw(pending), { once: true });
      this.raise();
    });
  }

  private raise(): void {
    if (this.raised || !this.sink) {
      return;
    }
    const next = this.asks.shift();
    if (next) {
      this.raised = next;
      this.sink.asked(next.ask);
    }
  }

  // the agent does not wait for the answer any more
  private withdraw(pending: Pending): void {
    const at = this.asks.indexOf(pending);
    if (at >= 0) {
      this.asks.splice(at, 1);
      pending.settle(pending.cancelled);
    } else if (this.raised === pending) {
      this.raised = null;
      pending.settle(pending.cancelled);
      this.sink?.answered(pending.ask.id, "cancel");
      this.raise();
    }
  }

  private cancelAsks(): void {
    const raised = this.raised;
    this.raised = null;
    if (raised) {
      raised.settle(raised.cancelled);
      this.sink?.answered(raised.ask.id, "cancel");
    }
    for (const pending of this.asks.splice(0)) {
      pending.settle(pending.cancelled);
    }
  }

  // --- settings ---

  /** Puts the mode, the model and the effort of the launch into the open session; one that the agent lacks is an error. */
  private async setUp(sessionId: string, opened: Opened): Promise<void> {
    const { mode, model, effort, names } = this.dialect.settings?.(this.launch) ?? {};
    if (mode && opened.modes?.currentModeId !== mode) {
      const offered = opened.modes?.availableModes.map((m) => m.id);
      if (offered && !offered.includes(mode)) {
        throw new Error(`${this.name} has no mode "${mode}" (offered: ${offered.join(", ")})`);
      }
      await this.call("session/set_mode", this.timeouts.session, () =>
        this.connection.agent.request("session/set_mode", { sessionId, modeId: mode }),
      );
    }
    let options = opened.configOptions ?? [];
    // the model first: it decides which efforts there are
    for (const [id, wanted] of [
      ["model", model],
      ["thought_level", effort],
    ] as const) {
      if (!wanted) {
        continue;
      }
      const option = options.find((o) => o.id === id) ?? options.find((o) => o.category === id);
      const what = id === "model" ? "model" : "effort";
      if (option?.type !== "select") {
        throw new Error(`${this.name} offers no choice of the ${what}, but the session asks for "${wanted}"`);
      }
      const offered = choices(option);
      const wants = [wanted, ...(names?.[wanted] ?? [])].map((name) => name.toLowerCase());
      const same = (text: string) => wants.includes(text.toLowerCase());
      const choice = offered.find((o) => same(o.value)) ?? offered.find((o) => same(o.name));
      if (!choice) {
        throw new Error(`${this.name} does not offer the ${what} "${wanted}" (offered: ${offered.map((o) => o.value).join(", ")})`);
      }
      if (choice.value !== option.currentValue) {
        const set = await this.call("session/set_config_option", this.timeouts.session, () =>
          this.connection.agent.request("session/set_config_option", { sessionId, configId: option.id, value: choice.value }),
        );
        options = set.configOptions ?? options;
      }
    }
  }

  // --- calls ---

  private get name(): string {
    return this.dialect.name;
  }

  /** The error in words, with what the user can do about it. */
  private explained(error: unknown): string {
    const text = errorText(error);
    const advice = this.dialect.advice?.(text);
    return advice ? `${text}: ${advice}` : text;
  }

  private report(report: (sink: Sink) => void): void {
    if (this.sink) {
      report(this.sink);
    } else {
      this.early.push(report);
    }
  }

  private async call<T>(method: string, ms: number, run: () => Promise<T>): Promise<T> {
    let timer: ReturnType<typeof setTimeout> | undefined;
    const late = new Promise<never>((_, reject) => {
      timer = setTimeout(() => reject(new Error(`no answer in ${Math.round(ms / 1000)} s`)), ms);
    });
    try {
      return await Promise.race([run(), late]);
    } catch (e) {
      throw Object.assign(new Error(`${this.name}: ${method}: ${this.explained(e)}`), { code: codeOf(e) });
    } finally {
      clearTimeout(timer);
    }
  }

  /** Runs a call that needs a login: on "authentication required" it uses the stored login one time and tries again. */
  private async loggedIn<T>(methods: AuthMethod[], method: string, run: () => Promise<T>): Promise<T> {
    try {
      return await this.call(method, this.timeouts.session, run);
    } catch (e) {
      if (codeOf(e) !== AuthRequired) {
        throw e;
      }
    }
    // a terminal method needs a person at a terminal: never here
    const methodId = this.dialect.authMethod(methods.filter((m) => (m as Obj).type !== "terminal"));
    try {
      if (!methodId) {
        throw new Error("no stored login");
      }
      await this.call("authenticate", this.timeouts.authenticate, () => this.connection.agent.request("authenticate", { methodId }));
      return await this.call(method, this.timeouts.session, run);
    } catch (e) {
      throw new Error(`${this.name} is not logged in: ${this.dialect.loginHint} (${errorText(e)})`);
    }
  }
}

/** What the agent tells about a session that it opened. */
interface Opened {
  modes?: SessionModeState | null;
  configOptions?: SessionConfigOption[] | null;
}

type ToolFields = Omit<Extract<SessionUpdate, { sessionUpdate: "tool_call_update" }>, "sessionUpdate">;

/** The next macrotask: the SDK hands over notifications some microtasks after it read them. */
const tick = () => new Promise<void>((resolve) => setTimeout(resolve, 0));

/** The messages of the SDK over the lines of the agent; a line that is not JSON (a banner) is skipped. */
function streamOf(wire: Wire, exited: Server["exited"]): Stream {
  let open = true;
  const readable = new ReadableStream<AnyMessage>({
    start(controller) {
      wire.onLine((line) => {
        if (!open || !line.trim()) {
          return;
        }
        let message: unknown;
        try {
          message = JSON.parse(line);
        } catch {
          message = null;
        }
        if (message && typeof message === "object") {
          controller.enqueue(message as AnyMessage);
        } else {
          process.stderr.write(`acp: not a message: ${line.slice(0, 200)}\n`);
        }
      });
      void exited.then(({ code, tail }) => {
        if (open) {
          open = false;
          controller.error(new Error(`the agent exited (code ${code})${tail ? `: ${tail.slice(-500)}` : ""}`));
        }
      });
    },
    cancel() {
      open = false;
    },
  });
  const writable = new WritableStream<AnyMessage>({
    write(message) {
      wire.write(`${JSON.stringify(message)}\n`);
    },
  });
  return { readable, writable } as Stream;
}

/** The values of a select option, out of their groups. */
function choices(option: Extract<SessionConfigOption, { type: "select" }>): SessionConfigSelectOption[] {
  return option.options.flatMap((o) => ("options" in o ? o.options : [o]));
}

function codeOf(e: unknown): number | null {
  const code = (e as { code?: unknown } | null)?.code;
  return typeof code === "number" ? code : null;
}

/** The message of a JSON-RPC error with its details: agents often put the real reason into `data`. */
function errorText(e: unknown): string {
  const message = e instanceof Error ? e.message : str(obj(e).message) || String(e);
  const data = (e as { data?: unknown } | null)?.data;
  const details = typeof data === "string" ? data : str(obj(data).details) || str(obj(data).message);
  return details && !message.includes(details) ? `${message}: ${details}` : message;
}

function stopText(reason: string): string | null {
  switch (reason) {
    case "refusal":
      return "refused to continue";
    case "max_tokens":
      return "stopped: the answer reached the token limit";
    case "max_turn_requests":
      return "stopped: the turn reached the limit of model requests";
    default:
      return null;
  }
}

function blockText(block: ContentBlock): string {
  switch (block.type) {
    case "text":
      return block.text;
    case "resource_link":
      return block.uri;
    case "resource":
      return str(obj(block.resource).text);
    default:
      return "";
  }
}

function outputText(content: ToolCallContent): string {
  return content.type === "content" ? blockText(content.content) : "";
}

function rawText(raw: unknown): string {
  if (typeof raw === "string") {
    return raw;
  }
  const r = obj(raw);
  for (const key of ["output", "stdout", "content", "text", "error"]) {
    if (typeof r[key] === "string" && r[key]) {
      return r[key];
    }
  }
  return JSON.stringify(raw);
}

/** The option of a permission request for the answer; undefined when the agent offers nothing that fits. */
function optionFor(options: PermissionOption[], reply: string): string | undefined {
  const kinds =
    reply === "once" ? ["allow_once", "allow_always"] : reply === "always" ? ["allow_always", "allow_once"] : ["reject_once", "reject_always"];
  for (const kind of kinds) {
    const option = options.find((o) => o.kind === kind);
    if (option) {
      return option.optionId;
    }
  }
  return undefined;
}
