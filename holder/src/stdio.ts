import { spawn } from "node:child_process";
import { NoAnswer, type Server } from "./adapter";
import { killTree } from "./server";

type Obj = Record<string, unknown>;

/** An error that the other side of a JSON-RPC call answered with. */
export class RpcError extends Error {
  constructor(
    message: string,
    readonly code: number | null,
    /** `error.data` of the answer. */
    readonly data?: unknown,
  ) {
    super(message);
  }
}

/** Where a JSON-RPC connection writes its lines and how it learns that the peer is gone. */
export interface Wire {
  write(line: string): void;
  /** Called with each line the peer writes. */
  onLine(handler: (line: string) => void): void;
}

/**
 * JSON-RPC 2.0 over JSON lines (the `codex app-server` stdio transport: one object per line, no `jsonrpc` field
 * needed). Requests of this side get promises; requests of the peer (an approval) go to `onRequest` and need
 * `respond`; notifications go to `onNotification`.
 */
export class JsonRpc {
  private next = 1;
  private readonly calls = new Map<number, { resolve: (v: unknown) => void; reject: (e: Error) => void; method: string }>();
  private closedWith: Error | null = null;
  onNotification: (method: string, params: Obj) => void = () => {};
  onRequest: (id: number | string, method: string, params: Obj) => void = () => {};

  constructor(readonly wire: Wire) {
    wire.onLine((line) => this.line(line));
  }

  /** Rejects with `NoAnswer` when the peer does not answer in `ms`; a later answer is ignored. */
  request(method: string, params: unknown, ms: number): Promise<unknown> {
    if (this.closedWith) {
      return Promise.reject(this.closedWith);
    }
    const id = this.next++;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.calls.delete(id);
        reject(new NoAnswer(method, ms));
      }, ms);
      const settled =
        <T>(settle: (v: T) => void) =>
        (v: T) => {
          clearTimeout(timer);
          settle(v);
        };
      this.calls.set(id, { resolve: settled(resolve), reject: settled(reject), method });
      this.send({ id, method, params });
    });
  }

  notify(method: string, params?: unknown): void {
    this.send(params === undefined ? { method } : { method, params });
  }

  respond(id: number | string, result: unknown): void {
    this.send({ id, result });
  }

  /** Every call that waits fails with `error`; later calls fail at once. */
  close(error: Error): void {
    if (this.closedWith) {
      return;
    }
    this.closedWith = error;
    for (const call of this.calls.values()) {
      call.reject(error);
    }
    this.calls.clear();
  }

  private send(message: Obj): void {
    if (this.closedWith) {
      return;
    }
    try {
      this.wire.write(`${JSON.stringify(message)}\n`);
    } catch (e) {
      this.close(e instanceof Error ? e : new Error(String(e)));
    }
  }

  private line(line: string): void {
    if (!line.trim()) {
      return;
    }
    let message: Obj;
    try {
      message = JSON.parse(line) as Obj;
    } catch {
      process.stderr.write(`app-server: not JSON: ${line.slice(0, 200)}\n`);
      return;
    }
    const method = typeof message.method === "string" ? message.method : null;
    const params = (message.params && typeof message.params === "object" ? message.params : {}) as Obj;
    const hasId = typeof message.id === "number" || typeof message.id === "string";
    if (method && hasId) {
      this.onRequest(message.id as number | string, method, params);
      return;
    }
    if (method) {
      this.onNotification(method, params);
      return;
    }
    if (!hasId) {
      return;
    }
    const call = this.calls.get(Number(message.id));
    if (!call) {
      return;
    }
    this.calls.delete(Number(message.id));
    if (message.error) {
      const error = message.error as Obj;
      const text = typeof error.message === "string" ? error.message : JSON.stringify(error);
      call.reject(new RpcError(`${call.method}: ${text}`, typeof error.code === "number" ? error.code : null, error.data));
    } else {
      call.resolve(message.result ?? null);
    }
  }
}

/** Splits a stream of text chunks into lines. */
export function lines(handler: (line: string) => void): (chunk: Buffer | string) => void {
  let buffer = "";
  return (chunk) => {
    buffer += typeof chunk === "string" ? chunk : chunk.toString("utf8");
    let nl = buffer.indexOf("\n");
    while (nl >= 0) {
      handler(buffer.slice(0, nl).replace(/\r$/, ""));
      buffer = buffer.slice(nl + 1);
      nl = buffer.indexOf("\n");
    }
  };
}

/**
 * Starts an agent that speaks JSON lines on its stdin and stdout; the caller puts its protocol on `wire`. The agent is
 * ready as soon as it runs; its stderr is kept as the tail of the exit message. `onClosed` is called with the reason
 * when nothing can be sent to it any more.
 */
export function startLines(
  argv: string[],
  cwd: string,
  env: Record<string, string> | undefined,
  onClosed: (error: Error) => void = () => {},
): Server & { wire: Wire } {
  if (!argv.length) {
    throw new Error("launch.serve_argv is empty");
  }
  const child = spawn(argv[0], argv.slice(1), {
    cwd,
    env: { ...process.env, ...env },
    stdio: ["pipe", "pipe", "pipe"],
    windowsHide: true,
  });
  let tail = "";
  child.stderr?.on("data", (chunk: Buffer) => {
    tail = (tail + chunk.toString("utf8")).slice(-8000);
  });
  const handlers: ((line: string) => void)[] = [];
  // the stream decodes: a chunk can end in the middle of a character
  child.stdout?.setEncoding("utf8");
  child.stdout?.on(
    "data",
    lines((line) => {
      for (const h of handlers) {
        h(line);
      }
    }),
  );
  const wire: Wire = {
    write: (line) => {
      child.stdin?.write(line);
    },
    onLine: (h) => handlers.push(h),
  };
  child.stdin?.on("error", (e) => onClosed(e));
  const exited = new Promise<{ code: number | null; tail: string }>((resolve) => {
    child.on("exit", (code) => {
      const last = tail.trim().split("\n").slice(-20).join("\n");
      onClosed(new Error(`the server exited (code ${code})${last ? `: ${last.slice(-500)}` : ""}`));
      resolve({ code, tail: last });
    });
    child.on("error", (e) => {
      tail += `\n${String(e)}`;
      onClosed(e);
      resolve({ code: -1, tail: tail.trim() });
    });
  });
  return { url: "", password: null, pid: child.pid ?? 0, exited, kill: () => killTree(child.pid ?? 0), wire };
}

/** Starts an agent server that speaks JSON-RPC on its stdin and stdout (`codex app-server`). */
export function startStdio(argv: string[], cwd: string, env: Record<string, string> | undefined): Server {
  let rpc: JsonRpc | null = null;
  const server = startLines(argv, cwd, env, (e) => rpc?.close(e));
  rpc = new JsonRpc(server.wire);
  return { ...server, rpc };
}
