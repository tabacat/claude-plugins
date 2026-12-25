<script lang="ts">
  import { onDestroy, type Snippet } from "svelte";
  import { prefersReducedMotion } from "svelte/motion";

  /** A group of options with its title. `reveal` scrolls to it and lights it up for a second. */
  let { title, children }: { title: string; children: Snippet } = $props();
  const id = $props.id();
  let place: HTMLElement;
  let heading: HTMLElement;
  let waiting = 0;
  onDestroy(() => cancelAnimationFrame(waiting));

  function light(calm: boolean): void {
    const color = getComputedStyle(place).getPropertyValue("--light");
    place.animate([{ backgroundColor: color }, { backgroundColor: color, offset: calm ? 0.99 : 0.4 }, {}], { duration: 1000, easing: "ease-out" });
  }

  export function reveal(): void {
    const calm = prefersReducedMotion.current;
    // A second press starts the light again.
    cancelAnimationFrame(waiting);
    for (const running of place.getAnimations()) running.cancel();
    place.scrollIntoView({ block: "start", behavior: calm ? "auto" : "smooth" });
    heading.focus({ preventScroll: true });
    if (calm) return light(calm);
    // The light starts when the smooth scroll has arrived: the group stays in its place for a few frames.
    let last = Number.NaN;
    let still = 0;
    const arrive = () => {
      const { top } = place.getBoundingClientRect();
      still = top === last ? still + 1 : 0;
      last = top;
      if (still < 5) waiting = requestAnimationFrame(arrive);
      else light(calm);
    };
    waiting = requestAnimationFrame(arrive);
  }
</script>

<section aria-labelledby={id} bind:this={place}>
  <h4 {id} tabindex="-1" bind:this={heading}>{title}</h4>
  {@render children()}
</section>

<style>
  section { --light: var(--serve-fill); background: var(--surface); border-radius: 12px; padding: 14px 20px 4px; margin-bottom: 12px; scroll-margin-top: 12px; }
  h4 { margin: 0; font-size: 14.5px; font-weight: 700; line-height: 1.35; border-radius: 4px; }
</style>
