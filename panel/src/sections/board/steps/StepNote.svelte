<script lang="ts">
  /** What happens, in two lines at most; the tooltip has it all. */
  let { text }: { text: string } = $props();
</script>

{#if text}<div title={text}>{text}</div>{/if}

<style>
  div {
    padding-left: 18px; font-size: 12.5px; line-height: 1.4; color: var(--ink-2); overflow-wrap: anywhere; white-space: pre-line;
    display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; line-clamp: 2; overflow: hidden;
  }
</style>
