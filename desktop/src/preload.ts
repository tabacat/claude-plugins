// The bridge of the panel to the shell (`window.taktDesktop`, with `window.aiflowDesktop` alias). The preload runs
// sandboxed: it may require only electron, so it repeats the colour check of nav.ts instead of importing it.
import { contextBridge, ipcRenderer } from "electron";

const VERSION_FLAG = "--takt-desktop-version=";
const LEGACY_VERSION_FLAG = "--aiflow-desktop-version=";
const version =
  process.argv.find((a) => a.startsWith(VERSION_FLAG))?.slice(VERSION_FLAG.length)
  ?? process.argv.find((a) => a.startsWith(LEGACY_VERSION_FLAG))?.slice(LEGACY_VERSION_FLAG.length)
  ?? "";
const HEX = /^#[0-9a-fA-F]{6}$/;

const bridge = {
  version,
  /** The colours of the window controls: the background and the symbols, `#RRGGBB` each. */
  setTitleBar(colors: { color?: unknown; symbolColor?: unknown }): void {
    const color = colors?.color;
    const symbolColor = colors?.symbolColor;
    if (typeof color === "string" && typeof symbolColor === "string" && HEX.test(color) && HEX.test(symbolColor)) {
      ipcRenderer.send("takt:title-bar", { color, symbolColor });
    }
  },
  /** The badge of the taskbar button: the number of tasks that wait, its PNG data URL, and optional per-size frames (0: no badge). */
  setBadge(count: unknown, dataUrl?: unknown, description?: unknown, frames?: unknown): void {
    if (typeof count === "number") ipcRenderer.send("takt:badge", { count, dataUrl, description, frames });
  },
  /** The system folder picker ("Add project" of the panel): the chosen folder, or null when the user cancelled. */
  async pickFolder(): Promise<string | null> {
    const folder: unknown = await ipcRenderer.invoke("takt:pick-folder");
    return typeof folder === "string" && folder.length > 0 ? folder : null;
  },
  /** The projects of the service, the last changed first: the jump list of the taskbar button shows some of them. */
  setProjects(projects: unknown): void {
    if (Array.isArray(projects)) ipcRenderer.send("takt:projects", projects);
  },
  /** The user opened the project with this key: the jump list shows first what is opened often. */
  projectOpened(key: unknown): void {
    if (typeof key === "string") ipcRenderer.send("takt:project-opened", key);
  },
  /** Retries migration or starting the Takt service from waiting.html. */
  retryStart(): void {
    ipcRenderer.send("takt:retry-start");
  },
};

contextBridge.exposeInMainWorld("taktDesktop", bridge);
contextBridge.exposeInMainWorld("aiflowDesktop", bridge);
