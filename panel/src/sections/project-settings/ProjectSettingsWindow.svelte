<!-- The window of the project settings and of the defaults for all projects. -->
<script lang="ts">
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { opened } from "./config.svelte.ts";
  import ConfigWindow from "./ConfigWindow.svelte";

  const shown = opened(getPanel());
</script>

{#key shown.window}
  {#if shown.window}<ConfigWindow project={shown.window.project} onclose={() => (shown.window = null)} />{/if}
{/key}
