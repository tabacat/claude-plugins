<script lang="ts">
  // Work that goes on, next to its text.
</script>

<svg viewBox="0 0 16 16" aria-hidden="true">
  <circle cx="8" cy="8" r="6" />
  <path d="M8 2a6 6 0 0 1 6 6" />
</svg>

<style>
  svg { width: 16px; height: 16px; flex: none; fill: none; stroke-width: 2; }
  circle { stroke: var(--live-line); }
  path { stroke: var(--run); stroke-linecap: round; transform-origin: 8px 8px; }
  @media (prefers-reduced-motion: no-preference) {
    path { animation: spin 1s linear infinite; }
  }
  @keyframes spin { to { transform: rotate(360deg); } }
</style>
