<script lang="ts">
  import { onMount, untrack } from "svelte";
  import { fakePanel, fixture } from "../fixtures/index.ts";
  import { OUTPUT, StoryService, terminal } from "../fixtures/service.ts";
  import Dock, { type DockPanel } from "../kit/Dock.svelte";
  import { type DockNode, stackOf } from "../kit/dock.ts";
  import { T } from "../lib/lang.svelte.ts";
  import { setPanel } from "../lib/panel.svelte.ts";
  import { Board, CurrentSteps, stepCounts } from "../sections/board/index.ts";
  import ConsolePanel from "../sections/console/ConsolePanel.svelte";
  import { ConsoleTabs, ConsoleWindows, getConsoles, type Tab } from "../sections/console/index.ts";
  import Dot from "../sections/console/Dot.svelte";
  import { tabDot, tabInfo, tabName, tabSession } from "../sections/console/info.ts";
  import ProjectsPanel from "./ProjectsPanel.svelte";

  /** A draft, only for the stories: the page with sessions as panels of the dock, before the real frame has them. */
  let { layout: start, terminals = false }: { layout: DockNode; terminals?: boolean } = $props();
  const TASKS = ["cache-cart-totals", "search-suggest", "csv-export", "dark-mode"];
  const DEFAULT: DockNode = { kind: "split", dir: "row", items: [
    { kind: "stack", panels: ["projects"], active: "projects" }, { kind: "centre" }, { kind: "stack", panels: ["steps", "tabs"], active: "tabs" },
  ] };

  function make() {
    const state = fixture("console");
    const own = terminals ? TASKS.map((task) => terminal("shop-api", task)) : undefined;
    const service = new StoryService(() => state, { ...(own && { terminals: own }), output: OUTPUT });
    const saved = JSON.parse(localStorage.getItem("aiflow.consoles")!) as { tabs: { task: string | null }[] };
    localStorage.setItem("aiflow.consoles", JSON.stringify({ ...saved, mode: "tabs" }));
    return fakePanel(service.routes, { connections: service.connections });
  }
  const panel = setPanel(make());
  const consoles = getConsoles(panel);
  const { store } = panel;
  onMount(() => void store.load());

  let layout = $state.raw(untrack(() => start));
  let dock = $state<Dock>();
  let bar = $state(0);
  let last = $state<string | null>(null);
  const idOf = (tab: Tab) => `console:${tab.key}`;
  const tabOf = (id: string) => consoles.tabs.find((tab) => idOf(tab) === id);
  /** The sessions that the layout has a place for. */
  const placed = (node: DockNode): string[] => (node.kind === "split" ? node.items.flatMap(placed) : node.kind === "stack" ? node.panels.filter((id) => id.startsWith("console:")) : []);
  const inside = $derived(consoles.tabs.filter((tab) => !stackOf(layout, idOf(tab))));
  const top = $derived(inside.find((tab) => tab === consoles.active) ?? inside.find((tab) => tab.key === last) ?? inside[0] ?? null);
  $effect(() => {
    if (top) last = top.key;
  });
  const isShown = (id: string) => { const at = stackOf(layout, id); return at ? at.active === id && !at.collapsed : top !== null && idOf(top) === id; };

  const counts = $derived(stepCounts(panel));
  const panels = $derived<Record<string, DockPanel>>({
    projects: { title: T("Проекты", "Projects"), count: store.state?.projects.length, width: 312, body: projectsBody },
    steps: { title: T("Текущие шаги", "Current steps"), count: counts.total, waiting: counts.waiting, width: 384, body: stepsBody },
    tabs: { title: T("Вкладки", "Tabs"), count: inside.length, width: 560, body: tabsBody, inner: { top: top ? idOf(top) : undefined, bar } },
    // After a load the layout comes before the tabs: their places wait with the names from the layout.
    ...Object.fromEntries(placed(layout).filter((id) => !tabOf(id)).map((id): [string, DockPanel] => [id, { title: id.split("|").at(-1)!, width: 560, within: "tabs", body: sessionBody }])),
    // The order of their creation: a terminal that moves in the page loses its picture.
    ...Object.fromEntries(consoles.tabs.toSorted((a, b) => a.number - b.number).map((tab): [string, DockPanel] => [idOf(tab), {
      title: tabName(tab), note: tabSession(tab).replace(" · ", " ") || tabInfo(tab).role, width: 560, within: "tabs",
      mark: sessionMark, body: sessionBody,
      close: { label: T("Закрыть консоль (сессия продолжит работать)", "Close the console (the session keeps running)"), run: () => void consoles.close(tab) },
      items: [{ label: tab.pinned ? T("Открепить", "Unpin") : T("Закрепить", "Pin"), run: () => consoles.togglePin(tab) }],
    }])),
  });

  function takeBack(ids: string[], before: string | undefined): void {
    const moved = ids.flatMap((id) => tabOf(id) ?? []);
    const rest = consoles.tabs.filter((tab) => !moved.includes(tab));
    const at = before === undefined ? -1 : rest.findIndex((tab) => idOf(tab) === before);
    consoles.tabs = at < 0 ? [...rest, ...moved] : rest.toSpliced(at, 0, ...moved);
    consoles.show(moved[0]!);
  }
</script>

{#snippet projectsBody()}<div class="sized"><ProjectsPanel /></div>{/snippet}
{#snippet stepsBody()}<div class="sized"><CurrentSteps /></div>{/snippet}
{#snippet tabsBody()}
  <div class="strip" bind:offsetHeight={bar} hidden={!top}><ConsoleTabs tabs={inside} {top} dockId={idOf} ongrab={dock?.grab} onmenu={dock?.openInnerMenu} /></div>
  {#if !top}
    <div class="empty">{consoles.tabs.length ? T("Все открытые сессии стоят в своих панелях", "All open sessions are in their own panels") : T("Открытых сессий нет", "No open sessions")}</div>
  {/if}
{/snippet}
{#snippet sessionBody(id: string)}{const tab = $derived(tabOf(id))}{#if tab}<ConsolePanel {tab} shown={isShown(id)} />{/if}{/snippet}
{#snippet sessionMark(id: string)}{const tab = $derived(tabOf(id))}{#if tab}<Dot tone={tabDot(tab, tabInfo(tab))} />{/if}{/snippet}
{#snippet centre()}<div class="board">{#if store.state}<Board />{/if}</div>{/snippet}

<ConsoleWindows />
<main><Dock bind:this={dock} bind:layout {panels} {centre} initial={DEFAULT} onhome={takeBack} /></main>

<style>
  main { --head-h: 0px; height: 100vh; }
  .board { padding: 16px 24px 40px; }
  .sized { flex: 1; min-height: 0; display: flex; flex-direction: column; overflow: auto; container: dock / size; }
  .strip { flex: none; padding-top: 6px; background: var(--tabs-bg); border-bottom: 1px solid var(--rule); }
  .strip[hidden] { display: none; }
  .empty { flex: 1; display: flex; align-items: center; justify-content: center; padding: 16px; text-align: center; color: var(--muted); font-size: 13.5px; }
</style>
