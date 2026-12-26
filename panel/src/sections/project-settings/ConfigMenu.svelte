<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";

  /** The menu of the settings window: the sections, and under a section its groups. */
  export interface MenuItem {
    id: string;
    title: string;
    /** How many options it has, and how many of them are changed and not saved. */
    count: number;
    dirty: number;
    groups?: MenuItem[];
  }
  interface Props {
    items: MenuItem[];
    /** The section that the reader is at. */
    current: string | undefined;
    /** The group of it that the reader is at. */
    spot: string | undefined;
    onpick: (section: string, group?: string) => void;
  }
  let { items, current, spot, onpick }: Props = $props();
  let nav: HTMLElement;

  // In a low window the menu scrolls too: the marked group, or a section without groups, stays on the screen.
  $effect(() => {
    const marked = current && nav.querySelector(spot ? '[aria-current="location"]' : '[aria-current="true"]');
    if (!marked) return;
    const [place, frame] = [marked.getBoundingClientRect(), nav.getBoundingClientRect()];
    if (place.top < frame.top) nav.scrollTop -= frame.top - place.top;
    else if (place.bottom > frame.bottom) nav.scrollTop += place.bottom - frame.bottom;
  });
</script>

{#snippet entry(item: MenuItem, section: string, group?: string)}
  <button type="button" class={{ sub: group }} aria-current={group ? section === current && group === spot && "location" : item.id === current} onclick={() => onpick(section, group)}>
    <span>{item.title}</span>
    {#if item.dirty}<i role="img" aria-label={T("изменено: ", "changed: ") + item.dirty}></i>{/if}
    <small>{item.count}</small>
  </button>
{/snippet}

<nav aria-label={T("Разделы настроек", "Settings sections")} bind:this={nav}>
  {#each items as item (item.id)}
    {@render entry(item, item.id)}
    {#each item.groups ?? [] as group (group.id)}{@render entry(group, item.id, group.id)}{/each}
  {/each}
</nav>

<style>
  nav { flex: none; width: 232px; padding: 12px; border-right: 1px solid var(--step); display: flex; flex-direction: column; gap: 2px; overflow-y: auto; }
  button {
    flex: none; font: inherit; font-size: 13.5px; line-height: 19px; font-weight: 500; display: flex; align-items: center; gap: 8px; text-align: left; padding: 8px 10px;
    border: 0; border-radius: 6px; color: var(--ink); background: transparent; cursor: pointer;
  }
  button:hover { background: var(--line); }
  button[aria-current="true"] { background: var(--step); font-weight: 600; }
  .sub { margin-left: 14px; padding: 5px 10px; font-size: 13px; font-weight: 400; color: var(--muted); }
  .sub:hover { color: var(--ink); }
  .sub[aria-current="location"] { background: var(--menu-focus); color: var(--ink); font-weight: 600; }
  span { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  small { font-size: 12px; line-height: 17px; font-weight: inherit; color: var(--faint); font-variant-numeric: tabular-nums; }
  i { flex: none; width: 6px; height: 6px; border-radius: 50%; background: var(--run); }
  @media (max-width: 860px) {
    nav { width: 180px; }
  }
</style>
