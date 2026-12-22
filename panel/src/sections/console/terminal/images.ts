// Images that the user pastes into a terminal. The program reads the clipboard itself on Alt+V and prints "[Image #N]"; the
// panel never gets the bytes. So it reads the clipboard too, and "[Image #N]" becomes a link to the picture. Memory only.
import type { Terminal } from "@xterm/xterm";

const MAX = 20;
const MARK = /\[Image #(\d+)\]/g;

const readUrl = (blob: Blob): Promise<string> =>
  new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result));
    reader.onerror = () => reject(reader.error ?? new Error("not read"));
    reader.readAsDataURL(blob);
  });

export class PastedImages {
  #images: Map<number, string> | null = new Map();
  #count = 0;

  constructor(term: Terminal, show: (src: string, name: string) => void) {
    if (!navigator.clipboard?.read) return;
    term.attachCustomKeyEventHandler((event) => {
      if (event.type === "keydown" && event.altKey && !event.ctrlKey && !event.metaKey && event.code === "KeyV") void this.#capture();
      return true; // the key goes to the program as well
    });
    term.registerLinkProvider({
      provideLinks: (y, done) => {
        const text = term.buffer.active.getLine(y - 1)?.translateToString(true) ?? "";
        const links = [...text.matchAll(MARK)].filter((mark) => this.#images?.has(Number(mark[1]))).map((mark) => ({
          text: mark[0],
          range: { start: { x: mark.index + 1, y }, end: { x: mark.index + mark[0].length, y } },
          decorations: { pointerCursor: true, underline: true },
          activate: () => {
            const src = this.#images?.get(Number(mark[1]));
            if (src) show(src, mark[0]);
          },
        }));
        done(links.length ? links : undefined);
      },
    });
  }

  async #capture(): Promise<void> {
    try {
      for (const item of await navigator.clipboard.read()) {
        const type = item.types.find((name) => name.startsWith("image/"));
        if (!type) continue;
        const src = await readUrl(await item.getType(type));
        const images = this.#images;
        if (!images) return; // the tab was closed meanwhile
        images.set(++this.#count, src);
        if (images.size > MAX) images.delete(images.keys().next().value!);
        return;
      }
    } catch {
      // No permission or no image: "[Image #N]" stays plain text.
    }
  }

  dispose(): void {
    this.#images = null;
  }
}
