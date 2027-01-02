<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import PluginConsent from "./plugins/PluginConsent.svelte";
  import ToolForm from "./ToolForm.svelte";
  import ToolRow from "./ToolRow.svelte";
  import { tools } from "./tools.svelte.ts";

  const list = tools(getPanel());
  let adding = $state(false);
</script>

<svelte:window onfocus={list.focused} />

{#if list.list}
  <div class="rows">{#each list.list as tool (tool.id)}<ToolRow {tool} />{/each}</div>
{:else}
  <span class="hint" role="status">{list.error || T("Проверяю инструменты…", "Checking the tools…")}</span>
{/if}
{#if list.pluginInstallError}
  <div class="err" role="alert">{list.pluginInstallError}</div>
{/if}
{#if list.installable.length}
  <div class="installable">
    <span class="hint">{T("Доступные плагины CLI:", "Installable CLI plugins:")}</span>
    {#each list.installable as plugin (plugin.id)}
      <div class="offer">
        <span><b>{plugin.name}</b> <span class="hint">{plugin.description}</span></span>
        <Button class="action" disabled={list.preparingPlugin === plugin.id} onclick={() => void list.prepareCatalogPlugin(plugin.id, plugin.source)}>
          {list.preparingPlugin === plugin.id ? T("Загружаю…", "Loading…") : T("Установить", "Install")}
        </Button>
      </div>
    {/each}
  </div>
{/if}
{#if adding}
  <ToolForm onclose={() => (adding = false)} />
{:else}
  <div><Button onclick={() => (adding = true)}>{T("+ Добавить другой CLI", "+ Add another CLI")}</Button></div>
{/if}
{#if list.consentPackage}
  <PluginConsent plugin={list.consentPackage} onclose={() => (list.consentPackage = null)} onagree={() => list.confirmCatalogPlugin(list.consentPackage!)} />
{/if}

<style>
  .rows, .installable { display: flex; flex-direction: column; gap: 10px; }
  .offer { display: flex; align-items: center; justify-content: space-between; flex-wrap: wrap; gap: 10px; padding: 8px 12px; border: 1px solid var(--line); border-radius: 8px; }
  .hint { font-size: 12.5px; color: var(--muted); }
  .err { font-size: 12.5px; color: var(--w-fail); }
</style>
