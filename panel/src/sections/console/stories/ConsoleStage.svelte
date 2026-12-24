<script lang="ts">
  import { onMount } from "svelte";
  import { fakePanel, fixture } from "../../../fixtures/index.ts";
  import { StoryService, terminal, terminalId } from "../../../fixtures/service.ts";
  import { setPanel } from "../../../lib/panel.svelte.ts";
  import type { ConsoleKind } from "../../../lib/types.ts";
  import ConsoleBody from "../ConsoleBody.svelte";
  import ConsoleRail from "../ConsoleRail.svelte";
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
  onMount(() => void panel.store.load());
</script>

<ConsoleWindows />
{#if detached}
  <ConsoleWindow />
{:else if rail}
  <div class="rail"><ConsoleRail /></div>
{:else}
  <div class="column" style:width="{width}px"><div class="top"><ConsoleTabs /></div><ConsoleBody /></div>
{/if}

<style>
  .column { position: relative; display: flex; flex-direction: column; height: 620px; max-width: 100%; overflow: hidden; background: var(--bg); box-shadow: 0 0 0 1px var(--line); }
  .top { padding-top: 6px; background: var(--tabs-bg); border-bottom: 1px solid var(--rule); }
  .rail { width: 40px; display: flex; flex-direction: column; align-items: center; gap: 8px; background: var(--surface); }
</style>
