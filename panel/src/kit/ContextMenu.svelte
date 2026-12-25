<script lang="ts" module>
  /** Where the menu of a `contextmenu` event opens: the pointer, or under `element` when the event came from the keyboard. */
  export function menuPoint(event: MouseEvent, element: Element): { x: number; y: number } {
    if (event.clientX || event.clientY) return { x: event.clientX, y: event.clientY };
    const { left, bottom } = element.getBoundingClientRect();
    return { x: left, y: bottom };
  }
</script>

<script lang="ts">
  import { onMount, untrack } from "svelte";
  import MenuList, { type MenuItem } from "./MenuList.svelte";

  /** A menu at a point of the window. It is open while it is mounted: `onclose` removes it, with `back` when the focus must return. */
  interface Props {
    items: MenuItem[];
    label: string;
    x: number;
    y: number;
    onclose: (back: boolean) => void;
    /** The item that the user points at, also with the keyboard. */
    onpoint?: (item: MenuItem | null) => void;
  }
  let { items, label, x, y, onclose, onpoint }: Props = $props();
  const EDGE = 4;
  let place: HTMLElement;
  let list: MenuList;
  let at = $state(untrack(() => ({ left: x, top: y })));

  onMount(() => {
    const inside = (point: number, size: number, limit: number) => Math.max(EDGE, Math.min(point, limit - size - EDGE));
    at = { left: inside(x, place.offsetWidth, innerWidth), top: inside(y, place.offsetHeight, innerHeight) };
    list.focus(0);
  });

  const outside = (event: Event) => {
    if (!place.contains(event.target as Node)) onclose(false);
  };
  function keydown(event: KeyboardEvent) {
    if (event.key === "Tab") onclose(false);
    else list.keydown(event);
  }
</script>

<!-- The wheel, not `scroll`: a feed that goes on by itself scrolls too, and must not take the menu away. Every other way to scroll starts with a press. -->
<svelte:window onpointerdowncapture={outside} onresize={() => onclose(false)} onwheelcapture={outside} onblur={() => onclose(false)} />

<!-- svelte-ignore a11y_no_static_element_interactions -->
<div class="place" bind:this={place} style:left="{at.left}px" style:top="{at.top}px" onkeydown={keydown}>
  <MenuList {items} {label} {onclose} {onpoint} bind:this={list} />
</div>

<style>
  /* A long menu scrolls in itself. */
  .place { position: fixed; z-index: 80; width: 230px; max-height: calc(100vh - 8px); overflow: hidden auto; border-radius: 10px; box-shadow: var(--sh-menu); scrollbar-width: thin; }
</style>
