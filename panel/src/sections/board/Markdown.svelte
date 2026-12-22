<script lang="ts">
  import { type Inline, parseMarkdown } from "./model/markdown.ts";

  /** The text of an agent: a safe part of Markdown as elements, never as HTML. */
  let { text }: { text: string } = $props();
  const blocks = $derived(parseMarkdown(text));
</script>

{#snippet inline(parts: Inline[])}
  {#each parts as part, index (index)}
    {#if part.kind === "text"}{part.text}{:else if part.kind === "code"}<code>{part.text}</code>{:else if part.kind === "break"}<br />{:else if part.kind === "link"}<a href={part.url} target="_blank" rel="noopener noreferrer">{@render inline(part.parts)}</a>{:else}<svelte:element this={part.kind}>{@render inline(part.parts)}</svelte:element>{/if}
  {/each}
{/snippet}

<div>
  {#each blocks as block, index (index)}
    {#if block.kind === "code"}
      <pre><code>{block.text}</code></pre>
    {:else if block.kind === "list"}
      <svelte:element this={block.ordered ? "ol" : "ul"} class="list">
        {#each block.items as item, row (row)}<li>{@render inline(item)}</li>{/each}
      </svelte:element>
    {:else}
      <p class={block.kind}>{@render inline(block.parts)}</p>
    {/if}
  {/each}
</div>

<style>
  div > :global(:first-child) { margin-top: 0; }
  div > :global(:last-child) { margin-bottom: 0; }
  p { margin: 0 0 6px; }
  .heading { font-weight: 600; margin: 4px 0; }
  .list { margin: 0 0 6px; padding-left: 20px; }
  code { background: var(--surface-2); border-radius: 4px; padding: 0 4px; font-size: 12px; }
  pre { background: var(--surface-2); border-radius: 6px; padding: 6px 8px; margin: 0 0 6px; overflow-x: auto; max-width: 100%; }
  pre code { background: transparent; padding: 0; white-space: pre; }
  a { color: inherit; text-decoration: underline; }
</style>
