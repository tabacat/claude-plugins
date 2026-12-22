<script lang="ts" module>
  export type MenuItem =
    | { label: string; meta?: string; danger?: boolean; disabled?: boolean; title?: string; run: () => void }
    | "separator";
</script>

<script lang="ts">
  import { tick } from "svelte";

  /** The "⋯" button with its menu. */
  let { items, label, disabled = false }: { items: MenuItem[]; label: string; disabled?: boolean } = $props();
  let open = $state(false);
  let wrap: HTMLElement;
  let button: HTMLButtonElement;

  const enabled = () => [...wrap.querySelectorAll<HTMLButtonElement>("[role=menuitem]:not(:disabled)")];

  async function show(at: 0 | -1 = 0) {
    open = true;
    await tick();
    enabled().at(at)?.focus();
  }

  function hide(back: boolean) {
    open = false;
    if (back) button.focus();
  }

  function keydown(event: KeyboardEvent) {
    if (!open) {
      if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
      event.preventDefault();
      void show(event.key === "ArrowDown" ? 0 : -1);
      return;
    }
    if (event.key === "Escape") {
      event.stopPropagation();
      hide(true);
      return;
    }
    const list = enabled();
    if (!list.length) return;
    const at = list.indexOf(document.activeElement as HTMLButtonElement);
    const to = { ArrowDown: (at + 1) % list.length, ArrowUp: (Math.max(at, 0) - 1 + list.length) % list.length, Home: 0, End: list.length - 1 }[event.key];
    if (to === undefined) return;
    event.preventDefault();
    list[to]!.focus();
  }

  const outside = (event: Event) => {
    if (open && !wrap.contains(event.target as Node)) hide(false);
  };
</script>

<svelte:window onmousedown={outside} onfocusin={outside} />

<!-- svelte-ignore a11y_no_static_element_interactions -->
<div class="wrap" bind:this={wrap} onkeydown={keydown}>
  <button type="button" class="more" aria-haspopup="menu" aria-expanded={open} aria-label={label} title={label} {disabled}
    bind:this={button} onclick={() => (open ? hide(true) : show())}>⋯</button>
  {#if open}
    <div class="menu" role="menu" aria-label={label}>
      {#each items as item, index (index)}
        {#if item === "separator"}
          <div class="separator" role="separator"></div>
        {:else}
          <button type="button" role="menuitem" class={["item", item.danger && "danger"]} disabled={item.disabled} title={item.title}
            onclick={() => { hide(true); item.run(); }}>
            <span>{item.label}</span>{#if item.meta}<span class="meta">{item.meta}</span>{/if}
          </button>
        {/if}
      {/each}
    </div>
  {/if}
</div>

<style>
  .wrap { position: relative; }
  button { font: inherit; cursor: pointer; }
  .more {
    min-height: 28px; padding: 0 8px; font-size: 18px; line-height: 1; font-weight: 400; color: var(--muted); background: transparent;
    border: 1px solid transparent; border-radius: 6px;
  }
  .more:hover, .more[aria-expanded="true"] { background: var(--step); color: var(--ink); }
  .more:focus-visible { outline: none; box-shadow: var(--ring); }
  .menu {
    position: absolute; right: 0; top: calc(100% + 4px); z-index: 20; width: 240px; display: flex; flex-direction: column;
    background: var(--surface); border-radius: 10px; padding: 6px; box-shadow: var(--sh-menu); font-size: 13.5px;
  }
  .item {
    display: inline-flex; align-items: center; justify-content: space-between; gap: 8px; background: none; border: 0; border-radius: 6px;
    padding: 8px 10px; min-height: 36px; font-size: 13.5px; font-weight: 400; color: var(--ink); text-align: left; line-height: 1.3;
  }
  .item .meta { font-size: 12px; color: var(--faint); }
  .item:hover:not(:disabled) { background: var(--surface-2); }
  .item:focus-visible { outline: none; background: var(--menu-focus); box-shadow: inset 0 0 0 2px rgba(31, 79, 168, .35); }
  .item.danger { color: var(--w-fail); }
  button:disabled { opacity: .45; cursor: not-allowed; }
  .separator { height: 1px; background: var(--line); margin: 4px 0; }
</style>
