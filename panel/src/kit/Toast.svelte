<script lang="ts">
  import { toasts } from "./toast.svelte.ts";

  function undo() {
    const run = toasts.undo?.run;
    toasts.hide();
    run?.();
  }
</script>

<!-- The text stays while it fades out, and the live region is in the page before the first message. -->
<div class={["toast", toasts.shown && "on", toasts.error && "error"]} role="status" aria-live="polite">
  <span>{toasts.text}</span>
  {#if toasts.undo}<button type="button" onclick={undo}>{toasts.undo.label}</button>{/if}
</div>

<style>
  .toast {
    position: fixed; left: 272px; bottom: 24px; z-index: 80; width: min(420px, calc(100vw - 32px)); min-height: 48px;
    display: flex; align-items: center; gap: 12px; padding: 8px 10px 8px 16px; border-radius: 10px; background: var(--toast-bg); color: var(--on-toast);
    font-size: 13.5px; box-shadow: var(--sh-toast); opacity: 0; transition: opacity .2s; pointer-events: none;
  }
  .error { background: var(--toast-err); }
  .on { opacity: 1; }
  .on:has(button) { pointer-events: auto; }
  span { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  button {
    background: none; border: 0; color: var(--toast-link); font: inherit; font-size: 13px; font-weight: 600; padding: 6px 8px; border-radius: 6px;
    line-height: 18px; cursor: pointer;
  }
  button:hover { background: var(--toast-hover); }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  @media (max-width: 860px) { .toast { left: 50%; transform: translateX(-50%); } }
</style>
