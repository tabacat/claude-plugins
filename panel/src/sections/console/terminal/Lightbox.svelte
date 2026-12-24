<script lang="ts">
  import { onMount } from "svelte";
  import { addScrim } from "../../../kit/scrims.svelte.ts";
  import { T } from "../../../lib/lang.svelte.ts";

  /** One picture over the page, never larger than it is. The focus goes back to where it was: to the terminal. */
  let { src, name, onclose }: { src: string; name: string; onclose: () => void } = $props();
  let cross: HTMLElement;

  onMount(() => {
    const before = document.activeElement as HTMLElement | null;
    cross.focus();
    return () => before?.focus?.();
  });

  function keydown(event: KeyboardEvent) {
    if (event.key === "Tab") event.preventDefault(); // the cross is the only control
    if (event.key !== "Escape") return;
    event.preventDefault();
    event.stopPropagation();
    onclose();
  }
</script>

<svelte:document onkeydowncapture={keydown} />

<!-- svelte-ignore a11y_no_static_element_interactions -->
<div class="backdrop" role="dialog" aria-modal="true" aria-label={name} tabindex="-1" onmousedown={(event) => event.target === event.currentTarget && onclose()} {@attach addScrim}>
  <img {src} alt={name} />
  <button type="button" aria-label={T("Закрыть", "Close")} onclick={onclose} bind:this={cross}>×</button>
</div>

<style>
  .backdrop { position: fixed; inset: 0; z-index: 80; display: flex; align-items: center; justify-content: center; padding: 3vh 2vw; background: var(--scrim); }
  img { max-width: 100%; max-height: 100%; object-fit: contain; border-radius: 12px; box-shadow: var(--sh-dialog); background: var(--surface); }
  button {
    position: absolute; top: 12px; right: 16px; width: 36px; height: 36px; padding: 0; border: 0; border-radius: 50%; font: inherit; font-size: 24px; line-height: 1;
    cursor: pointer; color: var(--ink); background: var(--surface); box-shadow: var(--sh-dialog);
  }
</style>
