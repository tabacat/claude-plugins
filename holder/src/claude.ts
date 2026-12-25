import { spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { readFileSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";
import {
  type CanUseTool,
  getSessionMessages,
  type HookInput,
  type HookJSONOutput,
  type Options,
  type PermissionResult,
  type Query,
  query,
  type SDKControlGetContextUsageResponse,
  type SDKMessage,
  type SDKResultMessage,
  type SDKUserMessage,
  type SpawnedProcess,
  type SpawnOptions,
} from "@anthropic-ai/claude-agent-sdk";
import { list, obj, str } from "./acp";
import { type Adapter, type Ask, CompactionStopped, num, type Rewound, type Server, type Sink, type Source, sleep, toolTitle, type UsageLimit, Withdrawn } from "./adapter";
import { lineDiff } from "./diff";
import { type ContextEvent, type Diff, explained, type Question } from "./events";
import { perQuestion } from "./opencode2";
import type { Launch } from "./record";
import { killTree } from "./server";

type Obj = Record<string, unknown>;

const Name = "Claude Code";
/** The CLI refuses a smaller `--autocompact`. */
const MinAutocompact = 100_000;

/**
 * The SDK options that the service decides; the adapter adds the process, the environment, the asks and the conversation.
 * `settingSources`: the settings files that the CLI loads, all three when it is absent. Without `user` only the
 * connection settings of the user are carried over (`withConnection`).
 */
export type ClaudeOptions = Pick<
  Options,
  | "agent"
  | "systemPrompt"
  | "settings"
  | "permissionMode"
  | "additionalDirectories"
  | "model"
  | "effort"
  | "allowedTools"
  | "settingSources"
  | "strictMcpConfig"
> & {
  /** `--autocompact`: the size of the context at which the CLI compacts by itself. */
  autocompact?: number;
};

/** The part of the SDK that the adapter uses; tests put a fake in. */
export type QueryFactory = (params: { prompt: AsyncIterable<SDKUserMessage>; options: Options }) => Pick<
  Query,
  "interrupt" | "initializationResult" | "getContextUsage" | "stopTask" | "close"
> &
  AsyncIterable<SDKMessage>;

/** The ids of the messages that the CLI would resume, in order; tests put a fake in. */
export type History = (launch: Launch, id: string) => Promise<string[]>;

const readHistory: History = async (launch, id) => {
  // the SDK looks in the config folder of this process, the CLI in that of the launch
  const own = process.env.CLAUDE_CONFIG_DIR;
  const folder = claudeEnv(process.env, launch.env).CLAUDE_CONFIG_DIR;
  const use = (value: string | undefined) => {
    if (value === undefined) {
      delete process.env.CLAUDE_CONFIG_DIR;
    } else {
      process.env.CLAUDE_CONFIG_DIR = value;
    }
  };
  use(folder);
  try {
    return (await getSessionMessages(id, { dir: launch.cwd })).map((m) => m.uuid);
  } finally {
    use(own);
  }
};

interface Timing {
  /** The start of the CLI with its plugins and MCP servers. */
  open: number;
  /** How long to wait for the turn that the CLI starts itself when the last background task ended. */
  followUp: number;
  /** How long the CLI may take to end by itself. */
  exit: number;
  /** How long the CLI may take to read a message from its input. */
  taken: number;
}

const DefaultTiming: Timing = { open: 120_000, followUp: 10_000, exit: 3000, taken: 50 };

/** The variables of the holder with those of the launch; an empty value in the launch removes the variable. */
export function claudeEnv(base: Record<string, string | undefined>, own: Record<string, string> | undefined): Record<string, string | undefined> {
  const env = { ...base };
  for (const [name, value] of Object.entries(own ?? {})) {
    // Windows does not tell `Path` from `PATH`: the variable of the launch replaces the other spelling
    for (const known of Object.keys(env)) {
      if (known === name || (process.platform === "win32" && known.toLowerCase() === name.toLowerCase())) {
        delete env[known];
      }
    }
    if (value !== "") {
      env[name] = value;
    }
  }
  return env;
}

/** The settings of the user that a CLI without the user's settings file still needs: the login, the provider, the model. */
const ConnectionKeys = [
  "env",
  "apiKeyHelper",
  "customHeadersHelper",
  "awsAuthRefresh",
  "awsCredentialExport",
  "gcpAuthRefresh",
  "forceLoginMethod",
  "forceLoginGatewayUrl",
  "model",
  "effortLevel",
];

/**
 * The settings of the launch with the connection settings of the user's `settings.json` (in `CLAUDE_CONFIG_DIR` of
 * `env`, the environment of the CLI). What the launch gives wins, also a variable of its environment over the same one in
 * the `env` of the file. The values can be secrets: they go to the CLI only, never into the record or a log. A file
 * that is missing or broken adds nothing.
 */
function withConnection(launch: Launch, env: Record<string, string | undefined>): Options["settings"] {
  const own = launch.claude?.settings;
  if (typeof own === "string") {
    return own;
  }
  let user: Obj;
  try {
    const text = readFileSync(join(env.CLAUDE_CONFIG_DIR || join(homedir(), ".claude"), "settings.json"), "utf8");
    user = obj(JSON.parse(text.replace(/^\uFEFF/, "")));
  } catch {
    return own;
  }
  const settings: Obj = {};
  for (const key of ConnectionKeys) {
    if (user[key] !== undefined) {
      settings[key] = user[key];
    }
  }
  Object.assign(settings, own);
  if (user.env !== undefined) {
    const known = (name: string) => (process.platform === "win32" ? name.toLowerCase() : name);
    const given = new Set(Object.keys(launch.env ?? {}).map(known));
    const rest = Object.entries(obj(user.env)).filter(([name]) => !given.has(known(name)));
    settings.env = { ...Object.fromEntries(rest), ...own?.env };
  }
  return settings as Options["settings"];
}

/** The handle of a CLI that the SDK starts later: `spawn` goes to the SDK and starts `serve_argv` with the SDK's arguments. */
export function claudeServer(launch: Launch): Server {
  if (!launch.serve_argv.length) {
    throw new Error("launch.serve_argv is empty");
  }
  let pid = 0;
  let tail = "";
  let exit: (end: { code: number | null; tail: string }) => void = () => {};
  const exited = new Promise<{ code: number | null; tail: string }>((resolve) => {
    exit = resolve;
  });
  const kill = () => {
    if (pid) {
      killTree(pid);
    }
  };
  return {
    url: "",
    password: null,
    get pid() {
      return pid;
    },
    exited,
    kill,
    spawn: (options) => {
      const [command, ...first] = launch.serve_argv;
      const child = spawn(command, [...first, ...cliArgs(options, launch.serve_argv)], {
        cwd: options.cwd,
        env: options.env as NodeJS.ProcessEnv,
        stdio: ["pipe", "pipe", "pipe"],
        windowsHide: true,
      });
      pid = child.pid ?? 0;
      child.stderr.on("data", (chunk: Buffer) => {
        tail = (tail + chunk.toString("utf8")).slice(-8000);
      });
      child.on("exit", (code) => {
        // the last words can come just after the exit
        setTimeout(() => exit({ code, tail: tail.trim().split("\n").slice(-20).join("\n") }), 100);
      });
      child.on("error", (e) => exit({ code: -1, tail: `${tail}\n${String(e)}`.trim() }));
      options.signal.addEventListener("abort", kill, { once: true });
      return child;
    },
  };
}

/** The arguments for the CLI: the SDK puts a runtime and the path of the executable before them. */
function cliArgs(options: SpawnOptions, serveArgv: string[]): string[] {
  const executable = serveArgv[serveArgv.length - 1];
  const at = options.args.indexOf(executable);
  return options.command === executable || at < 0 ? options.args : options.args.slice(at + 1);
}

/** The messages for the CLI; the SDK reads them as long as the session is open. */
class Input implements AsyncIterable<SDKUserMessage> {
  private readonly waiting: SDKUserMessage[] = [];
  private wake: () => void = () => {};
  private ended = false;

  /** `uuid`: the id that the message gets in the conversation. */
  push(text: string, uuid?: SDKUserMessage["uuid"]): void {
    this.waiting.push({ type: "user", message: { role: "user", content: text }, parent_tool_use_id: null, ...(uuid ? { uuid } : {}) });
    this.wake();
  }

  end(): void {
    this.ended = true;
    this.wake();
  }

  async *[Symbol.asyncIterator](): AsyncGenerator<SDKUserMessage> {
    for (;;) {
      const next = this.waiting.shift();
      if (next) {
        yield next;
      } else if (this.ended) {
        return;
      } else {
        await new Promise<void>((resolve) => {
          this.wake = resolve;
        });
      }
    }
  }
}

interface Totals {
  input: number;
  output: number;
  reasoning: number;
  cache_read: number;
  cache_write: number;
  cost: number;
}

const Zero: Totals = { input: 0, output: 0, reasoning: 0, cache_read: 0, cache_write: 0, cost: 0 };

interface Tool {
  name: string;
  title: string;
  input: unknown;
}

interface Pending {
  ask: Ask;
  settle(result: PermissionResult): void;
  answer(reply: string | string[], text?: string): PermissionResult;
}

interface Compacting {
  resolve(result: { after?: number }): void;
  reject(error: Error): void;
  /** The CLI told that the context is compacted, and its new size. */
  done: { after?: number } | null;
  error: string;
  stopped: boolean;
}

/**
 * Claude Code over the official Agent SDK: one CLI process with streaming input. A turn of the session is everything up
 * to a `result` with no message in the queue and no live background task; when such a task ends, the CLI goes on by
 * itself and the turn ends with that `result`.
 */
export class Claude implements Adapter {
  readonly midTurn = "reported";
  private readonly input = new Input();
  private cli: ReturnType<QueryFactory> | null = null;
  private sink: Sink | null = null;
  private readonly early: SDKMessage[] = [];
  private startError = "";
  private closed = false;
  private gone = false;

  private inTurn = false;
  private interrupting = false;
  /** The CLI has ended its own turn, but its background tasks go on. */
  private waiting = false;
  private followUp: ReturnType<typeof setTimeout> | null = null;
  private readonly tasks = new Set<string>();
  /** A background task ended and the main loop has not spoken since. */
  private taskEnded = false;
  private wroteText = false;
  /** The kind of the API error that the CLI told in this turn. */
  private errorKind = "";
  /** When the used-up limit is reset, in Unix seconds, as the CLI told it with the refusal; 0: it did not. */
  private resetsAt = 0;

  private readonly tools = new Map<string, Tool>();
  private readonly asks: Pending[] = [];
  private raised: Pending | null = null;
  private askCount = 0;
  private compacting: Compacting | null = null;

  private started: boolean;
  /** The id of the message that began the turn; null when the CLI began it. */
  private ref: string | null = null;
  /** The last message of the conversation to go on from; null: all of it. */
  private resumeAt: string | null = null;
  /** The totals of the conversation at the last `result`. */
  private base: Totals;
  /** What the usage lines since that `result` hold already. */
  private written: Totals = { ...Zero };
  private readonly counted = new Set<string>();
  private context = 0;
  private window: number;
  private model = "";
  private limits: Obj;

  constructor(
    readonly launch: Launch,
    readonly server: Server,
    state: Record<string, unknown> = {},
    readonly start: QueryFactory = query,
    readonly timing: Timing = DefaultTiming,
    readonly history: History = readHistory,
  ) {
    if (!server.spawn) {
      throw new Error("the claude adapter needs a CLI that the SDK starts");
    }
    this.started = state.started === true;
    this.base = totalsOf(state.totals);
    this.window = num(state.window);
    this.limits = obj(state.rate_limits);
    void server.exited.then(() => {
      this.gone = true;
    });
  }

  async open(threadId: string | null): Promise<string> {
    const id = threadId ?? randomUUID();
    if (!threadId) {
      this.started = false; // a new conversation counts from zero
      this.base = { ...Zero };
    }
    const cli = this.start({ prompt: this.input, options: this.options(id) });
    this.cli = cli;
    void this.read(cli);
    let timer: ReturnType<typeof setTimeout> | undefined;
    const failed = new Promise<never>((_, reject) => {
      timer = setTimeout(() => reject(new Error(`${Name} did not start in ${this.timing.open / 1000} s`)), this.timing.open);
      void this.server.exited.then(({ code, tail }) => reject(new Error(this.exitText(code, tail))));
    });
    const init = cli.initializationResult().catch(async (e) => {
      await sleep(this.timing.exit); // the exit of the process tells more
      throw new Error(`${Name}: ${this.startError || errorText(e)}`);
    });
    try {
      const { agents } = await Promise.race([init, failed]);
      this.checkAgent((agents ?? []).map((a) => a.name));
    } finally {
      clearTimeout(timer);
    }
    return id;
  }

  turnRef(): string | null {
    return this.ref;
  }

  /** The CLI resumes the conversation at the entry before the message; the id of the conversation stays. */
  async rewind(threadId: string, ref: string): Promise<Rewound> {
    if (!this.started) {
      return this.openNew(); // the CLI does not know the conversation yet
    }
    let ids: string[];
    try {
      ids = await this.history(this.launch, threadId);
    } catch (e) {
      return { thread: await this.open(threadId), rewound: false, error: errorText(e) };
    }
    if (!ids.length) {
      return { thread: await this.open(threadId), rewound: false, error: `the conversation ${threadId} is not found on the disk` };
    }
    const at = ids.indexOf(ref);
    if (at === 0) {
      return this.openNew();
    }
    this.resumeAt = at > 0 ? ids[at - 1] : null;
    return { thread: await this.open(threadId), rewound: true };
  }

  private async openNew(): Promise<Rewound> {
    const thread = await this.open(null);
    return { thread, rewound: true, state: { started: this.started, totals: this.base } };
  }

  watch(sink: Sink): void {
    this.sink = sink;
    if (!this.started && this.base.cost === 0) {
      sink.state({ started: false, totals: this.base });
    }
    for (const message of this.early.splice(0)) {
      this.onMessage(message);
    }
  }

  async send(text: string, _busy: boolean, _source: Source): Promise<"sent" | "queued"> {
    if (this.closed || this.gone) {
      throw new Error(`${Name} is not running`);
    }
    const first = !this.inTurn;
    this.begin();
    const uuid = randomUUID();
    if (first) {
      this.ref = uuid;
    }
    if (this.waiting) {
      this.resumed(); // the message starts the next turn of the CLI
    }
    this.input.push(text, uuid);
    return "sent";
  }

  waits(): boolean {
    return this.waiting;
  }

  async interrupt(): Promise<void> {
    if (this.compacting) {
      this.compacting.stopped = true;
      await this.cli?.interrupt();
      return;
    }
    if (!this.inTurn) {
      return;
    }
    this.interrupting = true;
    this.cancelAsks();
    if (!this.waiting) {
      await this.cli?.interrupt();
      return;
    }
    // the CLI has no turn to stop, only the tasks that this turn waits for
    const tasks = [...this.tasks];
    this.finish("interrupted");
    await Promise.all(tasks.map((id) => this.cli?.stopTask(id)));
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

  compact(): Promise<{ after?: number }> {
    if (this.closed || this.gone) {
      return Promise.reject(new Error(`${Name} is not running`));
    }
    return new Promise<{ after?: number }>((resolve, reject) => {
      this.compacting = { resolve, reject, done: null, error: "", stopped: false };
      this.input.push("/compact");
    }).finally(() => {
      this.compacting = null;
    });
  }

  async contextUsage(): Promise<ContextEvent | null> {
    if (!this.cli || this.closed || this.gone) {
      return null;
    }
    return contextOf(await this.cli.getContextUsage());
  }

  async close(): Promise<void> {
    this.closed = true;
    this.clearFollowUp();
    this.cancelAsks();
    this.compacting?.reject(new Error(CompactionStopped));
    this.input.end();
    this.cli?.close();
    if (this.server.pid && !this.gone) {
      await Promise.race([this.server.exited, sleep(this.timing.exit)]); // it writes the end of the conversation to its disk
    }
  }

  // --- the process ---

  private options(id: string): Options {
    const { autocompact, systemPrompt, settingSources, ...own } = this.launch.claude ?? {};
    const env = claudeEnv(process.env, this.launch.env);
    return {
      ...own,
      ...(settingSources && !settingSources.includes("user") ? { settings: withConnection(this.launch, env) } : {}),
      systemPrompt: systemPrompt ?? { type: "preset", preset: "claude_code" },
      ...(own.permissionMode === "bypassPermissions" ? { allowDangerouslySkipPermissions: true } : {}),
      ...(autocompact ? { extraArgs: { autocompact: String(Math.max(autocompact, MinAutocompact)) } } : {}),
      cwd: this.launch.cwd,
      env,
      // the user settings load the installed plugins, among them aiflow with its agents
      settingSources: settingSources ?? ["user", "project", "local"],
      settingsDelivery: "initialize",
      pathToClaudeCodeExecutable: this.launch.serve_argv[this.launch.serve_argv.length - 1],
      executable: "node",
      spawnClaudeCodeProcess: (options): SpawnedProcess => (this.server.spawn as NonNullable<Server["spawn"]>)(options),
      hooks: { PostToolBatch: [{ hooks: [(input) => this.onStep(input)] }] },
      canUseTool: (name, input, details) => this.onTool(name, input, details),
      ...(this.started ? { resume: id, ...(this.resumeAt ? { resumeSessionAt: this.resumeAt } : {}) } : { sessionId: id }),
    };
  }

  /** The CLI makes its next request when this hook returns: a message that it has by then goes into that request. */
  private async onStep(input: HookInput): Promise<HookJSONOutput> {
    if (!input.agent_id && (await this.sink?.free())) {
      await sleep(this.timing.taken);
    }
    return {};
  }

  private async read(cli: AsyncIterable<SDKMessage>): Promise<void> {
    let error = `${Name} closed its output`;
    try {
      for await (const message of cli) {
        if (this.sink) {
          this.onMessage(message);
        } else {
          if (message.type === "result" && failureOf(message)) {
            this.startError = failureOf(message) ?? "";
          }
          this.early.push(message);
        }
      }
    } catch (e) {
      error = `${Name}: ${errorText(e)}`;
    }
    if (this.closed) {
      return;
    }
    // the holder reports the exit itself, with the end of the stderr; a CLI that stays without its output is of no use
    await Promise.race([this.server.exited, sleep(this.timing.exit)]);
    if (!this.gone && !this.closed) {
      this.finish("error", error);
      this.server.kill();
    }
  }

  private exitText(code: number | null, tail: string): string {
    const words = this.startError || tail.slice(-500);
    return `${Name} exited (code ${code})${words ? `: ${words}` : ""}`;
  }

  private checkAgent(known: string[]): void {
    const agent = this.launch.claude?.agent;
    if (agent && !known.includes(agent)) {
      throw new Error(`${Name} has no agent "${agent}": is its plugin installed and enabled? (known: ${known.join(", ") || "none"})`);
    }
  }

  // --- messages ---

  private onMessage(message: SDKMessage): void {
    if (message.type === "rate_limit_event") {
      this.onLimits(obj(message.rate_limit_info));
      return;
    }
    if (message.type === "system" && message.subtype === "init") {
      this.onInit(message.model, message.agents);
      return;
    }
    if (this.compacting) {
      this.onCompacting(this.compacting, message);
      return;
    }
    switch (message.type) {
      case "assistant":
        // the steps of a subagent are not in the log: its call is one tool
        if (!message.parent_tool_use_id) {
          this.onAssistant(message);
        }
        break;
      case "user":
        if (!message.parent_tool_use_id) {
          this.onResults(list(obj(message.message).content), message.tool_use_result);
        }
        break;
      case "result":
        this.onResult(message);
        break;
      case "system":
        if (message.subtype === "background_tasks_changed") {
          this.onTasks(message.tasks.map((t) => t.task_id));
        } else if (message.subtype === "compact_boundary") {
          this.context = message.compact_metadata.post_tokens ?? this.context;
          this.sink?.part({ kind: "system", id: message.uuid, code: "context_compaction", text: `${Name} compacted the context` });
        } else if (message.subtype === "api_retry") {
          this.sink?.reconnecting(`${message.error} (HTTP ${message.error_status ?? "-"}), attempt ${message.attempt} of ${message.max_retries}`);
        }
        break;
    }
  }

  private onInit(model: string, agents: string[] | undefined): void {
    this.model = model;
    if (!this.started) {
      this.started = true;
      this.sink?.state({ started: true });
    }
    if (this.waiting) {
      this.resumed();
    }
    try {
      this.checkAgent(agents ?? [this.launch.claude?.agent ?? ""]);
    } catch (e) {
      this.begin();
      this.finish("error", errorText(e));
      this.server.kill();
    }
  }

  private onAssistant(message: Extract<SDKMessage, { type: "assistant" }>): void {
    if (message.error && message.message.model === "<synthetic>") {
      this.errorKind = message.error;
      return; // the words of an API error: the `result` repeats them
    }
    this.begin();
    this.taskEnded = false;
    const sink = this.sink;
    message.message.content.forEach((block, i) => {
      const id = `${message.uuid}:${i}`;
      if (block.type === "text" && block.text.trim()) {
        this.wroteText = true;
        sink?.part({ kind: "text", id, text: block.text.trim() });
      } else if (block.type === "thinking" && block.thinking.trim()) {
        sink?.part({ kind: "reasoning", id, text: block.thinking.trim() });
      } else if (block.type === "tool_use") {
        const tool = { name: block.name, title: toolTitle(block.name, block.input), input: block.input };
        this.tools.set(block.id, tool);
        sink?.part({ kind: "tool", id: block.id, ...tool, status: "running", output: "" });
      }
    });
    this.onUsage(message.message.id, obj(message.message.usage));
  }

  private onResults(blocks: unknown[], details: unknown): void {
    for (const block of blocks.map(obj)) {
      const id = str(block.tool_use_id);
      const tool = block.type === "tool_result" ? this.tools.get(id) : undefined;
      if (!tool) {
        continue;
      }
      this.tools.delete(id);
      const failed = block.is_error === true;
      const diff = failed ? null : diffOf(obj(details));
      this.sink?.part({
        kind: "tool",
        id,
        ...tool,
        status: failed ? "error" : "done",
        output: outputOf(block.content),
        ...(diff ? { diff: [diff] } : {}),
      });
    }
  }

  private onTasks(ids: string[]): void {
    const ended = [...this.tasks].some((id) => !ids.includes(id));
    this.tasks.clear();
    for (const id of ids) {
      this.tasks.add(id);
    }
    this.taskEnded ||= ended;
    if (this.waiting) {
      this.awaitFollowUp();
    }
  }

  private onResult(result: SDKResultMessage): void {
    this.onTotals(result);
    if (!this.inTurn) {
      return;
    }
    const error = failureOf(result);
    if (this.interrupting) {
      this.finish("interrupted");
      return;
    }
    if (num(result.queued_turn_count) > 0) {
      if (error) {
        this.sink?.part({ kind: "system", id: result.uuid, code: "turn_error", text: error });
      }
      return; // the next message of the queue goes on with this turn
    }
    if (error) {
      this.finish("error", error, this.usageLimit());
      return;
    }
    if (!this.wroteText && result.subtype === "success" && result.result.trim()) {
      this.sink?.part({ kind: "text", id: result.uuid, text: result.result.trim() }); // the answer of a slash command
    }
    if (this.tasks.size || this.taskEnded) {
      this.waiting = true;
      this.awaitFollowUp();
      void this.sink?.free();
      return;
    }
    this.finish("stop");
  }

  // --- the turn ---

  private begin(): void {
    if (this.inTurn) {
      return;
    }
    this.inTurn = true;
    this.ref = null;
    this.interrupting = false;
    this.taskEnded = false;
    this.wroteText = false;
    this.errorKind = "";
    this.sink?.turnStarted();
  }

  /** Whether the error of the turn is the usage limit; undefined: the CLI did not name the cause. */
  private usageLimit(): UsageLimit | null | undefined {
    if (!this.errorKind || this.errorKind === "unknown") {
      return undefined;
    }
    if (this.errorKind !== "rate_limit") {
      return null;
    }
    const usedUp = Object.values(this.limits).map(obj).filter((w) => num(w.percent) >= 100);
    const at = this.resetsAt || Math.max(0, ...usedUp.map((w) => num(w.resets_at)));
    return at ? { resets_at: at } : {};
  }

  private finish(reason: "stop" | "interrupted" | "error", error?: string, limit?: UsageLimit | null): void {
    if (!this.inTurn) {
      return;
    }
    this.inTurn = false;
    this.interrupting = false;
    this.taskEnded = false;
    this.resumed();
    this.cancelAsks();
    for (const [id, tool] of this.tools) {
      this.sink?.part({ kind: "tool", id, ...tool, status: reason === "stop" ? "done" : "error", output: "" });
    }
    this.tools.clear();
    this.sink?.turnEnded(reason, error, undefined, limit);
  }

  /** The CLI works again, or there is nothing more to wait for. */
  private resumed(): void {
    this.waiting = false;
    this.clearFollowUp();
  }

  // the empty list of tasks comes before the turn that tells about their end
  private awaitFollowUp(): void {
    this.clearFollowUp();
    if (!this.tasks.size) {
      this.followUp = setTimeout(() => this.finish("stop"), this.timing.followUp);
    }
  }

  private clearFollowUp(): void {
    if (this.followUp) {
      clearTimeout(this.followUp);
      this.followUp = null;
    }
  }

  // --- the compaction that the holder asked for: none of its messages is a turn ---

  private onCompacting(state: Compacting, message: SDKMessage): void {
    if (message.type === "system" && message.subtype === "status" && message.compact_result === "failed") {
      state.error = message.compact_error || "the compaction failed";
    } else if (message.type === "system" && message.subtype === "compact_boundary") {
      const after = message.compact_metadata.post_tokens;
      state.done = after ? { after } : {};
      this.context = after ?? this.context;
      // the end of the command follows at once; without it the compaction is done too
      setTimeout(() => state.resolve(state.done ?? {}), this.timing.followUp);
    } else if (message.type === "system" && message.subtype === "background_tasks_changed") {
      this.onTasks(message.tasks.map((t) => t.task_id));
    } else if (message.type === "result") {
      // its tokens stay for the next usage line
      if (state.done) {
        state.resolve(state.done);
      } else if (state.stopped) {
        state.reject(new Error(CompactionStopped));
      } else {
        const said = message.subtype === "success" ? message.result.trim() : "";
        state.reject(new Error(state.error || failureOf(message) || said || `${Name} did not compact the context`));
      }
    }
  }

  // --- usage and limits ---

  // one message of the API comes as several lines with the same usage
  private onUsage(id: string, usage: Obj): void {
    if (this.counted.has(id)) {
      return;
    }
    this.counted.add(id);
    const read = num(usage.cache_read_input_tokens);
    const tokens: Totals = {
      ...Zero,
      input: num(usage.input_tokens) + read,
      output: num(usage.output_tokens),
      cache_read: read,
      cache_write: num(usage.cache_creation_input_tokens),
    };
    this.context = tokens.input + tokens.cache_write;
    this.written = combine(this.written, tokens, (a, b) => a + b);
    this.writeUsage(id, tokens);
  }

  /** The rest of the turn: the subagents, the helper calls, the output that the messages told only in part, the cost. */
  private onTotals(result: SDKResultMessage): void {
    const models = Object.entries(result.modelUsage ?? {});
    let now = { ...Zero, cost: num(result.total_cost_usd) };
    for (const [, m] of models) {
      const thinking = num(m.thinkingTokens);
      now = {
        input: now.input + num(m.inputTokens) + num(m.cacheReadInputTokens),
        output: now.output + num(m.outputTokens) - thinking,
        reasoning: now.reasoning + thinking,
        cache_read: now.cache_read + num(m.cacheReadInputTokens),
        cache_write: now.cache_write + num(m.cacheCreationInputTokens),
        cost: now.cost,
      };
    }
    if (!models.length && !now.cost) {
      return; // a failed start tells no totals
    }
    const main = models.find(([name]) => name === this.model) ?? models.find(([name]) => this.model.startsWith(name)) ?? models[0];
    this.window = num(main?.[1].contextWindow) || this.window;
    if (now.cost < this.base.cost || now.input < this.base.input) {
      this.base = { ...Zero }; // the CLI counts from zero again
    }
    const written = this.written;
    const delta = combine(now, this.base, (a, b) => a - b);
    const rest = combine(delta, written, (a, b) => Math.max(0, a - b));
    this.base = now;
    this.written = { ...Zero };
    this.counted.clear();
    this.sink?.state({ totals: now, window: this.window });
    if (this.inTurn && Object.values(rest).some((v) => v > 0)) {
      this.writeUsage(result.uuid, rest);
    }
  }

  private writeUsage(id: string, tokens: Totals): void {
    this.sink?.part({ kind: "usage", id, ...tokens, context: this.context, ...(this.window ? { window: this.window } : {}) });
  }

  // the CLI sends the windows as a fraction; the typings of the SDK do not have them yet
  private onLimits(info: Obj): void {
    if (info.status) {
      this.resetsAt = info.status === "rejected" ? num(info.resetsAt) : 0;
    }
    const windows: Obj = {};
    for (const [name, value] of Object.entries(obj(info.unifiedWindows))) {
      const window = obj(value);
      if (typeof window.utilization === "number") {
        windows[name] = { percent: Math.round(window.utilization * 1000) / 10, resets_at: num(window.resetsAt) };
      }
    }
    if (Object.keys(windows).length) {
      this.limits = { ...this.limits, ...windows };
      this.sink?.state({ rate_limits: this.limits, rate_limits_at: new Date().toISOString() });
    }
  }

  // --- asks ---

  private onTool(name: string, input: Obj, details: Parameters<CanUseTool>[2]): Promise<PermissionResult> {
    if (name === "AskUserQuestion") {
      const questions = questionsOf(input);
      const ask = {
        kind: "question" as const,
        text: questions.map((q) => q.text).join("\n"),
        options: questions.length === 1 ? questions[0].options : [],
        questions,
      };
      return this.ask(ask, details.signal, (reply, text) => {
        if (text === Withdrawn) {
          return { behavior: "deny", message: Withdrawn };
        }
        if (!text && (reply === "reject" || !reply.length)) {
          return { behavior: "deny", message: "The user declined to answer." };
        }
        const given = perQuestion(questions, reply, text);
        const answers = Object.fromEntries(questions.flatMap((q, i) => (given[i]?.length ? [[q.key, given[i].join(", ")]] : [])));
        return { behavior: "allow", updatedInput: { ...input, answers } };
      });
    }
    const plan = name === "ExitPlanMode" ? str(input.plan).trim() : "";
    if (plan) {
      this.begin();
      this.sink?.part({ kind: "plan", id: "plan", entries: [], text: plan });
    }
    const lasting = details.suppressAlwaysAllowRule ? [] : (details.suggestions ?? []);
    const ask = {
      kind: "permission" as const,
      text: plan || details.title || `${name}: ${toolTitle(name, input)}`,
      options: lasting.length ? ["once", "always", "reject"] : ["once", "reject"],
    };
    return this.ask(ask, details.signal, (reply, text) => {
      const choice = Array.isArray(reply) ? str(reply[0]) : reply;
      if (choice !== "once" && choice !== "always") {
        return { behavior: "deny", message: text || "The user declined this call." };
      }
      return { behavior: "allow", updatedInput: input, ...(choice === "always" && lasting.length ? { updatedPermissions: lasting } : {}) };
    });
  }

  // parallel tools ask at once; the person gets the asks one after another
  private ask(ask: Omit<Ask, "id">, withdrawn: AbortSignal, answer: Pending["answer"]): Promise<PermissionResult> {
    if (this.closed || this.interrupting || withdrawn.aborted) {
      return Promise.resolve(cancelled());
    }
    this.begin();
    return new Promise((settle) => {
      const pending = { ask: { ...ask, id: `ask-${this.sink?.turn ?? 0}-${++this.askCount}` }, settle, answer };
      this.asks.push(pending);
      withdrawn.addEventListener("abort", () => this.withdraw(pending), { once: true });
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

  // the CLI does not wait for the answer any more
  private withdraw(pending: Pending): void {
    const at = this.asks.indexOf(pending);
    if (at >= 0) {
      this.asks.splice(at, 1);
      pending.settle(cancelled());
    } else if (this.raised === pending) {
      this.raised = null;
      pending.settle(cancelled());
      this.sink?.answered(pending.ask.id, "cancel");
      this.raise();
    }
  }

  private cancelAsks(): void {
    const raised = this.raised;
    this.raised = null;
    if (raised) {
      raised.settle(cancelled());
      this.sink?.answered(raised.ask.id, "cancel");
    }
    for (const pending of this.asks.splice(0)) {
      pending.settle(cancelled());
    }
  }
}

const cancelled = (): PermissionResult => ({ behavior: "deny", message: "The user stopped the turn." });

function errorText(e: unknown): string {
  return e instanceof Error ? e.message : String(e);
}

/** The error of a turn in the words of the CLI; null when it went well. */
function failureOf(result: SDKResultMessage): string | null {
  if (result.subtype === "success") {
    return result.is_error ? result.result.trim() || "the turn failed" : null;
  }
  return result.errors.join("\n").trim() || result.subtype;
}

function totalsOf(value: unknown): Totals {
  const v = obj(value);
  return combine({ ...Zero }, v as unknown as Totals, (_, b) => num(b));
}

function combine(a: Totals, b: Totals, by: (a: number, b: number) => number): Totals {
  return {
    input: by(a.input, b.input),
    output: by(a.output, b.output),
    reasoning: by(a.reasoning, b.reasoning),
    cache_read: by(a.cache_read, b.cache_read),
    cache_write: by(a.cache_write, b.cache_write),
    cost: by(a.cost, b.cost),
  };
}

function questionsOf(input: Obj): Question[] {
  return list(input.questions).map((value) => {
    const q = obj(value);
    return {
      key: str(q.question), // the CLI takes the answers by the text of the question
      header: str(q.header),
      text: str(q.question),
      options: list(q.options).map((o) => str(obj(o).label)),
      ...explained(list(q.options)),
      multiple: q.multiSelect === true,
      custom: true,
    };
  });
}

function outputOf(content: unknown): string {
  if (typeof content === "string") {
    return content;
  }
  return list(content)
    .map((block) => str(obj(block).text))
    .filter(Boolean)
    .join("\n");
}

/** The change of a file from the structured result of Edit or Write. */
function diffOf(details: Obj): Diff | null {
  const path = str(details.filePath);
  if (!path || !Array.isArray(details.structuredPatch)) {
    return null;
  }
  const hunks = details.structuredPatch.map(obj);
  if (!hunks.length) {
    return details.type === "create" ? lineDiff(path, null, str(details.content)) : null;
  }
  const rows = hunks.flatMap((h) => list(h.lines).map(str));
  const patch = hunks.flatMap((h) => [
    `@@ -${num(h.oldStart)},${num(h.oldLines)} +${num(h.newStart)},${num(h.newLines)} @@`,
    ...list(h.lines).map(str),
  ]);
  return {
    path,
    added: rows.filter((r) => r.startsWith("+")).length,
    removed: rows.filter((r) => r.startsWith("-")).length,
    patch: patch.join("\n"),
  };
}

const Categories = new Set([
  "system_prompt",
  "system_tools",
  "mcp_tools",
  "mcp_instructions",
  "memory_files",
  "skills",
  "custom_agents",
  "messages",
  "autocompact_buffer",
  "free_space",
]);

/** Tools of each MCP server. */
function servers(tools: SDKControlGetContextUsageResponse["mcpTools"]): { server: string; tools: number; tokens: number }[] {
  const known = new Map<string, { server: string; tools: number; tokens: number }>();
  for (const tool of tools) {
    const server = known.get(tool.serverName) ?? { server: tool.serverName, tools: 0, tokens: 0 };
    server.tools += 1;
    server.tokens += tool.tokens;
    known.set(tool.serverName, server);
  }
  return [...known.values()];
}

/** The breakdown of the CLI as an event; only what the CLI tells is written. */
export function contextOf(usage: SDKControlGetContextUsageResponse): ContextEvent {
  const categories = usage.categories.flatMap((c) => {
    const key = c.id === "compact_buffer" ? "autocompact_buffer" : c.id;
    return key && Categories.has(key) ? [{ key, tokens: c.tokens }] : [];
  });
  const loaded = servers(usage.mcpTools.filter((t) => t.isLoaded !== false));
  const deferred = servers(usage.mcpTools.filter((t) => t.isLoaded === false)).map(({ server, tools }) => ({ server, tools }));
  const files = usage.memoryFiles.map(({ path, tokens }) => ({ path, tokens }));
  const agents = usage.agents.map(({ agentType, tokens }) => ({ name: agentType, tokens }));
  const skills = (usage.skills?.skillFrontmatter ?? []).map(({ name, tokens }) => ({ name, tokens }));
  return {
    kind: "context",
    id: "context",
    used: usage.totalTokens,
    window: usage.maxTokens,
    ...(usage.isAutoCompactEnabled && usage.autoCompactThreshold ? { threshold: usage.autoCompactThreshold } : {}),
    categories,
    groups: {
      ...(loaded.length ? { mcp_tools: loaded } : {}),
      ...(files.length ? { memory_files: files } : {}),
      ...(agents.length ? { agents } : {}),
      ...(skills.length ? { skills } : {}),
      ...(deferred.length ? { mcp_deferred: deferred } : {}),
    },
  };
}
