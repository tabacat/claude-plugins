<script lang="ts" generics="V extends string">
  import { moveChoice } from "./radio.ts";

  /** A few short options joined into one switch: the period of a page. */
  interface Props {
    label: string;
    options: { value: V; label: string }[];
    value: V;
    onchange: (value: V) => void;
  }
  let { label, options, value, onchange }: Props = $props();
</script>

<div role="radiogroup" tabindex="-1" aria-label={label} onkeydown={(event) => moveChoice(event, "[role=radio]")}>
  {#each options as option (option.value)}
    <button type="button" role="radio" aria-checked={option.value === value} tabindex={option.value === value ? 0 : -1}
      onclick={() => option.value !== value && onchange(option.value)}>{option.label}</button>
  {/each}
</div>

<style>
  div { display: inline-flex; border: 1px solid var(--line-strong); border-radius: 8px; overflow: hidden; outline: none; }
  button { font: inherit; font-size: 12.5px; line-height: normal; border: 0; padding: 5px 12px; background: var(--surface); color: var(--ink-2); cursor: pointer; }
  button + button { border-left: 1px solid var(--line-strong); }
  button:hover { background: var(--surface-2); }
  button[aria-checked="true"] { background: var(--ink); color: var(--surface); }
  /* The frame cuts off an outline outside of the button. */
  button:focus-visible { outline-offset: -3px; }
</style>
