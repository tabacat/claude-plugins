<script lang="ts">
  import Button from "../kit/Button.svelte";
  import Count from "../kit/Count.svelte";
  import { moveChoice } from "../kit/radio.ts";
  import { T } from "../lib/lang.svelte.ts";
  import { getPanel } from "../lib/panel.svelte.ts";
  import { waitingCount } from "../lib/tasks.ts";
  import { isPluginTab } from "../lib/ui.svelte.ts";
  import { stepCounts } from "../sections/board/index.ts";
  import { type Head, tabName } from "./head.svelte.ts";

  interface Props {
    head: Head;
    stepsButton: HTMLButtonElement | undefined;
    ontoggle: () => void;
  }
  let { head, stepsButton = $bindable(), ontoggle }: Props = $props();

  const panel = getPanel();
  const { store, ui, server, desktop } = panel;

  const title = $derived((head.single && store.state?.projects[0]?.name) || "Takt");
  const status = $derived(head.status);
  const waiting = $derived(waitingCount(store.state));
  const steps = $derived(stepCounts(panel));
  const headerTabs = $derived(ui.docked ? ui.tabs.filter((tab) => tab !== "tasks") : ui.tabs);
</script>

<header class={{ desktop }}>
  <div class="in">
    <div class="brand" role="img" {title} aria-label={title}>
      <svg class="brand-mark" viewBox="0 0 32 32" fill="none" aria-hidden="true">
        <defs>
          <linearGradient id="takt-hd-light" x1="4" y1="28" x2="28" y2="4" gradientUnits="userSpaceOnUse">
            <stop offset="0%" stop-color="#B45309" />
            <stop offset="55%" stop-color="#D97706" />
            <stop offset="100%" stop-color="#F59E0B" />
          </linearGradient>
          <mask id="takt-hm-light">
            <rect width="32" height="32" fill="white" />
            <path d="M5 27 L27 5" stroke="black" stroke-width="6.6" stroke-linecap="round" />
          </mask>
          <linearGradient id="takt-hd-dark" x1="4" y1="28" x2="28" y2="4" gradientUnits="userSpaceOnUse">
            <stop offset="0%" stop-color="#D97706" />
            <stop offset="55%" stop-color="#FBBF24" />
            <stop offset="100%" stop-color="#FEF08A" />
          </linearGradient>
          <mask id="takt-hm-dark">
            <rect width="32" height="32" fill="white" />
            <path d="M5 27 L27 5" stroke="black" stroke-width="6.6" stroke-linecap="round" />
          </mask>
        </defs>
        <g class="light">
          <g mask="url(#takt-hm-light)">
            <rect x="2" y="5" width="15" height="4.8" rx="2.4" fill="#334155" />
            <rect x="6.5" y="13.6" width="19" height="4.8" rx="2.4" fill="#334155" />
            <rect x="13" y="22.2" width="17" height="4.8" rx="2.4" fill="#334155" />
          </g>
          <path d="M4.2 27.8 C3.1 26.7, 3.4 24.8, 4.7 23.5 L26.2 3.6 C27.1 2.8, 28.4 2.9, 29 3.5 C29.6 4.1, 29.7 5.4, 28.9 6.3 L9 27.8 C7.7 29.1, 5.3 28.9, 4.2 27.8 Z" fill="url(#takt-hd-light)" />
        </g>
        <g class="dark">
          <g mask="url(#takt-hm-dark)">
            <rect x="2" y="5" width="15" height="4.8" rx="2.4" fill="#F1F5F9" />
            <rect x="6.5" y="13.6" width="19" height="4.8" rx="2.4" fill="#F1F5F9" />
            <rect x="13" y="22.2" width="17" height="4.8" rx="2.4" fill="#F1F5F9" />
          </g>
          <path d="M4.2 27.8 C3.1 26.7, 3.4 24.8, 4.7 23.5 L26.2 3.6 C27.1 2.8, 28.4 2.9, 29 3.5 C29.6 4.1, 29.7 5.4, 28.9 6.3 L9 27.8 C7.7 29.1, 5.3 28.9, 4.2 27.8 Z" fill="url(#takt-hd-dark)" />
        </g>
      </svg>
    </div>
    <div class="tabs" role="tablist" tabindex="-1" aria-label={T("Разделы панели", "Panel sections")} onkeydown={(event) => moveChoice(event, "[role=tab]")}>
      {#each headerTabs as tab, index (tab)}
        {const selected = $derived(ui.isTabVisible(tab))}
        {const focusable = $derived(selected || (!headerTabs.some((one) => ui.isTabVisible(one)) && index === 0))}
        <button type="button" role="tab" id="tab-{tab}" aria-controls="panel-{tab}" aria-selected={selected} tabindex={focusable ? 0 : -1}
          onclick={() => ui.showTab(tab)}>
          {#if isPluginTab(tab)}<span class="plugin" title={tabName(tab, store.state)}>{tabName(tab, store.state)}</span>{:else}{tabName(tab, store.state)}{/if}{#if tab === "tasks"}<Count value={waiting} title={T(`Ждут вас: ${waiting}`, `Waiting for you: ${waiting}`)} />{/if}
        </button>
      {/each}
    </div>
    <div class="tools">
      <div class="status" role="status">{#if status}<span class={status.tone} title={status.text}><span>{status.text}</span></span>{/if}</div>
      {#if !ui.beside}
        <button type="button" class="steps" aria-controls="dock-steps" aria-expanded={ui.drawer} bind:this={stepsButton} onclick={ontoggle}>
          {T("Текущие шаги", "Current steps")}{#if store.state}{T(` · ${steps.total} · ждут вас ${steps.waiting}`, ` · ${steps.total} · waiting for you ${steps.waiting}`)}{/if}
        </button>
      {/if}
      {#if head.offer}
        <Button size="s" onclick={head.install} title={T("Панель станет отдельным приложением: своё окно, значок на панели задач и в меню «Пуск», счётчик задач, которые ждут вас",
          "The panel becomes a separate app: its own window, an icon on the taskbar and in the Start menu, a count of tasks waiting for you")}>{T("Установить приложение", "Install app")}</Button>
      {/if}
      {#if server}<Button size="s" onclick={head.logOut}>{T("Выйти", "Log out")}</Button>{/if}
    </div>
  </div>
</header>

<style>
  header {
    --bar-h: 36px;
    position: relative; z-index: 30; flex: none; padding: 0 12px; background: var(--surface); border-bottom: 1px solid var(--rule); box-shadow: var(--sh-head);
  }
  .in { min-height: var(--bar-h); display: flex; align-items: stretch; gap: 0 12px; flex-wrap: wrap; padding: 0; }
  .brand { display: inline-flex; align-items: center; min-height: var(--bar-h); }
  .brand-mark { width: 18px; height: 18px; flex: none; display: block; }
  .brand-mark .dark { display: none; }
  @media (prefers-color-scheme: dark) {
    .brand-mark .light { display: none; }
    .brand-mark .dark { display: inline; }
  }
  :global(:root[data-theme="light"]) .brand-mark .light { display: inline; }
  :global(:root[data-theme="light"]) .brand-mark .dark { display: none; }
  :global(:root[data-theme="dark"]) .brand-mark .light { display: none; }
  :global(:root[data-theme="dark"]) .brand-mark .dark { display: inline; }
  .tabs { display: flex; align-items: stretch; gap: 0; flex-wrap: wrap; outline: none; }
  .tabs button {
    display: inline-flex; align-items: center; gap: 5px; min-height: var(--bar-h); padding: 0 11px; border: 0; border-radius: 0; background: transparent;
    color: var(--ink-2); font: inherit; font-size: 12.5px; line-height: 1; cursor: pointer;
  }
  .tabs button:focus-visible { outline-offset: -3px; }
  .tabs button:hover { background: var(--surface-2); }
  .tabs button[aria-selected="true"] { background: var(--ink); color: var(--surface); }
  /* The author chooses the name: a long one must not push the other tabs away. The line has room for the tails of the letters. */
  .plugin { max-width: 180px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; line-height: 1.3; margin: -.15em 0; }
  .tabs button :global(.count) { min-width: 18px; height: 16px; line-height: 16px; padding: 0 5px; font-size: 11px; }
  .tools { flex: 1 1 auto; display: flex; align-items: stretch; gap: 0 8px; flex-wrap: wrap; }
  /* It takes the room that the buttons leave and asks for none of its own but the dot: no text of it can wrap the header to one more line. */
  .status { flex: 1 1 auto; width: 0; min-width: 8px; min-height: var(--bar-h); display: flex; align-items: center; justify-content: flex-end; font-size: 12px; color: var(--muted); }
  .status > span { min-width: 0; display: flex; align-items: center; gap: 5px; }
  .status > span::before { content: ""; flex: none; width: 7px; height: 7px; border-radius: 50%; background: var(--w-idle); }
  .status > .ok::before { background: var(--w-done); }
  .status > .bad { color: var(--w-fail); }
  .status > .bad::before { background: currentColor; }
  .status > span > span { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .steps {
    display: inline-flex; align-items: center; gap: 6px; min-height: var(--bar-h); padding: 0 10px; border: 0; border-radius: 0; background: var(--wait-fill);
    color: var(--wait-text); box-shadow: inset 1px 0 0 var(--wait-ring), inset -1px 0 0 var(--wait-ring); font: inherit; font-size: 12px; font-weight: 500; line-height: 1; cursor: pointer;
  }
  .steps:hover { filter: brightness(.97); }
  .steps:focus-visible { outline-offset: -3px; }
  .steps::before { content: ""; width: 7px; height: 7px; border-radius: 50%; background: var(--wait-ring); }
  .tools :global(.btn) {
    align-self: stretch; min-height: var(--bar-h); padding: 0 10px; border-radius: 0; border-top: 0; border-bottom: 0;
  }
  .tools :global(.btn:focus-visible) { outline: 2px solid var(--run); outline-offset: -3px; box-shadow: none; }
  @media (max-width: 860px) { .status { order: 1; } }

  /* In the desktop app the header is the title bar: the user drags the window by it, and the window buttons lie over its right end. */
  .desktop {
    --bar-h: max(36px, env(titlebar-area-height, 36px));
    -webkit-app-region: drag;
    padding-right: max(clamp(12px, 2vw, 32px), calc(100vw - env(titlebar-area-x, 0px) - env(titlebar-area-width, calc(100vw - 138px))));
  }
  /* The status too: over a place for dragging there is no tooltip. */
  .desktop :global(button), .desktop .status > span { -webkit-app-region: no-drag; }
</style>
