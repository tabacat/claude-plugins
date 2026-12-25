<script lang="ts" module>
  export type { MenuItem } from "./MenuList.svelte";
</script>

<script lang="ts">
  import { tick } from "svelte";
  import { beside } from "./beside.ts";
  import MenuList, { type MenuItem } from "./MenuList.svelte";

  /** The "⋯" button with its menu. */
  let { items, label, disabled = false }: { items: MenuItem[]; label: string; disabled?: boolean } = $props();
  let open = $state(false);
  let wrap: HTMLElement;
  let button: HTMLButtonElement;
  let list = $state<MenuList>();

  async function show(at: 0 | -1 = 0) {
    open = true;
    await tick();
    list?.focus(at);
  }

  function hide(back: boolean) {
    open = false;
    if (back) button.focus();
  }

  function keydown(event: KeyboardEvent) {
    if (list) return list.keydown(event);
    if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
    event.preventDefault();
    void show(event.key === "ArrowDown" ? 0 : -1);
  }

  const outside = (event: Event) => {
    if (open && !wrap.contains(event.target as Node)) hide(false);
  };
</script>

<svelte:window onmousedown={outside} onfocusin={outside} />

<!-- svelte-ignore a11y_no_static_element_interactions -->
<div class="wrap" bind:this={wrap} onkeydown={keydown}>
  <button type="button" aria-haspopup="menu" aria-expanded={open} aria-label={label} title={label} {disabled}
    bind:this={button} onclick={() => (open ? hide(true) : show())}>⋯</button>
  {#if open}<div class="place" {@attach beside(() => button, () => hide(false), { end: true })}><MenuList {items} {label} onclose={hide} bind:this={list} /></div>{/if}
</div>

<style>
  .place { position: fixed; z-index: 90; width: 240px; overflow: hidden auto; border-radius: 10px; box-shadow: var(--sh-menu); scrollbar-width: thin; }
  button {
    font: inherit; cursor: pointer; min-height: 28px; padding: 0 8px; font-size: 18px; line-height: 1; font-weight: 400; color: var(--muted);
    background: transparent; border: 1px solid transparent; border-radius: 6px;
  }
  button:hover, button[aria-expanded="true"] { background: var(--step); color: var(--ink); }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  button:disabled { opacity: .45; cursor: not-allowed; }
</style>
