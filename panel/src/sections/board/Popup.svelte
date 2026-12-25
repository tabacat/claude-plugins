<script lang="ts">
  import { onMount, type Snippet } from "svelte";
  import { beside } from "../../kit/beside.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { boardOf } from "./state.svelte.ts";

  /**
   * A window under a row, or over it when there is no room: "All steps" or the round log. Its place comes from the nearest
   * positioned parent and the CSS variables --popup-left, --popup-right and --popup-width. A press outside closes it and
   * does its own work too.
   */
  interface Props {
    label: string;
    title: string;
    /** What gets the focus: a selector, else the close button. */
    focus?: string;
    height?: number;
    children: Snippet;
  }
  let { label, title, focus, height = 460, children }: Props = $props();
  const board = boardOf(getPanel());
  let box: HTMLElement;
  let spot: HTMLElement;
  let close: HTMLButtonElement;

  onMount(() => ((focus && box.querySelector<HTMLElement>(focus)) || close).focus({ preventScroll: true }));

  function outside(event: MouseEvent): void {
    const pressed = event.target as Node;
    if (!box.contains(pressed) && !board.popup?.opener.contains(pressed)) board.closePopup();
  }
</script>

<svelte:window onmousedown={outside} />

<div class="spot" bind:this={spot}></div>
<div class="popup" role="dialog" aria-label={label} bind:this={box} {@attach beside(() => spot, () => board.closePopup(), { fill: true, gap: 6, height })}>
  <div class="head">
    <b>{title}</b>
    <button type="button" aria-label={T("Закрыть", "Close")} bind:this={close} onclick={() => board.closePopup(true)}>✕</button>
  </div>
  {@render children()}
</div>

<style>
  /* The row, as wide as the window under it. */
  .spot { position: absolute; inset: 0 var(--popup-right, auto) 0 var(--popup-left, 0); width: var(--popup-width, auto); visibility: hidden; pointer-events: none; }
  .popup {
    position: fixed; z-index: 12; overflow-y: auto; padding: 6px; border-radius: 10px; background: var(--surface); box-shadow: var(--sh-pop);
  }
  .head { display: flex; align-items: center; gap: 8px; padding: 6px 8px 8px; }
  b { flex: 1; font-size: 12.5px; font-weight: 650; }
  button {
    display: inline-flex; align-items: center; justify-content: center; width: 24px; height: 24px; padding: 0; border: 0; border-radius: 6px;
    background: transparent; color: var(--muted); font: inherit; font-size: 13px; font-weight: 500; line-height: 1; cursor: pointer;
  }
  button:hover { background: var(--surface-2); }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
</style>
