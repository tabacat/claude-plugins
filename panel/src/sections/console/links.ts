// Links that a program prints into a terminal and an agent writes into a chat.
import { isSilent } from "../../lib/api.ts";
import type { Panel } from "../../lib/panel.svelte.ts";

const LOOPBACK = ["127.0.0.1", "localhost", "[::1]"];

/** The service opens it in the browser of the system: a window of the desktop app would open it in itself. */
async function openOutside(panel: Panel, href: string): Promise<void> {
  try {
    await panel.api.action({ action: "open_url", value: href });
  } catch (error) {
    if (!isSilent(error)) window.open(href, "_blank", "noopener");
  }
}

/** A link to this panel (`aiflow status` prints them) opens here. In a console window there is nothing to open it in. */
export function openLink(panel: Panel, uri: string): void {
  if (!URL.canParse(uri, location.href)) return;
  const url = new URL(uri, location.href);
  if (url.protocol !== "http:" && url.protocol !== "https:") return;
  const here = url.origin === location.origin
    || (url.protocol === location.protocol && url.port === location.port && LOOPBACK.includes(url.hostname) && LOOPBACK.includes(location.hostname));
  if (here && !panel.terminal && url.pathname === "/" && url.hash.length > 1) location.hash = url.hash;
  else void openOutside(panel, url.href);
}
