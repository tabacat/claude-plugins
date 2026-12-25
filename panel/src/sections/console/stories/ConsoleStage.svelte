<script lang="ts">
  import { onMount } from "svelte";
  import { fakePanel, fixture } from "../../../fixtures/index.ts";
  import { StoryService, terminal, terminalId } from "../../../fixtures/service.ts";
  import { bodyId, titleId } from "../../../kit/Dock.svelte";
  import { setPanel } from "../../../lib/panel.svelte.ts";
  import type { ConsoleKind } from "../../../lib/types.ts";
  import ConsoleEmpty from "../ConsoleEmpty.svelte";
  import ConsolePanel from "../ConsolePanel.svelte";
  import ConsoleRail from "../ConsoleRail.svelte";
  import { getConsoles } from "../consoles.svelte.ts";
  import ConsoleTabs from "../ConsoleTabs.svelte";
  import ConsoleWindow from "../ConsoleWindow.svelte";
  import ConsoleWindows from "../ConsoleWindows.svelte";

  /** The right column with its consoles, and a service that has already drawn into their terminals. */
  interface OpenTab {
    task: string | null;
    kind?: ConsoleKind;
    pinned?: boolean;
    /** The program has ended with this code. */
    exited?: number;
    /** The connection to it breaks. */
    broken?: boolean;
  }
  interface Props {
    tabs: OpenTab[];
    /** What each program has drawn. */
    output?: string;
    /** The address of the page is /terminal/<id> of the first tab. */
    detached?: boolean;
    rail?: boolean;
    width?: number;
  }
  let { tabs, output = "", detached = false, rail = false, width = 760 }: Props = $props();
  const CHAT = "opencode-5e1a2b3c";

  function make() {
    const state = fixture("console");
    const service = new StoryService(() => state, {
      terminals: tabs.filter((tab) => tab.kind !== "chat" && tab.kind !== "none").map(({ task, kind, exited }) =>
        terminal(task ? "shop-api" : "~home", task, { ...(kind && { kind }), ...(exited !== undefined && { state: "exited", exitCode: exited }) })),
      output,
      broken: tabs.filter((tab) => tab.broken).map(({ task }) => terminalId(task)),
    });
    localStorage.setItem("aiflow.consoles", JSON.stringify({
      tabs: tabs.map(({ task, kind = task ? "attach" : "coordinator", pinned = false }) => ({
        project: task ? "shop-api" : "~home", task, kind, pinned, sid: kind === "chat" ? CHAT : null, terminal: null, role: null, live: false,
      })),
      active: tabs[0] ? (tabs[0].task ? `t|shop-api|${tabs[0].task}` : "h") : null, wide: false, mode: "tabs",
    }));
    const panel = fakePanel(service.routes, { connections: service.connections, ...(detached && tabs[0] ? { terminal: terminalId(tabs[0].task) } : {}) });
    panel.ui.showPanel("tabs");
    return panel;
  }
  const panel = setPanel(make());
  const consoles = getConsoles(panel);
  onMount(() => void panel.store.load());
</script>

<ConsoleWindows />
{#if detached}
  <ConsoleWindow />
{:else if rail}
  <div class="rail"><ConsoleRail /></div>
{:else}
  <div class="column" style:width="{width}px">
    {#if consoles.top}<div class="top"><ConsoleTabs /></div>{:else}<ConsoleEmpty />{/if}
    {#each consoles.tabs.toSorted((a, b) => a.number - b.number) as tab (tab.key)}
      {const id = $derived(consoles.panelId(tab))}
      <div class="session" id={bodyId(id)} role="tabpanel" aria-labelledby={titleId(id)} hidden={!consoles.isShown(tab)}><ConsolePanel {tab} shown={consoles.isShown(tab)} /></div>
    {/each}
  </div>
{/if}

<style>
  .column { position: relative; display: flex; flex-direction: column; height: 620px; max-width: 100%; overflow: hidden; background: var(--bg); box-shadow: 0 0 0 1px var(--line); }
  .top { padding-top: 6px; background: var(--tabs-bg); border-bottom: 1px solid var(--rule); }
  .session { flex: 1; min-height: 0; display: flex; flex-direction: column; }
  .session[hidden] { display: none; }
  .rail { width: 40px; display: flex; flex-direction: column; align-items: center; gap: 8px; background: var(--surface); }
</style>
