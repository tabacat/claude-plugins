import { closeSync, mkdirSync, openSync, readFileSync, statSync, unlinkSync, writeSync } from "node:fs";
import { dirname } from "node:path";

/** Windows answers with one of these while another process has the file open, or while its deletion is not over. */
const InUseCodes = ["EPERM", "EBUSY", "EACCES"];
const InUseTries = 40;
const InUsePauseMs = 50;

const codeOf = (e: unknown) => (e as NodeJS.ErrnoException).code ?? "";

/** Runs a file operation again while the file is in use, for up to 2 s; any other error goes up at once. */
export function whileInUse<T>(run: () => T): T {
  for (let i = 1; ; i++) {
    try {
      return run();
    } catch (e) {
      if (i >= InUseTries || !InUseCodes.includes(codeOf(e))) {
        throw e;
      }
      Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, InUsePauseMs);
    }
  }
}

/** Deletes the file, also when it is in use for a moment; a missing file is fine. */
function remove(path: string): void {
  try {
    whileInUse(() => unlinkSync(path));
  } catch (e) {
    if (codeOf(e) !== "ENOENT") {
      throw e;
    }
  }
}

/**
 * A lock between processes, the same protocol as the service's FileLock: the file is created exclusively with
 * `{"pid", "at"}`. A file without a body that is younger than 6 s is being written; a file whose owner is dead is
 * taken over; otherwise wait and try again until the time is up.
 */
export async function withLock<T>(path: string, body: () => T, waitSeconds = 30): Promise<T> {
  if (!(await acquire(path, waitSeconds))) {
    throw new Error(`lock busy: ${path}`);
  }
  try {
    return body();
  } finally {
    try {
      remove(path);
    } catch (e) {
      process.stderr.write(`lock ${path}: ${String(e)}\n`); // the change itself is written
    }
  }
}

export async function acquire(path: string, waitSeconds: number): Promise<boolean> {
  const started = Date.now();
  mkdirSync(dirname(path), { recursive: true });
  for (;;) {
    let fd: number | null = null;
    try {
      fd = whileInUse(() => openSync(path, "wx"));
    } catch (e) {
      if (codeOf(e) !== "EEXIST") {
        throw e;
      }
    }
    if (fd !== null) {
      try {
        writeSync(fd, JSON.stringify({ pid: process.pid, at: new Date().toISOString() }));
      } finally {
        closeSync(fd);
      }
      return true;
    }

    const owner = readOwner(path);
    if (owner === undefined && ageSeconds(path) < 6) {
      await sleep(200);
      continue;
    }
    if (!alive(owner ?? 0)) {
      remove(path);
      continue;
    }
    if ((Date.now() - started) / 1000 >= waitSeconds) {
      return false;
    }
    await sleep(200);
  }
}

function readOwner(path: string): number | undefined {
  try {
    const text = whileInUse(() => readFileSync(path, "utf8")).trim();
    if (!text) {
      return undefined;
    }
    const pid = Number(JSON.parse(text).pid);
    return Number.isFinite(pid) ? pid : 0;
  } catch {
    return undefined;
  }
}

function ageSeconds(path: string): number {
  try {
    return (Date.now() - statSync(path).mtimeMs) / 1000;
  } catch {
    return 1e9;
  }
}

/** Whether a process with this pid runs. */
export function alive(pid: number): boolean {
  if (!pid || pid <= 0) {
    return false;
  }
  try {
    process.kill(pid, 0);
    return true;
  } catch (e) {
    return (e as NodeJS.ErrnoException).code === "EPERM";
  }
}

export const sleep = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));
