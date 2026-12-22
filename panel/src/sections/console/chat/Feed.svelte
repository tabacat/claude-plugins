<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import { ROLES } from "./roles.ts";
  import AskCard from "./AskCard.svelte";
  import type { Chat } from "./chat.svelte.ts";
  import { feedRows } from "./feed.ts";
  import Markdown from "./Markdown.svelte";
  import ToolCard from "./ToolCard.svelte";

  /** What was said and done in the session. It follows its end while the user has not scrolled up. */
  let { chat, role, note }: { chat: Chat; role: string; note: string } = $props();
  const NEAR = 40;
  const rows = $derived(feedRows(chat.events));
  const who = $derived(ROLES[role] ? role : "worker");
  const name = $derived(ROLES[who]!());
  let atEnd = true;

  function toggle(set: Set<string>, key: string) {
    if (!set.delete(key)) set.add(key);
  }

  /** New rows, an opened card and another size of the window all move the end. */
  function followEnd(feed: HTMLElement) {
    const observer = new ResizeObserver(() => { if (atEnd) feed.scrollTop = feed.scrollHeight; });
    observer.observe(feed);
    observer.observe(feed.firstElementChild!);
    return () => observer.disconnect();
  }
</script>

{#snippet pill(text: string, tone: string)}<div class={["pill", tone]}><span>{text}</span></div>{/snippet}

<div class="feed" role="log" aria-live="polite" {@attach followEnd}
  onscroll={({ currentTarget: feed }) => (atEnd = feed.scrollHeight - feed.scrollTop - feed.clientHeight < NEAR)}>
  <div class="rows">
    {#if chat.phase === "none"}
      {#if note}{@render pill(note, "system")}{/if}
    {:else if chat.phase === "loading" && !rows.length}
      <div class="empty">{T("Загружаю историю…", "Loading the history…")}</div>
    {:else if chat.phase === "gone"}
      <div class="empty">{T("Сессии нет: её запись удалена или не найдена.", "No session: its record is deleted or not found.")}</div>
    {:else}
      {#each rows as row (row.key)}
        {#if row.kind === "head"}
          <div class="role">
            <span class={["avatar", who]} aria-hidden="true">{name.charAt(0)}</span><span class="who">{name.toLowerCase()}</span>
            {#if row.model || row.effort}<span class="model">{[row.model, row.effort].filter(Boolean).join(" · ")}</span>{/if}
          </div>
        {:else if row.kind === "user"}
          <div class="user"><div>{row.text}</div></div>
        {:else if row.kind === "text"}
          <Markdown text={row.text} />
        {:else if row.kind === "tool"}
          <ToolCard tool={row.tool} open={chat.open.has(row.key)} whole={chat.whole.has(row.key)} ontoggle={() => toggle(chat.open, row.key)}
            onwhole={() => chat.whole.add(row.key)} />
        {:else if row.kind === "ask"}
          <AskCard {chat} ask={row.ask} answer={row.answer} />
        {:else}
          {@render pill(row.text, row.tone)}
        {/if}
      {/each}
      {#if chat.phase === "error"}{@render pill(T("Нет связи со службой — переподключаюсь…", "No connection to the service — reconnecting…"), "error")}{/if}
    {/if}
  </div>
</div>

<style>
  .feed { flex: 1; min-height: 0; overflow-y: auto; padding: 16px 18px 8px; font-size: 13.5px; line-height: 1.55; }
  .rows { display: flex; flex-direction: column; gap: 10px; min-height: 100%; }
  .empty { margin: auto; color: var(--muted); font-size: 13px; }
  .user { display: flex; justify-content: flex-end; }
  .user div {
    max-width: 82%; background: var(--tip-bg); color: var(--tip-ink); border-radius: 14px 14px 4px 14px; padding: 8px 12px; white-space: pre-wrap;
    overflow-wrap: anywhere;
  }
  .role { display: flex; align-items: center; gap: 8px; margin-top: 6px; font-size: 12.5px; }
  .avatar { flex: none; width: 22px; height: 22px; border-radius: 50%; font-size: 11.5px; font-weight: 650; display: inline-flex; align-items: center; justify-content: center; }
  .planner { background: var(--goal); color: var(--on-goal); }
  .worker { background: var(--run); color: var(--on-run); }
  .reviewer { background: var(--ok-fill); color: var(--ok-text); }
  .coordinator { background: var(--wait-fill); color: var(--wait-text); }
  .who { font-weight: 600; }
  .model { color: var(--muted); }
  .pill { display: flex; justify-content: center; }
  .pill span { background: var(--surface-2); color: var(--ink-2); border-radius: 999px; padding: 3px 12px; font-size: 12px; }
  .system span { background: var(--goal-fill); color: var(--goal-text); }
  .error span { background: var(--fail-fill); color: var(--fail-text); }
</style>
