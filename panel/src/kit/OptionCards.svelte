<script lang="ts" generics="V extends string">
  import { moveChoice } from "./radio.ts";

  /** One of a few options that need an explanation: a card with a label and a text for each. */
  interface Props {
    label: string;
    options: { value: V; label: string; text?: string }[];
    value: V;
    onchange: (value: V) => void;
  }
  let { label, options, value, onchange }: Props = $props();
</script>

<div role="radiogroup" tabindex="-1" aria-label={label} onkeydown={(event) => moveChoice(event, "[role=radio]")}>
  {#each options as option (option.value)}
    <button type="button" role="radio" aria-checked={option.value === value} tabindex={option.value === value ? 0 : -1}
      onclick={() => option.value !== value && onchange(option.value)}>
      <span class="dot"></span>
      <span class="text"><b>{option.label}</b>{#if option.text}<span>{option.text}</span>{/if}</span>
    </button>
  {/each}
</div>

<style>
  div { display: flex; flex-direction: column; gap: 8px; outline: none; }
  button {
    display: flex; align-items: flex-start; gap: 12px; padding: 12px 14px; border-radius: 10px; color: var(--ink); background: var(--surface);
    border: 1px solid var(--rule); font: inherit; font-size: 13px; line-height: 1.45; text-align: left; cursor: pointer;
  }
  button:hover { border-color: var(--ctl-hover); }
  button[aria-checked="true"] { background: var(--focus-bg); border-color: var(--run); }
  .dot { flex: none; margin-top: 2px; width: 16px; height: 16px; border-radius: 50%; border: 1.5px solid var(--st-off); }
  button[aria-checked="true"] .dot { border: 5px solid var(--run); }
  .text { display: flex; flex-direction: column; gap: 2px; }
  b { font-size: 13.5px; font-weight: 600; }
</style>
