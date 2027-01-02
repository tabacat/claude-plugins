<script lang="ts">
  import { stage } from "../../.storybook/stage.svelte.ts";
  import { fakePanel, fixture as state, json, type FixtureName, type Routes } from "../fixtures/index.ts";
  import { StoryService, terminal as terminalOf, terminalId } from "../fixtures/service.ts";
  import type { DockNode } from "../kit/dock.ts";
  import type { Mode, NodeLink } from "../lib/types.ts";
  import type { Ui } from "../lib/ui.svelte.ts";
  import Frame from "./Frame.svelte";

  /** The frame of a story: a panel for the mode of the toolbar and a backend that behaves as the story asks. */
  interface Props {
    fixture: FixtureName;
    /** When the backend answers: always, only the first time, never (it waits), not at all, or with an error. */
    answers?: "always" | "once" | "never" | "nothing" | "error";
    prepare?: (ui: Ui) => void;
    /** Where the user has docked the panels. */
    layout?: DockNode;
    /** The tabs stand in the place of the board. */
    wide?: boolean;
    /** The page is the window of this task, whose session runs in a terminal. */
    terminal?: string;
    /** The sessions of these tasks of shop-api are open and run in terminals; without them some chats are open. */
    terminals?: string[];
    /** The chat of this task is open next to its preview. A story of this Storybook stands for the page of the task. */
    preview?: { project: string; task: string };
    /** The link of the computer to a server, in the language of the toolbar; the panel on the server itself has none. */
    node?: () => NodeLink;
    /** Opens the chat background tasks sidebar initially. */
    tasksOpen?: boolean;
  }
  let { fixture, answers = "always", prepare, layout, wide = false, terminal, terminals, preview, node, tasksOpen = false }: Props = $props();
  const story = new URL("iframe.html?id=kit-button--variants&viewMode=story", location.href).href;

  function make(mode: Mode) {
    let asked = 0;
    const service = new StoryService(() => ({ ...state(fixture, mode), ...(node && mode !== "server" && { node: node() }) }), {
      ...(terminals && { terminals: terminals.map((task) => terminalOf("shop-api", task)) }), ...(terminal && { terminals: [terminalOf("analytics", terminal)] }), ...(preview && { preview: { ...preview, url: story } }),
    });
    /** What stands in the way of every answer, or nothing. */
    const trouble = (): Promise<object> | Response | undefined => {
      if (answers === "never") return new Promise<object>(() => undefined);
      if (answers === "error") return json({ error: "takt.json: unexpected end of file" }, 500);
      if (answers === "nothing" || (answers === "once" && asked > 1)) throw new TypeError("no connection");
      return undefined;
    };
    const routes: Routes = Object.fromEntries(Object.entries(service.routes).map(([route, reply]) => [route, (request) => {
      if (route === "GET /api/state") asked++;
      return trouble() ?? reply(request);
    }]));
    // The page finds them as after a reload.
    if (layout) localStorage.setItem("takt.dock", JSON.stringify({ v: 2, layout }));
    if (wide) localStorage.setItem("takt.consoles", JSON.stringify({ ...JSON.parse(localStorage.getItem("takt.consoles")!), wide, mode: "tabs" }));
    const panel = fakePanel(routes, { mode, connections: service.connections, ...(terminal && { terminal: terminalId(terminal) }) });
    // The choices of an earlier story are in localStorage.
    Object.assign(panel.ui, { tab: "tasks", project: "", group: "", chatTasksOpen: tasksOpen });
    prepare?.(panel.ui);
    if (answers === "once") panel.store.subscribe(() => void setTimeout(panel.store.load)); // not after the 5 s of the poll
    return panel;
  }
</script>

{#key stage.mode}
  <Frame panel={make(stage.mode)} />
{/key}
