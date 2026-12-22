<script lang="ts" generics="V extends string">
  import { moveChoice } from "./radio.ts";

  /** One of a few options that need an explanation: a card with a label and a text for each. */
  interface Props {
    label: string;
    options: { value: V; label: string; text?: string }[];
    value: V;
    disabled?: boolean;
    /** Side by side, on a narrow page under each other. */
    row?: boolean;
    onchange: (value: V) => void;
  }
  let { label, options, value, disabled = false, row = false, onchange }: Props = $props();
  /** Without a selected option the first one takes the focus. */
  const reachable = $derived(Math.max(0, options.findIndex((option) => option.value === value)));
</script>

<div class={{ row }} role="radiogroup" tabindex="-1" aria-label={label} onkeydown={(event) => moveChoice(event, "[role=radio]")}>
  {#each options as option, index (option.value)}
    <button type="button" role="radio" aria-checked={option.value === value} tabindex={index === reachable ? 0 : -1} {disabled}
      onclick={() => option.value !== value && onchange(option.value)}>
      <span class="dot"></span>
      <span class="text"><b>{option.label}</b>{#if option.text}<span>{option.text}</span>{/if}</span>
    </button>
  {/each}
</div>

<style>
  div { display: flex; flex-direction: column; gap: 8px; outline: none; }
  .row { flex-direction: row; }
  .row button { flex: 1 1 0; }
  @media (max-width: 720px) { .row { flex-direction: column; } }
  button {
    display: flex; align-items: flex-start; gap: 12px; padding: 12px 14px; border-radius: 10px; color: var(--ink); background: var(--surface);
    border: 1px solid var(--rule); font: inherit; font-size: 13px; line-height: 1.45; text-align: left; cursor: pointer;
  }
  button:hover { border-color: var(--ctl-hover); }
  button:disabled { opacity: .55; cursor: default; border-color: var(--rule); }
  button[aria-checked="true"] { background: var(--focus-bg); border-color: var(--run); }
  .dot { flex: none; margin-top: 2px; width: 16px; height: 16px; border-radius: 50%; border: 1.5px solid var(--st-off); }
  button[aria-checked="true"] .dot { border: 5px solid var(--run); }
  .text { display: flex; flex-direction: column; gap: 2px; }
  .text span { font-size: 12.5px; color: var(--muted); }
  b { font-size: 13.5px; font-weight: 600; }
</style>
