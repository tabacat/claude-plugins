<script lang="ts">
  import { onMount } from "svelte";
  import { on } from "svelte/events";
  import Button from "../kit/Button.svelte";
  import Count from "../kit/Count.svelte";
  import { moveChoice } from "../kit/radio.ts";
  import { toast, toastError } from "../kit/toast.svelte.ts";
  import { isSilent } from "../lib/api.ts";
  import { clock } from "../lib/format.ts";
  import { pl, T } from "../lib/lang.svelte.ts";
  import { getPanel } from "../lib/panel.svelte.ts";
  import { waitingCount } from "../lib/tasks.ts";
  import type { TabName } from "../lib/ui.svelte.ts";
  import { stepCounts } from "../sections/board/index.ts";

  interface Props {
    height: number;
    stepsButton: HTMLButtonElement | undefined;
    ontoggle: () => void;
  }
  let { height = $bindable(), stepsButton = $bindable(), ontoggle }: Props = $props();

  const panel = getPanel();
  const { store, ui, server, desktop } = panel;

  const NAMES: Record<TabName, () => string> = {
    tasks: () => T("Задачи", "Tasks"),
    usage: () => T("Расход", "Usage"),
    stats: () => T("Статистика", "Statistics"),
    events: () => T("События", "Events"),
    nodes: () => T("Ноды", "Nodes"),
    audit: () => T("Журнал", "Audit log"),
    settings: () => T("Настройки", "Settings"),
  };

  const single = $derived(!!store.state && !server && !store.state.service);
  const title = $derived((single && store.state?.projects[0]?.name) || "aiflow");
  const node = $derived(!server && store.state?.service ? store.state.node : null);
  const status = $derived.by(() => {
    const { state, trouble, dataAt } = store;
    if (trouble)
      return (server ? T("сервер не отвечает", "the server does not respond") : T("служба не отвечает", "the service does not respond"))
        + (dataAt ? T(` · данные на ${clock(dataAt)}`, ` · data as of ${clock(dataAt)}`) : "");
    if (!state) return T("подключение к службе…", "connecting to the service…");
    const projects = state.projects.length;
    if (server) {
      const nodes = new Set(state.projects.map((project) => project.node?.id)).size;
      return T(`сервер aiflow: нод ${nodes}, проектов ${projects}`,
        `aiflow server: ${nodes} ${pl(nodes, "node", "nodes")}, ${projects} ${pl(projects, "project", "projects")}`);
    }
    if (!state.service)
      return T("панель одного проекта, служба не запущена — aiflow up запустит её для всех проектов",
        "single-project panel, the service is not running — aiflow up starts it for all projects");
    return T(`служба работает · проектов: ${projects}`, `service running · projects: ${projects}`) + (state.node?.state ? ` · ${state.node.state}` : "");
  });

  const waiting = $derived(waitingCount(store.state));
  const steps = $derived(stepCounts(panel));

  interface InstallPrompt extends Event {
    prompt: () => void;
    userChoice: Promise<unknown>;
  }
  /** The browser offers to install the page as an app: only then there is a button. */
  let offer = $state.raw<InstallPrompt | null>(null);

  onMount(() => {
    const stops = [
      on(window, "beforeinstallprompt", (event) => {
        event.preventDefault();
        if (!desktop) offer = event as InstallPrompt;
      }),
      on(window, "appinstalled", () => {
        offer = null;
        toast(T("aiflow установлен: ищите его в меню «Пуск»", "aiflow is installed: find it in the Start menu"));
      }),
    ];
    return () => stops.forEach((stop) => stop());
  });

  async function install(): Promise<void> {
    offer?.prompt();
    await offer?.userChoice;
    offer = null;
  }

  async function logOut(): Promise<void> {
    try {
      await panel.api.post("/api/logout");
    } catch (error) {
      if (!isSilent(error)) toastError(T(`Не вышло: ${(error as Error).message}`, `Failed: ${(error as Error).message}`));
      return;
    }
    panel.reload();
  }
</script>

<header class={{ desktop }} bind:offsetHeight={height} data-beside>
  <div class="in">
    <div>
      <h1>{title}</h1>
      {#if node?.origin}<div class={["sub", (node.error || node.status === "revoked") && "bad"]}>{node.origin}</div>{/if}
      <div class={["sub", (store.trouble || single) && "bad"]} role="status">{status}</div>
    </div>
    <div class="tabs" role="tablist" tabindex="-1" aria-label={T("Разделы панели", "Panel sections")} onkeydown={(event) => moveChoice(event, "[role=tab]")}>
      {#each ui.tabs as tab (tab)}
        <button type="button" role="tab" id="tab-{tab}" aria-controls="panel-{tab}" aria-selected={ui.tab === tab} tabindex={ui.tab === tab ? 0 : -1}
          onclick={() => ui.showTab(tab)}>
          {NAMES[tab]()}{#if tab === "tasks"}<Count value={waiting} title={T(`Ждут вас: ${waiting}`, `Waiting for you: ${waiting}`)} />{/if}
        </button>
      {/each}
    </div>
    <div class="tools">
      <button type="button" class="steps" aria-controls="steps" aria-expanded={ui.drawer} bind:this={stepsButton} onclick={ontoggle}>
        {T("Текущие шаги", "Current steps")}{#if store.state}{T(` · ${steps.total} · ждут вас ${steps.waiting}`, ` · ${steps.total} · waiting for you ${steps.waiting}`)}{/if}
      </button>
      {#if offer}
        <Button onclick={install} title={T("Панель станет отдельным приложением: своё окно, значок на панели задач и в меню «Пуск», счётчик задач, которые ждут вас",
          "The panel becomes a separate app: its own window, an icon on the taskbar and in the Start menu, a count of tasks waiting for you")}>{T("Установить приложение", "Install app")}</Button>
      {/if}
      {#if server}<Button onclick={logOut}>{T("Выйти", "Log out")}</Button>{/if}
    </div>
  </div>
</header>

<style>
  header {
    position: sticky; top: 0; z-index: 30; padding: 0 24px; background: var(--surface); border-bottom: 1px solid var(--rule); box-shadow: var(--sh-head);
  }
  .in { min-height: 64px; display: flex; align-items: center; gap: 8px 24px; flex-wrap: wrap; padding: 8px 0; }
  h1 { margin: 0; font-size: 22px; font-weight: 700; line-height: 1.2; }
  .sub { font-size: 12.5px; color: var(--muted); }
  .bad { color: var(--w-fail); }
  .tabs { display: flex; gap: 4px; flex-wrap: wrap; outline: none; }
  .tabs button {
    display: inline-flex; align-items: center; gap: 6px; min-height: 32px; padding: 6px 12px; border: 0; border-radius: 6px; background: transparent;
    color: var(--ink-2); font: inherit; font-size: 14px; line-height: 1; cursor: pointer;
  }
  .tabs button:hover { background: var(--surface-2); }
  .tabs button[aria-selected="true"] { background: var(--ink); color: var(--surface); }
  .tabs button :global(.count) { min-width: 30px; height: 18px; line-height: 18px; }
  .tools { margin-left: auto; display: flex; align-items: center; gap: 8px 12px; flex-wrap: wrap; }
  .steps {
    display: none; align-items: center; gap: 8px; min-height: 34px; padding: 0 14px; border: 0; border-radius: 8px; background: var(--wait-fill);
    color: var(--wait-text); box-shadow: inset 0 0 0 1px var(--wait-ring); font: inherit; font-size: 13px; font-weight: 500; line-height: 1; cursor: pointer;
  }
  .steps:hover { filter: brightness(.97); }
  .steps::before { content: ""; width: 8px; height: 8px; border-radius: 50%; background: var(--wait-ring); }
  @media (max-width: 1439px) { .steps { display: inline-flex; } }
  @media (max-width: 860px) { .tools { margin-left: 0; } }

  /* In the desktop app the header is the title bar: the user drags the window by it, and the window buttons lie over its right end. */
  .desktop {
    -webkit-app-region: drag;
    padding-right: max(clamp(16px, 2.5vw, 48px), calc(100vw - env(titlebar-area-x, 0px) - env(titlebar-area-width, calc(100vw - 138px))));
  }
  .desktop .in { min-height: max(64px, env(titlebar-area-height, 40px)); }
  .desktop :global(button) { -webkit-app-region: no-drag; }
</style>
