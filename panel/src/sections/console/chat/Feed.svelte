<script lang="ts">
  import { tick, type Snippet } from "svelte";
  import Button from "../../../kit/Button.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { ROLES, senderOf } from "./roles.ts";
  import AskCard from "./AskCard.svelte";
  import type { Chat } from "./chat.svelte.ts";
  import Dots from "./Dots.svelte";
  import { arriving, feedRows, pastRows, runKey, toolArgument, type ToolItem } from "./feed.ts";
  import Markdown from "./Markdown.svelte";
  import OwnMessage from "./OwnMessage.svelte";
  import SessionBreak from "./SessionBreak.svelte";
  import ToolCard from "./ToolCard.svelte";
  import type { ToolEvent } from "./types.ts";
  import { workSummary, workTime } from "./work.ts";
  import WorkRow from "./WorkRow.svelte";

  /** What was said and done in the session, the messages that the agent has not got yet, then `children`. It follows its end while the user has not scrolled up. */
  let { chat, role, note, children }: { chat: Chat; role: string; note: string; children?: Snippet } = $props();
  const NEAR = 40;
  const all = $derived(feedRows(chat.events, chat.status?.status === "running" || chat.status?.status === "waiting"));
  const past = $derived(pastRows(chat.earlier));
  const rows = $derived([...past, ...all].filter((row) => (!row.fold || chat.open.has(row.fold)) && (!row.version || chat.open.has(row.version))));
  /** The user's last message of the stopped turn: it has the button, or the editor. An open editor stays also while a start is on its way. */
  const change = $derived(chat.editing ?? chat.editable);
  const changeable = $derived(change && all.findLast((row) => row.kind === "user" && row.own && row.turn === change.turn)?.key);
  /** The agent takes them between two steps or after its turn. */
  const queued = $derived(chat.status?.queued ?? []);
  /** The agent starts and gets them then: they stand above the line that says what it does. */
  const coming = $derived(arriving(chat.events, chat.status));
  const older = $derived(chat.earlier[0]?.previous);
  const who = $derived(ROLES[role] ? role : "worker");
  const name = $derived(ROLES[who]!());
  let atEnd = true;
  /** The next change of the size comes from a click on a row: the feed does not follow it, so the row stays under the pointer. */
  let held = false;
  const nearEnd = (feed: HTMLElement) => feed.scrollHeight - feed.scrollTop - feed.clientHeight < NEAR;

  function toggle(key: string) {
    if (!chat.open.delete(key)) chat.open.add(key);
    held = true;
    void tick().then(() => {
      if (!box) return;
      atEnd = nearEnd(box);
      if (box.scrollHeight <= box.clientHeight) held = false; // all is in view: the size of the rows does not change
    });
  }

  /** The only call of a run: when the next one joins it, the open card stays in view. */
  function toggleOnly(key: string) {
    toggle(key);
    if (chat.open.has(key)) chat.open.add(runKey(key));
    else chat.open.delete(runKey(key));
  }

  /** The turn ends while the user reads its work further up: that work stays open. */
  let lastFold: string | undefined;
  $effect.pre(() => {
    const fold = all.findLast((row) => row.kind === "fold")?.key;
    if (fold && fold !== lastFold && !atEnd) chat.open.add(fold);
    lastFold = fold;
  });

  /** The user has sent one more message that waits: the feed goes to its end, where the message is. */
  let waiting = 0;
  $effect.pre(() => {
    const own = queued.length + coming.filter(({ source }) => source !== "queue").length;
    if (own > waiting) atEnd = true;
    waiting = own;
  });

  /** Earlier messages come above what the user reads: that stays where it is. */
  let box: HTMLElement | undefined;
  $effect.pre(() => {
    void chat.earlier;
    if (!box || atEnd) return;
    const feed = box;
    const fromEnd = feed.scrollHeight - feed.scrollTop;
    void tick().then(() => (feed.scrollTop = feed.scrollHeight - fromEnd));
  });

  const lines = (tools: ToolItem[], key: "added" | "removed") =>
    tools.reduce((sum, { tool }) => sum + (tool.diff ?? []).reduce((own, file) => own + (file[key] || 0), 0), 0);

  /** New rows and another size of the window move the end. */
  function followEnd(feed: HTMLElement) {
    const observer = new ResizeObserver(() => {
      if (atEnd && !held) feed.scrollTop = feed.scrollHeight;
      held = false;
    });
    observer.observe(feed);
    observer.observe(feed.firstElementChild!);
    return () => observer.disconnect();
  }
</script>

{#snippet card({ key, tool }: ToolItem, ontoggle: () => void)}
  <ToolCard {tool} open={chat.open.has(key)} whole={chat.whole.has(key)} {ontoggle} onwhole={() => chat.whole.add(key)} />
{/snippet}
{#snippet changed(added: number, removed: number)}
  {#if added || removed}<span class="lines"><span class="plus">+{added}</span>{" "}<span class="minus">−{removed}</span></span>{/if}
{/snippet}
{#snippet cards(tools: ToolItem[])}
  {#each tools as item (item.key)}{@render card(item, () => toggle(item.key))}{/each}
{/snippet}
{#snippet run(key: string, tools: ToolItem[], live: ToolEvent | null, only = false)}
  {#if tools.length === 1}
    {@render card(tools[0]!, () => toggleOnly(tools[0]!.key))}
  {:else if only}
    {@render cards(tools)}
  {:else}
    <WorkRow open={chat.open.has(key)} failed={tools.at(-1)!.tool.status === "error"} ontoggle={() => toggle(key)}>
      {#if live}
        <span class="tool">{live.name}</span><code>{toolArgument(live)}</code><Dots label={T("идёт", "running")} />
      {:else}
        <span>{workSummary(tools.map(({ tool }) => tool))}</span>{@render changed(lines(tools, "added"), lines(tools, "removed"))}
      {/if}
    </WorkRow>
    {#if chat.open.has(key)}<div class="row nested">{@render cards(tools)}</div>{/if}
  {/if}
{/snippet}
{#snippet markdown(text: string)}<Markdown {text} onlink={(href, outside) => chat.openLink(href, outside)} />{/snippet}
{#snippet fromQueue(text: string)}
  <div class="user">
    <span class="from">{senderOf(role)}</span>
    <div>{@render markdown(text)}</div>
  </div>
{/snippet}
{#snippet pill(text: string, tone: string)}<div class={["pill", tone]}><span>{text}</span></div>{/snippet}

<div class="feed" role="log" aria-live="polite" {@attach followEnd} bind:this={box} onscroll={({ currentTarget: feed }) => (atEnd = nearEnd(feed))}>
  <div class="rows">
    {#if chat.phase === "none"}
      {#if note}{@render pill(note, "system")}{/if}
    {:else if chat.phase === "loading" && !rows.length}
      <div class="empty">{T("Загружаю историю…", "Loading the history…")}</div>
    {:else if chat.phase === "gone"}
      <div class="empty">{T("Сессии нет: её запись удалена или не найдена.", "No session: its record is deleted or not found.")}</div>
    {:else}
      {#if older}
        <div class="earlier">
          <Button size="s" variant="quiet" disabled={chat.loadingEarlier} onclick={() => void chat.showEarlier()}>
            {T("Показать более ранние сообщения", "Show earlier messages")}
          </Button>
        </div>
      {/if}
      {#each rows as row (row.key)}
        <div class={["row", { nested: row.fold || row.version, deep: row.fold && row.version }]}>
          {#if row.kind === "head"}
            <div class="role">
              <span class={["avatar", who]} aria-hidden="true">{name.charAt(0)}</span><span class="who">{name}</span>
            </div>
          {:else if row.kind === "user" && row.own}
            {#if change && row.key === changeable}
              <OwnMessage text={row.text} edit={change.rewind ? "rewind" : "correction"} replaces={row.replaces} saving={chat.editSaving}
                bind:draft={() => chat.editing?.text ?? null, (text) => { if (chat.editing) chat.editing.text = text ?? ""; }}
                onedit={() => chat.startEdit()} oncancel={() => (chat.editing = null)} onsave={() => void chat.saveEdit()} />
            {:else}
              <OwnMessage text={row.text} replaces={row.replaces} />
            {/if}
          {:else if row.kind === "user"}
            {@render fromQueue(row.text)}
          {:else if row.kind === "text"}
            <div class="said">{@render markdown(row.text)}</div>
          {:else if row.kind === "fold"}
            <WorkRow open={chat.open.has(row.key)} ruled ontoggle={() => toggle(row.key)}>
              <span>{T("Работал", "Worked for")} {workTime(row.ms)}</span>
            </WorkRow>
          {:else if row.kind === "versions"}
            <WorkRow open={chat.open.has(row.key)} ruled ontoggle={() => toggle(row.key)}>
              <span>{T("Прежний вариант сообщения", "Earlier version of the message")}</span>
            </WorkRow>
          {:else if row.kind === "tools"}
            {@render run(row.key, row.tools, row.live, row.only)}
          {:else if row.kind === "ask"}
            <AskCard {chat} ask={row.ask} answer={row.answer} past={row.past} />
          {:else if row.kind === "break"}
            <SessionBreak at={row.at} />
          {:else}
            {@render pill(row.text, row.tone)}
          {/if}
        </div>
      {/each}
      {#each coming as message (message.id)}
        <div class="row">{#if message.source === "queue"}{@render fromQueue(message.text)}{:else}<OwnMessage text={message.text} />{/if}</div>
      {/each}
      {#each queued as message, i (message.id)}
        <div class="row">
          <!-- All of them go together: the last one tells when. -->
          <OwnMessage text={message.text} taking={chat.unsending !== null} ontakeback={chat.readOnly ? undefined : () => void chat.unsend(message)}
            limit={i === queued.length - 1 ? chat.status?.limit : null} sending={chat.sending} onsendnow={chat.readOnly ? undefined : () => void chat.resume()} />
        </div>
      {/each}
      {#if chat.phase === "error"}{@render pill(T("Нет связи со службой — переподключаюсь…", "No connection to the service — reconnecting…"), "error")}{/if}
      {@render children?.()}
    {/if}
  </div>
</div>

<style>
  .feed { flex: 1; min-height: 0; overflow-y: auto; padding: 16px 18px 32px; font-size: 13.5px; line-height: 1.55; }
  .rows, .row { display: flex; flex-direction: column; gap: 10px; }
  .rows { min-height: 100%; }
  .earlier { display: flex; justify-content: center; }
  /* Work inside of a fold or of a run: one step to the right for each level. */
  .nested { margin-left: 20px; }
  .deep { margin-left: 40px; }
  .empty { margin: auto; color: var(--muted); font-size: 13px; }
  .user { display: flex; flex-direction: column; align-items: flex-end; gap: 4px; }
  .from { font-size: 11.5px; font-weight: 600; color: var(--muted); }
  .user div {
    max-width: 82%; background: var(--tip-bg); color: var(--tip-ink); border-radius: 14px 14px 4px 14px; padding: 8px 12px;
    overflow-wrap: anywhere; --md-fill: color-mix(in srgb, var(--tip-ink) 14%, transparent); --md-line: color-mix(in srgb, var(--tip-ink) 35%, transparent);
  }
  .said { padding: 0 0 6px 30px; }
  .role { display: flex; align-items: center; gap: 8px; margin-top: 6px; font-size: 12.5px; }
  .avatar { flex: none; width: 22px; height: 22px; border-radius: 50%; font-size: 11.5px; font-weight: 650; display: inline-flex; align-items: center; justify-content: center; }
  .planner { background: var(--goal); color: var(--on-goal); }
  .designer { background: var(--role-designer); color: var(--on-goal); }
  .worker { background: var(--run); color: var(--on-run); }
  .reviewer { background: var(--ok-fill); color: var(--ok-text); }
  .coordinator { background: var(--wait-fill); color: var(--wait-text); }
  .who { font-weight: 600; }
  .tool { flex: none; font-weight: 600; }
  code { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  code, .lines { font: 12px/1.4 "JetBrains Mono", var(--mono); }
  .lines { flex: none; }
  .plus { color: var(--ok-text); }
  .minus { color: var(--fail-text); }
  .pill { display: flex; justify-content: center; }
  /* A round corner, not a full pill: a long text of an error wraps. */
  .pill span { background: var(--surface-2); color: var(--ink-2); border-radius: 12px; padding: 3px 12px; font-size: 12px; min-width: 0; text-align: center; overflow-wrap: anywhere; }
  .system span { background: var(--goal-fill); color: var(--goal-text); }
  .error span { background: var(--fail-fill); color: var(--fail-text); }
</style>
