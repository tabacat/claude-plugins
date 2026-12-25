<script lang="ts" module>
  export type MenuItem =
    | { label: string; meta?: string; danger?: boolean; disabled?: boolean; title?: string; run: () => void }
    | "separator";
</script>

<script lang="ts">
  /** The open list of a menu. Who shows it sets the place, the width and what `onclose` does with the focus. */
  interface Props {
    items: MenuItem[];
    label: string;
    onclose: (back: boolean) => void;
    /** The item under the pointer or the one that the keys have reached; null when there is none any more. */
    onpoint?: ((item: MenuItem | null) => void) | undefined;
  }
  let { items, label, onclose, onpoint }: Props = $props();
  let list: HTMLElement;
  /** The pointer has moved over the list. A menu that opens under a pointer at rest is not pointed at. */
  let moved = false;

  const enabled = () => [...list.querySelectorAll<HTMLButtonElement>("[role=menuitem]:not(:disabled)")];

  /** Puts the focus on the first item (0) or on the last one (-1). */
  export function focus(at: 0 | -1): void {
    enabled().at(at)?.focus();
  }

  /** The keys of an open menu, also when the focus is still on its button. */
  export function keydown(event: KeyboardEvent): void {
    if (event.key === "Escape") {
      event.preventDefault();
      event.stopPropagation();
      onclose(true);
      return;
    }
    const buttons = enabled();
    if (!buttons.length) return;
    const at = buttons.indexOf(document.activeElement as HTMLButtonElement);
    const to = { ArrowDown: (at + 1) % buttons.length, ArrowUp: (Math.max(at, 0) - 1 + buttons.length) % buttons.length, Home: 0, End: buttons.length - 1 }[event.key];
    if (to === undefined) return;
    event.preventDefault();
    buttons[to]!.focus();
    // Not with every focus: the first item has it as soon as the menu opens, also by the mouse.
    onpoint?.(items.filter((item) => item !== "separator" && !item.disabled)[to]!);
  }
</script>

<div class="menu" role="menu" aria-label={label} bind:this={list}>
  {#each items as item, index (index)}
    {#if item === "separator"}
      <div class="separator" role="separator"></div>
    {:else}
      <button type="button" role="menuitem" class={["item", item.danger && "danger"]} disabled={item.disabled} title={item.title}
        onpointermove={() => { moved = true; onpoint?.(item); }}
        onpointerenter={() => { if (moved) onpoint?.(item); }}
        onpointerleave={() => onpoint?.(null)}
        onblur={() => onpoint?.(null)}
        onclick={() => { const { run } = item; onclose(true); run(); }}>
        <span>{item.label}</span>{#if item.meta}<span class="meta">{item.meta}</span>{/if}
      </button>
    {/if}
  {/each}
</div>

<style>
  .menu {
    display: flex; flex-direction: column; background: var(--surface); border-radius: 10px; padding: 6px; box-shadow: var(--sh-menu); font-size: 13.5px;
  }
  .item {
    font: inherit; cursor: pointer; display: inline-flex; align-items: center; justify-content: space-between; gap: 8px; background: none; border: 0;
    border-radius: 6px; padding: 8px 10px; min-height: 36px; font-size: 13.5px; font-weight: 400; color: var(--ink); text-align: left; line-height: 1.3;
  }
  .meta { font-size: 12px; color: var(--faint); }
  .item:hover:not(:disabled) { background: var(--surface-2); }
  .item:focus-visible { outline: none; background: var(--menu-focus); box-shadow: var(--ring-item); }
  .danger { color: var(--w-fail); }
  .item:disabled { opacity: .45; cursor: not-allowed; }
  .separator { height: 1px; background: var(--line); margin: 4px 0; }
</style>
