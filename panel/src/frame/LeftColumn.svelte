<script lang="ts">
  import Button from "../kit/Button.svelte";
  import Icon from "../kit/Icon.svelte";
  import Waiting from "../kit/Waiting.svelte";
  import { T } from "../lib/lang.svelte.ts";
  import { getPanel } from "../lib/panel.svelte.ts";
  import type { ProjectSort } from "../lib/ui.svelte.ts";
  import { openAddProject, openLegend, ProjectList } from "../sections/board/index.ts";
  import { openCoordinator } from "../sections/console/index.ts";
  import { LimitsCard } from "../sections/limits/index.ts";
  import { waitingTexts } from "./texts.ts";

  const panel = getPanel();
  const { store, ui, server } = panel;
  const add = $derived(T("Добавить проект", "Add project"));
  const legend = $derived(T("Что значат индикаторы", "What the indicators mean"));

  function coordinator(): void {
    ui.setRail(false);
    openCoordinator(panel);
  }
</script>

<aside class={{ offline: store.trouble }} aria-labelledby="projects-title" data-beside hidden={!ui.projectsShown}>
  <div class="top">
    {#if !server}
      <Button class={["coordinator", ui.coordinator && "on"]} aria-pressed={ui.coordinator} onclick={coordinator}
        title={T("Чат координатора: общие задачи aiflow — поставить задачи, спросить о состоянии очереди", "Coordinator chat: aiflow-wide tasks — queue tasks, ask about the queue")}>
        <Icon name="chat" />{T("Координатор", "Coordinator")}
      </Button>
    {/if}
    <Button class="help" aria-haspopup="dialog" title={legend} aria-label={legend} onclick={() => openLegend(panel)}>?</Button>
  </div>
  <div class="scroll">
    <div class="head" data-drop-leave>
      <h2 id="projects-title">{T("Проекты", "Projects")}</h2>
      {#if store.state?.service && !server}
        <Button class="add" aria-label={add} onclick={() => openAddProject(panel)}
          title={T("Добавить проект: указать папку с репозиторием", "Add a project: choose the folder of its repository")}><Icon name="plus" size={14} /></Button>
      {/if}
      <select value={ui.projectSort} onchange={(event) => ui.sortProjectsBy(event.currentTarget.value as ProjectSort)} aria-label={T("Порядок проектов", "Project order")}
        title={T("Порядок проектов в списке, на доске и в расходе токенов", "Order of projects in the list, on the board and in token usage")}>
        <option value="name">{T("по алфавиту", "A–Z")}</option>
        <option value="status">{T("по обновлению", "Last update")}</option>
        <option value="newest">{T("по новой задаче", "Newest task")}</option>
      </select>
    </div>
    {#if store.state}
      <ProjectList />
    {:else}
      <Waiting small failed={!!store.trouble} title={waitingTexts(server, !!store.trouble).title} />
    {/if}
  </div>
  {#if !server}<LimitsCard />{/if}
</aside>

<style>
  /* The margin: a tab has a fractional height and the browser rounds the scroll, so at its end `main` can stop just above the bottom of the
     window. Without this pixel of slack it takes the sticky column up with it. The same in RightColumn and Rail. */
  aside {
    position: sticky; top: var(--head-h); height: calc(100vh - var(--head-h)); margin-bottom: -1px; display: flex; flex-direction: column; overflow: hidden;
    line-height: normal; background: var(--surface); border-right: 1px solid var(--rule);
  }
  .offline { opacity: .6; }
  .top { flex: none; display: flex; align-items: center; gap: 8px; padding: 12px 12px 10px; border-bottom: 1px solid var(--line); }
  .top :global(.coordinator) { flex: 1; gap: 7px; padding: 0 12px; }
  .top :global(.on), .top :global(.on:hover) { background: var(--ink); color: var(--surface); border-color: var(--ink); }
  .top :global(.help) { flex: none; width: 34px; padding: 0; border-radius: 50%; font-size: 15px; font-weight: 650; }
  .scroll { flex: 1; min-height: 0; overflow: hidden auto; padding: 12px 10px 20px; display: flex; flex-direction: column; gap: 4px; }
  .head { display: flex; align-items: center; gap: 8px; padding: 0 6px 8px; }
  h2 { flex: none; margin: 0; font-size: 14px; font-weight: 600; }
  .head :global(.add) { flex: none; width: 26px; min-height: 26px; padding: 0; border-radius: 6px; }
  select { width: 130px; margin-left: auto; padding: 3px 6px; border-radius: 6px; font-size: 12px; color: var(--ink-2); }
  @media (max-width: 860px) {
    aside { position: static; height: auto; margin-bottom: 0; max-height: 50vh; border-right: 0; border-bottom: 1px solid var(--rule); }
  }
</style>
