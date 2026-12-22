import type { Attachment } from "svelte/attachments";
import { on } from "svelte/events";

const FOCUSABLE = "a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), summary, [tabindex='0']";
const FIRST = "textarea, input:not([type=checkbox]), select, [data-submit]:not(:disabled)";

/** The open windows, the last one is on top. */
const open: HTMLElement[] = [];

/**
 * `{@attach modal(close)}` on the dark layer behind a window: takes the focus and keeps Tab inside, closes on Escape and on
 * a press on the layer, gives the focus back at the end. The element with `data-autofocus` gets the focus first.
 */
export function modal(onclose: () => void): Attachment<HTMLElement> {
  return (layer) => {
    const before = document.activeElement as HTMLElement | null;
    const focusable = () => [...layer.querySelectorAll<HTMLElement>(FOCUSABLE)].filter((el) => !el.closest("[hidden]"));
    open.push(layer);
    (layer.querySelector<HTMLElement>("[data-autofocus]") ?? layer.querySelector<HTMLElement>(FIRST) ?? focusable()[0])?.focus();

    const keydown = (event: KeyboardEvent) => {
      if (event.defaultPrevented) return;
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
        onclose();
      } else if (event.key === "Tab") {
        const list = focusable();
        const inside = layer.contains(document.activeElement);
        if (!list.length || (inside && document.activeElement !== (event.shiftKey ? list[0] : list.at(-1)))) return;
        event.preventDefault();
        (event.shiftKey ? list.at(-1) : list[0])?.focus();
      }
    };
    // `on` keeps the order with the handlers of the components inside: a list closes itself before its window does.
    const stops = [
      on(layer, "keydown", keydown),
      // The focused element can disappear or become disabled: then the keys go to the page.
      on(document, "keydown", (event) => {
        if (event.target === document.body && open.at(-1) === layer) keydown(event);
      }),
      on(layer, "mousedown", (event) => {
        if (event.target !== layer) return;
        event.preventDefault(); // else the press takes the focus away from the element that gets it back
        onclose();
      }),
    ];
    return () => {
      stops.forEach((stop) => stop());
      open.splice(open.indexOf(layer), 1);
      if (before?.isConnected) before.focus();
    };
  };
}
