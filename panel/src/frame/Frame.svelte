<script lang="ts">
  import { onMount, tick, untrack, type Component } from "svelte";
  import { addLayer } from "../kit/back.ts";
  import Dock, { type DockPanel } from "../kit/Dock.svelte";
  import { HEAD, HEAD_PHONE, type DockNode } from "../kit/dock.ts";
  import { scrims } from "../kit/scrims.svelte.ts";
  import Sheet from "../kit/Sheet.svelte";
  import Toast from "../kit/Toast.svelte";
  import { paintTitleBar, setBadge } from "../lib/desktop.ts";
  import { followExternalLinks } from "../lib/external-links.ts";
  import { T } from "../lib/lang.svelte.ts";
  import { Links } from "../lib/links.ts";
  import { setPanel, type Panel } from "../lib/panel.svelte.ts";
  import { findProject, projectName, waitingCount } from "../lib/tasks.ts";
  import { markPhone } from "../lib/phone.svelte.ts";
  import {
    type FixedTab, isPluginTab, type PagePanelId, pageOfPanel, pagePanelId, type PanelId, pluginOf, type PluginTabName, sortProjects, type TabName,
  } from "../lib/ui.svelte.ts";
  import { AuditPage } from "../sections/audit/index.ts";
  import { BoardWindows, CurrentSteps, goToTask, openAddProject, stepCounts } from "../sections/board/index.ts";
  import {
    ChatScreen, ConsoleEmpty, ConsolePanel, ConsoleRail, ConsoleTabs, ConsoleWindow, ConsoleWindows, Dot, getConsoles, openProjectChat, openSession, placeName, sessionPanel, tabDot, tabInfo,
  } from "../sections/console/index.ts";
  import { EventsPage } from "../sections/events/index.ts";
  import { NodesPage } from "../sections/nodes/index.ts";
  import { PluginTab } from "../sections/plugins/index.ts";
  import { getPreviews, Preview,PreviewWindow } from "../sections/preview/index.ts";
  import { ProjectSettingsWindow } from "../sections/project-settings/index.ts";
  import { SettingsPage, SettingsWindows, startPush } from "../sections/settings/index.ts";
  import { StatsPage } from "../sections/stats/index.ts";
  import { UsagePage } from "../sections/usage/index.ts";
  import Banner from "./Banner.svelte";
  import { Head, tabName } from "./head.svelte.ts";
  import Header from "./Header.svelte";
  import PhoneHead from "./PhoneHead.svelte";
  import PhoneMore from "./PhoneMore.svelte";
  import PhoneNav, { type PhonePlace } from "./PhoneNav.svelte";
  import ProjectsPanel from "./ProjectsPanel.svelte";
  import TasksPage from "./TasksPage.svelte";

  /**
   * The whole page: the header, the pages in the centre of the dock, the panels around them. A phone has only a short header and a bar around
   * its page; the projects open in a sheet.
   */
  let props: { panel: Panel } = $props();
  const panel = untrack(() => props.panel);
  setPanel(panel);
  markPhone();
  const { store, ui, server } = panel;
  const head = new Head(panel);

  const PAGES: Record<FixedTab, Component> = {
    tasks: TasksPage, usage: UsagePage, stats: StatsPage, events: EventsPage, nodes: NodesPage, audit: AuditPage, settings: SettingsPage,
  };

  /** From this width the projects stand beside the page of a narrow window, not above it. */
  const PROJECTS_BESIDE = 861;

  let page = $state<HTMLElement>();
  let stepsButton = $state<HTMLButtonElement>();
  // A page starts when its tab opens for the first time and then stays: what the user typed there must not go.
  let opened = $state<TabName[]>([]);
  $effect.pre(() => {
    const { tab, tabs } = ui;
    untrack(() => {
      if (!opened.includes(tab)) opened.push(tab);
      // The tab of a plugin can go.
      if (!opened.every((one) => one === tab || tabs.includes(one))) opened = opened.filter((one) => one === tab || tabs.includes(one));
    });
  });
  const pages = $derived(ui.tabs.filter((tab) => !isPluginTab(tab)).filter((tab) => opened.includes(tab)).map((tab) => ({ tab, Page: PAGES[tab] })));
  /** In the order of their opening: a frame that moves in the page loads again. */
  const plugins = $derived(opened.filter(isPluginTab));

  const offline = $derived(store.trouble !== null);
  /** The page is a window of one console or one preview. */
  const detached = !!panel.terminal || panel.preview !== null;
  // Before the header and the dock read `ui.preview`: what they read first is what they follow.
  if (!server && !detached) getPreviews(panel);
  const consoles = detached ? null : getConsoles(panel);

  let dock = $state<Dock>();
  /** The height of the strip with the tabs. */
  let bar = $state(0);
  const SESSION = { width: 560, within: "tabs", flex: true } as const;
  /** The sessions are panels too, inside "Tabs" until the layout has a place for them. */
  const sessions = $derived.by((): Record<string, DockPanel> => {
    if (!consoles) return {};
    // The order of their creation, not that of the strip: a terminal that moves in the page loses its picture. After a load a place can be here
    // before its tab; it stands last, so the tab that comes moves nothing.
    const tabs = consoles.tabs.toSorted((a, b) => a.number - b.number).map((tab): [string, DockPanel] =>
      [consoles.panelId(tab), { ...SESSION, ...sessionPanel(panel, tab), mark: sessionMark, body: sessionBody }]);
    const waiting = ui.places.filter((id) => !consoles.byPanel(id)).map((id): [string, DockPanel] => [id, { ...SESSION, title: placeName(id), body: sessionBody }]);
    return Object.fromEntries([...tabs, ...waiting]);
  });
  const counts = $derived(stepCounts(panel));
  const pagePanels = $derived.by((): Record<string, DockPanel> =>
    Object.fromEntries(ui.openPages.filter((tab) => ui.tabs.includes(tab)).map((tab): [string, DockPanel] => {
      const label = tabName(tab, store.state);
      return [pagePanelId(tab), {
        title: label, width: 560, flex: true,
        body: isPluginTab(tab) ? pluginPanelBody : pagePanelBody,
        close: { label: T(`Закрыть «${label}»`, `Close “${label}”`), run: () => ui.closePage(tab) },
      }];
    })));
  const panels = $derived<Record<string, DockPanel>>({
    projects: { title: T("Проекты", "Projects"), count: store.state?.projects.length, width: 312, body: projectsBody },
    board: { title: T("Задачи", "Tasks"), width: 384, flex: true, body: boardBody },
    steps: { title: T("Текущие шаги", "Current steps"), count: counts.total, waiting: counts.waiting, width: 384, body: stepsBody },
    ...(consoles && {
      tabs: {
        title: T("Сессии", "Sessions"), count: consoles.inside.length, width: 560, flex: true, headless: true, body: tabsBody, strip: tabsStrip, focus: () => consoles.top?.focus(),
        inner: { top: consoles.top ? consoles.panelId(consoles.top) : undefined, bar },
      },
    }),
    ...pagePanels,
    ...sessions,
  } satisfies Partial<Record<PanelId, DockPanel>>);
  /** On a phone: the chat that takes the whole page, in place of the drawer with the tabs. */
  const phone = $derived(ui.phone && ui.chatPage && ui.drawer && ui.console && (consoles?.top?.kind === "chat" || consoles?.top?.kind === "none") ? consoles.top : null);
  function leavePhone(): void {
    ui.chatPage = false;
    closeDrawer();
  }
  /** What the drawer showed when the chat came over it; nothing when the chat was opened from a page. */
  let underChat: PanelId | null = null;
  $effect.pre(() => {
    if (!ui.chatPage) underChat = ui.drawer ? (ui.column.active as PanelId) : null;
  });
  /** "Back" of the phone goes one step: to the drawer, if the user came from it. */
  function backFromChat(): void {
    if (!underChat) return leavePhone();
    ui.showPanel(underChat);
    ui.chatPage = false;
  }

  /** What a phone shows over the page. */
  let sheet = $state<"more" | "projects" | null>(null);
  $effect.pre(() => {
    // Another page can come from a link in the sheet or from a notification.
    void [ui.phone, ui.tab];
    sheet = null;
  });
  const selection = $derived.by(() => {
    if (ui.tab !== "tasks") return undefined;
    const project = findProject(store.state, ui.project);
    return project ? projectName(project) : (store.state?.project_groups?.find(({ id }) => id === ui.group)?.name ?? T("Все проекты", "All projects"));
  });
  const place = $derived<PhonePlace>(ui.drawer ? "steps" : ui.tab === "tasks" || ui.tab === "events" ? ui.tab : "more");
  function showPage(tab: TabName): void {
    ui.showTab(tab);
    ui.drawer = false;
    sheet = null;
  }
  function go(to: PhonePlace): void {
    if (to === "more") sheet = "more";
    else if (to === "steps") toggleDrawer();
    else showPage(to);
  }
  $effect(() => (ui.phone && ui.drawer && !phone ? addLayer(closeDrawer) : undefined));

  /** The page follows the session whose title the user has pressed. */
  function select(id: string): void {
    const tab = consoles?.byPanel(id);
    if (tab) consoles!.select(tab);
    else if (id === "tabs" && consoles?.top) consoles.activate(consoles.top);
  }

  /** In a narrow window only the projects stand around the page, on a phone nothing. */
  const narrow = $derived<DockNode>(ui.projectsShown && !ui.phone
    ? { kind: "split", dir: ui.width < PROJECTS_BESIDE ? "column" : "row", items: [{ kind: "stack", panels: ["projects"], active: "projects" }, { kind: "centre" }] }
    : { kind: "centre" });
  /** When a live preview is open in a wide window, insert `{ kind: "centre" }` beside Sessions so the preview stands next to the user's chats. */
  const previewLayout = $derived.by((): DockNode => {
    const placeCentre = (node: DockNode): DockNode => {
      if (node.kind === "stack") return node.panels.includes("tabs") ? { kind: "split", dir: "row", items: [{ kind: "centre" }, node] } : node;
      if (node.kind === "split") return { ...node, items: node.items.map(placeCentre) };
      return node;
    };
    const next = placeCentre(ui.layout);
    return JSON.stringify(next).includes('"centre"') ? next : { kind: "split", dir: "row", items: [{ kind: "centre" }, ui.layout] };
  });
  const dockLayout = $derived<DockNode>(!ui.docked ? narrow : ui.preview ? previewLayout : ui.layout);
  function setLayout(layout: DockNode): void {
    if (ui.docked && !ui.preview) ui.layout = layout;
  }

  onMount(() => {
    const stops = [panel.start(), followExternalLinks(panel)];
    if (!detached)
      stops.push(head.listen(), new Links({
        ...panel,
        openSession: (project, task) => openSession(panel, project, task),
        openProjectChat: (project) => openProjectChat(panel, project),
        openAddProject: () => openAddProject(panel),
        goToTask: (project, task) => goToTask(panel, project, task),
      }).start());
    if (server) void startPush(panel);
    return () => stops.forEach((stop) => stop());
  });

  /** What the dark layer of a window cannot cover gets the colours that it would have under it. */
  function paint(): void {
    paintTitleBar(panel.desktop, page!, scrims().map((layer) => getComputedStyle(layer).backgroundColor));
    // The status bar of a phone goes on with the header.
    if (statusBar) statusBar.content = ui.phone ? getComputedStyle(page!).backgroundColor : usual;
  }
  const statusBar = document.querySelector<HTMLMetaElement>('meta[name="theme-color"]');
  const usual = statusBar?.content ?? "";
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
    ui.chatPage = false;
    ui.drawer = true;
    await tick();
    page?.querySelector<HTMLElement>("[data-drawer] [role=tab][aria-selected=true]")?.focus();
  }

  function closeDrawer(): void {
    ui.drawer = false;
    stepsButton?.focus();
  }
  const toggleDrawer = () => (ui.drawer ? (ui.drawer = false) : openDrawer());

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

{#snippet projectsBody()}{#if !ui.phone}<div class="sized"><ProjectsPanel /></div>{/if}{/snippet}
{#snippet boardBody()}
  {#if ui.docked}
    <div class="board"><div class={{ offline }}><TasksPage /></div></div>
  {/if}
{/snippet}
{#snippet pagePanelBody(id: string)}
  {const tab = $derived(pageOfPanel(id as PagePanelId) as FixedTab)}
  {const Page = $derived(PAGES[tab])}
  {#if ui.docked && Page}
    <div class="board"><div class={{ offline, narrow: tab === "nodes" || tab === "audit" }}><Page /></div></div>
  {/if}
{/snippet}
{#snippet pluginPanelBody(id: string)}
  {const tab = $derived(pageOfPanel(id as PagePanelId) as PluginTabName)}
  {#if ui.docked}
    <div class="plugin"><div class="body"><PluginTab id={pluginOf(tab)} /></div></div>
  {/if}
{/snippet}
{#snippet stepsBody()}<div class="sized"><div class={{ offline }}><CurrentSteps /></div></div>{/snippet}
{#snippet tabsBody()}
  <div class="strip" bind:offsetHeight={bar} hidden={!consoles?.top}><ConsoleTabs ongrab={dock?.grab} onmenu={dock?.openInnerMenu} /></div>
  {#if !consoles?.top}<ConsoleEmpty />{/if}
{/snippet}
{#snippet sessionBody(id: string)}
  {const tab = $derived(consoles?.byPanel(id))}
  {#if tab && tab === phone}<!-- it is on the page of the phone -->{:else if tab}<ConsolePanel {tab} shown={consoles!.isShown(tab)} />{:else}<div class="waits">{T("подключение…", "connecting…")}</div>{/if}
{/snippet}
{#snippet sessionMark(id: string)}
  {const tab = $derived(consoles?.byPanel(id))}
  {#if tab}<Dot tone={tabDot(tab, tabInfo(tab))} />{/if}
{/snippet}
{#snippet tabsStrip()}<ConsoleRail />{/snippet}
{#snippet centre()}
  {#if !server}<div class="place" hidden={!ui.preview}><Preview /></div>{/if}
  {#if !ui.docked}
    {#each plugins as tab (tab)}
      <div role={ui.phone ? "region" : "tabpanel"} id="panel-{tab}" aria-labelledby={ui.phone ? undefined : `tab-${tab}`} aria-label={ui.phone ? tabName(tab, store.state) : undefined} class="plugin" hidden={ui.preview || ui.tab !== tab}>
        <div class="body"><PluginTab id={pluginOf(tab)} /></div>
      </div>
    {/each}
    <div class="board" hidden={ui.preview || isPluginTab(ui.tab)}>
      {#each pages as { tab, Page } (tab)}
        <!-- The bar of a phone has no tabs that could give the page its name. -->
        <div role={ui.phone ? "region" : "tabpanel"} id="panel-{tab}" aria-labelledby={ui.phone ? undefined : `tab-${tab}`} aria-label={ui.phone ? tabName(tab, store.state) : undefined} class={{ offline, narrow: tab === "nodes" || tab === "audit" }} hidden={ui.tab !== tab}>
          <Page />
        </div>
      {/each}
    </div>
  {/if}
{/snippet}

<div class="page" bind:this={page}>
  {#if panel.terminal}
    <ConsoleWindow />
  {:else if detached}
    <PreviewWindow />
  {:else}
    {#if ui.phone}<PhoneHead title={tabName(ui.tab, store.state)} {selection} onselection={() => (sheet = "projects")} />
    {:else}<Header {head} bind:stepsButton ontoggle={toggleDrawer} />{/if}
    {#if store.trouble}<div class="trouble"><Banner trouble={store.trouble} /></div>{/if}
    <main>
      <Dock bind:this={dock} bind:layout={() => dockLayout, setLayout} {panels} {centre} initial={ui.defaultLayout} expanded={(ui.docked && ui.expanded) || undefined}
        bind:side={() => (ui.docked ? undefined : ui.column), (side) => side && (ui.column = side)} over={!ui.beside} open={ui.drawer} onclose={closeDrawer} bind:busy={ui.resizing}
        onhome={consoles?.putInside} onselect={select} head={ui.phone ? HEAD_PHONE : HEAD} />
    </main>
    {#if ui.phone}<PhoneNav {place} waiting={counts.waiting} onpick={go} bind:stepsButton />{/if}
    <!-- By the key: another tab is another screen, and one that goes keeps its tab to the end. -->
    {#each phone ? [phone] : [] as tab (tab.key)}<ChatScreen {tab} onleave={leavePhone} onback={backFromChat} />{/each}
    <!-- Before the windows of the board: the ones that open from the list of projects lie over it. -->
    {#if sheet === "projects"}
      <Sheet title={T("Проекты", "Projects")} onclose={() => (sheet = null)}><div class="list"><ProjectsPanel onpick={() => (sheet = null)} /></div></Sheet>
    {:else if sheet === "more"}
      <PhoneMore pages={ui.tabs.filter((tab) => tab !== "tasks" && tab !== "events").map((tab) => ({ tab, label: tabName(tab, store.state) }))} current={ui.tab} status={head.status}
        onpage={showPage} oninstall={head.offer ? () => { sheet = null; void head.install(); } : undefined} onlogout={server ? head.logOut : undefined} onclose={() => (sheet = null)} />
    {/if}
    <BoardWindows />
    <ProjectSettingsWindow />
    <SettingsWindows />
  {/if}
  {#if panel.preview === null}<ConsoleWindows />{/if}
</div>
<Toast />

<style>
  /* The window buttons of the desktop app take these two colours: see paintTitleBar. */
  .page { display: flex; flex-direction: column; height: 100vh; overflow: clip; color: var(--ink); background: var(--surface); }
  /* The centre of the dock scrolls by itself: nothing in it stands under the header of the page. */
  main { --head-h: 0px; flex: 1; min-height: 0; background: var(--bg); }
  .board { container: board / inline-size; flex: 1 0 auto; min-width: 0; background: var(--bg); }
  .board > div { min-width: 0; padding: 12px 16px 28px; }
  .place { height: 100%; }
  /* The page of a plugin takes the whole place and scrolls by itself. */
  .plugin { height: 100%; display: flex; flex-direction: column; }
  .plugin[hidden] { display: none; }
  .trouble { flex: none; padding: 16px 16px 0; }
  .body { flex: 1; min-height: 0; }
  /* These two follow the size of their panel (`@container dock`). Not the tabs: their menu is fixed, see Dock.svelte. */
  .sized { flex: 1; min-height: 0; display: flex; flex-direction: column; overflow: auto; container: dock / size; }
  .strip { flex: none; }
  .strip[hidden] { display: none; }
  .waits { flex: 1; display: flex; align-items: center; justify-content: center; color: var(--muted); font-size: 13.5px; }
  .narrow { max-width: 1280px; }
  .offline { opacity: .6; }
  /* The list of projects in a sheet: the sheet scrolls, so only the width is that of a panel. */
  .list { container: dock / inline-size; }
  @container board (max-width: 640px) { .board > div { padding: 10px 10px 20px; } }
  /* `dvh`: without the bars of the browser. */
  :global([data-phone]) .page { height: 100dvh; }
  :global([data-phone]) .board > div { padding: 12px 12px 24px; }
</style>
