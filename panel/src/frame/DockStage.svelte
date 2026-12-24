<script lang="ts">
  import { untrack } from "svelte";
  import { stage } from "../../.storybook/stage.svelte.ts";
  import { fakePanel, fixture as state } from "../fixtures/index.ts";
  import { StoryService } from "../fixtures/service.ts";
  import type { DockNode } from "../kit/dock.ts";
  import type { Mode } from "../lib/types.ts";
  import DockPage from "./DockPage.svelte";

  /** The draft of the page with dockable panels: real sections on a backend of the stories. The app does not use it yet. */
  interface Props {
    layout: DockNode;
    /** The backend answers, waits for ever or is not there. */
    answers?: "always" | "never" | "nothing";
    wide?: boolean;
  }
  let { layout, answers = "always", wide = false }: Props = $props();

  function make(mode: Mode) {
    const service = new StoryService(() => state("board", mode));
    const routes = answers === "always" ? service.routes : {
      ...service.routes,
      "GET /api/state": () => {
        if (answers === "never") return new Promise<object>(() => undefined);
        throw new TypeError("no connection");
      },
    };
    const panel = fakePanel(routes, { mode, connections: service.connections });
    Object.assign(panel.ui, { tab: "tasks", rail: false, project: "", group: "" });
    return panel;
  }
</script>

{#key stage.mode}
  <DockPage panel={make(stage.mode)} start={untrack(() => layout)} {wide} />
{/key}
