import { existsSync, mkdirSync, mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import type { Server } from "../src/adapter";
import { adapterFor, Holder, type HolderDeps } from "../src/holder";
import { type Launch, RecordStore, type SessionRecord } from "../src/record";

type Obj = Record<string, unknown>;

/** A JSON-RPC error that a handler of the fake answers with. */
export class Refusal extends Error {
  constructor(
    readonly code: number,
    message: string,
    readonly data?: unknown,
  ) {
    super(message);
  }
}

/** What a prompt of the fake does: updates and requests through `agent`, then the stop reason. */
export type Turn = (agent: FakeAcp, prompt: string) => Promise<string> | string;

/**
 * A fake ACP agent on the other end of the holder's lines. It answers `initialize`, `authenticate`, `session/new`,
 * `session/load`, `session/resume`, the settings of a session and `session/prompt`; `turn` plays a prompt (also one that
 * comes during another), `session/cancel` ends the turns that wait in `cancelled`.
 */
export class FakeAcp {
  readonly seen: { id?: number | string; method: string; params: Obj }[] = [];
  readonly routes = new Map<string, (params: Obj) => unknown>();
  turn: Turn = () => "end_turn";
  capabilities: Obj = { loadSession: true };
  authMethods: Obj[] = [];
  session = "acp_1";
  /** What `session/new`, `session/load` and `session/resume` tell besides the id: `modes`, `configOptions`. */
  opened: Obj = {};
  private playing = 0;
  private toHolder: (line: string) => void = () => {};
  private next = 100;
  private readonly calls = new Map<number, (message: Obj) => void>();
  private cancel: () => void = () => {};
  cancelled: Promise<void> = Promise.resolve();

  readonly wire = {
    write: (line: string) => this.fromHolder(line),
    onLine: (handler: (line: string) => void) => {
      this.toHolder = handler;
    },
  };

  constructor() {
    this.routes.set("initialize", () => ({
      protocolVersion: 1,
      agentCapabilities: this.capabilities,
      authMethods: this.authMethods,
    }));
    this.routes.set("authenticate", () => ({}));
    this.routes.set("session/new", () => ({ sessionId: this.session, ...this.opened }));
    for (const method of ["session/load", "session/resume"]) {
      this.routes.set(method, (p) => {
        this.session = String(p.sessionId);
        return this.opened;
      });
    }
    this.routes.set("session/set_mode", () => ({}));
    this.routes.set("session/set_config_option", () => ({ configOptions: this.opened.configOptions ?? [] }));
    this.routes.set("session/prompt", async (p) => {
      if (this.playing === 0) {
        this.cancelled = new Promise((resolve) => {
          this.cancel = resolve;
        });
      }
      const block = (p.prompt as { text: string }[])[0];
      this.playing += 1;
      try {
        return { stopReason: await this.turn(this, block.text) };
      } finally {
        this.playing -= 1;
      }
    });
  }

  params(method: string): Obj[] {
    return this.seen.filter((s) => s.method === method).map((s) => s.params);
  }

  /** The words of the prompts so far. */
  prompts(): string[] {
    return this.params("session/prompt").map((p) => (p.prompt as { text: string }[])[0].text);
  }

  raw(line: string): void {
    this.toHolder(line);
  }

  notify(method: string, params: Obj): void {
    this.raw(JSON.stringify({ jsonrpc: "2.0", method, params }));
  }

  update(update: Obj): void {
    this.notify("session/update", { sessionId: this.session, update });
  }

  text(text: string): void {
    this.update({ sessionUpdate: "agent_message_chunk", content: { type: "text", text } });
  }

  /** A request of the agent; resolves with the whole answer (`result` or `error`). */
  request(method: string, params: Obj): Promise<Obj> {
    const id = this.next++;
    return new Promise((resolve) => {
      this.calls.set(id, resolve);
      this.raw(JSON.stringify({ jsonrpc: "2.0", id, method, params }));
    });
  }

  permission(options: [id: string, kind: string][], toolCall: Obj = { toolCallId: "t1", title: "rm -rf dist", kind: "execute" }): Promise<Obj> {
    return this.request("session/request_permission", {
      sessionId: this.session,
      toolCall,
      options: options.map(([optionId, kind]) => ({ optionId, name: optionId, kind })),
    });
  }

  /** Withdraws the last request of the agent. */
  withdraw(): void {
    this.notify("$/cancel_request", { requestId: this.next - 1 });
  }

  private fromHolder(line: string): void {
    const message = JSON.parse(line) as Obj;
    if (typeof message.method !== "string") {
      this.calls.get(Number(message.id))?.(message);
      this.calls.delete(Number(message.id));
      return;
    }
    const id = message.id as number | string | undefined;
    const params = (message.params ?? {}) as Obj;
    this.seen.push({ id, method: message.method, params });
    if (message.method === "session/cancel") {
      this.cancel();
    }
    if (id === undefined) {
      return;
    }
    const answer = (rest: Obj) => this.raw(JSON.stringify({ jsonrpc: "2.0", id, ...rest }));
    const route = this.routes.get(message.method);
    if (!route) {
      answer({ error: { code: -32601, message: "Method not found" } });
      return;
    }
    queueMicrotask(async () => {
      try {
        answer({ result: await route(params) });
      } catch (e) {
        const r = e as Refusal;
        answer({ error: { code: r.code ?? -32603, message: r.message, ...(r.data === undefined ? {} : { data: r.data }) } });
      }
    });
  }
}

export interface AcpRig {
  home: string;
  fake: FakeAcp;
  holder: Holder;
  exits: number[];
  serverExit(code: number, tail: string): void;
  record(): SessionRecord;
  lines(): Obj[];
  /** The lines of one kind. */
  of(kind: string): Obj[];
}

let counter = 0;

/** A holder over a fake ACP agent, in a temporary aiflow home. */
export function acpRig(launch: Partial<Launch> = {}, record: Partial<SessionRecord> = {}): AcpRig {
  const home = mkdtempSync(join(tmpdir(), "aiflow-holder-acp-"));
  const sid = `acp-${(0x10000000 + Math.floor(Math.random() * 0xeffffff)).toString(16)}`;
  const dir = join(home, "sessions", "hosted");
  mkdirSync(dir, { recursive: true });
  const full: SessionRecord = {
    sid,
    runner: "holder",
    format: "aiflow-events/1",
    status: "idle",
    thread_id: null,
    launch: { serve_argv: ["agent"], cwd: home, idle_minutes: 30, harness: "acp", dialect: "qwen", ...launch },
    ...record,
  };
  writeFileSync(join(dir, `${sid}.json`), JSON.stringify(full, null, 2));
  const store = new RecordStore(home, sid);
  const fake = new FakeAcp();
  let serverExit: (code: number, tail: string) => void = () => {};
  const server: Server = {
    url: "",
    password: null,
    pid: 4343,
    exited: new Promise((resolve) => {
      serverExit = (code, tail) => resolve({ code, tail });
    }),
    kill: () => {},
    wire: fake.wire,
  };
  const exits: number[] = [];
  const deps: HolderDeps = {
    startServer: async () => server,
    adapter: adapterFor,
    channelPath: (s) =>
      process.platform === "win32"
        ? `\\\\.\\pipe\\aiflow-holder-acp-${process.pid}-${++counter}-${s}`
        : join(home, `a${++counter}.sock`),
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
