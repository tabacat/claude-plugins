<script lang="ts">
  import { bodyId, scrollSideways, titleId } from "../../kit/Dock.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { getConsoles } from "./consoles.svelte.ts";
  import Dot from "./Dot.svelte";
  import Glyph from "./Glyph.svelte";
  import { tabDot, tabInfo, tabName, tabSession, tabStep } from "./info.ts";
  import type { Tab } from "./tab.svelte.ts";

  /** The strip of "Tabs": the consoles without a place of their own in the dock, which moves them and opens their menu by the id of the panel. */
  interface Props {
    ongrab?: ((event: PointerEvent, id: string) => void) | undefined;
    onmenu?: ((event: MouseEvent & { currentTarget: HTMLElement }, id: string) => void) | undefined;
  }
  let { ongrab, onmenu }: Props = $props();
  const consoles = getConsoles(getPanel());
  const { inside: tabs, top } = $derived(consoles);
  let strip = $state<HTMLElement>();

  // A new tab or a newly shown one comes into view. Nothing else moves what the user has scrolled.
  $effect(() => {
    if (tabs.length && top) strip?.querySelector("[aria-selected=true]")?.scrollIntoView?.({ block: "nearest", inline: "nearest" });
  });

  const hint = (tab: Tab, role: string): string =>
    tab.taskData ? `${tab.taskData.title || tab.task} — ${[tabSession(tab), role].filter(Boolean).join(", ")}` : tabName(tab);
</script>

{#if top}
  <div class="strip" role="tablist" aria-label={T("Консоли", "Consoles")} bind:this={strip} {@attach scrollSideways}>
    {#each tabs as tab (tab.key)}
      {const info = $derived(tabInfo(tab))}
      {const name = $derived(tabName(tab))}
      {const step = $derived(tabStep(tab, info))}
      {const id = $derived(consoles.panelId(tab))}
      <span class={["tab", { on: top === tab }]} role="none" oncontextmenu={(event) => onmenu?.(event, id)}>
        <button type="button" class="name" role="tab" id={titleId(id)} data-key={tab.key} data-dock-inner={id} aria-selected={top === tab}
          aria-controls={bodyId(id)} title={hint(tab, info.role)} onclick={() => consoles.show(tab)} onpointerdown={(event) => ongrab?.(event, id)}>
          <Dot tone={tabDot(tab, info)} />
          {#if tab.pinned}<span class="pin" title={T("Закреплена", "Pinned")}><Glyph name="pin" /></span>{/if}
          <span class="label">{name}{#if step}{" "}<span class="after">{step}</span>{/if}</span>
        </button>
        <button type="button" class="cross" onclick={() => consoles.close(tab)} aria-label={T(`Закрыть консоль ${name}`, `Close console ${name}`)}
          title={T("Закрыть консоль (сессия продолжит работать)", "Close the console (the session keeps running)")}><Glyph name="close" /></button>
      </span>
    {/each}
  </div>
{/if}

<style>
  /* The side gap scrolls away with the tabs: the strip and its scrollbar reach the edges of the column. */
  .strip { display: flex; align-items: flex-end; gap: 2px; overflow: auto hidden; scrollbar-width: thin; margin-bottom: -1px; padding: 0 8px; scroll-padding: 0 8px; user-select: none; }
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
