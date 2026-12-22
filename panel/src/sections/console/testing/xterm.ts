// Takes the place of ../terminal/xterm.ts in tests: jsdom has no canvas and no sizes.
import type { OpenTerminal } from "../terminal/xterm.ts";

type CsiHandler = (params: number[]) => boolean;
interface Link { text: string; activate(): void }

/** How many characters fit into the page. */
export const page = { cols: 100, rows: 30, fails: false };
export const terminals: FakeTerminal[] = [];

export class FakeTerminal {
  cols = 80;
  rows = 24;
  options: { disableStdin?: boolean; cursorBlink?: boolean } = { cursorBlink: true };
  /** What the program has drawn since the last reset. */
  text = "";
  disposed = false;
  readonly textarea = document.createElement("textarea");
  readonly host: HTMLElement;
  readonly csi: Record<string, CsiHandler> = {};
  readonly parser = { registerCsiHandler: ({ final }: { final: string }, handler: CsiHandler) => void (this.csi[final] = handler) };
  readonly buffer = { active: { getLine: () => ({ translateToString: () => this.text }) } };
  key: (event: KeyboardEvent) => boolean = () => true;
  #links: { provideLinks(y: number, done: (links?: Link[]) => void): void } | null = null;
  #data: ((text: string) => void)[] = [];
  #resize: ((size: { cols: number; rows: number }) => void)[] = [];

  constructor(host: HTMLElement) {
    this.host = host;
    host.append(this.textarea);
    // jsdom has no layout: an element is visible when nothing around it is hidden.
    Object.defineProperty(host, "offsetParent", { configurable: true, get: () => (host.isConnected && !host.closest("[hidden]") ? document.body : null) });
  }

  onData(listener: (text: string) => void) { this.#data.push(listener); }
  onBinary() {}
  onResize(listener: (size: { cols: number; rows: number }) => void) { this.#resize.push(listener); }
  attachCustomKeyEventHandler(handler: (event: KeyboardEvent) => boolean) { this.key = handler; }
  registerLinkProvider(provider: { provideLinks(y: number, done: (links?: Link[]) => void): void }) { this.#links = provider; }
  write(data: string | Uint8Array) { this.text += typeof data === "string" ? data : new TextDecoder().decode(data); }
  reset() { this.text = ""; }
  focus() { this.textarea.focus(); }
  scrollToBottom() {}
  dispose() { this.disposed = true; }
  resize(cols: number, rows: number) {
    if (cols === this.cols && rows === this.rows) return;
    Object.assign(this, { cols, rows });
    for (const listener of this.#resize) listener({ cols, rows });
  }

  /** The user types. */
  type(text: string) { for (const listener of this.#data) listener(text); }
  links(): Link[] {
    let found: Link[] = [];
    this.#links?.provideLinks(1, (links) => (found = links ?? []));
    return found;
  }
}

export async function openTerminal(host: HTMLElement): Promise<OpenTerminal> {
  if (page.fails) throw new Error("no xterm");
  const term = new FakeTerminal(host);
  terminals.push(term);
  const fit = { fit: () => term.resize(page.cols, page.rows), proposeDimensions: () => ({ cols: page.cols, rows: page.rows }) };
  return { term, fit } as unknown as OpenTerminal;
}
