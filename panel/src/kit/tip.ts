import { mount, unmount } from "svelte";
import type { Attachment } from "svelte/attachments";
import Tooltip from "./Tooltip.svelte";

/** `{@attach tip("text")}`: the text over the element on hover and on keyboard focus. */
export function tip(text: string): Attachment<HTMLElement> {
  return (anchor) => {
    let shown: object | null = null;
    const show = () => {
      if (!shown && text) shown = mount(Tooltip, { target: document.body, props: { text, anchor } });
    };
    const hide = () => {
      if (shown) void unmount(shown);
      shown = null;
    };
    const focus = () => {
      if (anchor.matches(":focus-visible")) show();
    };
    anchor.addEventListener("mouseenter", show);
    anchor.addEventListener("mouseleave", hide);
    anchor.addEventListener("focusin", focus);
    anchor.addEventListener("focusout", hide);
    document.addEventListener("scroll", hide, true);
    return () => {
      hide();
      anchor.removeEventListener("mouseenter", show);
      anchor.removeEventListener("mouseleave", hide);
      anchor.removeEventListener("focusin", focus);
      anchor.removeEventListener("focusout", hide);
      document.removeEventListener("scroll", hide, true);
    };
  };
}
