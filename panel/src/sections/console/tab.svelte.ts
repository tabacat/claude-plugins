// One console: a terminal of the service or a chat, and how it stands. The list of them is in consoles.svelte.ts.
import { toastError } from "../../kit/toast.svelte.ts";
import { ApiError, isSilent } from "../../lib/api.ts";
import { T } from "../../lib/lang.svelte.ts";
import type { Panel } from "../../lib/panel.svelte.ts";
import { findProject, findTask } from "../../lib/tasks.ts";
import type { ConsoleKind, Project, SessionStep, Task } from "../../lib/types.ts";
import { Chat } from "./chat/chat.svelte.ts";
import type { ConsoleLog } from "./log.ts";
import { itemOf, sessionItems, tabKey } from "./session.ts";
import { Screen } from "./terminal/screen.ts";

/** GET /api/terminals: the consoles of the service, old ones first. */
export interface TerminalInfo {
  id: string;
  kind: ConsoleKind;
  project: string;
  task: string | null;
  sid: string | null;
  state: "running" | "exited";
  exitCode?: number | null;
}

export async function listTerminals(panel: Panel): Promise<TerminalInfo[] | null> {
  try {
    return (await panel.api.get<{ terminals?: TerminalInfo[] }>("/api/terminals")).terminals ?? [];
  } catch {
    return null;
  }
}

/** The program of a terminal ends; the session itself goes on. */
export async function closeTerminal(panel: Panel, id: string | null): Promise<void> {
  if (!id) return;
  try {
    await panel.api.request("DELETE", `/api/terminal/${encodeURIComponent(id)}`);
  } catch (error) {
    if (isSilent(error) || (error instanceof ApiError && error.status === 404)) return;
    toastError(T("Консоль не закрылась: ", "The console did not close: ") + (error as Error).message);
  }
}

/** What a tab needs from the list that it is in. */
export interface TabOwner {
  panel: Panel;
  log: ConsoleLog;
  isShown(tab: Tab): boolean;
  /** The tab has another terminal now. */
  moved(before: string | null, now: string | null): void;
  openLink(uri: string): void;
  showImage(src: string, name: string): void;
}

/** What an action answers about the console that it opened. */
export interface Binding {
  terminal?: string | null | undefined;
  sid?: string | null | undefined;
  kind?: ConsoleKind | undefined;
  role?: string | null | undefined;
}

let made = 0;

export class Tab {
  readonly key: string;
  readonly project: string;
  readonly task: string | null;
  /** Grows with each tab. The page keeps the terminals in this order: a terminal that moves in the page loses its picture. */
  readonly number = ++made;

  kind = $state<ConsoleKind>("none");
  pinned = $state(false);
  /** The tab has seen its task before the end: when the task is finished, the tab may close by itself. */
  unfinished = $state(false);
  sid = $state<string | null>(null);
  terminal = $state<string | null>(null);
  /** As the action answered: a chat can be of a session that the task no longer lists. */
  role = $state<string | null>(null);
  state = $state<"none" | "running" | "exited" | "chat">("none");
  exitCode = $state<number | null>(null);
  /** "stale": the service no longer has the files of this page, the app was updated under it. Only a reload helps. */
  conn = $state<"" | "connecting" | "open" | "error" | "stale">("");
  /** An action that opens this console is on its way. */
  busy = $state(false);
  /** The service restarted under a running console: open its session again when the state has come. */
  revive = $state(false);
  screen = $state.raw<Screen | null>(null);
  /** xterm.js is ready: a lost connection then leaves the last screen. */
  hasScreen = $state(false);
  chat = $state.raw<Chat | null>(null);

  /** The service did not answer whether the terminal is there: ask again with the next state. */
  recheck = false;
  /** The session that the tab has already followed: one attempt for one session. */
  followed: string | null = null;
  trustRetried = false;
  closed = false;
  #trust: ReturnType<typeof setInterval> | undefined;
  #skipped = "";
  #wantsFocus = false;
  readonly #owner: TabOwner;

  constructor(owner: TabOwner, project: string, task: string | null, kind: ConsoleKind) {
    this.#owner = owner;
    this.key = tabKey(project, task);
    this.project = project;
    this.task = task;
    this.kind = kind;
  }

  get taskData(): Task | undefined {
    return this.task ? findTask(this.#owner.panel.store.state, this.project, this.task) : undefined;
  }

  /** The shared coordinator has none, and so has a tab that is older than the first state. */
  get projectData(): Project | undefined {
    return findProject(this.#owner.panel.store.state, this.project);
  }

  /** The session of the task that the tab shows. */
  get item(): SessionStep | null {
    return this.task ? itemOf(sessionItems(this.taskData), this.kind, this.sid) : null;
  }

  /** Shows the console that an action opened. Without a terminal and a chat the task has no session yet. */
  bind({ terminal = null, sid, kind, role }: Binding): void {
    if (this.terminal !== terminal) this.#owner.moved(this.terminal, terminal);
    if (kind) this.kind = kind;
    if (sid) this.sid = sid;
    if (role) this.role = role;
    this.revive = false;
    if (this.kind === "chat") {
      this.screen?.disconnect();
      this.bindChat(sid ?? null);
      if (this.#wantsFocus && this.#owner.isShown(this)) this.focus(); // the tab was on screen before it had its chat
      this.#wantsFocus = false;
      this.#owner.log.add("bind", this);
      return;
    }
    this.chat?.stop();
    if (!terminal) {
      this.screen?.disconnect();
      Object.assign(this, { terminal: null, state: "none", conn: "" });
      return;
    }
    if (this.terminal === terminal && this.screen?.connected && this.state === "running") return;
    Object.assign(this, { terminal, state: "running", exitCode: null });
    this.#owner.log.add("bind", this);
    void this.connect();
  }

  /** Without `sid` the chat waits for the session. `keep`: the same chat goes on in it, and what the user has written goes along. */
  bindChat(sid: string | null, keep = false): void {
    Object.assign(this, { sid, terminal: null, conn: "", state: sid ? "chat" : "none" });
    this.chat ??= new Chat(this.#owner.panel, this.project, this.task, (next) => {
      if (this.closed || this.kind !== "chat") return;
      this.bindChat(next, true);
      this.#owner.log.add("bind", this);
    });
    this.chat.readOnly = this.role === "reviewer";
    this.chat.bind(sid, keep);
  }

  /** A terminal of the list of the service. */
  bindInfo(info: TerminalInfo): void {
    Object.assign(this, { terminal: info.id, sid: info.sid, kind: info.kind, state: info.state, exitCode: info.exitCode ?? null, revive: false });
  }

  async connect(): Promise<void> {
    const id = this.terminal;
    if (!id) return;
    this.conn = "connecting";
    this.screen ??= this.#makeScreen();
    try {
      await this.screen.connect(id);
    } catch {
      // xterm.js did not load: the service is down, or it answers and no longer has the file.
      const conn = (await listTerminals(this.#owner.panel)) ? "stale" : "error";
      if (this.terminal === id && !this.closed && !this.hasScreen) this.conn = conn;
    }
  }

  #makeScreen(): Screen {
    const { panel, log, isShown, openLink, showImage } = this.#owner;
    return new Screen({
      connections: panel.connections,
      token: panel.token,
      running: () => this.state === "running",
      shown: () => isShown(this),
      keepsScreen: () => this.kind === "attach",
      ready: () => {
        this.hasScreen = true;
        if (this.#wantsFocus && isShown(this)) this.screen?.focus();
        this.#wantsFocus = false;
      },
      opened: () => {
        this.conn = "open";
        log.add("ws_open", this);
      },
      exited: (code) => {
        this.state = "exited";
        this.exitCode = code;
        log.add("exit", this, { code });
      },
      closed: () => {
        log.add("ws_close", this);
        // The service says that a program has ended before it closes: without that the connection broke, or the console is gone.
        if (this.state === "running") void this.check();
        else this.conn = "";
      },
      openLink,
      showImage,
    });
  }

  /** The connection broke: does the service still have the terminal? */
  async check(): Promise<void> {
    const id = this.terminal;
    const list = await listTerminals(this.#owner.panel);
    if (this.closed || this.terminal !== id) return;
    const info = list?.find((one) => one.id === id);
    this.recheck = !list;
    if (list && !info) Object.assign(this, { state: "exited", conn: "", revive: true }); // the service restarted
    else if (info && info.state !== "running") Object.assign(this, { state: info.state, exitCode: info.exitCode ?? null, conn: "" });
    else this.conn = "error";
    this.#owner.log.add("check", this, { why: !list ? "no answer" : (info?.state ?? "gone"), code: info?.exitCode ?? null });
  }

  /** Lets the terminal go; the picture stays until the next console. */
  async detach(): Promise<void> {
    const id = this.terminal;
    this.#owner.log.add("detach", this);
    this.screen?.disconnect();
    Object.assign(this, { terminal: null, state: "exited", conn: "" });
    this.#owner.moved(id, null);
    await closeTerminal(this.#owner.panel, id);
  }

  /** The user opened the tab: the terminal or the message field takes the focus, also one that is not ready yet. */
  focus(): void {
    if (this.kind === "chat" && this.chat) this.chat.wantsFocus = true;
    else if (this.hasScreen) this.screen?.focus();
    else this.#wantsFocus = true;
  }

  /** Why the tab does not follow its session: one line for each reason, not one for each state. */
  logSkip(why: string): void {
    if (this.#skipped === this.sid + why) return;
    this.#skipped = this.sid + why;
    this.#owner.log.add("follow", this, { why: `skipped: ${why}`, item: this.item?.state ?? null });
  }

  /** Calls `ask` every `ms` while the tab shows the question about the folder of the coordinator. */
  watchTrust(ask: () => Promise<boolean>, ms: number, done: () => void): void {
    if (this.#trust) return;
    this.#trust = setInterval(async () => {
      if (this.kind !== "trust") return this.#endTrust();
      if (this.busy || !(await ask()) || this.closed || this.kind !== "trust" || !this.#trust) return;
      this.#endTrust();
      done();
    }, ms);
  }

  #endTrust(): void {
    clearInterval(this.#trust);
    this.#trust = undefined;
  }

  dispose(): void {
    this.closed = true;
    this.#endTrust();
    this.screen?.dispose();
    this.chat?.stop();
  }
}
