<script lang="ts">
  import { isInside, typedBlocks, type Range } from "./typed.ts";

  /**
   * A text as the user has typed it, with its quotes, code and bold words marked. Without `selection` it is a message that stands: its marks
   * take no room. Field.svelte lays it under the text that is being typed and gives the selection there, null without the focus. The marks
   * then must not move a letter: a hidden one keeps its room, and there is no other font, weight or padding inside of a line.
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
  div.quote { color: var(--muted); }
  div.quote:not(.typing) { padding-left: 12px; box-shadow: inset 3px 0 0 var(--bar); }
  div.code { margin: 0 -6px; padding: 0 6px; background: var(--md-fill, var(--surface-2)); border-radius: 6px; }
  span.code { background: var(--md-fill, var(--surface-2)); border-radius: 3px; box-shadow: 0 0 0 1px var(--md-fill, var(--surface-2)); box-decoration-break: clone; -webkit-box-decoration-break: clone; }
  .bold { font-weight: 650; }
  .mark { display: none; }

  .typing .bold { font-weight: inherit; -webkit-text-stroke: .04em currentColor; }
  .typing .mark { display: inline; color: transparent; }
  .typing .mark.shown { color: var(--muted); }
  /* The bar stands in the place of the ">". The next lines of a long quote begin at the edge, so it has the height of one line. */
  .typing .mark:not(.bold) { position: relative; }
  .typing .mark:not(.bold)::before { content: ""; position: absolute; left: 0; top: 50%; width: 3px; height: 1lh; transform: translateY(-50%); background: var(--bar); }
</style>
