<script lang="ts" module>
  import type { Snippet } from "svelte";

  export interface DockPanel {
    title: string;
    /** The number after the title. */
    count?: number | undefined;
    /** How many things in the panel wait for the user: also on a collapsed panel. */
    waiting?: number | undefined;
    /** The width that the panel has until the user changes it. */
    width: number;
    body: Snippet;
    /** Under the title of the collapsed panel at the side. */
    strip?: Snippet;
    /** The user pressed the title with the pointer: the focus can go into the body. The keyboard leaves it on the title. */
    focus?: () => void;
  }
</script>

<script lang="ts">
  import { tick } from "svelte";
  import { T } from "../lib/lang.svelte.ts";
  import ContextMenu, { menuPoint } from "./ContextMenu.svelte";
  import Count from "./Count.svelte";
  import {
    arrange, type Box, collapse, type Direction, type DockNode, expand, HEAD, move, type Placed, resetSize, resize, show, type Side, type Stack, stackOf, type Target,
  } from "./dock.ts";
  import Icon from "./Icon.svelte";
  import type { MenuItem } from "./MenuList.svelte";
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
  }
  let { layout = $bindable(), panels, centre, initial, expanded, side = $bindable(), over = false, open = false, onclose, busy = $bindable(false) }: Props = $props();

  let place = $state<HTMLElement>();
  let width = $state(0);
  let height = $state(0);
  const fixed = $derived(!!side);
  const sideWidth = $derived(!side || over ? 0 : Math.min(side.size ?? width, width));
  const whole = $derived<Box>({ x: 0, y: 0, w: width - sideWidth, h: height });
  const widthOf = (id: string): number => panels[id]?.width ?? 0;
  const drawn = (tree: DockNode) => arrange(expanded ? expand(tree, expanded) : tree, whole, widthOf);
  const now = $derived(drawn(layout));

  interface Shown extends Placed {
    drawer: boolean;
  }
  const stacks = $derived<Shown[]>([
    ...now.stacks.map((one) => ({ ...one, drawer: false })),
    ...(side ? [{ stack: side, box: { x: width - sideWidth, y: 0, w: sideWidth, h: height }, dir: "row", first: false, strip: false, expanded: false, drawer: over } satisfies Shown] : []),
  ]);
  const bodies = $derived(Object.entries(panels).map(([id, panel]) => {
    const at = stacks.find(({ stack }) => stack.panels.includes(id));
    return { id, panel, at, shown: !!at && !at.stack.collapsed && at.stack.active === id && (!at.drawer || open) };
  }));

  const css = ({ x, y, w, h }: Box): string => `left:${x}px;top:${y}px;width:${w}px;height:${h}px`;
  const drawerCss = (size: number | undefined, top = 0): string => `inset:${top}px 0 0 auto;width:${size === undefined ? "100vw" : `min(${size}px, 100vw)`}`;
  const bodyCss = ({ stack, box, drawer }: Shown): string => (drawer ? drawerCss(stack.size, HEAD) : css({ ...box, y: box.y + HEAD, h: Math.max(0, box.h - HEAD) }));
  const inside = ({ x, y, w, h }: Box, at: { x: number; y: number }): boolean => at.x >= x && at.x < x + w && at.y >= y && at.y < y + h;

  const focusTitle = (id: string): void => place?.querySelector<HTMLElement>(`[data-dock-panel="${id}"]`)?.focus();
  /** A change by a button or by the menu: they can be gone after it, so the focus goes to the title of the panel. */
  function change(next: DockNode, id: string): void {
    layout = next;
    void tick().then(() => focusTitle(id));
  }
  function choose({ expanded }: Shown, id: string, event: MouseEvent): void {
    if (side?.panels.includes(id)) side = { ...side, active: id };
    else if (!expanded) layout = show(layout, id);
    if (event.detail) panels[id]!.focus?.(); // 0: a key
  }

  // Moving. The guides stand over the place under the pointer and at the edges of the whole dock; the coloured area is where the panel will be.
  const SIDES: Side[] = ["left", "right", "top", "bottom"];
  const GUIDE = 36;
  const FAR = 5;
  interface Guide {
    target: Target;
    side: Side | "fill";
    x: number;
    y: number;
  }
  let pressed: { panels: string[]; x: number; y: number } | null = null;
  let moved = $state.raw<{ panels: string[]; x: number; y: number } | null>(null);
  let target = $state.raw<Target | null>(null);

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
    return [
      ...SIDES.map((side): Guide => ({
        target: { to: "beside", panel, side }, side,
        x: x + (side === "left" ? -step : side === "right" ? step : 0), y: y + (side === "top" ? -step : side === "bottom" ? step : 0),
      })),
      ...(panel && !over!.stack.panels.includes(point.panels[0]!) ? [{ target: { to: "stack", panel }, side: "fill", x, y } satisfies Guide] : []),
    ];
  });
  const guides = $derived(moved ? [...edgeGuides, ...cross] : []);
  const preview = $derived.by(() => {
    if (!moved || !target) return null;
    const [first] = moved.panels;
    return drawn(move(layout, moved.panels, target)).stacks.find(({ stack }) => stack.panels.includes(first!))?.box ?? null;
  });

  function targetAt(event: PointerEvent, point: { x: number; y: number }, own: string[]): Target | null {
    const guide = guides.find(({ x, y }) => Math.abs(point.x - x) <= GUIDE / 2 && Math.abs(point.y - y) <= GUIDE / 2);
    if (guide) return guide.target;
    // Over a header the panel joins its tabs, before or after the title under the pointer.
    const over = now.stacks.find(({ box, strip, expanded }) => !strip && !expanded && inside({ ...box, h: HEAD }, point));
    if (!over || over.stack.panels.every((id) => own.includes(id))) return null;
    const { panels: ids } = over.stack;
    const title = document.elementsFromPoint(event.clientX, event.clientY).find((element) => element instanceof HTMLElement && element.dataset.dockPanel) as HTMLElement | undefined;
    const id = title?.dataset.dockPanel;
    if (!title || !id) return { to: "stack", panel: ids[0]! };
    if (own.includes(id)) return null;
    const { left, width: size } = title.getBoundingClientRect();
    const rest = ids.filter((one) => !own.includes(one));
    return { to: "stack", panel: id, before: event.clientX < left + size / 2 ? id : rest[rest.indexOf(id) + 1] };
  }

  function press(event: PointerEvent, { expanded }: Shown, ids: string[]): void {
    event.stopPropagation(); // the header takes the whole stack
    if (event.button || fixed || expanded) return;
    pressed = { panels: ids, x: event.clientX, y: event.clientY };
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
    if (moved && target) layout = move(layout, moved.panels, target);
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
      pull: (by) => (layout = resize(start, divider, by)), reset: () => (layout = resetSize(start, divider)),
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
  let menu = $state.raw<{ id: string; x: number; y: number } | null>(null);
  function openMenu(event: MouseEvent & { currentTarget: HTMLElement }, { expanded }: Shown, id: string): void {
    if (fixed || expanded) return;
    event.preventDefault();
    menu = { id, ...menuPoint(event, event.currentTarget) };
  }
  function menuItems(id: string): MenuItem[] {
    const to = (label: string, where: Target): MenuItem => ({ label, run: () => change(move(layout, [id], where), id) });
    const own = stackOf(layout, id);
    const others = Object.entries(panels).filter(([other]) => other !== id && stackOf(layout, other));
    return [
      to(T("Прикрепить слева", "Dock left"), { to: "beside", panel: null, side: "left" }),
      to(T("Прикрепить справа", "Dock right"), { to: "beside", panel: null, side: "right" }),
      to(T("Прикрепить сверху", "Dock at the top"), { to: "beside", panel: null, side: "top" }),
      to(T("Прикрепить снизу", "Dock at the bottom"), { to: "beside", panel: null, side: "bottom" }),
      to(T("Сверху на всю ширину", "Top, full width"), { to: "edge", side: "top" }),
      to(T("Снизу на всю ширину", "Bottom, full width"), { to: "edge", side: "bottom" }),
      ...others.flatMap(([other, { title }]): MenuItem[] => [
        "separator",
        ...(own?.panels.includes(other) ? [] : [to(T(`Вкладкой к панели «${title}»`, `As a tab of “${title}”`), { to: "stack", panel: other })]),
        to(T(`Справа от панели «${title}»`, `Right of “${title}”`), { to: "beside", panel: other, side: "right" }),
        to(T(`Под панелью «${title}»`, `Below “${title}”`), { to: "beside", panel: other, side: "bottom" }),
      ]),
      "separator",
      { label: T("Раскладка по умолчанию", "Default layout"), run: () => change(show(initial, id), id) },
    ];
  }
  function closeMenu(back: boolean): void {
    const id = menu?.id;
    menu = null;
    if (back && id) focusTitle(id);
  }
</script>

<svelte:window onkeydowncapture={onkeydown} />

{#snippet title(at: Shown, id: string)}
  {const { title, count, waiting } = $derived(panels[id]!)}
  {const on = $derived(at.stack.active === id && !at.stack.collapsed)}
  <button type="button" role="tab" id="dock-title-{id}" data-dock-panel={id} class={["title", { on, moved: moved?.panels.includes(id) }]} aria-selected={on} aria-controls="dock-{id}"
    tabindex={at.stack.active === id ? 0 : -1} onclick={(event) => choose(at, id, event)} oncontextmenu={(event) => openMenu(event, at, id)} onpointerdown={(event) => press(event, at, [id])}
    title={fixed || at.expanded ? undefined : T("Потяните, чтобы переместить панель; правая кнопка — меню", "Drag to move the panel; right-click for the menu")}>
    <span class="name">{title}</span>{#if count}<span class="number">{count}</span>{/if}<Count value={waiting ?? 0} title={T(`Ждут вас: ${waiting}`, `Waiting for you: ${waiting}`)} />
  </button>
{/snippet}

<div class={["dock", { moving: moved, held, fixed }]} bind:this={place} bind:clientWidth={width} bind:clientHeight={height} role="presentation"
  onpointermove={drag} onpointerup={drop} onpointercancel={stop}>
  <div class="centre" style={now.centre ? css(now.centre) : undefined} hidden={!now.centre}>{@render centre()}</div>

  {#each stacks as at (at.stack.panels.join(" "))}
    {const { stack, dir, first, strip, expanded, drawer } = $derived(at)}
    <div class={["stack", { strip, expanded, drawer }]} style={drawer ? drawerCss(stack.size) : css(at.box)} hidden={drawer && !open} data-drawer={drawer || undefined}>
      <div class="head" role="presentation" onpointerdown={(event) => press(event, at, stack.panels)}>
        {#if strip}
          <button type="button" class="toggle" onclick={() => change(show(layout, stack.active), stack.active)} aria-label={T("Развернуть панель", "Expand the panel")}
            title={T("Развернуть панель", "Expand the panel")}><Icon name={first ? "to-rail" : "from-rail"} /></button>
        {/if}
        <div class="titles" role="tablist" tabindex="-1" aria-label={T("Панели", "Panels")} aria-orientation={strip ? "vertical" : "horizontal"}
          onkeydown={(event) => moveChoice(event, "[role=tab]")}>
          {#each stack.panels as id (id)}{@render title(at, id)}{/each}
        </div>
        {#if strip}
          {#each stack.panels as id (id)}{@render panels[id]!.strip?.()}{/each}
        {:else if drawer}
          <button type="button" class="toggle" onclick={onclose} aria-label={T("Закрыть панель", "Close the panel")} title={T("Закрыть панель", "Close the panel")}><Icon name="close" /></button>
        {:else if !fixed && !expanded}
          <button type="button" class="toggle" onpointerdown={(event) => event.stopPropagation()}
            onclick={() => change(stack.collapsed ? show(layout, stack.active) : collapse(layout, stack.active), stack.active)}
            aria-label={stack.collapsed ? T("Развернуть панель", "Expand the panel") : T("Свернуть панель", "Collapse the panel")}
            title={stack.collapsed ? T("Развернуть панель", "Expand the panel") : T("Свернуть панель: она продолжит работать", "Collapse the panel: it keeps running")}>
            <span class={["arrow", dir]}><Icon name={first === !stack.collapsed ? "from-rail" : "to-rail"} /></span>
          </button>
        {/if}
      </div>
    </div>
  {/each}

  {#each bodies as { id, panel, at, shown } (id)}
    <div class={["body", { drawer: at?.drawer }]} id="dock-{id}" role="tabpanel" aria-labelledby="dock-title-{id}" hidden={!shown} data-drawer={at?.drawer || undefined}
      style={at && shown ? bodyCss(at) : undefined}>{@render panel.body()}</div>
  {/each}

  {#each borders as border (border.key)}
    <!-- svelte-ignore a11y_no_noninteractive_tabindex, a11y_no_noninteractive_element_interactions -->
    <div class={["divider", border.dir, { drawer: border.drawer }]} role="separator" tabindex="0" aria-orientation={border.dir === "row" ? "vertical" : "horizontal"}
      aria-valuenow={Math.round(border.size)} aria-label={T("Граница панелей", "Border of the panels")} style={border.style} data-drawer={border.drawer || undefined}
      title={T("Потяните, чтобы изменить размер; двойной щелчок — по умолчанию", "Drag to change the size; double-click to reset")}
      onpointerdown={(event) => hold(event, border)} onpointermove={pull} onlostpointercapture={() => (held = null)} ondblclick={border.reset} onkeydown={(event) => nudge(event, border)}></div>
  {/each}

  {#if moved}
    <div class="shade"></div>
    {#if preview}<div class="preview" style={css(preview)}></div>{/if}
    {#each guides as guide (`${JSON.stringify(guide.target)}`)}
      <div class={["guide", guide.side, { on: JSON.stringify(guide.target) === JSON.stringify(target) }]} style="left:{guide.x - GUIDE / 2}px;top:{guide.y - GUIDE / 2}px"><i></i></div>
    {/each}
    <div class="ghost" style="left:{moved.x + 14}px;top:{moved.y + 14}px">{moved.panels.map((id) => panels[id]!.title).join(" + ")}</div>
  {/if}
</div>

{#if menu}
  {#key menu}<ContextMenu label={panels[menu.id]!.title} x={menu.x} y={menu.y} onclose={closeMenu} items={menuItems(menu.id)} />{/key}
{/if}

<style>
  /* `clip`, not `hidden`: nothing can scroll it, also not the focus on something that sticks out. */
  .dock { position: relative; height: 100%; min-width: 0; overflow: clip; background: var(--bg); }
  .centre, .stack, .body, .divider, .shade, .preview, .guide, .ghost { position: absolute; }
  .centre { overflow: auto; }
  /* The border of a stack lies outside it, so it costs no space: a neighbour covers it where there is one. */
  .stack { background: var(--surface); box-shadow: 0 0 0 1px var(--rule); }
  /* No size container here: in some browsers it would be the origin of a fixed menu inside of it. */
  .body { display: flex; flex-direction: column; overflow: auto; background: var(--surface); }
  /* Over the whole window, also over the header of the page. */
  .drawer { position: fixed; z-index: 31; }
  .stack.drawer { box-shadow: var(--sh-dialog); }

  .head { display: flex; align-items: stretch; height: 36px; background: var(--tabs-bg); box-shadow: inset 0 -1px 0 var(--rule); cursor: grab; touch-action: none; user-select: none; }
  .titles { display: flex; min-width: 0; outline: none; }
  button { font: inherit; line-height: 1; border: 0; background: transparent; color: var(--ink-2); }
  .title { position: relative; display: flex; align-items: center; gap: 7px; min-width: 0; padding: 0 14px; font-size: 13px; font-weight: 500; cursor: grab; touch-action: none; }
  .fixed .head, .expanded .head { cursor: default; }
  .fixed .title, .expanded .title { cursor: pointer; }
  .title:hover { color: var(--ink); background: var(--ghost-hover); }
  .title.on { background: var(--surface); color: var(--ink); font-weight: 600; box-shadow: inset -1px 0 0 var(--rule), inset 0 2px 0 var(--ink); }
  .title + .title.on { box-shadow: inset 1px 0 0 var(--rule), inset -1px 0 0 var(--rule), inset 0 2px 0 var(--ink); }
  .title:focus-visible { outline-offset: -3px; }
  .title.moved { opacity: .45; }
  .name { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; line-height: 1.4; }
  .number { color: var(--faint); font-weight: 500; font-variant-numeric: tabular-nums; }
  .toggle { flex: none; display: flex; align-items: center; justify-content: center; width: 28px; height: 28px; margin: 4px 4px 4px auto; padding: 0; border-radius: 6px; color: var(--muted); cursor: pointer; }
  .toggle:hover { background: var(--ghost-hover); color: var(--ink); }

  .arrow.column { transform: rotate(90deg); }

  .strip .head { flex-direction: column; align-items: center; height: 100%; gap: 6px; overflow: hidden; box-shadow: none; background: var(--surface); }
  .strip .toggle { margin: 4px 0 0; }
  .strip .titles { flex: none; flex-direction: column; gap: 4px; min-height: 0; }
  .strip .title { flex-direction: column; width: 32px; padding: 10px 0; border-radius: 6px; }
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
  .ghost { z-index: 8; padding: 7px 12px; border-radius: 8px; background: var(--surface); color: var(--ink); box-shadow: var(--sh-pop); font-size: 13px; font-weight: 600; white-space: nowrap; pointer-events: none; }
</style>
