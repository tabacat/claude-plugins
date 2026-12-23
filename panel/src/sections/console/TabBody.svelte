<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import ChatView from "./chat/ChatView.svelte";
  import { getConsoles } from "./consoles.svelte.ts";
  import { tabNote } from "./info.ts";
  import type { Tab } from "./tab.svelte.ts";
  import type { Screen } from "./terminal/screen.ts";

  /** The terminal or the chat of a tab. A hidden one stays on the page: its terminal keeps the picture and its feed the place. */
  let { tab, shown }: { tab: Tab; shown: boolean } = $props();
  const panel = getPanel();
  const consoles = getConsoles(panel);
  const fresh = $derived(tab.task ? undefined : { busy: tab.busy, start: () => consoles.startFresh(tab) });
  const note = $derived(tabNote(tab));
  const isChat = $derived(tab.kind === "chat");

  /** xterm.js makes the element itself. The size of the terminal follows the size of its place. */
  const host = (screen: Screen) => (place: HTMLElement) => {
    place.append(screen.host);
    const observer = new ResizeObserver(() => screen.fit());
    observer.observe(place);
    return () => observer.disconnect();
  };
</script>

{#if tab.chat}
  <ChatView chat={tab.chat} role={tab.role ?? "worker"} note={tab.state === "none" ? (note?.text ?? "") : ""} shown={shown && isChat} {fresh} />
{/if}
<!-- Under the terminal: it shows while the terminal has not opened. -->
{#if note && shown && !isChat}
  <div class="note"><span class={{ blocked: note.blocked }}>{note.blocked ? "◆ " : ""}{note.text}</span>
    {#if note.reload}<button type="button" onclick={() => panel.reload()}>{T("Перезагрузить", "Reload")}</button>{/if}
  </div>
{/if}
{#if tab.screen}
  <div class="terminal" hidden={!shown || isChat || tab.conn === "stale"} {@attach host(tab.screen)}></div>
{/if}

<style>
  .terminal { position: absolute; inset: 0; }
  .terminal :global(> div) { position: absolute; inset: 12px 14px 8px; overflow: hidden; }
  .note { position: absolute; inset: 0; padding: 12px 14px; font: 12.5px/1.55 "JetBrains Mono", var(--mono); color: var(--term-muted); white-space: pre-line; }
  button {
    display: block; margin-top: 12px; font: inherit; line-height: 1; min-height: 28px; padding: 0 10px; border: 1px solid var(--term-line); border-radius: 6px; background: none;
    color: var(--term-ink); cursor: pointer;
  }
  button:hover { background: var(--term-hover); }
  .blocked { color: var(--term-blocked); }
</style>
