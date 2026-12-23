<script lang="ts">
  import { onMount } from "svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import PreviewPane from "./PreviewPane.svelte";
  import { PreviewWindow } from "./window.svelte.ts";

  /** The whole page of /preview. */
  const panel = getPanel();
  const own = new PreviewWindow(panel);
  const { view } = own;
  onMount(() => own.start());
</script>

<svelte:head><title>{own.task ? `${T("Предпросмотр", "Preview")}: ${own.task} · aiflow` : "aiflow"}</title></svelte:head>

<main>
  <PreviewPane detached titlebar={!!panel.desktop} name={view.page?.name ?? ""} names={view.names} url={view.address} status={view.status} pages={view.pages} page={view.page?.key}
    onpick={own.pick} onreload={() => view.page && view.load(view.page)} />
</main>

<style>
  main { position: fixed; inset: 0; }
</style>
