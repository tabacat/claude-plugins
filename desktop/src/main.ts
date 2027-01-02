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
import { createHash } from "node:crypto";
import { existsSync, mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { homedir, tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { app, BrowserWindow, dialog, ipcMain, Menu, nativeImage, nativeTheme, screen, session, shell } from "electron";
import { panelLink, parseArgs } from "./args";
import { parseBadge } from "./badge";
import { placement } from "./bounds";
import { PanelLoader, ping, ReadyLink, signInLink } from "./channel";
import { packIcoFromDataUrls } from "./ico";
import { JumpList, texts } from "./jumplist";
import { prepareUserData, readHomeLang, runMigrateHome } from "./migration";
import { isHexColor, isPanel, isPreviewWindow, isTerminalWindow, isWaitingPage, outside } from "./nav";

const OVERLAY_HEIGHT = 36;
const RETRY_MS = 3000;
// a hidden window asks the service this often whether it still runs: the shell quits when it does not
const HIDDEN_PING_MS = 15000;
// the panel tokens (panel/src/styles/tokens.css): --bg, --surface, --ink of the light and the dark theme, until the page sends its own
const LIGHT = { bg: "#EEF0ED", color: "#FFFFFF", symbolColor: "#1C211D" };
const DARK = { bg: "#111613", color: "#1A211C", symbolColor: "#EEF2EF" };

/** takt.exe: the one that started the shell, else `..\takt.exe` next to the shell folder. */
function taktExe(given: string | undefined): string | undefined {
  if (given) return given;
  const near = join(dirname(process.execPath), "..", "takt.exe");
  return existsSync(near) ? near : undefined;
}

const args = parseArgs(process.argv);
const defaultHome = resolve(join(homedir(), ".takt"));
const legacyHome = resolve(join(homedir(), ".aiflow"));
const hasHomeOverride = Boolean(args.home || process.env.TAKT_HOME || process.env.AIFLOW_HOME);
// absolute always: app.setPath throws on a relative path; an empty TAKT_HOME/AIFLOW_HOME counts as unset
const home = resolve(args.home || process.env.TAKT_HOME || process.env.AIFLOW_HOME || defaultHome);
let exe = taktExe(args.taktExe);
// migrate ~/.aiflow -> ~/.takt before initializing userData under ~/.takt/desktop
const startup = prepareUserData({
  home,
  legacyHome,
  hasUrl: Boolean(args.url),
  hasHomeOverride,
  exe,
});
const usingTempUserData = startup.usingTempUserData;
let migrationError = startup.migrationError;
// the window bounds and the cache stay in the Takt home (or a temp folder while migration is deferred)
app.setPath("userData", startup.userData);
app.setAppUserModelId("takt.desktop");
// Chromium gives one address six HTTP/1.1 connections for all windows together: a long request must not hold up the others
app.commandLine.appendSwitch("ignore-connections-limit", "127.0.0.1,localhost");
// the windows of a check lie under those of the user: they must draw at full speed there too
if (args.background) app.commandLine.appendSwitch("disable-backgrounding-occluded-windows");

const ready = new ReadyLink();
// the `#…` of a click on the jump list until the panel is there to get it. Not a part of `target`: that address is
// loaded again after a restart of the service, and the chat must open once
let link = panelLink(args);
let win: BrowserWindow | null = null;
// the app quits (or Windows ends the session): a close of the main window is a real close, not a hide
let quitting = false;
let hiddenWatch: NodeJS.Timeout | null = null;

const loader = new PanelLoader({
  ready,
  initialTarget: args.url ? ready.accept(args.url) : undefined,
  retryMs: RETRY_MS,
  ping: (timeoutMs) => ping(home, timeoutMs),
  signInLink: (url, timeoutMs) => signInLink(home, url, timeoutMs),
  hasWindow: () => win !== null && !win.isDestroyed(),
  createWindow: (url) => {
    createWindow(url);
  },
  currentUrl: () => (win && !win.isDestroyed() ? win.webContents.getURL() : ""),
  loadURL: (address) => (win && !win.isDestroyed() ? win.loadURL(address) : Promise.resolve()),
  loadWaiting: (error) => {
    if (!win || win.isDestroyed()) return Promise.resolve();
    const query: Record<string, string> = { lang: lang() };
    if (error) query.error = error.slice(0, 1500);
    return win.loadFile(join(__dirname, "..", "static", "waiting.html"), { query });
  },
  reloadContents: () => {
    if (win && !win.isDestroyed()) win.webContents.reload();
  },
  startUp,
  openLink,
});

function origin(): string {
  return loader.origin;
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

/** The interface language of Takt (`lang` of config.json, with `~/.aiflow/config.json` fallback before migration). */
function lang(): string {
  return readHomeLang(home, hasHomeOverride ? undefined : legacyHome);
}

function openExternal(url: string): void {
  if (!args.background && outside(url) === "browser") void shell.openExternal(url);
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
      if (!answer && hiddenWatch && win && !win.isDestroyed() && !win.isVisible()) quit();
    });
  }, HIDDEN_PING_MS);
}

/** Gives the panel the link of the jump list, once: only its `#…` changes, so the page and its consoles stay. */
function openLink(): void {
  if (!link || !win || win.isDestroyed() || loader.page !== "panel") return;
  const hash = link;
  link = undefined;
  loader.showHash(`${origin()}/${hash}`);
}

/** `takt up`, hidden and apart from the shell: it starts the service of the home and reports non-zero exit errors. */
function startUp(): void {
  if (!exe) return;
  const same = process.platform === "win32" ? home.toLowerCase() === defaultHome.toLowerCase() : home === defaultHome;
  try {
    const child = spawn(exe, ["up"], {
      cwd: existsSync(home) ? home : homedir(),
      detached: true,
      stdio: ["ignore", "ignore", "pipe"],
      windowsHide: true,
      env: same ? process.env : { ...process.env, TAKT_HOME: home },
    });
    let stderr = "";
    child.stderr?.setEncoding("utf8");
    child.stderr?.on("data", (chunk: string) => {
      if (stderr.length < 4096) stderr += chunk;
    });
    child.on("error", (err) => {
      loader.setError(err.message);
    });
    child.on("close", (code) => {
      if (code && code !== 0 && loader.page !== "panel") {
        const message = stderr.trim()
          || (lang() === "ru"
            ? `Команда takt up завершилась с кодом ${code}.`
            : `takt up exited with code ${code}.`);
        loader.setError(message);
      }
    });
    child.unref();
  } catch (err) {
    loader.setError(err instanceof Error ? err.message : String(err));
  }
}

const ICON_PATH = join(__dirname, "..", "assets", "icon.ico");
const BADGE_ICO_DIR = join(tmpdir(), `takt-badge-${process.pid}`);
const MAX_BADGE_CACHE = 16;
let defaultIcon: Electron.NativeImage | null = null;
const badgeIconCache = new Map<string, Electron.NativeImage>();
const windowIcons = new Map<BrowserWindow, { icon: Electron.NativeImage; scaleFactor: number }>();

function getDefaultIcon(): Electron.NativeImage {
  return (defaultIcon ??= nativeImage.createFromPath(ICON_PATH));
}

function buildBadgeIcon(count: number, dataUrl: string, frames?: string[]): Electron.NativeImage {
  if (frames && frames.length > 0) {
    const ico = packIcoFromDataUrls(frames);
    if (ico) {
      const hash = createHash("sha256").update(ico).digest("hex").slice(0, 16);
      const cached = badgeIconCache.get(hash);
      if (cached) return cached;
      try {
        mkdirSync(BADGE_ICO_DIR, { recursive: true });
        const filePath = join(BADGE_ICO_DIR, `badge-${count}-${hash}.ico`);
        writeFileSync(filePath, ico);
        const image = nativeImage.createFromPath(filePath);
        if (!image.isEmpty()) {
          if (badgeIconCache.size >= MAX_BADGE_CACHE) {
            const oldest = badgeIconCache.keys().next().value;
            if (oldest) badgeIconCache.delete(oldest);
          }
          badgeIconCache.set(hash, image);
          return image;
        }
      } catch {
        // disk full or permission error: fall back to in-memory PNG below
      }
    }
  }
  return nativeImage.createFromDataURL(dataUrl);
}

function applyWindowIcon(w: BrowserWindow, icon: Electron.NativeImage): void {
  if (w.isDestroyed() || icon.isEmpty()) return;
  const scaleFactor = screen.getDisplayMatching(w.getBounds()).scaleFactor;
  windowIcons.set(w, { icon, scaleFactor });
  w.setOverlayIcon(null, "");
  w.setIcon(icon);
}

function refreshWindowIcons(): void {
  for (const [w, entry] of windowIcons) {
    if (w.isDestroyed()) {
      windowIcons.delete(w);
      continue;
    }
    const scaleFactor = screen.getDisplayMatching(w.getBounds()).scaleFactor;
    entry.scaleFactor = scaleFactor;
    w.setIcon(entry.icon);
  }
}

function cleanupBadgeTempDir(): void {
  try {
    rmSync(BADGE_ICO_DIR, { recursive: true, force: true });
  } catch {
    // ignore cleanup failures on exit
  }
}

/** What every window of the panel shares: frameless, the title-bar overlay of the theme, the sandboxed preload. */
function panelWindowOptions(): Electron.BrowserWindowConstructorOptions {
  const t = theme();
  return {
    minWidth: 480,
    minHeight: 360,
    title: "Takt",
    backgroundColor: t.bg,
    icon: ICON_PATH,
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
      additionalArguments: [`--takt-desktop-version=${app.getVersion()}`],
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
      appId: "takt.desktop",
      relaunchCommand: `"${process.execPath}"`,
      relaunchDisplayName: "Takt",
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
  w.on("move", () => {
    saveSoon();
    const tracked = windowIcons.get(w);
    if (tracked && !w.isDestroyed()) {
      const scaleFactor = screen.getDisplayMatching(w.getBounds()).scaleFactor;
      if (scaleFactor !== tracked.scaleFactor) {
        tracked.scaleFactor = scaleFactor;
        w.setIcon(tracked.icon);
      }
    }
  });
  w.on("maximize", saveSoon);
  w.on("unmaximize", saveSoon);
  w.on("close", (event) => {
    saveBounds(w);
    // the waiting page (or anything other than the panel) is not worth keeping: that window closes, and the shell quits with its last window
    if (quitting || loader.waiting || !isPanel(w.webContents.getURL(), origin())) return;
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
    windowIcons.delete(w);
    loader.dispose();
    stopHiddenWatch();
    win = null;
  });

  const contents = w.webContents;
  guardContents(contents);
  contents.on("did-fail-load", (_event, code, _description, failed, isMainFrame) => {
    loader.onFailLoad(code, failed, isMainFrame);
  });
  contents.on("did-navigate", (_event, url, code) => {
    loader.onNavigate(url, code);
  });
  contents.on("did-finish-load", openLink);
  contents.on("render-process-gone", () => {
    loader.onRenderProcessGone();
  });
  contents.on("before-input-event", (event, input) => {
    if (input.type !== "keyDown") return;
    const key = input.key.toLowerCase();
    if (key === "f5" || (input.control && key === "r")) {
      event.preventDefault();
      loader.reload();
    } else if (input.control && input.shift && key === "i") {
      event.preventDefault();
      toggleDevTools(contents);
    }
  });

  win = w;
  if (url) loader.load(url);
  else loader.showWaiting();
  return w;
}

/**
 * A second open: focus the window; an address with `#…` or of another service port is loaded in it. Without an
 * address (the Start menu, the taskbar) a window that waits asks the service again and may start it.
 */
function reopen(given: string | undefined): void {
  if (!win || win.isDestroyed()) {
    const url = given ? ready.accept(given) : undefined;
    // before ready the whenReady callback creates the window
    if (!app.isReady()) {
      loader.target = url ?? loader.target;
      return;
    }
    if (url) {
      loader.target = url;
      createWindow(url);
    } else {
      loader.userStart();
    }
    return;
  }
  loader.reopen(given);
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
    if (next.taktExe) exe = next.taktExe;
    link = panelLink(next) ?? link;
    reopen(next.url);
  });

  // the colours of the title bar from any panel window (the main one, a torn-off console): its own overlay
  ipcMain.on("takt:title-bar", (event, value: unknown) => {
    const sender = BrowserWindow.fromWebContents(event.sender);
    if (!sender || sender.isDestroyed() || !isPanel(event.senderFrame?.url ?? "", origin())) return;
    const v = value as { color?: unknown; symbolColor?: unknown } | null;
    if (!v || !isHexColor(v.color) || !isHexColor(v.symbolColor)) return;
    sender.setTitleBarOverlay({ color: v.color, symbolColor: v.symbolColor, height: OVERLAY_HEIGHT });
  });

  // the composited taskbar icon with the waiting count (setOverlayIcon hardcodes 16x16 in Electron and blurs on HiDPI)
  ipcMain.on("takt:badge", (event, value: unknown) => {
    const sender = BrowserWindow.fromWebContents(event.sender);
    if (!sender || sender.isDestroyed() || !isPanel(event.senderFrame?.url ?? "", origin())) return;
    const v = (value ?? {}) as { count?: unknown; dataUrl?: unknown; description?: unknown; frames?: unknown };
    const badge = parseBadge(v.count, v.dataUrl, v.description, v.frames);
    if (!badge) return;
    if (badge.count === 0 || !("dataUrl" in badge)) {
      applyWindowIcon(sender, getDefaultIcon());
      return;
    }
    const image = buildBadgeIcon(badge.count, badge.dataUrl, badge.frames);
    if (!image.isEmpty()) applyWindowIcon(sender, image);
  });

  // the folder of a new project ("Add project" of the panel): the system picker over the panel window
  ipcMain.handle("takt:pick-folder", async (event): Promise<string | null> => {
    const sender = BrowserWindow.fromWebContents(event.sender);
    if (!sender || sender.isDestroyed() || !isPanel(event.senderFrame?.url ?? "", origin())) return null;
    const picked = await dialog.showOpenDialog(sender, { properties: ["openDirectory"] });
    return picked.canceled || picked.filePaths.length === 0 ? null : picked.filePaths[0];
  });

  // the projects of the panel and what the user opens there: the jump list
  const jump = jumpList();
  ipcMain.on("takt:projects", (event, value: unknown) => {
    if (isPanel(event.senderFrame?.url ?? "", origin())) jump?.setProjects(value);
  });
  ipcMain.on("takt:project-opened", (event, key: unknown) => {
    if (isPanel(event.senderFrame?.url ?? "", origin())) jump?.opened(key);
  });
  ipcMain.on("takt:retry-start", (event) => {
    if (!isWaitingPage(event.senderFrame?.url ?? "")) return;
    if (usingTempUserData) {
      if (exe) {
        const outcome = runMigrateHome(exe);
        if (!outcome.ok) {
          migrationError = outcome.error;
          loader.setError(outcome.error);
          return;
        }
      }
      app.relaunch();
      quit();
      return;
    }
    loader.retryStart();
  });

  // torn-off console windows outlive the main window: the app quits when the last window closes (a hidden main
  // window is not closed: it keeps the shell running until the service stops)
  app.on("window-all-closed", () => quit());
  app.on("before-quit", () => {
    quitting = true;
  });
  app.on("will-quit", cleanupBadgeTempDir);

  void app.whenReady().then(() => {
    Menu.setApplicationMenu(null);
    screen.on("display-metrics-changed", (_event, _display, changedMetrics) => {
      if (changedMetrics.includes("scaleFactor")) refreshWindowIcons();
    });
    // every permission is denied, except a write to the clipboard (the copy buttons of the panel) and a read of it
    // (the panel keeps the image that Alt+V pastes into a console, to show it on a click on "[Image #N]")
    const allowed = new Set(["clipboard-sanitized-write", "clipboard-read"]);
    session.defaultSession.setPermissionRequestHandler((_wc, permission, callback) => callback(allowed.has(permission)));
    session.defaultSession.setPermissionCheckHandler((_wc, permission) => allowed.has(permission));
    if (migrationError) {
      createWindow(undefined);
      loader.setError(migrationError);
    } else if (loader.target) {
      createWindow(loader.target);
    } else {
      loader.userStart(); // the window opens after the ping: the panel at once when the service runs
    }
  });
}
