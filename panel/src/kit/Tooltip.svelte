<script lang="ts">
  /** The text over an element, without the delay of the system one. Shown by the `tip` attachment. */
  let { text, anchor, start = false }: { text: string; anchor: HTMLElement; start?: boolean } = $props();
  let width = $state(0);
  let height = $state(0);
  const GAP = 6;
  const EDGE = 8;
  const at = $derived.by(() => {
    const box = anchor.getBoundingClientRect();
    const left = Math.max(EDGE, Math.min(innerWidth - width - EDGE, start ? box.left : box.left + box.width / 2 - width / 2));
    const above = box.top - GAP - height;
    return { left, top: above < EDGE ? box.bottom + GAP : above };
  });
</script>

{#if text}
  <div role="tooltip" style:left="{at.left}px" style:top="{at.top}px" bind:offsetWidth={width} bind:offsetHeight={height}>{text}</div>
{/if}

<style>
  div {
    position: fixed; z-index: 90; width: max-content; max-width: min(360px, calc(100vw - 16px)); background: var(--tip-bg); color: var(--tip-ink);
    padding: 6px 10px; border-radius: 6px; font-size: 12.5px; line-height: 1.4; white-space: pre-line; overflow-wrap: anywhere;
    pointer-events: none; box-shadow: var(--sh-toast);
  }
</style>
