// The aiflow desktop shell: one window over the panel that the aiflow service serves on 127.0.0.1. aiflow starts it
// (ServiceState.OpenWindow) with --url, --aiflow-exe and --home; a second start passes its address to the running
// window and quits. The panel header is the title bar: the native window controls sit over its right edge.
import { spawn } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { app, BrowserWindow, ipcMain, Menu, nativeTheme, net, screen, session, shell } from "electron";
import { parseArgs } from "./args";
import { placement } from "./bounds";
import { isHexColor, isPanel, outside } from "./nav";

const OVERLAY_HEIGHT = 40;
const RETRY_MS = 3000;
// the panel tokens (ui.html): --bg, --surface, --ink of the light and the dark theme, until the page sends its own
const LIGHT = { bg: "#EEF0ED", color: "#FFFFFF", symbolColor: "#1C211D" };
const DARK = { bg: "#111613", color: "#1A211C", symbolColor: "#EEF2EF" };

const args = parseArgs(process.argv);
// absolute always: app.setPath throws on a relative path; an empty AIFLOW_HOME counts as unset
const home = resolve(args.home || process.env.AIFLOW_HOME || join(homedir(), ".aiflow"));
// the window bounds and the cache stay in the aiflow home, never in the browser profile of the user
app.setPath("userData", join(home, "desktop"));
app.setAppUserModelId("aiflow.desktop");

/** aiflow.exe: the one that started the shell, else `..\aiflow.exe` next to the shell folder. */
function aiflowExe(given: string | undefined): string | undefined {
  if (given) return given;
  const near = join(dirname(process.execPath), "..", "aiflow.exe");
  return existsSync(near) ? near : undefined;
}

let target = args.url;
let exe = aiflowExe(args.aiflowExe);
let win: BrowserWindow | null = null;
let retry: NodeJS.Timeout | null = null;
let waiting = false;

function origin(): string {
  return target ? new URL(target).origin : "";
}

function theme() {
  return nativeTheme.shouldUseDarkColors ? DARK : LIGHT;
}

function boundsFile(): string {
  return join(app.getPath("userData"), "window.json");
}

function readBounds(): unknown {
  try {
    return JSON.parse(readFileSync(boundsFile(), "utf8"));
  } catch {
    return undefined;
  }
}

function saveBounds(w: BrowserWindow): void {
  try {
    mkdirSync(app.getPath("userData"), { recursive: true });
    writeFileSync(boundsFile(), JSON.stringify({ ...w.getNormalBounds(), maximized: w.isMaximized() }));
  } catch {
    // not saved: the next window opens with the default size
  }
}

/** The interface language of aiflow (`lang` of config.json) for the waiting page. */
function lang(): string {
  try {
    const cfg = JSON.parse(readFileSync(join(home, "config.json"), "utf8")) as { lang?: unknown };
    return cfg.lang === "ru" ? "ru" : "en";
  } catch {
    return "en";
  }
}

function openExternal(url: string): void {
  if (outside(url) === "browser") void shell.openExternal(url);
}

function stopRetry(): void {
  if (retry) clearInterval(retry);
  retry = null;
}

function load(url: string): void {
  stopRetry();
  waiting = false;
  win?.loadURL(url).catch(() => {
    // did-fail-load shows the waiting page
  });
}

/** The service does not answer: the waiting page, and the panel again as soon as the service is back. */
function showWaiting(): void {
  if (!win || waiting) return;
  waiting = true;
  void win.loadFile(join(__dirname, "..", "static", "waiting.html"), { query: { lang: lang() } });
  stopRetry();
  retry = setInterval(() => {
    const url = target;
    if (!url) return;
    net
      .fetch(new URL("/api/tray", url).href, { cache: "no-store" })
      .then((res) => {
        if (res.ok && waiting && url === target) load(url);
      })
      .catch(() => {
        // still down
      });
  }, RETRY_MS);
}

function createWindow(url: string): BrowserWindow {
  const areas = [screen.getPrimaryDisplay(), ...screen.getAllDisplays()].map((d) => d.workArea);
  const place = placement(readBounds(), areas);
  const t = theme();
  const w = new BrowserWindow({
    ...place.bounds,
    minWidth: 480,
    minHeight: 360,
    show: false,
    title: "aiflow",
    backgroundColor: t.bg,
    icon: join(__dirname, "..", "assets", "icon.ico"),
    titleBarStyle: "hidden",
    titleBarOverlay: { color: t.color, symbolColor: t.symbolColor, height: OVERLAY_HEIGHT },
    webPreferences: {
      preload: join(__dirname, "preload.js"),
      contextIsolation: true,
      sandbox: true,
      nodeIntegration: false,
      spellcheck: false,
      additionalArguments: [`--aiflow-desktop-version=${app.getVersion()}`],
    },
  });
  if (process.platform === "win32" && exe) {
    // a window pinned to the taskbar opens through aiflow, which starts the service when needed
    w.setAppDetails({
      appId: "aiflow.desktop",
      relaunchCommand: `"${exe}" desktop open`,
      relaunchDisplayName: "aiflow",
      appIconPath: process.execPath,
    });
  }

  w.once("ready-to-show", () => {
    if (place.maximized) w.maximize();
    w.show();
  });
  // saved after each move or resize too: an app update kills the shell without a close
  let saveTimer: NodeJS.Timeout | null = null;
  const saveSoon = () => {
    if (saveTimer) clearTimeout(saveTimer);
    saveTimer = setTimeout(() => {
      saveTimer = null;
      if (!w.isDestroyed() && !w.isMinimized()) saveBounds(w);
    }, 500);
  };
  w.on("resize", saveSoon);
  w.on("move", saveSoon);
  w.on("maximize", saveSoon);
  w.on("unmaximize", saveSoon);
  w.on("close", () => saveBounds(w));
  w.on("closed", () => {
    if (saveTimer) clearTimeout(saveTimer);
    stopRetry();
    win = null;
  });

  const contents = w.webContents;
  // no new windows: an address outside goes to the default browser
  contents.setWindowOpenHandler(({ url: next }) => {
    openExternal(next);
    return { action: "deny" };
  });
  const guard = (event: Electron.Event, next: string) => {
    if (isPanel(next, origin())) return;
    event.preventDefault();
    openExternal(next);
  };
  contents.on("will-navigate", (event, next) => guard(event, next));
  contents.on("will-redirect", (event, next) => guard(event, next));
  contents.on("did-fail-load", (_event, code, _description, failed, isMainFrame) => {
    // -3: aborted (a new navigation replaced this one)
    if (isMainFrame && code !== -3 && isPanel(failed, origin())) showWaiting();
  });
  contents.on("before-input-event", (event, input) => {
    if (input.type !== "keyDown") return;
    const key = input.key.toLowerCase();
    if (key === "f5" || (input.control && key === "r")) {
      event.preventDefault();
      if (waiting && target) load(target);
      else contents.reload();
    } else if (input.control && input.shift && key === "i") {
      event.preventDefault();
      contents.toggleDevTools();
    }
  });

  win = w;
  load(url);
  return w;
}

/** A second open: focus the window; an address with `#…` or of another service port is loaded in it. */
function reopen(url: string | undefined): void {
  if (!win) {
    if (!url) return;
    target = url;
    // before ready the whenReady callback creates the window from target
    if (app.isReady()) createWindow(url);
    return;
  }
  if (url) {
    const moved = new URL(url).origin !== origin();
    target = url;
    if (moved || waiting || new URL(url).hash.length > 1) load(url);
  }
  if (win.isMinimized()) win.restore();
  win.show();
  win.focus();
}

/** Started without an address (a relaunch from the taskbar): aiflow opens the panel and starts the shell again. */
function relaunchThroughAiflow(): void {
  if (exe) {
    try {
      spawn(exe, ["desktop", "open"], { detached: true, stdio: "ignore", windowsHide: true }).unref();
    } catch {
      // nothing to start: the shell just quits
    }
  }
  app.quit();
}

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on("second-instance", (_event, argv) => {
    const next = parseArgs(argv);
    if (next.aiflowExe) exe = next.aiflowExe;
    reopen(next.url);
  });

  ipcMain.on("aiflow:title-bar", (event, value: unknown) => {
    if (!win || event.sender !== win.webContents || !isPanel(event.senderFrame?.url ?? "", origin())) return;
    const v = value as { color?: unknown; symbolColor?: unknown } | null;
    if (!v || !isHexColor(v.color) || !isHexColor(v.symbolColor)) return;
    win.setTitleBarOverlay({ color: v.color, symbolColor: v.symbolColor, height: OVERLAY_HEIGHT });
  });

  app.on("window-all-closed", () => app.quit());

  void app.whenReady().then(() => {
    Menu.setApplicationMenu(null);
    // every permission is denied, except a write to the clipboard (the copy buttons of the panel)
    const allowed = new Set(["clipboard-sanitized-write"]);
    session.defaultSession.setPermissionRequestHandler((_wc, permission, callback) => callback(allowed.has(permission)));
    session.defaultSession.setPermissionCheckHandler((_wc, permission) => allowed.has(permission));
    if (!target) {
      relaunchThroughAiflow();
      return;
    }
    createWindow(target);
  });
}
