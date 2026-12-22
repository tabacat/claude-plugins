<script lang="ts">
  import { onMount } from "svelte";
  import { FakeConnections } from "../../../fixtures/connections.ts";
  import { chatFixture, fakePanel, fixture, json } from "../../../fixtures/index.ts";
  import { setPanel } from "../../../lib/panel.svelte.ts";
  import type { ConsoleKind } from "../../../lib/types.ts";
  import ConsoleBody from "../ConsoleBody.svelte";
  import ConsoleRail from "../ConsoleRail.svelte";
  import ConsoleTabs from "../ConsoleTabs.svelte";
  import ConsoleWindow from "../ConsoleWindow.svelte";
  import ConsoleWindows from "../ConsoleWindows.svelte";
  import type { TerminalInfo } from "../tab.svelte.ts";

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
  const idOf = ({ task }: OpenTab) => `t-${task ?? "home"}`;

  function make() {
    const state = fixture("console");
    const terminals = tabs.filter((tab) => tab.kind !== "chat" && tab.kind !== "none").map((tab): TerminalInfo => ({
      id: idOf(tab), kind: tab.kind ?? (tab.task ? "attach" : "coordinator"), project: tab.task ? "shop-api" : "~home", task: tab.task,
      sid: tab.task && `c-${tab.task}-work`, state: tab.exited === undefined ? "running" : "exited", exitCode: tab.exited ?? null,
    }));
    const connections = new FakeConnections();
    const { socket } = connections;
    connections.socket = (path, listener) => {
      const opened = socket(path, listener);
      const fake = connections.sockets.at(-1)!;
      const tab = tabs.find((one) => path.includes(`/${idOf(one)}/`));
      setTimeout(() => {
        if (!fake.open) return;
        fake.accept();
        fake.message(output.replaceAll("\n", "\r\n"));
        if (tab?.broken || tab?.exited !== undefined) fake.drop();
      });
      return opened;
    };
    // The tabs of an earlier story are in localStorage.
    localStorage.setItem("aiflow.consoles", JSON.stringify({
      tabs: tabs.map(({ task, kind = task ? "attach" : "coordinator", pinned = false }) => ({
        project: task ? "shop-api" : "~home", task, kind, pinned, sid: kind === "chat" ? CHAT : null, terminal: null, role: null, live: false,
      })),
      active: tabs[0] ? (tabs[0].task ? `t|shop-api|${tabs[0].task}` : "h") : null, wide: false, mode: "tabs",
    }));
    localStorage.removeItem("aiflow.consoles.out");
    const panel = fakePanel({
      "GET /api/state": () => state,
      "GET /api/terminals": () => ({ terminals }),
      [`GET /api/session/${CHAT}/history`]: chatFixture,
      "POST /api/action": () => json({ error: "a story has no service" }, 400),
    }, { connections, ...(detached && tabs[0] ? { terminal: idOf(tabs[0]) } : {}) });
    panel.ui.console = true;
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
  .top { padding: 6px 8px 0; background: var(--tabs-bg); border-bottom: 1px solid var(--rule); }
  .rail { width: 40px; display: flex; flex-direction: column; align-items: center; gap: 8px; background: var(--surface); }
</style>
