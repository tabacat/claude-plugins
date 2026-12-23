// The panel and the own windows of the preview talk through a channel of the browser. Every message names the project and the task.
import type { Channel, Connections } from "../../lib/connections.ts";

export type Message = { project: string; task: string } & (
  /** Panel → window: are you there? And: show this process and path, and come to the front. The window answers `here`. */
  | { type: "ping" }
  | { type: "show"; name?: string; path?: string }
  /** Window → panel: it is open, also right after it loads; it closes. */
  | { type: "here" }
  | { type: "gone" }
);

const TYPES = ["ping", "show", "here", "gone"];
const text = (value: unknown): boolean => value === undefined || typeof value === "string";

function isMessage(data: unknown): data is Message {
  const { project, task, type, name, path } = (data ?? {}) as Record<string, unknown>;
  return typeof project === "string" && typeof task === "string" && TYPES.includes(type as string) && text(name) && text(path);
}

export function openChannel(connections: Connections, onmessage: (message: Message) => void): Channel & { post(message: Message): void } {
  return connections.channel("aiflow-preview", (data) => {
    if (isMessage(data)) onmessage(data);
  });
}
