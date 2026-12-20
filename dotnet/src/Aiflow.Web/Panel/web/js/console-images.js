// Images pasted into a console tab. The CLI reads the system clipboard itself on Alt+V and prints "[Image #N]";
// the panel never gets the bytes, so on Alt+V it reads the clipboard image too and keeps it per tab (memory only).
// "[Image #N]" in the terminal is a link to the N-th image of the tab; a click opens it in the lightbox.
// Local panel only: in the hub the CLI reads the clipboard of the host, not of the browser.
import { SERVER } from "./core.js";
import { openLightbox } from "./lightbox.js";

const MAX = 20;
const RE = /\[Image #(\d+)\]/g;

function readUrl(blob) {
  return new Promise((ok, fail) => {
    const r = new FileReader();
    r.onload = () => ok(String(r.result));
    r.onerror = () => fail(r.error);
    r.readAsDataURL(blob);
  });
}

async function capture(c) {
  try {
    for (const it of await navigator.clipboard.read()) {
      const type = it.types.find(t => t.startsWith("image/"));
      if (!type || !c.imgs) continue;
      const src = await readUrl(await it.getType(type));
      if (!c.imgs) return;  // the tab was closed while the image was read
      c.imgs.set(++c.imgN, src);
      if (c.imgs.size > MAX) c.imgs.delete(c.imgs.keys().next().value);
      return;
    }
  } catch (e) { /* no permission, no Clipboard API or no image: the placeholder stays plain text */ }
}

export function conImages(c, term) {
  if (SERVER || !navigator.clipboard || !navigator.clipboard.read) return;
  c.imgs = new Map();
  c.imgN = 0;
  // the keystroke still goes to the CLI: the handler only observes it and returns true
  term.attachCustomKeyEventHandler((e) => {
    if (e.type === "keydown" && e.altKey && !e.ctrlKey && !e.metaKey && e.code === "KeyV") capture(c);
    return true;
  });
  term.registerLinkProvider({
    provideLinks(y, done) {
      const line = term.buffer.active.getLine(y - 1);
      if (!c.imgs || !c.imgs.size || !line) return done(undefined);
      const text = line.translateToString(true), links = [];
      for (const m of text.matchAll(RE)) {
        const n = Number(m[1]);
        if (!c.imgs.has(n)) continue;
        links.push({
          text: m[0],
          range: { start: { x: m.index + 1, y }, end: { x: m.index + m[0].length, y } },
          decorations: { pointerCursor: true, underline: true },
          activate: () => { const src = c.imgs && c.imgs.get(n); if (src) openLightbox(src, m[0]); }
        });
      }
      done(links.length ? links : undefined);
    }
  });
}
