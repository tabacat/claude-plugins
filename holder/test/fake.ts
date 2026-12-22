import { mkdtempSync, readFileSync, writeFileSync, mkdirSync, existsSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import type { Server } from "../src/adapter";
import { adapterFor, Holder, type HolderDeps } from "../src/holder";
import { type Launch, RecordStore, type SessionRecord } from "../src/record";

export interface Seen {
  method: string;
  path: string;
  body: unknown;
}

/** An answer of a route; a `Response` goes out as it is (an error status), undefined is an empty 204. */
type Handler = (body: unknown, url: URL) => unknown;

/**
 * A fake agent server over HTTP and SSE: records every request, answers routes from a table, and pushes the events
 * that a test gives it to every open stream.
 */
export class FakeServer {
  readonly seen: Seen[] = [];
  readonly routes = new Map<string, Handler>();
  private readonly streams = new Set<ReadableStreamDefaultController<Uint8Array>>();
  private readonly server: ReturnType<typeof Bun.serve>;
  private opened: (() => void)[] = [];

  constructor(
    readonly password: string | null,
    readonly eventPath: string,
  ) {
    this.server = Bun.serve({ port: 0, hostname: "127.0.0.1", fetch: (req) => this.fetch(req) });
  }

  get url(): string {
    return `http://127.0.0.1:${this.server.port}`;
  }

  get streamCount(): number {
    return this.streams.size;
  }

  /** Resolves when the next event stream opens. */
  nextStream(): Promise<void> {
    return new Promise((resolve) => this.opened.push(resolve));
  }

  on(method: string, path: string, handler: Handler): void {
    this.routes.set(`${method} ${path}`, handler);
  }

  push(event: unknown): void {
    const bytes = new TextEncoder().encode(`data: ${JSON.stringify(event)}\n\n`);
    for (const c of this.streams) {
      c.enqueue(bytes);
    }
  }

  /** Closes the open streams, as a dropped connection. */
  drop(): void {
    for (const c of this.streams) {
      try {
        c.close();
      } catch {
        // closed
      }
    }
    this.streams.clear();
  }

  calls(method: string, path: string): Seen[] {
    return this.seen.filter((s) => s.method === method && s.path === path);
  }

  stop(): void {
    this.drop();
    this.server.stop(true);
  }

  private async fetch(req: Request): Promise<Response> {
    const url = new URL(req.url);
    if (this.password) {
      const expected = `Basic ${Buffer.from(`opencode:${this.password}`).toString("base64")}`;
      if (req.headers.get("authorization") !== expected) {
        return new Response("unauthorized", { status: 401 });
      }
    }
    if (req.method === "GET" && url.pathname === this.eventPath) {
      let ctrl: ReadableStreamDefaultController<Uint8Array> | null = null;
      const stream = new ReadableStream<Uint8Array>({
        start: (c) => {
          ctrl = c;
          this.streams.add(c);
          c.enqueue(new TextEncoder().encode(": hello\n\n"));
        },
        cancel: () => {
          if (ctrl) {
            this.streams.delete(ctrl);
          }
        },
      });
      const waiting = this.opened;
      this.opened = [];
      setTimeout(() => {
        for (const w of waiting) {
          w();
        }
      }, 20);
      return new Response(stream, { headers: { "content-type": "text/event-stream" } });
    }
    const text = await req.text();
    const body = text ? JSON.parse(text) : undefined;
    this.seen.push({ method: req.method, path: url.pathname, body });
    const handler = this.routes.get(`${req.method} ${url.pathname}`);
    if (!handler) {
      return new Response(null, { status: 204 });
    }
    const out = await handler(body, url);
    if (out instanceof Response) {
      return out;
    }
    return out === undefined ? new Response(null, { status: 204 }) : Response.json(out);
  }
}

export interface Rig {
  home: string;
  store: RecordStore;
  fake: FakeServer;
  holder: Holder;
  exits: number[];
  killed: { value: boolean };
  serverExit: (code: number, tail: string) => void;
  record(): SessionRecord;
  lines(): Record<string, unknown>[];
}

let counter = 0;

/** A holder over a fake server, in a temporary aiflow home. */
export function rig(major: 1 | 2, launch: Partial<Launch> = {}, record: Partial<SessionRecord> = {}): Rig {
  const home = mkdtempSync(join(tmpdir(), "aiflow-holder-test-"));
  const sid = `opencode-${(0x10000000 + Math.floor(Math.random() * 0xeffffff)).toString(16)}`;
  const dir = join(home, "sessions", "hosted");
  mkdirSync(dir, { recursive: true });
  const full: SessionRecord = {
    sid,
    tool: "opencode",
    runner: "holder",
    format: "aiflow-events/1",
    status: "idle",
    thread_id: null,
    launch: {
      serve_argv: ["opencode", "serve"],
      cwd: home,
      env: {},
      model: "prov/model-x",
      agent: null,
      variant: null,
      idle_minutes: 30,
      major,
      ...launch,
    },
    ...record,
  };
  writeFileSync(join(dir, `${sid}.json`), JSON.stringify(full, null, 2));
  const store = new RecordStore(home, sid);
  const fake = new FakeServer(major === 2 ? "pw-123" : "pw-1", major === 2 ? "/api/event" : "/event");
  if (major === 2) {
    fake.on("POST", "/api/session", () => ({ data: { id: "ses_new" } }));
    fake.on("GET", "/api/session/ses_new/message", () => ({ data: [] }));
  } else {
    fake.on("POST", "/session", () => ({ id: "ses_new" }));
    fake.on("GET", "/session/ses_new/message", () => []);
    fake.on("GET", "/session/status", () => ({}));
  }
  const exits: number[] = [];
  const killed = { value: false };
  let serverExit: (code: number, tail: string) => void = () => {};
  const exited = new Promise<{ code: number | null; tail: string }>((resolve) => {
    serverExit = (code, tail) => resolve({ code, tail });
  });
  const server: Server = {
    url: fake.url,
    password: fake.password,
    pid: 4242,
    exited,
    kill: () => {
      killed.value = true;
    },
  };
  const deps: HolderDeps = {
    startServer: async () => server,
    adapter: adapterFor,
    channelPath: (s) =>
      process.platform === "win32"
        ? `\\\\.\\pipe\\aiflow-holder-test-${process.pid}-${++counter}-${s}`
        : join(home, `h${++counter}.sock`),
    exit: (code) => exits.push(code),
  };
  const holder = new Holder(store, deps);
  return {
    home,
    store,
    fake,
    holder,
    exits,
    killed,
    serverExit: (code, tail) => serverExit(code, tail),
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

/** Waits until the condition holds (the holder works asynchronously). */
export async function until(check: () => boolean, ms = 3000): Promise<void> {
  const start = Date.now();
  while (!check()) {
    if (Date.now() - start > ms) {
      throw new Error("timed out waiting");
    }
    await Bun.sleep(10);
  }
}

/** Starts the holder and waits for its event stream to open. */
export async function started(r: Rig): Promise<void> {
  const open = r.fake.nextStream();
  await r.holder.start();
  await open;
}

export const kinds = (lines: Record<string, unknown>[]) => lines.map((l) => l.kind);
