<script lang="ts">
  import type { Snippet } from "svelte";
  import { prefersReducedMotion } from "svelte/motion";

  /** A group of options with its title. `reveal` scrolls to it and lights it up. */
  let { group, title, children }: { group: string; title: string; children: Snippet } = $props();
  const id = $props.id();
  let place: HTMLElement;
  let heading: HTMLElement;

  export function reveal(): void {
    const calm = prefersReducedMotion.current;
    // A second press starts the light again.
    for (const running of place.getAnimations()) running.cancel();
    place.scrollIntoView({ block: "start", behavior: calm ? "auto" : "smooth" });
    heading.focus({ preventScroll: true });
    // The light starts with the press and is still full when the smooth scroll arrives.
    const color = getComputedStyle(place).getPropertyValue("--light");
    place.animate([{ backgroundColor: color }, { backgroundColor: color, offset: calm ? 0.99 : 0.55, easing: "ease-out" }, {}], { duration: calm ? 1000 : 1600 });
  }
</script>

<section aria-labelledby={id} data-group={group} bind:this={place}>
  <h4 {id} tabindex="-1" bind:this={heading}>{title}</h4>
  {@render children()}
</section>

<style>
  section { --light: var(--serve-fill); background: var(--surface); border-radius: 12px; padding: 14px 20px 4px; margin-bottom: 12px; scroll-margin-top: 12px; }
  h4 { margin: 0; font-size: 14.5px; font-weight: 700; line-height: 1.35; border-radius: 4px; }
</style>
