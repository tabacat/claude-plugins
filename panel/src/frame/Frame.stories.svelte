<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { collapse, show } from "../kit/dock.ts";
  import FrameStage from "./FrameStage.svelte";

  const { Story } = defineMeta({ title: "Frame/Page", component: FrameStage, parameters: { layout: "fullscreen" } });
</script>

<Story name="Board" args={{ fixture: "board" }} />
<Story name="Loading" args={{ fixture: "board", answers: "never" }} />
<Story name="No connection" args={{ fixture: "board", answers: "nothing" }} />
<Story name="Connection lost" args={{ fixture: "board", answers: "once" }} />
<Story name="Error of the service" args={{ fixture: "board", answers: "error" }} />
<Story name="No projects" args={{ fixture: "noprojects" }} />
<Story name="Collapsed column" args={{ fixture: "board", prepare: (ui) => (ui.layout = collapse(ui.layout, "steps")) }} />
<Story name="Open drawer (below 1440 px)" args={{ fixture: "board", prepare: (ui) => (ui.drawer = true) }} />
<Story name="Consoles" args={{ fixture: "board", prepare: (ui) => (ui.layout = show(ui.layout, "tabs")) }} />
<Story name="Preview next to the chat" args={{ fixture: "board", preview: { project: "mobile-app", task: "push-settings" } }} />
<Story name="Console window" args={{ fixture: "board", terminal: "weekly-report" }} />
