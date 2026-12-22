<script lang="ts">
  import type { Snippet } from "svelte";

  /** A field of a window with its name above it. */
  let { label, children }: { label: string; children: Snippet } = $props();
</script>

<label>{label}{@render children()}</label>

<style>
  label { display: flex; flex-direction: column; gap: 6px; font-size: 12.5px; font-weight: 600; }
  label :global(:is(input, select, textarea)) { height: auto; padding: 10px 12px; width: 100%; font-weight: 400; }
  label :global(textarea) { resize: vertical; min-height: 96px; }
  label :global(:is(input, select, textarea):focus-visible) { outline: none; box-shadow: var(--ring-field); }
</style>
