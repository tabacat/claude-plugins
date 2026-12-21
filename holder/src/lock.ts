import { closeSync, mkdirSync, openSync, readFileSync, statSync, unlinkSync, writeSync } from "node:fs";
import { dirname } from "node:path";

/**
 * A lock between processes, the same protocol as the service's FileLock: the file is created exclusively with
 * `{"pid", "at"}`. A file without a body that is younger than 6 s is being written; a file whose owner is dead is
 * taken over; otherwise wait 0.5 s and try again until the time is up.
 */
export async function withLock<T>(path: string, body: () => T, waitSeconds = 5): Promise<T> {
  if (!(await acquire(path, waitSeconds))) {
    throw new Error(`lock busy: ${path}`);
  }
  try {
    return body();
  } finally {
    try {
      unlinkSync(path);
    } catch {
      // already gone
    }
  }
}

export async function acquire(path: string, waitSeconds: number): Promise<boolean> {
  const started = Date.now();
  mkdirSync(dirname(path), { recursive: true });
  for (;;) {
    try {
      const fd = openSync(path, "wx");
      try {
        writeSync(fd, JSON.stringify({ pid: process.pid, at: new Date().toISOString() }));
      } finally {
        closeSync(fd);
      }
      return true;
    } catch (e) {
      if ((e as NodeJS.ErrnoException).code !== "EEXIST") {
        throw e;
      }
    }

    const owner = readOwner(path);
    if (owner === undefined && ageSeconds(path) < 6) {
      await sleep(200);
      continue;
    }
    if (!alive(owner ?? 0)) {
      try {
        unlinkSync(path);
      } catch {
        // another process took it over first
      }
      continue;
    }
    if ((Date.now() - started) / 1000 >= waitSeconds) {
      return false;
    }
    await sleep(500);
  }
}

function readOwner(path: string): number | undefined {
  try {
    const text = readFileSync(path, "utf8").trim();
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
