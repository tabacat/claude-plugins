<script lang="ts">
  import { typedBlocks } from "./typed.ts";

  /**
   * A text as the user has typed it, with its quotes and code marked. Field.svelte lays it under the text that is being typed: the marks
   * must not move a letter, so no other font, weight or padding inside of a line.
   */
  let { text }: { text: string } = $props();
  const blocks = $derived(typedBlocks(text));
</script>

<!-- The <br> gives an empty last line its height. -->
{#each blocks as { kind, parts }, i (i)}
  <div class={kind}>{#each parts as part, n (n)}{#if part.code}<span class="inline">{part.text}</span>{:else}{part.text}{/if}{/each}<br /></div>
{/each}

<style>
  div { white-space: pre-wrap; overflow-wrap: anywhere; }
  .quote, .code { margin: 0 -6px; padding: 0 6px; }
  .quote { box-shadow: inset 3px 0 0 var(--md-line, var(--line-strong)); }
  .code { background: var(--md-fill, var(--surface-2)); border-radius: 6px; }
  .inline { background: var(--md-fill, var(--surface-2)); border-radius: 3px; box-shadow: 0 0 0 1px var(--md-fill, var(--surface-2)); box-decoration-break: clone; -webkit-box-decoration-break: clone; }
</style>
