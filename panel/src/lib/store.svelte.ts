// The state of the backend and what to show without a connection. The service of the local panel pushes it through the socket of the
// page (live.ts); the server is polled.
import { ApiError, isSilent, type Api } from "./api.ts";
import { lang, setLang, toLang } from "./lang.svelte.ts";
import type { Live } from "./live.ts";
import { writeText } from "./storage.ts";
import type { PanelState } from "./types.ts";

const POLL_MS = 5_000;
const HIDDEN_POLL_MS = 15_000;
const SESSIONS_MS = 1_000;
const FOCUS_MS = 1_000;

export interface Trouble {
  /** What the backend said; null when it did not answer at all. */
  message: string | null;
}

export class Store {
  /** The last good snapshot. Replaced as a whole, so its parts are not reactive. */
  state = $state.raw<PanelState | null>(null);
  /** Why the last request failed; the snapshot is then an old one. */
  trouble = $state.raw<Trouble | null>(null);
  /** When the snapshot came. */
  dataAt = $state(0);
  /** When the next state or the next attempt to get one is due. */
  nextAt = $state(0);

  /** Ends when the first request has an answer or has failed. */
  first: Promise<void> = Promise.resolve();

  readonly #api: Api;
  readonly #live: Live | null;
  readonly #listeners = new Set<(now: PanelState, before: PanelState | null) => void>();
  /** The request in flight, and the one that follows it. */
  #running: Promise<void> | null = null;
  #next: Promise<void> | null = null;
  #lastTry = 0;

  constructor(api: Api, live: Live | null) {
    this.#api = api;
    this.#live = live;
    if (live) live.board = { state: this.#take, failed: this.#fail, next: (at) => { this.nextAt = at; } };
  }

  /** `listener` runs after each new snapshot. */
  subscribe(listener: (now: PanelState, before: PanelState | null) => void): () => void {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  /**
   * Gets a snapshot that was asked for after this call. It does not reject: a failure goes to `trouble`. On the server at
   * most one request is in flight, and the calls during it share the one that follows; the service joins them itself.
   */
  readonly load = (): Promise<void> => {
    if (this.#live) {
      this.#lastTry = Date.now();
      return this.#live.load();
    }
    if (this.#next) return this.#next;
    if (!this.#running) return this.#run();
    return (this.#next = this.#running.then(() => {
      this.#next = null;
      return this.#run();
    }));
  };

  #run(): Promise<void> {
    const request = this.#ask().finally(() => { this.#running = null; });
    this.#running = request;
    return request;
  }

  async #ask(): Promise<void> {
    this.#lastTry = Date.now();
    this.#plan();
    try {
      this.#take(await this.#api.state());
    } catch (error) {
      if (!isSilent(error)) this.#fail(error instanceof ApiError ? error.message : null);
    }
  }

  readonly #take = (now: PanelState): void => {
    const before = this.state;
    if (now.lang && toLang(now.lang) !== lang()) {
      setLang(toLang(now.lang)); // changed here, in another window or by a command
      writeText("aiflow.lang", lang());
    }
    this.trouble = null;
    this.dataAt = Date.now();
    if (this.#live) this.#lastTry = this.dataAt;
    this.state = now;
    for (const listener of this.#listeners) listener(now, before);
  };

  readonly #fail = (message: string | null): void => {
    this.trouble = { message };
  };

  readonly #plan = (): void => {
    this.nextAt = this.#lastTry + (document.hidden ? HIDDEN_POLL_MS : POLL_MS);
  };

  /** Asks for the state now and from then on, until the returned function stops it. */
  start(): () => void {
    const stop = new AbortController();
    const { signal } = stop;
    this.first = this.load();
    window.addEventListener("focus", () => { if (Date.now() - this.#lastTry > FOCUS_MS) void this.load(); }, { signal });
    const live = this.#live;
    if (live) {
      document.addEventListener("visibilitychange", () => {
        if (!document.hidden) this.#lastTry = Date.now(); // the service builds a state for a page that is shown again
        live.show();
      }, { signal });
      signal.addEventListener("abort", () => live.stop());
    } else this.#poll(signal);
    return () => stop.abort();
  }

  #poll(signal: AbortSignal): void {
    const poll = setInterval(() => {
      if (!document.hidden || Date.now() - this.#lastTry >= HIDDEN_POLL_MS) void this.load();
    }, POLL_MS);
    // The backend reads the sessions of a project in the background: ask again soon.
    let soon: ReturnType<typeof setTimeout> | undefined;
    const unsubscribe = this.subscribe((now) => {
      clearTimeout(soon);
      if (now.projects.some((project) => project.sessions_loading)) soon = setTimeout(this.load, SESSIONS_MS);
    });
    document.addEventListener("visibilitychange", () => (document.hidden ? this.#plan() : void this.load()), { signal });
    signal.addEventListener("abort", () => {
      clearInterval(poll);
      clearTimeout(soon);
      unsubscribe();
    });
  }
}
