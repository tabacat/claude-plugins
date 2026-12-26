// Everything a component needs from outside, in one object that goes through Svelte context. A story or a test makes its
// own with a fake transport.
import { createContext } from "svelte";
import { toast } from "../kit/toast.svelte.ts";
import { Actions } from "./actions.svelte.ts";
import { Api } from "./api.ts";
import { browserConnections, type Connections } from "./connections.ts";
import type { DesktopBridge } from "./desktop.ts";
import { T } from "./lang.svelte.ts";
import { Live } from "./live.ts";
import { Store } from "./store.svelte.ts";
import { lastMerged } from "./tasks.ts";
import type { Mode, PanelState } from "./types.ts";
import { Ui } from "./ui.svelte.ts";

export interface PanelOptions {
  mode: Mode;
  token: string;
  /** The page is a window of one console: /terminal/<id>. */
  terminal?: string | null;
  /** The page is the window of a preview: the query of /preview. */
  preview?: string | null;
  desktop?: DesktopBridge | undefined;
  transport?: typeof fetch;
  /** Sockets and channels: what is not given is the browser's own. */
  connections?: Partial<Connections>;
  hash?: string;
  reload?: () => void;
}

export class Panel {
  readonly mode: Mode;
  readonly server: boolean;
  readonly token: string;
  readonly terminal: string | null;
  readonly preview: string | null;
  readonly desktop: DesktopBridge | undefined;
  readonly api: Api;
  readonly connections: Connections;
  /** The socket to the service; the server has none. */
  readonly live: Live | null;
  readonly store: Store;
  readonly actions: Actions;
  readonly ui: Ui;
  readonly reload: () => void;

  constructor(options: PanelOptions) {
    const { mode, token, terminal, preview = null, desktop,transport = (...args) => fetch(...args), connections, hash, reload = () => location.reload() } = options;
    this.mode = mode;
    this.server = mode === "server";
    this.token = token;
    this.terminal = (mode === "local" && terminal) || null;
    this.preview = mode === "local" ? preview : null;
    this.desktop = mode === "local" ? desktop : undefined;
    this.reload = reload;
    this.api = new Api({ mode, token, transport, onSignedOut: reload, onStaleToken: () => this.#staleToken() });
    this.connections = { ...browserConnections, ...connections };
    this.live = mode === "local" ? new Live(this.connections, token, this.api) : null;
    this.store = new Store(this.api, this.live);
    this.actions = new Actions(this.api, this.store);
    this.ui = new Ui(mode, hash);
  }

  /** The service restarted and has a new token: a reload gets it. When that has already not helped, the user opens the panel again. */
  #staleToken(): void {
    let tried = true;
    try {
      tried = sessionStorage.getItem("aiflow-reloaded") === this.token;
      sessionStorage.setItem("aiflow-reloaded", this.token);
    } catch {
      // Without the mark the page could reload for ever.
    }
    if (tried) toast(T("Нет доступа к панели: откройте её заново (aiflow ui --open)", "No access to the panel: open it again (aiflow ui --open)"));
    else this.reload();
  }

  start(): () => void {
    const onState = (now: PanelState, before: PanelState | null) => {
      this.ui.follow(now);
      const merged = lastMerged(before, now);
      if (merged) toast(T(`Задача ${merged} смержена`, `Task ${merged} is merged`));
    };
    const stops = [this.store.subscribe(onState), this.actions.start(), this.store.start()];
    return () => stops.forEach((stop) => stop());
  }
}

export const [getPanel, setPanel] = createContext<Panel>();

/** State that a section keeps for one panel. `make` runs at the first use. */
export function perPanel<S>(make: (panel: Panel) => S): (panel: Panel) => S {
  const made = new WeakMap<Panel, S>();
  return (panel) => {
    let state = made.get(panel);
    if (!state) made.set(panel, (state = make(panel)));
    return state;
  };
}
