<script lang="ts">
  import Button from "../kit/Button.svelte";
  import Icon from "../kit/Icon.svelte";
  import { T } from "../lib/lang.svelte.ts";
  import { getPanel } from "../lib/panel.svelte.ts";
  import { clampColumn } from "../lib/ui.svelte.ts";
  import { CurrentSteps, stepCounts } from "../sections/board/index.ts";
  import { ConsoleBody, ConsoleTabs } from "../sections/console/index.ts";

  /** "Current steps" or the consoles. In a narrow window it slides over the page; a collapsed one stays alive: its consoles keep running. */
  let { stepsTab = $bindable(), onclose }: { stepsTab: HTMLButtonElement | undefined; onclose: () => void } = $props();

  const panel = getPanel();
  const { store, ui, server } = panel;
  let column = $state<HTMLElement>();

  function startDrag(event: PointerEvent & { currentTarget: HTMLElement }): void {
    if (event.button !== 0) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    ui.resizing = true;
  }
  function drag(event: PointerEvent): void {
    if (ui.resizing) ui.setWidth(ui.columnKind, clampColumn(column!.getBoundingClientRect().right - event.clientX, ui.width, ui.columnKind));
  }
  function endDrag(): void {
    if (ui.resizing) ui.saveWidths();
    ui.resizing = false;
  }
  function resetWidth(): void {
    ui.setWidth(ui.columnKind, null);
    ui.saveWidths();
  }
</script>

<aside id="steps" class={{ beside: ui.beside, open: ui.drawer, rail: ui.rail,console: ui.columnKind === "con", wide: ui.console && ui.consoleWide, offline: store.trouble }}
  aria-label={T("Текущие шаги и консоли", "Current steps and consoles")} bind:this={column}>
  <div class={["grip", ui.resizing && "dragging"]} role="separator" aria-orientation="vertical" aria-label={T("Ширина панели", "Panel width")}
    title={T("Потяните, чтобы изменить ширину; двойной щелчок — по умолчанию", "Drag to change the width; double-click to reset")}
    onpointerdown={startDrag} onpointermove={drag} onlostpointercapture={endDrag} ondblclick={resetWidth}></div>
  <div class="top">
    <div class="mode">
      <div class="choice" role="group" aria-label={T("Что показывать", "What to show")}>
        <button type="button" aria-pressed={!ui.console} bind:this={stepsTab} onclick={() => (ui.console = false)}>
          {T("Текущие шаги", "Current steps")}<span>{store.state ? stepCounts(panel).total : ""}</span>
        </button>
        <button type="button" aria-pressed={ui.console} disabled={!ui.consoles && !ui.console} onclick={() => (ui.console = true)}>
          {T("Вкладки", "Tabs")}<span>{ui.consoles || ""}</span>
        </button>
      </div>
      <Button variant="icon" class="collapse" onclick={() => ui.setRail(true)} aria-label={T("Свернуть колонку", "Collapse the column")}
        title={T("Свернуть в полоску: консоли продолжат работать", "Collapse to a strip: the consoles keep running")}><Icon name="to-rail" /></Button>
      <Button variant="icon" class="close" onclick={onclose} aria-label={T("Закрыть панель", "Close the panel")} title={T("Закрыть панель", "Close the panel")}><Icon name="close" /></Button>
    </div>
    {#if !server && ui.console}<ConsoleTabs />{/if}
  </div>
  <div class="steps" hidden={ui.console}><CurrentSteps /></div>
  {#if !server}<div class="consoles" data-console hidden={!ui.console}><ConsoleBody /></div>{/if}
</aside>

<style>
  aside {
    position: sticky; top: var(--head-h); height: calc(100vh - var(--head-h)); min-height: 0; display: flex; flex-direction: column;
    background: var(--surface); border-left: 1px solid var(--rule);
  }
  /* See LeftColumn. */
  .beside { margin-bottom: -1px; }
  .offline { opacity: .6; }
  .grip { position: absolute; z-index: 5; top: 0; bottom: 0; left: -3px; width: 6px; cursor: col-resize; touch-action: none; user-select: none; }
  .grip:hover, .dragging { background: color-mix(in srgb, var(--ink) 14%, transparent); }
  .wide .grip { display: none; }
  .top { display: flex; flex-direction: column; padding-top: 6px; background: var(--tabs-bg); border-bottom: 1px solid var(--rule); }
  .mode { display: flex; align-items: center; gap: 8px; padding: 0 8px 6px; }
  .mode :global(.btn) { flex: none; margin-left: auto; }
  .mode :global(.collapse) { width: 28px; min-height: 28px; padding: 0; }
  .choice { display: flex; min-width: 0; border: 1px solid var(--line-strong); border-radius: 8px; overflow: hidden; background: var(--surface); }
  .choice button {
    min-width: 0; min-height: 30px; padding: 1px 12px; border: 0; background: transparent; color: var(--ink); font: inherit; font-size: 13.3333px; line-height: 1;
    white-space: nowrap; overflow: hidden; text-overflow: ellipsis; cursor: pointer;
  }
  .choice button + button { border-left: 1px solid var(--line-strong); }
  .choice button:hover:enabled { background: var(--surface-2); }
  .choice button[aria-pressed="true"], .choice button[aria-pressed="true"]:hover { background: var(--ink); color: var(--surface); }
  .choice button:disabled { opacity: .5; cursor: default; }
  .choice button:focus-visible { outline-offset: -3px; }
  .choice span { margin-left: 12px; opacity: .7; font-variant-numeric: tabular-nums; }
  .steps { flex: 1; min-height: 0; overflow-y: auto; }
  .consoles { flex: 1; min-height: 0; display: flex; flex-direction: column; }
  .beside.rail, .beside :global(.close) { display: none; }
  /* It slides over the page. */
  aside:not(.beside) { position: fixed; z-index: 31; inset: 0 0 0 auto; height: auto; width: min(var(--steps-w, 400px), 100vw); border-left: 0; box-shadow: var(--sh-dialog); }
  .console:not(.beside) { width: min(var(--con-w, 760px), 100vw); }
  .wide:not(.beside) { left: 0; width: auto; }
  aside:not(.beside, .open), aside:not(.beside) :global(.collapse) { display: none; }
</style>
