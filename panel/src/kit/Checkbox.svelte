<script lang="ts">
  import type { Snippet } from "svelte";
  import type { HTMLInputAttributes } from "svelte/elements";

  let { checked = $bindable(false), children, ...rest }: Omit<HTMLInputAttributes, "type"> & { children: Snippet } = $props();
</script>

<label><input {...rest} type="checkbox" bind:checked />{@render children()}</label>

<style>
  label { display: flex; align-items: center; gap: 10px; font-size: 13.5px; font-weight: 400; cursor: pointer; }
  input { width: 16px; height: 16px; margin: 3px 3px 3px 4px; accent-color: var(--ink); flex: none; }
</style>
