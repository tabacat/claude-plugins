// /terminal/<id>: a window that shows one console of the service and can give it back to the panel.
import type { Panel } from "../../lib/panel.svelte.ts";
import type { Consoles } from "./consoles.svelte.ts";
import { listTerminals } from "./tab.svelte.ts";
import { movedOut, type Message } from "./windows.ts";

const DOCK_KEY = "aiflow.consoles.dock";
const DOCK_MS = 1500;
const CLOSE_MS = 500;

function saveDockedKey(key: string | null): void {
  try {
    if (key) sessionStorage.setItem(DOCK_KEY, key);
    else sessionStorage.removeItem(DOCK_KEY);
  } catch {
    // The panel then opens with its last tab.
  }
}

/** The tab of the window that became this panel. */
export function takeDockedKey(): string | null {
  try {
    const key = sessionStorage.getItem(DOCK_KEY);
    sessionStorage.removeItem(DOCK_KEY);
    return key;
  } catch {
    return null;
  }
}

export class DetachedWindow {
  /** Why there is no console: the service has not answered yet, does not answer, or has no such terminal. */
  state = $state<"asking" | "offline" | "missing" | "shown">("asking");
  /** The console goes back to the panel. */
  docking = $state(false);
  readonly #panel: Panel;
  readonly #consoles: Consoles;
  #ref = "";
  #asking = false;
  #timer: ReturnType<typeof setTimeout> | undefined;

  constructor(panel: Panel, consoles: Consoles) {
    this.#panel = panel;
    this.#consoles = consoles;
  }

  async start(): Promise<void> {
    if (this.#asking) return;
    this.#asking = true;
    const list = await listTerminals(this.#panel);
    this.#asking = false;
    const info = list?.find((one) => one.id === this.#panel.terminal);
    if (!info) {
      if (list) movedOut.drop(this.#panel.terminal);
      this.state = list ? "missing" : "offline";
      return;
    }
    this.state = "shown";
    const tab = this.#consoles.add(info.project, info.task || null, info.kind);
    tab.bindInfo(info);
    movedOut.add(info.id); // also a window that was opened by its address: the panel must not take its console
    void tab.connect();
  }

  tick(): void {
    if (this.state === "offline") void this.start();
  }

  stop(): void {
    clearTimeout(this.#timer);
  }

  /** The address and the list of the moved terminals follow the console: "Continue" or another session of the task. */
  moved(before: string | null, now: string | null): void {
    movedOut.drop(before);
    if (!now) return;
    movedOut.add(now);
    history.replaceState(null, "", `/terminal/${encodeURIComponent(now)}`);
  }

  /** "Back to the panel". Without a panel that answers, this window becomes one and shows the tab. */
  dock(): void {
    const tab = this.#consoles.tabs[0];
    if (!tab || this.docking) return;
    this.docking = true;
    this.#ref = Math.random().toString(36).slice(2);
    movedOut.drop(tab.terminal);
    saveDockedKey(tab.key);
    const { terminal, project, task, kind, sid } = tab;
    this.#consoles.post({ type: "dock", ref: this.#ref, terminal, project, task, kind, sid });
    this.#timer = setTimeout(becomePanel, DOCK_MS);
  }

  receive(message: Message): void {
    const tab = this.#consoles.tabs[0];
    if (!tab) return;
    if (message.type === "docked") {
      if (!this.docking || !this.#ref || message.ref !== this.#ref) return;
      this.#ref = ""; // the answer of a second panel is of no use
      clearTimeout(this.#timer);
      saveDockedKey(null);
      tab.screen?.disconnect();
      window.close();
      this.#timer = setTimeout(becomePanel, CLOSE_MS); // a window that the user opened by its address does not close
    } else if (message.terminal !== tab.terminal || !tab.terminal) return;
    else if (message.type === "ping" && !this.docking) this.#consoles.post({ type: "here", terminal: tab.terminal });
    else if (message.type === "focus") window.focus();
  }

  /** The window closes: its console too, as with the cross of a tab. */
  leave(): void {
    const terminal = this.#consoles.tabs[0]?.terminal;
    if (this.docking || !terminal) return;
    movedOut.drop(terminal);
    this.#panel.api.send("DELETE", `/api/terminal/${encodeURIComponent(terminal)}`, undefined, true);
  }
}

const becomePanel = (): void => location.replace("/");
