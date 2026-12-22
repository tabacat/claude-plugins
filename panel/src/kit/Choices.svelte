<script lang="ts" module>
  export interface Choice<V extends string> {
    value: V;
    label: string;
    title?: string;
    /** Shown, but cannot be selected (dashed). */
    off?: boolean;
    /** Selected, but it no longer exists. */
    warn?: boolean;
  }
</script>

<script lang="ts" generics="V extends string">
  import { moveChoice } from "./radio.ts";

  /** One of a few short options, side by side. */
  interface Props {
    label: string;
    options: Choice<V>[];
    value: V;
    onchange: (value: V) => void;
  }
  let { label, options, value, onchange }: Props = $props();
  const reachable = $derived(options.some((option) => option.value === value && !option.off) ? value : options.find((option) => !option.off)?.value);
</script>

<div role="radiogroup" tabindex="-1" aria-label={label} onkeydown={(event) => moveChoice(event, "[role=radio]")}>
  {#each options as option (option.value)}
    <button type="button" role="radio" aria-checked={option.value === value} tabindex={option.value === reachable ? 0 : -1} title={option.title}
      class={{ off: option.off, warn: option.warn }} disabled={option.off} onclick={() => option.value !== value && onchange(option.value)}>{option.label}</button>
  {/each}
</div>

<style>
  div { display: flex; flex-wrap: wrap; gap: 4px; outline: none; }
  button {
    font: inherit; font-size: 12.5px; line-height: 1; height: 30px; padding: 0 10px; border-radius: 6px; white-space: nowrap; background: var(--surface);
    border: 1px solid var(--line-strong); color: var(--ink-2); font-weight: 500; cursor: pointer;
  }
  button:hover { background: var(--row-hover); }
  button[aria-checked="true"] { background: var(--st-badge); border-color: var(--run); color: var(--seg-on-ink); font-weight: 600; }
  .off, .off:hover { background: var(--row-soft); border-style: dashed; color: var(--faint); cursor: default; }
  .warn[aria-checked="true"] { background: var(--surface); border-color: var(--st-warn); color: var(--st-warn); }
</style>
