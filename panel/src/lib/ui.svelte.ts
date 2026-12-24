// What the user sees and has chosen: the tab, the selected project, the layout of the panels. Sections and the frame share it;
// a section changes the frame only through this object. Every choice is kept in localStorage.
import { innerWidth } from "svelte/reactivity/window";
import { activate, type DockNode, readLayout, show, type Side, type Stack, stackOf } from "../kit/dock.ts";
import { lang } from "./lang.svelte.ts";
import { readJson, readText, writeJson, writeText } from "./storage.ts";
import type { Mode, PanelState, Project } from "./types.ts";

export type TabName = "tasks" | "usage" | "stats" | "events" | "nodes" | "audit" | "settings";

/** Statistics is only in the service; the server has the nodes and the audit log. */
export const TABS: Record<Mode, TabName[]> = {
  local: ["tasks", "usage", "stats", "events", "settings"],
  server: ["tasks", "usage", "events", "nodes", "audit", "settings"],
};

const PROJECT_SORTS = ["name", "status", "newest"] as const;
export type ProjectSort = (typeof PROJECT_SORTS)[number];

/** The panels that the user docks around the board. The server has no "tabs". */
export type PanelId = "projects" | "steps" | "tabs";
const SIDES: Record<PanelId, Side> = { projects: "left", steps: "right", tabs: "right" };
const LAYOUT_KEY = "aiflow.dock";
const LAYOUT_VERSION = 1;

/**
 * In a window without room for the layout the steps and the tabs are one column: a drawer over the page or beside the preview. It has three
 * widths of its own: the drawer without consoles, the drawer while it has or shows one, and next to the preview.
 */
export type ColumnKind = "steps" | "con" | "preview";
const COLUMN_WIDTH: Record<ColumnKind, number> = { steps: 400, con: 760, preview: 460 };

/** From this window width the panels stand in the layout of the user. */
export const WIDE = 1440;
/** From this width the open preview has the column next to it, and from the other one the list of projects too. */
export const PREVIEW_BESIDE = 861;
const PREVIEW_PROJECTS = 1200;
const PROJECTS_WIDTH = 312;
const COLUMN_MIN = 300;
/** The preview never gets narrower than this. */
const MIDDLE_MIN = 360;

export function clampColumn(width: number, windowWidth: number, kind: ColumnKind): number {
  const beside = kind === "preview" ? MIDDLE_MIN + (windowWidth >= PREVIEW_PROJECTS ? PROJECTS_WIDTH : 0) : 0;
  return Math.round(Math.min(Math.max(COLUMN_MIN, windowWidth - beside), Math.max(COLUMN_MIN, width)));
}

function readWidths(): Partial<Record<ColumnKind, number>> {
  const saved = readJson("aiflow.sideW") as Record<string, unknown> | null;
  const widths: Partial<Record<ColumnKind, number>> = {};
  for (const kind of ["steps", "con", "preview"] as const) if (Number.isFinite(saved?.[kind])) widths[kind] = saved![kind] as number;
  return widths;
}

/** The projects on the left, the steps and the tabs as tabs of one stack on the right. */
const makeLayout = (server: boolean, right: Partial<Stack> = {}): DockNode => ({
  kind: "split", dir: "row", items: [
    { kind: "stack", panels: ["projects"], active: "projects" },
    { kind: "centre" },
    { kind: "stack", panels: server ? ["steps"] : ["steps", "tabs"], active: "steps", ...right },
  ],
});

function readSavedLayout(server: boolean): DockNode | null {
  const saved = readJson(LAYOUT_KEY) as { v?: unknown; layout?: unknown } | null;
  const { tabs, ...rest } = SIDES;
  return saved?.v === LAYOUT_VERSION ? readLayout(saved.layout, server ? rest : { ...rest, tabs }) : null;
}

export class Ui {
  readonly tabs: TabName[];
  readonly #server: boolean;
  tab = $state<TabName>("tasks");

  /** The selection on the left: a project, a group or (both empty) all projects. */
  project = $state(readText("aiflow.selProject") ?? "");
  group = $state(readText("aiflow.selGroup") ?? "");
  /** The current steps show only the selection. */
  scoped = $state(true);
  projectSort = $state<ProjectSort>("name");

  #layout: DockNode = $state.raw(makeLayout(false));
  /** The layout is in localStorage. Without it the console section knows which panel was on top. */
  #layoutSaved: boolean;
  /** The panel on top of the column of a narrow window. */
  #column = $state<"steps" | "tabs">("steps");
  #consoleWide = $state(false);

  /** The shown console is the coordinator's; the console section sets it. */
  coordinator = $state(false);
  /** How many consoles are open; the console section sets it. */
  consoles = $state(0);
  /** The column of a narrow window is open over the page (only while it does not stand beside it). */
  drawer = $state(false);
  /** The user drags a border of the panels. */
  resizing = $state(false);
  readonly widths: Partial<Record<ColumnKind, number>> = $state(readWidths());

  /** The preview section gives these two: whether its page is on screen, and how to give the place back to the board. */
  previewShown: () => boolean = () => false;
  leavePreview: () => void = () => undefined;

  constructor(mode: Mode, hash = "") {
    this.tabs = TABS[mode];
    this.tab = this.#toTab(hash.slice(1)) ?? this.#toTab(readText("aiflow.tab")) ?? "tasks";
    const sort = readText("aiflow.projSort") as ProjectSort;
    if (PROJECT_SORTS.includes(sort)) this.projectSort = sort;
    this.#server = mode === "server";
    const saved = readSavedLayout(this.#server);
    this.#layoutSaved = !!saved;
    // The first start with dockable panels takes over the right column of the earlier page.
    this.#layout = saved ?? makeLayout(this.#server, { size: this.widths.con ?? this.widths.steps, collapsed: readText("aiflow.stepsRail") === "1" || undefined });
  }

  #toTab(name: string | null): TabName | undefined {
    return this.tabs.find((tab) => tab === name);
  }

  get width(): number {
    return innerWidth.current ?? WIDE;
  }

  /** The preview of the interface of a task stands in the place of the board. */
  get preview(): boolean {
    return this.previewShown();
  }

  /** The window has room for the layout of the user. */
  get docked(): boolean {
    return this.width >= WIDE;
  }

  /** The steps and the tabs stand beside the page; otherwise they are in a drawer that slides over it. */
  get beside(): boolean {
    return this.width >= (this.preview ? PREVIEW_BESIDE : WIDE);
  }

  /** The list of projects has a place. */
  get projectsShown(): boolean {
    return !this.preview || this.width >= PREVIEW_PROJECTS;
  }

  /** Where the user has docked the panels, for a window with room for it. */
  get layout(): DockNode {
    return this.#layout;
  }
  set layout(layout: DockNode) {
    if (JSON.stringify(layout) === JSON.stringify(this.#layout)) return;
    this.#layout = layout;
    this.#layoutSaved = true;
    const place = stackOf(layout, "tabs");
    if (place?.panels.includes("steps") && place.active !== "projects") this.#column = place.active as "steps" | "tabs"; // for a window that gets narrower
    writeJson(LAYOUT_KEY, { v: LAYOUT_VERSION, layout });
  }

  get defaultLayout(): DockNode {
    return makeLayout(this.#server);
  }

  /** The column of a narrow window. Without a size it takes the whole width. */
  get column(): Stack {
    const kind = this.columnKind;
    return {
      kind: "stack", panels: this.#server ? ["steps"] : ["steps", "tabs"], active: this.#column,
      size: this.console && this.consoleWide ? undefined : clampColumn(this.widths[kind] ?? COLUMN_WIDTH[kind], this.width, kind),
    };
  }
  set column({ active, size }: Stack) {
    const now = this.column;
    if (active !== now.active) this.showPanel(active as PanelId);
    if (size === now.size) return;
    this.setWidth(this.columnKind, size === undefined ? null : clampColumn(size, this.width, this.columnKind));
    this.saveWidths();
  }

  /** "Tabs" is on top in its place, also while this place is collapsed or the drawer is closed, or it stands in the place of the board. */
  get console(): boolean {
    if (!this.docked) return this.#column === "tabs";
    return this.#consoleWide || stackOf(this.#layout, "tabs")?.active === "tabs";
  }

  /** "Tabs" takes the place of the board, in a narrow window the whole width. It comes back on top in its own place. */
  get consoleWide(): boolean {
    return this.#consoleWide;
  }
  set consoleWide(on: boolean) {
    if (on === this.#consoleWide) return;
    this.#consoleWide = on;
    if (!on && this.docked) this.layout = show(this.#layout, "tabs");
  }

  /** Puts a panel on screen: its place opens with the panel on top, in a narrow window the drawer opens. */
  showPanel(id: PanelId): void {
    if (this.docked) {
      if (id !== "tabs" || !this.#consoleWide) this.layout = show(this.#layout, id);
      return;
    }
    if (id === "projects") return; // nothing covers it there
    this.#column = id;
    this.#putOnTop(id);
    if (id === "steps") this.#consoleWide = false;
    if (!this.beside) this.drawer = true;
  }

  /** The window can get wider later: what was on top must stay there. */
  #putOnTop(id: PanelId): void {
    const layout = activate(this.#layout, id);
    if (this.#layoutSaved) this.layout = layout;
    else this.#layout = layout;
  }

  /** After a load: "Tabs" was on top the last time. A saved layout knows better what is on top in it. */
  restoreConsole(wide: boolean): void {
    this.#column = "tabs";
    if (!this.#layoutSaved) this.#putOnTop("tabs");
    this.#consoleWide = wide;
  }

  showTab(name: string): void {
    const tab = this.#toTab(name);
    if (!tab) return;
    if (this.docked) this.consoleWide = false; // the page needs its place
    if (this.preview) {
      this.leavePreview();
      this.drawer = false;
    }
    this.tab = tab;
    writeText("aiflow.tab", tab);
    if (location.hash.slice(1) !== tab) history.replaceState(null, "", `#${tab}`);
  }

  select(selection: { project: string } | { group: string } | null): void {
    this.project = selection && "project" in selection ? selection.project : "";
    this.group = selection && "group" in selection ? selection.group : "";
    this.scoped = true;
    writeText("aiflow.selProject", this.project);
    writeText("aiflow.selGroup", this.group);
  }

  /** A selected project or group that is no longer there: all projects again. */
  follow(state: PanelState): void {
    const lost = this.project
      ? !state.projects.some((project) => project.key === this.project)
      : this.group && !(state.project_groups ?? []).some((group) => group.id === this.group);
    if (lost) this.select(null);
  }

  sortProjectsBy(sort: ProjectSort): void {
    this.projectSort = sort;
    writeText("aiflow.projSort", sort);
  }

  get columnKind(): ColumnKind {
    if (this.preview && this.beside) return "preview";
    return this.consoles > 0 || this.console ? "con" : "steps";
  }

  setWidth(kind: ColumnKind, width: number | null): void {
    if (width === null) delete this.widths[kind];
    else this.widths[kind] = width;
  }

  saveWidths(): void {
    writeJson("aiflow.sideW", this.widths);
  }
}

/** The projects in the order that the user chose. */
export function sortProjects(projects: Project[], sort: ProjectSort): Project[] {
  const stamp = (project: Project): string => {
    if (project.error) return "";
    const times = (project.tasks ?? []).map((task) => (sort === "status" ? task.state_at || task.updated_at : task.created_at) || "");
    return times.reduce((best, time) => (time > best ? time : best), "");
  };
  const byName = (a: Project, b: Project) => a.name.localeCompare(b.name, lang(), { sensitivity: "base" }) || a.key.localeCompare(b.key);
  if (sort === "name") return projects.toSorted(byName);
  const stamps = new Map(projects.map((project) => [project, stamp(project)]));
  return projects.toSorted((a, b) => stamps.get(b)!.localeCompare(stamps.get(a)!) || byName(a, b));
}
