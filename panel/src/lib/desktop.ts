// The bridge of the Windows window (desktop/src/preload.ts) and the count on the icon of the installed app.
import { T } from "./lang.svelte.ts";

export interface DesktopBridge {
  version?: string;
  /** Colours only as #RRGGBB. */
  setTitleBar?: (colors: { color: string; symbolColor: string }) => void;
  setBadge?: (count: number, image?: string, description?: string, frames?: string[]) => void;
  pickFolder?: () => Promise<string | null>;
  /** All projects of the service, the last changed first: the taskbar menu of the app shows some of them. */
  setProjects?: (projects: { key: string; name: string }[]) => void;
  /** The user opened the project: the menu shows first what is opened often. */
  projectOpened?: (key: string) => void;
}

declare global {
  interface Window {
    taktDesktop?: DesktopBridge;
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

const ICON_SIZE = 128;
/** Standard Windows title-bar, taskbar, and Alt+Tab icon sizes across 100%-200% DPI. */
export const BADGE_SIZES = [16, 20, 24, 30, 32, 36, 40, 48, 64, 128] as const;
const ICON_SRC = "/icon-192.png";

let baseIcon: HTMLImageElement | null | undefined;
let baseIconPromise: Promise<HTMLImageElement | null> | null = null;
let badgeSeq = 0;

function loadBaseIcon(): Promise<HTMLImageElement | null> {
  if (baseIcon !== undefined) return Promise.resolve(baseIcon);
  if (!baseIconPromise) {
    baseIconPromise = new Promise((resolve) => {
      const img = new Image();
      img.onload = () => {
        baseIcon = img;
        resolve(img);
      };
      img.onerror = () => {
        baseIcon = null;
        resolve(null);
      };
      img.src = ICON_SRC;
    });
  }
  return baseIconPromise;
}

function drawFallbackTile(context: CanvasRenderingContext2D, size: number): void {
  const r = Math.round(size * (26 / 128));
  context.fillStyle = "#1A202A";
  context.beginPath();
  context.moveTo(r, 0);
  context.arcTo(size, 0, size, size, r);
  context.arcTo(size, size, 0, size, r);
  context.arcTo(0, size, 0, 0, r);
  context.arcTo(0, 0, size, 0, r);
  context.closePath();
  context.fill();
}

/** Takt app icon at `size`x`size` composited with an orange notification badge in the bottom-right corner. */
function badgeImage(count: number, icon: HTMLImageElement | null, size: number): string | null {
  const canvas = document.createElement("canvas");
  canvas.width = canvas.height = size;
  const context = canvas.getContext("2d");
  if (!context) return null;
  context.imageSmoothingEnabled = true;
  context.imageSmoothingQuality = "high";
  if (icon) context.drawImage(icon, 0, 0, size, size);
  else drawFallbackTile(context, size);

  const text = count > 9 ? "9+" : String(count);
  const small = size <= 32;
  const outerR = small ? Math.round(size * 0.36) : Math.round(size * (39 / 128));
  const border = small ? 1 : Math.max(1, Math.round(size * (4 / 128)));
  const innerR = outerR - border;
  const cx = small ? size - outerR : size - outerR - Math.max(1, Math.round(size / 128));
  const cy = cx;

  context.fillStyle = "#10141C";
  context.beginPath();
  context.arc(cx, cy, outerR, 0, Math.PI * 2);
  context.fill();

  context.fillStyle = "rgb(217, 89, 38)";
  context.beginPath();
  context.arc(cx, cy, innerR, 0, Math.PI * 2);
  context.fill();

  const fontSize = small
    ? Math.max(8, Math.round(innerR * (text.length > 1 ? 1.15 : 1.55)))
    : Math.round(size * (text.length > 1 ? 34 / 128 : 46 / 128));
  const yOffset = small ? (size >= 24 ? 1 : 0.5) : Math.max(0.5, Math.round(size * (2 / 128)));
  context.fillStyle = "#fff";
  context.font = `bold ${fontSize}px "Segoe UI", sans-serif`;
  context.textAlign = "center";
  context.textBaseline = "middle";
  context.fillText(text, cx, cy + yOffset);
  return canvas.toDataURL("image/png");
}

export function setBadge(desktop: DesktopBridge | undefined, count: number): void {
  const seq = ++badgeSeq;
  if (desktop?.setBadge) {
    if (count <= 0) {
      desktop.setBadge(0, "", "");
      return;
    }
    const description = T(`Takt: ждут вас — ${count}`, `Takt: waiting for you: ${count}`);
    const emit = (icon: HTMLImageElement | null): void => {
      if (seq !== badgeSeq) return;
      const frames: string[] = [];
      let fallback: string | null = null;
      for (const size of BADGE_SIZES) {
        const frame = badgeImage(count, icon, size);
        if (!frame) return;
        frames.push(frame);
        if (size === ICON_SIZE) fallback = frame;
      }
      if (fallback) desktop.setBadge!(count, fallback, description, frames);
    };
    if (baseIcon !== undefined) emit(baseIcon);
    else void loadBaseIcon().then(emit);
  } else if (navigator.setAppBadge) {
    (count ? navigator.setAppBadge(count) : navigator.clearAppBadge()).catch(() => undefined);
  }
}
