import { spawn } from "node:child_process";
import { killTree } from "./server";

// how long `exited` waits for the pipes after the process ended
const drainMs = 2000;

/** A running agent process that talks JSON lines over stdio. */
export interface StdioProcess {
  pid: number;
  /** Resolves with the exit code and the end of stderr when the process ends. */
  exited: Promise<{ code: number | null; tail: string }>;
  /** Writes one line to stdin; false when stdin is closed. */
  write(line: string): boolean;
  /** Closes stdin: an agent that reads its messages from stdin ends by itself. */
  endInput(): void;
  /** Ends the process and its children. */
  kill(): void;
  /** The last lines of stderr. */
  tail(): string;
}

/**
 * Starts `argv` with piped stdio: calls `onLine` with each stdout line and `onError` with each stderr line. A program
 * that cannot start resolves `exited` with code -1 and the error in the tail.
 */
export function startProcess(
  argv: string[],
  cwd: string,
  env: Record<string, string> | undefined,
  onLine: (line: string) => void,
  onError: (line: string) => void = () => {},
): StdioProcess {
  if (!argv.length) {
    throw new Error("launch.serve_argv is empty");
  }
  const child = spawn(argv[0], argv.slice(1), {
    cwd,
    env: { ...process.env, ...env },
    stdio: ["pipe", "pipe", "pipe"],
    windowsHide: true,
  });
  let errors = "";
  let inputOpen = true;
  const lines = (feed: (line: string) => void, keep: boolean) => {
    let buffer = "";
    return (chunk: Buffer) => {
      const text = chunk.toString("utf8");
      if (keep) {
        errors = (errors + text).slice(-8000);
      }
      buffer += text;
      let nl = buffer.indexOf("\n");
      while (nl >= 0) {
        const line = buffer.slice(0, nl).replace(/\r$/, "");
        buffer = buffer.slice(nl + 1);
        if (line.trim()) {
          feed(line);
        }
        nl = buffer.indexOf("\n");
      }
    };
  };
  child.stdout?.on("data", lines(onLine, false));
  child.stderr?.on("data", lines(onError, true));
  child.stdin?.on("error", () => {
    inputOpen = false; // the process is gone: a write after its end is no crash of the holder
  });
  const tail = () => errors.trim().split("\n").slice(-20).join("\n");
  const exited = new Promise<{ code: number | null; tail: string }>((resolve) => {
    let drain: ReturnType<typeof setTimeout> | undefined;
    const done = (code: number | null) => {
      inputOpen = false;
      clearTimeout(drain);
      resolve({ code, tail: tail() });
    };
    // `close` comes after stdout and stderr are read to their end, so the tail has the last words of the process; a
    // child of it that keeps the pipes open would hold `close` back, so `exit` resolves too after a short drain
    child.on("close", (code) => done(code));
    child.on("exit", (code) => {
      inputOpen = false;
      drain = setTimeout(() => done(code), drainMs);
      drain.unref?.();
    });
    child.on("error", (e) => {
      errors += `\n${String(e)}`;
      done(-1);
    });
  });
  return {
    pid: child.pid ?? 0,
    exited,
    write(line: string): boolean {
      if (!inputOpen || !child.stdin) {
        return false;
      }
      child.stdin.write(`${line}\n`);
      return true;
    },
    endInput() {
      if (inputOpen) {
        inputOpen = false;
        child.stdin?.end();
      }
    },
    kill: () => killTree(child.pid ?? 0),
    tail,
  };
}
