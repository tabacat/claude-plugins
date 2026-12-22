// A link to another site opens in the browser of the system: in the app window a new tab would have no address bar.
import { isSilent } from "./api.ts";
import type { Panel } from "./panel.svelte.ts";

/** Follows the clicks of the whole page, until the returned function stops it. On the server links stay links. */
export function followExternalLinks({ api, server }: Panel): () => void {
  if (server) return () => undefined;
  const clicked = (event: MouseEvent) => {
    if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.shiftKey || event.metaKey || event.altKey) return;
    const link = (event.target as Element | null)?.closest?.<HTMLAnchorElement>('a[target="_blank"]');
    if (!link || !/^https?:\/\//.test(link.href)) return;
    event.preventDefault();
    const { href } = link;
    api.action({ action: "open_url", value: href }).catch((error: unknown) => {
      if (!isSilent(error)) window.open(href, "_blank", "noopener");
    });
  };
  document.addEventListener("click", clicked);
  return () => document.removeEventListener("click", clicked);
}
