<script lang="ts">
  import Icon from "../../../kit/Icon.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project, Task } from "../../../lib/types.ts";
  import GoalRow from "../goal/GoalRow.svelte";
  import { isGoal } from "../model/goals.ts";
  import { boardRows } from "../model/live.ts";
  import { boardOf } from "../state.svelte.ts";
  import TaskRow from "../task/TaskRow.svelte";

  /** The tasks of a project: the live ones, and under them the finished ones, folded. */
  let { project }: { project: Project } = $props();
  const board = boardOf(getPanel());
  const rows = $derived(boardRows(project));
  const open = $derived(board.finished.has(project.key));
</script>

{#snippet list(tasks: Task[])}
  {#each tasks as task (task.id)}
    {#if isGoal(task)}<GoalRow {project} goal={task} />{:else}<TaskRow {project} {task} />{/if}
  {/each}
{/snippet}

<div class="rows">
  {#if !project.tasks?.length}
    <div class="empty">
      {board.access.sessions
        ? T("Задач нет. Нажмите «Дать задачу» и напишите в открывшемся чате, что сделать.", "No tasks. Press “Give a task” and write in the chat that opens what to do.")
        : T("Задач нет. Нажмите «Дать задачу» и заполните форму.", "No tasks. Press “Give a task” and fill in the form.")}
    </div>
  {:else if !rows.active.length}
    <div class="empty">{T("Активных задач нет.", "No active tasks.")}</div>
  {:else}
    {@render list(rows.active)}
  {/if}
</div>
{#if rows.ended.length}
  <button type="button" aria-expanded={open} onclick={() => board.toggleFinished(project.key)}><Icon name="chevron" size={10} /> {rows.endedText}</button>
  {#if open}<div class="rows">{@render list(rows.ended)}</div>{/if}
{/if}

<style>
  .rows { background: var(--surface); border-radius: 12px; display: flex; flex-direction: column; }
  .empty { padding: 28px 16px; text-align: center; font-size: 13.5px; color: var(--muted); }
  button {
    align-self: flex-start; display: inline-flex; align-items: center; gap: 6px; padding: 4px 0; border: 0; background: transparent; color: var(--ink-2);
    font: inherit; font-size: 13px; line-height: 1; cursor: pointer;
  }
  button:hover { color: var(--ink); text-decoration: underline; text-underline-offset: 3px; }
  button:focus-visible { outline: none; box-shadow: var(--ring); border-radius: 4px; }
  button > :global(svg) { transition: transform .15s; }
  button[aria-expanded="true"] > :global(svg) { transform: rotate(90deg); }
</style>
