<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import ConsoleHead from "./ConsoleHead.svelte";
  import { getConsoles } from "./consoles.svelte.ts";
  import TabBody from "./TabBody.svelte";

  /** The console on screen: its header and its terminal or chat. The others are here too, hidden. */
  const panel = getPanel();
  const { ui } = panel;
  const consoles = getConsoles(panel);
  const active = $derived(consoles.active);
  // Not the order of the strip: a terminal that moves in the page loses its picture.
  const bodies = $derived(consoles.tabs.toSorted((a, b) => a.number - b.number));
  let place = $state<HTMLElement>();
  const size = () => ({ width: place?.offsetWidth ?? 0, height: place?.offsetHeight ?? 0 });
</script>

<div class="body" id="console-body" role={consoles.window ? undefined : "tabpanel"} aria-labelledby={active && !consoles.window ? `console-tab-${active.number}` : undefined}
  hidden={!active}>
  {#if active}
    {#key active}<ConsoleHead {consoles} tab={active} {size} />{/key}
  {/if}
  <div class={["place", { chat: active?.kind === "chat" }]} bind:this={place}>
    {#each bodies as tab (tab.number)}<TabBody {tab} shown={tab === active} />{/each}
  </div>
</div>
{#if !active && !consoles.window}
  <div class="empty">
    <span>{T("Открытых сессий нет", "No open sessions")}</span>
    {#if ui.consoleWide}<button type="button" onclick={() => consoles.toggleWide()}>{T("Вернуть доску", "Bring the board back")}</button>{/if}
  </div>
{/if}

<style>
  .body { flex: 1; min-height: 0; display: flex; flex-direction: column; background: var(--surface); }
  /* A terminal is dark in both themes. */
  .place { position: relative; flex: 1; min-height: 0; overflow: hidden; background: var(--term-bg); color: var(--term-ink); }
  .chat { background: var(--surface); color: var(--ink); }
  .empty {
    flex: 1; min-height: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 12px; background: var(--surface);
    color: var(--muted); font-size: 13.5px;
  }
  button { font: inherit; font-size: 12.5px; line-height: 1; min-height: 28px; padding: 0 8px; border: 1px solid var(--line-strong); border-radius: 6px; background: var(--surface); color: var(--ink); cursor: pointer; }
  button:hover { background: var(--surface-2); }
</style>
