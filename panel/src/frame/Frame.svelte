<script lang="ts">
  import { onMount, tick, untrack, type Component } from "svelte";
  import Dock, { type DockPanel } from "../kit/Dock.svelte";
  import type { DockNode } from "../kit/dock.ts";
  import { scrims } from "../kit/scrims.svelte.ts";
  import Toast from "../kit/Toast.svelte";
  import { paintTitleBar, setBadge } from "../lib/desktop.ts";
  import { followExternalLinks } from "../lib/external-links.ts";
  import { T } from "../lib/lang.svelte.ts";
  import { Links } from "../lib/links.ts";
  import { setPanel, type Panel } from "../lib/panel.svelte.ts";
  import { waitingCount } from "../lib/tasks.ts";
  import { type PanelId, sortProjects, type TabName } from "../lib/ui.svelte.ts";
  import { AuditPage } from "../sections/audit/index.ts";
  import { BoardWindows, CurrentSteps, openAddProject, stepCounts } from "../sections/board/index.ts";
  import { ConsoleBody, ConsoleRail, ConsoleTabs, ConsoleWindow, ConsoleWindows, getConsoles, openProjectChat, openSession } from "../sections/console/index.ts";
  import { EventsPage } from "../sections/events/index.ts";
  import { NodesPage } from "../sections/nodes/index.ts";
  import { getPreviews, Preview, PreviewWindow } from "../sections/preview/index.ts";
  import { ProjectSettingsWindow } from "../sections/project-settings/index.ts";
  import { SettingsPage, SettingsWindows } from "../sections/settings/index.ts";
  import { StatsPage } from "../sections/stats/index.ts";
  import { UsagePage } from "../sections/usage/index.ts";
  import Banner from "./Banner.svelte";
  import Header from "./Header.svelte";
  import ProjectsPanel from "./ProjectsPanel.svelte";
  import TasksPage from "./TasksPage.svelte";

  /** The whole page: the header, the pages in the centre of the dock, the panels around them. */
  let props: { panel: Panel } = $props();
  const panel = untrack(() => props.panel);
  setPanel(panel);
  const { store, ui, server } = panel;

  const PAGES: Record<TabName, Component> = {
    tasks: TasksPage, usage: UsagePage, stats: StatsPage, events: EventsPage, nodes: NodesPage, audit: AuditPage, settings: SettingsPage,
  };

  /** From this width the projects stand beside the page of a narrow window, not above it. */
  const PROJECTS_BESIDE = 861;

  let page = $state<HTMLElement>();
  let stepsButton = $state<HTMLButtonElement>();
  // A page starts when its tab opens for the first time and then stays: what the user typed there must not go.
  let opened = $state<TabName[]>([]);
  $effect.pre(() => {
    const { tab } = ui;
    if (!untrack(() => opened.includes(tab))) opened.push(tab);
  });
  const pages = $derived(ui.tabs.filter((tab) => opened.includes(tab)).map((tab) => ({ tab, Page: PAGES[tab] })));

  const offline = $derived(store.trouble !== null);
  /** The page is a window of one console or one preview. */
  const detached = !!panel.terminal || panel.preview !== null;
  // Before the header and the dock read `ui.preview`: what they read first is what they follow.
  if (!server && !detached) getPreviews(panel);

  const counts = $derived(stepCounts(panel));
  const panels = $derived<Partial<Record<PanelId, DockPanel>>>({
    projects: { title: T("Проекты", "Projects"), count: store.state?.projects.length, width: 312, body: projectsBody },
    steps: { title: T("Текущие шаги", "Current steps"), count: counts.total, waiting: counts.waiting, width: 384, body: stepsBody },
    ...(!server && {
      tabs: { title: T("Вкладки", "Tabs"), count: ui.consoles, width: 560, body: tabsBody, strip: tabsStrip, focus: () => getConsoles(panel).active?.focus() },
    }),
  });

  /** In a narrow window only the projects stand around the page. */
  const narrow = $derived<DockNode>(ui.projectsShown
    ? { kind: "split", dir: ui.width < PROJECTS_BESIDE ? "column" : "row", items: [{ kind: "stack", panels: ["projects"], active: "projects" }, { kind: "centre" }] }
    : { kind: "centre" });
  function setLayout(layout: DockNode): void {
    if (ui.docked) ui.layout = layout;
  }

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
    paintTitleBar(panel.desktop, page!, scrims().map((layer) => getComputedStyle(layer).backgroundColor));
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
    page?.querySelector<HTMLElement>("[data-drawer] [role=tab][aria-selected=true]")?.focus();
  }

  function closeDrawer(): void {
    ui.drawer = false;
    stepsButton?.focus();
  }

  /** A click on the page beside the drawer closes it. Before the click does its own work: that can open the drawer again. */
  function onclickcapture({ target }: MouseEvent): void {
    if (!ui.drawer || ui.beside || !(target instanceof Element)) return;
    if (target.closest("header, main") && !target.closest("[data-drawer], [role=menu], [role=dialog], [aria-controls=dock-steps]")) ui.drawer = false;
  }

  /** Windows and menus stop their own Escape; in the console it is a key of the session. */
  function onkeydown(event: KeyboardEvent): void {
    if (event.key !== "Escape" || event.defaultPrevented || !ui.drawer || ui.beside) return;
    if (!(event.target instanceof Element && event.target.closest("[data-console]"))) closeDrawer();
  }
</script>

<svelte:window {onclickcapture} {onkeydown} />

{#snippet projectsBody()}<div class="sized"><ProjectsPanel /></div>{/snippet}
{#snippet stepsBody()}<div class="sized"><div class={{ offline }}><CurrentSteps /></div></div>{/snippet}
{#snippet tabsBody()}
  <div class="strip"><ConsoleTabs /></div>
  <div class="console" data-console><ConsoleBody /></div>
{/snippet}
{#snippet tabsStrip()}<ConsoleRail />{/snippet}
{#snippet centre()}
  {#if !server}<div class="place" hidden={!ui.preview}><Preview /></div>{/if}
  <div class="board" hidden={ui.preview}>
    {#if store.trouble}<Banner trouble={store.trouble} />{/if}
    {#each pages as { tab, Page } (tab)}
      <div role="tabpanel" id="panel-{tab}" aria-labelledby="tab-{tab}" class={{ offline, narrow: tab === "nodes" || tab === "audit" }} hidden={ui.tab !== tab}>
        <Page />
      </div>
    {/each}
  </div>
{/snippet}

<div class="page" bind:this={page}>
  {#if panel.terminal}
    <ConsoleWindow />
  {:else if detached}
    <PreviewWindow />
  {:else}
    <Header bind:stepsButton ontoggle={() => (ui.drawer ? (ui.drawer = false) : openDrawer())} />
    <main>
      <Dock bind:layout={() => (ui.docked ? ui.layout : narrow), setLayout} {panels} {centre} initial={ui.defaultLayout} expanded={ui.docked && ui.consoleWide ? "tabs" : undefined}
        bind:side={() => (ui.docked ? undefined : ui.column), (side) => side && (ui.column = side)} over={!ui.beside} open={ui.drawer} onclose={closeDrawer} bind:busy={ui.resizing} />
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
  .page { display: flex; flex-direction: column; height: 100vh; overflow: clip; color: var(--ink); background: var(--surface); }
  /* The centre of the dock scrolls by itself: nothing in it stands under the header of the page. */
  main { --head-h: 0px; flex: 1; min-height: 0; background: var(--bg); }
  .board { min-width: 0; padding: 16px 24px 40px; }
  .place { height: 100%; }
  /* These two follow the size of their panel (`@container dock`). Not the tabs: their menu is fixed, see Dock.svelte. */
  .sized { flex: 1; min-height: 0; display: flex; flex-direction: column; overflow: auto; container: dock / size; }
  .strip { flex: none; padding-top: 6px; background: var(--tabs-bg); border-bottom: 1px solid var(--rule); }
  .console { flex: 1; min-height: 0; display: flex; flex-direction: column; }
  .narrow { max-width: 1280px; }
  .offline { opacity: .6; }
  @media (max-width: 860px) { .board { padding: 16px clamp(16px, 2.5vw, 48px) 40px; } }
</style>
