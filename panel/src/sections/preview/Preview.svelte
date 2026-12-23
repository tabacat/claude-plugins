<script lang="ts">
  import { onMount } from "svelte";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import PreviewPane from "./PreviewPane.svelte";
  import { getPreviews } from "./previews.svelte.ts";

  /** The preview of the task whose chat is on screen, in the place of the board. It keeps the open pages also while it is hidden. */
  const { ui } = getPanel();
  const previews = getPreviews(getPanel());
  const { view } = previews;
  onMount(() => previews.start());
</script>

<PreviewPane name={view.page?.name ?? ""} names={view.names} url={view.address} status={view.status} pages={previews.pages} page={view.page?.key} still={ui.resizing}
  onpick={(name) => previews.pickProcess(name)} onreload={() => view.page && view.load(view.page)}
  ondetach={(width, height) => previews.tearOff(width, height)} oncollapse={() => previews.collapse()} />
