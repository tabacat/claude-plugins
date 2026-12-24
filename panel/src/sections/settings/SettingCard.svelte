<script lang="ts">
  import type { Snippet } from "svelte";
  import { T } from "../../lib/lang.svelte.ts";

  /** One card of the settings page. `current`: the user chose it in the list on the left. */
  interface Props {
    id: string;
    title: string;
    fresh?: boolean | undefined;
    current: boolean;
    children: Snippet;
  }
  let { id, title, fresh = false, current, children }: Props = $props();
</script>

<section {id} class={{ current }} aria-labelledby="{id}-title">
  <div class="head"><h2 id="{id}-title">{title}</h2>{#if fresh}<span class="new">{T("новое", "new")}</span>{/if}</div>
  {@render children()}
</section>

<style>
  section { background: var(--surface); border-radius: 12px; padding: 18px 22px 20px; display: flex; flex-direction: column; gap: 12px; scroll-margin-top: calc(var(--head-h, 64px) + 32px); }
  .current { box-shadow: inset 0 0 0 1px var(--line-strong); }
  .head { display: flex; align-items: baseline; gap: 8px; }
  h2 { margin: 0; font-size: 15px; font-weight: 650; }
  .new { font-size: 12px; color: var(--run); }
</style>
