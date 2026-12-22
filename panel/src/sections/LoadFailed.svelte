<script lang="ts">
  import Button from "../kit/Button.svelte";
  import { T } from "../lib/lang.svelte.ts";

  /** A list did not load: why, and a button to try again. */
  let { message, onretry }: { message: string; onretry: () => void } = $props();
</script>

<div role="alert">
  <p>{message}</p>
  <Button onclick={onretry}>{T("Повторить", "Retry")}</Button>
</div>

<style>
  p { color: var(--fail); }
</style>
