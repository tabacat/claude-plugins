<script lang="ts">
  import ChatStage from "../../console/stories/ChatStage.svelte";
  import PreviewPane from "../PreviewPane.svelte";

  /** The preview alone or in its place on the page: the projects on the left, the chat on the right. */
  interface Props {
    status?: "ready" | "starting" | "stopped";
    names?: string[];
    detached?: boolean;
    /** The width of the page; without it the preview stands alone. */
    page?: number;
  }
  let { status = "ready", names = ["preview"], detached = false, page }: Props = $props();
  let picked = $state<string>();
  const name = $derived(picked ?? names[0]!);
  let loads = $state(0);
  // A story of this Storybook stands for the page of the task.
  const url = new URL("iframe.html?id=kit-button--variants&viewMode=story", location.href).href;
  const nothing = () => undefined;
</script>

{#snippet preview()}
  <PreviewPane {name} {names} {url} {status} {detached} pages={[{ key: "page", src: url, loads }]} page="page"
    onpick={(value) => (picked = value)} onreload={() => loads++} ondetach={nothing} oncollapse={nothing} />
{/snippet}

{#if page}
  <div class="page" style:width="{page}px">
    <aside>Projects</aside>
    <main>{@render preview()}</main>
    <div class="chat"><ChatStage width={460} /></div>
  </div>
{:else}
  <div class="alone">{@render preview()}</div>
{/if}

<style>
  .page { display: grid; grid-template-columns: 312px minmax(0, 1fr) 460px; height: 760px; background: var(--bg); }
  aside { padding: 20px; color: var(--faint); font-size: 13px; border-right: 1px solid var(--rule); }
  main { min-width: 0; min-height: 0; }
  .chat { border-left: 1px solid var(--rule); min-width: 0; }
  .alone { height: 100vh; }
</style>
