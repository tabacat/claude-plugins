// The diagnostic log of the consoles: lines wait here and go in one request to the service, which writes them to
// panel-console.log. The log is optional: a request that fails changes nothing on the page.
import type { Api } from "../../lib/api.ts";
import type { Tab } from "./tab.svelte.ts";

const FLUSH_MS = 2000;
const MAX = 200;

export type LogEvent =
  | "bind" | "ws_open" | "ws_close" | "exit" | "check" | "detach" | "tab_close" | "pick_ended" | "docked" | "revive" | "follow" | "restore";

export class ConsoleLog {
  readonly #api: Api;
  readonly #window: string;
  #lines: object[] = [];
  #timer: ReturnType<typeof setTimeout> | undefined;

  constructor(api: Api, terminal: string | null) {
    this.#api = api;
    this.#window = terminal ?? "panel";
  }

  add(ev: LogEvent, { key, project, task, sid, kind, state, conn, terminal }: Tab, more: object = {}): void {
    if (this.#lines.length >= MAX) this.#lines.shift();
    this.#lines.push({ ev, win: this.#window, tab: key, project, task, sid, kind, state, conn, terminal, ...more });
    this.#timer ??= setTimeout(() => this.flush(), FLUSH_MS);
  }

  /** `leaving`: the page closes. Only then, because a browser takes at most 64 KB in such requests. */
  flush(leaving = false): void {
    clearTimeout(this.#timer);
    this.#timer = undefined;
    if (!this.#lines.length) return;
    const lines = this.#lines;
    this.#lines = [];
    this.#api.send("POST", "/api/panel-log", { lines }, leaving);
  }
}
