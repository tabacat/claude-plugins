import { existsSync, mkdirSync, mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import type { Server } from "../src/adapter";
import { adapterFor, Holder, type HolderDeps } from "../src/holder";
import { type Launch, RecordStore, type SessionRecord } from "../src/record";
import { JsonRpc, RpcError } from "../src/stdio";

type Obj = Record<string, unknown>;
type Handler = (params: Obj) => unknown;

/**
 * A fake `codex app-server` on the other end of the holder's JSON-RPC connection: records each message of the holder,
 * answers requests from a table (a thrown error is a JSON-RPC error, with the `data` of an `RpcError`; a promise answers
 * when it resolves) and sends notifications and requests of its own.
 */
export class FakeAppServer {
  /** The holder's requests and notifications, in order. */
  readonly seen: { id?: number | string; method: string; params: Obj }[] = [];
  /** The holder's answers to the requests of the server, by request id. */
  readonly answers = new Map<number | string, unknown>();
  readonly routes = new Map<string, Handler>();
  readonly rpc: JsonRpc;
  private toHolder: (line: string) => void = () => {};
  private nextRequest = 100;

  constructor() {
    this.rpc = new JsonRpc({
      write: (line) => this.fromHolder(line),
      onLine: (handler) => {
        this.toHolder = handler;
      },
    });
    this.on("initialize", () => ({ userAgent: "codex/0.179.0" }));
    this.on("thread/start", () => ({ thread: { id: "thr_1" } }));
    this.on("thread/resume", (p) => ({ thread: { id: p.threadId } }));
    let turn = 0;
    this.on("turn/start", () => ({ turn: { id: `turn_${++turn}`, status: "inProgress", items: [] } }));
    this.on("turn/steer", (p) => ({ turnId: p.expectedTurnId }));
    this.on("turn/interrupt", () => ({}));
  }

  on(method: string, handler: Handler): void {
    this.routes.set(method, handler);
  }

  calls(method: string): Obj[] {
    return this.seen.filter((s) => s.method === method).map((s) => s.params);
  }

  notify(method: string, params: Obj): void {
    this.toHolder(JSON.stringify({ method, params }));
  }

  /** Sends a request of the server; returns its id. */
  request(method: string, params: Obj): number {
    const id = this.nextRequest++;
    this.toHolder(JSON.stringify({ id, method, params }));
    return id;
  }

  private fromHolder(line: string): void {
    const message = JSON.parse(line) as Obj;
    const id = message.id as number | string | undefined;
    if (typeof message.method !== "string") {
      if (id !== undefined) {
        this.answers.set(id, message.result);
      }
      return;
    }
    const params = (message.params ?? {}) as Obj;
    this.seen.push({ id, method: message.method, params });
    if (id === undefined) {
      return;
    }
    const handler = this.routes.get(message.method);
    const refuse = (e: unknown) =>
      this.toHolder(
        JSON.stringify({
          id,
          error: { code: -32600, message: e instanceof Error ? e.message : String(e), data: e instanceof RpcError ? e.data : undefined },
        }),
      );
    queueMicrotask(() => {
      try {
        const result = handler ? handler(params) : {};
        if (result instanceof Promise) {
          result.then((late) => this.toHolder(JSON.stringify({ id, result: late })), refuse);
          return;
        }
        this.toHolder(JSON.stringify({ id, result }));
      } catch (e) {
        refuse(e);
      }
    });
  }
}

export interface CodexRig {
  home: string;
  store: RecordStore;
  fake: FakeAppServer;
  server: Server;
  holder: Holder;
  exits: number[];
  killed: { value: boolean };
  serverExit: (code: number, tail: string) => void;
  record(): SessionRecord;
  lines(): Obj[];
}

let counter = 0;

export const CodexLaunch: Launch = {
  serve_argv: ["codex", "app-server"],
  cwd: ".",
  env: { AIFLOW_SESSION: "x" },
  model: "gpt-5.5",
  effort: "high",
  idle_minutes: 30,
  major: 0,
  harness: "codex",
  version: "codex-cli 0.179.0",
  codex: {
    thread: { cwd: ".", model: "gpt-5.5", sandbox: "workspace-write", approvalPolicy: "on-request" },
    turn: { effort: "high" },
  },
};

/** A fake app-server and the server object that the holder gets for it. */
export function fakeServer(): { fake: FakeAppServer; server: Server; killed: { value: boolean }; serverExit: (code: number, tail: string) => void } {
  const fake = new FakeAppServer();
  const killed = { value: false };
  let serverExit: (code: number, tail: string) => void = () => {};
  const exited = new Promise<{ code: number | null; tail: string }>((resolve) => {
    serverExit = (code, tail) => {
      fake.rpc.close(new Error(`the server exited (code ${code})`));
      resolve({ code, tail });
    };
  });
  const server: Server = {
    url: "",
    password: null,
    pid: 4343,
    exited,
    kill: () => {
      killed.value = true;
    },
    rpc: fake.rpc,
  };
  return { fake, server, killed, serverExit: (code, tail) => serverExit(code, tail) };
}

/** A holder over a fake codex app-server, in a temporary aiflow home. */
export function codexRig(launch: Partial<Launch> = {}, record: Partial<SessionRecord> = {}): CodexRig {
  const home = mkdtempSync(join(tmpdir(), "aiflow-holder-codex-"));
  const sid = `codex-${(0x10000000 + Math.floor(Math.random() * 0xeffffff)).toString(16)}`;
  const dir = join(home, "sessions", "hosted");
  mkdirSync(dir, { recursive: true });
  const full: SessionRecord = {
    sid,
    tool: "codex",
    runner: "holder",
    format: "aiflow-events/1",
    status: "idle",
    thread_id: null,
    launch: { ...CodexLaunch, cwd: home, ...launch },
    ...record,
  };
  writeFileSync(join(dir, `${sid}.json`), JSON.stringify(full, null, 2));
  const store = new RecordStore(home, sid);
  const { fake, server, killed, serverExit } = fakeServer();
  const exits: number[] = [];
  const deps: HolderDeps = {
    startServer: async () => server,
    adapter: adapterFor,
    channelPath: (s) =>
      process.platform === "win32"
        ? `\\\\.\\pipe\\aiflow-holder-codex-${process.pid}-${++counter}-${s}`
        : join(home, `c${++counter}.sock`),
    exit: (code) => exits.push(code),
  };
  const holder = new Holder(store, deps);
  return {
    home,
    store,
    fake,
    server,
    holder,
    exits,
    killed,
    serverExit,
    record: () => JSON.parse(readFileSync(join(dir, `${sid}.json`), "utf8")),
    lines: () =>
      existsSync(store.log)
        ? readFileSync(store.log, "utf8")
            .split("\n")
            .filter((l) => l.trim())
            .map((l) => JSON.parse(l))
        : [],
  };
}
