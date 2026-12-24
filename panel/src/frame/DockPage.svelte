<script lang="ts">
  import { onMount, untrack } from "svelte";
  import Dock, { type DockPanel } from "../kit/Dock.svelte";
  import { type DockNode, only, show, stackOf } from "../kit/dock.ts";
  import { T } from "../lib/lang.svelte.ts";
  import { setPanel, type Panel } from "../lib/panel.svelte.ts";
  import { BoardWindows, CurrentSteps, stepCounts } from "../sections/board/index.ts";
  import { ConsoleBody, ConsoleRail, ConsoleTabs, ConsoleWindows } from "../sections/console/index.ts";
  import Banner from "./Banner.svelte";
  import Header from "./Header.svelte";
  import ProjectsPanel from "./ProjectsPanel.svelte";
  import TasksPage from "./TasksPage.svelte";

  /** Draft: the page of the frame with its three columns as panels of the dock. Only for the stories; Frame takes this over. */
  let props: { panel: Panel; start: DockNode; wide: boolean } = $props();
  const panel = untrack(() => props.panel);
  setPanel(panel);
  const { store, ui, server } = panel;

  const start = untrack(() => only(props.start, (id) => id !== "tabs" || !server));
  let layout = $state.raw<DockNode>(start);
  let headerHeight = $state(64);
  let stepsButton = $state<HTMLButtonElement>();
  const counts = $derived(stepCounts(panel));

  const panels = $derived<Record<string, DockPanel>>({
    projects: { title: T("Проекты", "Projects"), count: store.state?.projects.length, width: 312, body: projects },
    steps: { title: T("Текущие шаги", "Current steps"), count: counts.total, waiting: counts.waiting, width: 384, body: steps },
    ...(!server && { tabs: { title: T("Вкладки", "Tabs"), count: ui.consoles, width: 560, body: tabs, strip: rail } }),
  });

  // The section of the consoles knows `ui.console`: is the panel "Tabs" on screen, and "show it".
  const stack = $derived(stackOf(layout, "tabs"));
  const shown = $derived(ui.consoleWide || (!!stack && stack.active === "tabs" && !stack.collapsed));
  $effect(() => {
    const on = shown;
    untrack(() => (ui.console = on));
  });
  $effect(() => {
    if (ui.console && !untrack(() => shown)) layout = show(untrack(() => layout), "tabs");
  });

  onMount(() => {
    const stop = panel.start();
    if (props.wide) setTimeout(() => (ui.consoleWide = true), 300);
    return stop;
  });
</script>

{#snippet projects()}<ProjectsPanel />{/snippet}
{#snippet steps()}<div class={{ offline: store.trouble }}><CurrentSteps /></div>{/snippet}
{#snippet tabs()}
  <div class="consoles" data-console>
    <div class="strip"><ConsoleTabs /></div>
    <ConsoleBody />
  </div>
{/snippet}
{#snippet rail()}<ConsoleRail />{/snippet}
{#snippet centre()}
  <div class="board">
    {#if store.trouble}<Banner trouble={store.trouble} />{/if}
    <div class={{ offline: store.trouble }}><TasksPage /></div>
  </div>
{/snippet}

<div class="page">
  <Header bind:height={headerHeight} bind:stepsButton ontoggle={() => undefined} />
  <main>
    <Dock bind:layout expanded={ui.consoleWide ? "tabs" : undefined} {panels} {centre} onreset={() => (layout = start)} />
  </main>
</div>
<BoardWindows />
{#if !server}<ConsoleWindows />{/if}

<style>
  .page { display: flex; flex-direction: column; height: 100vh; color: var(--ink); background: var(--bg); }
  /* The centre scrolls by itself: nothing in it stands under the header of the page. */
  main { --head-h: 0px; flex: 1; min-height: 0; }
  .board { padding: 16px 24px 40px; }
  .offline { opacity: .6; }
  .consoles { flex: 1; min-height: 0; display: flex; flex-direction: column; }
  .strip { flex: none; padding-top: 6px; background: var(--tabs-bg); border-bottom: 1px solid var(--rule); }
</style>
