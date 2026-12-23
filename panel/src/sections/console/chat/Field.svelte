<script lang="ts">
  import type { HTMLTextareaAttributes } from "svelte/elements";
  import Typed from "./Typed.svelte";

  /**
   * A text field that is as high as its text, from `lines` to ten lines; then it scrolls. The same text lies under it, with its quotes
   * and code marked: it gives the field its height. The frame and the font are those of the place.
   */
  let { value = $bindable(), lines = 1, ...rest }: HTMLTextareaAttributes & { value: string; lines?: number } = $props();
</script>

<div class="field" style:--lines={lines}>
  <div class="under" aria-hidden="true"><Typed text={value} /></div>
  <textarea rows="1" bind:value {...rest}></textarea>
</div>

<style>
  /* The field scrolls, not the textarea: both texts move together and have the same width. */
  .field { flex: none; display: grid; min-height: calc(var(--lines) * 1lh); max-height: 10lh; overflow-y: auto; }
  .under, textarea { grid-area: 1 / 1; min-width: 0; padding: 0 6px; }
  .under { color: transparent; }
  textarea {
    width: 100%; height: 100%; margin: 0; border: 0; border-radius: 0; outline: 0; resize: none; overflow: hidden; background: transparent;
    font: inherit; white-space: pre-wrap; overflow-wrap: anywhere;
  }
  textarea:disabled { color: var(--muted); }
</style>
