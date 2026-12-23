// The open consoles of one panel. They run while the column is hidden, and the board opens them from outside: so they live
// here and not in a component. `ConsoleWindows` starts and stops them.
import { untrack } from "svelte";
import { toast, toastError } from "../../kit/toast.svelte.ts";
import { isSilent } from "../../lib/api.ts";
import { T } from "../../lib/lang.svelte.ts";
import { perPanel, type Panel } from "../../lib/panel.svelte.ts";
import { readJson, writeText } from "../../lib/storage.ts";
import { currentSession, findProject, findTask, isClosed } from "../../lib/tasks.ts";
import type { ConsoleKind, SessionStep } from "../../lib/types.ts";
import { getPreviews } from "../preview/index.ts";
import { follow, revives } from "./follow.ts";
import { openLink } from "./links.ts";
import { ConsoleLog } from "./log.ts";
import { continuation, HOME, isLive, sessionItems, tabKey } from "./session.ts";
import { closeTerminal, listTerminals, Tab, type TabOwner, type TerminalInfo } from "./tab.svelte.ts";
import { DetachedWindow, takeDockedKey } from "./window.svelte.ts";
import { movedOut, Windows, type Message } from "./windows.ts";

const KEY = "aiflow.consoles";
const TRUST_MS = 2000;

type OpenAction = "open_session" | "open_reviewer" | "open_orchestrator";

interface SavedTab {
  project: string;
  task: string | null;
  sid: string | null;
  terminal: string | null;
  kind: ConsoleKind;
  role: string | null;
  /** It ran: after a restart of the service its session opens again. */
  live: boolean;
  pinned: boolean;
  /** Its task was not finished yet: it can finish while the panel is closed. */
  unfinished: boolean;
}

interface Saved {
  tabs?: (Partial<SavedTab> | null)[];
  active?: string | null;
  wide?: boolean;
  mode?: string;
}

function readSaved(): Saved & { tabs: (Partial<SavedTab> & { project: string })[] } {
  const value = readJson(KEY);
  const saved: Saved = value && typeof value === "object" ? value : {};
  const tabs = Array.isArray(saved.tabs) ? saved.tabs : [];
  return { ...saved, tabs: tabs.filter((tab): tab is Partial<SavedTab> & { project: string } => typeof tab?.project === "string" && !!tab.project) };
}

/** A reviewer has a terminal or a read-only chat. The role alone does not say it: a tab keeps it under a later terminal. */
const isReviewer = (tab: Tab): boolean => tab.kind === "reviewer" || (tab.kind === "chat" && tab.role === "reviewer");
const actionOf = (tab: Tab): OpenAction => (!tab.task ? "open_orchestrator" : isReviewer(tab) ? "open_reviewer" : "open_session");

export class Consoles implements TabOwner {
  readonly panel: Panel;
  readonly log: ConsoleLog;
  /** In the order of the strip. */
  tabs = $state.raw<Tab[]>([]);
  /** The pasted picture that is open over the page. */
  image = $state.raw<{ src: string; name: string } | null>(null);
  /** /terminal/<id>: this page is the window of one console. */
  readonly window: DetachedWindow | null;
  /** The last shown tab: the column comes back to it. */
  #last = $state<string | null>(null);
  #restored = $state(false);
  /** What the column showed at the last look: a change that is not ours is a press in the frame. */
  #consoleShown = false;
  #windows: Windows | null = null;
  #saved = "";
  /** The question whether the tabs of finished tasks close is on its way. */
  #asksOption = false;
  /** By the key of a tab: the openings without an answer yet, and the terminals that came for a tab that was closed meanwhile. */
  readonly #openings = new Map<string, { waiting: number; late: Set<string> }>();

  /** The console on screen; null while the column shows the current steps or no console is open. */
  readonly active = $derived.by((): Tab | null => {
    if (this.window) return this.tabs[0] ?? null;
    return this.panel.ui.console ? (this.get(this.#last) ?? this.tabs[0] ?? null) : null;
  });

  constructor(panel: Panel) {
    this.panel = panel;
    this.log = new ConsoleLog(panel.api, panel.terminal);
    this.window = panel.terminal ? new DetachedWindow(panel, this) : null;
  }

  get = (key: string | null): Tab | undefined => this.tabs.find((tab) => tab.key === key);

  // What a tab asks its list for.
  isShown = (tab: Tab): boolean => this.active === tab;
  moved = (before: string | null, now: string | null): void => this.window?.moved(before, now);
  openLink = (uri: string): void => openLink(this.panel, uri);
  showImage = (src: string, name: string): void => {
    this.image = { src, name };
  };

  start(): () => void {
    const { store, connections } = this.panel;
    const stop = new AbortController();
    const { signal } = stop;
    this.#windows = new Windows(connections, (message) => (this.window ? this.window.receive(message) : this.#receive(message)));
    const unsubscribe = store.subscribe(() => this.#tick());
    const endEffects = $effect.root(() => this.#effects());
    const claim = () => { if (!document.hidden) this.active?.screen?.claim(); };
    window.addEventListener("focus", claim, { signal });
    document.addEventListener("visibilitychange", claim, { signal });
    window.addEventListener("pagehide", () => {
      this.window?.leave();
      this.log.flush(true);
    }, { signal });
    void (this.window ? this.window.start() : this.#restore());
    return () => {
      stop.abort();
      unsubscribe();
      endEffects();
      this.#windows?.close();
      this.window?.stop();
      for (const tab of this.tabs) tab.dispose();
      this.tabs = [];
      this.#restored = false;
      this.log.flush();
    };
  }

  #effects(): void {
    const { ui } = this.panel;
    $effect(() => {
      for (const tab of this.tabs) {
        const { chat } = tab;
        const shown = tab.kind === "chat" && this.active === tab;
        untrack(() => chat?.setShown(shown));
      }
    });
    $effect(() => {
      for (const tab of this.tabs) tab.screen?.setInput(tab.state === "running" && tab.conn === "open");
    });
    $effect(() => {
      const screen = this.active?.hasScreen ? this.active.screen : null;
      if (!screen) return;
      // The page has shown the terminal by the next frame. In the active window the program takes its size.
      const frame = requestAnimationFrame(() => {
        screen.fit();
        if (document.hasFocus()) screen.claim();
      });
      return () => cancelAnimationFrame(frame);
    });
    if (this.window) return;
    $effect(() => {
      ui.coordinator = this.active?.key === "h";
    });
    $effect(() => {
      if (!ui.console) ui.consoleWide = false;
      if (ui.console && !this.#consoleShown) this.active?.focus();
      this.#consoleShown = ui.console;
    });
    $effect(() => {
      if (this.#restored) this.#save();
    });
  }

  #save(): void {
    const { ui } = this.panel;
    const tabs: SavedTab[] = this.tabs.map(({ project, task, sid, terminal, kind, role, state, revive, pinned, unfinished }) =>
      ({ project, task, sid, terminal, kind, role, live: state === "running" || revive, pinned, unfinished }));
    const saved = JSON.stringify({ tabs, active: this.active?.key ?? null, wide: ui.console && ui.consoleWide, mode: ui.console ? "tabs" : "steps" });
    if (saved === this.#saved) return;
    this.#saved = saved;
    writeText(KEY, saved);
  }

  // ---------- the list ----------

  add(project: string, task: string | null, kind: ConsoleKind): Tab {
    const open = this.get(tabKey(project, task));
    if (open) return open;
    const tab = new Tab(this, project, task, kind);
    this.#setTabs([...this.tabs, tab]);
    return tab;
  }

  #setTabs(tabs: Tab[]): void {
    this.tabs = tabs;
    if (!this.window) this.panel.ui.consoles = tabs.length;
  }

  /** The user opened or picked this tab. */
  show(tab: Tab): void {
    this.#last = tab.key;
    if (!this.window) {
      const { ui } = this.panel;
      ui.console = true;
      getPreviews(this.panel).picked(tab); // before the rest: next to a preview the column needs less room
      ui.setRail(false);
      if (!ui.beside) ui.drawer = true;
    }
    tab.focus();
  }

  /** Takes the tab away; its terminal in the service stays. */
  #remove(tab: Tab): void {
    const at = this.tabs.indexOf(tab);
    if (at < 0) return;
    const wasActive = this.active === tab;
    this.#setTabs(this.tabs.filter((other) => other !== tab));
    if (wasActive) this.#last = this.tabs[Math.max(0, at - 1)]?.key ?? null;
    tab.dispose();
  }

  async close(tab: Tab, why?: string): Promise<void> {
    this.log.add("tab_close", tab, why ? { why } : {});
    this.#remove(tab);
    await closeTerminal(this.panel, tab.terminal);
  }

  /** Pinned tabs stand first: a tab goes after the last of them, both when it is pinned and when it is not any more. */
  togglePin(tab: Tab): void {
    tab.pinned = !tab.pinned;
    const others = this.tabs.filter((other) => other !== tab);
    this.#setTabs(others.toSpliced(others.filter((other) => other.pinned).length, 0, tab));
  }

  othersOf = (tab: Tab): Tab[] => this.tabs.filter((other) => other !== tab && !other.pinned);

  closeOthers(tab: Tab): void {
    const others = this.othersOf(tab);
    if (this.active !== tab) this.show(tab);
    for (const other of others) void this.close(other);
  }

  /** The console and the preview want the same place: the last one that the user asked for gets it. */
  toggleWide(): void {
    const { ui } = this.panel;
    if (!ui.consoleWide) ui.leavePreview();
    ui.consoleWide = !ui.consoleWide;
  }

  // ---------- opening ----------

  /** `key`: a session of the list of the task; without it, the current one. */
  openTask(project: string, task: string, key?: string): void {
    const item = key ? null : currentSession(findTask(this.panel.store.state, project, task));
    if (key || item) void this.openItem(project, task, key ?? item!.key);
    else void this.open("open_session", project, task);
  }

  /**
   * A session of the list of a task, in the tab of the task. A live one opens, one with a continuation too: the service
   * moves to it. An ended one waits in the tab for "Continue": opening it would start it.
   */
  async openItem(project: string, task: string, key: string): Promise<void> {
    const items = sessionItems(findTask(this.panel.store.state, project, task));
    const item = items.find((one) => one.key === key);
    if (!item) return toast(T("Сессия не найдена: состояние обновится через несколько секунд", "The session is not found: the state updates in a few seconds"));
    const tab = this.get(tabKey(project, task));
    if (tab?.busy) return this.show(tab);
    const review = item.kind === "reviewer";
    if (item.chat) {
      if (tab?.kind === "chat" && tab.sid === item.sid) return this.show(tab);
      if (tab?.terminal) await tab.detach();
      return this.open(review ? "open_reviewer" : "open_session", project, task, item.sid);
    }
    const next = !review && !isLive(item) ? continuation(items, item.sid) : null;
    if (review || next || isLive(item)) {
      const same = tab?.sid === (next ?? item.sid) && (!review || tab.kind === "reviewer");
      if (tab && same && tab.terminal && tab.state === "running") return this.show(tab);
      if (tab && tab.kind !== "chat") await tab.detach();
      return this.open(review ? "open_reviewer" : "open_session", project, task, item.sid);
    }
    this.#showEnded(tab ?? this.add(project, task, "attach"), item);
  }

  #showEnded(tab: Tab, item: SessionStep): void {
    if (tab.terminal) void tab.detach();
    tab.chat?.stop();
    tab.screen?.reset(); // it shows another session
    Object.assign(tab, { kind: "attach", sid: item.sid, state: "exited", exitCode: null, conn: "" });
    this.log.add("pick_ended", tab, { item: item.state });
    this.show(tab);
  }

  /** "Continue": the session of the tab opens again. */
  openAgain(tab: Tab): void {
    void this.open(actionOf(tab), tab.project, tab.task, tab.sid);
  }

  /** The service chooses how to join the session and answers with its terminal or chat. `quiet`: the tab does it by itself. */
  async open(action: OpenAction, project: string, task: string | null, sid: string | null = null, quiet = false, fresh = false): Promise<void> {
    if (project === HOME) return this.openHome({ quiet, fresh });
    const key = tabKey(project, task);
    const had = this.get(key);
    if (had?.busy) return quiet ? undefined : this.show(had);
    if (had) had.busy = true;
    this.#startOpening(key);
    try {
      const answer = await this.panel.api.action(
        { action, project, ...(task ? { id: task } : {}), ...(sid ? { sid } : {}), target: "panel", ...(fresh ? { fresh } : {}) });
      if (had?.closed) return this.#addLate(key, answer.terminal);
      if (await this.#elsewhere(answer.terminal, quiet)) return;
      if (had?.closed) return this.#addLate(key, answer.terminal);
      const tab = this.add(project, task, answer.kind ?? "attach");
      tab.busy = false;
      tab.bind(answer);
      if (!quiet) this.show(tab);
      if (answer.moved) toast(T("Эта сессия остановлена: открыто её продолжение", "That session is stopped: its continuation is opened"));
      else if (action === "open_orchestrator" && answer.started && !fresh) // the line in the chat says it for a new session
        toast(T("Запустил координатора: напишите в консоли, что сделать", "Started the coordinator: write in the console what to do"));
    } catch (error) {
      const failure = fresh ? T("Новая сессия не запущена: ", "The new session did not start: ") : T("Консоль не открылась: ", "The console did not open: ");
      if (!isSilent(error) && !quiet) toastError(failure + (error as Error).message);
    } finally {
      if (had) had.busy = false;
      this.#endOpening(key);
    }
  }

  #startOpening(key: string): void {
    const opening = this.#openings.get(key) ?? { waiting: 0, late: new Set() };
    opening.waiting++;
    this.#openings.set(key, opening);
  }

  /** The user closed the tab before the answer came: the terminal that it brought must close too. */
  #addLate(key: string, terminal: string | null | undefined): void {
    if (terminal) this.#openings.get(key)?.late.add(terminal);
  }

  /** The user can open the same tab again meanwhile, and the service can give it the same terminal: so the last answer decides. */
  #endOpening(key: string): void {
    const opening = this.#openings.get(key);
    if (!opening || --opening.waiting) return;
    this.#openings.delete(key);
    const used = new Set([...this.tabs.map((tab) => tab.terminal), ...movedOut.list()]);
    for (const terminal of opening.late) if (!used.has(terminal)) void closeTerminal(this.panel, terminal);
  }

  /**
   * The shared coordinator. Its tab shows at once. Claude Code can ask first whether it may work in the folder: then the
   * terminal shows the question, and after "yes" the coordinator opens by itself, one time (`auto`).
   */
  async openHome({ auto = false, quiet = false, fresh = false } = {}): Promise<void> {
    const tab = this.add(HOME, null, "coordinator");
    const show = () => void (quiet || this.show(tab));
    if (tab.busy) return show();
    if (!auto) tab.trustRetried = false;
    tab.busy = true;
    this.#startOpening(tab.key);
    // with `fresh` the chat on screen goes on, also when the new one does not start
    if (!fresh && tab.state !== "running") Object.assign(tab, { conn: "connecting", state: "exited" });
    show();
    try {
      const answer = await this.panel.api.action({ action: "open_orchestrator", home: true, target: "panel", ...(fresh ? { fresh } : {}) });
      if (tab.closed) return this.#addLate(tab.key, answer.terminal);
      if (await this.#elsewhere(answer.terminal, quiet)) return this.#remove(tab);
      if (tab.closed) return this.#addLate(tab.key, answer.terminal);
      tab.busy = false;
      tab.bind(answer);
      if (answer.trust) {
        if (!tab.trustRetried) this.#watchTrust(tab);
      } else if (answer.started && !fresh) toast(T("Запустил координатора aiflow: напишите в консоли, что сделать", "Started the aiflow coordinator: write in the console what to do"));
    } catch (error) {
      if (tab.conn === "connecting") tab.conn = "";
      const failure = fresh ? T("Новая сессия не запущена: ", "The new session did not start: ") : T("Координатор не открылся: ", "The coordinator did not open: ");
      if (!isSilent(error)) toastError(failure + (error as Error).message);
    } finally {
      tab.busy = false;
      this.#endOpening(tab.key);
    }
  }

  /** "New session" of a coordinator tab: the tab moves to it, and what the user has typed goes along. */
  startFresh(tab: Tab): void {
    if (tab.busy) return;
    void this.open("open_orchestrator", tab.project, null, null, false, true);
  }

  #watchTrust(tab: Tab): void {
    const ask = () => this.panel.api.action({ action: "home_trusted" }).then(({ trusted }) => !!trusted, () => false);
    tab.watchTrust(ask, TRUST_MS, () => {
      tab.trustRetried = true;
      void this.openHome({ auto: true, quiet: true });
    });
  }

  // ---------- windows ----------

  /** The console is in a window of its own: the window comes to the front, and no tab opens. */
  async #elsewhere(terminal: string | null | undefined, quiet: boolean): Promise<boolean> {
    if (this.window || !terminal || !movedOut.list().includes(terminal) || !(await this.#windows!.held([terminal])).has(terminal)) return false;
    this.#windows!.post({ type: "focus", terminal });
    if (!quiet) toast(T("Эта консоль открыта в отдельном окне", "This console is open in its own window"));
    return true;
  }

  post(message: Message): void {
    this.#windows?.post(message);
  }

  /** The same terminal opens in a window of the size `width` × `height`; the tab goes. */
  tearOff(tab: Tab, width: number, height: number): void {
    const id = tab.terminal;
    if (!id || tab.state !== "running") return;
    const size = `popup,width=${Math.max(480, width || 760)},height=${Math.max(360, height || 640)}`;
    if (!window.open(`/terminal/${encodeURIComponent(id)}`, `aiflow-terminal-${id}`, size))
      return toast(T("Окно не открылось: браузер не разрешил всплывающее окно", "The window did not open: the browser blocked the popup"));
    movedOut.add(id);
    this.#remove(tab);
  }

  #receive(message: Message): void {
    if (message.type === "dock" && message.project) void this.#dock(message);
  }

  /** A window gives its console back. */
  async #dock({ ref, terminal, project, task, kind, sid }: Extract<Message, { type: "dock" }>): Promise<void> {
    const tab = this.add(project, task || null, kind || (task ? "attach" : "coordinator"));
    if (terminal) {
      if (tab.terminal && tab.terminal !== terminal) await tab.detach();
      tab.bind({ terminal, sid, kind });
    }
    movedOut.drop(terminal);
    this.show(tab);
    this.post({ type: "docked", ref, terminal: terminal || null });
  }

  // ---------- after a load and with each state ----------

  /** The tabs of the last time, and the consoles of the service that are not among them. */
  async #restore(): Promise<void> {
    const saved = readSaved();
    const answer = await listTerminals(this.panel);
    let list = answer ?? [];
    let held = new Set<string>();
    if (answer) {
      held = await this.#windows!.held(movedOut.list().filter((id) => list.some((info) => info.id === id)));
      movedOut.set(held); // a window that does not answer is gone: its console comes back as a tab
    }
    const heldKeys = new Set(list.filter((info) => held.has(info.id)).map((info) => tabKey(info.project, info.task)));
    list = list.filter((info) => !heldKeys.has(tabKey(info.project, info.task)));
    for (const one of saved.tabs) if (!heldKeys.has(tabKey(one.project, one.task))) this.#restoreTab(one, answer);
    for (const info of list) this.#restoreInfo(info, list);
    this.#setTabs(this.tabs.toSorted((a, b) => Number(b.pinned) - Number(a.pinned)));

    const isThere = (tab: Tab) => list.some((info) => info.id === tab.terminal);
    for (const tab of this.tabs) this.log.add("restore", tab, { alive: isThere(tab), revive: tab.revive });
    for (const tab of this.tabs) {
      if (!isThere(tab)) continue;
      void tab.connect();
      if (tab.kind === "trust" && tab.state === "running") this.#watchTrust(tab);
    }

    const { ui } = this.panel;
    const docked = this.get(takeDockedKey()); // the window of a console became this panel: no other one was open
    const active = docked ?? this.get(saved.active ?? null);
    if (!this.#last || docked) this.#last = active?.key ?? this.#last;
    if (active || saved.mode === "tabs") {
      this.#consoleShown = ui.console = true;
      ui.consoleWide = !!saved.wide;
    }
    if (docked && !ui.beside) ui.drawer = true; // the user pressed "Back to the panel": the console must be on screen
    docked?.focus();
    this.#restored = true;
    if (this.panel.store.state) this.#tick();
  }

  #restoreTab(saved: Partial<SavedTab> & { project: string }, list: TerminalInfo[] | null): void {
    const task = saved.task || null;
    if (this.get(tabKey(saved.project, task))) return;
    const kind = saved.kind || (task ? "attach" : "coordinator");
    const terminal = saved.terminal || null;
    const tab = this.add(saved.project, task, kind);
    Object.assign(tab, {
      sid: saved.sid || null, terminal, role: saved.role || null, pinned: !!saved.pinned, unfinished: !!saved.unfinished, state: kind === "none" && !terminal ? "none" : "exited",
      revive: !!saved.live && !!list && !!terminal && !list.some((info) => info.id === terminal),
    });
    if (kind === "chat") tab.bindChat(tab.sid);
  }

  /** A tab can have several consoles in the service: a running one goes before an ended one, then a newer one (they come later). */
  #restoreInfo(info: TerminalInfo, list: TerminalInfo[]): void {
    const tab = this.add(info.project, info.task || null, info.kind);
    if (tab.busy) return;
    const bound = tab.terminal === info.id ? undefined : list.find((other) => other.id === tab.terminal);
    if (bound?.state === "running" && info.state !== "running") return;
    tab.bindInfo(info);
  }

  /** A new state: sessions that have started, ended or gone on in another one. */
  #tick(): void {
    this.window?.tick();
    for (const tab of this.tabs) {
      if (tab.busy) continue;
      if (tab.recheck && tab.terminal && tab.state === "running") {
        tab.recheck = false;
        void tab.check();
      } else if (tab.revive) this.#revive(tab);
      else if (!tab.task) continue;
      else if (tab.state !== "none") void this.#follow(tab);
      else if (tab.taskData?.session?.id) void this.open("open_session", tab.project, tab.task, null, true);
    }
    for (const tab of this.tabs) if (tab.kind === "chat") tab.chat?.peek();
    void this.#closeFinished();
  }

  /**
   * With the option on, the tab of a task goes when the task is finished and its session neither works nor waits for the user. A tab that
   * was opened for a task already finished stays, and so does a pinned one and one with an unsent message.
   */
  async #closeFinished(): Promise<void> {
    if (this.window || this.panel.server || this.#asksOption) return; // the server does not have the settings of a computer
    const finished: Tab[] = [];
    for (const tab of this.tabs) {
      const { taskData: task, item } = tab;
      if (!task) continue;
      if (!isClosed(task) || task.scripts_pending) tab.unfinished = true;
      else if (tab.unfinished && !tab.busy && item?.state !== "working" && item?.state !== "waiting") finished.push(tab);
    }
    if (!finished.length) return;
    this.#asksOption = true;
    try {
      const { console_close_finished: on } = await this.panel.api.action<{ console_close_finished?: boolean }>({ action: "get_machine_settings" });
      for (const tab of finished) {
        tab.unfinished = false;
        const unsent = !!tab.chat && (!!tab.chat.text.trim() || tab.chat.files.length > 0);
        if (on && !tab.closed && !tab.pinned && !unsent) void this.close(tab, "task finished");
      }
    } catch {
      // the next state asks again
    } finally {
      this.#asksOption = false;
    }
  }

  #revive(tab: Tab): void {
    if (tab.state !== "exited") {
      tab.revive = false;
      return;
    }
    const { taskData: task, item } = tab;
    if (tab.task && !task) return;
    // The service has just started and still reads the sessions: live ones look ended.
    if (tab.kind === "attach" && findProject(this.panel.store.state, tab.project)?.sessions_loading) return;
    tab.revive = false;
    const opens = revives(tab, sessionItems(task));
    this.log.add("revive", tab, { ...(opens ? {} : { why: "skipped: session is not live" }), item: item?.state ?? null });
    if (opens) void this.open(actionOf(tab), tab.project, tab.task, tab.task ? tab.sid : null, true);
  }

  async #follow(tab: Tab): Promise<void> {
    const { taskData: task, sid } = tab;
    if (!task || !sid || tab.kind === "reviewer") return;
    const { act, why } = follow(tab, sessionItems(task), tab.followed);
    if (act === "skip") return tab.logSkip(why);
    tab.followed = sid;
    this.log.add("follow", tab, { why, item: tab.item?.state ?? null });
    if (act === "end") return;
    if (tab.terminal) await tab.detach();
    // While the terminal closed the user could have opened something else in this tab.
    if (tab.closed || tab.busy || tab.kind !== "attach" || tab.sid !== sid || tab.terminal) return;
    await this.open("open_session", tab.project, tab.task, sid, true);
  }
}

export const getConsoles = perPanel((panel) => new Consoles(panel));
