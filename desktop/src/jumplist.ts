// The jump list of the taskbar button (a right click on it): the projects that the user opens often and "Add project".
// Each item starts the shell again with an argument (./args). The panel says which projects there are and which one the
// user opened; the shell counts the openings in `<userData>\projects.json`.
import type { JumpListCategory, JumpListItem } from "electron";
import { isProjectKey, parseArgs } from "./args";

/** As many names as fit into the menu together with its tasks. */
export const MAX_ITEMS = 8;
const HOUR = 3600_000;
/** An opening is worth half as much after this time: a project that the user left gives way to the current ones. */
export const HALF_LIFE = 14 * 24 * HOUR;
const MAX_PROJECTS = 1000;
const MAX_NAME = 120;

export interface Project {
  key: string;
  name: string;
}

interface Opening {
  score: number;
  /** When it was counted the last time, ms. */
  at: number;
}

/** What `projects.json` holds. */
export interface Stored {
  /** The projects of the panel, the last changed first. */
  projects: Project[];
  openings: Record<string, Opening>;
  /** The keys that the user removed from the list: they stay out until the user opens the project again. */
  removed: string[];
}

export interface Texts {
  frequent: string;
  openChat: string;
  addProject: string;
}

export function texts(lang: string): Texts {
  return lang === "ru"
    ? { frequent: "Часто открываемые", openChat: "Открыть чат координатора", addProject: "Добавить проект" }
    : { frequent: "Frequent", openChat: "Open the coordinator chat", addProject: "Add project" };
}

/** The projects of a message of the page, or null when it is not a list. A bad entry is left out. */
export function parseProjects(value: unknown): Project[] | null {
  if (!Array.isArray(value)) return null;
  const projects = new Map<string, Project>();
  for (const item of value as unknown[]) {
    const { key, name } = (item ?? {}) as { key?: unknown; name?: unknown };
    if (!isProjectKey(key) || typeof name !== "string" || !name.trim() || projects.has(key)) continue;
    projects.set(key, { key, name: name.trim().slice(0, MAX_NAME) });
    if (projects.size === MAX_PROJECTS) break;
  }
  return [...projects.values()];
}

/** The content of `projects.json`; what is broken counts as empty. */
export function parseStored(text: string | undefined): Stored {
  let value: Record<string, unknown> = {};
  try {
    value = (JSON.parse(text ?? "") ?? {}) as Record<string, unknown>;
  } catch {
    // no file yet, or a broken one
  }
  const openings: Record<string, Opening> = {};
  for (const [key, opening] of Object.entries(value.openings ?? {})) {
    const { score, at } = (opening ?? {}) as { score?: unknown; at?: unknown };
    if (isProjectKey(key) && Number.isFinite(score) && Number.isFinite(at)) openings[key] = { score: score as number, at: at as number };
  }
  return {
    projects: parseProjects(value.projects) ?? [],
    openings,
    removed: Array.isArray(value.removed) ? value.removed.filter(isProjectKey) : [],
  };
}

function scoreAt(opening: Opening, now: number): number {
  return opening.score * 0.5 ** (Math.max(0, now - opening.at) / HALF_LIFE);
}

/** The openings with one more of `key`: a project counts at most once an hour. */
export function counted(openings: Stored["openings"], key: string, now: number): Stored["openings"] {
  const last = openings[key];
  // `at` in the future: the clock was moved back
  if (last && now >= last.at && now - last.at < HOUR) return openings;
  return { ...openings, [key]: { score: (last ? scoreAt(last, now) : 0) + 1, at: now } };
}

/** The projects of the list: the often opened ones first, then the others in the order of the panel. */
export function frequent({ projects, openings, removed }: Stored, now: number): Project[] {
  const score = ({ key }: Project) => (openings[key] ? scoreAt(openings[key], now) : -1);
  return projects
    .filter(({ key }) => !removed.includes(key))
    .sort((a, b) => score(b) - score(a))
    .slice(0, MAX_ITEMS);
}

/** An argument for a Windows command line: a path may have spaces, and a `\` before the closing quote would escape it. */
function quoted(arg: string): string {
  return `"${arg.replace(/\\+$/, "$&$&")}"`;
}

export interface Shell {
  /** The program of the items: the shell itself. */
  program: string;
  home: string;
  /** The icon of "Add project": a file outside of the asar archive, Windows reads it. */
  plusIcon: string;
}

function task(shell: Shell, arg: string, title: string, description: string, iconPath: string): JumpListItem {
  // the home is always there: without it a click could reach the window of another home
  return { type: "task", program: shell.program, args: `${arg} ${quoted(`--home=${shell.home}`)}`, title, description, iconPath, iconIndex: 0 };
}

export function projectItems(projects: readonly Project[], shell: Shell, text: Texts): JumpListItem[] {
  return projects.map(({ key, name }) => task(shell, `--project=${key}`, name, text.openChat, shell.program));
}

/** The whole list. `sections: false`: Windows refuses sections of an app, the projects go above "Add project". */
export function categories(items: JumpListItem[], shell: Shell, text: Texts, sections = true): JumpListCategory[] {
  const add = task(shell, "--add-project", text.addProject, text.addProject, shell.plusIcon);
  if (!sections) return [{ type: "tasks", items: [...items, add] }];
  const tasks: JumpListCategory = { type: "tasks", items: [add] };
  return items.length > 0 ? [{ type: "custom", name: text.frequent, items }, tasks] : [tasks];
}

export interface JumpListDeps {
  shell: Shell;
  texts: () => Texts;
  now: () => number;
  read: () => string | undefined;
  write: (text: string) => void;
  /** The arguments of the items that the user removed since the list was set the last time. */
  removedArgs: () => string[];
  /** `app.setJumpList`: `ok` or the name of an error. */
  set: (list: JumpListCategory[]) => string;
}

/** Keeps the jump list and its file. Both are written only when they change: the panel sends its projects often. */
export class JumpList {
  readonly #deps: JumpListDeps;
  #stored: Stored;
  #written: string;
  #shown = "";

  constructor(deps: JumpListDeps) {
    this.#deps = deps;
    const text = deps.read();
    this.#stored = parseStored(text);
    this.#written = text ?? "";
  }

  /** The projects of the service changed. */
  setProjects(value: unknown): void {
    const projects = parseProjects(value);
    if (!projects) return;
    this.#takeRemoved();
    const known = new Set(projects.map(({ key }) => key));
    this.#stored = {
      projects,
      openings: Object.fromEntries(Object.entries(this.#stored.openings).filter(([key]) => known.has(key))),
      removed: this.#stored.removed.filter((key) => known.has(key)),
    };
    this.#refresh();
  }

  /** The user opened a project. */
  opened(key: unknown): void {
    if (!isProjectKey(key)) return;
    // Windows takes a removed item again only after a list without it was set
    if (this.#takeRemoved()) this.#refresh();
    this.#stored = {
      ...this.#stored,
      openings: counted(this.#stored.openings, key, this.#deps.now()),
      removed: this.#stored.removed.filter((one) => one !== key),
    };
    this.#refresh();
  }

  #takeRemoved(): boolean {
    const gone = this.#deps.removedArgs().map((args) => parseArgs(args.split(" ")).project).filter((key) => key !== undefined);
    if (gone.length === 0) return false;
    this.#stored = { ...this.#stored, removed: [...new Set([...this.#stored.removed, ...gone])] };
    this.#shown = "";
    return true;
  }

  #refresh(): void {
    const { shell, set, write } = this.#deps;
    const text = this.#deps.texts();
    const items = projectItems(frequent(this.#stored, this.#deps.now()), shell, text);
    const list = categories(items, shell, text);
    const shown = JSON.stringify(list);
    if (shown !== this.#shown) {
      let result = set(list);
      if (result === "customCategoryAccessDeniedError") result = set(categories(items, shell, text, false));
      this.#shown = result === "ok" ? shown : "";
    }
    const stored = JSON.stringify(this.#stored);
    if (stored !== this.#written) {
      write(stored);
      this.#written = stored;
    }
  }
}
