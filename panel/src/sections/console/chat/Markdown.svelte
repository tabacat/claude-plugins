<script lang="ts">
  import { parseMarkdown, type Inline } from "./markdown.ts";

  /** `onlink` opens a link: a task of this panel in the panel, any other address in the browser of the system. */
  let { text, onlink }: { text: string; onlink: (href: string) => void } = $props();
  const blocks = $derived(parseMarkdown(text));
</script>

{#snippet inline(parts: Inline[])}
  {#each parts as part, i (i)}{#if part.kind === "code"}<code>{part.text}</code>{:else if part.kind === "bold"}<b>{@render inline(part.parts)}</b>{:else if part.kind === "link"}<a href={part.href} rel="noopener noreferrer" onclick={(event) => { event.preventDefault(); onlink(part.href); }}>{@render inline(part.parts)}</a>{:else}{part.text}{/if}{/each}
{/snippet}
{#snippet items(list: Inline[][])}
  {#each list as item, i (i)}<li>{@render inline(item)}</li>{/each}
{/snippet}

<div>
  {#each blocks as block, i (i)}
    {#if block.kind === "code"}<pre><code>{block.text}</code></pre>
    {:else if block.kind === "list"}{#if block.ordered}<ol>{@render items(block.items)}</ol>{:else}<ul>{@render items(block.items)}</ul>{/if}
    {:else if block.kind === "heading"}<p><b>{@render inline(block.line)}</b></p>
    {:else}<p>{#each block.lines as line, n (n)}{#if n}<br />{/if}{@render inline(line)}{/each}</p>
    {/if}
  {/each}
</div>

<style>
  div { padding-left: 30px; overflow-wrap: anywhere; }
  p { margin: 0 0 6px; }
  ul, ol { margin: 0 0 6px; padding-left: 20px; }
  code { font: 12.5px/1.4 "JetBrains Mono", var(--mono); background: var(--surface-2); border-radius: 4px; padding: 0 4px; }
  pre { margin: 0 0 6px; background: var(--surface-2); border-radius: 6px; padding: 8px 10px; overflow-x: auto; }
  pre code { background: transparent; padding: 0; }
</style>
