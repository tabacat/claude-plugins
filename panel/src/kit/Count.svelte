<script lang="ts">
  /** How many things wait for the user; nothing at zero. */
  let { value, title }: { value: number; title?: string } = $props();
</script>

{#if value > 0}<span class="count" {title}>{value}</span>{/if}

<style>
  .count {
    display: inline-block; min-width: 16px; border-radius: 9px; padding: 0 6px; font-size: 12px; font-weight: 600; line-height: 1.35;
    text-align: center; font-variant-numeric: tabular-nums; background: var(--count-bg); color: var(--count-ink);
  }
</style>
