<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import type { Chat } from "./chat.svelte.ts";

  /** The messages that the agent has not got yet: it takes them between two steps or after its turn. */
  let { chat }: { chat: Chat } = $props();
  const queued = $derived(chat.phase === "ready" ? (chat.status?.queued ?? []) : []);
</script>

{#if queued.length}
  <div class="queue" role="group" aria-label={T("Ждут отправки", "Waiting to be sent")}>
    <span class="note">{chat.running ? T("Уйдёт, как только агент закончит текущий шаг", "Goes as soon as the agent ends its current step")
      : T("Уйдёт, когда сессия продолжится", "Goes when the session continues")}</span>
    {#each queued as message (message.id)}
      <div class="message">
        <span class="text">{message.text}</span>
        {#if !chat.readOnly}
          <button type="button" disabled={chat.unsending !== null} onclick={() => void chat.unsend(message)}
            title={T("Вернуть текст в поле ввода", "Return the text into the input field")}>{T("Отозвать", "Take back")}</button>
        {/if}
      </div>
    {/each}
  </div>
{/if}

<style>
  .queue { flex: none; margin: 0 14px 6px; display: flex; flex-direction: column; align-items: flex-end; gap: 4px; max-height: 30%; overflow-y: auto; }
  .note { font-size: 11.5px; color: var(--faint); }
  .message {
    display: flex; align-items: flex-start; gap: 10px; max-width: 85%; padding: 7px 8px 7px 12px; border: 1px dashed var(--line-strong); border-radius: 12px;
    font-size: 13px; line-height: 1.45; color: var(--muted);
  }
  .text {
    min-width: 0; white-space: pre-wrap; overflow-wrap: anywhere; display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 4;
    line-clamp: 4; overflow: hidden;
  }
  button { flex: none; border: 0; padding: 0 4px; border-radius: 4px; background: transparent; color: var(--ink); font: inherit; font-size: 12px; cursor: pointer; }
  button:hover:enabled { background: var(--soft-hover); }
  button:disabled { opacity: .5; cursor: default; }
</style>
