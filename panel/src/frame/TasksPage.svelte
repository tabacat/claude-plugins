<script lang="ts">
  import Button from "../kit/Button.svelte";
  import EmptyCard from "../kit/EmptyCard.svelte";
  import Waiting from "../kit/Waiting.svelte";
  import { T } from "../lib/lang.svelte.ts";
  import { getPanel } from "../lib/panel.svelte.ts";
  import { Board, openAddProject } from "../sections/board/index.ts";
  import { waitingTexts } from "./texts.ts";

  /** The board, or why there is none: the first load, no connection, no projects. */
  const panel = getPanel();
  const { store, server } = panel;
</script>

{#if !store.state}
  <Waiting failed={!!store.trouble} {...waitingTexts(server, !!store.trouble)} />
{:else if store.state.projects.length}
  <Board />
{:else}
  <EmptyCard icon="folder" title={T("Проектов пока нет", "No projects yet")}>
    {#if server}
      <p>
        {T("Ноды ещё не прислали проекты: запустите", "The nodes have not sent any projects yet: run")} <code>aiflow up</code>
        {T("в каталоге проекта на ноде.", "in a project folder on a node.")}
      </p>
    {:else}
      <p>
        {T("Служба работает, но не знает ни одного проекта. Откройте терминал в папке проекта и выполните",
          "The service is running but knows no project. Open a terminal in a project folder and run")} <code>aiflow up</code>
        {T("— проект появится здесь и в списке слева сам.", "— the project appears here and in the list on the left by itself.")}
      </p>
      {#if store.state.service}
        <div><Button variant="primary" onclick={() => openAddProject(panel)}>{T("Добавить проект", "Add project")}</Button></div>
        <p class="hint">
          {T("Или «+» у заголовка «Проекты» слева. Пока можно спросить координатора — кнопка наверху слева.",
            "Or the “+” next to the “Projects” heading on the left. Meanwhile you can ask the coordinator — the button at the top left.")}
        </p>
      {/if}
    {/if}
  </EmptyCard>
{/if}

<style>
  div { margin-top: 8px; }
  .hint { max-width: none; font-size: 13px; margin-top: 4px; }
</style>
