<script lang="ts" module>
  import type { Snippet } from "svelte";
  import type { MenuAction, MenuItem } from "./MenuList.svelte";

  export interface DockPanel {
    title: string;
    /** The number after the title. */
    count?: number | undefined;
    /** How many things in the panel wait for the user: also on a collapsed panel. */
    waiting?: number | undefined;
    /** The width that the panel has until the user changes it. */
    width: number;
    /** Takes the spare space of a split when there is no centre (main workspace panels like sessions or board). */
    flex?: boolean;
    /** Hide the stack's top title bar while this panel is active (e.g. Sessions, which shows its own tab strip). */
    headless?: boolean;
    /** It gets the id of the panel, and so does `mark`: one snippet can draw several panels. */
    body: Snippet<[string]>;
    /** Under the title of the collapsed panel at the side. */
    strip?: Snippet;
    /** The user pressed the title with the pointer: the focus can go into the body. The keyboard leaves it on the title. */
    focus?: () => void;
    /** Before the title. */
    mark?: Snippet<[string]>;
    /** After the title, in a quiet colour. */
    note?: string | undefined;
    /** The title has a button that closes the panel, with this name. `title`: what it does, for the pointer. */
    close?: { label: string; title?: string; run: () => void };
    /** What the menu of the title has before the moves. */
    items?: MenuItem[];
    /** While the layout has no place for this panel, it lies in the body of this one, under its bar. */
    within?: string;
    /** Of the panels that lie in this one: which is on screen, and the height of the bar that has their titles. */
    inner?: { top: string | undefined; bar: number };
  }

  /** The body and the title of a panel in the page: an id has no spaces. A bar with the titles of inner panels gives them these ids too. */
  export const bodyId = (id: string): string => `dock-${encodeURIComponent(id)}`;
  export const titleId = (id: string): string => `dock-title-${encodeURIComponent(id)}`;

  /** The wheel scrolls a row of titles sideways. */
  export function scrollSideways(node: HTMLElement): () => void {
    const onwheel = (event: WheelEvent) => {
      if (!event.deltaY || event.deltaX || node.scrollWidth <= node.clientWidth) return;
      node.scrollLeft += event.deltaY;
      event.preventDefault();
    };
    node.addEventListener("wheel", onwheel, { passive: false });
    return () => node.removeEventListener("wheel", onwheel);
  }
</script>

<script lang="ts">
  import { tick } from "svelte";
  import { T } from "../lib/lang.svelte.ts";
  import ContextMenu, { menuPoint } from "./ContextMenu.svelte";
  import Count from "./Count.svelte";
  import {
    arrange, type Box, collapse, type Direction, type DockNode, expand, HEAD, move, type Placed, resetSize, resize, show, type Side, type Stack, stackOf, type Target, without,
  } from "./dock.ts";
  import Icon from "./Icon.svelte";
  import { moveChoice } from "./radio.ts";

  /**
   * Panels around a centre that the user moves as in an IDE: by the title of one panel or by the header of a whole stack. A body never moves
   * in the document, only its place on the page changes: a terminal keeps its picture and a frame does not load again.
   */
  interface Props {
    layout: DockNode;
    panels: Record<string, DockPanel>;
    centre: Snippet;
    /** What "Default layout" gives. */
    initial: DockNode;
    /** This panel has the place of the centre for a time. The layout keeps its own place. */
    expanded?: string | undefined;
    /** A narrow window: nothing moves, and this stack stands at the right edge beside the layout. Without a size it takes the whole width. */
    side?: Stack | undefined;
    /** The side stack lies over the whole window, while it is `open`. */
    over?: boolean;
    open?: boolean;
    onclose?: () => void;
    /** The user holds a border or a panel. */
    busy?: boolean;
    /** Panels came into the bar of the panel that they belong to, before this one of it or last. */
    onhome?: (ids: string[], before: string | undefined) => void;
    /** The user pressed the title of this panel, which is on top now. */
    onselect?: (id: string) => void;
    /** Height of stack headers in pixels (e.g. `HEAD_PHONE` on touch screens). */
    head?: number;
  }
  let { layout = $bindable(), panels, centre, initial, expanded, side = $bindable(), over = false, open = false, onclose, busy = $bindable(false), onhome, onselect, head = HEAD }: Props = $props();

  let place = $state<HTMLElement>();
  let width = $state(0);
  let height = $state(0);
  const fixed = $derived(!!side);
  const sideWidth = $derived(!side || over ? 0 : Math.min(side.size ?? width, width));
  const whole = $derived<Box>({ x: 0, y: 0, w: width - sideWidth, h: height });
  const widthOf = (id: string): number => panels[id]?.width ?? 0;
  const isFlex = (id: string): boolean => !!panels[id]?.flex;
  const drawn = (tree: DockNode) => arrange(expanded ? expand(tree, expanded) : tree, whole, widthOf, isFlex);
  const now = $derived(drawn(layout));

  interface Shown extends Placed {
    drawer: boolean;
  }
  const stacks = $derived<Shown[]>([
    ...now.stacks.map((one) => ({ ...one, drawer: false })),
    ...(side ? [{ stack: side, box: { x: width - sideWidth, y: 0, w: sideWidth, h: height }, dir: "row", first: false, strip: false, expanded: false, drawer: over } satisfies Shown] : []),
  ]);
  /** Each place draws the line at its left and at its top, so two neighbours have one line between them. */
  const lines = $derived([now.centre, ...stacks.map(({ box, drawer }) => (drawer ? null : box))].filter((box): box is Box => !!box && (box.x > 0 || box.y > 0)));
  const placeOf = (id: string): Shown | undefined => stacks.find(({ stack }) => stack.panels.includes(id));
  const bodies = $derived(Object.entries(panels).map(([id, panel]) => {
    const own = placeOf(id);
    const at = own ?? (panel.within === undefined ? undefined : placeOf(panel.within));
    const inner = own || !panel.within ? undefined : panels[panel.within]?.inner;
    const onTop = own ? id : inner?.top === id ? panel.within : null;
    return { id, panel, at, bar: inner?.bar ?? 0, shown: !!at && !at.stack.collapsed && at.stack.active === onTop && (!at.drawer || open) };
  }));

  const headless = ({ stack, strip, drawer }: Shown): boolean => !strip && !drawer && !stack.collapsed && !!panels[stack.active]?.headless;
  const headOf = (at: Shown): number => (headless(at) ? 0 : head);
  const hasFoot = ({ stack, strip }: Shown): boolean => !strip && !stack.collapsed && stack.panels.length > 1;
  const css = ({ x, y, w, h }: Box): string => `left:${x}px;top:${y}px;width:${w}px;height:${h}px`;
  const drawerCss = (size: number | undefined, top = 0, bottom = 0): string =>
    `inset:${top}px 0 ${bottom ? `calc(var(--bar-h, 0px) + ${bottom}px)` : "var(--bar-h, 0px)"} auto;width:${size === undefined ? "100vw" : `min(${size}px, 100vw)`}`;
  const bodyCss = (at: Shown, bar: number): string => {
    const top = headOf(at);
    const foot = hasFoot(at) ? head : 0;
    return at.drawer ? drawerCss(at.stack.size, top + bar, foot) : css({ ...at.box, y: at.box.y + top + bar, h: Math.max(0, at.box.h - top - bar - foot) });
  };
  const inside = ({ x, y, w, h }: Box, at: { x: number; y: number }): boolean => at.x >= x && at.x < x + w && at.y >= y && at.y < y + h;

  const focusTitle = (id: string): void => [...(place?.querySelectorAll<HTMLElement>("[data-dock-panel], [data-dock-inner]") ?? [])]
    .find(({ dataset }) => (dataset.dockPanel ?? dataset.dockInner) === id)?.focus();
  /** A change by a button or by the menu: they can be gone after it, so the focus goes to the title of the panel. */
  function change(next: DockNode, id: string): void {
    layout = next;
    void tick().then(() => focusTitle(id));
  }
  function choose({ expanded }: Shown, id: string, event: MouseEvent): void {
    if (side?.panels.includes(id)) side = { ...side, active: id };
    else if (!expanded) layout = show(layout, id);
    onselect?.(id);
    if (event.detail) panels[id]!.focus?.(); // 0: a key
  }

  // A panel that comes on top has its title in view. Nothing else moves what the user has scrolled.
  const tops = $derived(stacks.map(({ stack }) => [stack.active, ...stack.panels].join(" ")).join("\n"));
  $effect(() => {
    if (tops) for (const on of place?.querySelectorAll(".titles > .on[role=tab]") ?? []) on.scrollIntoView?.({ block: "nearest", inline: "nearest" });
  });

  // Moving. The guides stand over the place under the pointer and at the edges of the whole dock; the coloured area is where the panel will be.
  const SIDES: Side[] = ["left", "right", "top", "bottom"];
  const GUIDE = 36;
  const FAR = 5;
  /** `home`: back into the panel that it belongs to. */
  type Drop = Target | { to: "home"; panel: string; before?: string | undefined };
  interface Guide {
    target: Drop;
    side: Side | "fill";
    x: number;
    y: number;
  }
  let pressed: { panels: string[]; x: number; y: number } | null = null;
  let moved = $state.raw<{ panels: string[]; x: number; y: number } | null>(null);
  let target = $state.raw<Drop | null>(null);
  /** The panel that all of these belong to. */
  const homeOf = (ids: string[]): string | undefined => {
    const home = panels[ids[0]!]?.within;
    return ids.every((id) => panels[id]?.within === home) ? home : undefined;
  };
  const after = (ids: string[], where: Drop): DockNode => (where.to === "home" ? show(without(layout, ids), where.panel) : move(layout, ids, where));

  const edgeGuides = $derived<Guide[]>(SIDES.map((side) => ({
    target: { to: "edge", side }, side,
    x: side === "left" ? 28 : side === "right" ? width - 28 : width / 2,
    y: side === "top" ? 28 : side === "bottom" ? height - 28 : height / 2,
  })));
  /** The cross of guides in the middle of what is under the pointer. */
  const cross = $derived.by<Guide[]>(() => {
    if (!moved) return [];
    const point = moved;
    const over = now.stacks.find(({ box }) => inside(box, point));
    const box = over?.box ?? (now.centre && inside(now.centre, point) ? now.centre : null);
    if (!box || over?.expanded) return [];
    const panel = over ? over.stack.panels[0]! : null;
    // The place of what is moved, and nothing stays there.
    if (over && over.stack.panels.every((id) => point.panels.includes(id))) return [];
    const [x, y, step] = [box.x + box.w / 2, box.y + box.h / 2, GUIDE + 4];
    const home = homeOf(point.panels);
    // Over the body of the panel that they belong to the middle takes them back into it.
    const back = over && home && over.stack.active === home ? home : null;
    const middle: Drop | null = back ? (stackOf(layout, point.panels[0]!) ? { to: "home", panel: back } : null)
      : panel && !over!.stack.panels.includes(point.panels[0]!) ? { to: "stack", panel } : null;
    return [
      ...SIDES.map((side): Guide => ({
        target: { to: "beside", panel, side }, side,
        x: x + (side === "left" ? -step : side === "right" ? step : 0), y: y + (side === "top" ? -step : side === "bottom" ? step : 0),
      })),
      ...(middle ? [{ target: middle, side: "fill", x, y } satisfies Guide] : []),
    ];
  });
  const guides = $derived(moved ? [...edgeGuides, ...cross] : []);
  const preview = $derived.by(() => {
    const id = moved ? moved.panels[0]! : menu?.id;
    const next = moved ? target && after(moved.panels, target) : pointed;
    if (id === undefined || !next) return null;
    const at = stackOf(next, id) ? id : panels[id]?.within;
    return drawn(next).stacks.find(({ stack }) => at !== undefined && stack.panels.includes(at))?.box ?? null;
  });

  function targetAt(event: PointerEvent, point: { x: number; y: number }, own: string[]): Drop | null {
    const guide = guides.find(({ x, y }) => Math.abs(point.x - x) <= GUIDE / 2 && Math.abs(point.y - y) <= GUIDE / 2);
    if (guide) return guide.target;
    const under = (name: "dockPanel" | "dockInner") =>
      document.elementsFromPoint(event.clientX, event.clientY).find((element) => element instanceof HTMLElement && element.dataset[name]) as HTMLElement | undefined;
    /** The one that follows the title under the pointer, or this one itself over its first half. */
    const beforeOf = (title: HTMLElement, id: string, all: string[]) => {
      const { left, width: size } = title.getBoundingClientRect();
      const rest = all.filter((one) => !own.includes(one));
      return event.clientX < left + size / 2 ? id : rest[rest.indexOf(id) + 1];
    };
    // Over the bar of the panel that they belong to they come back into it.
    const home = homeOf(own);
    const host = home === undefined ? undefined : bodies.find(({ id }) => id === home);
    if (home && host?.shown && host.at && !host.at.expanded && inside({ ...host.at.box, y: host.at.box.y + headOf(host.at), h: panels[home]!.inner?.bar ?? 0 }, point)) {
      const tab = under("dockInner");
      const id = tab?.dataset.dockInner;
      if (!tab || !id) return { to: "home", panel: home };
      if (own.includes(id)) return null;
      const all = [...place!.querySelectorAll<HTMLElement>("[data-dock-inner]")].map(({ dataset }) => dataset.dockInner!);
      return { to: "home", panel: home, before: beforeOf(tab, id, all) };
    }
    // Over a header or bottom tab bar the panel joins its tabs, before or after the title under the pointer.
    const over = now.stacks.find((one) => {
      const shown = { ...one, drawer: false };
      return !one.strip && !one.expanded && (
        (!headless(shown) && inside({ ...one.box, h: head }, point))
        || (one.stack.panels.length > 1 && !one.stack.collapsed && inside({ ...one.box, y: one.box.y + one.box.h - head, h: head }, point))
      );
    });
    if (!over || over.stack.panels.every((id) => own.includes(id))) return null;
    const { panels: ids } = over.stack;
    const title = under("dockPanel");
    const id = title?.dataset.dockPanel;
    if (!title || !id || !ids.includes(id)) return { to: "stack", panel: ids[0]! };
    if (own.includes(id)) return null;
    return { to: "stack", panel: id, before: beforeOf(title, id, ids) };
  }

  function press(event: PointerEvent, { expanded }: Shown, ids: string[]): void {
    event.stopPropagation(); // the header takes the whole stack
    if (event.button || fixed || expanded) return;
    pressed = { panels: ids, x: event.clientX, y: event.clientY };
  }
  /** For the title of a panel in the bar of the one that it belongs to. */
  export function grab(event: PointerEvent, id: string): void {
    const at = placeOf(panels[id]?.within ?? "");
    if (at) press(event, at, [id]);
  }
  function drag(event: PointerEvent): void {
    if (!pressed || (!moved && Math.hypot(event.clientX - pressed.x, event.clientY - pressed.y) < FAR)) return;
    // The button went up outside the page.
    if (!event.buttons) return stop();
    // From here the events are not for the title: the end of a move is no click on it.
    if (!moved) place!.setPointerCapture(event.pointerId);
    const { left, top } = place!.getBoundingClientRect();
    const point = { x: event.clientX - left, y: event.clientY - top };
    moved = { panels: pressed.panels, ...point };
    target = targetAt(event, point, pressed.panels);
  }
  function drop(): void {
    if (moved && target && !moved.panels.some(isGone)) {
      layout = after(moved.panels, target);
      if (target.to === "home") onhome?.(moved.panels, target.before);
    }
    stop();
  }
  function stop(): void {
    pressed = null;
    moved = null;
    target = null;
  }
  function onkeydown(event: KeyboardEvent): void {
    if (event.key !== "Escape" || !moved) return;
    event.preventDefault();
    event.stopPropagation();
    stop();
  }

  // The borders. `pull` counts from the sizes that the border was made with: who holds it keeps it.
  interface Border {
    key: string;
    dir: Direction;
    style: string;
    drawer: boolean;
    size: number;
    pull: (by: number) => void;
    reset: () => void;
  }
  const borders = $derived.by<Border[]>(() => {
    if (side) {
      const start = side;
      const { size } = start;
      if (size === undefined || (over && !open)) return [];
      return [{
        key: "side", dir: "row", drawer: over, size, style: over ? `inset:0 min(${size}px, 100vw) 0 auto` : css({ x: width - sideWidth, y: 0, w: 0, h: height }),
        pull: (by) => (side = { ...start, size: size - by }), reset: () => (side = { ...start, size: undefined }),
      }];
    }
    if (expanded) return []; // the sizes belong to the layout of the user, and an expanded panel changes them all
    const start = layout;
    return now.dividers.map((divider) => ({
      key: [...divider.path, divider.index].join("."), dir: divider.dir, drawer: false, size: divider.sizes[divider.index]!, style: css(divider.box),
      pull: (by) => (layout = resize(start, divider, by, isFlex)), reset: () => (layout = resetSize(start, divider)),
    }));
  });
  let held = $state.raw<{ border: Border; at: number } | null>(null);
  const along = (event: PointerEvent, dir: Direction): number => (dir === "row" ? event.clientX : event.clientY);
  function hold(event: PointerEvent & { currentTarget: HTMLElement }, border: Border): void {
    if (event.button) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    held = { border, at: along(event, border.dir) };
  }
  function pull(event: PointerEvent): void {
    held?.border.pull(along(event, held.border.dir) - held.at);
  }
  function nudge(event: KeyboardEvent, border: Border): void {
    const by = { row: { ArrowLeft: -16, ArrowRight: 16 }, column: { ArrowUp: -16, ArrowDown: 16 } }[border.dir][event.key as never] as number | undefined;
    if (by === undefined) return;
    event.preventDefault();
    border.pull(by);
  }
  $effect(() => {
    busy = !!held || !!moved;
  });

  // The menu does the same without a mouse.
  let menu = $state.raw<{ id: string; x: number; y: number; moves: boolean } | null>(null);
  /** The layout that the item under the pointer gives. */
  let pointed = $state.raw<DockNode | null>(null);
  // A panel can go away under the hand of the user: its drag or its menu ends without a change.
  const isGone = (id: string): boolean => !(id in panels);
  $effect.pre(() => {
    void panels;
    if (pressed?.panels.some(isGone)) stop();
    if (menu && isGone(menu.id)) {
      menu = null;
      pointed = null;
    }
  });
  type Move = MenuAction & { next: DockNode };
  function openMenu(event: MouseEvent & { currentTarget: HTMLElement }, { expanded }: Shown, id: string): void {
    const moves = !fixed && !expanded;
    if (!moves && !panels[id]!.items?.length) return;
    event.preventDefault();
    pointed = null;
    menu = { id, ...menuPoint(event, event.currentTarget), moves };
  }
  /** As `grab`. */
  export function openInnerMenu(event: MouseEvent & { currentTarget: HTMLElement }, id: string): void {
    const at = placeOf(panels[id]?.within ?? "");
    if (at) openMenu(event, at, id);
  }
  function menuItems(id: string, moves: boolean): MenuItem[] {
    const first = panels[id]!.items ?? [];
    if (!moves) return first;
    return first.length ? [...first, "separator", { label: T("Переместить", "Move"), items: moveItems(id) }] : moveItems(id);
  }
  function moveItems(id: string): MenuItem[] {
    const item = (label: string, next: DockNode, done?: () => void): Move => ({ label, next, run: () => { change(next, id); done?.(); } });
    const to = (label: string, where: Target): MenuItem => item(label, move(layout, [id], where));
    const own = stackOf(layout, id);
    const { within: home } = panels[id]!;
    const others = Object.entries(panels).filter(([other]) => other !== id && stackOf(layout, other));
    return [
      ...(home && own ? [item(T(`Вернуть в панель «${panels[home]!.title}»`, `Back into “${panels[home]!.title}”`), after([id], { to: "home", panel: home }), () => onhome?.([id], undefined))] : []),
      ...(now.centre ? [
        to(T("Прикрепить слева", "Dock left"), { to: "beside", panel: null, side: "left" }),
        to(T("Прикрепить справа", "Dock right"), { to: "beside", panel: null, side: "right" }),
        to(T("Прикрепить сверху", "Dock at the top"), { to: "beside", panel: null, side: "top" }),
        to(T("Прикрепить снизу", "Dock at the bottom"), { to: "beside", panel: null, side: "bottom" }),
        to(T("Сверху на всю ширину", "Top, full width"), { to: "edge", side: "top" }),
        to(T("Снизу на всю ширину", "Bottom, full width"), { to: "edge", side: "bottom" }),
      ] : [
        to(T("Прикрепить слева", "Dock left"), { to: "edge", side: "left" }),
        to(T("Прикрепить справа", "Dock right"), { to: "edge", side: "right" }),
        to(T("Сверху на всю ширину", "Top, full width"), { to: "edge", side: "top" }),
        to(T("Снизу на всю ширину", "Bottom, full width"), { to: "edge", side: "bottom" }),
      ]),
      ...others.flatMap(([other, { title }]): MenuItem[] => [
        "separator",
        ...(own?.panels.includes(other) || other === home ? [] : [to(T(`Вкладкой к панели «${title}»`, `As a tab of “${title}”`), { to: "stack", panel: other })]),
        to(T(`Справа от панели «${title}»`, `Right of “${title}”`), { to: "beside", panel: other, side: "right" }),
        to(T(`Под панелью «${title}»`, `Below “${title}”`), { to: "beside", panel: other, side: "bottom" }),
      ]),
      "separator",
      // Back among others in its home: it stays on screen.
      item(T("Раскладка по умолчанию", "Default layout"), show(initial, home ?? id), () => onselect?.(id)),
    ];
  }
  function closeMenu(back: boolean): void {
    const id = menu?.id;
    menu = null;
    pointed = null;
    if (back && id) focusTitle(id);
  }
</script>

<svelte:window onkeydowncapture={onkeydown} />

{#snippet title(at: Shown, id: string)}
  {const { title, count, waiting, mark, note, close } = $derived(panels[id]!)}
  {const on = $derived(at.stack.active === id && !at.stack.collapsed)}
  <button type="button" role="tab" id={titleId(id)} data-dock-panel={id} class={["title", { on, moved: moved?.panels.includes(id) }]} aria-selected={on} aria-controls={bodyId(id)}
    tabindex={at.stack.active === id ? 0 : -1} onclick={(event) => choose(at, id, event)} oncontextmenu={(event) => openMenu(event, at, id)} onpointerdown={(event) => press(event, at, [id])}
    title={fixed || at.expanded ? undefined : T("Потяните, чтобы переместить панель; правая кнопка — меню", "Drag to move the panel; right-click for the menu")}>
    {@render mark?.(id)}<span class="name">{title}{#if note && !at.strip}{" "}<span class="note">{note}</span>{/if}</span>{#if count}<span class="number">{count}</span>{/if}<Count value={waiting ?? 0} title={T(`Ждут вас: ${waiting}`, `Waiting for you: ${waiting}`)} />
  </button>
  {#if close && !at.strip}
    <button type="button" class={["cross", { on }]} aria-label={close.label} title={close.title ?? close.label} onclick={close.run} onpointerdown={(event) => event.stopPropagation()}><Icon name="close" size={12} /></button>
  {/if}
{/snippet}

<div class={["dock", { moving: moved, held, fixed }]} style:--dock-head="{head}px" bind:this={place} bind:clientWidth={width} bind:clientHeight={height} role="presentation"
  onpointermove={drag} onpointerup={drop} onpointercancel={stop}>
  <div class="centre" style={now.centre ? css(now.centre) : undefined} hidden={!now.centre}>{@render centre()}</div>

  {#each stacks as at (at.stack.panels.join(" "))}
    {const { stack, dir, first, strip, expanded, drawer } = $derived(at)}
    {const active = $derived(panels[stack.active]!)}
    {const multi = $derived(!strip && !stack.collapsed && stack.panels.length > 1)}
    {const noHead = $derived(headless(at))}
    <div class={["stack", { strip, expanded, drawer, multi }]} style={drawer ? drawerCss(stack.size) : css(at.box)} hidden={drawer && !open} data-drawer={drawer || undefined}>
      {#if !noHead}
        <div class="head" role="presentation" onpointerdown={(event) => press(event, at, stack.panels)}>
          {#if strip}
            <button type="button" class="toggle" onclick={() => change(show(layout, stack.active), stack.active)} aria-label={T("Развернуть панель", "Expand the panel")}
              title={T("Развернуть панель", "Expand the panel")}><Icon name={first ? "to-rail" : "from-rail"} /></button>
            <div class="titles" role="tablist" tabindex="-1" aria-label={T("Панели", "Panels")} aria-orientation="vertical"
              onkeydown={(event) => moveChoice(event, "[role=tab]")} {@attach scrollSideways}>
              {#each stack.panels as id (id)}{@render title(at, id)}{/each}
            </div>
            {#each stack.panels as id (id)}{@render panels[id]!.strip?.()}{/each}
          {:else if multi}
            <button type="button" class={["caption", { moved: moved?.panels.includes(stack.active) }]}
              onclick={(event) => choose(at, stack.active, event)} oncontextmenu={(event) => openMenu(event, at, stack.active)}
              title={fixed || expanded ? undefined : T("Потяните, чтобы переместить панель; правая кнопка — меню", "Drag to move the panel; right-click for the menu")}>
              {@render active.mark?.(stack.active)}<span class="name">{active.title}{#if active.note}{" "}<span class="note">{active.note}</span>{/if}</span>{#if active.count}<span class="number">{active.count}</span>{/if}<Count value={active.waiting ?? 0} title={T(`Ждут вас: ${active.waiting}`, `Waiting for you: ${active.waiting}`)} />
            </button>
          {:else}
            <div class="titles single" role="tablist" aria-label={T("Панели", "Panels")}>
              <button type="button" class={["caption", { moved: moved?.panels.includes(stack.active) }]}
                role="tab" aria-selected={!stack.collapsed} aria-controls={bodyId(stack.active)}
                id={titleId(stack.active)} data-dock-panel={stack.active}
                onclick={(event) => choose(at, stack.active, event)} oncontextmenu={(event) => openMenu(event, at, stack.active)}
                title={fixed || expanded ? undefined : T("Потяните, чтобы переместить панель; правая кнопка — меню", "Drag to move the panel; right-click for the menu")}>
                {@render active.mark?.(stack.active)}<span class="name">{active.title}{#if active.note}{" "}<span class="note">{active.note}</span>{/if}</span>{#if active.count}<span class="number">{active.count}</span>{/if}<Count value={active.waiting ?? 0} title={T(`Ждут вас: ${active.waiting}`, `Waiting for you: ${active.waiting}`)} />
              </button>
            </div>
          {/if}
          {#if !strip}
            {#if active.close}
              <button type="button" class="cross head-cross" aria-label={active.close.label} title={active.close.title ?? active.close.label} onclick={active.close.run} onpointerdown={(event) => event.stopPropagation()}><Icon name="close" size={12} /></button>
            {/if}
            {#if drawer}
              <button type="button" class="toggle" onclick={onclose} aria-label={T("Закрыть панель", "Close the panel")} title={T("Закрыть панель", "Close the panel")}><Icon name="close" /></button>
            {:else if !fixed && !expanded}
              <button type="button" class="toggle" onpointerdown={(event) => event.stopPropagation()}
                onclick={() => change(stack.collapsed ? show(layout, stack.active) : collapse(layout, stack.active), stack.active)}
                aria-label={stack.collapsed ? T("Развернуть панель", "Expand the panel") : T("Свернуть панель", "Collapse the panel")}
                title={stack.collapsed ? T("Развернуть панель", "Expand the panel") : T("Свернуть панель: она продолжит работать", "Collapse the panel: it keeps running")}>
                <span class={["arrow", dir]}><Icon name={first === !stack.collapsed ? "from-rail" : "to-rail"} /></span>
              </button>
            {/if}
          {/if}
        </div>
      {/if}
      {#if multi}
        <div class="foot" role="presentation">
          <div class="titles" role="tablist" tabindex="-1" aria-label={T("Панели", "Panels")} aria-orientation="horizontal"
            onkeydown={(event) => moveChoice(event, "[role=tab]")} {@attach scrollSideways}>
            {#each stack.panels as id (id)}{@render title(at, id)}{/each}
          </div>
        </div>
      {/if}
    </div>
  {/each}

  {#each bodies as { id, panel, at, bar, shown } (id)}
    <div class={["body", { drawer: at?.drawer }]} id={bodyId(id)} role="tabpanel" aria-labelledby={titleId(id)} hidden={!shown} data-drawer={at?.drawer || undefined}
      style={at && shown ? bodyCss(at, bar) : undefined}>{@render panel.body(id)}</div>
  {/each}

  {#each lines as box, index (index)}<div class={["line", { left: box.x > 0, top: box.y > 0 }]} style={css(box)}></div>{/each}

  {#each borders as border (border.key)}
    <!-- svelte-ignore a11y_no_noninteractive_tabindex, a11y_no_noninteractive_element_interactions -->
    <div class={["divider", border.dir, { drawer: border.drawer }]} role="separator" tabindex="0" aria-orientation={border.dir === "row" ? "vertical" : "horizontal"}
      aria-valuenow={Math.round(border.size)} aria-label={T("Граница панелей", "Border of the panels")} style={border.style} data-drawer={border.drawer || undefined}
      title={T("Потяните, чтобы изменить размер; двойной щелчок — по умолчанию", "Drag to change the size; double-click to reset")}
      onpointerdown={(event) => hold(event, border)} onpointermove={pull} onlostpointercapture={() => (held = null)} ondblclick={border.reset} onkeydown={(event) => nudge(event, border)}></div>
  {/each}

  {#if preview}<div class="preview" style={css(preview)}></div>{/if}
  {#if moved}
    <div class="shade"></div>
    {#each guides as guide (`${JSON.stringify(guide.target)}`)}
      <div class={["guide", guide.side, { on: JSON.stringify(guide.target) === JSON.stringify(target) }]} style="left:{guide.x - GUIDE / 2}px;top:{guide.y - GUIDE / 2}px"><i></i></div>
    {/each}
    <div class="ghost" style="left:{moved.x + 14}px;top:{moved.y + 14}px">{moved.panels.map((id) => panels[id]?.title).join(" + ")}</div>
  {/if}
</div>

{#if menu && panels[menu.id]}
  {#key menu}<ContextMenu label={panels[menu.id]!.title} x={menu.x} y={menu.y} onclose={closeMenu} items={menuItems(menu.id, menu.moves)}
    onpoint={(item) => (pointed = item && item !== "separator" && "next" in item ? (item as Move).next : null)} />{/key}
{/if}

<style>
  /* `clip`, not `hidden`: nothing can scroll it, also not the focus on something that sticks out. */
  .dock { position: relative; height: 100%; min-width: 0; overflow: clip; background: var(--bg); }
  .centre, .stack, .body, .divider, .shade, .preview, .guide, .ghost { position: absolute; }
  .centre { overflow: auto; }
  .stack { display: flex; flex-direction: column; justify-content: space-between; background: var(--surface); }
  /* Over the bodies: they would cover the line of a neighbour. */
  .line { position: absolute; z-index: 2; box-sizing: border-box; border: 0 solid var(--rule); pointer-events: none; }
  .line.left { border-left-width: 1px; }
  .line.top { border-top-width: 1px; }
  /* No size container here: in some browsers it would be the origin of a fixed menu inside of it. */
  .body { display: flex; flex-direction: column; overflow: auto; background: var(--surface); }
  /* Over the whole window, also over the header of the page. Not over the bar of a phone. */
  .drawer { position: fixed; z-index: 31; }
  .stack.drawer { box-shadow: var(--sh-dialog); }

  .head { flex: none; display: flex; align-items: stretch; height: var(--dock-head, 28px); background: var(--surface); box-shadow: inset 0 -1px 0 var(--line); cursor: grab; touch-action: none; user-select: none; }
  .foot { flex: none; margin-top: auto; display: flex; align-items: stretch; height: var(--dock-head, 28px); background: var(--tabs-bg); box-shadow: inset 0 1px 0 var(--rule); user-select: none; }
  .caption { flex: 1; min-width: 0; display: flex; align-items: center; gap: 5px; padding: 0 10px; font-size: 12px; font-weight: 600; color: var(--ink); text-align: left; cursor: grab; touch-action: none; }
  .caption:focus-visible { outline-offset: -3px; }
  .caption.moved { opacity: .45; }
  /* Titles get narrower first; then the row scrolls with the wheel. The padding shows the close button after the title too. */
  .titles { display: flex; min-width: 0; outline: none; overflow: auto hidden; scrollbar-width: none; scroll-padding-right: 20px; }
  .titles.single { flex: 1; }
  button { font: inherit; line-height: 1; border: 0; background: transparent; color: var(--ink-2); }
  .title { position: relative; display: flex; align-items: center; gap: 5px; min-width: 60px; padding: 0 10px; font-size: 12px; font-weight: 500; cursor: grab; touch-action: none; }
  .fixed .head, .expanded .head, .fixed .caption, .expanded .caption { cursor: default; }
  .fixed .title, .expanded .title { cursor: pointer; }
  .title:hover { color: var(--ink); background: var(--ghost-hover); }
  .foot .title.on { background: var(--surface); color: var(--ink); font-weight: 600; box-shadow: var(--tab-right), var(--tab-bottom); }
  .foot .title + .title.on { box-shadow: var(--tab-left), var(--tab-right), var(--tab-bottom); }
  .title:focus-visible { outline-offset: -3px; }
  .title.moved { opacity: .45; }
  .name { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; line-height: 1.4; }
  .note { color: var(--faint); font-weight: 400; }
  .cross { flex: none; display: flex; align-items: center; justify-content: center; width: 20px; padding: 0 6px 0 0; color: var(--faint); cursor: pointer; }
  .cross:hover { color: var(--ink); }
  .head-cross { width: 22px; height: 22px; margin: 3px 0; padding: 0; border-radius: 4px; color: var(--muted); }
  .head-cross:hover { background: var(--ghost-hover); color: var(--ink); }
  .foot .cross.on { background: var(--surface); box-shadow: var(--tab-right), var(--tab-bottom); }
  .foot .title.on:has(+ .cross) { box-shadow: var(--tab-left), var(--tab-bottom); }
  .number { color: var(--faint); font-weight: 500; font-variant-numeric: tabular-nums; }
  .toggle { flex: none; display: flex; align-items: center; justify-content: center; width: 22px; height: 22px; margin: 3px 3px 3px 2px; padding: 0; border-radius: 4px; color: var(--muted); cursor: pointer; }
  .toggle:hover { background: var(--ghost-hover); color: var(--ink); }
  :global([data-phone]) .toggle { width: 48px; height: 36px; margin: 0; }

  .arrow.column { transform: rotate(90deg); }

  .strip .head { flex-direction: column; align-items: center; height: 100%; gap: 4px; overflow: hidden; box-shadow: none; background: var(--surface); }
  .strip .toggle { margin: 3px 0 0; }
  .strip .titles { flex: none; flex-direction: column; gap: 3px; min-height: 0; overflow: visible; }
  .strip .title { flex-direction: column; width: 24px; min-width: 0; padding: 8px 0; border-radius: 4px; }
  .strip .name { writing-mode: vertical-rl; transform: rotate(180deg); }

  .divider { z-index: 3; touch-action: none; user-select: none; }
  .divider.drawer { z-index: 32; width: 0; }
  .divider.row { margin-left: -3px; padding: 0 3px; box-sizing: content-box; cursor: col-resize; }
  .divider.row.drawer { margin: 0 -3px 0 0; }
  .divider.column { margin-top: -3px; padding: 3px 0; box-sizing: content-box; cursor: row-resize; }
  .divider:hover, .held .divider:active { background: color-mix(in srgb, var(--ink) 14%, transparent); }

  .moving, .moving :global(*) { cursor: grabbing !important; }
  .shade { inset: 0; z-index: 5; }
  .preview { z-index: 6; background: color-mix(in srgb, var(--link) 18%, transparent); box-shadow: inset 0 0 0 2px var(--link); border-radius: 4px; pointer-events: none; }
  .guide { z-index: 7; width: 36px; height: 36px; border-radius: 8px; background: var(--surface); box-shadow: var(--sh-menu); pointer-events: none; }
  .guide i { position: absolute; inset: 8px; border-radius: 3px; box-shadow: inset 0 0 0 1.5px var(--link); overflow: hidden; }
  .guide i::before { content: ""; position: absolute; inset: 0; background: var(--link); }
  .guide.left i::before { right: 55%; }
  .guide.right i::before { left: 55%; }
  .guide.top i::before { bottom: 55%; }
  .guide.bottom i::before { top: 55%; }
  .guide.fill i::before { opacity: .35; }
  .guide.on { background: var(--link); }
  .guide.on i { box-shadow: inset 0 0 0 1.5px var(--surface); }
  .guide.on i::before { background: var(--surface); }
  .ghost { z-index: 8; padding: 5px 10px; border-radius: 4px; background: var(--surface); color: var(--ink); box-shadow: var(--sh-pop); font-size: 12px; font-weight: 600; white-space: nowrap; pointer-events: none; }
</style>
