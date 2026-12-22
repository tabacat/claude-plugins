<script lang="ts">
  import type { Snippet } from "svelte";
  import type { HTMLButtonAttributes } from "svelte/elements";

  interface Props extends HTMLButtonAttributes {
    variant?: "secondary" | "primary" | "danger" | "ghost" | "quiet" | "link" | "icon";
    size?: "m" | "s";
    element?: HTMLButtonElement;
    children: Snippet;
  }
  let { variant = "secondary", size = "m", element = $bindable(), class: extra, children, ...rest }: Props = $props();
</script>

<button type="button" {...rest} class={["btn", variant, size, extra]} bind:this={element}>{@render children()}</button>

<style>
  .btn {
    font: inherit; font-size: 13px; font-weight: 500; line-height: 1; color: var(--ink); background: var(--surface);
    border: 1px solid var(--line-strong); border-radius: 8px; min-height: 34px; padding: 0 14px; cursor: pointer;
    display: inline-flex; align-items: center; justify-content: center; gap: 6px; white-space: nowrap;
  }
  .btn:hover { background: var(--surface-2); border-color: var(--ctl-hover); }
  .s { min-height: 28px; padding: 0 12px; font-size: 12.5px; border-radius: 6px; }
  .primary { background: var(--ink); color: var(--surface); border-color: var(--ink); }
  .primary:hover { background: var(--btn-hover); border-color: var(--btn-hover); }
  .danger { color: var(--w-fail); border-color: var(--fail-line); }
  .danger:hover { background: var(--fail-fill); border-color: var(--fail-ring); }
  .ghost { background: transparent; color: inherit; border-color: currentColor; }
  .ghost:hover { background: var(--ghost-hover); border-color: currentColor; }
  .quiet { background: transparent; color: var(--ink-2); border-color: transparent; }
  .quiet:hover { background: var(--step); border-color: transparent; }
  .link { background: none; border: 0; padding: 0; min-height: 0; font-size: 12.5px; text-decoration: underline; text-underline-offset: 3px; }
  .link:hover { background: none; }
  .icon { border: 0; background: transparent; padding: 6px; min-height: 0; color: var(--muted); border-radius: 6px; }
  .icon:hover { background: var(--surface-2); color: var(--ink); }
  .btn:focus-visible { outline: none; outline-offset: 0; box-shadow: var(--ring); }
  .btn:disabled, .btn:disabled:hover { opacity: .45; cursor: not-allowed; }
</style>
