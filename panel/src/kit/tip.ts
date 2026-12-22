import { mount, unmount } from "svelte";
import type { Attachment } from "svelte/attachments";
import Tooltip from "./Tooltip.svelte";

/**
 * `{@attach tip("text")}`: the text over the element on hover and on keyboard focus. A text that can change while it is
 * shown is a function: `tip(() => text)`. `over` is the selector of a parent card: the text then stands over the card, at
 * its left edge.
 */
export function tip(text: string | (() => string), over?: string): Attachment<HTMLElement> {
  const read = typeof text === "function" ? text : () => text;
  return (element) => {
    let shown: object | null = null;
    const show = () => {
      const card = over ? element.closest<HTMLElement>(over) : null;
      shown ??= mount(Tooltip, { target: document.body, props: { anchor: card ?? element, start: !!card, get text() { return read(); } } });
    };
    const hide = () => {
      if (shown) void unmount(shown);
      shown = null;
    };
    const focus = () => {
      if (element.matches(":focus-visible")) show();
    };
    element.addEventListener("mouseenter", show);
    element.addEventListener("mouseleave", hide);
    element.addEventListener("focusin", focus);
    element.addEventListener("focusout", hide);
    document.addEventListener("scroll", hide, true);
    return () => {
      hide();
      element.removeEventListener("mouseenter", show);
      element.removeEventListener("mouseleave", hide);
      element.removeEventListener("focusin", focus);
      element.removeEventListener("focusout", hide);
      document.removeEventListener("scroll", hide, true);
    };
  };
}
