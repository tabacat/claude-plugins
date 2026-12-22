<script lang="ts">
  import type { DotTone } from "./info.ts";

  /** The state of a session as a colour. `large`: the one in the header. */
  let { tone, large = false }: { tone: DotTone; large?: boolean } = $props();
</script>

<span class={["dot", tone, { large }]}></span>

<style>
  .dot { flex: none; width: 8px; height: 8px; border-radius: 50%; background: var(--st-off); }
  .large { width: 10px; height: 10px; background: var(--muted); }
  .run { background: var(--run); }
  .wait { background: var(--wait-ring); }
  .fail { background: var(--fail-ring); }
  .coordinator { background: var(--ink); }
  .large.run { box-shadow: 0 0 0 4px color-mix(in srgb, var(--run) 18%, transparent); }
</style>
