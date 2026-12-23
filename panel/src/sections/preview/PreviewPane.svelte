<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import Icon from "../../kit/Icon.svelte";
  import Segments from "../../kit/Segments.svelte";
  import Waiting from "../../kit/Waiting.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import PreviewGlyph from "./PreviewGlyph.svelte";
  import type { Page, PreviewStatus } from "./view.svelte.ts";

  /** The interface of a task as its own dev server shows it, next to the chat. The address is another origin: the frame is a closed box. */
  interface Props {
    /** The process on screen and the names of all processes of the task that one can open. */
    name: string;
    names: string[];
    /** For the bar and its link: the last address that the panel gave to the page. */
    url: string;
    /** `starting`: the process runs and does not answer yet. `stopped`: it ended or did not start. */
    status: PreviewStatus;
    /** The pages in their frames, and the one on screen: the others stay loaded. */
    pages: Pick<Page, "key" | "src" | "loads">[];
    page: string | undefined;
    /** The border of the column is on the move: over a frame the page would not see the pointer. */
    still?: boolean;
    /** The page is a window of its own: nothing to collapse, and its header is the title bar of the desktop app. */
    detached?: boolean;
    titlebar?: boolean;
    onpick?: (name: string) => void;
    onreload: () => void;
    ondetach?: (width: number, height: number) => void;
    oncollapse?: () => void;
  }
  let { name, names, url, status, pages, page, still = false, detached = false, titlebar = false, onpick, onreload, ondetach, oncollapse }: Props = $props();
  const address = $derived(URL.canParse(url) ? new URL(url).host : "");
  let width = $state(0);
  let height = $state(0);
</script>

<section aria-label={T("Предпросмотр интерфейса", "Interface preview")} bind:offsetWidth={width} bind:offsetHeight={height}>
  <header class={{ titlebar }}>
    <h2>{T("Предпросмотр", "Preview")}</h2>
    {#if names.length > 1}
      <Segments label={T("Процесс", "Process")} options={names.map((value) => ({ value, label: value }))} value={name} onchange={(value) => onpick?.(value)} />
    {/if}
    <span class="address">{address}</span>
    <span class="actions">
      <Button variant="icon" onclick={onreload} disabled={status !== "ready"} aria-label={T("Обновить", "Reload")} title={T("Загрузить страницу заново", "Load the page again")}><PreviewGlyph name="reload" /></Button>
      {#if status === "ready"}
        <a href={url} target="_blank" rel="noopener noreferrer" aria-label={T("Открыть в браузере", "Open in the browser")} title={T("Открыть в браузере", "Open in the browser")}><PreviewGlyph name="external" /></a>
      {/if}
      {#if !detached}
        <Button variant="icon" onclick={() => ondetach?.(width, height)} aria-label={T("Вынести в окно", "Open in a window")} title={T("Вынести предпросмотр в отдельное окно", "Open the preview in its own window")}><PreviewGlyph name="detach" /></Button>
        <Button variant="icon" onclick={oncollapse} aria-label={T("Свернуть предпросмотр", "Collapse the preview")} title={T("Свернуть: вернуть можно кнопкой в шапке чата", "Collapse: the button in the chat header brings it back")}><Icon name="close" /></Button>
      {/if}
    </span>
  </header>
  {#each pages as { key, src, loads } (key)}
    {#if src}
      {#key loads}
        <!-- Without the right to navigate the top page: a link in the preview must not take the panel away. -->
        <iframe {src} title={T("Предпросмотр интерфейса", "Interface preview")} hidden={key !== page || status !== "ready"} class={{ still }}
          sandbox="allow-scripts allow-same-origin allow-forms allow-modals allow-popups allow-popups-to-escape-sandbox allow-downloads"></iframe>
      {/key}
    {/if}
  {/each}
  {#if status === "starting"}
    <div class="place"><Waiting title={T("Предпросмотр запускается", "The preview is starting")} text={T("Страница появится здесь, когда процесс ответит.", "The page appears here when the process answers.")} /></div>
  {:else if status === "stopped"}
    <div class="place"><Waiting failed title={T("Предпросмотр остановлен", "The preview is stopped")} text={T("Попросите агента в чате запустить его снова: страница откроется здесь сама.", "Ask the agent in the chat to start it again: the page opens here by itself.")} /></div>
  {/if}
</section>

<style>
  section { display: flex; flex-direction: column; width: 100%; height: 100%; min-width: 0; min-height: 0; background: var(--surface); }
  header { display: flex; align-items: center; gap: 10px; min-height: 44px; padding: 6px 8px 6px 14px; border-bottom: 1px solid var(--rule); background: var(--tabs-bg); }
  h2 { margin: 0; font-size: 14px; font-weight: 650; white-space: nowrap; }
  .address { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: 12.5px; color: var(--muted); font-variant-numeric: tabular-nums; }
  .actions { margin-left: auto; display: flex; align-items: center; gap: 2px; }
  a { display: flex; padding: 6px; border-radius: 6px; color: var(--muted); }
  a:hover { background: var(--surface-2); color: var(--ink); }
  a:focus-visible { outline: none; box-shadow: var(--ring); }
  /* The page inside has its own colours: a dark panel must not show through a page without a background. */
  iframe { flex: 1; min-height: 0; width: 100%; border: 0; background: #FFFFFF; }
  .still { pointer-events: none; }
  .place { flex: 1; min-height: 0; display: flex; align-items: center; justify-content: center; }
  /* The colour of the page: the window buttons have it too, see `paintTitleBar`. */
  .titlebar {
    background: var(--surface); -webkit-app-region: drag; min-height: env(titlebar-area-height, 40px);
    padding-right: max(12px, calc(100vw - env(titlebar-area-x, 0px) - env(titlebar-area-width, calc(100vw - 138px))));
  }
  .titlebar :global(:is(button, a, [role="radiogroup"])) { -webkit-app-region: no-drag; }
</style>
