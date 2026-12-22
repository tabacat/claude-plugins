import type { Terminal } from "@xterm/xterm";

const IDLE_MS = 700;
const HIDE_MS = 1000;
/** Mode 25 hides the cursor; xterm skips the unknown 9999, which marks the sequence as ours. */
const HIDE = "\x1b[?25;9999l";

/** The cursor does not blink while the user types and does not go out between two frames of the program. */
export class Cursor {
  readonly #term: Terminal;
  #blink: ReturnType<typeof setTimeout> | undefined;
  #hide: ReturnType<typeof setTimeout> | undefined;
  /** The program has asked to hide the cursor, and HIDE_MS has not passed. */
  #waits = false;

  /**
   * A frame of the program comes in one message that starts with "hide the cursor"; "show it" comes 50–400 ms later, often
   * after more frames. So hiding waits. The handlers are in the parser: they see the sequences in the order of the stream.
   */
  constructor(term: Terminal) {
    this.#term = term;
    term.parser.registerCsiHandler({ prefix: "?", final: "l" }, (mode) => {
      if (mode.length === 2 && mode[0] === 25 && mode[1] === 9999) {
        const skip = !this.#waits;
        this.#waits = false;
        return skip;
      }
      if (mode.length !== 1 || mode[0] !== 25) return false;
      if (!this.#waits) {
        this.#waits = true;
        clearTimeout(this.#hide);
        this.#hide = setTimeout(() => { if (this.#waits) term.write(HIDE); }, HIDE_MS);
      }
      return true;
    });
    term.parser.registerCsiHandler({ prefix: "?", final: "h" }, (mode) => {
      if (mode.length === 1 && mode[0] === 25) this.reset();
      return false;
    });
  }

  /** xterm starts the blinking again at each key, which looks like jerks: it stops until the typing does. */
  typed(): void {
    if (this.#term.options.cursorBlink) this.#term.options.cursorBlink = false;
    clearTimeout(this.#blink);
    this.#blink = setTimeout(() => { this.#term.options.cursorBlink = true; }, IDLE_MS);
  }

  reset(): void {
    clearTimeout(this.#hide);
    this.#waits = false;
  }

  dispose(): void {
    this.reset();
    clearTimeout(this.#blink);
  }
}
