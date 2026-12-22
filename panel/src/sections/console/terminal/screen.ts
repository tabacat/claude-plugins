// One terminal on the page: xterm.js, the socket to the service and the size that both agree on.
import type { Terminal } from "@xterm/xterm";
import type { Connections, Socket } from "../../../lib/connections.ts";
import { parseJson } from "../../../lib/storage.ts";
import { Output } from "./bytes.ts";
import { Cursor } from "./cursor.ts";
import { PastedImages } from "./images.ts";
import type { OpenTerminal } from "./xterm.ts";

export interface ScreenOwner {
  connections: Connections;
  token: string;
  /** The program still runs: a screen that has ended keeps its size, nobody would draw it again. */
  running(): boolean;
  /** The tab is on screen. */
  shown(): boolean;
  /** The last screen of the program stays when it ends. */
  keepsScreen(): boolean;
  /** The terminal is ready for the focus. */
  ready(): void;
  opened(): void;
  exited(code: number | null): void;
  /** The socket has closed. */
  closed(): void;
  openLink(uri: string): void;
  showImage(src: string, name: string): void;
}

interface Size {
  cols: number;
  rows: number;
}

type Message = { type: "size"; cols: number; rows: number; owner?: boolean } | { type: "exit"; code: number | null };

const encoder = new TextEncoder();
const isSize = (size: Size): boolean => Number.isInteger(size.cols) && Number.isInteger(size.rows);

export class Screen {
  /** The element of xterm; ConsoleBody puts it on the page. */
  readonly host: HTMLElement;
  readonly #owner: ScreenOwner;
  #opening: Promise<OpenTerminal> | null = null;
  #open: OpenTerminal | null = null;
  #cursor: Cursor | null = null;
  #images: PastedImages | null = null;
  #output: Output | null = null;
  #socket: Socket | null = null;
  /** Grows with each connection and disconnection: what an older one has waited for is of no use. */
  #run = 0;
  #disposed = false;
  #input = false;

  // One screen of a program can be in several windows; its size belongs to the window that was active last (`owner`). The
  // others show it in that size, and what was drawn for the owner does not wrap.
  /** Null until the service has said who the owner is. */
  #owns: boolean | null = null;
  #programSize: Size | null = null;
  /** The size of this window that the service already knows. */
  #sent = "";
  #fitted = false;
  #mirrors = false;

  constructor(owner: ScreenOwner) {
    this.#owner = owner;
    this.host = document.createElement("div");
  }

  get #term(): Terminal | null {
    return this.#open?.term ?? null;
  }

  /** Shows the terminal `id` of the service from the start of its output. Throws when xterm.js does not load. */
  async connect(id: string): Promise<void> {
    this.disconnect();
    const run = this.#run;
    const { term } = await this.#load();
    if (run !== this.#run) return;
    this.#owner.ready();
    this.reset();
    this.#owns = null;
    this.#programSize = null;
    this.#sent = "";
    this.#fitted = false;
    this.#socket = this.#owner.connections.socket(`/api/terminal/${encodeURIComponent(id)}/ws?token=${encodeURIComponent(this.#owner.token)}`, {
      opened: () => {
        this.#owner.opened();
        this.fit();
        const size = this.#ownSize() ?? { cols: term.cols, rows: term.rows };
        this.#sendSize(size, this.#owner.shown() && document.hasFocus() && this.#visible());
      },
      message: (data) => {
        if (typeof data === "string") this.#message(parseJson(data) as Message | null);
        else this.#output!.push(data, this.#owner.keepsScreen());
      },
      closed: () => {
        this.#socket = null;
        this.#owner.closed();
      },
    });
  }

  get connected(): boolean {
    return this.#socket !== null;
  }

  disconnect(): void {
    this.#run++;
    this.#socket?.close();
    this.#socket = null;
  }

  dispose(): void {
    this.disconnect();
    this.#disposed = true;
    this.#cursor?.dispose();
    this.#images?.dispose();
    this.#term?.dispose();
    this.#open = null;
    this.host.remove();
  }

  /** An empty screen: the service sends everything again, or the tab gets another session. */
  reset(): void {
    this.#term?.reset();
    this.#cursor?.reset();
    this.#output?.reset();
  }

  focus(): void {
    requestAnimationFrame(() => this.#term?.focus());
  }

  /** Without input the terminal is only for reading. */
  setInput(on: boolean): void {
    this.#input = on;
    if (this.#term) this.#term.options.disableStdin = !on;
  }

  send(bytes: Uint8Array<ArrayBuffer>): void {
    if (this.#owner.running()) this.#socket?.send(bytes);
  }

  /** The window became active: the program takes its size. */
  claim(): void {
    const size = this.#ownSize();
    if (size) this.#sendSize(size, true);
  }

  fit(): void {
    if (!this.#open || !this.#visible() || (this.#fitted && !this.#owner.running())) return;
    const { term, fit } = this.#open;
    this.#fitted = true;
    if (this.#owns === false && this.#programSize) {
      const own = this.#ownSize();
      if (own && this.#sent !== `${own.cols}x${own.rows}`) this.#sendSize(own); // used when this window becomes the owner
      const { cols, rows } = this.#programSize;
      if (term.cols !== cols || term.rows !== rows) {
        this.#mirrors = true;
        term.resize(cols, rows); // calls onResize before it returns
        this.#mirrors = false;
      }
    } else fit.fit();
    // The program has drawn a higher screen before: without this it stays moved down under a scroll bar.
    term.scrollToBottom();
  }

  /** xterm opens one time and then stays for the next consoles of the tab. */
  async #load(): Promise<OpenTerminal> {
    this.#opening ??= import("./xterm.ts").then(({ openTerminal }) => openTerminal(this.host, (uri) => this.#owner.openLink(uri)));
    let open: OpenTerminal;
    try {
      open = await this.#opening;
    } catch (error) {
      this.#opening = null;
      throw error;
    }
    if (this.#open) return open;
    const { term } = open;
    if (this.#disposed) {
      term.dispose();
      return open;
    }
    this.#open = open;
    this.#cursor = new Cursor(term);
    this.#output = new Output((bytes) => term.write(bytes));
    this.#images = new PastedImages(term, (src, name) => this.#owner.showImage(src, name));
    term.onData((text) => {
      this.#cursor?.typed();
      this.send(encoder.encode(text));
    });
    term.onBinary((text) => this.send(Uint8Array.from(text, (char) => char.charCodeAt(0) & 255)));
    term.onResize((size) => { if (!this.#mirrors) this.#sendSize(size); });
    term.textarea?.addEventListener("focus", () => this.claim());
    this.setInput(this.#input);
    return open;
  }

  #message(message: Message | null): void {
    if (message?.type === "size" && isSize(message)) {
      this.#programSize = { cols: message.cols, rows: message.rows };
      this.#owns = message.owner === true;
      this.fit();
    } else if (message?.type === "exit") this.#owner.exited(message.code);
  }

  #visible(): boolean {
    return !!this.#open && this.host.isConnected && this.host.offsetParent !== null;
  }

  /** The size that fits this window. A hidden element has none: xterm would propose 2×1. */
  #ownSize(): Size | null {
    if (!this.#visible()) return null;
    const size = this.#open!.fit.proposeDimensions();
    return size && isSize(size) && size.cols > 0 && size.rows > 0 ? { cols: size.cols, rows: size.rows } : null;
  }

  #sendSize({ cols, rows }: Size, claim = false): void {
    if (!this.#socket) return;
    this.#sent = `${cols}x${rows}`;
    this.#socket.send(JSON.stringify({ type: "resize", cols, rows, ...(claim ? { claim } : {}) }));
  }
}
