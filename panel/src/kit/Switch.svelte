<script lang="ts">
  /** On or off. The owner changes `checked` in `onchange`: the switch does not move before that. */
  interface Props {
    checked: boolean;
    label: string;
    disabled?: boolean;
    onchange: (checked: boolean) => void;
  }
  let { checked, label, disabled = false, onchange }: Props = $props();
</script>

<button type="button" role="switch" aria-checked={checked} aria-label={label} {disabled} onclick={() => onchange(!checked)}><span></span></button>

<style>
  button { flex: none; position: relative; width: 36px; height: 20px; border-radius: 10px; border: 0; padding: 0; background: var(--ci-cancel); cursor: pointer; }
  span {
    position: absolute; top: 2px; left: 2px; width: 16px; height: 16px; border-radius: 50%; background: var(--on-run); box-shadow: var(--sh-knob);
    transition: left 160ms ease-out;
  }
  button[aria-checked="true"] { background: var(--run); }
  button[aria-checked="true"] span { left: 18px; }
  button:disabled { opacity: .45; cursor: not-allowed; }
  @media (prefers-reduced-motion: reduce) { span { transition: none; } }
</style>
