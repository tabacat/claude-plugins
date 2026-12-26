// Which section and group of options the reader is at: the menu of the settings window marks them.

/** A section or a group at the top of the window is a little below its edge. */
const TOP = 24;

/** No section: the beginning of the window. No group: the beginning of the section. */
interface Place {
  section?: string;
  group?: string;
}

export class Spot {
  place = $state.raw<Place>({});
  /** A picked place stays the current one until the reader scrolls: a short last section cannot reach the top. */
  #held = false;

  pick(section: string, group?: string): void {
    this.place = { section, group };
    this.#held = true;
  }

  /** The next scroll marks the place again. */
  readonly release = (): void => void (this.#held = false);

  /** The scrolled box; its sections have `data-section`, the groups in them `data-group`. */
  readonly watch = (body: HTMLElement): (() => void) => {
    const scrolled = () => {
      if (!this.#held) this.place = placeAt(body);
    };
    // The scroll of a press sends the same `scroll` events as the reader, but none of these.
    const own = ["wheel", "touchmove", "pointerdown", "keydown"];
    body.addEventListener("scroll", scrolled, { passive: true });
    for (const name of own) body.addEventListener(name, this.release, { passive: true });
    return () => {
      body.removeEventListener("scroll", scrolled);
      for (const name of own) body.removeEventListener(name, this.release);
    };
  };
}

/** The last title above the reading line. The line is at the top, and on the last screen it goes down to the bottom: so each place has its turn. */
function placeAt(body: HTMLElement): Place {
  const rest = body.scrollHeight - body.clientHeight;
  const last = Math.min(rest, body.clientHeight);
  const down = last > 0 ? 1 - Math.min(1, (rest - body.scrollTop) / last) : 0;
  const line = body.getBoundingClientRect().top + TOP + down * body.clientHeight;
  const found = [...body.querySelectorAll<HTMLElement>("[data-section], [data-group]")].findLast((one) => one.getBoundingClientRect().top <= line);
  return { section: found?.closest<HTMLElement>("[data-section]")?.dataset.section, group: found?.dataset.group };
}
