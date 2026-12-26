// The aiflow desktop shell: one window over the panel that the aiflow service serves on 127.0.0.1. The service starts
// it (ServiceState.OpenWindow) with --url, --aiflow-exe and --home; a second start passes its address to the running
// window and quits. Started without an address (the Start menu, a pin of the taskbar), the shell asks the service of
// its home for the panel over its pipe (./channel) and starts `aiflow up` when nothing answers. Each load of the panel
// goes through a one-time sign-in link of the same pipe, so the window is always signed in. The panel header is
// the title bar: the native window controls sit over its right edge. A console tab torn off the panel opens in a
// window of its own (/terminal/<id>), and so does the preview of the interface of a task (/preview): frameless as
// well, they outlive the main window. The close button of the main window hides it with the panel loaded; the shell
// quits when the service stops. The jump list of the taskbar button (./jumplist) starts the shell with a link of the
// panel: the coordinator chat of a project, or "Add project".
import { spawn } from "node:child_process";
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { app, BrowserWindow, dialog, ipcMain, Menu, nativeImage, nativeTheme, screen, session, shell } from "electron";
import { panelLink, parseArgs } from "./args";
import { parseBadge } from "./badge";
import { placement } from "./bounds";
import { nextStep, ping, ReadyLink, signInLink } from "./channel";
import { JumpList, texts } from "./jumplist";
import { isHexColor, isPanel, isPreviewWindow, isTerminalWindow, outside } from "./nav";

const OVERLAY_HEIGHT = 40;
const RETRY_MS = 3000;
// a hidden window asks the service this often whether it still runs: the shell quits when it does not
const HIDDEN_PING_MS = 15000;
// the panel tokens (panel/src/styles/tokens.css): --bg, --surface, --ink of the light and the dark theme, until the page sends its own
const LIGHT = { bg: "#EEF0ED", color: "#FFFFFF", symbolColor: "#1C211D" };
const DARK = { bg: "#111613", color: "#1A211C", symbolColor: "#EEF2EF" };

const args = parseArgs(process.argv);
const defaultHome = resolve(join(homedir(), ".aiflow"));
// absolute always: app.setPath throws on a relative path; an empty AIFLOW_HOME counts as unset
const home = resolve(args.home || process.env.AIFLOW_HOME || defaultHome);
// the window bounds and the cache stay in the aiflow home, never in the browser profile of the user
app.setPath("userData", join(home, "desktop"));
app.setAppUserModelId("aiflow.desktop");
// Chromium gives one address six HTTP/1.1 connections for all windows together: a long request must not hold up the others
app.commandLine.appendSwitch("ignore-connections-limit", "127.0.0.1,localhost");
// the windows of a check lie under those of the user: they must draw at full speed there too
if (args.background) app.commandLine.appendSwitch("disable-backgrounding-occluded-windows");

/** aiflow.exe: the one that started the shell, else `..\aiflow.exe` next to the shell folder. */
function aiflowExe(given: string | undefined): string | undefined {
  if (given) return given;
  const near = join(dirname(process.execPath), "..", "aiflow.exe");
  return existsSync(near) ? near : undefined;
}

const ready = new ReadyLink();
// always the plain address of the panel, never a sign-in link
let target = args.url ? ready.accept(args.url) : undefined;
// the `#…` of a click on the jump list until the panel is there to get it. Not a part of `target`: that address is
// loaded again after a restart of the service, and the chat must open once
let link = panelLink(args);
let exe = aiflowExe(args.aiflowExe);
let win: BrowserWindow | null = null;
let retry: NodeJS.Timeout | null = null;
let waiting = false;
// what the main window shows of the panel: nothing yet, the panel, or its sign-in page (401)
let page: "none" | "panel" | "refused" = "none";
// the last load: a sign-in link that comes after a newer load (or the waiting page) is dropped
let loads = 0;
// the user opened the shell without an address: it may start the service, once until the panel loads
let mayStart = false;
let startedUp = false;
let checking = false;
// the app quits (or Windows ends the session): a close of the main window is a real close, not a hide
let quitting = false;
let hiddenWatch: NodeJS.Timeout | null = null;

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

/** The jump list of the installed app; null elsewhere: a shell from the sources would replace the list of that app. */
function jumpList(): JumpList | null {
  if (process.platform !== "win32" || !app.isPackaged) return null;
  const file = join(app.getPath("userData"), "projects.json");
  return new JumpList({
    shell: {
      program: process.execPath,
      home,
      // the package keeps this icon outside of its archive (scripts/package.mjs)
      plusIcon: join(`${app.getAppPath()}.unpacked`, "assets", "plus.ico"),
    },
    texts: () => texts(lang()),
    now: Date.now,
    read: () => {
      try {
        return readFileSync(file, "utf8");
      } catch {
        return undefined;
      }
    },
    write: (text) => {
      try {
        writeFileSync(file, text);
      } catch {
        // not saved: the next shell counts without this opening
      }
    },
    removedArgs: () => app.getJumpListSettings().removedItems.map((item) => item.args ?? ""),
    set: (list) => String(app.setJumpList(list)),
  });
}

/** The interface language of aiflow (`lang` of config.json) for the waiting page and the jump list. */
function lang(): string {
  try {
    const cfg = JSON.parse(readFileSync(join(home, "config.json"), "utf8")) as { lang?: unknown };
    return cfg.lang === "ru" ? "ru" : "en";
  } catch {
    return "en";
  }
}

function openExternal(url: string): void {
  if (!args.background && outside(url) === "browser") void shell.openExternal(url);
}

function stopRetry(): void {
  if (retry) clearInterval(retry);
  retry = null;
}

function stopHiddenWatch(): void {
  if (hiddenWatch) clearInterval(hiddenWatch);
  hiddenWatch = null;
}

function quit(): void {
  quitting = true;
  app.quit();
}

/**
 * The main window is hidden (its close button): the panel stays loaded, so the next open (the tray, the Start menu)
 * shows it at once. The shell must not outlive the service (`aiflow down`, "Stop aiflow" of the tray, an update):
 * while the window is hidden it pings the service and quits when nothing answers.
 */
function watchWhileHidden(): void {
  stopHiddenWatch();
  hiddenWatch = setInterval(() => {
    void ping(home, RETRY_MS).then((answer) => {
      if (!answer && hiddenWatch && win && !win.isVisible()) quit();
    });
  }, HIDDEN_PING_MS);
}

function show(address: string): void {
  win?.loadURL(address).catch(() => {
    // did-fail-load shows the waiting page
  });
}

/** Gives the panel the link of the jump list, once: only its `#…` changes, so the page and its consoles stay. */
function openLink(): void {
  if (!link || !win || page !== "panel") return;
  const hash = link;
  link = undefined;
  show(`${origin()}/${hash}`);
}

/** Loads the panel signed in: with the ready link of `--url`, else with a link that the service gives. */
function load(url: string): void {
  stopRetry();
  waiting = false;
  page = "none";
  const turn = ++loads;
  const link = ready.take(url);
  if (link) {
    show(link);
    return;
  }
  void signInLink(home, url, RETRY_MS).then((address) => {
    if (turn === loads) show(address);
  });
}

/** The service does not answer: the waiting page, and the panel again as soon as the service answers its ping. */
function showWaiting(): void {
  if (!win || waiting) return;
  waiting = true;
  page = "none";
  loads += 1;
  void win.loadFile(join(__dirname, "..", "static", "waiting.html"), { query: { lang: lang() } });
  stopRetry();
  retry = setInterval(() => void check(), RETRY_MS);
}

/** `aiflow up`, hidden and apart from the shell: it starts the service of the home. */
function startUp(): void {
  if (!exe || startedUp) return;
  startedUp = true;
  const same = process.platform === "win32" ? home.toLowerCase() === defaultHome.toLowerCase() : home === defaultHome;
  try {
    spawn(exe, ["up"], {
      cwd: home,
      detached: true,
      stdio: "ignore",
      windowsHide: true,
      env: same ? process.env : { ...process.env, AIFLOW_HOME: home },
    }).unref();
  } catch {
    // not started: the waiting page stays, the next open tries again
  }
}

/** Asks the service for its panel: loads it, or shows the waiting page (and starts the service when the user may). */
async function check(): Promise<void> {
  if (checking) return;
  checking = true;
  try {
    const step = nextStep(await ping(home, RETRY_MS), target, mayStart && !startedUp);
    if (step.kind === "load") {
      const changed = step.url !== target;
      target = step.url;
      mayStart = false;
      startedUp = false;
      if (!win) createWindow(step.url);
      else if (waiting || changed || page === "refused") load(step.url);
      else openLink();
      return;
    }
    if (step.startUp) startUp();
    if (!win) createWindow(undefined);
    else showWaiting();
  } finally {
    checking = false;
  }
}

/** The user opened the shell without an address: the panel of the running service, else the service is started. */
function userStart(): void {
  mayStart = true;
  startedUp = false;
  void check();
}

/** What every window of the panel shares: frameless, the title-bar overlay of the theme, the sandboxed preload. */
function panelWindowOptions(): Electron.BrowserWindowConstructorOptions {
  const t = theme();
  return {
    minWidth: 480,
    minHeight: 360,
    title: "aiflow",
    backgroundColor: t.bg,
    icon: join(__dirname, "..", "assets", "icon.ico"),
    // transparent and not hidden: the page of a hidden window stops drawing, and a check would see another panel
    ...(args.background ? { show: false, opacity: 0, focusable: false, skipTaskbar: true } : {}),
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
  };
}

/** `--background`: the window works, but the user does not see it and does not click on it. */
function showInBackground(w: BrowserWindow): void {
  w.setIgnoreMouseEvents(true);
  w.showInactive();
}

/**
 * The rules of every panel window: it shows only the panel origin, an address outside goes to the default browser,
 * and only a console (`/terminal/<id>`) or a preview (`/preview`) torn off the panel opens a new window. That window
 * outlives the one that opened it and gets the same rules.
 */
function guardContents(contents: Electron.WebContents): void {
  contents.setWindowOpenHandler(({ url: next }) => {
    const size = isTerminalWindow(next, origin())
      ? { width: 760, height: 640 }
      : isPreviewWindow(next, origin())
        ? { width: 1100, height: 760 }
        : null;
    if (size) {
      return {
        action: "allow",
        outlivesOpener: true,
        overrideBrowserWindowOptions: { ...panelWindowOptions(), ...size },
      };
    }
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
  contents.on("did-create-window", (child, { url }) => guardChildWindow(child, isPreviewWindow(url, origin())));
}

/**
 * A torn-off window: the panel rules, DevTools and the reload keys. A console window does not reload (the page closes
 * its console when it unloads); a preview does, its address names what it shows.
 */
function guardChildWindow(w: BrowserWindow, reloads: boolean): void {
  const contents = w.webContents;
  guardContents(contents);
  if (args.background) showInBackground(w);
  contents.on("before-input-event", (event, input) => {
    if (input.type !== "keyDown") return;
    const key = input.key.toLowerCase();
    if (key === "f5" || (input.control && key === "r")) {
      event.preventDefault();
      if (reloads) contents.reload();
    } else if (input.control && input.shift && key === "i") {
      event.preventDefault();
      toggleDevTools(contents);
    }
  });
}

/** DevTools in a separate window: docked ones narrow the page below what the panel layout needs and clip it. */
function toggleDevTools(contents: Electron.WebContents): void {
  if (contents.isDevToolsOpened()) contents.closeDevTools();
  else contents.openDevTools({ mode: "detach" });
}

function createWindow(url: string | undefined): BrowserWindow {
  const areas = [screen.getPrimaryDisplay(), ...screen.getAllDisplays()].map((d) => d.workArea);
  const place = placement(readBounds(), areas);
  const w = new BrowserWindow({ ...panelWindowOptions(), ...place.bounds, show: false });
  if (process.platform === "win32") {
    // a window pinned to the taskbar starts the shell itself: it finds the service or starts it
    w.setAppDetails({
      appId: "aiflow.desktop",
      relaunchCommand: `"${process.execPath}"`,
      relaunchDisplayName: "aiflow",
      appIconPath: process.execPath,
    });
  }

  w.once("ready-to-show", () => {
    if (args.background) {
      showInBackground(w);
      return;
    }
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
  w.on("close", (event) => {
    saveBounds(w);
    // the waiting page is not worth keeping: that window closes, and the shell quits with its last window
    if (quitting || waiting) return;
    event.preventDefault();
    w.hide();
    watchWhileHidden();
  });
  w.on("show", stopHiddenWatch);
  // Windows logs off or shuts down: the windows close for real, a hidden one must not hold the session end
  w.on("session-end", () => {
    quitting = true;
  });
  w.on("closed", () => {
    if (saveTimer) clearTimeout(saveTimer);
    stopRetry();
    stopHiddenWatch();
    win = null;
  });

  const contents = w.webContents;
  guardContents(contents);
  contents.on("did-fail-load", (_event, code, _description, failed, isMainFrame) => {
    // -3: aborted (a new navigation replaced this one)
    if (isMainFrame && code !== -3 && isPanel(failed, origin())) showWaiting();
  });
  contents.on("did-navigate", (_event, url, code) => {
    if (isPanel(url, origin())) page = code === 401 ? "refused" : "panel";
  });
  contents.on("did-finish-load", openLink);
  contents.on("before-input-event", (event, input) => {
    if (input.type !== "keyDown") return;
    const key = input.key.toLowerCase();
    if (key === "f5" || (input.control && key === "r")) {
      event.preventDefault();
      if ((waiting || page === "refused") && target) load(target);
      else contents.reload();
    } else if (input.control && input.shift && key === "i") {
      event.preventDefault();
      toggleDevTools(contents);
    }
  });

  win = w;
  if (url) load(url);
  else showWaiting();
  return w;
}

/**
 * A second open: focus the window; an address with `#…` or of another service port is loaded in it. Without an
 * address (the Start menu, the taskbar) a window that waits asks the service again and may start it.
 */
function reopen(given: string | undefined): void {
  const url = given ? ready.accept(given) : undefined;
  if (!win) {
    // before ready the whenReady callback creates the window
    if (!app.isReady()) {
      target = url ?? target;
      return;
    }
    if (url) {
      target = url;
      createWindow(url);
    } else {
      userStart();
    }
    return;
  }
  if (url) {
    const moved = new URL(url).origin !== origin();
    target = url;
    const hash = new URL(url).hash.length > 1;
    if (moved || waiting || ready.waits || page === "refused" || (hash && page === "none")) load(url);
    // the panel is there: only its #… changes, a sign-in would load the page again and close its consoles
    else if (hash) show(url);
  } else {
    // the panel may be of a service that is gone (aiflow down): ask again; the same address is not reloaded
    userStart();
  }
  if (args.background) {
    showInBackground(win);
    return;
  }
  if (win.isMinimized()) win.restore();
  win.show();
  win.focus();
}

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on("second-instance", (_event, argv) => {
    const next = parseArgs(argv);
    if (next.aiflowExe) exe = next.aiflowExe;
    link = panelLink(next) ?? link;
    reopen(next.url);
  });

  // the colours of the title bar from any panel window (the main one, a torn-off console): its own overlay
  ipcMain.on("aiflow:title-bar", (event, value: unknown) => {
    const sender = BrowserWindow.fromWebContents(event.sender);
    if (!sender || sender.isDestroyed() || !isPanel(event.senderFrame?.url ?? "", origin())) return;
    const v = value as { color?: unknown; symbolColor?: unknown } | null;
    if (!v || !isHexColor(v.color) || !isHexColor(v.symbolColor)) return;
    sender.setTitleBarOverlay({ color: v.color, symbolColor: v.symbolColor, height: OVERLAY_HEIGHT });
  });

  // the coloured badge on the taskbar button of the window that sent it (the black one of navigator.setAppBadge is not wanted)
  ipcMain.on("aiflow:badge", (event, value: unknown) => {
    const sender = BrowserWindow.fromWebContents(event.sender);
    if (!sender || sender.isDestroyed() || !isPanel(event.senderFrame?.url ?? "", origin())) return;
    const v = (value ?? {}) as { count?: unknown; dataUrl?: unknown; description?: unknown };
    const badge = parseBadge(v.count, v.dataUrl, v.description);
    if (!badge) return;
    if (badge.count === 0 || !("dataUrl" in badge)) {
      sender.setOverlayIcon(null, "");
      return;
    }
    const image = nativeImage.createFromDataURL(badge.dataUrl);
    if (!image.isEmpty()) sender.setOverlayIcon(image, badge.description);
  });

  // the folder of a new project ("Add project" of the panel): the system picker over the panel window
  ipcMain.handle("aiflow:pick-folder", async (event): Promise<string | null> => {
    const sender = BrowserWindow.fromWebContents(event.sender);
    if (!sender || sender.isDestroyed() || !isPanel(event.senderFrame?.url ?? "", origin())) return null;
    const picked = await dialog.showOpenDialog(sender, { properties: ["openDirectory"] });
    return picked.canceled || picked.filePaths.length === 0 ? null : picked.filePaths[0];
  });

  // the projects of the panel and what the user opens there: the jump list
  const jump = jumpList();
  ipcMain.on("aiflow:projects", (event, value: unknown) => {
    if (isPanel(event.senderFrame?.url ?? "", origin())) jump?.setProjects(value);
  });
  ipcMain.on("aiflow:project-opened", (event, key: unknown) => {
    if (isPanel(event.senderFrame?.url ?? "", origin())) jump?.opened(key);
  });

  // torn-off console windows outlive the main window: the app quits when the last window closes (a hidden main
  // window is not closed: it keeps the shell running until the service stops)
  app.on("window-all-closed", () => quit());
  app.on("before-quit", () => {
    quitting = true;
  });

  void app.whenReady().then(() => {
    Menu.setApplicationMenu(null);
    // every permission is denied, except a write to the clipboard (the copy buttons of the panel) and a read of it
    // (the panel keeps the image that Alt+V pastes into a console, to show it on a click on "[Image #N]")
    const allowed = new Set(["clipboard-sanitized-write", "clipboard-read"]);
    session.defaultSession.setPermissionRequestHandler((_wc, permission, callback) => callback(allowed.has(permission)));
    session.defaultSession.setPermissionCheckHandler((_wc, permission) => allowed.has(permission));
    if (target) createWindow(target);
    else userStart(); // the window opens after the ping: the panel at once when the service runs
  });
}
