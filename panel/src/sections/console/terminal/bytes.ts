// The output of a terminal between the socket and xterm.js.

const CARRY_MAX = 1 << 20;
const HELD_MAX = 1 << 20;
const LEAVES_SCREEN = /\x1b\[\?(?:1049|1047|47)l/;
const ENTERS_SCREEN = /\x1b\[\?(?:1049|1047|47)h/;

// One byte is one character: the places in the text are the places in the bytes.
const latin = new TextDecoder("latin1");

const TEXT = 0, ESC = 1, CSI = 2, STRING = 3, STRING_ESC = 4, INTERMEDIATE = 5;

/** The state after the byte that follows an ESC (also an ESC inside a string that `\` does not follow: the string has ended). */
function afterEsc(byte: number): number {
  if (byte === 0x5b) return CSI;
  if (byte === 0x5d || byte === 0x50 || byte === 0x58 || byte === 0x5e || byte === 0x5f) return STRING; // OSC, DCS, SOS, PM, APC
  if (byte >= 0x20 && byte <= 0x2f) return INTERMEDIATE;
  return byte === 0x1b ? ESC : TEXT;
}

/** How many bytes from the start end outside of a control sequence and of a UTF-8 character. */
export function completeLength(bytes: Uint8Array): number {
  let state = TEXT;
  let need = 0; // bytes that the current character still waits for
  let cut = 0;
  for (let i = 0; i < bytes.length; i++) {
    const byte = bytes[i]!;
    if (byte === 0x18 || byte === 0x1a) { state = TEXT; need = 0; } // CAN and SUB end any sequence
    else if (state === TEXT) {
      if (byte === 0x1b) { state = ESC; need = 0; }
      else if (need > 0 && (byte & 0xc0) === 0x80) need--;
      else need = byte >= 0xf0 && byte < 0xf8 ? 3 : byte >= 0xe0 && byte < 0xf0 ? 2 : byte >= 0xc0 && byte < 0xe0 ? 1 : 0;
    }
    else if (state === CSI) { if (byte >= 0x40 && byte <= 0x7e) state = TEXT; else if (byte === 0x1b) state = ESC; }
    else if (state === STRING) { if (byte === 0x07) state = TEXT; else if (byte === 0x1b) state = STRING_ESC; }
    else if (state === INTERMEDIATE) { if (byte >= 0x30 && byte <= 0x7e) state = TEXT; else if (byte === 0x1b) state = ESC; }
    else if (state === STRING_ESC && byte === 0x5c) state = TEXT;
    else state = afterEsc(byte);
    if (state === TEXT && need === 0) cut = i + 1;
  }
  return cut;
}

/**
 * Each write to xterm ends outside of a control sequence, so that the mark of the cursor (see cursor.ts), which is written
 * between two messages, does not break a sequence of the program.
 */
export class Output {
  readonly #write: (bytes: Uint8Array) => void;
  #carry = new Uint8Array(0);
  #held: Uint8Array[] | null = null;

  constructor(write: (bytes: Uint8Array) => void) {
    this.#write = write;
  }

  /** The service sends the whole output again: what waits here is old. */
  reset(): void {
    this.#carry = new Uint8Array(0);
    this.#held = null;
  }

  /** `keepScreen`: the last screen of the program stays when it leaves the alternate one. */
  push(chunk: Uint8Array, keepScreen: boolean): void {
    let all = chunk;
    if (this.#carry.length) {
      all = new Uint8Array(this.#carry.length + chunk.length);
      all.set(this.#carry);
      all.set(chunk, this.#carry.length);
    }
    const cut = all.length > CARRY_MAX ? all.length : completeLength(all); // an endless sequence goes as it is
    this.#carry = all.slice(cut);
    if (!cut) return;
    if (keepScreen) this.#screen(all.subarray(0, cut));
    else this.#write(all.subarray(0, cut));
  }

  /**
   * `attach` ends with the exit from the alternate screen and prints how to go on: only that line would stay of the session.
   * So the exit and everything after it wait. When the program enters the alternate screen again, they go to xterm.
   */
  #screen(bytes: Uint8Array): void {
    const text = latin.decode(bytes);
    let from = 0;
    if (this.#held) {
      const enters = text.search(ENTERS_SCREEN);
      const size = this.#held.reduce((sum, part) => sum + part.length, bytes.length);
      if (enters < 0 && size <= HELD_MAX) {
        this.#held.push(bytes);
        return;
      }
      for (const part of this.#held) this.#write(part);
      this.#held = null;
      if (enters < 0) return this.#write(bytes); // so much output: the program goes on without the alternate screen
      from = enters;
    }
    const leaves = text.slice(from).search(LEAVES_SCREEN);
    if (leaves < 0) return this.#write(bytes);
    if (from + leaves) this.#write(bytes.subarray(0, from + leaves));
    this.#held = [bytes.subarray(from + leaves)];
  }
}
