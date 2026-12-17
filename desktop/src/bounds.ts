// The window bounds kept in `<userData>\window.json` between runs. Saved bounds on a monitor that is gone fall back to
// the default size on the primary display.

export interface Rect {
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface Size {
  width: number;
  height: number;
}

export interface Placement {
  /** The bounds to open with: no x and y means "centered by the system". */
  bounds: Size & Partial<Pick<Rect, "x" | "y">>;
  maximized: boolean;
}

export const DEFAULT_SIZE: Size = { width: 1320, height: 900 };

/** The smallest part of the window that must stay on a display: the title bar can still be grabbed. */
const MIN_VISIBLE = { width: 120, height: 40 };

const MIN_SIZE: Size = { width: 400, height: 300 };

function finite(value: unknown): value is number {
  return typeof value === "number" && Number.isFinite(value);
}

function overlap(a: Rect, b: Rect): Size {
  return {
    width: Math.min(a.x + a.width, b.x + b.width) - Math.max(a.x, b.x),
    height: Math.min(a.y + a.height, b.y + b.height) - Math.max(a.y, b.y),
  };
}

function fit(size: Size, area: Size): Size {
  return { width: Math.min(size.width, area.width), height: Math.min(size.height, area.height) };
}

/**
 * Where to open the window. `saved` is the parsed `window.json` (anything); `workAreas` are the work areas of the
 * displays, the primary one first.
 */
export function placement(saved: unknown, workAreas: readonly Rect[], size: Size = DEFAULT_SIZE): Placement {
  const primary = workAreas[0];
  const fallback: Placement = { bounds: primary ? fit(size, primary) : { ...size }, maximized: false };
  if (typeof saved !== "object" || saved === null) return fallback;
  const s = saved as Record<string, unknown>;
  if (!finite(s.x) || !finite(s.y) || !finite(s.width) || !finite(s.height)) return fallback;
  if (s.width < MIN_SIZE.width || s.height < MIN_SIZE.height) return fallback;
  const rect: Rect = { x: Math.round(s.x), y: Math.round(s.y), width: Math.round(s.width), height: Math.round(s.height) };
  const area = workAreas.find((a) => {
    const o = overlap(rect, a);
    return o.width >= MIN_VISIBLE.width && o.height >= MIN_VISIBLE.height;
  });
  if (!area) return fallback;
  const sized = fit(rect, area);
  // the title bar (the top edge) must be on the display
  const x = Math.min(Math.max(rect.x, area.x - sized.width + MIN_VISIBLE.width), area.x + area.width - MIN_VISIBLE.width);
  const y = Math.min(Math.max(rect.y, area.y), area.y + area.height - MIN_VISIBLE.height);
  return { bounds: { x, y, ...sized }, maximized: s.maximized === true };
}
