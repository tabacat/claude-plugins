<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import ConsolePanel from "./ConsolePanel.svelte";
  import { getConsoles } from "./consoles.svelte.ts";
  import Dot from "./Dot.svelte";
  import { tabName } from "./info.ts";

  /** The whole page of /terminal/<id>: one console, or why there is none. */
  const panel = getPanel();
  const consoles = getConsoles(panel);
  const state = $derived(consoles.window?.state ?? "asking");
  const title = $derived(consoles.active ? `${tabName(consoles.active)} · aiflow` : "aiflow");
</script>

<svelte:head><title>{title}</title></svelte:head>

<main>
  {#if state === "shown"}
    {#if consoles.active}<ConsolePanel tab={consoles.active} shown />{/if}
  {:else}
    <div class={["head", { titlebar: panel.desktop }]}>
      <Dot tone="" large />
      {#if state === "asking"}
        <span class="state">{T("подключение…", "connecting…")}</span>
      {:else}
        <span class="name">{state === "offline" ? T("Служба не отвечает", "The service does not respond") : T("Консоль не найдена", "Console not found")}</span>
        <button type="button" onclick={() => location.assign("/")}>{T("Открыть панель", "Open the panel")}</button>
      {/if}
    </div>
    <div class="place">
      {#if state === "offline"}
        {T("Окно подключится к консоли, когда служба aiflow ответит.", "The window connects to the console when the aiflow service responds.")}
      {:else if state === "missing"}
        {T("Этой консоли больше нет: её закрыли или служба перезапускалась. Сессию можно открыть снова из панели.",
          "This console is gone: it was closed or the service restarted. The session can be opened again from the panel.")}
      {/if}
    </div>
  {/if}
</main>

<style>
  main { position: fixed; inset: 0; display: flex; flex-direction: column; background: var(--surface); }
  .head { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; padding: 10px 12px; border-bottom: 1px solid var(--line); }
  .state { font-size: 12px; font-weight: 600; color: var(--muted); }
  .name { font-size: 14px; font-weight: 650; }
  button {
    margin-left: auto; font: inherit; font-size: 12.5px; line-height: 1; min-height: 28px; padding: 0 8px; border: 1px solid var(--line-strong); border-radius: 6px;
    background: var(--surface); color: var(--ink); cursor: pointer;
  }
  button:hover { background: var(--surface-2); }
  .place { flex: 1; min-height: 0; padding: 12px 14px; background: var(--term-bg); color: var(--term-muted); font: 12.5px/1.55 "JetBrains Mono", var(--mono); }
  .titlebar {
    -webkit-app-region: drag; min-height: env(titlebar-area-height, 40px);
    padding-right: max(12px, calc(100vw - env(titlebar-area-x, 0px) - env(titlebar-area-width, calc(100vw - 138px))));
  }
  .titlebar button { -webkit-app-region: no-drag; }
</style>
