<script lang="ts">
  import { fullTime, time } from "../../../lib/format.ts";
  import { T } from "../../../lib/lang.svelte.ts";

  /** The line between two sessions of the coordinator: it does not know what is above. `at`: when the new one started. */
  let { at }: { at: string } = $props();
</script>

<div class="break" role="separator" aria-label={T("Новая сессия", "New session")}>
  <span class="text" title={fullTime(at)}>
    <b>{T("Новая сессия", "New session")}{time(at) ? ` · ${time(at)}` : ""}</b>
    <span>{T("Сообщения выше координатор не видит", "The coordinator does not see the messages above")}</span>
  </span>
</div>

<style>
  .break { display: flex; align-items: center; gap: 12px; margin: 14px 0; font-size: 12px; line-height: 1.4; color: var(--muted); }
  .break::before, .break::after { content: ""; flex: 1; min-width: 16px; height: 1px; background: var(--line-strong); }
  .text { display: flex; flex-direction: column; align-items: center; text-align: center; }
  b { font-weight: 600; color: var(--ink-2); }
</style>
