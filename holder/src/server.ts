import { spawn, spawnSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import type { Server } from "./adapter";

/**
 * Starts the agent's private server (`serve_argv`) and reads where it listens from its output:
 * `... listening on http://host:port`, and `server password <pw>` when the server made its own password. The holder
 * sets `OPENCODE_SERVER_PASSWORD`; opencode 1 and 2 take it and print no password.
 */
export async function startServer(
  argv: string[],
  cwd: string,
  env: Record<string, string> | undefined,
  printsPassword: boolean,
  timeoutMs = 60_000,
  graceMs = 1500,
): Promise<Server> {
  if (!argv.length) {
    throw new Error("launch.serve_argv is empty");
  }
  const password = randomBytes(24).toString("base64url");
  const child = spawn(argv[0], argv.slice(1), {
    cwd,
    env: { ...process.env, ...env, OPENCODE_SERVER_PASSWORD: password },
    stdio: ["ignore", "pipe", "pipe"],
    windowsHide: true,
  });

  let tail = "";
  const exited = new Promise<{ code: number | null; tail: string }>((resolve) => {
    child.on("exit", (code) => resolve({ code, tail: tail.trim().split("\n").slice(-20).join("\n") }));
    child.on("error", (e) => {
      tail += `\n${String(e)}`;
      resolve({ code: -1, tail: tail.trim() });
    });
  });

  return new Promise<Server>((resolve, reject) => {
    let url: string | null = null;
    let printed: string | null = null;
    let buffer = "";
    let grace: ReturnType<typeof setTimeout> | null = null;
    let settled = false;
    const done = (force = false) => {
      if (!url || settled) {
        return;
      }
      if (printsPassword && !printed && !force) {
        // a server that takes OPENCODE_SERVER_PASSWORD prints none; one that makes its own prints it right after the url
        grace ??= setTimeout(() => done(true), graceMs);
        return;
      }
      settled = true;
      clearTimeout(timer);
      if (grace) {
        clearTimeout(grace);
      }
      resolve({
        url,
        password: printed ?? password,
        pid: child.pid ?? 0,
        exited,
        kill: () => killTree(child.pid ?? 0),
      });
    };
    const onData = (chunk: Buffer) => {
      const text = chunk.toString("utf8");
      tail = (tail + text).slice(-8000);
      buffer += text;
      let nl = buffer.indexOf("\n");
      while (nl >= 0) {
        const line = buffer.slice(0, nl).trim();
        buffer = buffer.slice(nl + 1);
        const listening = /listening on (https?:\/\/\S+)/.exec(line);
        if (listening) {
          url = listening[1].replace(/\/+$/, "");
        }
        const pw = /^server password (\S+)/.exec(line);
        if (pw) {
          printed = pw[1];
        }
        nl = buffer.indexOf("\n");
      }
      done();
    };
    child.stdout?.on("data", onData);
    child.stderr?.on("data", onData);
    const timer = setTimeout(() => {
      killTree(child.pid ?? 0);
      reject(new Error(`the agent server did not start in ${timeoutMs / 1000} s: ${tail.trim().slice(-500)}`));
    }, timeoutMs);
    void exited.then(({ code, tail: last }) => {
      clearTimeout(timer);
      reject(new Error(`the agent server exited (code ${code}) before it listened: ${last.slice(-500)}`));
    });
  });
}

/** Ends a process and its children. */
export function killTree(pid: number): void {
  if (!pid) {
    return;
  }
  if (process.platform === "win32") {
    spawnSync("taskkill", ["/pid", String(pid), "/T", "/F"], { stdio: "ignore", windowsHide: true });
    return;
  }
  try {
    process.kill(pid, "SIGTERM");
  } catch {
    // already gone
  }
}
