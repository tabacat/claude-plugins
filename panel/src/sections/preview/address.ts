// Which address the preview may show: only the origin of a process of the task, with any path. The frame gets it on `localhost`:
// the panel itself is on 127.0.0.1, so the page inside is another origin and another site.
import type { ServeProcess } from "../../lib/types.ts";

const LOCAL = ["localhost", "127.0.0.1"];

/** The address of the page of the process without a path of the user, or null: there is nothing to show. */
function rootOf({ url, port }: ServeProcess): URL | null {
  const own = url && URL.canParse(url) ? new URL(url) : null;
  if (own?.protocol === "http:" && LOCAL.includes(own.hostname)) {
    own.hostname = "localhost";
    own.username = own.password = "";
    return own;
  }
  return port ? new URL(`http://localhost:${port}/`) : null;
}

export const canShow = (process: ServeProcess): boolean => rootOf(process) !== null;

/** `path` on the origin of the process. A path that leads to another origin gives the page of the process itself. */
export function addressOf(process: ServeProcess, path: string): string {
  const root = rootOf(process);
  if (!root) return "";
  const url = path && URL.canParse(path, root.href) ? new URL(path, root) : root;
  return url.origin === root.origin ? url.href : root.href;
}

/** The running process that a link leads to, and the path in it. */
export function findLink(processes: ServeProcess[], href: string): { name: string; path: string } | null {
  if (!URL.canParse(href)) return null;
  const url = new URL(href);
  if (url.protocol !== "http:" || !LOCAL.includes(url.hostname)) return null;
  const process = processes.find((one) => one.alive && rootOf(one)?.port === url.port);
  return process ? { name: process.name, path: url.pathname + url.search + url.hash } : null;
}

/** The process that the user chose; without a choice, `preview`, else the first one that runs. */
export function pick(processes: ServeProcess[], chosen: string | undefined): ServeProcess | undefined {
  return processes.find((one) => one.name === chosen) ?? processes.find((one) => one.name === "preview")
    ?? processes.find((one) => one.alive) ?? processes[0];
}

/** The page of the own window. */
export function windowAddress({ project, task, name, path }: { project: string; task: string; name: string; path: string }): string {
  const query = new URLSearchParams({ project, task });
  if (name) query.set("name", name);
  if (path) query.set("path", path);
  return `/preview?${query}`;
}
