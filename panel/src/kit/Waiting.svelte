<script lang="ts">
  /** Nothing to show before the first answer: a pulsing dot with a title. `small` is one line for a list. */
  let { title, text, failed = false, small = false }: { title: string; text?: string; failed?: boolean; small?: boolean } = $props();
</script>

<div class={["waiting", failed && "failed", small && "small"]} role="status">
  <span class="dot"></span>
  <p class="title">{title}</p>
  {#if text && !small}<p>{text}</p>{/if}
</div>

<style>
  .waiting { display: flex; flex-direction: column; align-items: center; gap: 10px; padding: 72px 16px; text-align: center; }
  .dot { width: 12px; height: 12px; border-radius: 50%; background: var(--run); animation: pulse 1.6s ease-out infinite; }
  p { margin: 0; font-size: 13.5px; color: var(--muted); max-width: 52ch; }
  .title { margin-top: 6px; font-size: 17px; font-weight: 700; color: var(--ink); }
  .failed .dot { background: var(--fail-ring); animation: none; }
  .small { flex-direction: row; gap: 8px; padding: 10px 12px; text-align: left; }
  .small .dot { width: 8px; height: 8px; }
  .small .title { margin: 0; font-size: 13px; font-weight: 500; color: var(--muted); }
  @keyframes pulse {
    0% { box-shadow: 0 0 0 0 color-mix(in srgb, var(--pulse) 45%, transparent); }
    70% { box-shadow: 0 0 0 7px transparent; }
    100% { box-shadow: 0 0 0 0 transparent; }
  }
  @media (prefers-reduced-motion: reduce) {
    .dot { animation: none; }
    .waiting:not(.failed) .dot { box-shadow: 0 0 0 5px color-mix(in srgb, var(--pulse) 18%, transparent); }
  }
</style>
