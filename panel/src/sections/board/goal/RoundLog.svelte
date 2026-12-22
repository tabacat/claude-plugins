<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project } from "../../../lib/types.ts";
  import { openSession } from "../../console/index.ts";
  import { refOf } from "../model/deps.ts";
  import { currentRound, goalLabel, type GoalTask, roundLog, roundResult } from "../model/goals.ts";
  import Popup from "../Popup.svelte";
  import PopupButton from "../PopupButton.svelte";
  import { boardOf } from "../state.svelte.ts";

  /** "Round log" and its window: what the goal session decided in each round. */
  let { project, goal }: { project: Project; goal: GoalTask } = $props();
  const panel = getPanel();
  const board = boardOf(panel);
  const ref = $derived(refOf(project.key, goal.id));
  const now = $derived(currentRound(goal));
  const canOpen = $derived(board.access.sessions && !!goal.session?.id);

  function open(): void {
    board.closePopup();
    openSession(panel, project.key, goal.id);
  }
</script>

<PopupButton kind="rounds" of={ref} label={T("Журнал кругов", "Round log")} title={T("Что сессия цели решила в каждом круге", "What the goal session decided in each round")} />
{#if board.isPopupOpen("rounds", ref)}
  <Popup label={T(`Журнал кругов цели ${goal.id}`, `Round log of goal ${goal.id}`)} title="{T('Журнал кругов', 'Round log')} · {goalLabel(goal)}" height={440}>
    {#each roundLog(project, goal) as round (round.round)}
      {const current = $derived(round.round === now)}
      <div class={["round", { current }]}>
        <span class="mark" aria-hidden="true">{round.round}</span>
        <span class="body">
          <span class="name">{T(`Круг ${round.round} · `, `Round ${round.round} · `)}{roundResult(round, current && goal.goal_info.state === "human")}</span>
          {#if round.summary}<span class="summary">{round.summary}</span>{/if}
          <span class="tasks">{round.tasks.length ? T("задачи: ", "tasks: ") + round.tasks.join(", ") : T("задач пока нет", "no tasks yet")}</span>
        </span>
        <button type="button" disabled={!canOpen} title={T("Сессия цели в этом круге — открыть консоль", "The goal session in this round — open the console")} onclick={open}>{T("решение", "decision")}</button>
      </div>
    {/each}
    <div class="foot">
      {T("Задачи цели идут без вас: их планы одобряет очередь. Цель позовёт, если ей нужен человек.", "The goal's tasks run without you: the queue approves their plans. The goal calls you if it needs a human.")}
    </div>
  </Popup>
{/if}

<style>
  .round { display: flex; align-items: flex-start; gap: 10px; padding: 8px; border-radius: 8px; }
  .current { background: var(--goal-soft); }
  .mark {
    flex: none; width: 20px; height: 20px; border-radius: 50%; display: flex; align-items: center; justify-content: center; font-size: 11px; font-weight: 700;
    background: var(--goal-fill); color: var(--goal-text);
  }
  .current .mark { background: var(--goal-strong); color: var(--on-goal); }
  .body { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
  .name { font-size: 13px; font-weight: 600; }
  .summary { font-size: 12.5px; line-height: 1.4; color: var(--ink-2); overflow-wrap: anywhere; }
  .tasks { font-size: 11.5px; color: var(--faint); }
  button {
    flex: none; align-self: center; height: 24px; padding: 0 8px; border-radius: 6px; font: inherit; font-size: 11.5px; line-height: 1; white-space: nowrap; cursor: pointer;
    background: var(--surface); color: var(--goal-text); border: 1px solid var(--goal-line);
  }
  button:hover:not(:disabled) { background: var(--surface-2); border-color: var(--ctl-hover); }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  button:disabled { cursor: default; }
  .foot { padding: 8px; font-size: 12px; line-height: 1.4; color: var(--faint); }
</style>
