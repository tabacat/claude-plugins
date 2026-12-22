// Data of a page: loaded when the page shows, then once a minute while the user can see it.
import { untrack } from "svelte";
import { isSilent, type Api } from "./api.ts";

const EVERY_MS = 60_000;

export class Polled<D> {
  /** The last good answer. It stays while a new one loads and after an error. */
  data = $state.raw<D | null>(null);
  /** When `data` came. */
  at = $state(0);
  busy = $state(false);
  /** Why the last request failed. */
  error = $state<string | null>(null);

  readonly #api: Api;
  /** The number of the last request: only its answer counts. */
  #last = 0;
  #path = "";
  #askedAt = 0;

  /** Call it while a component starts. `path` is the request of the moment; null while the page is not shown. */
  constructor(api: Api, path: () => string | null) {
    this.#api = api;
    const now = $derived(path());
    $effect(() => {
      const request = now;
      return request === null ? undefined : untrack(() => this.#follow(request));
    });
  }

  #follow(path: string): () => void {
    let timer: ReturnType<typeof setTimeout> | undefined;
    this.#askedAt = 0;
    if (path !== this.#path) {
      this.#path = path;
      this.#last++; // the answer on its way is for the old choice
    }
    const run = () => {
      clearTimeout(timer);
      if (document.hidden) return; // `visible` goes on
      timer = setTimeout(run, EVERY_MS);
      this.#askedAt = Date.now();
      void this.#load(path);
    };
    const visible = () => {
      if (!document.hidden && Date.now() - this.#askedAt >= EVERY_MS) run();
    };
    document.addEventListener("visibilitychange", visible);
    run();
    return () => {
      clearTimeout(timer);
      document.removeEventListener("visibilitychange", visible);
    };
  }

  async #load(path: string): Promise<void> {
    const request = ++this.#last;
    this.busy = true;
    try {
      const data = await this.#api.get<D>(path);
      if (request !== this.#last) return;
      this.data = data;
      this.at = Date.now();
      this.error = null;
    } catch (error) {
      if (request === this.#last && !isSilent(error)) this.error = (error as Error).message;
    } finally {
      if (request === this.#last) this.busy = false;
    }
  }
}
