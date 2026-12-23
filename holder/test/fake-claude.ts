import { existsSync, mkdirSync, mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import type { CanUseTool, Options, PermissionResult, SDKMessage, SDKUserMessage } from "@anthropic-ai/claude-agent-sdk";
import type { Server } from "../src/adapter";
import { Claude, type QueryFactory } from "../src/claude";
import { Holder, type HolderDeps } from "../src/holder";
import { type Launch, RecordStore, type SessionRecord } from "../src/record";

type Obj = Record<string, unknown>;

/** What the CLI does with a user message: it sends its messages through `cli`. */
export type Turn = (cli: FakeClaude, prompt: string) => Promise<void> | void;

/** A fake of the SDK's `query`: it takes the user messages and sends what a test tells it. */
export class FakeClaude {
  options: Options = {};
  readonly prompts: string[] = [];
  /** The ids that the user messages came with, in order. */
  readonly uuids: (string | undefined)[] = [];
  /** The ids of the messages of the conversation on the disk; an error is a disk that does not answer. */
  history: string[] | Error = [];
  readonly stopped: string[] = [];
  turn: Turn = (cli) => cli.result();
  /** The agents that the CLI knows. */
  agents = ["aiflow:worker"];
  /** What the start of the CLI fails with. */
  refusal: Error | null = null;
  contextUsage: Obj = { categories: [], totalTokens: 0, maxTokens: 0, memoryFiles: [], mcpTools: [], agents: [] };
  interrupts = 0;
  onInterrupt: () => void = () => this.result({ subtype: "error_during_execution", is_error: true, errors: ["aborted"] });
  closed = false;
  private readonly out: Obj[] = [];
  private wake: () => void = () => {};
  private count = 0;
  /** The totals of the conversation, which every `result` tells. */
  totals = { input: 0, output: 0, read: 0, write: 0, cost: 0 };

  readonly query: QueryFactory = ({ prompt, options }) => {
    this.options = options;
    void this.take(prompt);
    const messages = this.messages();
    return {
      [Symbol.asyncIterator]: () => messages,
      initializationResult: async () => {
        if (this.refusal) {
          throw this.refusal;
        }
        return { agents: this.agents.map((name) => ({ name, description: "" })) } as never;
      },
      interrupt: async () => {
        this.interrupts += 1;
        this.onInterrupt();
        return undefined;
      },
      getContextUsage: async () => this.contextUsage as never,
      stopTask: async (id: string) => {
        this.stopped.push(id);
      },
      close: () => {
        this.closed = true;
        this.wake();
      },
    };
  };

  private async take(prompt: AsyncIterable<SDKUserMessage>): Promise<void> {
    for await (const message of prompt) {
      const text = String(message.message.content);
      this.prompts.push(text);
      this.uuids.push(message.uuid);
      void this.turn(this, text);
    }
  }

  private async *messages(): AsyncGenerator<SDKMessage> {
    while (!this.closed) {
      const next = this.out.shift();
      if (next) {
        yield next as unknown as SDKMessage;
      } else {
        await new Promise<void>((resolve) => {
          this.wake = resolve;
        });
      }
    }
  }

  send(message: Obj): void {
    this.out.push({ uuid: `u${++this.count}`, session_id: "s", ...message });
    this.wake();
  }

  system(subtype: string, rest: Obj = {}): void {
    this.send({ type: "system", subtype, ...rest });
  }

  init(rest: Obj = {}): void {
    this.system("init", { model: "claude-haiku", agents: this.agents, plugins: [], ...rest });
  }

  assistant(id: string, content: Obj[], usage: Obj = {}, rest: Obj = {}): void {
    this.send({ type: "assistant", parent_tool_use_id: null, message: { id, model: "claude-haiku", content, usage }, ...rest });
  }

  text(text: string, id = `m${this.count}`, usage: Obj = {}): void {
    this.assistant(id, [{ type: "text", text }], usage);
  }

  tool(id: string, name: string, input: Obj): void {
    this.assistant(`m-${id}`, [{ type: "tool_use", id, name, input }]);
  }

  toolResult(id: string, content: unknown, rest: Obj = {}, details?: unknown): void {
    this.send({
      type: "user",
      parent_tool_use_id: null,
      message: { role: "user", content: [{ type: "tool_result", tool_use_id: id, content, ...rest }] },
      tool_use_result: details,
    });
  }

  tasks(...ids: string[]): void {
    this.system("background_tasks_changed", { tasks: ids.map((task_id) => ({ task_id, task_type: "local_bash", description: "" })) });
  }

  /** The end of a turn of the CLI, with the totals of the conversation so far. */
  result(rest: Obj = {}): void {
    const t = this.totals;
    this.send({
      type: "result",
      subtype: "success",
      is_error: false,
      result: "",
      num_turns: 1,
      total_cost_usd: t.cost,
      modelUsage: {
        "claude-haiku": {
          inputTokens: t.input,
          outputTokens: t.output,
          cacheReadInputTokens: t.read,
          cacheCreationInputTokens: t.write,
          costUSD: t.cost,
          contextWindow: 200_000,
        },
      },
      ...rest,
    });
  }

  /** A tool asks for a permission; resolves with the answer that the CLI gets. */
  ask(name: string, input: Obj, details: Partial<Parameters<CanUseTool>[2]> = {}): Promise<PermissionResult | null> {
    const canUseTool = this.options.canUseTool as CanUseTool;
    return canUseTool(name, input, {
      signal: new AbortController().signal,
      toolUseID: "t",
      requestId: "r",
      ...details,
    });
  }
}

export interface ClaudeRig {
  home: string;
  fake: FakeClaude;
  holder: Holder;
  exits: number[];
  serverExit(code: number, tail: string): void;
  record(): SessionRecord;
  lines(): Obj[];
  /** The lines of one kind. */
  of(kind: string): Obj[];
}

let counter = 0;

/** A holder over the fake SDK, in a temporary aiflow home. */
export function claudeRig(launch: Partial<Launch> = {}, record: Partial<SessionRecord> = {}): ClaudeRig {
  const home = mkdtempSync(join(tmpdir(), "aiflow-holder-claude-"));
  const sid = `claude-${(0x10000000 + Math.floor(Math.random() * 0xeffffff)).toString(16)}`;
  const dir = join(home, "sessions", "hosted");
  mkdirSync(dir, { recursive: true });
  const full: SessionRecord = {
    sid,
    runner: "holder",
    format: "aiflow-events/1",
    status: "idle",
    thread_id: null,
    launch: { serve_argv: ["claude"], cwd: home, idle_minutes: 30, harness: "claude", ...launch },
    ...record,
  };
  writeFileSync(join(dir, `${sid}.json`), JSON.stringify(full, null, 2));
  const store = new RecordStore(home, sid);
  const fake = new FakeClaude();
  let serverExit: (code: number, tail: string) => void = () => {};
  const server: Server = {
    url: "",
    password: null,
    pid: 4444,
    exited: new Promise((resolve) => {
      serverExit = (code, tail) => resolve({ code, tail });
    }),
    kill: () => serverExit(1, "killed"),
    spawn: () => {
      throw new Error("a test starts no process");
    },
  };
  const exits: number[] = [];
  const deps: HolderDeps = {
    startServer: async () => server,
    adapter: (l, s, state) =>
      new Claude(l, s, state, fake.query, { open: 500, followUp: 150, exit: 30, taken: 1 }, async () => {
        if (fake.history instanceof Error) {
          throw fake.history;
        }
        return fake.history;
      }),
    channelPath: (s) =>
      process.platform === "win32"
        ? `\\\\.\\pipe\\aiflow-holder-claude-${process.pid}-${++counter}-${s}`
        : join(home, `c${++counter}.sock`),
    exit: (code) => exits.push(code),
  };
  const lines = () =>
    existsSync(store.log)
      ? readFileSync(store.log, "utf8")
          .split("\n")
          .filter((l) => l.trim())
          .map((l) => JSON.parse(l) as Obj)
      : [];
  return {
    home,
    fake,
    holder: new Holder(store, deps),
    exits,
    serverExit: (code, tail) => serverExit(code, tail),
    record: () => JSON.parse(readFileSync(join(dir, `${sid}.json`), "utf8")),
    lines,
    of: (kind) => lines().filter((l) => l.kind === kind),
  };
}
