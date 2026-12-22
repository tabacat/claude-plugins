// The channel of the aiflow service (ServiceInstance in the aiflow sources): the named pipe `aiflow-<key>` of the
// home, one JSON line in, one line out. The key is the first 16 hex digits of SHA-256 (UTF-8) of the full home path,
// in lower case on Windows: the shell finds the service of its home with the same name as aiflow does.
import { createHash } from "node:crypto";
import { connect } from "node:net";
import { tmpdir } from "node:os";
import { join, posix, win32 } from "node:path";
import { panelUrl } from "./args";

/** The longest line, in bytes (as the service). */
export const MAX_LINE = 64 * 1024;

/** The key of a home path that is already full and in its case. */
export function hashKey(path: string): string {
  return createHash("sha256").update(path, "utf8").digest("hex").slice(0, 16);
}

/** The key of a home: the full path without a trailing separator, in lower case on Windows. */
export function homeKey(home: string, platform: NodeJS.Platform = process.platform): string {
  const full = platform === "win32" ? win32.resolve(home).toLowerCase() : posix.resolve(home);
  return hashKey(full);
}

/** The path of the pipe of the service of a home (`\\.\pipe\…`; the socket file of .NET elsewhere). */
export function pipePath(home: string, platform: NodeJS.Platform = process.platform): string {
  const name = `aiflow-${homeKey(home, platform)}`;
  return platform === "win32" ? `\\\\.\\pipe\\${name}` : join(tmpdir(), `CoreFxPipe_${name}`);
}

/** A reply line as an object, else undefined. */
export function parseReply(line: string | undefined): Record<string, unknown> | undefined {
  if (!line) return undefined;
  try {
    const value: unknown = JSON.parse(line);
    return value && typeof value === "object" && !Array.isArray(value) ? (value as Record<string, unknown>) : undefined;
  } catch {
    return undefined;
  }
}

/** The answer of `ping`. */
export interface Ping {
  pid: number;
  version: string;
  /** The panel address; undefined when the panel is off or the address is not local. */
  url?: string;
}

/** The answer of `ping` when it is a good one, else undefined. */
export function parsePing(reply: Record<string, unknown> | undefined): Ping | undefined {
  if (!reply || reply.ok !== true) return undefined;
  return {
    pid: typeof reply.pid === "number" ? reply.pid : 0,
    version: typeof reply.version === "string" ? reply.version : "",
    url: panelUrl(typeof reply.url === "string" ? reply.url : undefined),
  };
}

/** Sends one message; → the reply, or undefined (no service, no answer in time, a broken reply). */
export function request(path: string, message: object, timeoutMs = 5000): Promise<Record<string, unknown> | undefined> {
  return new Promise((done) => {
    let buffer = Buffer.alloc(0);
    let finished = false;
    const socket = connect(path);
    const finish = (reply: Record<string, unknown> | undefined) => {
      if (finished) return;
      finished = true;
      clearTimeout(timer);
      socket.destroy();
      done(reply);
    };
    const timer = setTimeout(() => finish(undefined), timeoutMs);
    socket.on("connect", () => socket.write(`${JSON.stringify(message)}\n`));
    socket.on("data", (chunk: Buffer) => {
      buffer = Buffer.concat([buffer, chunk]);
      const end = buffer.indexOf(0x0a);
      if (end >= 0) finish(parseReply(buffer.subarray(0, end).toString("utf8")));
      else if (buffer.length > MAX_LINE) finish(undefined);
    });
    socket.on("end", () => finish(parseReply(buffer.toString("utf8"))));
    socket.on("error", () => finish(undefined));
  });
}

/** `ping` to the service of a home. */
export async function ping(home: string, timeoutMs = 5000): Promise<Ping | undefined> {
  return parsePing(await request(pipePath(home), { cmd: "ping" }, timeoutMs));
}

/** The address is a ready sign-in link of a panel (`/signin?code=…`). */
export function isSignIn(url: string): boolean {
  return new URL(url).pathname === "/signin";
}

/** The panel address of a sign-in link (its `#…` stays); any other address as it is. */
export function plainAddress(url: string): string {
  const parsed = new URL(url);
  return isSignIn(url) ? `${parsed.origin}/${parsed.hash}` : url;
}

/**
 * The address to load for `url` after the answer of `panel_link`: the sign-in link of the same panel, else `url` itself
 * (no answer, a service that does not know the command, an address that is not local).
 */
export function parseLink(reply: Record<string, unknown> | undefined, url: string): string {
  const link = reply?.ok === true && typeof reply.url === "string" ? panelUrl(reply.url) : undefined;
  return link && new URL(link).origin === new URL(url).origin ? link : url;
}

/** Asks the service of a home for the one-time sign-in link of its panel address. */
export async function signInLink(home: string, url: string, timeoutMs = 5000): Promise<string> {
  return parseLink(await request(pipePath(home), { cmd: "panel_link", url }, timeoutMs), url);
}

/**
 * The sign-in link that aiflow gave with `--url`: the panel of one project (`aiflow ui --port`) has no service to ask.
 * It works once, so it is given out once, and the shell remembers only the plain address.
 */
export class ReadyLink {
  private link: string | undefined;

  /** Takes an address of the command line; → the plain address. */
  accept(url: string): string {
    this.link = isSignIn(url) ? url : undefined;
    return plainAddress(url);
  }

  /** A link waits to be loaded. */
  get waits(): boolean {
    return this.link !== undefined;
  }

  /** The link for a load of `url`, one time; undefined: ask the service. */
  take(url: string): string | undefined {
    const link = this.link;
    this.link = undefined;
    return link && plainAddress(link) === url ? link : undefined;
  }
}

/** What the shell does after a ping. */
export type Step = { kind: "load"; url: string } | { kind: "wait"; startUp: boolean };

/**
 * The next step after a ping: the panel of the running service (the address the shell was given when it is of the
 * same service, it may carry `#…`), else the waiting page; `startUp`: start `aiflow up` (no service answers and the
 * shell may still start it).
 */
export function nextStep(answer: Ping | undefined, target: string | undefined, canStart: boolean): Step {
  if (answer?.url) {
    const same = target !== undefined && new URL(target).origin === new URL(answer.url).origin;
    return { kind: "load", url: same ? target : answer.url };
  }
  return { kind: "wait", startUp: answer === undefined && canStart };
}
