<script lang="ts">
  import type { Snippet } from "svelte";
  import Glyph from "../Glyph.svelte";

  /** One quiet line for work that is folded away: a run of tool calls or a finished turn. */
  interface Props {
    open: boolean;
    failed?: boolean;
    /** With a line across the feed: all that is above the answer. */
    ruled?: boolean;
    ontoggle: () => void;
    children: Snippet;
  }
  let { open, failed = false, ruled = false, ontoggle, children }: Props = $props();
</script>

<button type="button" class={{ open, failed, ruled }} aria-expanded={open} onclick={ontoggle}>
  <span class="chevron"><Glyph name="unfold" /></span>{@render children()}
</button>

<style>
  /* The chevron stands at the left edge of the text; the background of the hover goes past it. */
  button {
    display: flex; align-items: center; gap: 8px; min-width: 0; min-height: 28px; margin-left: 20px; padding: 0 10px; border: 0; border-radius: 8px;
    background: transparent; font: inherit; font-size: 12.5px; line-height: normal; text-align: left; color: var(--ink-2); cursor: pointer;
  }
  button:hover { background: var(--soft-hover); color: var(--ink); }
  button:focus-visible { outline-offset: -2px; }
  .failed { color: var(--fail-text); }
  .ruled::after { content: ""; flex: 1; height: 1px; background: var(--line); }
  .chevron { display: inline-flex; color: var(--muted); transition: transform .12s; }
  .open .chevron { transform: rotate(90deg); }
</style>
