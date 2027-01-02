// The badge on the taskbar button: the panel composites the app icon with the count of tasks waiting for a human
// and sends it as a PNG data URL. The shell checks what the page sent before applying it via setIcon.

const MAX_COUNT = 999;
const MAX_DATA_URL = 64 * 1024;
const MAX_DESCRIPTION = 120;
const MAX_FRAMES = 12;
const MAX_FRAMES_TOTAL = 256 * 1024;
const PNG_DATA_URL = /^data:image\/png;base64,[A-Za-z0-9+/]+={0,2}$/;

export type BadgeRequest =
  | { count: 0 }
  | { count: number; dataUrl: string; description: string; frames?: string[] };

/** The request of the page, or null when it is not valid: a count, a PNG data URL, and optional per-size PNG frames. */
export function parseBadge(count: unknown, dataUrl: unknown, description: unknown, frames?: unknown): BadgeRequest | null {
  if (typeof count !== "number" || !Number.isInteger(count) || count < 0 || count > MAX_COUNT) return null;
  if (count === 0) return { count: 0 };
  if (typeof dataUrl !== "string" || dataUrl.length > MAX_DATA_URL || !PNG_DATA_URL.test(dataUrl)) return null;
  const text = typeof description === "string" && description.length <= MAX_DESCRIPTION ? description : "";
  const desc = text || `Takt: ${count}`;
  if (frames === undefined) return { count, dataUrl, description: desc };
  if (!Array.isArray(frames) || frames.length === 0 || frames.length > MAX_FRAMES) return null;
  let total = 0;
  const validated: string[] = [];
  for (const frame of frames) {
    if (typeof frame !== "string" || !PNG_DATA_URL.test(frame)) return null;
    total += frame.length;
    if (total > MAX_FRAMES_TOTAL) return null;
    validated.push(frame);
  }
  return { count, dataUrl, description: desc, frames: validated };
}
