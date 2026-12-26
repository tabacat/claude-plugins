<script lang="ts">
  import { typedBlocks, visibleBlocks, type Range } from "./typed.ts";

  /**
   * A text as the user has typed it, with its quotes and code marked. Without `hidden` it is a sent message: every character
   * shows, only the `>` of a quote gives way to its bar.
   * Field.svelte lays it under the text that is being typed and gives the bold texts whose asterisks the field leaves out: they are left out here
   * too. Then bold words are marked, and a bar stands in the place of the `>`. That must not move a letter: there is no other font, weight or
   * padding inside of a line.
   */
  let { text, hidden }: { text: string; hidden?: readonly Range[] } = $props();
  const blocks = $derived(hidden ? visibleBlocks(text, hidden) : typedBlocks(text));
  const typing = $derived(!!hidden);
</script>

<!-- The <br> gives an empty last line its height. -->
{#each blocks as { kind, parts }, i (i)}
  <div class={[kind, { typing }]}>{#each parts as part, n (n)}{#if part.kind === "text" && !part.bold}{part.text}{:else}<span
    class={[part.kind, { bold: part.bold }]}>{part.text}</span>{/if}{/each}<br /></div>
{/each}

<style>
  div { --bar: var(--md-line, var(--line-strong)); white-space: pre-wrap; overflow-wrap: anywhere; }
  div.code, .quote:not(.typing) { margin: 0 -6px; padding: 0 6px; }
  .quote:not(.typing) { padding-left: 10px; box-shadow: inset 3px 0 0 var(--bar); }
  /* The bar says it already. The ">" has no width, but it is still in a copied text. */
  .quote:not(.typing) .mark:not(.bold) { font-size: 0; }
  div.code { background: var(--md-fill, var(--surface-2)); border-radius: 6px; }
  span.code { background: var(--md-fill, var(--surface-2)); border-radius: 3px; box-shadow: 0 0 0 1px var(--md-fill, var(--surface-2)); box-decoration-break: clone; -webkit-box-decoration-break: clone; }

  .typing.quote { color: var(--muted); }
  .typing .bold { -webkit-text-stroke: .04em currentColor; }
  .typing .mark.bold { color: var(--muted); }
  /* The bar stands in the place of the ">". The next lines of a long quote begin at the edge, so it has the height of one line. */
  .typing .mark:not(.bold) { position: relative; color: transparent; }
  .typing .mark:not(.bold)::before { content: ""; position: absolute; left: 0; top: 50%; width: 3px; height: 1lh; transform: translateY(-50%); background: var(--bar); }
</style>
