// xterm.js itself, in a part of the build of its own: it loads when the first terminal opens.
import { FitAddon } from "@xterm/addon-fit";
import { WebglAddon } from "@xterm/addon-webgl";
import { Terminal } from "@xterm/xterm";
import "@xterm/xterm/css/xterm.css";

const THEME = {
  background: "#181C19", foreground: "#E3E7E3", cursor: "#E3E7E3", cursorAccent: "#181C19", selectionBackground: "rgba(227, 231, 227, .28)",
};

export interface OpenTerminal {
  term: Terminal;
  fit: FitAddon;
}

/** `host` is on the page already: xterm measures a character when it opens. */
export async function openTerminal(host: HTMLElement, onlink: (uri: string) => void): Promise<OpenTerminal> {
  // With a font that comes later the grid would not match the text. Cascadia Mono is a font of the system.
  await document.fonts.load('14px "JetBrains Mono"').catch(() => undefined);
  const term = new Terminal({
    // Cascadia Mono first and lineHeight 1: with a higher line the block characters of a logo do not join. At 14 px a cell
    // has an even width on a screen with the scale 1.5; an odd one leaves a seam in the quadrant characters.
    fontFamily: '"Cascadia Mono", "JetBrains Mono", ui-monospace, Consolas, monospace', fontSize: 14, lineHeight: 1,
    cursorStyle: "bar", cursorWidth: 1, cursorInactiveStyle: "bar", cursorBlink: true, scrollback: 10_000, theme: THEME,
    // xterm's own handler asks with a dialog, and the browser then blocks the window that it opens.
    linkHandler: { activate: (_, uri) => onlink(uri), allowNonHttpProtocols: false },
  });
  const fit = new FitAddon();
  term.loadAddon(fit);
  term.open(host);
  try {
    // WebGL draws block characters exactly on the cell. Without it the DOM renderer stays.
    const webgl = new WebglAddon();
    webgl.onContextLoss(() => webgl.dispose());
    term.loadAddon(webgl);
  } catch {
    // no WebGL
  }
  return { term, fit };
}
