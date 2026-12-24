<script lang="ts">
  import { onMount, tick, untrack, type Component } from "svelte";
  import { scrims } from "../kit/scrims.svelte.ts";
  import Toast from "../kit/Toast.svelte";
  import { paintScrollbar, paintTitleBar, setBadge } from "../lib/desktop.ts";
  import { followExternalLinks } from "../lib/external-links.ts";
  import { Links } from "../lib/links.ts";
  import { setPanel, type Panel } from "../lib/panel.svelte.ts";
  import { waitingCount } from "../lib/tasks.ts";
  import { clampColumn, type ColumnKind, sortProjects, type TabName } from "../lib/ui.svelte.ts";
  import { AuditPage } from "../sections/audit/index.ts";
  import { BoardWindows, openAddProject } from "../sections/board/index.ts";
  import { ConsoleWindow, ConsoleWindows, openProjectChat, openSession } from "../sections/console/index.ts";
  import { EventsPage } from "../sections/events/index.ts";
  import { NodesPage } from "../sections/nodes/index.ts";
  import { getPreviews, Preview, PreviewWindow } from "../sections/preview/index.ts";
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
  const width = (kind: ColumnKind) => {
    const chosen = ui.widths[kind];
    return chosen === undefined ? undefined : `${clampColumn(chosen, ui.width, kind)}px`;
  };
  /** The page is a window of one console or one preview. */
  const detached = !!panel.terminal || panel.preview !== null;
  // Before the header and the columns read `ui.preview`: what they read first is what they follow.
  if (!server && !detached) getPreviews(panel);

  onMount(() => {
    const stops = [panel.start(), followExternalLinks(panel)];
    if (!detached)
      stops.push(new Links({
        ...panel,
        openSession: (project, task) => openSession(panel, project, task),
        openProjectChat: (project) => openProjectChat(panel, project),
        openAddProject: () => openAddProject(panel),
      }).start());
    return () => stops.forEach((stop) => stop());
  });

  /** What the dark layer of a window cannot cover gets the colours that it would have under it. */
  function paint(): void {
    const colors = scrims().map((layer) => getComputedStyle(layer).backgroundColor);
    paintTitleBar(panel.desktop, page!, colors);
    paintScrollbar(colors);
  }
  $effect(paint);
  onMount(() => {
    const dark = matchMedia("(prefers-color-scheme: dark)");
    dark.addEventListener("change", paint);
    return () => dark.removeEventListener("change", paint);
  });

  const waiting = $derived(store.state && waitingCount(store.state));
  $effect(() => {
    if (waiting !== null) setBadge(panel.desktop, waiting);
  });

  // As text: a new state with the same projects in the same order is no change.
  const projects = $derived(!detached && store.state?.service ? JSON.stringify(sortProjects(store.state.projects, "status").map(({ key, name }) => ({ key, name }))) : null);
  $effect(() => {
    if (projects) panel.desktop?.setProjects?.(JSON.parse(projects));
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
    if (!ui.drawer || ui.beside || !(target instanceof Element)) return;
    if (target.closest("[data-beside]") && !target.closest("[role=menu], [role=dialog], [aria-controls=steps]")) ui.drawer = false;
  }

  /** Windows and menus stop their own Escape; in the console it is a key of the session. */
  function onkeydown(event: KeyboardEvent): void {
    if (event.key !== "Escape" || event.defaultPrevented || !ui.drawer || ui.beside) return;
    if (!(event.target instanceof Element && event.target.closest("[data-console]"))) closeDrawer();
  }
</script>

<svelte:window {onclickcapture} {onkeydown} />

<div class={["page", offline && "offline", detached && "detached"]} bind:this={page}
  style:--head-h="{headerHeight}px" style:--steps-w={width("steps")} style:--con-w={width("con")} style:--pre-w={width("preview")}>
  {#if panel.terminal}
    <ConsoleWindow />
  {:else if detached}
    <PreviewWindow />
  {:else}
    <Header bind:height={headerHeight} bind:stepsButton ontoggle={() => (ui.drawer ? (ui.drawer = false) : openDrawer())} />
    <main class={{ beside: ui.beside, projects: ui.projectsShown, preview: ui.preview, rail: ui.rail, console: ui.columnKind === "con", wide: ui.console && ui.consoleWide }}>
      <LeftColumn />
      {#if !server}<div class="place" data-beside hidden={!ui.preview}><Preview /></div>{/if}
      <div class="board" data-beside hidden={ui.preview}>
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
  {#if !server && panel.preview === null}<ConsoleWindows />{/if}
</div>
<Toast />

<style>
  /* The window buttons of the desktop app take these two colours: see paintTitleBar. */
  .page { color: var(--ink); background: var(--surface); }
  .detached { height: 100vh; overflow: hidden; }
  /* `beside`: the right column stands in the grid; without it the column slides over the page. */
  main { display: grid; grid-template-columns: var(--grid); min-height: calc(100vh - var(--head-h)); background: var(--bg); }
  main { --right-w: var(--steps-w, 384px); --grid: 312px minmax(0, 1fr); }
  .console { --right-w: var(--con-w, 760px); }
  .preview { --right-w: var(--pre-w, 460px); }
  .rail { --right-w: 44px; }
  .beside { --grid: 312px minmax(0, 1fr) var(--right-w); }
  .beside:not(.projects) { --grid: minmax(0, 1fr) var(--right-w); }
  .beside.wide:not(.rail) { --grid: 312px minmax(0, 1fr); }
  .beside.wide:not(.rail) .board { display: none; }
  .board { min-width: 0; padding: 16px 24px 40px; }
  .place { position: sticky; top: var(--head-h); min-width: 0; height: calc(100vh - var(--head-h)); }
  .narrow { max-width: 1280px; }
  .offline .tab { opacity: .55; }
  @media (max-width: 860px) {
    main { --grid: minmax(0, 1fr); align-content: start; }
    .board { padding: 16px clamp(16px, 2.5vw, 48px) 40px; }
  }
</style>
