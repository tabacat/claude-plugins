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
