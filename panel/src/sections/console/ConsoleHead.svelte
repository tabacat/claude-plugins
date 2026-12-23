<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { goToTask } from "../board/index.ts";
  import { getPreviews } from "../preview/index.ts";
  import type { Consoles } from "./consoles.svelte.ts";
  import Dot from "./Dot.svelte";
  import Glyph, { type GlyphName } from "./Glyph.svelte";
  import { headRole, tabInfo, tabModel, tabName } from "./info.ts";
  import SessionPicker from "./SessionPicker.svelte";
  import { HOME } from "./session.ts";
  import type { Tab } from "./tab.svelte.ts";

  /** What the console shows and what the user can do with it. `size`: the place of the terminal, for a window of its own. */
  let { consoles, tab, size }: { consoles: Consoles; tab: Tab; size: () => { width: number; height: number } } = $props();
  const panel = getPanel();
  const { ui } = panel;
  const previews = panel.terminal ? null : getPreviews(panel);
  const info = $derived(tabInfo(tab));
  const role = $derived(headRole(panel, tab, info));
  const model = $derived(tabModel(tab));
  const isTerminal = $derived(tab.kind !== "chat");

  function goToBoard() {
    ui.consoleWide = false;
    goToTask(panel, tab.project, tab.task!);
  }
  function interrupt() {
    tab.screen?.send(new Uint8Array([27]));
    tab.focus();
  }
  function tearOff() {
    const { width, height } = size();
    consoles.tearOff(tab, width, height);
  }
  const openOutside = () => panel.actions.act({ action: "open_orchestrator", project: tab.project, ...(tab.sid ? { sid: tab.sid } : {}) });
</script>

{#snippet button(text: string, title: string | undefined, onclick: () => void, disabled = false)}
  <button type="button" class="text" {title} {onclick} {disabled}>{text}</button>
{/snippet}
{#snippet icon(name: GlyphName, label: string, onclick: () => void, title = label, pressed?: boolean)}
  <button type="button" class="icon" aria-label={label} {title} {onclick} aria-pressed={pressed}><Glyph {name} /></button>
{/snippet}

<div class={["head", { titlebar: consoles.window && panel.desktop }]}>
  <Dot tone={info.tone} large />
  {#if tab.task && !consoles.window}
    <button type="button" class="name" onclick={goToBoard} title={T("Показать задачу на доске", "Show the task on the board")}>{tab.task}</button>
  {:else}
    <span class="name">{tabName(tab)}</span>
  {/if}
  <SessionPicker {tab} {role} onpick={(key) => consoles.openItem(tab.project, tab.task!, key)} />
  {#if model}<span class="model" title={T("Модель сессии", "The model of the session")}>{model}</span>{/if}
  <span class={["state", info.tone]}>{info.word}</span>
  <span class="actions">
    {#if isTerminal && tab.state === "running" && tab.conn === "open" && info.tone === "run"}
      {@render button(T("Прервать", "Interrupt"), T("Прервать ход сессии (Esc в консоли)", "Interrupt the session's turn (Esc in the console)"), interrupt)}
    {/if}
    {#if !tab.task && tab.kind === "chat"}
      {@render button(T("Новая сессия", "New session"), T("Начать новую сессию координатора: переписку выше он не увидит", "Start a new coordinator session: it does not see the messages above"),
        () => consoles.startFresh(tab), tab.busy || !!tab.chat?.running)}
    {/if}
    {#if tab.conn === "error"}
      {@render button(T("Переподключиться", "Reconnect"), undefined, () => void tab.connect())}
    {:else if tab.state === "exited" && !tab.busy}
      {@render button(T("Продолжить", "Continue"), T("Открыть эту сессию в терминале и продолжить", "Open this session in the terminal and continue"), () => consoles.openAgain(tab))}
    {/if}
    <!-- A task has this in its menu on the board. The shared coordinator opens only in the panel. -->
    {#if !tab.task && tab.project !== HOME && tab.state !== "none"}
      {@render icon("external", T("Открыть во внешнем терминале", "Open in an external terminal"), openOutside)}
    {/if}
    {#if consoles.window}
      {@render button(T("Вернуть в панель", "Back to the panel"), T("Вернуть консоль во вкладку панели и закрыть это окно", "Put the console back into a panel tab and close this window"),
        () => consoles.window?.dock(), consoles.window.docking)}
    {:else}
      {#if previews?.has(tab)}
        <button type="button" class="text" aria-pressed={previews.isShown(tab)} title={T("Показать интерфейс задачи рядом с чатом", "Show the interface of the task next to the chat")}
          onclick={() => previews.toggle(tab)}>{T("Предпросмотр", "Preview")}</button>
      {/if}
      {#if tab.terminal && tab.state === "running"}
        {@render icon("tear-off", T("Вынести в окно", "Open in a window"), tearOff, T("Вынести консоль в отдельное окно", "Open the console in its own window"))}
      {/if}
      {@render icon(ui.consoleWide ? "narrow" : "wide",
        ui.consoleWide ? T("Вернуть доску", "Bring the board back") : T("Развернуть консоль на место доски", "Expand the console over the board"),
        () => consoles.toggleWide(), undefined, ui.consoleWide)}
    {/if}
  </span>
</div>

<style>
  .head { position: relative; display: flex; align-items: center; gap: 8px; flex-wrap: wrap; padding: 10px 12px; border-bottom: 1px solid var(--line); }
  button { font: inherit; line-height: 1; color: var(--ink); background: transparent; cursor: pointer; }
  .name { font-size: 14px; font-weight: 650; line-height: normal; }
  button.name { padding: 0; border: 0; border-radius: 4px; }
  button.name:hover { text-decoration: underline; text-underline-offset: 3px; }
  .model { font-size: 12.5px; color: var(--muted); }
  .state { font-size: 12px; font-weight: 600; color: var(--muted); }
  .run { color: var(--w-run); }
  .wait { color: var(--w-wait); }
  .fail { color: var(--w-fail); }
  .actions { margin-left: auto; display: flex; align-items: center; gap: 2px; }
  .text { min-height: 28px; padding: 0 8px; border: 1px solid var(--line-strong); border-radius: 6px; background: var(--surface); font-size: 12.5px; white-space: nowrap; }
  .text:not(:last-child) { margin-right: 4px; }
  .text:hover:enabled { background: var(--surface-2); border-color: var(--ctl-hover); }
  .text:disabled { opacity: .45; cursor: not-allowed; }
  .text[aria-pressed="true"], .text[aria-pressed="true"]:hover { background: var(--ink); border-color: var(--ink); color: var(--surface); }
  .icon { display: flex; align-items: center; justify-content: center; width: 30px; height: 30px; padding: 0; border: 0; border-radius: 6px; color: var(--muted); }
  .icon:hover { background: var(--surface-2); color: var(--ink); }
  /* In the desktop app the header is the title bar of the window: the window moves by it, and its own buttons are on the right. */
  .titlebar {
    -webkit-app-region: drag; min-height: env(titlebar-area-height, 40px);
    padding-right: max(12px, calc(100vw - env(titlebar-area-x, 0px) - env(titlebar-area-width, calc(100vw - 138px))));
  }
  .titlebar :global(:is(button, [role="listbox"])) { -webkit-app-region: no-drag; }
</style>
