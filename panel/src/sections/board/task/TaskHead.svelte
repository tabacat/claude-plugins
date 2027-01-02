<script lang="ts">
  /** The id and the title of a task: one button that opens its session, or plain text when there is nothing to open. */
  interface Props {
    id: string;
    title: string;
    tip: string;
    /** The console shows a session of this task. */
    opened: boolean;
    onopen: (() => void) | null;
    strong?: boolean;
  }
  let { id, title, tip, opened, onopen, strong = false }: Props = $props();
</script>

{#snippet text()}<span class={["id", { strong }]}>{id}</span><span class={["title", { short: strong }]}>{title}</span>{/snippet}

{#if onopen}
  <button type="button" class={{ opened }} data-head title={tip} onclick={onopen}>
    {@render text()}
    <svg width="14" height="14" viewBox="0 0 16 16" aria-hidden="true">
      <rect x="1.5" y="2.5" width="13" height="11" rx="1.5" /><path d="M4.5 6.5l2 1.75-2 1.75M8.5 10.5h3" />
    </svg>
  </button>
{:else}
  <span class="head" {title}>{@render text()}</span>
{/if}

<style>
  button, .head {
    display: inline-flex; align-items: center; gap: 10px; min-width: 0; max-width: 100%; padding: 2px 6px; margin: -2px -4px; border: 0; border-radius: 6px;
    background: transparent; color: inherit; font: inherit; text-align: left;
  }
  button { cursor: pointer; }
  button:hover { background: var(--soft-hover); }
  button:hover .title { text-decoration: underline; text-decoration-color: var(--soft-line); text-underline-offset: 3px; }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  /* The title gives up its room first; the id is cut only when it alone does not fit next to the gap, and in the button next to the icon with its gap too. */
  .id { flex: none; max-width: calc(100% - 10px); font-size: 14.5px; font-weight: 600; color: var(--ink); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  button .id { max-width: calc(100% - 34px); }
  .strong { font-weight: 650; }
  .title { font-size: 13.5px; color: var(--ink-2); min-width: 0; max-width: 64ch; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .short { max-width: 56ch; }
  svg { flex: none; color: var(--muted); opacity: 0; transition: opacity .12s; fill: none; stroke: currentColor; stroke-width: 1.3; stroke-linecap: round; stroke-linejoin: round; }
  button:hover svg, button:focus-visible svg, .opened svg { opacity: 1; }
  .opened svg { color: var(--run); }
  @container board (max-width: 640px) {
    button, .head { flex-direction: column; align-items: flex-start; gap: 2px; padding: 0; margin: 0; width: 100%; }
    .id, button .id { max-width: 100%; padding-right: 30px; font-size: 13.5px; line-height: 1.3; }
    .title {
      max-width: 100%; font-size: 12.5px; line-height: 1.35; white-space: normal; overflow-wrap: anywhere;
      display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; line-clamp: 2;
    }
    svg { display: none; }
  }
  /* The whole title under the id. The place at the end of the first line is for the menu of the row. */
  :global([data-phone]) :is(button, .head) { flex-direction: column; align-items: flex-start; gap: 2px; }
  :global([data-phone]) .id { max-width: 100%; padding-right: 32px; white-space: normal; overflow-wrap: anywhere; }
  :global([data-phone]) .title { display: block; max-width: 100%; white-space: normal; overflow-wrap: anywhere; }
  :global([data-phone]) svg { display: none; }
</style>
