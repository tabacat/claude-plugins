<script lang="ts">
  import Chip from "../../../kit/Chip.svelte";
  import Icon from "../../../kit/Icon.svelte";
  import { tip } from "../../../kit/tip.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project } from "../../../lib/types.ts";
  import { openedSession, openSession } from "../../console/index.ts";
  import { refOf } from "../model/deps.ts";
  import { currentRound, goalCard, goalLabel, goalNeedsYou, type GoalTask, goalWord } from "../model/goals.ts";
  import { headSession } from "../model/steps.ts";
  import { boardOf } from "../state.svelte.ts";
  import TaskDates from "../task/TaskDates.svelte";
  import TaskHead from "../task/TaskHead.svelte";
  import TaskMenu from "../task/TaskMenu.svelte";
  import GoalButtons from "./GoalButtons.svelte";
  import RoundLog from "./RoundLog.svelte";
  import Rounds from "./Rounds.svelte";

  /** A goal: its session, and under it the rounds with their tasks. */
  let { project, goal }: { project: Project; goal: GoalTask } = $props();
  const panel = getPanel();
  const board = boardOf(panel);

  const ref = $derived(refOf(project.key, goal.id));
  const state = $derived(goal.goal_info.state);
  const word = $derived(goalWord(goal));
  const card = $derived(goalCard(project, goal));
  const open = $derived(board.isGoalOpen(goal, ref));
  const session = $derived(headSession(goal, board.accessOf(project)));
  const hasSession = $derived(board.accessOf(project).sessions && !!goal.session?.id);
</script>

{#snippet name()}<span class="name">{card.name}</span>{#if card.when}<span class="when">{card.when}</span>{/if}{/snippet}

<div class={["row", board.emphasis(ref), { hover: board.hovered === ref, raised: board.isPopupOpen("rounds", ref) }]} data-row={ref}>
  <div class="line">
    <button type="button" class="toggle" aria-expanded={open} aria-label={open ? T("Свернуть задачи цели", "Collapse the goal's tasks") : T("Показать задачи цели", "Show the goal's tasks")}
      onclick={() => board.toggleGoal(goal, ref)}><Icon name="chevron" size={12} /></button>
    <TaskHead id={goal.id} title={goal.title} strong tip={T("Открыть сессию цели в консоли", "Open the goal session in the console")}
      opened={!!openedSession(panel, project.key, goal.id)}
      onopen={session || hasSession ? () => openSession(panel, project.key, goal.id, session?.key) : null} />
    <span class="menu"><TaskMenu {project} task={goal} /></span>
  </div>
  <div class="info">
    <span class={["word", word.tone]} title={T("Сессия цели: ", "The goal session: ") + word.word}>{word.word}</span>
    <Chip kind="goal">{goalLabel(goal)}</Chip>
    <TaskDates task={goal} />
  </div>
  <div class="work">
    <div class="bricks">
      <div class={["brick", state]} data-brick>
        {#if hasSession}
          <button type="button" class="head" onclick={() => openSession(panel, project.key, goal.id)}
            title={state === "human" ? T("Открыть сессию цели — она ждёт ответа", "Open the goal session — it waits for an answer") : T(`Открыть сессию цели — круг ${currentRound(goal)}`, `Open the goal session — round ${currentRound(goal)}`)}>{@render name()}</button>
        {:else}
          <span class="head">{@render name()}</span>
        {/if}
        <div class="note" {@attach tip(() => card.note, "[data-brick]")}>{card.note}</div>
        {#if goalNeedsYou(goal)}<div class="buttons"><GoalButtons {project} {goal} /></div>{/if}
      </div>
      <RoundLog {project} {goal} />
    </div>
  </div>
  {#if open}<Rounds {project} {goal} />{/if}
</div>

<style>
  .row {
    position: relative; display: flex; flex-direction: column; gap: 9px; padding: 12px 16px; border-top: 1px solid var(--line); background: var(--goal-wrap);
    box-shadow: inset 0 0 0 1.5px var(--goal-line); transition: opacity .15s;
  }
  .row:first-child { border-top: 0; border-radius: 12px 12px 0 0; }
  .row:last-child { border-radius: 0 0 12px 12px; }
  .row:only-child { border-radius: 12px; }
  .dim { opacity: .32; }
  .raised { z-index: 13; }
  /* One line: a long title gets shorter, the menu keeps its place. */
  .line { display: flex; align-items: center; gap: 10px; min-height: 28px; }
  .info { display: flex; align-items: baseline; gap: 4px 10px; flex-wrap: wrap; margin-top: -7px; padding-left: 32px; }
  .toggle {
    flex: none; display: inline-flex; align-items: center; justify-content: center; width: 20px; height: 20px; padding: 0; border: 0; border-radius: 4px;
    background: transparent; color: var(--goal-text); cursor: pointer;
  }
  .toggle:hover { background: var(--surface-2); }
  .toggle > :global(svg) { transition: transform .15s; }
  .toggle[aria-expanded="true"] > :global(svg) { transform: rotate(90deg); }
  .word { font-size: 12.5px; font-weight: 600; color: var(--goal-text); white-space: nowrap; }
  .word.waiting { color: var(--w-wait); }
  .word.fail { color: var(--w-fail); }
  .word.ok { color: var(--ok-text); }
  .work { position: relative; padding-left: 26px; --popup-left: 26px; --popup-width: min(460px, 100vw - 32px); }
  .bricks { display: flex; align-items: stretch; gap: 4px; flex-wrap: wrap; min-width: 0; }
  .brick {
    display: flex; flex-direction: column; gap: 3px; flex: 1 1 420px; min-width: 0; min-height: 46px; padding: 7px 10px; border-radius: 8px;
    font-size: 12.5px; line-height: 1.3; background: var(--goal-strong); color: var(--on-goal);
  }
  .brick.waiting { background: var(--goal-fill); color: var(--goal-ink); box-shadow: inset 0 0 0 1.5px var(--goal); }
  .brick.human { background: var(--wait-fill); color: var(--wait-text); box-shadow: inset 0 0 0 1.5px var(--wait-ring); }
  .brick.reached { background: var(--ok-fill); color: var(--ok-text); }
  .brick.out { background: var(--fail-fill); color: var(--fail-text); box-shadow: inset 0 0 0 1.5px var(--fail-ring); }
  .brick.stopped { background: var(--surface); color: var(--fail-text); box-shadow: inset 0 0 0 1px var(--fail-line); }
  .head { display: flex; align-items: baseline; gap: 8px; min-width: 0; padding: 0; border: 0; border-radius: 4px; background: transparent; color: inherit; font: inherit; text-align: left; white-space: nowrap; }
  button.head { cursor: pointer; }
  button.head:hover .name { text-decoration: underline; text-underline-offset: 3px; }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  .name { font-weight: 650; overflow: hidden; text-overflow: ellipsis; }
  .when { font-size: 11.5px; line-height: normal; }
  .note {
    line-height: 1.4; white-space: pre-line; overflow-wrap: anywhere; overflow: hidden;
    display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 4; line-clamp: 4;
  }
  .buttons { display: flex; gap: 6px; flex-wrap: wrap; margin-top: 4px; }
  .menu { flex: none; display: flex; margin-left: auto; }
  @container board (max-width: 640px) {
    .row { padding: 10px 12px 12px; gap: 6px; }
    .line { position: relative; align-items: flex-start; gap: 6px; min-height: 0; }
    .toggle { margin-top: 1px; }
    .menu { position: absolute; top: -4px; right: -4px; margin-left: 0; }
    .info { margin-top: 0; padding-left: 0; gap: 4px 8px; align-items: center; }
    .work { padding-left: 0; --popup-left: 0; --popup-right: 0; --popup-width: auto; }
    .bricks { flex-direction: column; gap: 5px; }
    .brick { flex: 1 1 auto; }
    .head { flex-wrap: wrap; column-gap: 6px; row-gap: 0; white-space: normal; }
    .note { font-size: 12px; -webkit-line-clamp: 3; line-clamp: 3; }
  }
  :global([data-phone]) .row { padding: 12px; }
  :global([data-phone]) .line { position: relative; align-items: flex-start; }
  :global([data-phone]) .toggle { width: var(--tap); height: var(--tap); margin: -7px -8px 0 -10px; }
  :global([data-phone]) .menu { position: absolute; top: -7px; right: -8px; }
  :global([data-phone]) .info { margin-top: -5px; padding-left: 28px; }
  :global([data-phone]) .work { padding-left: 0; --popup-left: 0; --popup-right: 0; --popup-width: auto; }
  :global([data-phone]) .head { flex-wrap: wrap; row-gap: 0; white-space: normal; }
  :global([data-phone]) button.head { min-height: var(--tap); align-content: center; }
  /* No tooltip there that would show the rest. */
  :global([data-phone]) .note { display: block; }
</style>
