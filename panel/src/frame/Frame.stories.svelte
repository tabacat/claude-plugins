<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import FrameStage from "./FrameStage.svelte";

  const { Story } = defineMeta({ title: "Frame/Page", component: FrameStage, parameters: { layout: "fullscreen" } });
</script>

<Story name="Board" args={{ fixture: "board" }} />
<Story name="Loading" args={{ fixture: "board", answers: "never" }} />
<Story name="No connection" args={{ fixture: "board", answers: "nothing" }} />
<Story name="Connection lost" args={{ fixture: "board", answers: "once" }} />
<Story name="Error of the service" args={{ fixture: "board", answers: "error" }} />
<Story name="No projects" args={{ fixture: "noprojects" }} />
<Story name="Collapsed column" args={{ fixture: "board", prepare: (ui) => (ui.rail = true) }} />
<Story name="Open drawer (below 1440 px)" args={{ fixture: "board", prepare: (ui) => (ui.drawer = true) }} />
<Story name="Consoles" args={{ fixture: "board", prepare: (ui) => Object.assign(ui, { consoles: 2, console: true }) }} />
<Story name="Console window" args={{ fixture: "board", terminal: "1" }} />
