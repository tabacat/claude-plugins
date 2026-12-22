<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import { toastError } from "../../kit/toast.svelte.ts";
  import { T } from "../../lib/lang.svelte.ts";

  /** A command for the user's own terminal, with a button that copies it. */
  let { code }: { code: string } = $props();
  const SHOWN_MS = 1500;
  let copied = $state(false);
  let timer: ReturnType<typeof setTimeout> | undefined;

  async function copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(code);
    } catch {
      return toastError(T("Не удалось скопировать", "Could not copy"));
    }
    copied = true;
    clearTimeout(timer);
    timer = setTimeout(() => (copied = false), SHOWN_MS);
  }
</script>

<code>{code}</code>
<Button class="copy" onclick={copy}>{copied ? T("Скопировано", "Copied") : T("Копировать", "Copy")}</Button>

<style>
  code { font-family: var(--mono-text); font-size: 12.5px; background: var(--surface-2); border-radius: 6px; padding: 5px 10px; overflow-wrap: anywhere; }
  code + :global(.copy) { min-height: 30px; padding: 0 10px; font-size: 12.5px; }
</style>
