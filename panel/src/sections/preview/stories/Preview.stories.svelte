<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import PreviewStage from "./PreviewStage.svelte";

  const { Story } = defineMeta({ title: "Preview/Pane", component: PreviewStage, parameters: { layout: "fullscreen" } });
</script>

<Story name="Next to the chat" args={{ page: 1440 }} />
<Story name="Next to the chat, wide screen" args={{ page: 1920 }} />
<Story name="Several processes" args={{ names: ["preview", "api-docs"] }} />
<Story name="Starting" args={{ status: "starting" }} />
<Story name="Stopped" args={{ status: "stopped" }} />
<Story name="Own window" args={{ detached: true }} />
