<script lang="ts">
  /** Three dots: something runs. */
  let { label }: { label?: string } = $props();
</script>

<span class="dots" role={label ? "img" : undefined} aria-label={label} aria-hidden={label ? undefined : "true"}><i></i><i></i><i></i></span>

<style>
  .dots { display: inline-flex; gap: 3px; flex: none; }
  i { width: 4px; height: 4px; border-radius: 50%; background: currentColor; animation: blink 1.2s infinite ease-in-out; }
  i:nth-child(2) { animation-delay: .2s; }
  i:nth-child(3) { animation-delay: .4s; }
  @keyframes blink { 0%, 80%, 100% { opacity: .25; } 40% { opacity: 1; } }
  @media (prefers-reduced-motion: reduce) { i { animation: none; opacity: .6; } }
</style>
