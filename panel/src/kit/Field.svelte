<script lang="ts">
  import type { HTMLInputAttributes } from "svelte/elements";

  /** A one-line input. `hint` is the unit or the note after it. */
  interface Props extends HTMLInputAttributes {
    value?: string | number | null;
    mono?: boolean;
    width?: string;
    hint?: string;
  }
  let { value = $bindable(), mono = false, width = "100%", hint, type = "text", ...rest }: Props = $props();
</script>

<span class="field"><input {...rest} {type} class={{ mono, number: type === "number" }} style:width bind:value />{#if hint}<span class="hint">{hint}</span>{/if}</span>

<style>
  .field { display: flex; align-items: center; gap: 8px; min-width: 0; }
  input { height: 34px; padding: 0 10px; min-width: 0; }
  input::placeholder { color: var(--faint); }
  input[readonly] { background: var(--surface-2); }
  .mono { font-family: var(--mono); font-size: 12.5px; }
  .number { font-variant-numeric: tabular-nums; }
  .hint { font-size: 13px; color: var(--muted); white-space: nowrap; }
</style>
