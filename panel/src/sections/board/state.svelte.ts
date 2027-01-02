// What is open, folded and highlighted on the board of one panel. It is here and not in the rows, because a row that moves
// to another list (the task ended, a goal took it) is a new element.
import { tick } from "svelte";
import { SvelteMap, SvelteSet } from "svelte/reactivity";
import { toast, toastError } from "../../kit/toast.svelte.ts";
import { isSilent } from "../../lib/api.ts";
import { T } from "../../lib/lang.svelte.ts";
import { type Panel, perPanel } from "../../lib/panel.svelte.ts";
import { readJson, writeJson } from "../../lib/storage.ts";
import { findProject, isEnded } from "../../lib/tasks.ts";
import type { ActionRequest, PanelState, Project } from "../../lib/types.ts";
import { openProjectChat } from "../console/index.ts";
import { type Access, accessOf } from "./model/access.ts";
import { afterMerge, type CiTarget, hasBaseWindow } from "./model/ci.ts";
import { type Ref, refOf } from "./model/deps.ts";
import { currentRound, goalEnded, isGoal, isGoalChild, type GoalTask } from "./model/goals.ts";
import { depsOf, projectsIn } from "./model/live.ts";

const CLOSED_KEY = "takt.projClosed";
const RELOAD_MS = 600;
/** GitHub needs a moment to start the jobs again. */
const RERUN_MS = 1500;
const LEAVE_MS = 180;
const FLASH_MS = 2500;

export type BoardDialog =
  | { kind: "legend" | "add-project" }
  | { kind: "forget"; project: string }
  | { kind: "enqueue"; project: string }
  | { kind: "approve" | "paths" | "after" | "amend" | "cancel" | "rounds" | "result"; project: string; task: string }
  | { kind: "files"; project: string; task: string; files: File[] }
  | { kind: "script"; project: string; task: string; index: number };

export interface CiWindowState {
  target: CiTarget;
  anchor: HTMLElement;
  /** Opened by a click: it stays when the pointer leaves. */
  pinned: boolean;
}

const sameTarget = (a: CiTarget, b: CiTarget): boolean =>
  a.kind === b.kind && a.project === b.project && ("task" in a ? a.task : "") === ("task" in b ? b.task : "");

const stringsOf = (value: unknown): string[] => (Array.isArray(value) ? value.filter((item) => typeof item === "string") : []);

const roundKey = (goal: Ref, round: number): string => `${goal}#${round}`;

export class BoardState {
  /** What does not depend on a project. */
  readonly access: Access;
  readonly #panel: Panel;

  /** The task whose dependencies stand out; the others are dim. */
  highlight = $state<Ref | null>(null);
  /** The task whose card in "Current steps" is under the pointer. */
  hovered = $state<Ref | null>(null);
  /** The open window of a row: "All steps" or the round log. One at a time. */
  popup = $state.raw<{ kind: "steps" | "rounds"; ref: Ref; opener: HTMLElement } | null>(null);
  ci = $state.raw<CiWindowState | null>(null);
  /** The open form of a workflow in this window, by its file, and why its last start failed. */
  run = $state.raw<{ project: string; path: string; error: string } | null>(null);
  dialog = $state.raw<BoardDialog | null>(null);
  /** The cards of "Current steps" that show their whole text. */
  readonly expanded = new SvelteSet<Ref>();
  /** The projects with the open list of finished tasks. */
  readonly finished = new SvelteSet<string>();
  readonly #closed = new SvelteSet<string>(stringsOf(readJson(CLOSED_KEY)));
  readonly #goals = new SvelteMap<Ref, boolean>();
  readonly #rounds = new SvelteMap<string, boolean>();
  /** The current rounds with the open list of finished tasks: the next round starts folded. */
  readonly #finishedOf = new SvelteSet<string>();
  /** The checks and scripts that the user has just started again. */
  readonly #rerunning = new SvelteSet<string>();
  /** The projects with a workflow on its way to GitHub. */
  readonly #starting = new SvelteSet<string>();
  #leaving: ReturnType<typeof setTimeout> | undefined;
  #flash: ReturnType<typeof setTimeout> | undefined;
  #returning = false;

  constructor(panel: Panel) {
    this.#panel = panel;
    this.access = accessOf(panel.mode);
    panel.store.subscribe((state) => this.#follow(state));
  }

  accessOf(project: Project | undefined): Access {
    return accessOf(this.#panel.mode, project);
  }

  /** What was open for a task that is gone closes. A dialog stays: its action reports the error. */
  #follow(state: PanelState): void {
    const deps = depsOf(state);
    if (this.popup && !deps.find(this.popup.ref)) this.popup = null;
    if (this.highlight && !deps.find(this.highlight)) this.highlight = null;
    for (const ref of this.expanded) {
      const task = deps.find(ref)?.task;
      if (!task || isEnded(task)) this.expanded.delete(ref);
    }
    if (this.ci && !this.#hasChecks(state, this.ci.target)) this.closeCi();
  }

  #hasChecks(state: PanelState, target: CiTarget): boolean {
    if (target.kind === "base") return hasBaseWindow(findProject(state, target.project));
    const task = depsOf(state).find(refOf(target.project, target.task))?.task;
    return !!task && (target.kind === "pr" || !!afterMerge(task));
  }

  // ---- open and folded ----

  isClosed(project: string): boolean {
    return this.#closed.has(project);
  }

  toggleProject(project: string, open = this.isClosed(project)): void {
    if (open) this.#closed.delete(project);
    else this.#closed.add(project);
    writeJson(CLOSED_KEY, [...this.#closed]);
  }

  toggleFinished(project: string): void {
    if (!this.finished.delete(project)) this.finished.add(project);
  }

  isGoalOpen(goal: GoalTask, ref: Ref): boolean {
    return this.#goals.get(ref) ?? !goalEnded(goal);
  }

  toggleGoal(goal: GoalTask, ref: Ref): void {
    this.#goals.set(ref, !this.isGoalOpen(goal, ref));
  }

  isRoundOpen(goal: Ref, round: number, current: boolean): boolean {
    return this.#rounds.get(roundKey(goal, round)) ?? current;
  }

  toggleRound(goal: Ref, round: number, current: boolean): void {
    this.#rounds.set(roundKey(goal, round), !this.isRoundOpen(goal, round, current));
  }

  isFinishedOpen(goal: Ref, round: number): boolean {
    return this.#finishedOf.has(roundKey(goal, round));
  }

  toggleFinishedOf(goal: Ref, round: number): void {
    const key = roundKey(goal, round);
    if (!this.#finishedOf.delete(key)) this.#finishedOf.add(key);
  }

  toggleCard(ref: Ref): void {
    if (!this.expanded.delete(ref)) this.expanded.add(ref);
  }

  isPopupOpen(kind: "steps" | "rounds", ref: Ref): boolean {
    return this.popup?.kind === kind && this.popup.ref === ref;
  }

  togglePopup(kind: "steps" | "rounds", ref: Ref, opener: HTMLElement): void {
    this.popup = this.isPopupOpen(kind, ref) ? null : { kind, ref, opener };
  }

  closePopup(back = false): void {
    const opener = this.popup?.opener;
    this.popup = null;
    if (back) opener?.focus();
  }

  /** `from`: the row that asks. The highlighted task comes into view when it is another one. */
  toggleHighlight(ref: Ref, from: Ref): void {
    clearTimeout(this.#flash);
    this.highlight = this.highlight === ref ? null : ref;
    if (this.highlight && ref !== from) rowOf(ref)?.scrollIntoView({ block: "center", behavior: "smooth" });
  }

  /** How a row looks while the dependencies of one task stand out. */
  emphasis(ref: Ref): "focus" | "dim" | "" {
    if (!this.highlight) return "";
    if (this.highlight === ref) return "focus";
    return depsOf(this.#panel.store.state).related(this.highlight).has(ref) ? "" : "dim";
  }

  /** Escape outside a dialog and a menu: what is on top closes. False: there was nothing to close. */
  escape(): boolean {
    if (this.ci) this.closeCi(true);
    else if (this.popup) this.closePopup(true);
    else if (this.highlight) this.highlight = null;
    else return false;
    return true;
  }

  /** In the chat of the project; without one in a form. */
  giveTask(project: string): void {
    if (this.accessOf(findProject(this.#panel.store.state, project)).sessions) openProjectChat(this.#panel, project);
    else this.dialog = { kind: "enqueue", project };
  }

  /** Shows the tab, the project and the row of a task, wherever it is on the board. */
  async goTo(projectKey: string, taskId: string): Promise<void> {
    const { store, ui } = this.#panel;
    ui.showTab("tasks");
    ui.showPanel("board");
    ui.drawer = false;
    const ref = refOf(projectKey, taskId);
    const place = depsOf(store.state).find(ref);
    if (!place) return;
    const { project, task } = place;
    if (!projectsIn(store.state, ui).includes(project)) ui.select(null);
    this.toggleProject(projectKey, true);
    if (isGoalChild(project, task)) this.#openGoalOf(projectKey, task.goal!, isEnded(task) ? (task.goal_round ?? 1) : null);
    const top = isGoalChild(project, task) ? project.tasks?.find((one) => one.id === task.goal) : task;
    if (top && isEnded(top)) this.finished.add(projectKey);
    clearTimeout(this.#flash);
    this.highlight = ref;
    this.#flash = setTimeout(() => {
      if (this.highlight === ref) this.highlight = null;
    }, FLASH_MS);
    await tick();
    const row = rowOf(ref);
    row?.scrollIntoView({ block: "center", behavior: "smooth" });
    row?.querySelector<HTMLElement>("[data-head]")?.focus({ preventScroll: true });
  }

  #openGoalOf(project: string, goalId: string, endedIn: number | null): void {
    const ref = refOf(project, goalId);
    const goal = depsOf(this.#panel.store.state).find(ref)?.task;
    if (!goal || !isGoal(goal)) return;
    this.#goals.set(ref, true);
    const now = currentRound(goal);
    const key = roundKey(ref, endedIn !== null && endedIn < now ? endedIn : now);
    this.#rounds.set(key, true);
    if (endedIn !== null) this.#finishedOf.add(key); // a past round has no such list
  }

  // ---- the window of the checks ----

  openCi(target: CiTarget, anchor: HTMLElement, pinned = false): void {
    if (this.#returning || (this.run && !pinned)) return; // the pointer on its way over another chip does not take the form away
    clearTimeout(this.#leaving);
    const same = !!this.ci && sameTarget(this.ci.target, target);
    if (!same) this.run = null;
    this.ci = { target, anchor, pinned: pinned || (same && this.ci!.pinned) };
  }

  /** A click on the chip: the window stays, the second click closes it. */
  pinCi(target: CiTarget, anchor: HTMLElement): void {
    if (this.ci?.pinned && this.ci.anchor === anchor) this.closeCi();
    else this.openCi(target, anchor, true);
  }

  isCiOpen(target: CiTarget): boolean {
    return !!this.ci && sameTarget(this.ci.target, target);
  }

  stayCi(): void {
    clearTimeout(this.#leaving);
  }

  leaveCi(): void {
    clearTimeout(this.#leaving);
    if (this.ci && !this.ci.pinned) this.#leaving = setTimeout(() => this.closeCi(), LEAVE_MS);
  }

  closeCi(back = false): void {
    clearTimeout(this.#leaving);
    const anchor = this.ci?.anchor;
    this.ci = null;
    this.run = null;
    if (!back || !anchor?.isConnected) return;
    this.#returning = true; // the focus alone opens the window
    anchor.focus({ preventScroll: true });
    this.#returning = false;
  }

  /** The chip has left the page. */
  forgetChip(anchor: HTMLElement): void {
    if (this.ci?.anchor === anchor) this.closeCi();
  }

  isRerunning(kind: "pr" | "scripts", project: string, task: string): boolean {
    return this.#rerunning.has(`${kind}:${refOf(project, task)}`);
  }

  async #rerun(kind: "pr" | "scripts", request: ActionRequest & { project: string; id: string }, done: string, failed: string): Promise<void> {
    const key = `${kind}:${refOf(request.project, request.id)}`;
    this.#rerunning.add(key);
    try {
      await this.#panel.api.action(request);
      toast(done);
      setTimeout(this.#panel.store.load, RERUN_MS);
    } catch (error) {
      if (!isSilent(error)) toastError(failed + (error as Error).message);
    } finally {
      this.#rerunning.delete(key);
    }
  }

  rerunChecks(project: string, id: string): Promise<void> {
    return this.#rerun("pr", { action: "rerun_ci", project, id }, T("Упавшие проверки перезапущены", "Failed checks rerun"), T("Не перезапустилось: ", "Could not rerun: "));
  }

  rerunScript(project: string, id: string, index: number): Promise<void> {
    return this.#rerun("scripts", { action: "rerun_script", project, id, hook: "after_merge", index }, T("Скрипты запущены заново", "Scripts rerun requested"), T("Не запустилось: ", "Could not rerun: "));
  }

  /** The file of the workflow whose form is open. */
  openRunOf(project: string): string | null {
    return this.run?.project === project ? this.run.path : null;
  }

  isStarting(project: string): boolean {
    return this.#starting.has(project);
  }

  /** The form of a workflow; null closes it. The window stays when the pointer leaves: the user fills the form in. */
  openRun(project: string, path: string | null): void {
    this.run = path === null ? null : { project, path, error: "" };
    if (this.run && this.ci) this.ci = { ...this.ci, pinned: true };
  }

  async startWorkflow(project: string, path: string, inputs: Record<string, string>): Promise<void> {
    if (this.#starting.has(project)) return;
    this.#starting.add(project);
    if (this.run) this.run = { ...this.run, error: "" };
    const isOpen = () => this.openRunOf(project) === path;
    try {
      const { notice } = await this.#panel.api.action({ action: "run_workflow", project, value: { path, inputs } });
      if (isOpen()) this.run = null;
      toast(notice ?? T("Запущено. Запуск появится в списке, когда его покажет GitHub", "Started. The run appears in the list when GitHub shows it"));
      setTimeout(this.#panel.store.load, RERUN_MS);
    } catch (error) {
      if (isSilent(error)) return;
      const { message } = error as Error;
      if (isOpen()) this.run = { project, path, error: message };
      else toastError(T("Не запустилось: ", "Could not start: ") + message);
    } finally {
      this.#starting.delete(project);
    }
  }

  // ---- actions that have no message of their own in lib/actions ----

  async addRounds(project: string, id: string, count: number): Promise<void> {
    try {
      await this.#panel.api.action({ action: "goal_rounds", project, id, value: count });
      toast(T(`Цели ${id}: ещё кругов — ${count}`, `Goal ${id}: ${count} more rounds`));
      setTimeout(this.#panel.store.load, RELOAD_MS);
    } catch (error) {
      if (!isSilent(error)) toastError(T("Не получилось: ", "Failed: ") + (error as Error).message);
    }
  }

  /** The user can group this project: its computer has groups, and there is a connection. On the local panel all are of one computer. */
  canGroup(project?: Project): boolean {
    const { store } = this.#panel;
    return this.accessOf(project).groups && Array.isArray(store.state?.project_groups) && !store.trouble;
  }

  /** The user can rename this project inline: no error, connected, desktop (not phone), and remote node is online. */
  canRename(project?: Project): boolean {
    if (!project || project.error) return false;
    const { store, ui } = this.#panel;
    if (ui.phone || store.trouble) return false;
    if (project.node && project.node.online === false) return false;
    return true;
  }

  async renameProject(project: Project, value: string): Promise<void> {
    if (!this.canRename(project)) return;
    const next = value.trim();
    if (next === project.name) return;
    const { api, store } = this.#panel;
    try {
      const payload = next ? { set: { name: next } } : { reset: ["name"] };
      const { project_name } = await api.action({ action: "set_project_config", project: project.key, value: payload });
      if (!store.state) return;
      const resolved = typeof project_name === "string" && project_name ? project_name : next;
      if (!resolved) return;
      store.state = {
        ...store.state,
        projects: store.state.projects.map((one) => (one.key === project.key ? { ...one, name: resolved } : one)),
      };
    } catch (error) {
      if (!isSilent(error)) toastError(T("Не удалось переименовать проект: ", "Could not rename the project: ") + (error as Error).message);
    }
  }

  /** `project`: one that the change is about. On the server it names the computer. */
  async changeGroups(request: Pick<ActionRequest, "op" | "id" | "key" | "target" | "value">, project?: Project): Promise<void> {
    if (!this.canGroup(project)) return; // also a name that was typed when the connection went away
    const { api, store } = this.#panel;
    try {
      const { project_groups } = await api.action({ action: "project_groups", ...request, ...(project?.node && { project: project.key }) });
      if (!store.state || !project_groups) return;
      const own = project?.node && `${project.node.id}/`;
      const others = own ? (store.state.project_groups ?? []).filter(({ id }) => !id.startsWith(own)) : [];
      store.state = { ...store.state, project_groups: [...others, ...project_groups] };
    } catch (error) {
      if (!isSilent(error)) toastError(T("Группы не изменились: ", "The groups did not change: ") + (error as Error).message);
    }
  }

  async openFolder(project: string, path: string): Promise<boolean> {
    try {
      await this.#panel.api.action({ action: "open_attached_folder", project, value: path });
      return true;
    } catch (error) {
      if (!isSilent(error)) toastError((error as Error).message);
      return false;
    }
  }
}

/** Not by a selector: an id can have any characters. */
export const rowOf = (ref: Ref): HTMLElement | undefined => [...document.querySelectorAll<HTMLElement>("[data-row]")].find((row) => row.dataset.row === ref);

export const boardOf = perPanel((panel) => new BoardState(panel));
