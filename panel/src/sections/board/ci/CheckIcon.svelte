<script lang="ts">
  import type { Bucket } from "../model/ci.ts";

  let { bucket }: { bucket: Bucket } = $props();
</script>

<svg class={bucket} viewBox="0 0 16 16" aria-hidden="true">
  {#if bucket === "ok"}
    <circle class="fill" cx="8" cy="8" r="7" /><path class="mark" d="M4.8 8.2l2.1 2.1 4.3-4.6" />
  {:else if bucket === "fail"}
    <circle class="fill" cx="8" cy="8" r="7" /><path class="mark" d="M5.5 5.5l5 5M10.5 5.5l-5 5" />
  {:else if bucket === "action"}
    <circle class="fill" cx="8" cy="8" r="7" /><path class="mark" d="M8 4.3v4.4M8 11.2v.4" />
  {:else if bucket === "run"}
    <circle class="track" cx="8" cy="8" r="6.2" /><path class="arc" d="M8 1.8a6.2 6.2 0 0 1 6.2 6.2" />
  {:else if bucket === "queue"}
    <circle class="dashed" cx="8" cy="8" r="6.2" /><circle class="fill" cx="8" cy="8" r="1.6" />
  {:else if bucket === "cancel"}
    <circle cx="8" cy="8" r="6.3" /><path d="M3.8 12.2l8.4-8.4" />
  {:else}
    <circle class="skipped" cx="8" cy="8" r="6.3" /><path d="M5 8h6" stroke-linecap="round" />
  {/if}
</svg>

<style>
  svg { width: 16px; height: 16px; display: block; fill: none; stroke: var(--c); stroke-width: 1.6; --c: var(--ci-cancel); }
  .ok { --c: var(--hook-ok); }
  .fail { --c: var(--hook-fail); }
  .action, .queue { --c: var(--hook-wait); }
  .run { --c: var(--run); }
  .fill { fill: var(--c); stroke: none; }
  .mark { stroke: var(--hook-on); stroke-width: 1.7; stroke-linecap: round; stroke-linejoin: round; }
  .dashed { stroke-dasharray: 2.4 2.4; }
  .skipped { stroke: var(--ctl-hover); }
  .track { stroke: var(--live-line); stroke-width: 2; }
  .arc { stroke-width: 2; stroke-linecap: round; transform-origin: 8px 8px; }
  @media (prefers-reduced-motion: no-preference) { .arc { animation: spin 1s linear infinite; } }
  @keyframes spin { to { transform: rotate(360deg); } }
</style>
