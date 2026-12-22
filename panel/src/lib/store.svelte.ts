// The state of the backend: polling, the quick signal of /api/wait and what to show without a connection.
import { ApiError, isSilent, type Api } from "./api.ts";
import { lang, setLang, toLang } from "./lang.svelte.ts";
import { writeText } from "./storage.ts";
import type { Mode, PanelState } from "./types.ts";

const POLL_MS = 5_000;
const HIDDEN_POLL_MS = 15_000;
const SESSIONS_MS = 1_000;
const WAIT_RETRY_MS = 5_000;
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
  /** When the next poll asks. */
  nextAt = $state(0);

  /** Ends when the first request has an answer or has failed. */
  first: Promise<void> = Promise.resolve();

  readonly #api: Api;
  readonly #mode: Mode;
  readonly #listeners = new Set<(now: PanelState, before: PanelState | null) => void>();
  #asked = 0;
  #answered = 0;
  #lastTry = 0;

  constructor(api: Api, mode: Mode) {
    this.#api = api;
    this.#mode = mode;
  }

  /** `listener` runs after each new snapshot. */
  subscribe(listener: (now: PanelState, before: PanelState | null) => void): () => void {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  readonly load = async (): Promise<void> => {
    // Requests overlap (the poll, /api/wait, focus, actions): an answer older than one that already came is dropped.
    const n = ++this.#asked;
    const late = () => {
      if (n < this.#answered) return true;
      this.#answered = n;
      return false;
    };
    this.#lastTry = Date.now();
    this.#plan();
    try {
      const now = await this.#api.state();
      if (late()) return;
      const before = this.state;
      if (now.lang && toLang(now.lang) !== lang()) {
        setLang(toLang(now.lang)); // changed here, in another window or by a command
        writeText("aiflow.lang", lang());
      }
      this.trouble = null;
      this.dataAt = Date.now();
      this.state = now;
      for (const listener of this.#listeners) listener(now, before);
    } catch (error) {
      if (isSilent(error) || late()) return;
      this.trouble = { message: error instanceof ApiError ? error.message : null };
    }
  };

  readonly #plan = (): void => {
    this.nextAt = this.#lastTry + (document.hidden ? HIDDEN_POLL_MS : POLL_MS);
  };

  /** Asks for the state now and from then on, until the returned function stops it. */
  start(): () => void {
    const stop = new AbortController();
    const { signal } = stop;
    this.first = this.load();
    const poll = setInterval(() => {
      if (!document.hidden || Date.now() - this.#lastTry >= HIDDEN_POLL_MS) void this.load();
    }, POLL_MS);
    signal.addEventListener("abort", () => clearInterval(poll));

    // The backend reads the sessions of a project in the background: ask again soon.
    let soon: ReturnType<typeof setTimeout> | undefined;
    const unsubscribe = this.subscribe((now) => {
      clearTimeout(soon);
      if (now.projects.some((project) => project.sessions_loading)) soon = setTimeout(this.load, SESSIONS_MS);
    });
    signal.addEventListener("abort", () => {
      clearTimeout(soon);
      unsubscribe();
    });

    document.addEventListener("visibilitychange", () => (document.hidden ? this.#plan() : void this.load()), { signal });
    window.addEventListener("focus", () => { if (Date.now() - this.#lastTry > FOCUS_MS) void this.load(); }, { signal });
    if (this.#mode === "local") void this.#follow(signal);
    return () => stop.abort();
  }

  /** The service answers /api/wait as soon as the queue changes; the poll stays as the fallback. */
  async #follow(signal: AbortSignal): Promise<void> {
    let gen: number | null = null;
    while (!signal.aborted) {
      try {
        const now = await this.#api.wait(gen, signal);
        if (gen !== null && now !== gen) void this.load();
        gen = now;
      } catch {
        gen = null; // the service restarts: its count starts again
        await new Promise<void>((resolve) => {
          const timer = setTimeout(resolve, WAIT_RETRY_MS);
          signal.addEventListener("abort", () => { clearTimeout(timer); resolve(); }, { once: true });
        });
      }
    }
  }
}
