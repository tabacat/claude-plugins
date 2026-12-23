<script lang="ts">
  import type { HTMLTextareaAttributes } from "svelte/elements";
  import type { Range } from "./typed.ts";
  import Typed from "./Typed.svelte";

  /**
   * A text field that is as high as its text, from `lines` to ten lines; then it scrolls. The text that the user sees lies under it, with its
   * quotes, code and bold words marked: it gives the field its height. The field itself shows only the caret, the selection and the
   * spelling. The frame and the font are those of the place.
   */
  let { value = $bindable(), lines = 1, ...rest }: HTMLTextareaAttributes & { value: string; lines?: number } = $props();
  let area: HTMLTextAreaElement;
  let selection = $state.raw<Range | null>(null);
  const follow = () => (selection = document.activeElement === area ? [area.selectionStart, area.selectionEnd] : null);
</script>

<svelte:document onselectionchange={follow} />

<div class="field" style:--lines={lines}>
  <div class="under" aria-hidden="true"><Typed text={value} {selection} /></div>
  <textarea rows="1" bind:this={area} bind:value {...rest} onfocus={follow} onblur={follow}></textarea>
</div>

<style>
  /* The field scrolls, not the textarea: both texts move together and have the same width. */
  .field { flex: none; display: grid; min-height: calc(var(--lines) * 1lh); max-height: 10lh; overflow-y: auto; }
  .under, textarea { grid-area: 1 / 1; min-width: 0; padding: 0 6px; }
  .under { color: var(--ink); }
  .field:has(:disabled) .under { color: var(--muted); }
  /* position: above the bars of the quotes, so it takes the clicks there too */
  textarea {
    position: relative; width: 100%; height: 100%; margin: 0; border: 0; border-radius: 0; outline: 0; resize: none; overflow: hidden; background: transparent;
    color: transparent; caret-color: var(--ink); font: inherit; white-space: pre-wrap; overflow-wrap: anywhere;
  }
  textarea::placeholder { color: var(--faint); opacity: 1; }
  textarea::selection { color: transparent; background: color-mix(in srgb, var(--run) 30%, transparent); }
</style>
