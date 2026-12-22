<script lang="ts">
  import Icon from "../kit/Icon.svelte";
  import { T } from "../lib/lang.svelte.ts";
  import { getPanel } from "../lib/panel.svelte.ts";
  import { stepCounts } from "../sections/board/index.ts";
  import { ConsoleRail } from "../sections/console/index.ts";

  /** The right column collapsed to a strip. In a narrow window the column slides over the page instead. */
  const panel = getPanel();
  const { store, ui, server } = panel;
  const steps = $derived(stepCounts(panel));
  const label = $derived(T("Текущие шаги", "Current steps") + `: ${steps.total}` + (steps.waiting ? T(" · ждут вас", " · waiting for you") + `: ${steps.waiting}` : ""));

  function showSteps(): void {
    ui.setRail(false);
    ui.console = false;
  }
</script>

{#if ui.rail}
  <aside class={{ offline: store.trouble }} aria-label={T("Текущие шаги и консоли — свёрнуто", "Current steps and consoles — collapsed")}>
    <button type="button" onclick={() => ui.setRail(false)} aria-label={T("Развернуть колонку", "Expand the column")}
      title={T("Развернуть колонку шагов и консолей", "Expand the column of steps and consoles")}><Icon name="from-rail" /></button>
    <button type="button" onclick={showSteps} aria-label={label} title={label}>
      <Icon name="list" />{#if steps.waiting}<span>{steps.waiting}</span>{/if}
    </button>
    <i></i>
    {#if !server}<ConsoleRail />{/if}
  </aside>
{/if}

<style>
  aside {
    position: sticky; top: var(--head-h); height: calc(100vh - var(--head-h)); display: flex; flex-direction: column; align-items: center; gap: 4px;
    padding: 8px 0; overflow: hidden; background: var(--surface); border-left: 1px solid var(--rule);
  }
  .offline { opacity: .6; }
  button {
    position: relative; flex: none; width: 32px; height: 32px; padding: 0; border: 0; border-radius: 6px; background: transparent; color: var(--ink-2);
    display: flex; align-items: center; justify-content: center; cursor: pointer;
  }
  span {
    position: absolute; top: 1px; right: 0; min-width: 15px; height: 15px; padding: 0 4px; border-radius: 8px; background: var(--w-wait); color: var(--surface);
    font-size: 10px; font-weight: 600; line-height: 15px; text-align: center;
  }
  i { flex: none; width: 20px; height: 1px; margin: 2px 0; background: var(--rule); }
  @media (max-width: 1439px) { aside { display: none; } }
</style>
