// The pages of the processes in their frames. The place next to the chat and the own window show them the same way: `target` says what
// is on screen now, and a page that went off the screen stays loaded.
import { untrack } from "svelte";
import type { Panel } from "../../lib/panel.svelte.ts";
import { findTask } from "../../lib/tasks.ts";
import type { ServeProcess } from "../../lib/types.ts";
import { addressOf, canShow, pick } from "./address.ts";

const ASK_MS = 1000;

export interface Target {
  project: string;
  task: string;
  /** The process on screen. It stays also when it is gone from the task; without a name the best one of the task shows. */
  name?: string | undefined;
}

export type PreviewStatus = "ready" | "starting" | "stopped";

/** The page of one process of a task. */
export class Page {
  readonly project: string;
  readonly task: string;
  readonly name: string;
  readonly key: string;
  /** The last address that the panel gave to the page: where the user went inside it nobody outside sees. */
  path: string;
  /** What the frame loads. It stays when the process goes. */
  src = $state("");
  /** Each new number loads the frame again. */
  loads = $state(0);
  /** The start of the process that has answered: after a restart the page loads again. */
  answered = $state<string | null>(null);

  constructor(project: string, task: string, name: string, path: string) {
    this.project = project;
    this.task = task;
    this.name = name;
    this.path = $state(path);
    this.key = JSON.stringify([project, task, name]);
  }
}

/** A process without a time of its start still differs from one that has not answered. */
const startOf = (process: ServeProcess): string => process.at ?? "unknown";

export class PreviewView {
  readonly panel: Panel;
  readonly #target: () => Target | null;
  #path: string;
  pages = $state.raw<Page[]>([]);
  #hidden = $state(document.hidden);

  /** The processes of the task on screen that have a page. */
  readonly processes = $derived.by((): ServeProcess[] => {
    const target = this.#target();
    return target ? this.processesOf(target.project, target.task) : [];
  });
  /** The page on screen. */
  readonly page = $derived.by((): Page | null => {
    const target = this.#target();
    const name = target && (target.name ?? pick(this.processes, undefined)?.name);
    return target && name ? this.pageOf(target.project, target.task, name) : null;
  });
  readonly #process = $derived(this.processes.find((one) => one.name === this.page?.name));
  readonly status = $derived.by((): PreviewStatus => {
    const process = this.#process;
    if (!this.panel.store.state) return "starting"; // the window of the preview has just opened
    if (!process?.alive) return "stopped";
    return this.page?.answered === startOf(process) ? "ready" : "starting";
  });
  /** For the bar and its link: the address that a press on "Reload" loads. */
  readonly address = $derived(this.page ? (this.#process ? addressOf(this.#process, this.page.path) : this.page.src) : "");
  /** What the switch of the processes offers: those that run, and the one on screen in any case. */
  readonly names = $derived.by((): string[] => {
    const shown = this.page?.name;
    const names = this.processes.filter((one) => one.alive || one.name === shown).map((one) => one.name);
    return shown && !names.includes(shown) ? [shown, ...names] : names;
  });

  /** `path`: the address of the first page, for a window that opens at it. */
  constructor(panel: Panel, target: () => Target | null, path = "") {
    this.panel = panel;
    this.#target = target;
    this.#path = path;
  }

  processesOf(project: string, task: string): ServeProcess[] {
    return (findTask(this.panel.store.state, project, task)?.serve ?? []).filter(canShow);
  }

  /** The same object for the same process, for as long as the panel is open. */
  readonly #known = new Map<string, Page>();
  pageOf(project: string, task: string, name: string): Page {
    const key = JSON.stringify([project, task, name]);
    let page = this.#known.get(key);
    if (!page) {
      this.#known.set(key, (page = new Page(project, task, name, this.#path)));
      this.#path = "";
    }
    return page;
  }

  /** The user gives the page a new address. Without a path: the last one again. */
  load(page: Page, path = page.path): void {
    page.path = path;
    const process = this.processesOf(page.project, page.task).find((one) => one.name === page.name);
    if (!process || page.answered === null) return; // it loads when the process answers
    page.src = addressOf(process, path);
    page.loads++;
  }

  start(): () => void {
    const seen = () => { this.#hidden = document.hidden; };
    document.addEventListener("visibilitychange", seen);
    const stop = $effect.root(() => {
      $effect(() => {
        const { page } = this;
        if (page && !untrack(() => this.pages).includes(page)) this.pages = [...untrack(() => this.pages), page];
      });
      // Only a page on screen asks: once a second until the process answers.
      const start = $derived(this.#process && startOf(this.#process));
      $effect(() => {
        const { page, status } = this;
        if (page && start && status === "starting" && !this.#hidden) return this.#wait(page, start);
        return undefined;
      });
    });
    return () => {
      document.removeEventListener("visibilitychange", seen);
      stop();
    };
  }

  #wait(page: Page, start: string): () => void {
    let timer: ReturnType<typeof setTimeout> | undefined;
    let over = false;
    const ask = async () => {
      const { project, task: id, name } = page;
      const ready = await this.panel.api.action({ action: "serve_ready", project, id, name }).then((answer) => !!answer.ready, () => false);
      if (over) return;
      if (!ready) timer = setTimeout(ask, ASK_MS);
      else {
        page.answered = start;
        this.load(page);
      }
    };
    void ask();
    return () => {
      over = true;
      clearTimeout(timer);
    };
  }
}
