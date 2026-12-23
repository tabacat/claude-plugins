<script lang="ts">
  import { onMount } from "svelte";
  import Button from "../../../kit/Button.svelte";
  import { chatFixture, fakePanel } from "../../../fixtures/index.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { Chat } from "../chat/chat.svelte.ts";
  import Input from "../chat/Input.svelte";
  import SessionBreak from "../chat/SessionBreak.svelte";
  import StaleNotice from "../chat/StaleNotice.svelte";

  /** A draft of the coordinator chat: the messages are only a picture, the notice and the line are the real components. */
  interface Props {
    stale?: boolean;
    /** The new session is on its way. */
    busy?: boolean;
    tokens?: number | null;
    /** The line, and what was said after it. */
    fresh?: "no" | "empty" | "talk";
    earlier?: boolean;
    width?: number;
  }
  let { stale = false, busy = false, tokens = 84_000, fresh = "no", earlier = false, width = 760 }: Props = $props();
  const HOUR = 3_600_000;
  const SID = "claude-5e1a2b3c";
  const panel = fakePanel({
    [`GET /api/session/${SID}/history`]: () => {
      const captured = chatFixture();
      return { ...captured, status: { ...captured.status, status: "idle" }, events: [] };
    },
  });
  const chat = new Chat(panel, "shop-api", null);
  onMount(() => {
    chat.bind(SID);
    return () => chat.stop();
  });
</script>

{#snippet user(text: string)}<div class="user">{text}</div>{/snippet}
{#snippet said(text: string)}<div class="said">{text}</div>{/snippet}

<div class="column" style:width="{width}px">
  <div class="feed">
    {#if earlier}<div class="earlier"><Button size="s" variant="quiet">{T("Показать более ранние сообщения", "Show earlier messages")}</Button></div>{/if}
    {@render user(T("Добавь подсказки в поиск", "Add suggestions to the search"))}
    {@render said(T("Поставил в очередь: search-suggest.", "Queued: search-suggest."))}
    {@render user(T("А экспорт в CSV уже в работе?", "Is the CSV export in progress?"))}
    {@render said(T("Да, csv-export на ревью.", "Yes, csv-export is in review."))}
    {#if fresh !== "no"}<SessionBreak at={new Date().toISOString()} />{/if}
    {#if fresh === "talk"}
      {@render user(T("Исправь опечатку в шапке", "Fix the typo in the header"))}
      {@render said(T("Поставил в очередь: header-typo.", "Queued: header-typo."))}
    {/if}
  </div>
  {#if stale}<StaleNotice idleMs={3.2 * HOUR} {tokens} {busy} onfresh={() => undefined} onclose={() => undefined} />{/if}
  <Input {chat} />
</div>

<style>
  .column { display: flex; flex-direction: column; height: 620px; max-width: 100%; padding-bottom: 8px; background: var(--surface); box-shadow: 0 0 0 1px var(--line); }
  .feed { flex: 1; min-height: 0; overflow-y: auto; display: flex; flex-direction: column; gap: 10px; padding: 16px 18px 32px; font-size: 13.5px; line-height: 1.55; }
  .earlier { display: flex; justify-content: center; }
  .user { align-self: flex-end; max-width: 82%; padding: 8px 12px; border-radius: 14px 14px 4px 14px; background: color-mix(in srgb, var(--ink) 11%, transparent); }
  .said { padding: 0 0 6px 30px; }
</style>
