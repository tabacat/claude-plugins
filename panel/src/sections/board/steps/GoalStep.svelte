<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { openSession } from "../../console/index.ts";
  import GoalButtons from "../goal/GoalButtons.svelte";
  import { goalNeedsYou, goalStep, type GoalTask } from "../model/goals.ts";
  import type { LiveTask } from "../model/live.ts";
  import { headSession } from "../model/steps.ts";
  import { boardOf } from "../state.svelte.ts";
  import StepCard from "./StepCard.svelte";
  import StepNote from "./StepNote.svelte";

  let { live, goal, showProject }: { live: LiveTask; goal: GoalTask; showProject: boolean } = $props();
  const panel = getPanel();
  const board = boardOf(panel);
  const card = $derived(goalStep(live.project, goal));
  const info = $derived(goal.goal_info);
  const session = $derived(headSession(goal, board.accessOf(live.project)));
  const hasSession = $derived(board.accessOf(live.project).sessions && !!goal.session?.id);
</script>

<StepCard {live} {showProject} name={card.name} when={card.when} tip={T("Показать цель на доске", "Show the goal on the board")}
  onopen={session || hasSession ? () => openSession(panel, live.project.key, goal.id, session?.key) : undefined}
  openTip={T("Открыть сессию цели в консоли", "Open the goal session in the console")}>
  {#snippet aside()}
    <span title={T(`Задач цели сделано: ${info.finished} из ${info.tasks}`, `Goal tasks done: ${info.finished} of ${info.tasks}`)}>{T("сделано", "done")} {info.finished}/{info.tasks}</span>
  {/snippet}
  <StepNote text={card.note} />
  {#snippet foot()}{#if goalNeedsYou(goal)}<GoalButtons project={live.project} {goal} />{/if}{/snippet}
</StepCard>
