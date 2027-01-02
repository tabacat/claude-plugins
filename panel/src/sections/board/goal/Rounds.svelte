<script lang="ts">
  import Icon from "../../../kit/Icon.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project, Task } from "../../../lib/types.ts";
  import { refOf } from "../model/deps.ts";
  import { type GoalTask, roundRows } from "../model/goals.ts";
  import { goalTasks } from "../model/live.ts";
  import { boardOf } from "../state.svelte.ts";
  import TaskRow from "../task/TaskRow.svelte";
  import PastTask from "./PastTask.svelte";

  /** The rounds of a goal: the past ones with their merged tasks, the current one with its rows, and those to come. */
  let { project, goal }: { project: Project; goal: GoalTask } = $props();
  const board = boardOf(getPanel());
  const ref = $derived(refOf(project.key, goal.id));
  const now = $derived(goalTasks(project, goal));
  const rounds = $derived(roundRows(project, goal));
</script>

{#snippet rows(tasks: Task[], round: number, finished = false)}
  <div class={["card", finished && "finished"]}>
    {#each tasks as task (task.id)}
      {const n = $derived(task.goal_round || round)}
      <TaskRow {project} {task} round={T(`круг ${n} · одобряет очередь`, `round ${n} · the queue approves`)} />
    {/each}
  </div>
{/snippet}

<div class="rounds">
  {#each rounds as { round, when, summary, result, tasks } (round)}
    {const current = $derived(when === "current")}
    {const open = $derived(board.isRoundOpen(ref, round, current))}
    <div class={["round", when]}>
      <button type="button" aria-expanded={open} title={(open ? T("Свернуть круг ", "Collapse round ") : T("Показать круг ", "Show round ")) + round} onclick={() => board.toggleRound(ref, round, current)}>
        <Icon name="chevron" size={10} />
        <span class="mark" aria-hidden="true">{when === "past" ? "✓" : ""}</span>
        <span class="number">{T("Круг", "Round")} {round}</span>
        <span class="summary">{summary}</span>
        <span class="result">{result}</span>
      </button>
      {#if open}
        <div class="body">
          {#if when === "future"}
            <div class="note">{T(`Задачи круга поставит сессия цели, когда закончится круг ${round - 1}.`, `The goal session queues the round's tasks when round ${round - 1} ends.`)}</div>
          {:else if current}
            {#if now.active.length}
              {@render rows(now.active, round)}
            {:else if !now.ended.length}
              <div class="note now">{now.none}</div>
            {/if}
            {#if now.ended.length}
              {const shown = $derived(board.isFinishedOpen(ref, round))}
              <button type="button" class="fold" aria-expanded={shown} onclick={() => board.toggleFinishedOf(ref, round)}><Icon name="chevron" size={10} /> {now.endedText}</button>
              {#if shown}{@render rows(now.ended, round, true)}{/if}
            {/if}
          {:else if tasks.length}
            <div class="card past-list">{#each tasks as { id, task } (id)}<PastTask {project} {id} {task} />{/each}</div>
          {:else}
            <div class="note">{T("В этом круге задач не было.", "There were no tasks in this round.")}</div>
          {/if}
        </div>
      {/if}
    </div>
  {/each}
</div>

<style>
  .rounds { display: flex; flex-direction: column; gap: 2px; margin-left: 26px; }
  .round { display: flex; flex-direction: column; }
  button {
    display: flex; align-items: center; gap: 8px; width: 100%; min-width: 0; padding: 6px 8px; border: 0; border-radius: 8px; background: transparent; cursor: pointer;
    text-align: left; font: inherit; font-size: 12.5px; line-height: 1; color: var(--goal-text);
  }
  button:hover { background: var(--surface-2); }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  /* As the line of the finished tasks of a project. */
  .fold { align-self: flex-start; width: auto; gap: 6px; padding: 4px 0; font-size: 13px; color: var(--ink-2); }
  .fold:hover { background: transparent; color: var(--ink); text-decoration: underline; text-underline-offset: 3px; }
  .current > button { background: var(--goal-open); color: var(--goal-ink); }
  .future > button { color: var(--faint); }
  button > :global(svg) { flex: none; transition: transform .15s; }
  button[aria-expanded="true"] > :global(svg) { transform: rotate(90deg); }
  .mark { flex: none; width: 16px; height: 16px; border-radius: 50%; display: flex; align-items: center; justify-content: center; font-size: 10px; font-weight: 700; }
  .past .mark { background: var(--goal-fill); color: var(--goal-text); }
  .current .mark { background: var(--goal-strong); }
  .future .mark { border: 1.5px dashed var(--faint); }
  .number { flex: none; font-weight: 650; white-space: nowrap; }
  .summary { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: var(--ink-2); }
  .current .summary { color: var(--goal-ink); }
  .result { margin-left: auto; padding-left: 8px; flex: none; font-size: 11.5px; font-weight: 500; white-space: nowrap; color: var(--ok-text); }
  .current .result { color: var(--goal-text); }
  .future .summary { color: var(--faint); }
  .body { padding: 4px 0 8px 26px; display: flex; flex-direction: column; gap: 6px; }
  .note { font-size: 12.5px; color: var(--faint); padding: 2px 0; }
  .now { padding-bottom: 4px; }
  .card { background: var(--surface); border-radius: 10px; box-shadow: inset 0 0 0 1px var(--line); display: flex; flex-direction: column; }
  .card.finished { max-height: 840px; overflow-y: auto; scrollbar-width: thin; }
  .card.past-list { max-height: 330px; overflow-y: auto; scrollbar-width: thin; }
  .card.finished > :global(*), .card.past-list > :global(*) { flex: none; }
  @container board (max-width: 640px) {
    .rounds { margin-left: 0; gap: 4px; }
    button { flex-wrap: wrap; gap: 2px 6px; padding: 5px 6px; font-size: 12px; line-height: 1.3; }
    .fold { flex-wrap: nowrap; padding: 4px 0; }
    .summary { order: 1; flex-basis: 100%; white-space: normal; overflow-wrap: anywhere; }
    .result { flex: 0 1 auto; padding-left: 4px; white-space: normal; text-align: right; }
    .body { padding: 4px 0 4px 8px; border-left: 2px solid var(--goal-line); }
  }
  /* What a round is about stands under its number. */
  :global([data-phone]) .rounds { margin-left: 0; }
  :global([data-phone]) .body { padding-left: 0; border-left: 0; }
  :global([data-phone]) button { flex-wrap: wrap; row-gap: 3px; min-height: var(--tap); line-height: 1.3; }
  :global([data-phone]) .fold { flex-wrap: nowrap; }
  :global([data-phone]) .summary { order: 1; flex-basis: 100%; white-space: normal; overflow-wrap: anywhere; }
  :global([data-phone]) .result { flex: 0 1 auto; white-space: normal; text-align: right; }
</style>
