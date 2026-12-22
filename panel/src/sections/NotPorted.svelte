<script lang="ts">
  import { T } from "../lib/lang.svelte.ts";

  /** The place of a section whose task has not come yet. The last section task removes this file. */
  let { name }: { name: string } = $props();
</script>

<p>{T(`Раздел «${name}» ещё не перенесён`, `The section “${name}” is not ported yet`)}</p>

<style>
  p { margin: 0; padding: 16px; font-size: 13px; color: var(--muted); }
</style>
