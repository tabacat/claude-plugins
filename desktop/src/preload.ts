// The bridge of the panel to the shell (`window.aiflowDesktop`). The preload runs sandboxed: it may require only
// electron, so it repeats the colour check of nav.ts instead of importing it.
import { contextBridge, ipcRenderer } from "electron";

const VERSION_FLAG = "--aiflow-desktop-version=";
const version = process.argv.find((a) => a.startsWith(VERSION_FLAG))?.slice(VERSION_FLAG.length) ?? "";
const HEX = /^#[0-9a-fA-F]{6}$/;

contextBridge.exposeInMainWorld("aiflowDesktop", {
  version,
  /** The colours of the window controls: the background and the symbols, `#RRGGBB` each. */
  setTitleBar(colors: { color?: unknown; symbolColor?: unknown }): void {
    const color = colors?.color;
    const symbolColor = colors?.symbolColor;
    if (typeof color === "string" && typeof symbolColor === "string" && HEX.test(color) && HEX.test(symbolColor)) {
      ipcRenderer.send("aiflow:title-bar", { color, symbolColor });
    }
  },
  /** The badge of the taskbar button: the number of tasks that wait, and its PNG data URL (0: no badge). */
  setBadge(count: unknown, dataUrl?: unknown, description?: unknown): void {
    if (typeof count === "number") ipcRenderer.send("aiflow:badge", { count, dataUrl, description });
  },
  /** The system folder picker ("Add project" of the panel): the chosen folder, or null when the user cancelled. */
  async pickFolder(): Promise<string | null> {
    const folder: unknown = await ipcRenderer.invoke("aiflow:pick-folder");
    return typeof folder === "string" && folder.length > 0 ? folder : null;
  },
  /** The projects of the service, the last changed first: the jump list of the taskbar button shows some of them. */
  setProjects(projects: unknown): void {
    if (Array.isArray(projects)) ipcRenderer.send("aiflow:projects", projects);
  },
  /** The user opened the project with this key: the jump list shows first what is opened often. */
  projectOpened(key: unknown): void {
    if (typeof key === "string") ipcRenderer.send("aiflow:project-opened", key);
  },
});
