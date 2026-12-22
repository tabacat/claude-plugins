<script lang="ts">
  import { onMount, tick, untrack, type Component } from "svelte";
  import { innerWidth } from "svelte/reactivity/window";
  import Toast from "../kit/Toast.svelte";
  import { paintTitleBar, setBadge } from "../lib/desktop.ts";
  import { followExternalLinks } from "../lib/external-links.ts";
  import { Links } from "../lib/links.ts";
  import { setPanel, type Panel } from "../lib/panel.svelte.ts";
  import { waitingCount } from "../lib/tasks.ts";
  import { clampColumn, WIDE, type ColumnKind, type TabName } from "../lib/ui.svelte.ts";
  import { AuditPage } from "../sections/audit/index.ts";
  import { BoardWindows } from "../sections/board/index.ts";
  import { ConsoleWindow, ConsoleWindows, openSession } from "../sections/console/index.ts";
  import { EventsPage } from "../sections/events/index.ts";
  import { NodesPage } from "../sections/nodes/index.ts";
  import { ProjectSettingsWindow } from "../sections/project-settings/index.ts";
  import { SettingsPage, SettingsWindows } from "../sections/settings/index.ts";
  import { StatsPage } from "../sections/stats/index.ts";
  import { UsagePage } from "../sections/usage/index.ts";
  import Banner from "./Banner.svelte";
  import Header from "./Header.svelte";
  import LeftColumn from "./LeftColumn.svelte";
  import Rail from "./Rail.svelte";
  import RightColumn from "./RightColumn.svelte";
  import TasksPage from "./TasksPage.svelte";

  /** The whole page: the header, three columns and the place of each section. */
  let props: { panel: Panel } = $props();
  const panel = untrack(() => props.panel);
  setPanel(panel);
  const { store, ui, server } = panel;

  const PAGES: Record<TabName, Component> = {
    tasks: TasksPage, usage: UsagePage, stats: StatsPage, events: EventsPage, nodes: NodesPage, audit: AuditPage, settings: SettingsPage,
  };

  let headerHeight = $state(64);
  let page = $state<HTMLElement>();
  let stepsButton = $state<HTMLButtonElement>();
  let stepsTab = $state<HTMLButtonElement>();
  // A page starts when its tab opens for the first time and then stays: what the user typed there must not go.
  let opened = $state<TabName[]>([]);
  $effect.pre(() => {
    const { tab } = ui;
    if (!untrack(() => opened.includes(tab))) opened.push(tab);
  });
  const pages = $derived(ui.tabs.filter((tab) => opened.includes(tab)).map((tab) => ({ tab, Page: PAGES[tab] })));

  const offline = $derived(store.trouble !== null);
  const windowWidth = $derived(innerWidth.current ?? WIDE);
  const width = (kind: ColumnKind) => {
    const chosen = ui.widths[kind];
    return chosen === undefined ? undefined : `${clampColumn(chosen, windowWidth)}px`;
  };

  onMount(() => {
    const stops = [panel.start(), followExternalLinks(panel)];
    if (!panel.terminal) stops.push(new Links({ ...panel, openSession: (project, task) => openSession(panel, project, task) }).start());
    return () => stops.forEach((stop) => stop());
  });

  onMount(() => {
    const paint = () => paintTitleBar(panel.desktop, page!);
    const dark = matchMedia("(prefers-color-scheme: dark)");
    paint();
    dark.addEventListener("change", paint);
    return () => dark.removeEventListener("change", paint);
  });

  const waiting = $derived(store.state && waitingCount(store.state));
  $effect(() => {
    if (waiting !== null) setBadge(panel.desktop, waiting);
  });

  async function openDrawer(): Promise<void> {
    ui.drawer = true;
    await tick();
    stepsTab?.focus();
  }

  function closeDrawer(): void {
    ui.drawer = false;
    stepsButton?.focus();
  }

  /** A click on the page beside the drawer closes it. Before the click does its own work: that can open the drawer again. */
  function onclickcapture({ target }: MouseEvent): void {
    if (!ui.drawer || windowWidth >= WIDE || !(target instanceof Element)) return;
    if (target.closest("[data-beside]") && !target.closest("[role=menu], [role=dialog], [aria-controls=steps]")) ui.drawer = false;
  }

  /** Windows and menus stop their own Escape; in the console it is a key of the session. */
  function onkeydown(event: KeyboardEvent): void {
    if (event.key !== "Escape" || event.defaultPrevented || !ui.drawer || windowWidth >= WIDE) return;
    if (!(event.target instanceof Element && event.target.closest("[data-console]"))) closeDrawer();
  }
</script>

<svelte:window {onclickcapture} {onkeydown} />

<div class={["page", offline && "offline", panel.terminal && "terminal"]} bind:this={page}
  style:--head-h="{headerHeight}px" style:--steps-w={width("steps")} style:--con-w={width("con")}>
  {#if panel.terminal}
    <ConsoleWindow />
  {:else}
    <Header bind:height={headerHeight} bind:stepsButton ontoggle={() => (ui.drawer ? (ui.drawer = false) : openDrawer())} />
    <main class={{ rail: ui.rail, console: ui.columnKind === "con", wide: ui.console && ui.consoleWide }}>
      <LeftColumn />
      <div class="board" data-beside>
        {#if store.trouble}<Banner trouble={store.trouble} />{/if}
        {#each pages as { tab, Page } (tab)}
          <div role="tabpanel" id="panel-{tab}" aria-labelledby="tab-{tab}" class={["tab", (tab === "nodes" || tab === "audit") && "narrow"]} hidden={ui.tab !== tab}>
            <Page />
          </div>
        {/each}
      </div>
      <RightColumn bind:stepsTab onclose={closeDrawer} />
      <Rail />
    </main>
    <BoardWindows />
    <ProjectSettingsWindow />
    <SettingsWindows />
  {/if}
  {#if !server}<ConsoleWindows />{/if}
</div>
<Toast />

<style>
  /* The window buttons of the desktop app take these two colours: see paintTitleBar. */
  .page { color: var(--ink); background: var(--surface); }
  .terminal { height: 100vh; overflow: hidden; }
  main {
    --right-w: var(--steps-w, 384px);
    display: grid; grid-template-columns: 312px minmax(0, 1fr) var(--right-w); min-height: calc(100vh - var(--head-h)); background: var(--bg);
  }
  /* Only the width: a rule for the whole grid would win over the ones for a narrow window below. */
  .console { --right-w: var(--con-w, 760px); }
  .board { min-width: 0; padding: 16px 24px 40px; }
  .narrow { max-width: 1280px; }
  .offline .tab { opacity: .55; }
  @media (min-width: 1440px) {
    .wide:not(.rail) { grid-template-columns: 312px minmax(0, 1fr); }
    .wide:not(.rail) .board { display: none; }
    .rail { grid-template-columns: 312px minmax(0, 1fr) 44px; }
  }
  /* The right column slides over the page. */
  @media (max-width: 1439px) {
    main { grid-template-columns: 312px minmax(0, 1fr); }
  }
  @media (max-width: 860px) {
    main { grid-template-columns: minmax(0, 1fr); align-content: start; }
    .board { padding: 16px clamp(16px, 2.5vw, 48px) 40px; }
  }
</style>
