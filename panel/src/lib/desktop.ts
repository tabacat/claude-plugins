// The bridge of the Windows window (desktop/src/preload.ts) and the count on the icon of the installed app.
import { T } from "./lang.svelte.ts";

export interface DesktopBridge {
  version?: string;
  /** Colours only as #RRGGBB. */
  setTitleBar?: (colors: { color: string; symbolColor: string }) => void;
  setBadge?: (count: number, image?: string, description?: string) => void;
  pickFolder?: () => Promise<string | null>;
}

declare global {
  interface Window {
    aiflowDesktop?: DesktopBridge;
  }
}

/** `rgb(26, 33, 28)` of a computed style as `#1A211C`. */
export function toHex(color: string): string {
  const parts = color.match(/[\d.]+/g)?.slice(0, 3) ?? [];
  return "#" + parts.map((part) => Math.round(Number(part)).toString(16).padStart(2, "0")).join("").toUpperCase();
}

/**
 * The window buttons get the colours of `header`. They are read from the painted element: a token holds `light-dark()`,
 * and the window needs a colour.
 */
export function paintTitleBar(desktop: DesktopBridge | undefined, header: HTMLElement): void {
  if (!desktop?.setTitleBar) return;
  const style = getComputedStyle(header);
  desktop.setTitleBar({ color: toHex(style.backgroundColor), symbolColor: toHex(style.color) });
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
