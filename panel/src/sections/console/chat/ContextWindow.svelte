<script lang="ts">
  import { onMount } from "svelte";
  import Icon from "../../../kit/Icon.svelte";
  import { moveChoice } from "../../../kit/radio.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import Glyph from "../Glyph.svelte";
  import type { Chat } from "./chat.svelte.ts";
  import { contextGroups, contextParts, kilo, thresholds, type Colour, type ContextInfo } from "./context.ts";

  /** What is in the context of the session, and the threshold at which it compacts. `button`: the one in the footer that opens it. */
  let { chat, info, button }: { chat: Chat; info: ContextInfo; button: HTMLButtonElement | undefined } = $props();
  let box: HTMLElement;
  let cross: HTMLElement;

  const parts = $derived(contextParts(info));
  const groups = $derived(contextGroups(info.snapshot));
  const total = $derived(info.percent === null ? kilo(info.used) : `${info.percent}%`);
  const now = $derived(chat.wantedWindow ?? chat.status?.window ?? 0);
  const options = $derived(thresholds(chat.sid ?? "", info.window, chat.status, now));
  const thresholdTitle = $derived(T("Сжимать контекст на", "Compact the context at"));
  const hint = $derived.by(() => {
    const texts = [T("Меньше — дешевле ход: старые сообщения сжимаются в сводку раньше.", "Lower means a cheaper turn: old messages are compacted into a summary earlier.")];
    const { window_default: usual, window_setting: setting } = chat.status ?? {};
    if (usual) {
      const from = setting ? T(`из настроек проекта (${setting}, ${kilo(usual)})`, `from the project settings (${setting}, ${kilo(usual)})`) : kilo(usual);
      texts.push(T(`По умолчанию — ${from}; здесь — только для этой сессии.`, `The default is ${from}; this one is for this session only.`));
    }
    if (info.own && info.own < now) texts.push(T(`CLI сжимает контекст сам раньше: на ${kilo(info.own)}.`, `The CLI compacts by itself earlier: at ${kilo(info.own)}.`));
    return texts.join(" ");
  });

  onMount(() => cross.focus({ preventScroll: true }));

  function close(): void {
    chat.contextOpen = false;
    button?.focus();
  }
  function outside(event: Event) {
    const target = event.target as Node;
    if (!box.contains(target) && !button?.contains(target)) chat.contextOpen = false;
  }
  function keydown(event: KeyboardEvent) {
    if (event.key !== "Escape") return;
    event.preventDefault();
    event.stopPropagation();
    close();
  }
  function toggleGroup(key: string) {
    if (!chat.contextGroups.delete(key)) chat.contextGroups.add(key);
  }
  const width = (tokens: number): string => `${Math.min((tokens / info.base) * 100, 100).toFixed(2)}%`;
</script>

<svelte:document onpointerdowncapture={outside} onkeydowncapture={keydown} />

{#snippet segment(colour: Colour, tokens: number)}{#if tokens > 0}<i class={colour} style:width={width(tokens)}></i>{/if}{/snippet}
{#snippet row(colour: Colour, name: string, tokens: number, gap = false)}
  <div class={["row", { gap }]}>
    <i class={["mark", colour]} aria-hidden="true"></i><span class="name">{name}</span><span class="tokens">{kilo(tokens)}</span>
    <span class="percent">{info.base ? `${((tokens / info.base) * 100).toFixed(1)}%` : ""}</span>
  </div>
{/snippet}

<div class="window" role="dialog" aria-label={T("Контекст сессии", "Context of the session")} tabindex="-1" bind:this={box}>
  <div class="head">
    <span>{T("Контекст", "Context")}</span>
    <button type="button" class="cross" aria-label={T("Закрыть", "Close")} title={T("Закрыть", "Close")} onclick={close} bind:this={cross}><Icon name="close" size={12} /></button>
  </div>
  <div class="used">
    {#if info.used === null}
      <b>{T("Контекст сжат", "The context is compacted")}</b><span>{T("размер — после следующего хода", "the size comes with the next turn")}</span>
    {:else}
      <b>{T("Занято ", "Used ")}{total}</b>
      <span>{info.percent === null ? "" : T(`${kilo(info.used)} из ${kilo(info.base)}`, `${kilo(info.used)} of ${kilo(info.base)}`)}</span>
    {/if}
  </div>
  {#if info.percent !== null}
    <div class="bar" aria-hidden="true">
      {#each parts.parts as part (part.key)}{@render segment(part.colour, part.tokens)}{:else}{@render segment("messages", info.used ?? 0)}{/each}
      {@render segment("reserve", parts.reserve)}
    </div>
  {/if}

  {#if chat.readOnly}
    <!-- The queue sets the threshold of a reviewer: nothing to choose. -->
  {:else if chat.status?.compact}
    <div class="threshold">
      <span>{thresholdTitle}</span>
      <div class="options" role="radiogroup" tabindex="-1" aria-label={thresholdTitle} onkeydown={(event) => moveChoice(event, "[role=radio]")}>
        <!-- While a choice is saved the buttons keep the focus: they are not `disabled`. -->
        {#each options as value (value)}
          <button type="button" role="radio" aria-checked={value === now} aria-disabled={chat.wantedWindow ? "true" : undefined} disabled={chat.ended}
            onclick={() => void chat.setWindow(value)}>{kilo(value)}</button>
        {/each}
      </div>
    </div>
    <div class="note">{hint}</div>
  {:else}
    <div class="note own">{T("Порог сжатия задаёт сам CLI", "The CLI itself sets the compaction threshold")}</div>
  {/if}

  <div class="rows">
    {#each parts.parts as part (part.key)}{@render row(part.colour, part.name, part.tokens)}{/each}
    {#if parts.reserve}{@render row("reserve", T("Запас до сжатия", "Reserve before compaction"), parts.reserve, true)}{/if}
    {#if info.percent !== null}{@render row("free", T("Свободно", "Free"), parts.free, !parts.reserve && parts.parts.length > 0)}{/if}
  </div>
  {#if info.snapshot?.estimated}
    <div class="note">{T("Доли — оценка: opencode сообщает только общий размер.", "The parts are an estimate: opencode tells only the total size.")}</div>
  {/if}
  {#if groups.length}
    <div class="groups">
      {#each groups as group (group.key)}
        {const open = $derived(chat.contextGroups.has(group.key))}
        <button type="button" class="group" aria-expanded={open} onclick={() => toggleGroup(group.key)}>
          <Glyph name="right" /><span class="name">{group.name}</span><span class="meta">{group.count}</span>
        </button>
        {#if open}
          <div class="items">
            {#if group.note}<div class="item"><span class="name">{group.note}</span></div>{/if}
            {#each group.rows as item, i (i)}
              <div class="item"><span class={["name", { mono: item.mono }]}>{item.name}</span><span class="meta">{item.meta}</span></div>
            {/each}
          </div>
        {/if}
      {/each}
    </div>
  {/if}
</div>

<style>
  .window {
    position: absolute; z-index: 30; left: 12px; bottom: 34px; width: 380px; max-width: calc(100% - 24px); max-height: calc(100% - 90px); overflow-y: auto;
    background: var(--surface); color: var(--ink); border-radius: 12px; box-shadow: var(--sh-pop); padding: 14px 16px; font-size: 13.5px; outline: 0;
  }
  button { font: inherit; color: var(--ink); background: transparent; cursor: pointer; }
  .head { display: flex; align-items: center; justify-content: space-between; font-size: 15px; font-weight: 650; }
  .cross { width: 28px; height: 28px; padding: 0; border: 0; border-radius: 6px; color: var(--muted); display: flex; align-items: center; justify-content: center; }
  .cross:hover { background: var(--soft-hover); color: var(--ink); }
  .used { display: flex; align-items: baseline; justify-content: space-between; gap: 10px; margin-top: 8px; }
  .used b { font-size: 16px; font-weight: 600; }
  .used span { font-size: 13px; color: var(--muted); font-variant-numeric: tabular-nums; }
  .bar { display: flex; gap: 2px; height: 6px; border-radius: 3px; overflow: hidden; background: var(--line); margin-top: 6px; }
  .bar i { flex: none; height: 100%; }
  .messages { background: var(--ctx-msg); }
  .mcp { background: var(--ctx-mcp); }
  .tools { background: var(--ctx-tools); }
  .prompt { background: var(--ctx-prompt); }
  .other { background: var(--ctx-other); }
  .reserve { background: var(--track); }
  .free { background: var(--line); }
  .threshold { display: flex; flex-direction: column; gap: 6px; margin-top: 14px; }
  .options { display: flex; flex-wrap: wrap; gap: 4px; outline: 0; }
  .options button { height: 26px; padding: 0 9px; border: 1px solid var(--line-strong); border-radius: 6px; background: var(--surface); color: var(--ink-2); font-size: 12.5px; line-height: 1; }
  .options button:hover:enabled { background: var(--soft-hover); }
  .options button:disabled { opacity: .45; cursor: not-allowed; }
  .options button[aria-checked="true"] { background: var(--st-badge); border-color: var(--run); color: var(--seg-on-ink); font-weight: 600; }
  .note { font-size: 12.5px; line-height: 1.45; color: var(--muted); margin-top: 6px; }
  .own { margin-top: 14px; }
  .rows { display: flex; flex-direction: column; margin-top: 10px; }
  .row { display: flex; align-items: center; gap: 10px; padding: 4px 0; font-variant-numeric: tabular-nums; }
  .gap { margin-top: 8px; }
  .mark { flex: none; width: 11px; height: 11px; border-radius: 3px; }
  .name { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .mono { font: 12px/1.5 "JetBrains Mono", var(--mono); }
  .tokens { width: 64px; text-align: right; color: var(--ink-2); }
  .percent { width: 52px; text-align: right; }
  .groups { display: flex; flex-direction: column; margin-top: 6px; border-top: 1px solid var(--line); padding-top: 6px; }
  .group { display: flex; align-items: center; gap: 8px; width: 100%; padding: 6px 4px; border: 0; border-radius: 6px; line-height: normal; text-align: left; }
  .group:hover { background: var(--soft-hover); }
  .group :global(svg) { color: var(--faint); }
  .group[aria-expanded="true"] :global(svg) { transform: rotate(90deg); }
  .meta { flex: none; color: var(--muted); font-variant-numeric: tabular-nums; }
  .items { display: flex; flex-direction: column; gap: 2px; padding: 0 4px 6px 22px; }
  .item { display: flex; gap: 8px; font-size: 12.5px; color: var(--ink-2); }
</style>
