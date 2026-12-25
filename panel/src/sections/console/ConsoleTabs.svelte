<script lang="ts">
  import ContextMenu, { menuPoint } from "../../kit/ContextMenu.svelte";
  import type { MenuItem } from "../../kit/MenuList.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { getConsoles } from "./consoles.svelte.ts";
  import Dot from "./Dot.svelte";
  import Glyph from "./Glyph.svelte";
  import { tabDot, tabInfo, tabName, tabSession } from "./info.ts";
  import type { Tab } from "./tab.svelte.ts";

  /** The strip of the console tabs, above the console. */
  interface Props {
    /** The consoles without a place of their own in the dock, and the one of them on screen. */
    tabs?: Tab[];
    top?: Tab | null;
    /** The name of a tab in the dock, which moves it and opens its menu. */
    dockId?: (tab: Tab) => string;
    ongrab?: (event: PointerEvent, id: string) => void;
    onmenu?: (event: MouseEvent & { currentTarget: HTMLElement }, id: string) => void;
  }
  const consoles = getConsoles(getPanel());
  let { tabs = consoles.tabs, top = consoles.active, dockId, ongrab, onmenu }: Props = $props();
  let strip = $state<HTMLElement>();
  let menu = $state.raw<{ tab: Tab; x: number; y: number } | null>(null);

  // A new tab or a newly shown one comes into view. Nothing else moves what the user has scrolled.
  $effect(() => {
    if (tabs.length && top) strip?.querySelector("[aria-selected=true]")?.scrollIntoView?.({ block: "nearest", inline: "nearest" });
  });

  /** The wheel scrolls sideways. */
  function wheel(node: HTMLElement) {
    const onwheel = (event: WheelEvent) => {
      if (!event.deltaY || event.deltaX || node.scrollWidth <= node.clientWidth) return;
      node.scrollLeft += event.deltaY;
      event.preventDefault();
    };
    node.addEventListener("wheel", onwheel, { passive: false });
    return () => node.removeEventListener("wheel", onwheel);
  }

  function openMenu(event: MouseEvent & { currentTarget: HTMLElement }, tab: Tab) {
    if (dockId && onmenu) return onmenu(event, dockId(tab));
    event.preventDefault();
    menu = { tab, ...menuPoint(event, event.currentTarget) };
  }
  /** The menu closes before its item runs: the items keep the tab themselves. */
  const menuItems = (tab: Tab): MenuItem[] => [
    { label: T("Закрыть остальные", "Close other tabs"), disabled: !consoles.othersOf(tab).length, run: () => consoles.closeOthers(tab) },
    "separator",
    { label: tab.pinned ? T("Открепить", "Unpin") : T("Закрепить", "Pin"), run: () => consoles.togglePin(tab) },
  ];
  function closeMenu(back: boolean) {
    const key = menu?.tab.key;
    menu = null;
    if (back) [...(strip?.querySelectorAll<HTMLElement>("[role=tab]") ?? [])].find((button) => button.dataset.key === key)?.focus();
  }

  const hint = (tab: Tab, session: string, role: string): string =>
    tab.taskData ? `${tab.taskData.title || tab.task} — ${[session, role].filter(Boolean).join(", ")}` : tabName(tab);
</script>

{#if top}
  <div class="strip" role="tablist" aria-label={T("Консоли", "Consoles")} bind:this={strip} {@attach wheel}>
    {#each tabs as tab (tab.key)}
      {const info = $derived(tabInfo(tab))}
      {const session = $derived(tabSession(tab))}
      {const name = $derived(tabName(tab))}
      {const after = $derived(session.replace(" · ", " ") || info.role)}
      <span class={["tab", { on: top === tab }]} role="none" oncontextmenu={(event) => openMenu(event, tab)}>
        <button type="button" class="name" role="tab" id="console-tab-{tab.number}" data-key={tab.key} data-dock-inner={dockId?.(tab)} aria-selected={top === tab}
          aria-controls="console-body" title={hint(tab, session, info.role)} onclick={() => consoles.show(tab)} onpointerdown={dockId && ((event) => ongrab?.(event, dockId(tab)))}>
          <Dot tone={tabDot(tab, info)} />
          {#if tab.pinned}<span class="pin" title={T("Закреплена", "Pinned")}><Glyph name="pin" /></span>{/if}
          <span class="label">{name}{#if after}{" "}<span class="after">{after}</span>{/if}</span>
        </button>
        <button type="button" class="cross" onclick={() => consoles.close(tab)} aria-label={T(`Закрыть консоль ${name}`, `Close console ${name}`)}
          title={T("Закрыть консоль (сессия продолжит работать)", "Close the console (the session keeps running)")}><Glyph name="close" /></button>
      </span>
    {/each}
  </div>
{/if}

{#if menu}
  <!-- A key: the menu of another tab opens in its own place. -->
  {#key menu}
    <ContextMenu label={T("Вкладка консоли", "Console tab")} x={menu.x} y={menu.y} onclose={closeMenu} items={menuItems(menu.tab)} />
  {/key}
{/if}

<style>
  /* The side gap scrolls away with the tabs: the strip and its scrollbar reach the edges of the column. */
  .strip { display: flex; align-items: flex-end; gap: 2px; overflow: auto hidden; scrollbar-width: thin; margin-bottom: -1px; padding: 0 8px; scroll-padding: 0 8px; }
  .tab { display: inline-flex; align-items: center; flex: 1 1 0; min-width: 96px; max-width: 220px; border-radius: 8px 8px 0 0; }
  .on { background: var(--surface); box-shadow: inset 0 0 0 1px var(--rule); border-bottom: 1px solid var(--surface); }
  button { font: inherit; line-height: 1; border: 0; background: transparent; color: var(--ink); cursor: pointer; display: inline-flex; align-items: center; }
  .name { flex: 1 1 auto; justify-content: center; min-width: 0; height: 32px; padding: 0 2px 0 10px; gap: 6px; border-radius: 8px 8px 0 0; font-size: 12.5px; font-weight: 500; white-space: nowrap; }
  .name[aria-selected="true"] { font-weight: 600; }
  .label { min-width: 0; overflow: hidden; text-overflow: ellipsis; line-height: 1.45; }
  .after { color: var(--faint); font-weight: 400; }
  .pin { flex: none; display: inline-flex; margin-left: 6px; color: var(--faint); }
  .cross { flex: none; justify-content: center; width: 22px; height: 22px; margin-right: 4px; padding: 0; border-radius: 4px; color: var(--faint); }
  .cross:hover { background: var(--surface-2); color: var(--ink); }
</style>
