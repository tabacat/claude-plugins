<script lang="ts">
  import { parseMarkdown, type Inline } from "./markdown.ts";

  /**
   * `onlink` opens a link: a task of this panel in the panel, an address of a process of the task in its preview, any other one in the
   * browser of the system. `outside`: the user pressed it with Ctrl and wants the browser.
   */
  let { text, onlink }: { text: string; onlink: (href: string, outside: boolean) => void } = $props();
  const blocks = $derived(parseMarkdown(text));
</script>

{#snippet inline(parts: Inline[])}
  {#each parts as part, i (i)}{#if part.kind === "code"}<code>{part.text}</code>{:else if part.kind === "bold"}<b>{@render inline(part.parts)}</b>{:else if part.kind === "link"}<a href={part.href} rel="noopener noreferrer" onclick={(event) => { event.preventDefault(); onlink(part.href, event.ctrlKey || event.metaKey); }}>{@render inline(part.parts)}</a>{:else}{part.text}{/if}{/each}
{/snippet}
{#snippet items(list: Inline[][])}
  {#each list as item, i (i)}<li>{@render inline(item)}</li>{/each}
{/snippet}

<div class="markdown">
  {#each blocks as block, i (i)}
    {#if block.kind === "code"}<pre><code>{block.text}</code></pre>
    {:else if block.kind === "list"}{#if block.ordered}<ol start={block.start}>{@render items(block.items)}</ol>{:else}<ul>{@render items(block.items)}</ul>{/if}
    {:else if block.kind === "table"}
      <div class="table">
        <table>
          <thead><tr>{#each block.head as cell, n (n)}<th style:text-align={block.aligns[n]}>{@render inline(cell)}</th>{/each}</tr></thead>
          <tbody>
            {#each block.rows as row, r (r)}<tr>{#each row as cell, n (n)}<td style:text-align={block.aligns[n]}>{@render inline(cell)}</td>{/each}</tr>{/each}
          </tbody>
        </table>
      </div>
    {:else if block.kind === "heading"}<p><b>{@render inline(block.line)}</b></p>
    {:else}<p>{#each block.lines as line, n (n)}{#if n}<br />{/if}{@render inline(line)}{/each}</p>
    {/if}
  {/each}
</div>

<style>
  /* `--md-fill` and `--md-line`: the colours of code and of table lines on another background than that of the page. */
  .markdown { overflow-wrap: anywhere; }
  .markdown > :global(:last-child) { margin-bottom: 0; }
  p { margin: 0 0 6px; }
  ul, ol { margin: 0 0 6px; padding-left: 20px; }
  code { font: 12.5px/1.4 "JetBrains Mono", var(--mono); background: var(--md-fill, var(--surface-2)); border-radius: 4px; padding: 0 4px; }
  pre { margin: 0 0 6px; background: var(--md-fill, var(--surface-2)); border-radius: 6px; padding: 8px 10px; overflow-x: auto; }
  pre code { background: transparent; padding: 0; }
  /* A wide table scrolls; its words do not break into letters to fit. */
  .table { margin: 0 0 6px; overflow-x: auto; overflow-wrap: normal; }
  table { border-collapse: collapse; font-size: 13px; }
  th, td { border: 1px solid var(--md-line, var(--line-strong)); padding: 4px 9px; text-align: left; vertical-align: top; }
  th { background: var(--md-fill, var(--surface-2)); font-weight: 600; }
</style>
