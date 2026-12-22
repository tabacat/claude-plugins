<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import ToolForm from "./ToolForm.svelte";
  import ToolRow from "./ToolRow.svelte";
  import { tools } from "./tools.svelte.ts";

  const list = tools(getPanel());
  let adding = $state(false);
</script>

<svelte:window onfocus={list.focused} />

<span class="intro">{T("CLI, которыми aiflow запускает сессии. В настройках проекта для каждой роли выбирается инструмент из подключённых здесь, затем его модель и effort.",
  "The CLIs aiflow starts sessions with. In the project settings each role picks a tool connected here, then its model and effort.")}</span>
{#if list.list}
  <div class="rows">{#each list.list as tool (tool.id)}<ToolRow {tool} />{/each}</div>
{:else}
  <span class="hint" role="status">{list.error || T("Проверяю инструменты…", "Checking the tools…")}</span>
{/if}
{#if adding}
  <ToolForm onclose={() => (adding = false)} />
{:else}
  <div><Button onclick={() => (adding = true)}>{T("+ Добавить другой CLI", "+ Add another CLI")}</Button></div>
{/if}

<style>
  .intro { font-size: 13px; color: var(--muted); max-width: 760px; }
  .rows { display: flex; flex-direction: column; gap: 10px; }
  .hint { font-size: 12.5px; color: var(--muted); }
</style>
