import type { Attachment } from "svelte/attachments";

interface Options {
  /** Over the anchor when there is room, else under it. */
  up?: boolean;
  /** At the right edge of the anchor, not at the left one. */
  end?: boolean;
  /** As wide as the anchor. */
  fill?: boolean;
  gap?: number;
  /** The most that it takes of the height, also when there is more room. */
  height?: number;
}

const EDGE = 8;

/**
 * An open list or window at its anchor, always whole inside the browser window: it goes to the side where it fits, and where
 * neither side has the room it takes the larger one and scrolls in itself. It lies over the page, so no scrolling parent cuts
 * it, and it follows the anchor. `onaway` closes it when the anchor is no longer on screen. The element needs `position: fixed`.
 */
export function beside(anchor: () => HTMLElement, onaway: () => void, { up = false, end = false, fill = false, gap = 4, height = Infinity }: Options = {}): Attachment<HTMLElement> {
  return (element) => {
    const { style } = element;
    let whole = 0; // the height without a limit: measured before the first one is set

    function place(): void {
      const at = anchor().getBoundingClientRect();
      if (fill) style.width = `${at.width}px`;
      whole = Math.min(height, Math.max(whole, element.offsetHeight));
      const above = Math.min(at.top - gap, innerHeight - EDGE) - EDGE;
      const top = Math.max(at.bottom + gap, EDGE);
      const below = innerHeight - EDGE - top;
      const over = up ? above >= whole || above >= below : below < whole && above > below;
      style.maxHeight = `${Math.max(0, Math.min(height, over ? above : below))}px`;
      style.top = over ? "auto" : `${top}px`;
      style.bottom = over ? `${innerHeight - EDGE - above}px` : "auto";
      style.left = `${Math.max(EDGE, Math.min(innerWidth - EDGE - element.offsetWidth, end ? at.right - element.offsetWidth : at.left))}px`;
    }

    // The top layer; a browser without it has the fixed position and the z-index of the element.
    element.popover = "manual";
    element.showPopover?.();
    place();
    // The anchor moves also without an event: its panel is moved or resized.
    let frame = requestAnimationFrame(function follow() {
      place();
      frame = requestAnimationFrame(follow);
    });
    const seen = "IntersectionObserver" in window ? new IntersectionObserver((entries) => {
      if (!entries.at(-1)!.isIntersecting) onaway();
    }) : null;
    seen?.observe(anchor());
    return () => {
      cancelAnimationFrame(frame);
      seen?.disconnect();
    };
  };
}
