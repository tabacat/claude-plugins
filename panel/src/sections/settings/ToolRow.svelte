<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import Dialog from "../../kit/Dialog.svelte";
  import { pl, plRu, T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import CopyCode from "./CopyCode.svelte";
  import { tools } from "./tools.svelte.ts";
  import type { Tool } from "./types.ts";

  /** One CLI: its state, what it can do now, its models and its aiflow plugin. */
  let { tool }: { tool: Tool } = $props();
  const list = tools(getPanel());
  const PLUGIN_INSTALL = "claude plugin install aiflow@aiflow-local";
  const MODELS_SHOWN = 6;

  const { id, name, plugin, models } = $derived(tool);
  const now = $derived(list.checking.has(id) ? "checking" : tool.state);
  let removing = $state(false);

  const WORDS = $derived({
    ok: T("подключён", "connected"), login: T("нужен вход", "sign-in needed"), missing: T("не установлен", "not installed"),
    error: T("ошибка", "error"), off: T("отключён", "disabled"), checking: T("проверяю…", "checking…"),
  });

  const detail = $derived.by(() => {
    if (tool.state === "off") return T("aiflow не запускает этот CLI; в настройках проектов он недоступен", "aiflow does not start this CLI; project settings do not offer it");
    if (tool.state === "missing" && !tool.path) return T("не найден в PATH", "not found in PATH");
    return [
      tool.version && T("версия ", "version ") + tool.version,
      tool.path,
      // The login of opencode is its key: said as it is.
      tool.login && (id === "opencode" ? "" : T("вход: ", "sign-in: ")) + tool.login,
      tool.custom && tool.run && T("команда: ", "command: ") + tool.run,
      tool.custom && tool.resume && T("продолжение: ", "continuation: ") + tool.resume,
    ].filter(Boolean).join(" · ");
  });

  const news = $derived(list.plugins.get(id));
  const outdated = $derived(!!plugin?.installed && !!plugin.latest && !!plugin.version && plugin.version !== plugin.latest);
  const pluginText = $derived.by(() => {
    switch (news?.kind) {
      case "busy": return plugin?.installed ? T("обновляю…", "updating…") : T("устанавливаю…", "installing…");
      case "error": return news.message;
      case "installed": return T("установлен", "installed") + (news.output && "\n" + news.output);
      case "updated": return T("обновлён", "updated") + (news.output && "\n" + news.output);
    }
    if (!plugin?.installed) return T("не установлен", "not installed");
    return [T("установлен", "installed"), plugin.version, outdated && T("устарел", "outdated")].filter(Boolean).join(" · ");
  });
  const pluginTone = $derived(news?.kind === "busy" ? "" : news?.kind === "error" ? "bad" : news ? "good" : outdated ? "bad" : "");
</script>

{#snippet check(label: string)}<Button class="action" onclick={() => list.check(id)}>{label}</Button>{/snippet}
{#snippet turn(enabled: boolean)}
  <Button class="action" variant={enabled ? "primary" : "danger"} onclick={() => list.enable(id, enabled)}>{enabled ? T("Подключить", "Enable") : T("Отключить", "Disable")}</Button>
{/snippet}

<div class="row" role="group" aria-label={name}>
  <div class="top">
    <span class="tile" aria-hidden="true">{tool.abbr}</span>
    <span class="main">
      <span class="name">{name}<span class="chip {now}"><span class="dot"></span>{WORDS[now] ?? WORDS.error}</span></span>
      <span class="detail">{detail}</span>
    </span>
    <span class="actions">
      {#if now === "checking"}
        <Button class="action" disabled>{T("Проверяю…", "Checking…")}</Button>
      {:else}
        {#if now === "ok"}
          {#if !tool.custom || tool.models_command}<Button class="action" onclick={() => list.refreshModels(id)}>{T("Обновить список моделей", "Refresh the model list")}</Button>{/if}
          {@render check(T("Проверить", "Check"))}
          {@render turn(false)}
        {:else if now === "login"}
          <Button class="action" variant="primary" onclick={() => list.signIn(tool)}>{T("Войти", "Sign in")}</Button>
          {@render check(T("Проверить снова", "Check again"))}
        {:else if now === "missing"}
          {@render check(T("Проверить снова", "Check again"))}
        {:else if now === "error"}
          {@render check(T("Повторить", "Retry"))}
          {@render turn(false)}
        {:else if now === "off"}
          {@render turn(true)}
        {/if}
        {#if tool.custom}<Button class="action" onclick={() => (removing = true)}>{T("Удалить", "Remove")}</Button>{/if}
      {/if}
    </span>
  </div>

  {#if now === "ok"}
    {#if models.length}
      <div class="models"><b>{models.length} {T(plRu(models.length, "модель", "модели", "моделей"), pl(models.length, "model", "models"))}</b> · {models.slice(0, MODELS_SHOWN).join(", ")}{models.length > MODELS_SHOWN ? ", …" : ""}</div>
    {:else if tool.custom && !tool.models_command}
      <div class="models">{T("Модель вводится вручную в настройках проекта", "The model is typed in the project settings")}</div>
    {/if}
    {#if tool.models_error}<div class="models bad">{tool.models_error}</div>{/if}
  {/if}

  {#if plugin && now !== "missing"}
    <div class="plugin">
      <span class="about">
        <b>{T("Плагин aiflow для ", "The aiflow plugin for ")}{name}</b>
        <span class={["news", pluginTone]} role="status">{pluginText}</span>
        <!-- Claude Code installs its plugin itself, from its own marketplace. -->
        {#if !plugin.installed && id === "claude"}<span class="copy"><CopyCode code={PLUGIN_INSTALL} /></span>{/if}
      </span>
      {#if plugin.installed}
        <Button class="action" disabled={news?.kind === "busy"} onclick={() => list.installPlugin(id, true)}>{news?.kind === "busy" ? T("Обновляю…", "Updating…") : T("Обновить плагин", "Update plugin")}</Button>
      {:else if id !== "claude"}
        <Button class="action" variant="primary" disabled={news?.kind === "busy"} onclick={() => list.installPlugin(id, false)}>{news?.kind === "busy" ? T("Устанавливаю…", "Installing…") : T("Установить", "Install")}</Button>
      {/if}
    </div>
  {/if}

  {#if now === "login"}
    <div class="note">{T(`«Войти» откроет терминал с командой входа ${name}. Войдите там и вернитесь: aiflow проверит вход сам.`,
      `“Sign in” opens a terminal with the sign-in command of ${name}. Sign in there and come back: aiflow checks the sign-in by itself.`)}</div>
  {:else if now === "missing" && tool.install}
    <div class="copy install"><span class="hint">{T("Установите и нажмите «Проверить снова»:", "Install it and press “Check again”:")}</span><CopyCode code={tool.install} /></div>
  {:else if now === "error" && tool.error}
    <div class="failure">{tool.error}</div>
  {/if}
</div>

{#if removing}
  <Dialog title={T(`Удалить ${name}?`, `Remove ${name}?`)} submit={T("Удалить", "Remove")} danger onclose={() => (removing = false)} onsubmit={() => void list.remove(id)}>
    <p>{T("aiflow перестанет его запускать. Добавить его снова можно кнопкой «Добавить другой CLI».", "aiflow stops starting it. You can add it again with “Add another CLI”.")}</p>
  </Dialog>
{/if}

<style>
  .row { border: 1px solid var(--rule); border-radius: 10px; padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; }
  .top { display: flex; align-items: flex-start; gap: 12px; }
  .tile {
    flex: none; width: 34px; height: 34px; border-radius: 8px; background: var(--line); font-size: 12px; font-weight: 700; display: flex;
    align-items: center; justify-content: center;
  }
  .main { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
  .name { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; font-size: 14px; font-weight: 650; }
  .chip { display: inline-flex; align-items: center; gap: 6px; font-size: 12px; font-weight: 600; border-radius: 999px; padding: 2px 9px; color: var(--w-fail); background: var(--tl-err-bg); }
  .dot { width: 6px; height: 6px; border-radius: 50%; background: currentColor; }
  .chip.ok { color: var(--st-ok); background: var(--tl-ok-bg); }
  .chip.login { color: var(--st-warn); background: var(--tl-warn-bg); }
  .chip.missing, .chip.off { color: var(--muted); background: var(--line); }
  .chip.checking { color: var(--run); background: var(--st-badge); }
  .detail { font-size: 12.5px; color: var(--muted); overflow-wrap: anywhere; }
  .actions { flex: none; display: flex; gap: 8px; flex-wrap: wrap; justify-content: flex-end; max-width: 460px; }
  .row :global(.action) { min-height: 30px; }
  .models { font-size: 12.5px; color: var(--muted); padding-left: 46px; overflow-wrap: anywhere; }
  .models b { font-weight: 600; color: var(--ink-2); }
  .plugin { display: flex; align-items: center; gap: 12px; margin-left: 46px; padding-top: 10px; border-top: 1px solid var(--line); }
  .about { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 1px; }
  .about b { font-size: 13px; font-weight: 600; }
  .news { font-size: 12.5px; color: var(--muted); white-space: pre-line; overflow-wrap: anywhere; }
  .good { color: var(--st-ok); }
  .bad { color: var(--w-fail); }
  .note { margin-left: 46px; font-size: 12.5px; color: var(--ink-2); background: var(--tl-note-bg); border-radius: 8px; padding: 8px 12px; }
  .copy { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
  .install { margin-left: 46px; }
  .hint { font-size: 12.5px; color: var(--muted); }
  .failure {
    margin-left: 46px; font-family: var(--mono-text); font-size: 12px; color: var(--fail-text); background: var(--tl-err-bg); border-radius: 8px;
    padding: 8px 12px; overflow-wrap: anywhere;
  }
</style>
