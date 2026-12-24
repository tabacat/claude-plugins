// The bridge of the Windows window (desktop/src/preload.ts) and the count on the icon of the installed app.
import { T } from "./lang.svelte.ts";

export interface DesktopBridge {
  version?: string;
  /** Colours only as #RRGGBB. */
  setTitleBar?: (colors: { color: string; symbolColor: string }) => void;
  setBadge?: (count: number, image?: string, description?: string) => void;
  pickFolder?: () => Promise<string | null>;
  /** All projects of the service, the last changed first: the taskbar menu of the app shows some of them. */
  setProjects?: (projects: { key: string; name: string }[]) => void;
  /** The user opened the project: the menu shows first what is opened often. */
  projectOpened?: (key: string) => void;
}

declare global {
  interface Window {
    aiflowDesktop?: DesktopBridge;
  }
}

const channels = (color: string): number[] => (color.match(/[\d.]+/g) ?? []).map(Number);

/** `rgb(26, 33, 28)` of a computed style as `#1A211C`, as it looks under the colours of `scrims`. */
export function toHex(color: string, scrims: string[] = []): string {
  let parts = channels(color).slice(0, 3);
  for (const scrim of scrims) {
    const [r, g, b, alpha = 1] = channels(scrim);
    parts = parts.map((part, i) => part * (1 - alpha) + [r, g, b][i] * alpha);
  }
  return "#" + parts.map((part) => Math.round(part).toString(16).padStart(2, "0")).join("").toUpperCase();
}

/**
 * The window buttons get the colours of `header` under the open `scrims`: the system draws them above the page. The colours
 * are read from the painted element: a token holds `light-dark()`, and the window needs a colour.
 */
export function paintTitleBar(desktop: DesktopBridge | undefined, header: HTMLElement, scrims: string[]): void {
  if (!desktop?.setTitleBar) return;
  const style = getComputedStyle(header);
  desktop.setTitleBar({ color: toHex(style.backgroundColor, scrims), symbolColor: toHex(style.color, scrims) });
}

/** The scrollbar of the page is outside of every fixed layer too. Without `scrims` it keeps the look of the browser. */
export function paintScrollbar(scrims: string[]): void {
  const under = (color: string) => scrims.reduce((below, scrim) => {
    const [r, g, b, alpha = 1] = channels(scrim);
    return `color-mix(in srgb, rgb(${r} ${g} ${b}) ${alpha * 100}%, ${below})`;
  }, color);
  document.documentElement.style.setProperty("scrollbar-color", scrims.length ? `${under("var(--scroll-thumb)")} ${under("var(--scroll-track)")}` : "");
}

/** An orange circle with the number: the system's own badge is black in the Windows window. */
function badgeImage(count: number): string {
  const canvas = document.createElement("canvas");
  canvas.width = canvas.height = 32;
  const context = canvas.getContext("2d")!;
  context.fillStyle = "rgb(217, 89, 38)";
  context.beginPath();
  context.arc(16, 16, 15, 0, Math.PI * 2);
  context.fill();
  const text = count > 9 ? "9+" : String(count);
  context.fillStyle = "#fff";
  context.font = `bold ${text.length > 1 ? 16 : 22}px "Segoe UI", sans-serif`;
  context.textAlign = "center";
  context.textBaseline = "middle";
  context.fillText(text, 16, 17);
  return canvas.toDataURL("image/png");
}

export function setBadge(desktop: DesktopBridge | undefined, count: number): void {
  if (desktop?.setBadge)
    desktop.setBadge(count, count ? badgeImage(count) : "", count ? T(`aiflow: ждут вас — ${count}`, `aiflow: waiting for you: ${count}`) : "");
  else if (navigator.setAppBadge) (count ? navigator.setAppBadge(count) : navigator.clearAppBadge()).catch(() => undefined);
}
