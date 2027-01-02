<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import Chip from "../../../kit/Chip.svelte";
  import Icon from "../../../kit/Icon.svelte";
  import { pl, T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { isEnded, projectName } from "../../../lib/tasks.ts";
  import type { Project } from "../../../lib/types.ts";
  import { openProjectSettings } from "../../project-settings/index.ts";
  import CheckChip from "../ci/CheckChip.svelte";
  import { baseChip } from "../model/ci.ts";
  import { queueView, repoUrl } from "../model/queue.ts";
  import { boardOf } from "../state.svelte.ts";
  import ProjectBoard from "./ProjectBoard.svelte";
  import ProjectFolders from "./ProjectFolders.svelte";

  /** A project of the board: its header with the state of the queue, and its tasks. */
  let { project }: { project: Project } = $props();
  const panel = getPanel();
  const { store, actions } = panel;
  const board = boardOf(panel);

  const name = $derived(projectName(project));
  const queue = $derived(queueView(project));
  const checks = $derived(baseChip(project));
  const repo = $derived(repoUrl(project));
  const live = $derived((project.tasks ?? []).filter((task) => !isEnded(task)));
  const waiting = $derived(live.filter((task) => task.needs).length);
  /** A project without tasks is only a header: there is nothing to fold. */
  const bare = $derived(!project.tasks?.length);
  const open = $derived(!bare && !board.isClosed(project.key));
  const busy = $derived(actions.isBusy(project.key));
  const removable = $derived(board.access.projects && !!store.state?.service);

  const foldText = $derived(open ? T("Свернуть проект", "Collapse the project") : T("Развернуть проект", "Expand the project"));
  const folderText = $derived(T("Открыть папку проекта", "Open the project folder"));
  const settingsText = $derived(T("Настройки проекта", "Project settings"));
  const resumeText = $derived(T("Продолжить очередь", "Resume queue"));

  const act = (action: string) => () => void actions.act({ action, project: project.key });
</script>

{#snippet alert(tone: "fail" | "wait", text: string)}<span class={["alert", tone]}><Icon name="warn" size={14} />{text}</span>{/snippet}

{#snippet remove()}
  {#if removable}
    <Button variant="danger" title={T("Убрать проект из службы", "Remove the project from the service")} onclick={() => (board.dialog = { kind: "forget", project: project.key })}>{T("Убрать", "Remove")}</Button>
  {/if}
{/snippet}

<section class="project" aria-label={name}>
  {#if project.error}
    <div class="header">
      <h2>{project.name}</h2>
      {@render alert("fail", project.error)}
      <span class="summary">{project.root ?? ""}</span>
      <div class="buttons">{@render remove()}</div>
    </div>
  {:else}
    <div class="header">
      <h2>
        <Button variant="icon" class="fold" disabled={bare} aria-expanded={open} title={foldText} aria-label="{foldText} {project.name}" onclick={() => board.toggleProject(project.key)}><Icon name="chevron" size={12} /></Button>
        {#if repo}<a href={repo} target="_blank" rel="noopener noreferrer" title={T("Открыть репозиторий", "Open the repository")}>{project.name}</a>{:else}{project.name}{/if}
        {#if board.access.folders}<Button variant="icon" title={folderText} aria-label={folderText} onclick={act("open_folder")}><Icon name="folder" /></Button>{/if}
        <Button variant="icon" class="gear" title={settingsText} aria-label="{settingsText} {project.name}" onclick={() => openProjectSettings(panel, project.key)}><Icon name="gear" /></Button>
      </h2>
      <span class="base">
        <span>{T("база", "base")}</span><b>{project.base}</b>
        {#if checks}<CheckChip view={checks} target={{ kind: "base", project: project.key }} />{/if}
        <span>{T(`· до ${project.concurrency} сессий параллельно`, `· up to ${project.concurrency} ${pl(Number(project.concurrency), "session", "sessions")} in parallel`)}</span>
      </span>
      <Chip kind={queue.chip.kind} title={queue.chip.tip}>
        {queue.chip.text}{#if queue.chip.link}&nbsp;· <a href={queue.chip.link.url} target="_blank" rel="noopener noreferrer">{queue.chip.link.text}</a>{/if}
      </Chip>
      {#each queue.alerts as { tone, text }, index (index)}{@render alert(tone, text)}{/each}
      {#if !open}
        <span class="summary">
          {T("задач в работе", `${pl(live.length, "task", "tasks")} in progress`)}: {live.length}{#if waiting}{T(", ждут вас: ", ", ")}<b>{waiting}</b>{T("", " waiting for you")}{/if}
        </span>
      {/if}
      <div class="buttons">
        <Button variant="primary" onclick={() => board.giveTask(project.key)}
          title={board.accessOf(project).sessions ? T("Открыть чат с координатором проекта: просто напишите там, что сделать", "Open the chat with the project coordinator: just write there what to do") : undefined}>
          {T("Дать задачу", "Give a task")}
        </Button>
        {#if queue.red && board.access.redBase}
          {#if queue.red.canFix}
            <Button disabled={busy} title="{T('Поставить задачу, которая починит сборку ветки', 'Add a task that fixes the branch build')} {project.base}" onclick={act("fix_base")}>{T("Поставить починку", "Add a fix task")}</Button>
          {/if}
          <Button disabled={busy} onclick={act("accept_red")}
            title={T(`Ревью и мерж пойдут, хотя ветка ${project.base} красная: её уже чинит другая задача или сборка падает не из-за кода. Покраснеет следующий коммит — пауза вернётся`,
              `Review and merge go on though ${project.base} is red: another task already fixes it, or the build fails for a reason outside the code. If the next commit turns red, the pause returns`)}>
            {T("Продолжить ревью и мерж", "Continue review and merge")}
          </Button>
        {/if}
        {#if queue.stuck}
          <Button disabled title={T("Кнопка эту паузу не снимает: ", "The button does not lift this pause: ") + queue.stuck}>{resumeText}</Button>
        {:else}
          <Button disabled={busy} onclick={act(queue.paused ? "resume" : "pause")}>{queue.paused ? resumeText : T("Пауза очереди", "Pause queue")}</Button>
        {/if}
        {@render remove()}
      </div>
      <ProjectFolders {project} />
    </div>
    {#if open}<ProjectBoard {project} />{/if}
  {/if}
</section>

<style>
  .project { display: flex; flex-direction: column; gap: 8px; margin-bottom: 18px; }
  .header { display: flex; align-items: center; gap: 6px 10px; flex-wrap: wrap; min-height: 48px; padding: 4px 0; }
  h2 { font-size: 19px; font-weight: 700; margin: 0; display: flex; align-items: center; gap: 4px; }
  h2 a { color: inherit; text-decoration: none; }
  h2 a:hover { text-decoration: underline; text-underline-offset: 4px; }
  h2 :global(.fold svg) { transition: transform .15s; }
  h2 :global(.fold[aria-expanded="true"] svg) { transform: rotate(90deg); }
  h2 :global(.gear) { width: 30px; height: 30px; padding: 0; }
  .base { height: 34px; font-size: 13px; line-height: 1; color: var(--muted); display: flex; align-items: center; gap: 5px; white-space: nowrap; }
  b { color: var(--ink); font-weight: 600; }
  .header :global(.chip a) { color: inherit; text-decoration: none; }
  .alert { display: inline-flex; align-items: center; gap: 6px; min-height: 34px; max-width: 760px; font-size: 12.5px; }
  .fail { color: var(--fail-text); }
  .wait { color: var(--wait-text); }
  .summary { font-size: 12.5px; color: var(--muted); }
  .buttons { margin-left: auto; display: flex; gap: 8px; flex-wrap: wrap; }
  @container board (max-width: 640px) {
    .project { margin-bottom: 14px; }
    .header { min-height: 0; gap: 6px 8px; padding: 2px 0; }
    h2 { font-size: 16px; max-width: 100%; min-width: 0; flex-wrap: wrap; }
    h2 a { overflow-wrap: anywhere; }
    .header > :global(.chip) { margin-left: auto; }
    .base { order: 1; flex-basis: 100%; height: auto; min-height: 0; font-size: 12.5px; line-height: 1.35; flex-wrap: wrap; white-space: normal; }
    .alert { order: 2; flex-basis: 100%; min-width: 0; min-height: 0; overflow-wrap: anywhere; }
    .alert > :global(svg) { flex: none; }
    .summary { order: 2; flex-basis: 100%; overflow-wrap: anywhere; }
    .buttons { order: 3; flex-basis: 100%; margin-left: 0; gap: 6px; }
    .buttons :global(button) { min-height: 28px; padding: 4px 10px; font-size: 12.5px; }
    .header > :global([role="group"]) { order: 4; }
  }
  :global([data-phone]) h2 { max-width: 100%; font-size: 17px; overflow-wrap: anywhere; }
  :global([data-phone]) h2 :global(.gear) { width: var(--tap); height: var(--tap); }
  :global([data-phone]) .base { height: auto; min-height: 34px; flex-wrap: wrap; white-space: normal; }
  :global([data-phone]) .alert { min-width: 0; min-height: 0; overflow-wrap: anywhere; }
  :global([data-phone]) .alert > :global(svg) { flex: none; }
  :global([data-phone]) .buttons { margin-left: 0; }
  :global([data-phone]) .buttons :global(button) { min-height: var(--tap); }
</style>
