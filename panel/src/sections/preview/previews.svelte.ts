// The preview in the place of the board, next to the chat: when it opens and closes, what it shows, and which tasks have it in a window
// of their own. It never opens without the user: a press, the chat of the designer or a link in the chat.
import { SvelteMap, SvelteSet } from "svelte/reactivity";
import { toast } from "../../kit/toast.svelte.ts";
import type { Channel } from "../../lib/connections.ts";
import { T } from "../../lib/lang.svelte.ts";
import { perPanel, type Panel } from "../../lib/panel.svelte.ts";
import { readJson, writeJson } from "../../lib/storage.ts";
import { isClosed } from "../../lib/tasks.ts";
import type { PanelState } from "../../lib/types.ts";
import { PREVIEW_BESIDE, WIDE } from "../../lib/ui.svelte.ts";
import { getConsoles, type Consoles, type Tab } from "../console/index.ts";
import { findLink, pick, windowAddress } from "./address.ts";
import { openChannel, type Message } from "./channel.ts";
import { PreviewView, type Page } from "./view.svelte.ts";

const KEY = "aiflow.preview";
const ANSWER_MS = 500;

/** What the user chose for a task. */
interface Choice {
  project: string;
  task: string;
  /** False: the user collapsed the preview, and the chat of the designer does not open it again. Without a value it is only not open. */
  open?: boolean;
  /** The process. */
  name?: string;
}

interface Place {
  name?: string | undefined;
  path?: string | undefined;
}

interface Question {
  here: Promise<boolean>;
  end: (here: boolean) => void;
  timer?: ReturnType<typeof setTimeout>;
}

function readChoices(): Choice[] {
  const saved = readJson(KEY);
  if (!Array.isArray(saved)) return [];
  return saved.filter((one) => typeof one?.project === "string" && typeof one.task === "string").map(({ project, task, open, name }) =>
    ({ project, task, ...(typeof open === "boolean" && { open }), ...(typeof name === "string" && { name }) }));
}

const keyOf = (project: string, task: string): string => JSON.stringify([project, task]);

export class Previews {
  readonly panel: Panel;
  readonly view: PreviewView;
  readonly #consoles: Consoles;
  #choices = $state<Choice[]>(readChoices());
  /** The process that the open preview of a task shows: when it ends or goes from the task, another one must not take its place. */
  readonly #current = new SvelteMap<string, string>();
  /** The tasks whose preview is in a window of its own. */
  readonly #out = new SvelteSet<string>();
  /** The windows that this page opened: the browser lets only their opener bring them to the front. */
  readonly #opened = new Map<string, Window>();
  /** The questions to these windows without an answer yet: one for each task, however many times the user pressed. */
  readonly #waiting = new Map<string, Question>();
  #channel: Channel | null = null;
  #known = false;

  /** The task whose tab is the active one: of several on screen the preview follows this one. */
  readonly #tab = $derived.by((): Tab | null => {
    const { active } = this.#consoles;
    return active?.task ? active : null;
  });
  readonly shown = $derived.by((): Choice | null => {
    if (!this.#tab || this.panel.ui.expanded) return null;
    const choice = this.#choiceOf(this.#tab.project, this.#tab.task!);
    return choice?.open ? choice : null;
  });
  /** The frames that stay loaded: of the tabs whose preview is open. */
  readonly pages = $derived.by((): Page[] => {
    const { tabs } = this.#consoles;
    return this.view.pages.filter((page) =>
      this.#choiceOf(page.project, page.task)?.open && tabs.some((tab) => tab.project === page.project && tab.task === page.task));
  });

  constructor(panel: Panel) {
    this.panel = panel;
    this.#consoles = getConsoles(panel);
    this.view = new PreviewView(panel, () => {
      const { shown } = this;
      return shown && { ...shown, name: this.#current.get(keyOf(shown.project, shown.task)) ?? shown.name };
    });
    panel.ui.previewShown = () => this.shown !== null;
    panel.ui.leavePreview = () => this.leave();
  }

  start(): () => void {
    const { store, ui, connections } = this.panel;
    this.#channel = openChannel(connections, (message) => this.#receive(message));
    const stops = [
      this.view.start(),
      store.subscribe((state) => this.#follow(state)),
      $effect.root(() => {
        // The column stands beside the preview in a window where the board has only a drawer: it must stay on screen when the preview goes.
        $effect(() => {
          if (ui.preview && ui.width >= PREVIEW_BESIDE && ui.width < WIDE) ui.drawer = true;
        });
      }),
    ];
    if (store.state) this.#follow(store.state);
    return () => {
      for (const stop of stops) stop();
      this.#channel?.close();
      this.#channel = null;
    };
  }

  // ---------- the choices ----------

  #choiceOf = (project: string, task: string): Choice | undefined => this.#choices.find((one) => one.project === project && one.task === task);

  #choose(project: string, task: string, change: { open?: boolean | undefined; name?: string | undefined }): void {
    const { open, name } = { ...this.#choiceOf(project, task), ...change };
    const rest = this.#choices.filter((one) => one.project !== project || one.task !== task);
    this.#setChoices([...rest, { project, task, ...(open !== undefined && { open }), ...(name !== undefined && { name }) }]);
  }

  #setChoices(choices: Choice[]): void {
    this.#choices = choices;
    writeJson(KEY, choices);
  }

  /** A new state: the choices of the tasks that are gone go too. With the first one the windows of an earlier page answer. */
  #follow(state: PanelState): void {
    const kept = this.#choices.filter(({ project: key, task }) => {
      const project = state.projects.find((one) => one.key === key);
      return project && (!!project.error || project.tasks?.some((one) => one.id === task));
    });
    if (kept.length < this.#choices.length) this.#setChoices(kept);
    if (this.#known) return;
    this.#known = true;
    // A preview that was open comes back only while its process runs: a "stopped" page is no news after a load.
    for (const { project, task, open, name } of kept) {
      if (!open) continue;
      const process = pick(this.view.processesOf(project, task), name);
      if (process?.alive && (!name || process.name === name)) this.#current.set(keyOf(project, task), process.name);
      else this.#choose(project, task, { open: undefined });
    }
    for (const project of state.projects) {
      for (const task of project.tasks ?? []) if (!isClosed(task)) this.#channel?.post({ type: "ping", project: project.key, task: task.id });
    }
  }

  // ---------- what the user does ----------

  #runs = (project: string, task: string): boolean => this.view.processesOf(project, task).some((one) => one.alive);

  /** The header of the tab has the button. */
  has(tab: Tab): boolean {
    return !!tab.task && !this.panel.server && (this.#runs(tab.project, tab.task) || this.isShown(tab));
  }

  isShown(tab: Tab): boolean {
    return this.shown?.project === tab.project && this.shown.task === tab.task;
  }

  toggle(tab: Tab): void {
    if (this.isShown(tab)) this.collapse();
    else void this.show(tab.project, tab.task!);
  }

  /** The user opened or picked the tab of a task: the preview that was open comes back, and the designer shows the running one. */
  picked(tab: Tab): void {
    if (!tab.task || this.panel.server) return;
    const open = this.#choiceOf(tab.project, tab.task)?.open;
    const offers = (tab.item?.role ?? tab.role) === "designer" && open === undefined && !this.#out.has(keyOf(tab.project, tab.task)) && this.#runs(tab.project, tab.task);
    if (open && this.#current.has(keyOf(tab.project, tab.task))) this.panel.ui.expanded = null; // with the process that it had
    else if (open || offers) this.#open(tab.project, tab.task, {});
  }

  /** Opens the preview, or tells its own window to show this. The tab of the task can be one of several on screen: it becomes the active one. */
  async show(project: string, task: string, place: Place = {}): Promise<void> {
    const tab = this.#consoles.tabs.find((one) => one.project === project && one.task === task);
    if (tab) this.#consoles.activate(tab);
    if (await this.#showOut(project, task, place)) return;
    this.#open(project, task, place);
    const { ui } = this.panel;
    if (!ui.beside) ui.drawer = false; // the preview takes the page
  }

  #open(project: string, task: string, { name, path }: Place): void {
    const chosen = name ?? this.#choiceOf(project, task)?.name;
    const process = pick(this.view.processesOf(project, task), chosen);
    this.panel.ui.expanded = null;
    if (process) this.#current.set(keyOf(project, task), process.name);
    else this.#current.delete(keyOf(project, task));
    // A chosen process that is gone gives its place also in the saved choice: else the next load would look for it.
    this.#choose(project, task, { open: true, name: chosen && (process?.name ?? chosen) });
    if (process && path !== undefined) this.view.load(this.view.pageOf(project, task, process.name), path);
  }

  pickProcess(name: string): void {
    if (!this.shown) return;
    const { project, task } = this.shown;
    this.#current.set(keyOf(project, task), name);
    this.#choose(project, task, { name });
  }

  /** The user does not want it: the chat of the designer does not open it again. */
  collapse(): void {
    if (this.shown) this.#choose(this.shown.project, this.shown.task, { open: false });
  }

  /** The place is needed for something else. */
  leave(): void {
    if (this.shown) this.#choose(this.shown.project, this.shown.task, { open: undefined });
  }

  /** A link in the chat of a task. False: it is not an address of a process of the task. */
  openLink(project: string, task: string, href: string): boolean {
    const link = findLink(this.view.processesOf(project, task), href);
    if (link) void this.show(project, task, link);
    return !!link;
  }

  // ---------- the own window ----------

  tearOff(width: number, height: number): void {
    const { shown, view: { page } } = this;
    if (!shown || !page) return;
    const { project, task } = shown;
    const key = keyOf(project, task);
    const size = `popup,width=${Math.max(480, width || 1100)},height=${Math.max(360, height || 760)}`;
    const opened = window.open(windowAddress(page), `aiflow-preview-${key}`, size);
    if (!opened) return toast(T("Окно не открылось: браузер не разрешил всплывающее окно", "The window did not open: the browser blocked the popup"));
    this.#opened.set(key, opened);
    this.#out.add(key);
    this.leave();
  }

  /** The window of the task shows it. False: there is none; one that does not answer has gone. */
  async #showOut(project: string, task: string, { name, path }: Place): Promise<boolean> {
    const key = keyOf(project, task);
    if (!this.#out.has(key)) return false;
    this.#opened.get(key)?.focus();
    const { here } = this.#ask(key);
    this.#channel?.post({ type: "show", project, task, ...(name && { name }), ...(path !== undefined && { path }) });
    return here;
  }

  /** A second press before the answer waits together with the first one, and the window gets the whole time again. */
  #ask(key: string): Question {
    let question = this.#waiting.get(key);
    if (!question) {
      let end: Question["end"] = () => undefined;
      const here = new Promise<boolean>((resolve) => (end = resolve));
      this.#waiting.set(key, (question = { here, end }));
    }
    clearTimeout(question.timer);
    question.timer = setTimeout(() => {
      this.#out.delete(key);
      this.#answer(key, false);
    }, ANSWER_MS);
    return question;
  }

  #answer(key: string, here: boolean): void {
    const question = this.#waiting.get(key);
    clearTimeout(question?.timer);
    this.#waiting.delete(key);
    question?.end(here);
  }

  #receive({ type, project, task }: Message): void {
    const key = keyOf(project, task);
    if (type === "gone") {
      this.#out.delete(key);
      this.#opened.delete(key);
    } else if (type === "here") {
      this.#out.add(key);
      this.#answer(key, true);
    }
  }
}

export const getPreviews = perPanel((panel) => new Previews(panel));
