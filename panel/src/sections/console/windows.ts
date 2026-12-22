// A terminal is either in a tab of the panel or in a window of its own, never in both. The panel and the windows talk through
// a channel of the browser; the old panel understands the same messages.
import type { Channel, Connections } from "../../lib/connections.ts";
import { readJson, writeJson } from "../../lib/storage.ts";
import type { ConsoleKind } from "../../lib/types.ts";

const OUT_KEY = "aiflow.consoles.out";
const ANSWER_MS = 500;

export type Message =
  /** Window → panel: take the console back. */
  | { type: "dock"; ref: string; terminal: string | null; project: string; task: string | null; kind: ConsoleKind; sid: string | null }
  /** Panel → window: it is in a tab now. */
  | { type: "docked"; ref: string; terminal: string | null }
  /** Panel → windows: who has this terminal? The window that has it answers `here`. */
  | { type: "ping" | "here"; terminal: string }
  /** Panel → window: come to the front. */
  | { type: "focus"; terminal: string };

/** The terminals in windows of their own. A window that crashed leaves its terminal here: ask it before you believe the list. */
export const movedOut = {
  list(): string[] {
    const saved = readJson(OUT_KEY);
    return Array.isArray(saved) ? saved.filter((id): id is string => typeof id === "string") : [];
  },
  set(ids: Iterable<string>): void {
    writeJson(OUT_KEY, [...new Set(ids)]);
  },
  add(id: string | null): void {
    if (id) this.set([...this.list(), id]);
  },
  drop(id: string | null): void {
    if (id) this.set(this.list().filter((other) => other !== id));
  },
};

export class Windows {
  readonly #channel: Channel;
  readonly #here = new Set<(terminal: string) => void>();

  constructor(connections: Connections, onmessage: (message: Message) => void) {
    this.#channel = connections.channel("aiflow-terminal", (data) => {
      const message = data as Message | null;
      if (!message?.type) return;
      if (message.type === "here") for (const listener of this.#here) listener(message.terminal);
      else onmessage(message);
    });
  }

  post(message: Message): void {
    this.#channel.post(message);
  }

  close(): void {
    this.#channel.close();
  }

  /** Which of these terminals have a window that answers. */
  async held(ids: string[]): Promise<Set<string>> {
    const held = new Set<string>();
    if (!ids.length) return held;
    const listener = (terminal: string) => void (ids.includes(terminal) && held.add(terminal));
    this.#here.add(listener);
    for (const terminal of ids) this.post({ type: "ping", terminal });
    await new Promise((resolve) => setTimeout(resolve, ANSWER_MS));
    this.#here.delete(listener);
    return held;
  }
}
