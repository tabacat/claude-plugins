// Where the window may go. The window shows only the origin of the panel address it was started with; every other
// address goes to the default browser (http and https) or nowhere.

/** The address belongs to the panel: the same scheme, host and port as `origin`. */
export function isPanel(target: string, origin: string): boolean {
  try {
    const url = new URL(target);
    return (url.protocol === "http:" || url.protocol === "https:") && url.origin === origin;
  } catch {
    return false;
  }
}

/**
 * A console torn off the panel into its own window: `/terminal/<id>` of the panel origin, one path segment after
 * `/terminal/`. Only such an address and the one of `isPreviewWindow` may open a new window of the shell.
 */
export function isTerminalWindow(target: string, origin: string): boolean {
  if (!isPanel(target, origin)) return false;
  return /^\/terminal\/[^/]+$/.test(new URL(target).pathname);
}

/** The preview of the interface of a task in its own window: exactly `/preview` of the panel origin. */
export function isPreviewWindow(target: string, origin: string): boolean {
  return isPanel(target, origin) && new URL(target).pathname === "/preview";
}

/** What to do with an address outside the panel: open it in the default browser, or drop it. */
export function outside(target: string): "browser" | "drop" {
  try {
    const url = new URL(target);
    return url.protocol === "http:" || url.protocol === "https:" ? "browser" : "drop";
  } catch {
    return "drop";
  }
}

/** A colour of the title bar: only `#RRGGBB`. */
export function isHexColor(value: unknown): value is string {
  return typeof value === "string" && /^#[0-9a-fA-F]{6}$/.test(value);
}
