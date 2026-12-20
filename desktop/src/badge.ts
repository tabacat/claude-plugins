// The badge on the taskbar button: the panel draws a coloured circle with the number of tasks that wait for a human
// and sends it as a PNG data URL. The shell checks what the page sent before it makes an image of it.

const MAX_COUNT = 999;
const MAX_DATA_URL = 24 * 1024;
const MAX_DESCRIPTION = 120;
const PNG_DATA_URL = /^data:image\/png;base64,[A-Za-z0-9+/]+={0,2}$/;

export type BadgeRequest = { count: 0 } | { count: number; dataUrl: string; description: string };

/** The request of the page, or null when it is not valid: a count, and for a count above 0 a small PNG data URL. */
export function parseBadge(count: unknown, dataUrl: unknown, description: unknown): BadgeRequest | null {
  if (typeof count !== "number" || !Number.isInteger(count) || count < 0 || count > MAX_COUNT) return null;
  if (count === 0) return { count: 0 };
  if (typeof dataUrl !== "string" || dataUrl.length > MAX_DATA_URL || !PNG_DATA_URL.test(dataUrl)) return null;
  const text = typeof description === "string" && description.length <= MAX_DESCRIPTION ? description : "";
  return { count, dataUrl, description: text || `aiflow: ${count}` };
}
