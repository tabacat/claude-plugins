// Which group of the section the reader is at: the menu of the settings window marks it.

/** The group at the top of the window is a little below its edge. */
const TOP = 24;

export class Spot {
  /** Undefined: the beginning of the section. */
  group = $state<string | undefined>();
  /** A picked group stays the current one until the reader scrolls: a short last group cannot reach the top. */
  #held = false;

  pick(group?: string): void {
    this.group = group;
    this.#held = group !== undefined;
  }

  /** The scrolled box with the groups; each of them has `data-group`. */
  readonly watch = (body: HTMLElement): (() => void) => {
    const scrolled = () => {
      if (!this.#held) this.group = groupAt(body);
    };
    // The scroll of a press sends the same `scroll` events as the reader, but none of these.
    const release = () => void (this.#held = false);
    const own = ["wheel", "touchmove", "pointerdown", "keydown"];
    body.addEventListener("scroll", scrolled, { passive: true });
    for (const name of own) body.addEventListener(name, release, { passive: true });
    return () => {
      body.removeEventListener("scroll", scrolled);
      for (const name of own) body.removeEventListener(name, release);
    };
  };
}

/** The last group above the reading line. The line is at the top, and on the last screen it goes down to the bottom: so each group has its turn. */
function groupAt(body: HTMLElement): string | undefined {
  const rest = body.scrollHeight - body.clientHeight;
  const last = Math.min(rest, body.clientHeight);
  const down = last > 0 ? 1 - Math.min(1, (rest - body.scrollTop) / last) : 0;
  const line = body.getBoundingClientRect().top + TOP + down * body.clientHeight;
  return [...body.querySelectorAll<HTMLElement>("[data-group]")].findLast((group) => group.getBoundingClientRect().top <= line)?.dataset.group;
}
