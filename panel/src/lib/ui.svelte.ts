// What the user sees and has chosen: the tab, the selected project, the right column. Sections and the frame share it;
// a section changes the frame only through this object. Every choice is kept in localStorage.
import { innerWidth } from "svelte/reactivity/window";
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

/** The right column has three widths of its own: without consoles, while it has or shows one, and next to the preview. */
export type ColumnKind = "steps" | "con" | "preview";

/** From this window width the right column stands next to the board; below it the column slides over. */
export const WIDE = 1440;
/** From this width the open preview has the column next to it, and from the other one the list of projects too. */
export const PREVIEW_BESIDE = 861;
const PREVIEW_PROJECTS = 1200;
const PROJECTS_WIDTH = 312;
const COLUMN_MIN = 300;
/** The board and the preview never get narrower than this. */
const MIDDLE_MIN = 360;

export function clampColumn(width: number, windowWidth: number, kind: ColumnKind): number {
  const beside = kind === "preview"
    ? MIDDLE_MIN + (windowWidth >= PREVIEW_PROJECTS ? PROJECTS_WIDTH : 0)
    : windowWidth >= WIDE ? MIDDLE_MIN + PROJECTS_WIDTH : 0;
  return Math.round(Math.min(Math.max(COLUMN_MIN, windowWidth - beside), Math.max(COLUMN_MIN, width)));
}

function readWidths(): Partial<Record<ColumnKind, number>> {
  const saved = readJson("aiflow.sideW") as Record<string, unknown> | null;
  const widths: Partial<Record<ColumnKind, number>> = {};
  for (const kind of ["steps", "con", "preview"] as const) if (Number.isFinite(saved?.[kind])) widths[kind] = saved![kind] as number;
  return widths;
}

export class Ui {
  readonly tabs: TabName[];
  tab = $state<TabName>("tasks");

  /** The selection on the left: a project, a group or (both empty) all projects. */
  project = $state(readText("aiflow.selProject") ?? "");
  group = $state(readText("aiflow.selGroup") ?? "");
  /** The current steps show only the selection. */
  scoped = $state(true);
  projectSort = $state<ProjectSort>("name");

  /** The right column shows the consoles, not the current steps. */
  console = $state(false);
  /** The shown console is the coordinator's; the console section sets it. */
  coordinator = $state(false);
  /** How many consoles are open; the console section sets it. */
  consoles = $state(0);
  /** The console takes the place of the board. */
  consoleWide = $state(false);
  /** The right column is a strip (only while it stands beside the page). */
  rail = $state(readText("aiflow.stepsRail") === "1");
  /** The right column is open over the page (only while it does not stand beside it). */
  drawer = $state(false);
  /** The user drags the border of the right column. */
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

  /** The right column stands beside the page; otherwise it slides over it. */
  get beside(): boolean {
    return this.width >= (this.preview ? PREVIEW_BESIDE : WIDE);
  }

  /** The list of projects has a place. */
  get projectsShown(): boolean {
    return !this.preview || this.width >= PREVIEW_PROJECTS;
  }

  showTab(name: string): void {
    const tab = this.#toTab(name);
    if (!tab) return;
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

  /** A column over the page cannot be a strip: the choice of the one beside it stays. */
  setRail(on: boolean): void {
    if (this.rail === on || !this.beside) return;
    this.rail = on;
    if (on) this.consoleWide = false;
    writeText("aiflow.stepsRail", on ? "1" : "0");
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
