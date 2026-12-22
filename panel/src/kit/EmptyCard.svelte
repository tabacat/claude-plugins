<script lang="ts">
  import type { Snippet } from "svelte";
  import Icon, { type IconName } from "./Icon.svelte";

  /** A place with nothing in it yet: what it is for and what to do. */
  let { icon, title, children }: { icon: IconName; title: string; children?: Snippet } = $props();
</script>

<section>
  <i><Icon name={icon} size={40} /></i>
  <h2>{title}</h2>
  {@render children?.()}
</section>

<style>
  section {
    background: var(--surface); border-radius: 12px; padding: 56px 48px; display: flex; flex-direction: column; align-items: center; gap: 10px;
    text-align: center; margin-bottom: 18px;
  }
  i { color: var(--ctl-hover); }
  h2 { font-size: 18px; font-weight: 700; margin: 0; }
  section :global(p) { margin: 0; max-width: 480px; font-size: 13.5px; line-height: 1.5; color: var(--muted); }
  section :global(code) { font-size: 12.5px; background: var(--line); color: var(--ink); padding: 1px 5px; border-radius: 4px; }
</style>
