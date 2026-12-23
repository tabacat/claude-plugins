<script lang="ts">
  import { isInside, typedBlocks, type Range } from "./typed.ts";

  /**
   * A text as the user has typed it, with its quotes and code marked. Without `selection` it is a sent message: every character shows.
   * Field.svelte lays it under the text that is being typed and gives the selection there, null without the focus. Then bold words are marked
   * too, and the `>` and the asterisks hide. That must not move a letter: a hidden one keeps its room, and there is no other font, weight or
   * padding inside of a line.
   */
  let { text, selection }: { text: string; selection?: Range | null } = $props();
  const blocks = $derived(typedBlocks(text));
  const typing = $derived(selection !== undefined);
</script>

<!-- The <br> gives an empty last line its height. -->
{#each blocks as { kind, parts }, i (i)}
  <div class={[kind, { typing }]}>{#each parts as part, n (n)}{#if part.kind === "text" && !part.bold}{part.text}{:else}<span
    class={[part.kind, { bold: part.bold, shown: part.bold && isInside(part.bold, selection) }]}>{part.text}</span>{/if}{/each}<br /></div>
{/each}

<style>
  div { --bar: var(--md-line, var(--line-strong)); white-space: pre-wrap; overflow-wrap: anywhere; }
  div.code, .quote:not(.typing) { margin: 0 -6px; padding: 0 6px; }
  .quote:not(.typing) { box-shadow: inset 3px 0 0 var(--bar); }
  div.code { background: var(--md-fill, var(--surface-2)); border-radius: 6px; }
  span.code { background: var(--md-fill, var(--surface-2)); border-radius: 3px; box-shadow: 0 0 0 1px var(--md-fill, var(--surface-2)); box-decoration-break: clone; -webkit-box-decoration-break: clone; }

  .typing.quote { color: var(--muted); }
  .typing .bold { -webkit-text-stroke: .04em currentColor; }
  .typing .mark { color: transparent; }
  .typing .mark.shown { color: var(--muted); }
  /* The bar stands in the place of the ">". The next lines of a long quote begin at the edge, so it has the height of one line. */
  .typing .mark:not(.bold) { position: relative; }
  .typing .mark:not(.bold)::before { content: ""; position: absolute; left: 0; top: 50%; width: 3px; height: 1lh; transform: translateY(-50%); background: var(--bar); }
</style>
